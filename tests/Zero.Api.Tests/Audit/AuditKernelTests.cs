using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Chain;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;

namespace Zero.Api.Tests.Audit;

/// <summary>
/// 連鎖の共通部品と作業の単位の細部の試験（docs/specs/audit-integrity-chain.md 8.2〜8.4、12節）。実装担当（#86）が足した。
/// 受入試験（qa）の ReferenceChain は実装とは別に書き写した並べ方なので、ここでは固定の値と突き合わせて、並べ方をうっかり変えたら落ちるようにする。
/// </summary>
public sealed class AuditKernelTests : AuditTestBase
{
    private static readonly TenantId FixedTenant = new(Guid.Parse("a0000000-0000-4000-8000-0000a1b2c3d4"));

    /// <summary>架空の値（uuid のバイト順、マイクロ秒、NULL、IPv6、日本語を含む）。</summary>
    private static IReadOnlyList<ChainField> FixedFields() => AuditChainFields.Of(
        new DateTimeOffset(2026, 12, 1, 9, 30, 15, TimeSpan.Zero).AddTicks(1_234_560), "staff", Guid.Parse("d1000000-0000-4000-8000-000000000001"),
        "record.confirmed", "succeeded", Guid.Parse("c1000000-0000-4000-8000-000000000001"), null, null, "referral", null,
        IPAddress.Parse("2001:db8::10"), Guid.Parse("f0000000-0000-4000-8000-000000000001"));

    [Fact]
    [Trait("Req", "NFR-017-3")]
    public void Chain_encoding_matches_fixed_test_vector()
    {
        // 設計メモ 8.4。並べ方を変えるときは format_version を上げ、この値も変える（レビューで見える）。
        var previous = ChainHash.From(Convert.FromHexString("00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff"));

        var hash = HashChain.ComputeEntryHash(ChainKind.Audit, FixedTenant, 42, previous, 1, FixedFields());

        Assert.Equal(FixedVector, hash.ToString());
        // 受入試験の書き写し（実装とは別に書いたもの）とも一致する
        var reference = ReferenceChain.ComputeHash("audit", FixedTenant.Value, 42, previous.ToArray(), 1, new AuditFields(
            new DateTimeOffset(2026, 12, 1, 9, 30, 15, TimeSpan.Zero).AddTicks(1_234_560), "staff", Guid.Parse("d1000000-0000-4000-8000-000000000001"),
            "record.confirmed", "succeeded", Guid.Parse("c1000000-0000-4000-8000-000000000001"), null, null, "referral", null,
            IPAddress.Parse("2001:db8::10"), Guid.Parse("f0000000-0000-4000-8000-000000000001")));
        Assert.Equal(FixedVector, Convert.ToHexStringLower(reference));
    }

    /// <summary>実装とは別に、Python の hashlib で 3.2節の並べ方を組み立てて計算した値（#86 で確かめた）。</summary>
    private const string FixedVector = "f352887420161e4237614b074e7268ccc42d5d52f9b5f3b2abbff9b2e1188f82";

