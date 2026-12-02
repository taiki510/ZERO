using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;

namespace Zero.Api.Tests.Audit;

// 業務の操作の記録と監査ログ（#86、リスクA）の受入テストの共通部分。実装より先に、実装者とは別に書いている（qa）。
// 正本：docs/specs/audit-integrity-chain.md（以下「設計メモ」）、ADR-0012、REQ-704・REQ-702・NFR-016〜019。
// 実装がまだないので、設計メモに書かれていない部分は次の入れ物に閉じ込めた。実装担当は、ここだけを直せば本体の試験が動く。
//   1. AuditApi：検索・検証・出力のAPIのパスと本文の形（設計メモ 5節は「T-14 で決める」としか書いていない）
//   2. AuditActions：操作の種類の符号（設計メモ 3.1 の「一覧は T-14 で決める」。例の patient.viewed と audit.chain_verified だけが書かれている）
//   3. AuditTestBase の「接ぎ目」（MapAuditProbes など）：患者・受付のモジュールはまだ無いので、監査を使う探り口をテストのホストに足す
// 表の名前と列は設計メモ 3.1・3.3 のとおり（実在する前提で SQL を直接書く）。ハッシュ値の並べ方は設計メモ 3.2 を、実装とは別に
// ReferenceChain に書き写した（実装の部品は呼ばない）。
// 架空のデータだけを使う（試験 太郎、kakuu-01 など）。乱数は使わず、同じデータが毎回作れる。
// 実装担当（#86）が埋めたこと：入れ物の値は仮定のまま実装した（Logout の符号だけ session.logout に変えた）。接ぎ目は下の
// MapAuditProbes・RegisterAppointmentAsync・CallWriteProbeWithDisconnectAfterCommitAsync で、監査のモジュールの公開の型
// （IAuditRecorder・IPatientAccessAudit・IUnitOfWork）だけを使い、患者・受付のモジュールの代わりをする。

/// <summary>検索・検証・出力のAPIの形（仮定。T-14 の実装で確定したら、ここだけを直す）。</summary>
public static class AuditApi
{
    /// <summary>GET。クエリ：patientId、staffId（利用者のID）、from、to（ISO 8601）、action、kind（audit か auth。既定 audit）。応答 { items: [...], total }。</summary>
    public const string Search = "/api/admin/audit";

    /// <summary>GET。Search と同じ条件。応答は CSV か JSON の本文（患者情報の中身を含まない）。</summary>
    public const string Export = "/api/admin/audit/export";

    /// <summary>POST { kind }。応答 { anomalies: [{ seq, kind }], checkpointSeq }。異常がなければ checkpointSeq に要約値の番号が入る（設計メモ 3.3・5節）。</summary>
    public const string Verify = "/api/admin/audit/verify";

    /// <summary>GET。クエリ：rule（after_hours・bulk_view）、from、to。応答 { items: [...] }。条件に当たった記録。</summary>
    public const string Screening = "/api/admin/audit/screening";

    /// <summary>試験用の探り口（接ぎ目 MapAuditProbes で足す）。POST。本文 { patientId, targetType, targetId, purpose?, patientName? }。</summary>
    public static string ProbeWrite(string action) => $"/api/test-audit/write/{action}";

    /// <summary>試験用の探り口。GET。患者を開く。成功すると本文に <see cref="AuditTestBase.FictionalPatientNameForView"/> を含む。</summary>
    public static string ProbeView(Guid patientId, string? accessReason = null) =>
        $"/api/test-audit/view/{patientId}" + (accessReason is null ? string.Empty : "?accessReason=" + Uri.EscapeDataString(accessReason));

    /// <summary>設定のキー（仮定。値は決めていない。OQ-16）。試験は架空の設定例を入れる。</summary>
    public const string AfterHoursSetting = "audit.screening.after_hours";

    public const string BulkViewSetting = "audit.screening.bulk_view";

    public const string AccessReasonRequiredSetting = "audit.access_reason_required";
}

