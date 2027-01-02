using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Tenancy;

namespace Zero.Modules.Patients;

/// <summary>
/// 患者番号の門（docs/specs/db-backup-restore.md 5.3・6.3、ADR-0072、#1643）。戻した DB の連番は T の時点のもので、そのまま進めると、
/// T の後に渡した番号が別の患者に付く。この回の確かめの行ができるまで、新しい患者の登録だけを断る（今いる患者の診療は止めない）。
/// </summary>
internal static class PatientNumberDoor
{
    private const string ConfirmedSql =
        "SELECT EXISTS (SELECT 1 FROM patients.patient_number_recovery r WHERE r.environment_event_id = @round AND r.tenant_id = @tenant)";

    /// <summary>この医療機関で、新しい患者を登録できるか。登録と同じトランザクションの中で見る。</summary>
    public static async Task<bool> IsOpenAsync(IUnitOfWork unitOfWork, TenantId tenant, CancellationToken cancellationToken) =>
        (await ReadAsync(unitOfWork, tenant, cancellationToken)).Open;

    public static async Task<(TenantEnvironment Environment, bool Open)> ReadAsync(IUnitOfWork unitOfWork, TenantId tenant, CancellationToken cancellationToken)
    {
        var connection = (NpgsqlConnection)unitOfWork.Connection;
        var transaction = (NpgsqlTransaction)unitOfWork.Transaction;
        var environment = await TenantEnvironment.ReadAsync(connection, transaction, tenant, cancellationToken);
        if (environment.Kind == TenantEnvironmentKind.CreatedHere)
        {
            return (environment, true);
        }

        if (!environment.CanBeConfirmed || environment.Round is not { } round)
        {
            return (environment, false);
        }

        await using var command = new NpgsqlCommand(ConfirmedSql, connection, transaction);
        command.Parameters.AddWithValue("round", round);
        command.Parameters.AddWithValue("tenant", tenant.Value);
        return (environment, (bool)(await command.ExecuteScalarAsync(cancellationToken))!);
    }
}

/// <summary>これまでに渡した最も大きい患者番号の、3か所の答え。「なし」は null。</summary>
internal sealed record PatientNumberAnswers(PatientNumber? Card, PatientNumber? Paper, PatientNumber? PreviousEnvironment)
{
    public bool AllNone => Card is null && Paper is null && PreviousEnvironment is null;
}

/// <summary>患者番号の門を開ける、運用者のコマンドの側。所有者の接続で動く。HTTP の口にしない。internal にして Zero.Api にだけ見せる。</summary>
internal static class PatientNumberDoorOperator
{
    /// <summary>控えの数え落としを吸収する余り（6.3）。</summary>
    public const long Margin = 1000;

    /// <summary>戻した DB の本体よりこれ以上大きい答えは、打ち間違いでないかを、もう一度打たせて確かめる。</summary>
    public const long RetypeFrom = 100_000;

    /// <summary>受ける本体の上限。余りを足しても、その後に登録を続けても、患者番号として表せる範囲に収める。</summary>
    private const long MaxBody = long.MaxValue / 100;

    private const string BodySql = "SELECT last_body FROM patients.patient_number_counter WHERE tenant_id = @tenant";
    private const string AnyPatientSql = "SELECT EXISTS (SELECT 1 FROM patients.patient WHERE tenant_id = @tenant)";

    // 連番の行は、登録と同じ行ロックで順番に並ぶ。患者が1人もいない医療機関には行がないので、新しい本体で作る。大きくなる向きにしか変えない。
    private const string AdvanceSql = """
        INSERT INTO patients.patient_number_counter AS c (tenant_id, last_body) VALUES (@tenant, @body)
        ON CONFLICT (tenant_id) DO UPDATE SET last_body = excluded.last_body WHERE c.last_body < excluded.last_body
        """;

    private const string RecordSql = """
        INSERT INTO patients.patient_number_recovery
            (environment_event_id, tenant_id, previous_body, card_body, paper_body, previous_environment_body, new_body, confirmed_by)
        VALUES (@round, @tenant, @previous, @card, @paper, @environment, @new, @by)
        """;

    public static long BodyOf(PatientNumber number) => number.Value / 10;

    /// <summary>確かめてよいかを、問いを出す前に見て、この回と、今の連番の本体を返す。できなければ、何も変えずに断る。</summary>
    public static Task<(Guid Round, long LastBody)> PreviewAsync(string ownerConnectionString, TenantId tenant, CancellationToken cancellationToken) =>
        RunAsync(ownerConnectionString, tenant, async (unitOfWork, _) =>
        {
            var round = await RequireConfirmableAsync(unitOfWork, tenant, cancellationToken);
            var body = await ScalarAsync(unitOfWork, new NpgsqlCommand(BodySql), tenant, cancellationToken) as long? ?? 0;
            await unitOfWork.RollbackAsync(cancellationToken);
            return (round, body);
        }, cancellationToken);