    [Fact]
    [Trait("Req", "NFR-017-3")]
    public void Chain_encoding_changes_when_the_chain_kind_or_tenant_differs()
    {
        var a = HashChain.ComputeEntryHash(ChainKind.Audit, FixedTenant, 1, ChainHash.Zero, 1, FixedFields());
        var b = HashChain.ComputeEntryHash(ChainKind.Auth, FixedTenant, 1, ChainHash.Zero, 1, FixedFields());
        var c = HashChain.ComputeEntryHash(ChainKind.Audit, new TenantId(Guid.Parse("b0000000-0000-4000-8000-0000a1b2c3d4")), 1, ChainHash.Zero, 1, FixedFields());

        Assert.NotEqual(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    [Trait("Req", "NFR-017-3")]
    public void Chain_lock_key_is_stable_for_fixed_tenant_id()
    {
        // 設計メモ 8.3。末尾4バイト a1 b2 c3 d4 をビッグエンディアンの符号つき32ビットで読んだ値。プロセスや再起動で変わらない。
        Assert.Equal(unchecked((int)0xA1B2C3D4), HashChain.LockKey2(FixedTenant));
        Assert.Equal(-1582119980, HashChain.LockKey2(FixedTenant));
        Assert.Equal(0x5A430001, ChainKind.Audit.LockKey1);
        Assert.Equal(0x5A430002, ChainKind.Auth.LockKey1);
        Assert.Equal(0x5A430003, ChainKind.RecordVersion.LockKey1);
    }

    [Fact]
    [Trait("Req", "NFR-018-1")]
    public void Chain_rejects_a_time_finer_than_a_microsecond()
    {
        // アプリで作った時刻（100ナノ秒の精度）をそのまま使わない（3.2節）
        Assert.Throws<ArgumentException>(() => ChainField.Timestamp(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(1)));
    }

    [Fact(Timeout = 10_000)]
    [Trait("Req", "NFR-017-3")]
    public async Task Chain_verify_stops_at_the_anomaly_limit_when_one_record_jumps_far_ahead()
    {
        // 設計メモ 12.6。INSERT できる者が番号の大きく飛んだ記録を1件足しても、検証は異常の上限で数えるのをやめてすぐ返る。
        var first = HashChain.ComputeEntryHash(ChainKind.Audit, FixedTenant, 1, ChainHash.Zero, 1, FixedFields());
        const long farAhead = 1_000_000_000_000;
        var jumped = HashChain.ComputeEntryHash(ChainKind.Audit, FixedTenant, farAhead, first, 1, FixedFields());
        var records = new[]
        {
            new ChainRecord(1, 1, ChainHash.Zero, first, FixedFields()),
            new ChainRecord(farAhead, 1, first, jumped, FixedFields()),
        };

        var result = await Task.Run(() => HashChain.Verify(ChainKind.Audit, FixedTenant, records, [], farAhead), TestContext.Current.CancellationToken);

        Assert.True(result.Truncated);
        Assert.Equal(HashChain.MaxAnomalies, result.Anomalies.Count);
        Assert.All(result.Anomalies, a => Assert.Equal(ChainAnomalyKind.Gap, a.Kind));
        Assert.Equal(2, result.Anomalies[0].Sequence);
    }

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Recording_both_audit_and_auth_in_one_request_fails_before_writing()
    {
        // 設計メモ 8.2：1つの依頼に audit と auth の両方の記録を積むと、どちらの連鎖にも書く前に不具合として例外になる
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await using (var scope = Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await unitOfWork.BeginAsync(Ct);
            var recorder = scope.ServiceProvider.GetRequiredService<IAuditRecorder>();
            recorder.Record(new AuditEvent(AuditAction.LoginFailed, AuditOutcome.Failed));
            recorder.Record(new AuditEvent(AuditAction.AuditViewed, AuditOutcome.Succeeded));

            await Assert.ThrowsAsync<InvalidOperationException>(() => unitOfWork.CommitAsync(Ct));
        }

        Assert.Empty(await ReadEntriesAsync(tenant));
    }

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Rolled_back_records_are_not_carried_into_the_next_transaction_of_the_same_request()
    {
        // Npgsql はトランザクションの入れ物を使い回す。取り消したトランザクションで積んだ記録が、次のトランザクションのコミットで書かれないこと
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await using (var scope = Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var recorder = scope.ServiceProvider.GetRequiredService<IAuditRecorder>();
            await unitOfWork.BeginAsync(Ct);
            recorder.Record(new AuditEvent(AuditAction.AuditExported, AuditOutcome.Succeeded));
            await unitOfWork.RollbackAsync(Ct);

            await unitOfWork.BeginAsync(Ct);
            recorder.Record(new AuditEvent(AuditAction.AuditViewed, AuditOutcome.Succeeded));
            await unitOfWork.CommitAsync(Ct);
        }

        var entry = Assert.Single(await ReadEntriesAsync(tenant));
        Assert.Equal(AuditActions.AuditViewed, entry.Fields.Action);
        Assert.Equal(1, entry.Seq);
    }

    [Fact]
    [Trait("Req", "REQ-702-2")]
    public async Task Req702_2_Denial_of_opening_without_a_reason_is_recorded_even_when_the_caller_token_is_already_cancelled()
    {
        // セキュリティレビュー R-1：呼び出し側が RequestAborted を渡しても、送ってすぐ接続を切るだけで拒否の記録を避けられない
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAdminAsync(tenant);
        using (var set = await PutSettingAsync(admin, AuditApi.AccessReasonRequiredSetting, true))
        {
            Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        }

        await using (var scope = Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            await unitOfWork.BeginAsync(Ct);
            using var aborted = new CancellationTokenSource();
            await aborted.CancelAsync();

            var decision = await scope.ServiceProvider.GetRequiredService<IPatientAccessAudit>().OpenAsync(PatientId.From(PatientP3), false, null, aborted.Token);

            Assert.Equal(PatientOpenDecision.ReasonRequired, decision);
        }

        var denied = Assert.Single(await EntriesOfActionAsync(tenant, AuditActions.PatientViewedWithoutAppointment));
        Assert.Equal("denied", denied.Fields.Outcome);
        Assert.Equal(PatientP3, denied.Fields.Patient);
    }

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Recording_outside_a_transaction_is_refused()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);

        Assert.Throws<InvalidOperationException>(() =>
            scope.ServiceProvider.GetRequiredService<IAuditRecorder>().Record(new AuditEvent(AuditAction.AuditViewed, AuditOutcome.Succeeded)));
    }

