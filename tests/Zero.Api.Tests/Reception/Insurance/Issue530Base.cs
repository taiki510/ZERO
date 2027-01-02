using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception.Insurance;

/// <summary>
/// 受付の保険の選択と資格確認（#530、リスクA）の受入試験の共通部分。実装より先に qa が書いた（設計メモ docs/specs/reception-insurance.md）。
/// モジュールの型はまだないので、HTTP の形（6・7節）と DB の表（5節）だけを使う。人・保険の値はすべて架空（番号は insurance.md 8.4節の形）。
/// 設計メモが決めていなくて推測した点：
///  (1) 「設定で insurance.record(.view) を外す」の道具は設計メモにない（Req701Table に設定の鍵がない）。RemoveRoleFromOperationAsync に1か所だけ置いた（実装で、試験の構成の IStaffDirectory の包みに直した）。
///  (2) 拒否の記録は access.authorization_denial の行数で数える（操作の符号の列の値は照らさない）。
///  (3) 一覧・受付1件の応答の配列名は items、受付1件の項目は 6.4節の名前そのまま。
/// </summary>
public abstract class Issue530Base : ReceptionTestBase
{
    protected const string Problem = "urn:zero:problem:";

    protected sealed record Ctx(
        Setup S, Browser Nurse, TestStaff NurseStaff, Browser Dietitian, Browser Admin, Browser Physician, string PatientId, string EncounterId, DateOnly ServiceDate);

    protected sealed record Ins(string InsuranceId, string VersionId);

    /// <summary>架空の医療機関・診療科・職員（医事・看護師・管理栄養士・管理者・医師）・患者1人・その受付1件を用意する。</summary>
    protected async Task<Ctx> NewCtxAsync(string code = "kakuu-530", int patientNo = 1)
    {
        var s = await SetUpReceptionAsync(code, "架空第五三〇クリニック " + code);
        var (nurse, nurseStaff) = await LoginStaffAsync(s.Tenant, "test-user-02", "架空 看護一", Role.Nurse);
        var (dietitian, _) = await LoginStaffAsync(s.Tenant, "test-user-03", "架空 栄養一", Role.Dietitian);
        var (admin, _) = await LoginStaffAsync(s.Tenant, "test-user-04", "架空 管理一", Role.Admin);
        var patient = await RegisterOkAsync(s.Clerk, Person(patientNo));
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var date = DateOnly.Parse((string)(await GetEncounterAsync(s.Clerk, encounterId))["serviceDate"]!, System.Globalization.CultureInfo.InvariantCulture);
        return new Ctx(s, nurse, nurseStaff, dietitian, admin, s.Physician, patient.Id, encounterId, date);
    }

    /// <summary>同じ医療機関の別の患者と、その受付。</summary>
    protected static async Task<(string PatientId, string EncounterId)> AddPatientWithEncounterAsync(Ctx c, int patientNo)
    {
        var patient = await RegisterOkAsync(c.S.Clerk, Person(patientNo));
        return (patient.Id, await CreateOkAsync(c.S.Clerk, CreateBody(patient.Id, c.S)));
    }

    // ---- 患者の保険（#90 の API。候補をつくる準備） ----

    protected static string InsPath(string pid) => $"/api/patients/{pid}/insurances";

    protected static JsonObject MedicalBody(int i = 3, string? from = "2026-04-01", string? to = null) => new()
    {
        ["kind"] = "medical", ["insurerNumber"] = $"060000{i:D2}", ["insuredSymbol"] = "カクウ１", ["insuredNumber"] = "1234", ["insuredBranch"] = "00",
        ["insuredRelationship"] = "insured", ["validFrom"] = from, ["validTo"] = to,
    };

    protected static JsonObject PublicBody(int i = 4, string? from = null, string? to = null) => new()
    {
        ["kind"] = "public_expense", ["payerNumber"] = $"540000{i:D2}", ["recipientNumber"] = $"{i:D7}", ["validFrom"] = from, ["validTo"] = to,
    };

    protected static async Task<Ins> RecordInsAsync(Browser b, string pid, JsonObject content)
    {
        var body = (JsonObject)content.DeepClone();
        body["patientId"] = pid;
        body["requestId"] = Guid.NewGuid().ToString();
        var r = await b.PostAsync(InsPath(pid), body);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var j = (await JsonOf(r))!;
        return new Ins((string)j["insuranceId"]!, (string)j["version"]!["versionId"]!);
    }

    /// <summary>保険を直して新しい版を作る（古い版は選べなくなる）。</summary>
    protected static async Task<string> UpdateInsAsync(Browser b, string pid, Ins ins, JsonObject content)
    {
        var body = (JsonObject)content.DeepClone();
        body.Remove("kind");
        body["patientId"] = pid;
        body["expectedVersionId"] = ins.VersionId;
        var r = await b.PostAsync($"{InsPath(pid)}/{ins.InsuranceId}/versions", body);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (string)(await JsonOf(r))!["version"]!["versionId"]!;
    }

