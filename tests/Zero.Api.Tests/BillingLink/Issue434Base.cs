using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Npgsql;

using Zero.Api.Tests.Auth;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計連携 BL-8：「他端末使用中」の自動の送り直し、医師の確定と同時の送信、照合の定時実行（背景の処理）（#434、リスクA）の受入試験の共通部分。
/// 実装より先に、実装者とは別に qa が書いた（実装前なので Status=Pending の試験は落ちる。実装の PR で外す）。
/// 設計メモ：docs/specs/billing-automation.md（試験の番号 BL8-01〜20 は 12.1 の表）、ADR-0038、docs/specs/billing-link-m3.md 9節 BL-8・13.7。
/// 危険事象：HZ-107（主）、HZ-106、HZ-111、HZ-123。
/// <para>
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、名前の合わせ込みはこのファイルだけで済むようにしてある。PR 本文にも挙げた）：
/// (1) 背景の処理の入口：BillingLink のアセンブリの中の <see cref="IHostedService"/> の型で、<c>RunTenantOnceAsync</c> を持つものが2つある
///     （名前に Reconcil を含むものが照合の定時実行、含まないものが送り直しと確定と同時の送信。設計メモ 3節の仮の名前は BillingAutomationWorker・ScheduledReconciliationWorker）。
///     引数は型で合わせる（TenantId か Guid、DateTimeOffset の dbNow、CancellationToken）。DI に hosted service として登録された実体を使い、なければ DI から作って試験の中で使い回す
///     （順に回す位置をメモリに持つので、同じ実体で一回りを重ねる。5節の4）。全医療機関の一回りは同じ型の <c>RunOnceAsync</c>（引数は同じく型で合わせる）。
/// (2) 設定の値の JSON の形：<c>billing_link.send_trigger</c> は文字列、<c>terminal_busy_resend_max</c>（回）・<c>terminal_busy_resend_interval</c>（秒）・
///     <c>reconciliation_time</c>（分）は整数、<c>reconciliation_schedule</c> は真偽。口は今の仮の置き場所 PUT /api/settings/{key}（revision はキーごと）。範囲の外は 400。
/// (3) 状態の項目：<c>automaticResend</c> は GET …/billing-submissions の <c>state</c> と受付一覧の行の <c>billing</c>（来院の層）、
///     その下の <c>medicalData</c>（中途データの層）に置く。<c>automaticSend</c> は外側（来院）の層だけ。項目は設計メモ 9節のとおり
///     （automaticResend：state・used・max・nextAt・stopCode、automaticSend：state・blockedCode・blockedKind）。
/// (4) 構成の値の形：<c>BillingLink:Automation:Tick</c>・<c>ReconciliationTick</c> は TimeSpan の文字列（"00:00:30"）、<c>MaxItemsPerTenant</c> は整数、
///     <c>Enabled</c> は真偽。範囲の外で起動が止まるときの文言に、構成のキーの名前が入る。
/// (5) 照合の実行の GET /api/billing/reconciliations/{runId} の応答に <c>initiator</c>（staff・scheduled）と <c>reconciledBy</c>（定時なら null）が足される（10.2）。
/// (6) 自動の照合の監査は action <c>billing_link.reconciled</c>・actor_kind <c>system</c>・対象 target_id が実行の ID。
///     確定と同時の送信の仕事の監査は action <c>billing_link.auto_send_requested</c>・actor_kind <c>system</c>・patient_id がその患者。
/// </para>
/// 時刻：「間隔が過ぎたか」「決めた時刻を過ぎたか」「今日か」は、試験が渡す dbNow で決まる（設計メモ 3節・6.4）。dbNow は DB の値（試行の finished_at など）から作り、
/// 壁の時計・試験のホストの止まった時計から作らない（lessons の「今から数秒後」の不安定を避ける）。
/// 架空の値：患者は「試験　n番」、レセコンの患者番号は R で始まる英数字、医師コード D0001、診療科 01。
/// </summary>
public abstract class Issue434Base : Issue432Base
{
    protected const string SendTriggerKey = "billing_link.send_trigger";
    protected const string ResendMaxKey = "billing_link.terminal_busy_resend_max";
    protected const string ResendIntervalKey = "billing_link.terminal_busy_resend_interval";
    protected const string ScheduleKey = "billing_link.reconciliation_schedule";
    protected const string ReconTimeKey = "billing_link.reconciliation_time";

