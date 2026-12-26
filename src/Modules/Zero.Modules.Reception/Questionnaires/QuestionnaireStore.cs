using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Reception.Questionnaires;

/// <summary>
/// 問診の表（docs/specs/questionnaire-intake.md 5節）の読み書き。作業の単位の接続とトランザクションで SQL を送る（EF のモデルに載せない）。
/// 医療機関は行単位のセキュリティで分け、INSERT の tenant_id はいまの医療機関から入れる（WITH CHECK も別の医療機関の行を拒む）。
/// 呼び出し元が渡す SQL は、このフォルダの中の定数の文字列だけ。値はパラメータで渡す。
/// </summary>
internal sealed class QuestionnaireStore(IUnitOfWork unitOfWork, ITenantContext tenant)
{
    public Guid Tenant => tenant.Required.Value;

    public IUnitOfWork UnitOfWork => unitOfWork;

    // 呼び出し元は SQL を new NpgsqlCommand(<文字列リテラル>) で作って渡す（BillingAutomationStore と同じ形）。SQL の文字列は呼び出しの場所で
    // 定数になり、定数でない SQL を渡せば呼び出しの場所で CA2100 が止める（このクラスで CA2100 を抑制しない）。ここでは接続・トランザクション・値を付けるだけ。
    private NpgsqlCommand Prepare(NpgsqlCommand command, (string Name, object? Value)[] parameters)
    {
        command.Connection = (NpgsqlConnection)unitOfWork.Connection;
        command.Transaction = (NpgsqlTransaction)unitOfWork.Transaction;
        command.Parameters.AddWithValue("t", Tenant);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    public async Task<int> ExecuteAsync(NpgsqlCommand sql, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var command = Prepare(sql, parameters);
        return await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<T?> ScalarAsync<T>(NpgsqlCommand sql, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var command = Prepare(sql, parameters);
        var value = await command.ExecuteScalarAsync(ct);
        // Npgsql の ExecuteScalar は timestamptz を DateTime（UTC）で返すので、DateTimeOffset を求められたら変える。
        return value switch
        {
            null or DBNull => default,
            DateTime time when typeof(T) == typeof(DateTimeOffset) || typeof(T) == typeof(DateTimeOffset?) => (T)(object)new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)),
            _ => (T)value,
        };
    }

    public async Task<List<T>> RowsAsync<T>(NpgsqlCommand sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var command = Prepare(sql, parameters);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var list = new List<T>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(map(reader));
        }