    [Fact]
    [Trait("Req", "REQ-704-5")]
    public async Task Output_without_a_purpose_is_refused_by_the_recorder_itself()
    {
        // 探り口（試験）だけでなく、記録の側も目的のない出力を受け付けない（REQ-704 の5）
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(Ct);

        Assert.Throws<ArgumentException>(() => scope.ServiceProvider.GetRequiredService<IAuditRecorder>().Record(
            new AuditEvent(AuditAction.OutputPrinted, AuditOutcome.Succeeded) { Patient = PatientId.From(PatientP1) }));
    }

    [Theory]
    [Trait("Req", "NFR-016-3")]
    [InlineData("55P03", 503, ProblemTypes.TemporarilyUnavailable)] // lock_timeout
    [InlineData("40P01", 503, ProblemTypes.TemporarilyUnavailable)] // デッドロック
    [InlineData("08006", 503, ProblemTypes.TemporarilyUnavailable)] // 接続の失敗
    [InlineData("42501", 500, ProblemTypes.InternalError)] // 権限不足（設定の誤り。繰り返しても直らない）
    [InlineData("23505", 500, ProblemTypes.InternalError)] // 番号の一意制約の違反（手順の誤り。自動で再試行しない）
    [InlineData("23514", 500, ProblemTypes.InternalError)] // CHECK 違反
    public void Database_failures_are_classified_as_in_the_design_memo(string sqlState, int status, string type)
    {
        var (actualStatus, actualType, _) = DatabaseFailureExceptionHandler.Classify(new PostgresException("試験", "ERROR", "ERROR", sqlState));

        Assert.Equal(status, actualStatus);
        Assert.Equal(type, actualType);
    }