    protected static async Task RetractInsAsync(Browser b, string pid, Ins ins)
    {
        var r = await b.PostAsync($"{InsPath(pid)}/{ins.InsuranceId}/retraction",
            new JsonObject { ["patientId"] = pid, ["expectedVersionId"] = ins.VersionId, ["reason"] = "別の患者に記録した" });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode); // #90 の取り消しの口は、取り消しの版を作って 201 を返す
    }

    protected static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    // ---- 受付の保険の選択・資格確認（6節） ----

    protected static string SelPath(string encounterId) => $"{Enc}/{encounterId}/insurance-selections";

    protected static string ChkPath(string encounterId) => $"{Enc}/{encounterId}/eligibility-checks";

    protected static JsonObject SelBody(string patientId, string? medical, string[]? publics = null, string? expected = null, Guid? requestId = null) => new()
    {
        ["patientId"] = patientId,
        ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
        ["expectedSelectionId"] = expected,
        ["medical"] = medical,
        ["publicExpenses"] = new JsonArray((publics ?? []).Select(p => (JsonNode?)JsonValue.Create(p)).ToArray()),
    };

    protected static JsonObject ChkBody(string patientId, string outcome, string? method = null, string? insuranceId = null, string? targetKind = null, Guid? requestId = null) => new()
    {
        ["patientId"] = patientId,
        ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
        ["outcome"] = outcome,
        ["method"] = method,
        ["insuranceId"] = insuranceId,
        ["targetKind"] = targetKind,
    };

    protected static Task<HttpResponseMessage> SelectAsync(Browser b, Ctx c, JsonObject body) => b.PostAsync(SelPath(c.EncounterId), body);

    protected static Task<HttpResponseMessage> CheckAsync(Browser b, Ctx c, JsonObject body) => b.PostAsync(ChkPath(c.EncounterId), body);

    protected static async Task<JsonNode> SelectOkAsync(Browser b, Ctx c, JsonObject body)
    {
        var r = await SelectAsync(b, c, body);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (await JsonOf(r))!;
    }

    protected static async Task<JsonNode> CheckOkAsync(Browser b, Ctx c, JsonObject body)
    {
        var r = await CheckAsync(b, c, body);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (await JsonOf(r))!;
    }

    protected static async Task AssertProblemIsAsync(HttpResponseMessage r, HttpStatusCode status, string type)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == status, $"{(int)r.StatusCode} {text}");
        Assert.Equal(Problem + type, (string?)JsonNode.Parse(text)?["type"]);
    }

    protected static async Task<string> BodyTextAsync(HttpResponseMessage r) => await r.Content.ReadAsStringAsync(Ct);

    // ---- DB の読み（管理用の接続） ----

    protected async Task<long> CountAsync(string sql, params (string Name, object Value)[] p) =>
        Convert.ToInt64(await ScalarAdminAsync(sql, p), System.Globalization.CultureInfo.InvariantCulture);

    protected Task<long> SelectionsAsync(Ctx c) => CountAsync("SELECT count(*) FROM reception.encounter_insurance_selection WHERE tenant_id = @t", ("t", c.S.Tenant.Id));

    protected Task<long> MembersAsync(Ctx c) => CountAsync("SELECT count(*) FROM reception.encounter_insurance_selection_member WHERE tenant_id = @t", ("t", c.S.Tenant.Id));

    protected Task<long> ChecksAsync(Ctx c) => CountAsync("SELECT count(*) FROM reception.encounter_eligibility_check WHERE tenant_id = @t", ("t", c.S.Tenant.Id));

    protected Task<long> PatientVerificationsAsync(Ctx c) => CountAsync("SELECT count(*) FROM patients.insurance_verification WHERE tenant_id = @t", ("t", c.S.Tenant.Id));

    protected Task<long> DenialRowsAsync(Ctx c) => CountAsync("SELECT count(*) FROM access.authorization_denial WHERE tenant_id = @t", ("t", c.S.Tenant.Id));

    /// <summary>何も書かれていないことの確かめ用：選択・中身・資格確認・患者の確かめ・監査（選択と資格確認と確かめ）・拒否の記録の数。</summary>
    protected async Task<long[]> WrittenAsync(Ctx c) =>
    [
        await SelectionsAsync(c), await MembersAsync(c), await ChecksAsync(c), await PatientVerificationsAsync(c),
        await CountAuditAsync(c.S.Tenant, "reception.insurance_selected", null),
        await CountAuditAsync(c.S.Tenant, "reception.eligibility_checked", null),
        await CountAuditAsync(c.S.Tenant, "patient.insurance_verified", null),
    ];

    /// <summary>
    /// 推測 (1)：ある職員から操作を外す。設計メモは道具を決めていない。実装の時点の医療機関の設定（tenant-settings.md、区分 Permission）は「△」の職種に
    /// 操作を広げるだけで、表の「○」「閲」を外す設定はない（insurance.record(.view) の設定の鍵もない）。そのため、試験の構成で IStaffDirectory を包み、
    /// この職種の試験の職員（看護師・医事職員）について、その操作の CanStaffPerformAsync だけを false にする（#530 の実装で、ここだけを直した）。
    /// 受付の保険の口は、追加の権限（insurance.record.view・insurance.record）をこの口で確かめる（reception-insurance.md 6.1節の1、6.2節の7）。
    /// </summary>
    protected Task RemoveRoleFromOperationAsync(Ctx c, string operation, string role)
    {
        var staff = role switch
        {
            "nurse" => c.NurseStaff.StaffId,
            "clerk" => c.S.ClerkStaffId,
            _ => throw new ArgumentOutOfRangeException(nameof(role), role, "この試験の道具が外せるのは看護師・医事職員だけ"),
        };
        lock (_removed)
        {
            _removed.Add((staff, operation));
        }

        return Task.CompletedTask;
    }

    private readonly HashSet<(Guid Staff, string Operation)> _removed = [];

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureTestServices(services =>
        {
            var inner = services.Last(s => s.ServiceType == typeof(IStaffDirectory));
            services.Remove(inner);
            services.Add(new ServiceDescriptor(typeof(IStaffDirectory), sp =>
            {
                var directory = (IStaffDirectory)(inner.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, inner.ImplementationType!));
                return new RemovingStaffDirectory(directory, (staff, operation) =>
                {
                    lock (_removed)
                    {
                        return _removed.Contains((staff.Value, operation.Id));
                    }
                });
            }, inner.Lifetime));
        });
    }

    /// <summary>外した（職員, 操作）の組だけ CanStaffPerformAsync を false にし、ほかはそのまま渡す。</summary>
    private sealed class RemovingStaffDirectory(IStaffDirectory inner, Func<StaffId, Operation, bool> removed) : IStaffDirectory
    {
        public Task<IReadOnlyDictionary<StaffId, string>> GetDisplayNamesAsync(IReadOnlyCollection<StaffId> staff, CancellationToken cancellationToken) =>
            inner.GetDisplayNamesAsync(staff, cancellationToken);

        public Task<IReadOnlyList<PhysicianCandidate>> ListActivePhysiciansAsync(CancellationToken cancellationToken) => inner.ListActivePhysiciansAsync(cancellationToken);

        public Task<bool> IsActivePhysicianAsync(StaffId staff, CancellationToken cancellationToken) => inner.IsActivePhysicianAsync(staff, cancellationToken);

        public Task<bool> HasPhysicianRoleAsync(StaffId staff, CancellationToken cancellationToken) => inner.HasPhysicianRoleAsync(staff, cancellationToken);

        public Task<IReadOnlyList<PhysicianRoleStaff>> ListPhysicianRoleStaffAsync(IReadOnlyCollection<StaffId> alsoInclude, CancellationToken cancellationToken) =>
            inner.ListPhysicianRoleStaffAsync(alsoInclude, cancellationToken);

        public Task<IReadOnlyDictionary<StaffId, StaffAccount>> GetAccountsAsync(IReadOnlyCollection<StaffId> staff, CancellationToken cancellationToken) =>
            inner.GetAccountsAsync(staff, cancellationToken);

        public Task<IReadOnlyDictionary<StaffId, bool>> GetLoginStatesAsync(IReadOnlyCollection<StaffId> staff, CancellationToken cancellationToken) =>
            inner.GetLoginStatesAsync(staff, cancellationToken);

        public async Task<bool> CanStaffPerformAsync(StaffId staff, Operation operation, CancellationToken cancellationToken) =>
            !removed(staff, operation) && await inner.CanStaffPerformAsync(staff, operation, cancellationToken);

        public Task<IReadOnlyList<StaffWithRoles>> ListStaffWithOperationAsync(Operation operation, CancellationToken cancellationToken) =>
            inner.ListStaffWithOperationAsync(operation, cancellationToken);

        public Task<IReadOnlyDictionary<StaffId, bool>> GetStaffOperationStatesAsync(IReadOnlyCollection<StaffId> staff, Operation operation, CancellationToken cancellationToken) =>
            inner.GetStaffOperationStatesAsync(staff, operation, cancellationToken);

        public Task<IReadOnlyList<IReadOnlyList<string>>> GetRolesAtAsync(IReadOnlyList<(StaffId Staff, DateTimeOffset At)> uses, CancellationToken cancellationToken) =>
            inner.GetRolesAtAsync(uses, cancellationToken);
    }
}