    /// <summary>連番を進め、確かめの行と監査を1行ずつ残す。<paramref name="round"/> は答えたときの回で、変わっていれば断る。新しい本体を返す。</summary>
    public static Task<long> ConfirmAsync(string ownerConnectionString, TenantId tenant, Guid round, PatientNumberAnswers answers, string by, CancellationToken cancellationToken) =>
        RunAsync(ownerConnectionString, tenant, async (unitOfWork, audit) =>
        {
            var last = await ScalarAsync(unitOfWork, new NpgsqlCommand(BodySql + " FOR UPDATE"), tenant, cancellationToken) as long? ?? 0;
            if (await RequireConfirmableAsync(unitOfWork, tenant, cancellationToken) != round)
            {
                throw new InvalidOperationException("確かめている間に、--begin-recovery がもう一度動きました。何も変えていません。初めからやり直してください。");
            }

            if (answers.AllNone && (bool)(await ScalarAsync(unitOfWork, new NpgsqlCommand(AnyPatientSql), tenant, cancellationToken))!)
            {
                throw new InvalidOperationException(
                    "患者が登録されている医療機関では、3つとも「なし」にはできません。T の後に渡した番号が分からなければ、門を閉じたままにして、診察券や刷った紙を調べてください。何も変えていません。");
            }

            long?[] bodies = [Body(answers.Card), Body(answers.Paper), Body(answers.PreviousEnvironment)];
            var highest = bodies.Append(last).Max()!.Value;
            if (highest > MaxBody)
            {
                throw new InvalidOperationException("患者番号が大きすぎます。打ち間違いでないかを確かめてください。何も変えていません。");
            }

            var next = highest + Margin;
            await using (var advance = Bind(unitOfWork, new NpgsqlCommand(AdvanceSql), tenant))
            {
                advance.Parameters.AddWithValue("body", next);
                if (await advance.ExecuteNonQueryAsync(cancellationToken) != 1)
                {
                    throw new InvalidOperationException("確かめている間に、別の運用者が同じ医療機関を確かめました。何も変えていません。");
                }
            }

            await using (var record = Bind(unitOfWork, new NpgsqlCommand(RecordSql), tenant))
            {
                record.Parameters.AddWithValue("round", round);
                record.Parameters.AddWithValue("previous", last);
                AddBody(record, "card", bodies[0]);
                AddBody(record, "paper", bodies[1]);
                AddBody(record, "environment", bodies[2]);
                record.Parameters.AddWithValue("new", next);
                record.Parameters.AddWithValue("by", by);
                await record.ExecuteNonQueryAsync(cancellationToken);
            }

            audit.Record(new AuditEvent(AuditAction.RecoveryPatientNumberConfirmed, AuditOutcome.Succeeded) { Target = new AuditTarget(AuditTargetType.EnvironmentEvent, AuditTargetId.From(round)) });
            await unitOfWork.CommitAsync(cancellationToken);
            return next;
        }, cancellationToken);

    private static long? Body(PatientNumber? number) => number is { } n ? BodyOf(n) : null;

    private static void AddBody(NpgsqlCommand command, string name, long? body) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)body ?? DBNull.Value });

    private static async Task<Guid> RequireConfirmableAsync(IUnitOfWork unitOfWork, TenantId tenant, CancellationToken cancellationToken)
    {
        var (environment, open) = await PatientNumberDoor.ReadAsync(unitOfWork, tenant, cancellationToken);
        if (open)
        {
            throw new InvalidOperationException("この医療機関では、新しい患者をもう登録できます。何も変えていません。");
        }

        if (environment.Kind == TenantEnvironmentKind.Recovered && environment.RecoveredTo is null)
        {
            throw new RecoveryRequiredException(
                "戻した時点（T）が分からないままです。分かってから --begin-recovery をもう一度動かしてください（迷ったら、古いほうの時刻）。何も変えていません。");
        }

        return environment is { CanBeConfirmed: true, Round: { } round } ? round : throw new RecoveryRequiredException();
    }

    /// <summary>作業の単位の接続とトランザクションに結び付け、医療機関を渡す。文は呼び出し側で固定の文から作る（文字列で受けない）。</summary>
    private static NpgsqlCommand Bind(IUnitOfWork unitOfWork, NpgsqlCommand command, TenantId tenant)
    {
        command.Connection = (NpgsqlConnection)unitOfWork.Connection;
        command.Transaction = (NpgsqlTransaction)unitOfWork.Transaction;
        command.Parameters.AddWithValue("tenant", tenant.Value);
        return command;
    }

    private static async Task<object?> ScalarAsync(IUnitOfWork unitOfWork, NpgsqlCommand statement, TenantId tenant, CancellationToken cancellationToken)
    {
        await using var command = Bind(unitOfWork, statement, tenant);
        return await command.ExecuteScalarAsync(cancellationToken);
    }

    private static async Task<T> RunAsync<T>(string ownerConnectionString, TenantId tenant, Func<IUnitOfWork, IAuditRecorder, Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = ownerConnectionString })
            .Build();
        var registrations = new ServiceCollection();
        registrations.AddZeroKernel(configuration);
        registrations.AddAuditModule(); // 操作した者は system
        registrations.AddLogging();
        await using var services = registrations.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(cancellationToken);
        try
        {
            return await work(unitOfWork, scope.ServiceProvider.GetRequiredService<IAuditRecorder>());
        }
        catch (CommitOutcomeUnknownException ex)
        {
            throw new InvalidOperationException("DB との接続が切れて、変わったかどうかが分かりません。もう一度使うと、開いていれば「もう登録できます」と出ます。", ex);
        }
    }
}