    /// <summary>EF Core は読み・保存の一時的な失敗を InvalidOperationException に包む（#1515）。中の DB の失敗で分ける。</summary>
    [Theory]
    [Trait("Req", "NFR-016-3")]
    [InlineData("55P03", false, 503, ProblemTypes.TemporarilyUnavailable)] // 読みのロック待ちの時間切れ
    [InlineData("55P03", true, 503, ProblemTypes.TemporarilyUnavailable)] // 保存のとき（二重の包み）
    [InlineData("40P01", true, 503, ProblemTypes.TemporarilyUnavailable)]
    [InlineData("08006", false, 503, ProblemTypes.TemporarilyUnavailable)]
    [InlineData("42501", false, 500, ProblemTypes.InternalError)]
    [InlineData("23505", true, 500, ProblemTypes.InternalError)]
    public void Wrapped_database_failures_are_classified_by_the_failure_inside(string sqlState, bool whileSaving, int status, string type)
    {
        Exception inner = new PostgresException("試験", "ERROR", "ERROR", sqlState);
        if (whileSaving) inner = new DbUpdateException("試験", inner);

        var (actualStatus, actualType, _) = DatabaseFailureExceptionHandler.Classify(new InvalidOperationException("試験", inner));

        Assert.Equal(status, actualStatus);
        Assert.Equal(type, actualType);
    }

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public void A_wrapped_disconnection_is_503_and_other_invalid_operations_stay_500()
    {
        Assert.Equal(503, DatabaseFailureExceptionHandler.Classify(new InvalidOperationException("試験", new NpgsqlException("切断（試験）"))).Status);
        Assert.Equal(503, DatabaseFailureExceptionHandler.Classify(new InvalidOperationException("試験", new TimeoutException())).Status);
        Assert.Equal(500, DatabaseFailureExceptionHandler.Classify(new InvalidOperationException("試験")).Status);
        Assert.Equal(500, DatabaseFailureExceptionHandler.Classify(new InvalidOperationException("試験", new ArgumentException("試験"))).Status);
        Assert.Equal(500, DatabaseFailureExceptionHandler.Classify(new InvalidOperationException("試験", new DbUpdateException("試験"))).Status);
    }

    /// <summary>500 の原因の型は、アプリのログに残る。例外の文言・DB の詳細（患者の値が入りうる）は出さない（#1424）。</summary>
    [Fact]
    [Trait("Issue", "1424")]
    public async Task A_500_leaves_the_exception_types_in_the_log_without_messages_or_the_request_path()
    {
        const string Secret = "架空の秘密の目印";
        using var sink = new LogSink();
        using var factory = LoggerFactory.Create(b => b.AddProvider(sink));
        var handler = new DatabaseFailureExceptionHandler(factory.CreateLogger<DatabaseFailureExceptionHandler>());
        var context = new DefaultHttpContext { TraceIdentifier = "trace-1424" };
        context.Request.Path = $"/api/patients/{Secret}";
        context.Response.Body = new MemoryStream();
        var postgres = new PostgresException(Secret, "ERROR", "ERROR", "23514", detail: Secret);
        var exception = new InvalidOperationException(Secret, new DbUpdateException(Secret, postgres));
        exception.Data["patient"] = Secret;

        Assert.True(await handler.TryHandleAsync(context, exception, Ct));

        var line = Assert.Single(sink.Lines);
        Assert.Contains("trace-1424", line, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException", line, StringComparison.Ordinal);
        Assert.Contains("Microsoft.EntityFrameworkCore.DbUpdateException", line, StringComparison.Ordinal);
        Assert.Contains("Npgsql.PostgresException SQLSTATE=23514", line, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, line, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public void Commit_outcome_unknown_is_classified_distinctly()
    {
        var (status, type, _) = DatabaseFailureExceptionHandler.Classify(new CommitOutcomeUnknownException());
        var (_, transientType, _) = DatabaseFailureExceptionHandler.Classify(new NpgsqlException("切断（試験）"));

        Assert.Equal(503, status);
        Assert.Equal(ProblemTypes.CommitOutcomeUnknown, type);
        Assert.Equal(ProblemTypes.TemporarilyUnavailable, transientType);
    }
}
