using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.BillingLink.ReceiptSystemContract;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計連携：レセコンの受付の持ち主の設定、受付の結び付け、照会の内容の比べ（「相違」）（#429、リスクA。BL-3）の受入試験の共通部分。
/// 実装より先に、実装者とは別に qa が書いた（実装前なので Status=Pending の試験は落ちる）。
/// 設計メモ：docs/specs/billing-link-m3.md の 4.1〜4.3・5節・6.1〜6.6・7.1（M3B-04〜09・11〜16）、ADR-0035 の決定1・2・5・6・7。危険事象：HZ-106・HZ-107・HZ-108・HZ-205。
/// <para>
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、設計メモか試験のどちらかを直す。PR 本文にも挙げた）：
/// (1) 持ち主の設定の値は JSON の文字列（<c>"zero"</c>・<c>"receipt_system"</c>）で、既存の仮の置き場所 <c>PUT /api/settings/{key}</c>（本文 {value, useDefault, expectedRevision, reason}）で変える。revision は 0 から1つずつ増える。
/// (2) 一覧 <c>GET /api/billing/receipt-visits?date=</c> の応答は {items:[…]}。行の項目は externalVisitRef・externalPatientNumber・serviceDate・receiptDepartmentCode・
///     receiptIdentity{nameKana,birthDate}・zeroPatient{patientId,patientNumber,name,nameKana,birthDate,…}（対応がなければ null）・identityMatch・linkedEncounterId（なければ null）。
///     試験が読むのは externalVisitRef・identityMatch・zeroPatient.patientId・linkedEncounterId だけ。
/// (3) 結び付けの応答は 200（足した・冪等のどちらも）か 201（足した）。本文に encounterId・patient{patientId,patientNumber,name}・physicianDiffers。作る口は 201（6.4.1 の11）・冪等は 200。
/// (4) 409 の本文の existingEncounter（6.4.1 の「同じ日・同じ診療科」）は {encounterId}、existingEncounterLinked は最上位。receipt-visit-already-linked の encounterId は最上位か existingEncounter の下。
/// (5) 「相違」の状態の項目 differentItems は、state の下の文字列の配列（physician・department・visit_time）。
/// (6) 一覧の閲覧の記録の操作の名前は決まっていないので、試験は「一覧を呼んだ後に、その患者IDの監査の行が増え、その行の中に見た日付の文字が入る」で確かめる（名前を当てない）。
/// (7) 模擬の相手の一覧の故障の手段は設計メモ 6.6 のとおり <c>MockReceiptSystemControl.FailVisitList(TenantId, DateOnly, UnknownCause)</c>・<c>RestoreVisitList(TenantId, DateOnly)</c>（反射で呼ぶ）。
/// (8) 作る口の本文の visitKind は受付の窓口と同じ値（first など）。
/// </para>
/// 試験の日付：受付の診療日は DB の now() の東京の日付で決まる（Reception の ClockAsync）ので、レセコンの側の受付もその日付で作る（<see cref="DbTodayAsync"/>）。
/// 架空の値：レセコンの患者番号は R で始まる英数字（6.6 の RS の範囲は開発の初期データだけが使うので避ける）、医師コードは D0001・D0002、診療科は 01（内科）・03（糖尿病内科）。
/// </summary>
public abstract class Issue429Base : BillingLinkTestBase
{
    protected const string OwnerKey = "billing_link.receipt_visit_owner";
    protected const string ReceiptVisits = "/api/billing/receipt-visits";
    protected const string CreateFromReceipt = "/api/billing/receipt-visits/encounters";
    protected const string ZeroOwner = "zero";
    protected const string ReceiptSystemOwner = "receipt_system";

    private readonly Dictionary<Guid, long> _ownerRevisions = [];
    private int _numbers;

    /// <summary>試験の中で使う、まだ使っていないレセコンの患者番号（R と数字）。</summary>
    protected string NewNumber() => $"R{Interlocked.Increment(ref _numbers):D3}{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