/// <summary>操作の種類の符号（仮定。設計メモ 3.1：安定した英字の符号。T-14 の一覧で確定したら、ここだけを直す）。</summary>
public static class AuditActions
{
    public const string PatientViewed = "patient.viewed"; // 設計メモ 3.1 の例
    public const string PatientViewedWithoutAppointment = "patient.viewed_without_appointment";
    public const string ChainVerified = "audit.chain_verified"; // 設計メモ 5節
    public const string AuditViewed = "audit.viewed"; // NFR-017 の2：閲覧したこと自体
    public const string AuditExported = "audit.exported";
    public const string AuthorizationDenied = "authorization.denied";
    public const string StaffRolesChanged = "staff.roles_changed";

    // 認証の出来事（#83 の access.auth_event の符号をそのまま引き継ぐ前提）
    public const string LoginSucceeded = "login.succeeded";
    public const string LoginFailed = "login.failed";
    public const string Logout = "session.logout"; // #86 で決めた符号（access.auth_event の logout とは別。設計メモ 12節）
    public const string PasswordReset = "password.reset";
    public const string SecondFactorEnrol = "second_factor.enrol";
    public const string SecondFactorReplace = "second_factor.replace";
    public const string SecondFactorRemove = "second_factor.remove";
    public const string AccountUnlock = "account.unlock";

    /// <summary>REQ-704 の1・NFR-016 の2に挙がる業務の操作（符号は仮定）。</summary>
    public static readonly IReadOnlyList<string> BusinessOperations =
    [
        "record.created", "record.updated", "record.confirmed", "record.corrected", "record.cancelled",
        "order.confirmed", "prescription.printed", "billing.sent", "result.linked", "output.printed", "data.exported",
    ];
}

public sealed record Anomaly(long Seq, string Kind);

/// <summary>監査の記録の1行のうち、ハッシュ値の対象の項目（設計メモ 3.1）。</summary>
public sealed record AuditFields(
    DateTimeOffset At, string ActorKind, Guid? Actor, string Action, string Outcome, Guid? Patient,
    string? TargetType, Guid? Target, string? Purpose, string? AccessReason, IPAddress? Client, Guid Correlation);

public sealed record StoredEntry(Guid TenantId, string Kind, long Seq, Guid EntryId, AuditFields Fields, byte[] PrevHash, byte[] EntryHash, string RowText);

/// <summary>設計メモ 3.2 の並べ方を、実装とは別に書き写したもの。曖昧な点は、書いたとおりに解釈した（最終報告に載せた）。</summary>
public static class ReferenceChain
{
    public static readonly byte[] Zero32 = new byte[32];

    /// <summary>設計メモ 4節「ロックのキー」の key1。</summary>
    public static int LockKey1(string kind) => kind switch
    {
        "audit" => 0x5A430001,
        "auth" => 0x5A430002,
        "record_version" => 0x5A430003,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>設計メモ 4節：医療機関IDの RFC 4122 のバイト順の末尾4バイトを、ビッグエンディアンの符号つき32ビットで読む。</summary>
    public static int LockKey2(Guid tenant)
    {
        Span<byte> bytes = stackalloc byte[16];
        tenant.TryWriteBytes(bytes, bigEndian: true, out _);
        return BinaryPrimitives.ReadInt32BigEndian(bytes[12..]);
    }

    public static byte[] ComputeHash(string kind, Guid tenant, long seq, byte[] prev, short version, AuditFields f)
    {
        using var stream = new MemoryStream();
        stream.Write("ZERO-CHAIN"u8);
        Span<byte> two = stackalloc byte[2];
        BinaryPrimitives.WriteInt16BigEndian(two, version);
        stream.Write(two);
        Field(stream, Encoding.UTF8.GetBytes(kind));
        Field(stream, Uuid(tenant));
        Field(stream, Int64(seq));
        Field(stream, prev);
        Field(stream, Int64((f.At.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10)); // マイクロ秒。DBから読んだ値を渡す
        Field(stream, Text(f.ActorKind));
        Field(stream, f.Actor is { } a ? Uuid(a) : null);
        Field(stream, Text(f.Action));
        Field(stream, Text(f.Outcome));
        Field(stream, f.Patient is { } p ? Uuid(p) : null);
        Field(stream, f.TargetType is null ? null : Text(f.TargetType));
        Field(stream, f.Target is { } t ? Uuid(t) : null);
        Field(stream, f.Purpose is null ? null : Text(f.Purpose));
        Field(stream, f.AccessReason is null ? null : Text(f.AccessReason));
        Field(stream, f.Client?.GetAddressBytes());
        Field(stream, Uuid(f.Correlation));
        return SHA256.HashData(stream.ToArray());
    }

    private static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

    private static byte[] Uuid(Guid g)
    {
        var bytes = new byte[16];
        g.TryWriteBytes(bytes, bigEndian: true, out _);
        return bytes;
    }

    private static byte[] Int64(long v)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, v);
        return bytes;
    }