        return list;
    }

    public async Task<T?> RowAsync<T>(NpgsqlCommand sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params (string Name, object? Value)[] parameters)
        where T : class =>
        (await RowsAsync(sql, map, ct, parameters)).FirstOrDefault();

    // ---- 共通の読み ----

    /// <summary>問診の状態の行を FOR UPDATE でロックして、今の変更の番号を返す（見えなければ null）。</summary>
    public Task<int?> LockStateAsync(Guid questionnaire, CancellationToken ct) =>
        ScalarAsync<int?>(new NpgsqlCommand("SELECT last_change_number FROM reception.questionnaire_state WHERE questionnaire_id = @q FOR UPDATE"), ct, ("q", questionnaire));

    /// <summary>今の変更の番号（ロックしない）。</summary>
    public Task<int?> ChangeNumberAsync(Guid questionnaire, CancellationToken ct) =>
        ScalarAsync<int?>(new NpgsqlCommand("SELECT last_change_number FROM reception.questionnaire_state WHERE questionnaire_id = @q"), ct, ("q", questionnaire));

    /// <summary>
    /// 問診の今の変更の番号。結び付けと必ず同じ文で読む：別の文で読むと、その間に「取消 → 別の患者への結び付け直し → 入力」が確定したとき、
    /// 別の患者の受付で書いた版が、前の患者の読みに出る（HZ-605・HZ-623。PR #1213 のセキュリティ P1）。
    /// </summary>
    private const string LastChangeOfLink =
        "COALESCE((SELECT s.last_change_number FROM reception.questionnaire_state s WHERE s.tenant_id = l.tenant_id AND s.questionnaire_id = l.questionnaire_id), l.change_number)";

    private const string LinkColumns = "l.id, l.questionnaire_id, l.link_number, l.change_number, l.encounter_id, l.patient_id, l.linked_by, l.linked_at, " + LastChangeOfLink;

    private static LinkRow ReadLink(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetGuid(1), r.GetInt32(2), r.GetInt32(3), r.GetGuid(4), r.GetGuid(5), r.GetGuid(6), r.GetFieldValue<DateTimeOffset>(7), r.GetInt32(8));

    /// <summary>結び付いていない問診の今の変更の番号（結び付いている・見えなければ null）。結び付いていないことと番号を、同じ文で確かめる。</summary>
    public Task<int?> UnlinkedChangeNumberAsync(Guid questionnaire, CancellationToken ct) =>
        ScalarAsync<int?>(new NpgsqlCommand("""
            SELECT s.last_change_number FROM reception.questionnaire_state s
            WHERE s.questionnaire_id = @q AND NOT EXISTS (
              SELECT 1 FROM reception.questionnaire_link l WHERE l.tenant_id = s.tenant_id AND l.questionnaire_id = s.questionnaire_id
                AND NOT EXISTS (SELECT 1 FROM reception.questionnaire_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id))
            """), ct, ("q", questionnaire));

    /// <summary>今の結び付け（取消のない結び付け。0か1）。</summary>
    public Task<LinkRow?> CurrentLinkAsync(Guid questionnaire, CancellationToken ct) =>
        RowAsync(new NpgsqlCommand($"""
            SELECT {LinkColumns} FROM reception.questionnaire_link l
            WHERE l.questionnaire_id = @q AND NOT EXISTS (SELECT 1 FROM reception.questionnaire_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            """), ReadLink, ct, ("q", questionnaire));

    /// <summary>受付に今結び付いている問診（生きている問診）。</summary>
    public Task<LinkRow?> LiveLinkOnEncounterAsync(Guid encounter, CancellationToken ct) =>
        RowAsync(new NpgsqlCommand($"""
            SELECT {LinkColumns} FROM reception.questionnaire_link l
            WHERE l.encounter_id = @e AND NOT EXISTS (SELECT 1 FROM reception.questionnaire_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            ORDER BY l.linked_at, l.id LIMIT 1
            """), ReadLink, ct, ("e", encounter));

    /// <summary>
    /// この問診が、その受付・患者の組から取り消されたことがあるか（前の結び付けに取消の行がある）。今の結び付けが別の受付にあるとき、
    /// 前の受付の画面からの操作を「取り違え」でなく「取り消された問診」（409 questionnaire-unlinked）として答えるために使う（6.1・9節）。
    /// </summary>
    public async Task<bool> WasUnlinkedFromAsync(Guid questionnaire, Guid encounter, Guid patient, CancellationToken ct) =>
        await ScalarAsync<bool>(new NpgsqlCommand("""
            SELECT EXISTS (SELECT 1 FROM reception.questionnaire_unlink u WHERE u.questionnaire_id = @q AND u.encounter_id = @e AND u.patient_id = @p)
            """), ct, ("q", questionnaire), ("e", encounter), ("p", patient));

    /// <summary>
    /// 変更の行を足し、状態の番号を進める（5.2）。変更の時刻を返す。時刻は、受付と状態の行のロックを取った後の clock_timestamp() にする
    /// （16節の12の (a)。トランザクションを始めた時刻 now() だと、受付のロックを待つ間に先にコミットした診察の開始・記録の確定より前の時刻になり、
    /// 診察の後の変更を changeTiming = none と読み違える。ロックの後の時刻は、先にコミットした遷移の時刻より必ず後になる）。
    /// 呼び出し元は、どれも 6.0 の手順でロックを取った後に呼ぶ。
    /// </summary>
    public async Task<DateTimeOffset> AddChangeAsync(Guid questionnaire, int number, string kind, Guid by, CancellationToken ct)
    {
        var at = await ScalarAsync<DateTimeOffset>(new NpgsqlCommand("""
            INSERT INTO reception.questionnaire_change (tenant_id, questionnaire_id, change_number, previous_change_number, kind, changed_by, changed_at)
            VALUES (@t, @q, @n, @p, @k, @by, clock_timestamp()) RETURNING changed_at
            """), ct, ("q", questionnaire), ("n", number), ("p", number == 1 ? null : number - 1), ("k", kind), ("by", by));
        if (number > 1)
        {
            await ExecuteAsync(new NpgsqlCommand("UPDATE reception.questionnaire_state SET last_change_number = @n WHERE questionnaire_id = @q"), ct, ("q", questionnaire), ("n", number));
        }

        return at;
    }

    /// <summary>生きている画像（取り除いていない画像）の数。</summary>
    public async Task<long> LiveImageCountAsync(Guid questionnaire, CancellationToken ct) =>
        await ScalarAsync<long>(new NpgsqlCommand("""
            SELECT count(*) FROM reception.questionnaire_image i
            WHERE i.questionnaire_id = @q AND NOT EXISTS (SELECT 1 FROM reception.questionnaire_image_removal r WHERE r.tenant_id = i.tenant_id AND r.image_id = i.id)
            """), ct, ("q", questionnaire));

    /// <summary>受付の患者と状態（ロックしない読み。見えなければ null）。</summary>
    public Task<EncounterBrief?> EncounterAsync(Guid encounter, CancellationToken ct) =>
        RowAsync(new NpgsqlCommand("""
            SELECT e.patient_id, s.status, e.service_date FROM reception.encounter e JOIN reception.encounter_state s ON s.tenant_id = e.tenant_id AND s.encounter_id = e.id
            WHERE e.id = @e
            """), r => new EncounterBrief(r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateOnly>(2)), ct, ("e", encounter));
}

/// <summary>結び付け。ChangeNumber は結び付けた変更の番号、LastChange は結び付けと同じ文で読んだ、問診の今の変更の番号。</summary>
internal sealed record LinkRow(
    Guid Id, Guid QuestionnaireId, int LinkNumber, int ChangeNumber, Guid EncounterId, Guid PatientId, Guid LinkedBy, DateTimeOffset LinkedAt, int LastChange);

internal sealed record EncounterBrief(Guid PatientId, string Status, DateOnly ServiceDate);