    protected const string OnFinalize = "on_physician_finalize";
    protected const string StaffOperation = "staff_operation";

    /// <summary>設計メモ 4節の既定の間隔（秒）と回数。</summary>
    protected const int DefaultInterval = 120;
    protected const int DefaultMax = 3;

    protected static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    // ---------- 設定（設計メモ 4節。推測 (2)） ----------

    private readonly Dictionary<(Guid Tenant, string Key), long> _revisions = [];

    /// <summary>設定を変える（管理者。応答をそのまま返す）。revision はキーごとに試験の中で数える。</summary>
    protected async Task<HttpResponseMessage> PutSettingAsync(Setup s, string key, JsonNode? value, Browser? browser = null)
    {
        browser ??= (await AdminOfAsync(s)).Browser;
        var revision = await SettingRevisionAsync(s.Tenant, key);
        var response = await browser.SendAsync(HttpMethod.Put, Zero.Api.Tests.Authorization.AuthzApi.Setting(key), new JsonObject
        {
            ["value"] = value?.DeepClone(),
            ["useDefault"] = value is null,
            ["expectedRevision"] = revision,
            ["reason"] = "架空の理由：試験の設定の変更",
        });
        return response;
    }

    protected async Task SetSettingAsync(Setup s, string key, JsonNode? value)
    {
        var response = await PutSettingAsync(s, key, value);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"設定 {key} の変更が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>そのキーの今の revision（管理用の接続で setting_change から読む。持ち主の設定の試験の数え方と食い違わないように DB を正にする）。</summary>
    protected async Task<long> SettingRevisionAsync(TestTenant tenant, string key) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT coalesce(max(revision), 0) FROM billing_link.setting_change WHERE tenant_id = @t AND key = @k", ("t", tenant.Id), ("k", key)),
            System.Globalization.CultureInfo.InvariantCulture);

    protected Task UseOnFinalizeAsync(Setup s) => SetSettingAsync(s, SendTriggerKey, OnFinalize);

    /// <summary>読めない値の行（JSON でない値）を、管理用の接続で次の revision として足す（「読めないときの値」を作る。設計メモ 4節）。</summary>
    protected async Task AddUnreadableSettingAsync(Setup s, string key)
    {
        var next = await SettingRevisionAsync(s.Tenant, key) + 1;
        await ExecAdminAsync("""
            INSERT INTO billing_link.setting_change (id, tenant_id, key, revision, old_value, value, reason, changed_by, changed_at)
            VALUES (gen_random_uuid(), @t, @k, @r, NULL, 'not-a-json{', '架空の理由：読めない値', @by, now())
            """, ("t", s.Tenant.Id), ("k", key), ("r", next), ("by", s.ClerkStaffId));
    }

    // ---------- 背景の処理の入口（推測 (1)） ----------

    private readonly Dictionary<Type, object> _workers = [];