    private static void Field(MemoryStream stream, byte[]? content)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, content is null ? 0xFFFFFFFF : (uint)content.Length);
        stream.Write(length);
        if (content is not null)
        {
            stream.Write(content);
        }
    }
}

/// <summary>
/// 監査の試験の土台。接ぎ目（virtual）は #86 の実装で埋める。
/// DBの直接の読み書き（記録の準備・改ざん）は、行単位のセキュリティを越える管理用の接続で行う（設計メモ 8節は所有者の利用者としているが、
/// 医療機関IDの付け替えの試験は行単位のセキュリティの下では書けないため。アプリの実行用の利用者ではない、という趣旨は同じ）。
/// </summary>
public abstract class AuditTestBase : AuthzTestBase
{
    /// <summary>探り口の ProbeView が成功したときだけ本文に入る、架空の患者の名前。監査・ログ・検索の結果に出ないことの確認に使う。</summary>
    public const string FictionalPatientNameForView = "試験 次郎（架空の患者・閲覧）";

    protected static readonly Guid PatientP1 = Guid.Parse("c1000000-0000-4000-8000-000000000001");
    protected static readonly Guid PatientP2 = Guid.Parse("c2000000-0000-4000-8000-000000000002");
    protected static readonly Guid PatientP3 = Guid.Parse("c3000000-0000-4000-8000-000000000003");
    protected static readonly Guid Actor1 = Guid.Parse("d1000000-0000-4000-8000-000000000001");
    protected static readonly Guid Actor2 = Guid.Parse("d2000000-0000-4000-8000-000000000002");
    protected static readonly DateTimeOffset Base = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>監査を使う探り口をテストのホストに足す試験だけが true にする。</summary>
    protected virtual bool UsesAuditProbes => false;