    /// <summary>
    /// 作る口の <c>appointment.manage</c> の確かめ（6.4.1）を、このプロセスの中だけで外す職員。<c>IStaffDirectory.CanStaffPerformAsync</c> を包んで、
    /// この集合の職員の <c>appointment.manage</c> だけ false を返す（REQ-701 の今の表には「billing.operate を持ち appointment.manage を持たない職種」がないため。
    /// 設計メモ M3B-13 の「権限の設定で医療機関が与えた形」を、職員の権限を読む公開の口の差し替えで作る）。
    /// </summary>
    protected HashSet<Guid> WithoutAppointmentManage { get; } = [];

    /// <summary>
    /// <c>IPatientDirectory.GetIdentityKeyAsync</c>・<c>GetIdentityKeysAsync</c>（6.4.3。作る口の手順8で呼ばれる）の前に1回だけ走らせる差し込み。
    /// M3B-14 の「手順7の後・トランザクションの前に患者の対応を付け替える」を作る。
    /// </summary>
    protected Func<Task>? BeforeIdentityKeyRead { get; set; }

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureServices(services =>
        {
            Wrap(services, "Zero.Modules.Access.IStaffDirectory", typeof(StaffDirectoryProxy), proxy => ((StaffDirectoryProxy)proxy).Denied = WithoutAppointmentManage);
            Wrap(services, "Zero.Modules.Patients.IPatientDirectory", typeof(PatientDirectoryProxy), proxy => ((PatientDirectoryProxy)proxy).Owner = this);
        });
    }

    private static void Wrap(IServiceCollection services, string interfaceName, Type proxyType, Action<object> configure)
    {
        var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(interfaceName)).FirstOrDefault(t => t is not null);
        if (type is null) return; // 口がない版（実装の前）では差し替えない。試験は該当の項目で落ちる
        var descriptors = services.Where(d => d.ServiceType == type).ToList();
        foreach (var original in descriptors)
        {
            services.Remove(original);
            services.Add(new ServiceDescriptor(type, sp =>
            {
                var inner = original.ImplementationInstance ?? original.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!);
                var proxy = typeof(DispatchProxy).GetMethod(nameof(DispatchProxy.Create), 2, Type.EmptyTypes)!.MakeGenericMethod(type, proxyType).Invoke(null, null)!;
                ((InnerHolder)proxy).Inner = inner;
                configure(proxy);
                return proxy;
            }, original.Lifetime));
        }
    }

    // ---------- 日付・時刻 ----------

    /// <summary>DB の今日（東京）。受付の診療日と同じ決まり（Reception の ClockAsync は DB の now()）。</summary>
    protected async Task<DateOnly> DbTodayAsync() =>
        await ScalarAdminAsync("SELECT (now() AT TIME ZONE 'Asia/Tokyo')::date") switch
        {
            DateOnly d => d,
            DateTime t => DateOnly.FromDateTime(t),
            var other => throw new Xunit.Sdk.XunitException($"DB の今日が読めない：{other}"),
        };

    /// <summary>
    /// DB の今の時刻（東京）の12時間後の時刻。ZERO の側の受付は流した時刻でレセコンに送られるので、
    /// レセコンの側に別の受付を作るとき、同じ鍵・同じ受付時刻（二重登録）にならないよう、流す時刻から必ず離れた値にする（#683）。
    /// </summary>
    protected async Task<TimeOnly> TimeFarFromNowAsync() =>
        await ScalarAdminAsync("SELECT date_trunc('minute', (now() AT TIME ZONE 'Asia/Tokyo') + interval '12 hours')::time") switch
        {
            TimeOnly t => t,
            TimeSpan span => TimeOnly.FromTimeSpan(span),
            DateTime dt => TimeOnly.FromDateTime(dt),
            var other => throw new Xunit.Sdk.XunitException($"DB の時刻が読めない：{other}"),
        };

    protected static string D(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    // ---------- 持ち主の設定（4.3） ----------

    private readonly Dictionary<Guid, (Browser Browser, TestStaff Staff)> _admins = [];

    /// <summary>その医療機関の管理者（同じ利用者を使い回す。呼ぶたびに同じ test-user-21 を作ると2回目以降が重複で落ちる）。</summary>
    protected async Task<(Browser Browser, TestStaff Staff)> AdminOfAsync(Setup s)
    {
        if (!_admins.TryGetValue(s.Tenant.Id, out var admin))
            _admins[s.Tenant.Id] = admin = await LoginStaffAsync(s.Tenant, "test-user-21", "架空 管理者", Role.Admin);
        return admin;
    }

    /// <summary>JSON の中の文字列と数の値を、逃がし書き（\uXXXX）にせず元の文字のまま並べた文字列にする（語が含まれるかを比べるため。全角の空白も逃がされるので ToJsonString は使えない）。</summary>
    protected static string Plain(JsonNode? node) => node switch
    {
        null => "",
        JsonObject o => string.Join("\n", o.Select(kv => kv.Key + "=" + Plain(kv.Value))),
        JsonArray a => string.Join("\n", a.Select(Plain)),
        JsonValue v => v.TryGetValue<string>(out var str) ? str : v.ToJsonString(),
        _ => node.ToJsonString(),
    };

    protected async Task<HttpResponseMessage> PutOwnerAsync(Browser admin, Setup s, string? owner)
    {
        _ownerRevisions.TryGetValue(s.Tenant.Id, out var revision);
        var response = await admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(OwnerKey), new JsonObject
        {
            ["value"] = owner,
            ["useDefault"] = owner is null,
            ["expectedRevision"] = revision,
            ["reason"] = "試験の設定の変更",
        });
        if (response.IsSuccessStatusCode) _ownerRevisions[s.Tenant.Id] = revision + 1;
        return response;
    }

    /// <summary>持ち主の設定を変える（管理者。200 を確かめる）。</summary>
    protected async Task SetOwnerAsync(Setup s, string owner)
    {
        var (admin, _) = await AdminOfAsync(s);
        var response = await PutOwnerAsync(admin, s, owner);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"持ち主の設定の変更が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    // ---------- 模擬の相手（レセコンの側） ----------

    protected object AdapterObject()
    {
        var adapterType = BillingReflection.Find("IReceiptSystemAdapter");
        return InnerAdapter ?? Services.GetService(adapterType) ?? throw new Xunit.Sdk.XunitException("IReceiptSystemAdapter が登録されていない。");
    }

    protected MockTestMeans Means() => new(AdapterObject());

    /// <summary>レセコンの側に受付を作り、相手の識別子を返す（receipt_system の医療機関の受付画面で受け付けられた来院を模す）。</summary>
    protected string ReceiptSide(Guid tenant, string number, DateOnly date, string? nameKana, DateOnly? birth, string department = "01", string physician = "D0001", TimeOnly? time = null) =>
        Means().CreateReceiptSideVisit(tenant, new ReceiptSideVisit(number, date, department, time ?? new TimeOnly(9, 30, 0), physician, nameKana, birth));

    /// <summary>その医療機関・その日の ListVisitsAsync を Unknown にする（設計メモ 6.6 の FailVisitList。反射で呼ぶ）。</summary>
    protected void FailVisitList(Guid tenant, DateOnly date, bool restore = false)
    {
        var controlType = AdapterObject().GetType().Assembly.GetType("Zero.ReceiptSystem.Mock.MockReceiptSystemControl")
            ?? throw new Xunit.Sdk.XunitException("MockReceiptSystemControl がない。");
        var control = Activator.CreateInstance(controlType, AdapterObject())!;
        if (restore)
        {
            var restoreMethod = controlType.GetMethod("RestoreVisitList", [typeof(TenantId), typeof(DateOnly)])
                ?? throw new Xunit.Sdk.XunitException("MockReceiptSystemControl.RestoreVisitList(TenantId, DateOnly) がない（設計メモ 6.6）。");
            restoreMethod.Invoke(control, [new TenantId(tenant), date]);
            return;
        }

        var causeType = BillingReflection.Find("UnknownCause");
        var fail = controlType.GetMethod("FailVisitList", [typeof(TenantId), typeof(DateOnly), causeType])
            ?? throw new Xunit.Sdk.XunitException("MockReceiptSystemControl.FailVisitList(TenantId, DateOnly, UnknownCause) がない（設計メモ 6.6）。");
        fail.Invoke(control, [new TenantId(tenant), date, Enum.Parse(causeType, "Timeout")]);
    }

    // ---------- 患者 ----------

    protected sealed record Person429(string PatientId, string ZeroNumber, string NameKana, DateOnly BirthDate);

    /// <summary>カナが他と重ならない架空の患者を登録し、（number があれば）レセコンの患者番号を対応づける。</summary>
    protected static async Task<Person429> PatientAsync(Setup s, int i, string? number)
    {
        var body = Distinct(i);
        var registered = await RegisterOkAsync(s.Clerk, body);
        if (number is not null) await LinkReceiptOkAsync(s.Clerk, registered.Id, number, registered.Number);
        return new Person429(registered.Id, registered.Number, (string)body["nameKana"]!,
            DateOnly.ParseExact((string)body["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>ZERO の受付だけを作る（記録は書かない）。</summary>
    protected static async Task<string> EncounterAsync(Setup s, string patientId, Guid? department = null, string? sameDayReason = null, bool acknowledged = false) =>
        await CreateOkAsync(s.Clerk, CreateBody(patientId, s, department, sameDayReason: sameDayReason, acknowledged: acknowledged));

    // ---------- 3つの口（6.4） ----------

    protected static Task<HttpResponseMessage> ListReceiptVisitsAsync(Browser browser, DateOnly date) =>
        browser.GetAsync($"{ReceiptVisits}?date={D(date)}");

    protected static async Task<JsonArray> ReceiptItemsOkAsync(Browser browser, DateOnly date)
    {
        var response = await ListReceiptVisitsAsync(browser, date);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"レセコンの受付の一覧が {(int)response.StatusCode}: {text}");
        return (JsonNode.Parse(text)!["items"] as JsonArray) ?? throw new Xunit.Sdk.XunitException($"応答に items の配列がない（試験の推測 (2)）：{text}");
    }

    protected static JsonNode ItemOf(JsonArray items, string visitRef) =>
        items.FirstOrDefault(i => (string?)i!["externalVisitRef"] == visitRef) ?? throw new Xunit.Sdk.XunitException($"一覧に受付 {visitRef} がない：{items.ToJsonString()}");

    protected static Task<HttpResponseMessage> LinkVisitAsync(Browser browser, string encounterId, string patientId, DateOnly date, string visitRef, bool? identityConfirmed = true)
    {
        var body = new JsonObject { ["patientId"] = patientId, ["serviceDate"] = D(date), ["externalVisitRef"] = visitRef };
        if (identityConfirmed is not null) body["identityConfirmed"] = identityConfirmed;
        return browser.PostAsync($"{Enc}/{encounterId}/receipt-visit-link", body);
    }

    protected static JsonObject CreateFromBody(Setup s, string patientId, DateOnly date, string visitRef, Guid? requestId = null, Guid? physician = null,
        string? appointmentId = null, bool? revertNoShow = null, bool? identityConfirmed = true, bool? identityLinkAcknowledged = null, string visitKind = "first")
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["serviceDate"] = D(date),
            ["externalVisitRef"] = visitRef,
            ["patientId"] = patientId,
            ["attendingPhysician"] = (physician ?? s.PhysicianStaff.StaffId).ToString(),
            ["visitKind"] = visitKind,
        };
        if (appointmentId is not null) body["appointmentId"] = appointmentId;
        if (revertNoShow is not null) body["revertNoShow"] = revertNoShow;
        if (identityConfirmed is not null) body["identityConfirmed"] = identityConfirmed;
        if (identityLinkAcknowledged is not null) body["identityLinkAcknowledged"] = identityLinkAcknowledged;
        return body;
    }

    protected static Task<HttpResponseMessage> CreateFromReceiptAsync(Browser browser, JsonObject body) => browser.PostAsync(CreateFromReceipt, body);

    /// <summary>状態と問題の種類（urn:zero:problem:符号）を確かめ、本文を返す。</summary>
    protected static async Task<JsonNode?> AssertStatusAsync(HttpResponseMessage response, HttpStatusCode status, string? problem = null)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"期待 {(int)status} {problem}、実際 {(int)response.StatusCode}：{text}");
        var json = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
        if (problem is not null) Assert.Equal(Problem(problem), (string?)json?["type"]);
        return json;
    }

    // ---------- 台帳と受付の数 ----------

    protected Task<long> VisitLinksAsync(TestTenant tenant) => CountAsync("visit_link", tenant);

    protected async Task<long> VisitLinksOfAsync(string encounterId) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM billing_link.visit_link WHERE encounter_id = @e", ("e", Guid.Parse(encounterId))), System.Globalization.CultureInfo.InvariantCulture);

    protected async Task<IReadOnlyDictionary<string, object?>?> VisitLinkRowAsync(string encounterId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT encounter_id, patient_id, patient_link_id, external_patient_number, service_date, receipt_department_code, external_visit_ref, owner, source_attempt_id FROM billing_link.visit_link WHERE encounter_id = @e",
            connection);
        command.Parameters.AddWithValue("e", Guid.Parse(encounterId));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        if (!await reader.ReadAsync(Ct)) return null;
        var row = new Dictionary<string, object?>();
        for (var i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
        Assert.False(await reader.ReadAsync(Ct), "1つの受付に visit_link が2行ある");
        return row;
    }

    /// <summary>所有者の接続で visit_link を1行入れる（結び付けの確かめを越えた状態を作る試験だけ。設計メモ M3B-07・08）。</summary>
    protected async Task InsertVisitLinkAsOwnerAsync(Setup s, string encounterId, string patientId, string number, DateOnly date, string visitRef, string department = "01")
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            INSERT INTO billing_link.visit_link (id, tenant_id, encounter_id, patient_id, patient_link_id, external_patient_number, service_date,
              receipt_department_code, external_visit_ref, owner, source_attempt_id, linked_at, linked_by)
            SELECT gen_random_uuid(), @t, @e, @p, c.link_id, c.external_patient_number, @d, @dep, @r, 'receipt_system', NULL, now(), @by
            FROM billing_link.patient_link_current c WHERE c.tenant_id = @t AND c.patient_id = @p AND c.external_patient_number = @n
            """, connection);
        command.Parameters.AddWithValue("t", s.Tenant.Id);
        command.Parameters.AddWithValue("e", Guid.Parse(encounterId));
        command.Parameters.AddWithValue("p", Guid.Parse(patientId));
        command.Parameters.AddWithValue("n", number);
        command.Parameters.AddWithValue("d", date);
        command.Parameters.AddWithValue("dep", department);
        command.Parameters.AddWithValue("r", visitRef);
        command.Parameters.AddWithValue("by", s.ClerkStaffId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    /// <summary>
    /// 所有者の接続で、患者番号 number の対応を from の患者から to の患者へ付け替える（from には別の番号 fromNew を付ける）。
    /// M2.5 の対応の表は付け替えの行（replaces_link_id）を持てないので、新しい記録を足して、いまの対応の行を書き換える（試験の準備だけ）。
    /// </summary>
    protected async Task MovePatientLinkAsOwnerAsync(Setup s, string number, string fromPatientId, string fromNewNumber, string toPatientId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            WITH a AS (
              INSERT INTO billing_link.patient_link (id, tenant_id, patient_id, external_patient_number, linked_at, linked_by, verification)
              VALUES (gen_random_uuid(), @t, @from, @fromNew, now(), @by, 'not_verified') RETURNING id)
            UPDATE billing_link.patient_link_current SET link_id = (SELECT id FROM a), external_patient_number = @fromNew WHERE tenant_id = @t AND patient_id = @from;
            WITH b AS (
              INSERT INTO billing_link.patient_link (id, tenant_id, patient_id, external_patient_number, linked_at, linked_by, verification)
              VALUES (gen_random_uuid(), @t, @to, @n, now(), @by, 'not_verified') RETURNING id)
            INSERT INTO billing_link.patient_link_current (tenant_id, patient_id, link_id, external_patient_number)
            SELECT @t, @to, id, @n FROM b
            ON CONFLICT (tenant_id, patient_id) DO UPDATE SET link_id = EXCLUDED.link_id, external_patient_number = EXCLUDED.external_patient_number;
            """, connection);
        command.Parameters.AddWithValue("t", s.Tenant.Id);
        command.Parameters.AddWithValue("from", Guid.Parse(fromPatientId));
        command.Parameters.AddWithValue("fromNew", fromNewNumber);
        command.Parameters.AddWithValue("to", Guid.Parse(toPatientId));
        command.Parameters.AddWithValue("n", number);
        command.Parameters.AddWithValue("by", s.ClerkStaffId);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>予約を所有者の接続で入れる（AppointmentTestBase.SeedBookedAsync と同じ形。予約済み・指定の日）。</summary>
    protected async Task<string> SeedBookedAsync(Setup s, string patientId, DateOnly date, string time = "09:00")
    {
        var id = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task Exec(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await Exec("INSERT INTO reception.appointment (id, tenant_id, patient_id, created_by, identity_link_acknowledged, create_request_id) VALUES (@i, @t, @p, @by, false, gen_random_uuid())",
            ("i", id), ("t", s.Tenant.Id), ("p", Guid.Parse(patientId)), ("by", s.ClerkStaffId));
        await Exec("INSERT INTO reception.appointment_event (id, tenant_id, appointment_id, sequence, previous_sequence, from_status, to_status, cause, service_date, start_time, " +
                   "duration_minutes, department_id, attending_physician, kind, memo, changed_by) " +
                   "VALUES (gen_random_uuid(), @t, @i, 1, NULL, NULL, 'booked', 'created', @d, @time::time, 15, @dep, @ph, 'consultation', NULL, @by)",
            ("t", s.Tenant.Id), ("i", id), ("d", date), ("time", time), ("dep", s.Internal), ("ph", s.PhysicianStaff.StaffId), ("by", s.ClerkStaffId));
        await Exec("INSERT INTO reception.appointment_state (tenant_id, appointment_id, status, service_date, last_sequence, updated_at) VALUES (@t, @i, 'booked', @d, 1, now())",
            ("t", s.Tenant.Id), ("i", id), ("d", date));
        await tx.CommitAsync(Ct);
        return id.ToString();
    }

    protected async Task<string?> AppointmentStatusAsync(string appointmentId) =>
        (string?)await ScalarAdminAsync("SELECT status FROM reception.appointment_state WHERE appointment_id = @a", ("a", Guid.Parse(appointmentId)));

    protected async Task<long> DenialsAsync(TestTenant tenant, string? operation = null) =>
        Convert.ToInt64(operation is null
            ? await ScalarAdminAsync("SELECT count(*) FROM access.authorization_denial WHERE tenant_id = @t", ("t", tenant.Id))
            : await ScalarAdminAsync("SELECT count(*) FROM access.authorization_denial WHERE tenant_id = @t AND operation = @o", ("t", tenant.Id), ("o", operation)),
            System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>その患者IDを持つ監査の行の数（操作の名前を問わない。推測 (6)）。</summary>
    protected async Task<long> AuditRowsOfPatientAsync(TestTenant tenant, string patientId) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND patient_id = @p",
            ("t", tenant.Id), ("p", Guid.Parse(patientId))), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>何も書かれていないことの確かめに使う数（受付・結び付け・送信・試行・結果）。</summary>
    protected async Task<long[]> WrittenAsync(TestTenant tenant) =>
        [await CountEncountersAsync(tenant), await VisitLinksAsync(tenant), await SubmissionsAsync(tenant), await AttemptsAsync(tenant), await ResultsAsync(tenant)];

    /// <summary>レセコンの側に ZERO から届いた来院の数（送信が届かないことの確かめ）。</summary>
    protected int Received(Guid tenant) => Mock().ReceivedCount(tenant);

    // ---------- 差し替え（DispatchProxy） ----------

    public abstract class InnerHolder : DispatchProxy
    {
        public object? Inner { get; set; }

        protected object? Forward(MethodInfo method, object?[]? args)
        {
            try
            {
                return method.Invoke(Inner, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }
    }

    public class StaffDirectoryProxy : InnerHolder
    {
        public HashSet<Guid> Denied { get; set; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == "CanStaffPerformAsync" && args is [StaffId staff, var operation, ..]
                && Denied.Contains(staff.Value) && operation?.ToString() == "appointment.manage")
            {
                return Task.FromResult(false);
            }

            return Forward(targetMethod, args);
        }
    }

    public class PatientDirectoryProxy : InnerHolder
    {
        public Issue429Base? Owner { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name is "GetIdentityKeyAsync" or "GetIdentityKeysAsync" && Owner?.BeforeIdentityKeyRead is { } hook)
            {
                Owner.BeforeIdentityKeyRead = null;
                hook().GetAwaiter().GetResult();
            }

            return Forward(targetMethod, args);
        }
    }
}