    protected static Type WorkerType(bool reconciliation)
    {
        var assembly = BillingReflection.Find("IReceiptSystemAdapter").Assembly;
        Type[] types;
        try { types = assembly.GetTypes(); } catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t is not null).ToArray()!; }
        var candidates = types.Where(t => typeof(IHostedService).IsAssignableFrom(t) && !t.IsAbstract
            && t.GetMethod("RunTenantOnceAsync", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is not null).ToList();
        var hit = candidates.Where(t => t.Name.Contains("Reconcil", StringComparison.Ordinal) == reconciliation).ToList();
        Assert.True(hit.Count == 1,
            $"BillingLink に RunTenantOnceAsync を持つ背景の処理（{(reconciliation ? "照合の定時実行" : "送り直しと確定と同時の送信")}）が1つない（設計メモ 3節。見つかった型：{string.Join(",", candidates.Select(c => c.Name))}）");
        return hit[0];
    }

    protected object Worker(bool reconciliation)
    {
        var type = WorkerType(reconciliation);
        if (_workers.TryGetValue(type, out var cached)) return cached;
        var instance = Services.GetServices<IHostedService>().FirstOrDefault(h => h.GetType() == type)
            ?? (object)ActivatorUtilities.CreateInstance(Services, type);
        _workers[type] = instance;
        return instance;
    }

    private static object?[] ArgumentsFor(MethodInfo method, Guid? tenant, DateTimeOffset? dbNow) =>
        method.GetParameters().Select(p =>
            p.ParameterType == typeof(TenantId) ? new TenantId(tenant ?? throw new InvalidOperationException("医療機関がない"))
            : p.ParameterType == typeof(Guid) ? tenant ?? throw new InvalidOperationException("医療機関がない")
            : p.ParameterType == typeof(DateTimeOffset) ? dbNow ?? throw new InvalidOperationException("dbNow がない")
            : p.ParameterType == typeof(DateTimeOffset?) ? dbNow
            : p.ParameterType == typeof(CancellationToken) ? Ct
            : p.HasDefaultValue ? p.DefaultValue
            : throw new Xunit.Sdk.XunitException($"{method.DeclaringType!.Name}.{method.Name} の引数 {p.Name}（{p.ParameterType.Name}）の渡し方が分からない（試験の推測 (1)）")).ToArray();

    private static async Task InvokeAsync(object instance, string name, Guid? tenant, DateTimeOffset? dbNow, bool tolerateErrors)
    {
        var method = instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new Xunit.Sdk.XunitException($"{instance.GetType().Name}.{name} がない（試験の推測 (1)）");
        try
        {
            var result = method.Invoke(instance, ArgumentsFor(method, tenant, dbNow));
            if (result is Task task) await task;
        }
        catch (Exception ex) when (tolerateErrors && ex is not Xunit.Sdk.XunitException)
        {
            // 故障を差し込んだ一回り：例外がここに出るか、背景の処理の中で受け止めるかは決めていない（設計メモ 3節は「背景の処理の外に出さない」とだけ書く）
        }
    }

    /// <summary>送り直しと確定と同時の送信の背景の処理を、その医療機関について1回だけ回す。dbNow を省くと DB の今の時刻。</summary>
    protected async Task RoundAsync(Setup s, DateTimeOffset? dbNow = null, bool tolerateErrors = false) =>
        await InvokeAsync(Worker(false), "RunTenantOnceAsync", s.Tenant.Id, dbNow ?? await DbNowAsync(), tolerateErrors);

    /// <summary>照合の定時実行の背景の処理を、その医療機関について1回だけ回す。</summary>
    protected async Task ReconRoundAsync(Setup s, DateTimeOffset? dbNow = null) =>
        await InvokeAsync(Worker(true), "RunTenantOnceAsync", s.Tenant.Id, dbNow ?? await DbNowAsync(), false);

    /// <summary>送り直しと確定と同時の送信の背景の処理の一回り（有効な医療機関すべて）。</summary>
    protected async Task RunOnceAllAsync(DateTimeOffset? dbNow = null) =>
        await InvokeAsync(Worker(false), "RunOnceAsync", null, dbNow ?? await DbNowAsync(), false);

    // ---------- 時刻 ----------

    protected async Task<DateTimeOffset> DbNowAsync() => AsOffset(await ScalarAdminAsync("SELECT now()"));

    protected static DateTimeOffset AsOffset(object? value) => value switch
    {
        DateTimeOffset o => o,
        DateTime t => new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)),
        _ => throw new Xunit.Sdk.XunitException($"時刻が読めない：{value}"),
    };

    /// <summary>東京のその日の、0時からの分の時刻。</summary>
    protected static DateTimeOffset TokyoAt(DateOnly date, int minutes)
    {
        var local = date.ToDateTime(TimeOnly.MinValue).AddMinutes(minutes);
        return new DateTimeOffset(local, Tokyo.GetUtcOffset(local));
    }

    /// <summary>送信の最後の試行の結果の時刻（DB の時刻）。</summary>
    protected async Task<DateTimeOffset> LastFinishedAtAsync(string submissionId) =>
        AsOffset(await ScalarAdminAsync("""
            SELECT r.finished_at FROM billing_link.submission_attempt a
            JOIN billing_link.submission_attempt_result r ON r.tenant_id = a.tenant_id AND r.attempt_id = a.id
            WHERE a.submission_id = @s ORDER BY a.attempt_number DESC LIMIT 1
            """, ("s", Guid.Parse(submissionId))));

    /// <summary>最後の試行の結果の時刻から、設定の間隔より <paramref name="after"/> 秒だけ後（負なら前）の dbNow。</summary>
    protected async Task<DateTimeOffset> DueAsync(string submissionId, int interval = DefaultInterval, int after = 1) =>
        (await LastFinishedAtAsync(submissionId)).AddSeconds(interval + after);

    // ---------- 管理用の接続 ----------

    protected async Task<int> ExecAdminAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    protected async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> RowsAdminAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        while (await reader.ReadAsync(Ct))
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            rows.Add(row);
        }

        return rows;
    }

    // ---------- 台帳（設計メモ 8.2 の表と列） ----------

    /// <summary>送信の試行（番号の順）：番号・方式・主体の種類・職員・結果。</summary>
    protected async Task<IReadOnlyList<(int Number, string Mode, string? Kind, Guid? StartedBy, string? Outcome, Guid Key)>> AttemptsOfAsync(string submissionId)
    {
        var rows = await RowsAdminAsync("""
            SELECT a.attempt_number, a.mode, a.started_by_kind, a.started_by, r.outcome, a.attempt_key
            FROM billing_link.submission_attempt a
            LEFT JOIN billing_link.submission_attempt_result r ON r.tenant_id = a.tenant_id AND r.attempt_id = a.id
            WHERE a.submission_id = @s ORDER BY a.attempt_number
            """, ("s", Guid.Parse(submissionId)));
        return rows.Select(r => ((int)r["attempt_number"]!, (string)r["mode"]!, (string?)r["started_by_kind"], (Guid?)r["started_by"], (string?)r["outcome"], (Guid)r["attempt_key"]!)).ToList();
    }

    /// <summary>自動の送り直しの試行の数（主体 auto_terminal_busy_resend）。</summary>
    protected async Task<int> AutoResendsAsync(string submissionId) =>
        (await AttemptsOfAsync(submissionId)).Count(a => a.Kind == "auto_terminal_busy_resend");

    /// <summary>その受付の送信（kind・世代の順）：ID・種類・主体の種類・職員・冪等キー。</summary>
    protected async Task<IReadOnlyList<(Guid Id, string Kind, int Generation, string? RequestedByKind, Guid? RequestedBy, Guid Key)>> SubmissionsOfAsync(string encounterId)
    {
        var rows = await RowsAdminAsync("""
            SELECT id, kind, generation, requested_by_kind, requested_by, idempotency_key FROM billing_link.submission
            WHERE encounter_id = @e ORDER BY kind, generation
            """, ("e", Guid.Parse(encounterId)));
        return rows.Select(r => ((Guid)r["id"]!, (string)r["kind"]!, (int)r["generation"]!, (string?)r["requested_by_kind"], (Guid?)r["requested_by"], (Guid)r["idempotency_key"]!)).ToList();
    }

    protected async Task<int> SubmissionCountAsync(string encounterId, string kind) =>
        (await SubmissionsOfAsync(encounterId)).Count(x => x.Kind == kind);

    /// <summary>確定と同時の送信の仕事の行（なければ null）。</summary>
    protected async Task<IReadOnlyDictionary<string, object?>?> JobAsync(string encounterId)
    {
        var rows = await RowsAdminAsync("SELECT * FROM billing_link.auto_send_request WHERE encounter_id = @e", ("e", Guid.Parse(encounterId)));
        Assert.True(rows.Count <= 1, "1つの受付に仕事が2つある（設計メモ 8.2 の一意制約）");
        return rows.Count == 0 ? null : rows[0];
    }

    protected async Task<long> JobsAsync(TestTenant tenant) => await AdminCountAsync("SELECT count(*) FROM billing_link.auto_send_request WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>仕事の終わり（なければ null）：outcome・blocked_code・blocked_kind。</summary>
    protected async Task<(string Outcome, string? Code, string? Kind)?> JobOutcomeAsync(string encounterId)
    {
        var rows = await RowsAdminAsync("""
            SELECT o.outcome, o.blocked_code, o.blocked_kind FROM billing_link.auto_send_outcome o
            JOIN billing_link.auto_send_request q ON q.tenant_id = o.tenant_id AND q.id = o.request_id
            WHERE q.encounter_id = @e
            """, ("e", Guid.Parse(encounterId)));
        Assert.True(rows.Count <= 1, "1つの仕事に終わりが2つある（設計メモ 8.2 の主キー）");
        return rows.Count == 0 ? null : ((string)rows[0]["outcome"]!, (string?)rows[0]["blocked_code"], (string?)rows[0]["blocked_kind"]);
    }

    /// <summary>自動の送り直しが止まった記録：止まった試行の番号と符号。</summary>
    protected async Task<IReadOnlyList<(int After, string Code)>> StopsAsync(string submissionId) =>
        (await RowsAdminAsync("SELECT after_attempt_number, stop_code FROM billing_link.auto_resend_stop WHERE submission_id = @s ORDER BY after_attempt_number",
            ("s", Guid.Parse(submissionId)))).Select(r => ((int)r["after_attempt_number"]!, (string)r["stop_code"]!)).ToList();

    /// <summary>その医療機関の照合の実行：ID・主体・職員・結果・時刻（時刻の順）。</summary>
    protected async Task<IReadOnlyList<(Guid Id, string? Initiator, Guid? By, string Outcome, DateOnly Date)>> RunsOfAsync(TestTenant tenant) =>
        (await RowsAdminAsync("SELECT id, initiator, reconciled_by, outcome, service_date FROM billing_link.reconciliation_run WHERE tenant_id = @t ORDER BY reconciled_at, id",
            ("t", tenant.Id))).Select(r => ((Guid)r["id"]!, (string?)r["initiator"], (Guid?)r["reconciled_by"], (string)r["outcome"]!, AsDate(r["service_date"]))).ToList();

    private static DateOnly AsDate(object? value) => value switch
    {
        DateOnly d => d,
        DateTime t => DateOnly.FromDateTime(t),
        _ => throw new Xunit.Sdk.XunitException($"日付が読めない：{value}"),
    };

    /// <summary>監査の行（その action・その医療機関）：操作した者の種類・患者・対象。</summary>
    protected async Task<IReadOnlyList<(string ActorKind, Guid? Patient, string? Target)>> AuditOfAsync(TestTenant tenant, string action) =>
        (await RowsAdminAsync("SELECT actor_kind, patient_id, target_id::text AS target FROM audit.audit_entry WHERE tenant_id = @t AND action = @a ORDER BY chain_seq",
            ("t", tenant.Id), ("a", action))).Select(r => ((string)r["actor_kind"]!, (Guid?)r["patient_id"], (string?)r["target"])).ToList();

    // ---------- 状態（推測 (3)） ----------

    /// <summary>
    /// 来院の層の automaticResend（GET の state と受付一覧の行の billing が同じ値であることも確かめる）。値がなければ null。
    /// </summary>
    protected static async Task<JsonNode?> VisitAutoResendAsync(Browser browser, string encounterId)
    {
        var state = (await GetBillingOkAsync(browser, encounterId))["state"];
        var row = RowOf(await ListAsync(browser), encounterId) ?? throw new Xunit.Sdk.XunitException("受付一覧に受付がない");
        var fromState = state?["automaticResend"];
        var fromList = row["billing"]?["automaticResend"];
        Assert.True(JsonNode.DeepEquals(fromState, fromList), $"受付一覧の automaticResend と画面B の automaticResend が違う：{fromList?.ToJsonString()} / {fromState?.ToJsonString()}");
        return fromState;
    }

    /// <summary>中途データの層の automaticResend（受付一覧と GET が同じ値）。</summary>
    protected static async Task<JsonNode?> MdAutoResendAsync(Browser browser, string encounterId)
    {
        var fromState = (await ScreenMdStateAsync(browser, encounterId))["automaticResend"];
        var row = RowOf(await ListAsync(browser), encounterId) ?? throw new Xunit.Sdk.XunitException("受付一覧に受付がない");
        var fromList = MedicalDataOf(row)?["automaticResend"];
        Assert.True(JsonNode.DeepEquals(fromState, fromList), $"受付一覧の中途データの automaticResend と画面B の値が違う：{fromList?.ToJsonString()} / {fromState?.ToJsonString()}");
        return fromState;
    }

    /// <summary>受付ごとの automaticSend（外側の層だけ。中途データの層では常に null。受付一覧と GET が同じ値）。</summary>
    protected static async Task<JsonNode?> AutoSendAsync(Browser browser, string encounterId)
    {
        var body = await GetBillingOkAsync(browser, encounterId);
        var fromState = body["state"]?["automaticSend"];
        var row = RowOf(await ListAsync(browser), encounterId) ?? throw new Xunit.Sdk.XunitException("受付一覧に受付がない");
        var fromList = row["billing"]?["automaticSend"];
        Assert.True(JsonNode.DeepEquals(fromState, fromList), $"受付一覧の automaticSend と画面B の automaticSend が違う：{fromList?.ToJsonString()} / {fromState?.ToJsonString()}");
        Assert.Null(MedicalDataOf(body)?["automaticSend"]);
        Assert.Null(MedicalDataOf(row)?["automaticSend"]);
        return fromState;
    }

    protected static string? StateName(JsonNode? node) => (string?)node?["state"];

    // ---------- 準備 ----------

    /// <summary>
    /// 来院の送信が「他端末使用中」で終わった受付（持ち主 zero、医事職員の送信。試行1）。部品の包みで1回だけ OtherTerminalInUse を返す（推測は #431 の (6)）。
    /// 次の送信からは本物の模擬の相手が答える（受理）。
    /// </summary>
    protected async Task<(Ready431 R, string SubmissionId)> BusyVisitAsync(Setup s, int person)
    {
        var r = await Ready431Async(setup: s, person: person, link: false);
        Respond("SubmitVisitAsync", "OtherTerminalInUse", "90");
        var state = await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK);
        Assert.Equal("rejected", Status(state));
        Assert.Equal("other_terminal_in_use", (string?)state["rejectionCategory"]);
        return (r, SubmissionIdOf(state));
    }

    /// <summary>中途データの送信が「他端末使用中」で終わった受付（持ち主 zero、来院は受理済み、医事職員の送信。試行1）。</summary>
    protected async Task<(Ready431 R, string SubmissionId)> BusyMdAsync(Setup s, int person, string owner = ZeroOwner)
    {
        var r = await Ready431Async(owner: owner, setup: s, person: person);
        Respond("SubmitMedicalDataAsync", "OtherTerminalInUse", "90");
        var state = await SendMdOkAsync(r.R);
        var id = SubmissionIdOf(state);
        Assert.Equal("other_terminal_in_use", (await MdLedgerAsync(id))[^1].Outcome);
        return (r, id);
    }

    /// <summary>
    /// 記録を確定した受付（送っていない）。持ち主の設定と送信のきっかけの設定は呼び出し側が先に変えておく
    /// （確定と同時の送信は、設定を変えた後に診察終了になった受付だけが対象。設計メモ 4節）。
    /// </summary>
    protected Task<Ready431> FinalizedAsync(Setup s, int person, Func<Masters, JsonObject[][]>? prescriptions = null) =>
        Ready431Async(owner: ReceiptSystemOwner /* 結び付けをしないので持ち主の引数は使われない */, setup: s, person: person, link: false, prescriptions: prescriptions);

    /// <summary>持ち主が receipt_system の医療機関で、後からレセコンの受付を作って結び付ける（医事職員の操作）。</summary>
    protected async Task LinkLaterAsync(Ready431 r, int person)
    {
        var body = Distinct(person);
        var visitRef = ReceiptSide(r.S.Tenant.Id, r.R.Number, r.R.Today, (string)body["nameKana"]!,
            DateOnly.ParseExact((string)body["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), "01");
        await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, r.EncounterId, r.PatientId, r.R.Today, visitRef), HttpStatusCode.OK);
    }

    /// <summary>台本の残りを捨て、以後は本物の模擬の相手に回す（試験の終わりの片付け）。</summary>
    protected void Unscript() => ClearScripts();

    /// <summary>部品の口を、本物の模擬の相手にそのまま回す（Next の台本の中で使う）。</summary>
    protected static object? Pass(MethodInfo method, object?[] args, object? inner)
    {
        try
        {
            return method.Invoke(inner, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}