    /// <summary>その日に受付がある患者（医療機関・患者・日）。受付のモジュールの代わり。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Tenant, Guid Patient, DateOnly Day), bool> _appointments = new();

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        if (UsesAuditProbes)
        {
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<IStartupFilter>(new AuditProbeFilter(this));
                services.AddSingleton<Zero.Kernel.Data.TransactionCommitter, DisconnectAfterCommit>();
            });
        }
    }

    /// <summary>
    /// COMMIT を送って成功した直後に、接続が切れたときと同じ例外（サーバーの応答でない NpgsqlException）を出す差し替え。
    /// 探り口が <see cref="Armed"/> を立てた要求のコミットだけに効く（ほかの要求・セッションの確認のコミットには効かない）。
    /// </summary>
    private sealed class DisconnectAfterCommit : Zero.Kernel.Data.TransactionCommitter
    {
        public static readonly AsyncLocal<bool> Armed = new();

        public override async Task CommitAsync(NpgsqlTransaction transaction, CancellationToken cancellationToken)
        {
            await base.CommitAsync(transaction, cancellationToken);
            if (Armed.Value)
            {
                throw new NpgsqlException("試験：COMMIT の後に接続が切れた", new IOException("接続が切れた（試験）"));
            }
        }
    }

    private sealed class AuditProbeFilter(AuditTestBase test) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.UseEndpoints(endpoints => test.MapAuditProbes(endpoints));
        };
    }

    // ---- 接ぎ目（#86 の実装で埋めた） ----

    /// <summary>
    /// 監査を使う探り口を足す。実装の IAuditRecorder（設計メモ 5節）を使い、作業の単位のコミットの後に応答する形で作る。
    /// 契約：
    ///  - POST ProbeWrite(action)：認証済みの職員が呼ぶ。本文の patientId・targetType・targetId・purpose を監査の依頼にして積み、
    ///    purpose が要る操作（output.printed・data.exported）で purpose がなければ 400（成功の記録は残さない）。成功で 200。
    ///  - GET ProbeView(patientId, accessReason)：患者を開く。受付の有無で action を patient.viewed か patient.viewed_without_appointment に決め
    ///    （受付は接ぎ目 RegisterAppointmentAsync が作る）、記録に失敗したら本文に患者情報を入れない。成功したら本文に
    ///    <see cref="FictionalPatientNameForView"/> を含める。
    /// </summary>
    protected virtual void MapAuditProbes(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/test-audit/write/{action}", (string action, System.Text.Json.JsonElement body, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
            WriteProbeAsync(action, body, unitOfWork, recorder, disconnectAfterCommit: false, ct));
        endpoints.MapPost("/api/test-audit/write-disconnect/{action}", (string action, System.Text.Json.JsonElement body, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct) =>
            WriteProbeAsync(action, body, unitOfWork, recorder, disconnectAfterCommit: true, ct));
        endpoints.MapGet("/api/test-audit/view/{patientId}", ViewProbeAsync);
    }

    /// <summary>業務の書き込みの代わり。監査の依頼を積んで、作業の単位をコミットしてから応答する。</summary>
    private static async Task<IResult> WriteProbeAsync(string action, System.Text.Json.JsonElement body, IUnitOfWork unitOfWork, IAuditRecorder recorder, bool disconnectAfterCommit, CancellationToken ct)
    {
        if (AuditAction.Find(action) is not { } auditAction)
        {
            return Results.NotFound();
        }

        string? Text(string name) => body.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
        if (!PatientId.TryParse(Text("patientId"), out var patient))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["patientId"] = ["患者IDが要ります。"] });
        }

        OutputPurpose? purpose = null;
        if (!string.IsNullOrEmpty(Text("purpose")))
        {
            if (!OutputPurpose.TryParse(Text("purpose"), out var parsed))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["purpose"] = ["出力の目的は一覧から選んでください。"] });
            }

            purpose = parsed;
        }

        if (auditAction.RequiresPurpose && purpose is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["purpose"] = ["出力の目的を選んでください。"] });
        }

        var target = Guid.TryParse(Text("targetId"), out var targetId) && targetId != Guid.Empty ? AuditTarget.OfRecord(new AuditTargetId(targetId)) : null;
        await unitOfWork.BeginAsync(ct);
        recorder.Record(new AuditEvent(auditAction, AuditOutcome.Succeeded) { Patient = patient, Target = target, Purpose = purpose });
        DisconnectAfterCommit.Armed.Value = disconnectAfterCommit;
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { saved = true });
    }

    /// <summary>患者を開く API の代わり。受付の有無を渡して監査の判断を受け、コミットに成功してから患者情報（架空）を返す。</summary>
    private async Task<IResult> ViewProbeAsync(string patientId, string? accessReason, IUnitOfWork unitOfWork, ITenantContext tenant, IPatientAccessAudit access, CancellationToken ct)
    {
        if (!PatientId.TryParse(patientId, out var patient))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["patientId"] = ["患者IDの形式が正しくありません。"] });
        }

        await unitOfWork.BeginAsync(ct);
        var hasAppointment = _appointments.ContainsKey((tenant.Required.Value, patient.Value, DateOnly.FromDateTime(DateTime.UtcNow)));
        switch (await access.OpenAsync(patient, hasAppointment, accessReason, ct))
        {
            case PatientOpenDecision.InvalidReason:
                return Results.Problem(title: "開く理由は一覧から選んでください。", statusCode: StatusCodes.Status400BadRequest);
            case PatientOpenDecision.ReasonRequired:
                return Results.Problem(title: "受付のない患者を開くには、理由を選んでください。", statusCode: StatusCodes.Status400BadRequest);
        }

        var view = new { name = FictionalPatientNameForView }; // 患者情報を読む（架空）。応答はコミットの後に返す
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(view);
    }

    /// <summary>その日に受付がある患者を作る（受付のモジュールはまだ無い。REQ-702 の1・2）。</summary>
    protected virtual Task RegisterAppointmentAsync(TestTenant tenant, Guid patientId, DateOnly day)
    {
        _appointments[(tenant.Id, patientId, day)] = true;
        return Task.CompletedTask;
    }

    /// <summary>作業の単位のコミットの直後に接続の切断を起こす差し替えを入れて、書き込みの探り口を呼ぶ（設計メモ 8.2 の Commit_outcome_unknown）。</summary>
    protected virtual Task<HttpResponseMessage> CallWriteProbeWithDisconnectAfterCommitAsync(Browser browser, string action, object body) =>
        browser.PostAsync($"/api/test-audit/write-disconnect/{action}", body);

    // ---- DB の直接の読み書き ----

    protected async Task<NpgsqlConnection> OpenAdminAsync()
    {
        var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    protected async Task ExecuteAdminAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAdminAsync();
        await using var command = new NpgsqlCommand(sql, connection); // SQL は呼び出し側の定数だけ。値はパラメータで渡す
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(Ct);
    }

    protected async Task<T?> ScalarAdminAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAdminAsync();
        await using var command = new NpgsqlCommand(sql, connection); // SQL は呼び出し側の定数だけ。値はパラメータで渡す
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync(Ct);
        // Npgsql は timestamptz を DateTime（協定世界時）で返す。DateTimeOffset を求められたら、そのまま時差0で包む
        return result switch
        {
            null or DBNull => default,
            DateTime utc when typeof(T) == typeof(DateTimeOffset) => (T)(object)new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)),
            _ => (T)result,
        };
    }

    /// <summary>利用者IDの文字列（ログインID）から、利用者のID（uuid）を引く。</summary>
    protected async Task<Guid> UserGuidAsync(string loginId) =>
        await ScalarAdminAsync<Guid>("SELECT id FROM access.user_account WHERE login_id = @l", ("l", loginId.ToLowerInvariant()));

    private const string SelectEntries = """
        SELECT e.tenant_id, e.chain_kind, e.chain_seq, e.entry_id, e.occurred_at, e.actor_kind, e.actor_user_id, e.action, e.outcome,
               e.patient_id, e.target_type, e.target_id, e.purpose, e.access_reason, e.client_address, e.correlation_id,
               e.prev_hash, e.entry_hash, row_to_json(e)::text
        FROM audit.audit_entry e
        WHERE e.tenant_id = @t AND (@k::text IS NULL OR e.chain_kind = @k)
        ORDER BY e.chain_kind, e.chain_seq
        """;

    /// <summary>その医療機関の監査の記録（連鎖の種類を指定しなければ audit と auth の両方）を、番号順に読む。</summary>
    protected Task<IReadOnlyList<StoredEntry>> ReadEntriesAsync(TestTenant tenant, string? kind = null) => ReadEntriesAsync(tenant.Id, kind);

    protected async Task<IReadOnlyList<StoredEntry>> ReadEntriesAsync(Guid tenantId, string? kind = null)
    {
        var rows = new List<StoredEntry>();
        await using var connection = await OpenAdminAsync();
        await using var command = new NpgsqlCommand(SelectEntries, connection);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.Add(new NpgsqlParameter("k", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)kind ?? DBNull.Value });
        await using var r = await command.ExecuteReaderAsync(Ct);
        while (await r.ReadAsync(Ct))
        {
            var fields = new AuditFields(
                r.GetFieldValue<DateTimeOffset>(4), r.GetString(5), Opt<Guid>(r, 6), r.GetString(7), r.GetString(8), Opt<Guid>(r, 9),
                r.IsDBNull(10) ? null : r.GetString(10), Opt<Guid>(r, 11), r.IsDBNull(12) ? null : r.GetString(12), r.IsDBNull(13) ? null : r.GetString(13),
                r.IsDBNull(14) ? null : r.GetFieldValue<IPAddress>(14), r.GetGuid(15));
            rows.Add(new StoredEntry(r.GetGuid(0), r.GetString(1), r.GetInt64(2), r.GetGuid(3), fields, r.GetFieldValue<byte[]>(16), r.GetFieldValue<byte[]>(17), r.GetString(18)));
        }

        return rows;
    }

    private static T? Opt<T>(NpgsqlDataReader r, int ordinal)
        where T : struct => r.IsDBNull(ordinal) ? null : r.GetFieldValue<T>(ordinal);

    private static NpgsqlParameter Nullable(string name, NpgsqlTypes.NpgsqlDbType type, object? value) =>
        new(name, type) { Value = value ?? DBNull.Value };

    /// <summary>
    /// 連鎖に記録を足す（準備用。ハッシュ値は ReferenceChain で計算する）。startSeq から続けて足し、足した記録を返す。
    /// 既にある記録の後ろに足したいときは startSeq と prev を渡す。
    /// </summary>
    protected async Task<IReadOnlyList<StoredEntry>> SeedChainAsync(TestTenant tenant, string kind, IReadOnlyList<AuditFields> fields, long startSeq = 1, byte[]? prev = null)
    {
        const string Insert = """
            INSERT INTO audit.audit_entry
              (tenant_id, chain_kind, chain_seq, entry_id, occurred_at, actor_kind, actor_user_id, action, outcome, patient_id, target_type, target_id,
               purpose, access_reason, client_address, correlation_id, format_version, prev_hash, entry_hash)
            VALUES (@t, @k, @s, @e, @at, @ak, @au, @a, @o, @p, @tt, @ti, @pu, @ar, @ca, @c, 1, @ph, @eh)
            """;
        var added = new List<StoredEntry>();
        var previous = prev ?? ReferenceChain.Zero32;
        var seq = startSeq;
        await using var connection = await OpenAdminAsync();
        foreach (var f in fields)
        {
            // PostgreSQL の timestamptz はマイクロ秒。アプリで作った時刻はマイクロ秒に丸めてから渡す（設計メモ 3.2）
            var at = new DateTimeOffset(f.At.UtcTicks / 10 * 10, TimeSpan.Zero);
            var rounded = f with { At = at };
            var hash = ReferenceChain.ComputeHash(kind, tenant.Id, seq, previous, 1, rounded);
            var entryId = Guid.Parse($"e0000000-0000-4000-8000-{seq:D12}");
            await using var command = new NpgsqlCommand(Insert, connection);
            command.Parameters.AddWithValue("t", tenant.Id);
            command.Parameters.AddWithValue("k", kind);
            command.Parameters.AddWithValue("s", seq);
            command.Parameters.AddWithValue("e", entryId);
            command.Parameters.AddWithValue("at", at);
            command.Parameters.AddWithValue("ak", f.ActorKind);
            command.Parameters.Add(Nullable("au", NpgsqlTypes.NpgsqlDbType.Uuid, f.Actor));
            command.Parameters.AddWithValue("a", f.Action);
            command.Parameters.AddWithValue("o", f.Outcome);
            command.Parameters.Add(Nullable("p", NpgsqlTypes.NpgsqlDbType.Uuid, f.Patient));
            command.Parameters.Add(Nullable("tt", NpgsqlTypes.NpgsqlDbType.Text, f.TargetType));
            command.Parameters.Add(Nullable("ti", NpgsqlTypes.NpgsqlDbType.Uuid, f.Target));
            command.Parameters.Add(Nullable("pu", NpgsqlTypes.NpgsqlDbType.Text, f.Purpose));
            command.Parameters.Add(Nullable("ar", NpgsqlTypes.NpgsqlDbType.Text, f.AccessReason));
            command.Parameters.Add(Nullable("ca", NpgsqlTypes.NpgsqlDbType.Inet, f.Client));
            command.Parameters.AddWithValue("c", f.Correlation);
            command.Parameters.AddWithValue("ph", previous);
            command.Parameters.AddWithValue("eh", hash);
            await command.ExecuteNonQueryAsync(Ct);
            added.Add(new StoredEntry(tenant.Id, kind, seq, entryId, rounded, previous, hash, string.Empty));
            previous = hash;
            seq++;
        }

        return added;
    }

    /// <summary>要約値を足す（設計メモ 3.3。定期の作成を表す）。</summary>
    protected Task SeedCheckpointAsync(TestTenant tenant, string kind, StoredEntry at) =>
        ExecuteAdminAsync(
            "INSERT INTO audit.chain_checkpoint (tenant_id, chain_kind, chain_seq, entry_hash, created_at, format_version) VALUES (@t, @k, @s, @h, clock_timestamp(), 1)",
            ("t", tenant.Id), ("k", kind), ("s", at.Seq), ("h", at.EntryHash));

    protected async Task<long> CountCheckpointsAsync(TestTenant tenant, string kind) =>
        await ScalarAdminAsync<long>("SELECT count(*) FROM audit.chain_checkpoint WHERE tenant_id = @t AND chain_kind = @k", ("t", tenant.Id), ("k", kind));

    protected async Task<long> MaxCheckpointSeqAsync(TestTenant tenant, string kind) =>
        await ScalarAdminAsync<long>("SELECT coalesce(max(chain_seq), 0) FROM audit.chain_checkpoint WHERE tenant_id = @t AND chain_kind = @k", ("t", tenant.Id), ("k", kind));

    /// <summary>架空の記録を作る。i 番目ごとに、時刻（マイクロ秒を含む）、接続元、相関IDを変える。</summary>
    protected static AuditFields Sample(int i, string action = "patient.viewed", Guid? patient = null, Guid? actor = null, string outcome = "succeeded",
        DateTimeOffset? at = null) => new(
        at ?? Base.AddMinutes(i).AddTicks(1230 + (i * 10)), "staff", actor ?? Actor1, action, outcome, patient ?? PatientP1, "patient", patient ?? PatientP1,
        null, null, i % 2 == 0 ? IPAddress.Parse("192.0.2.10") : IPAddress.Parse("2001:db8::10"),
        Guid.Parse($"f0000000-0000-4000-8000-{i:D12}"));

    /// <summary>NULL の項目、IPv6、マイクロ秒、日本語を含む5件（並べ方の取り違えを検出するため）。</summary>
    protected static IReadOnlyList<AuditFields> FiveVariedEntries() =>
    [
        Sample(1),
        Sample(2, "record.confirmed", PatientP2, Actor2) with { Client = null },
        Sample(3, "output.printed", PatientP1) with { Purpose = "referral" },
        Sample(4, "patient.viewed_without_appointment", PatientP3) with { AccessReason = "emergency_contact", TargetType = null, Target = null },
        Sample(5, "試験.日本語の操作") with { Patient = null, TargetType = null, Target = null, ActorKind = "system", Actor = null },
    ];

    // ---- APIの呼び出し ----

    protected static async Task<IReadOnlyList<Anomaly>> ReadAnomaliesAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await JsonOf(response);
        var list = json?["anomalies"]?.AsArray() ?? throw new Xunit.Sdk.XunitException("検証の応答に anomalies がない");
        return list.Select(a => new Anomaly(a!["seq"]!.GetValue<long>(), a["kind"]!.GetValue<string>())).OrderBy(a => a.Seq).ThenBy(a => a.Kind, StringComparer.Ordinal).ToList();
    }

    protected static async Task<IReadOnlyList<Anomaly>> VerifyAsync(Browser admin, string kind = "audit")
    {
        using var response = await admin.PostAsync(AuditApi.Verify, new { kind });
        return await ReadAnomaliesAsync(response);
    }

    protected static void AssertAnomalies(IReadOnlyList<Anomaly> actual, params Anomaly[] expected) =>
        Assert.Equal(expected.OrderBy(a => a.Seq).ThenBy(a => a.Kind, StringComparer.Ordinal).ToList(), actual); // 「含む」ではなく「一致」

    protected static string Query(params (string Key, string? Value)[] pairs) =>
        "?" + string.Join('&', pairs.Where(p => p.Value is not null).Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value!)}"));

    protected static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);

    protected async Task<(Browser Browser, TestStaff Staff)> LoggedInAdminAsync(TestTenant tenant, string userId = "test-admin-01") =>
        await LoggedInAsync(tenant, userId, Role.Admin);

    /// <summary>応答の本文（文字列）。患者情報が入っていないことの確認に使う。</summary>
    protected static async Task<string> BodyTextAsync(HttpResponseMessage response) => await response.Content.ReadAsStringAsync(Ct);

    /// <summary>探り口の書き込みを呼ぶ（本文に架空の患者の名前を入れ、記録に出ないことを確かめる）。</summary>
    protected static Task<HttpResponseMessage> ProbeWriteAsync(Browser browser, string action, Guid patientId, string? purpose = null) =>
        browser.PostAsync(AuditApi.ProbeWrite(action), new
        {
            patientId,
            targetType = "record",
            targetId = Guid.Parse("a1000000-0000-4000-8000-0000000000a1"),
            purpose,
            patientName = FictionalPatientName,
        });

    protected async Task<IReadOnlyList<StoredEntry>> EntriesOfActionAsync(TestTenant tenant, string action) =>
        (await ReadEntriesAsync(tenant)).Where(e => e.Fields.Action == action).ToList();

    protected Task RevokeAppInsertOnAuditAsync() => ExecuteAdminAsync("REVOKE INSERT ON audit.audit_entry FROM zero_app");

    protected Task GrantAppInsertOnAuditAsync() => ExecuteAdminAsync("GRANT INSERT ON audit.audit_entry TO zero_app");
}
