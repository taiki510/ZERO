using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 検査の指示と結果の有無の読み（#562、リスクA）の受入試験：LM-3（何を返すか）、LM-4（出さないもの）、LM-5（認可・医療機関の分離・監査）。
/// 設計メモ docs/specs/missed-lab-follow-up.md 4.1〜4.3・10.1、ADR-0060。土台と推測は <see cref="Issue562ZeroTestBase"/>。
/// </summary>
[Trait("Issue", "562")]
[Trait("Status", "Pending")]
public sealed class Issue562LabReadTests : Issue562ZeroTestBase
{
    private const string OrdersSearched = "fhir.service_requests_searched";
    private const string ReportsSearched = "fhir.diagnostic_reports_searched";

    // ---------- LM-3：指示 ----------

    [Fact]
    [Trait("Req", "LM-3")]
    public async Task LM3_service_request_returns_only_finalized_outside_orders_and_cancelled_ones_as_revoked()
    {
        var c = await LrSetupAsync(); // O1（次回の受診時・外注）
        var later = Iso(c.Today, 30);
        var (sameDay, _) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1, "same_day");
        var (dated, _) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1, "date", later);
        var (inside, _) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1, "same_day", null, "inside");
        var (cancelled, version) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1, "same_day");
        AssertSuccess(await CancelLabAsync(c.S.Physician, cancelled, c.P1, c.E1, version));
        var (discarded, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        AssertSuccessOrNoContent(await DiscardLabAsync(c.S.Physician, discarded, c.P1, c.E1, revision));
        var (draft, _) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);

        var result = await OrdersAsync(c.S.Clerk, c.P1);

        Assert.True(result.Status == 200, $"{result.Status}：{result.Json}");
        Assert.Equal(new[] { c.O1, sameDay, dated, cancelled }.Order(StringComparer.Ordinal), result.Ids);
        foreach (var hidden in new[] { inside, discarded, draft, c.O2 }) Assert.DoesNotContain(hidden, result.Json, StringComparison.Ordinal);
        Assert.Equal("revoked", (string?)result.ById(cancelled)["status"]);
        foreach (var id in new[] { c.O1, sameDay, dated }) Assert.Equal("active", (string?)result.ById(id)["status"]);
        // 検査の日：当日＝診療日、日付の指定＝その日、次回の受診時＝出さない
        Assert.Equal(c.Today, (string?)result.ById(sameDay)["occurrenceDateTime"]);
        Assert.Equal(later, (string?)result.ById(dated)["occurrenceDateTime"]);
        Assert.False(result.ById(c.O1).AsObject().ContainsKey("occurrenceDateTime"), "次回の受診時の指示に occurrenceDateTime がある");
        Assert.All(result.Resources, r =>
        {
            Assert.Equal($"Patient/{c.P1}", (string?)r["subject"]!["reference"]);
            Assert.Equal($"Encounter/{c.E1}", (string?)r["encounter"]!["reference"]);
            Assert.Equal("order", (string?)r["intent"]);
            Assert.Equal(LabOrderSystem, (string?)r["identifier"]![0]!["system"]);
            Assert.Equal((string?)r["id"], (string?)r["identifier"]![0]!["value"]);
        });
        // 確定した日時
        var finalized = (DateTime)(await ScalarAdminAsync("SELECT finalized_at FROM orders.lab_order_version WHERE lab_order_id = @o", ("o", Guid.Parse(sameDay))))!;
        var authored = DateTimeOffset.Parse((string)result.ById(sameDay)["authoredOn"]!, CultureInfo.InvariantCulture);
        Assert.InRange((authored - new DateTimeOffset(finalized, TimeSpan.Zero)).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    [Fact]
    [Trait("Req", "LM-3")]
    public async Task LM3_occurrence_search_returns_no_undated_order_and_authored_search_uses_the_finalized_day()
    {
        var c = await LrSetupAsync();
        var (sameDay, _) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1, "same_day");
        var (dated, _) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1, "date", Iso(c.Today, 30));

        async Task<string[]> Ids(string name, int plusDays)
        {
            var result = await OrdersAsync(c.S.Clerk, c.P1, P(name, "ge" + Iso(c.Today, plusDays)));
            Assert.True(result.Status == 200, $"{name} +{plusDays}日：{result.Status} {result.Json}");
            return result.Ids;
        }

        Assert.Equal(new[] { sameDay, dated }.Order(StringComparer.Ordinal), await Ids("occurrence", -400)); // 日付のない O1 は返らない
        Assert.Equal([dated], await Ids("occurrence", 1));
        Assert.Equal([dated], await Ids("occurrence", 30));
        Assert.Empty(await Ids("occurrence", 31));
        Assert.Equal(new[] { c.O1, sameDay, dated }.Order(StringComparer.Ordinal), await Ids("authored", 0)); // 検査の日が先でも、確定した日で引ける
        Assert.Empty(await Ids("authored", 1));
    }

    // ---------- LM-3：報告 ----------

    [Fact]
    [Trait("Req", "LM-3")]
    public async Task LM3_diagnostic_report_returns_only_reports_with_a_live_link_to_the_patient_and_omits_based_on_without_an_order()
    {
        var c = await LrSetupAsync();
        await ImportOkAsync(c.S.Clerk, File([R("LR-1", c.O1, c.N1, c.Today), R("LR-2", "", c.N1, c.Today), R("LR-3", "", c.N1, c.Today)]));
        var matched = await ReportIdAsync(c, "LR-1");
        var noOrder = await ReportIdAsync(c, "LR-2");
        var unmatched = await ReportIdAsync(c, "LR-3");
        AssertSuccess(await LinkNoOrderAsync(c, noOrder, c.P1, reason: "指示のない結果"));

        var result = await ReportsAsync(c.S.Clerk, c.P1);

        Assert.True(result.Status == 200, $"{result.Status}：{result.Json}");
        Assert.Equal(new[] { matched, noOrder }.Order(StringComparer.Ordinal), result.Ids);
        Assert.DoesNotContain(unmatched, result.Json, StringComparison.Ordinal); // どの患者にも結び付いていない報告は出ない
        Assert.Equal($"ServiceRequest/{c.O1}", (string?)Assert.Single(result.ById(matched)["basedOn"]!.AsArray())!["reference"]);
        Assert.False(result.ById(noOrder).AsObject().ContainsKey("basedOn"), "患者だけに結び付いた報告に basedOn がある");
        Assert.All(result.Resources, r =>
        {
            Assert.Equal("final", (string?)r["status"]);
            Assert.Equal($"Patient/{c.P1}", (string?)r["subject"]!["reference"]);
            Assert.Equal(c.Today, (string?)r["effectiveDateTime"]);
            Assert.Equal(LabReportSystem, (string?)r["identifier"]![0]!["system"]);
        });
        Assert.Empty((await ReportsAsync(c.S.Clerk, c.P1, P("date", "ge" + Iso(c.Today, 1)))).Resources);
        Assert.Equal(2, (await ReportsAsync(c.S.Clerk, c.P1, P("date", "ge" + c.Today))).Resources.Count);
    }

    [Fact]
    [Trait("Req", "LM-3")]
    public async Task LM3_diagnostic_report_follows_the_live_link_when_it_is_cancelled_and_made_again_for_another_patient()
    {
        var c = await LrSetupAsync();
        await ImportOkAsync(c.S.Clerk, File([R("LR-1", c.O1, c.N1, c.Today)]));
        var report = await ReportIdAsync(c, "LR-1");
        Assert.Equal([report], (await ReportsAsync(c.S.Clerk, c.P1)).Ids);

        AssertSuccess(await UnlinkAsync(c.S.Clerk, report, 1, c.P1));
        Assert.Empty((await ReportsAsync(c.S.Clerk, c.P1)).Resources); // 結び付けを取り消した報告は「結果がある」に数えない
        Assert.Empty((await ReportsAsync(c.S.Clerk, c.P2)).Resources);

        AssertSuccess(await LinkOrderAsync(c, report, c.P2, c.O2, 2, "正しい患者に結び付け直す"));
        Assert.Empty((await ReportsAsync(c.S.Clerk, c.P1)).Resources);
        var moved = await ReportsAsync(c.S.Clerk, c.P2);
        Assert.Equal([report], moved.Ids);
        Assert.Equal($"Patient/{c.P2}", (string?)moved.Resources[0]["subject"]!["reference"]); // 患者は結び付けの患者
        Assert.Equal($"ServiceRequest/{c.O2}", (string?)moved.Resources[0]["basedOn"]![0]!["reference"]);
    }

    // ---------- LM-3：要求の形 ----------

    [Fact]
    [Trait("Req", "LM-3")]
    public async Task LM3_requests_without_patient_or_category_or_with_other_categories_or_both_dates_or_unknown_parameters_are_400()
    {
        var c = await LrSetupAsync();
        var ge = "ge" + c.Today;
        var patient = P("patient", c.P1);
        var lab = P("category", LabCategory);
        var bad = new (string Label, string Type, (string, string)[] Parameters)[]
        {
            ("指示：category がない", "ServiceRequest", [patient]),
            ("指示：patient がない", "ServiceRequest", [lab]),
            ("指示：category が2つ", "ServiceRequest", [patient, lab, lab]),
            ("指示：patient が2つ", "ServiceRequest", [patient, P("patient", c.P2), lab]),
            ("指示：LAB 以外", "ServiceRequest", [patient, P("category", "http://terminology.hl7.org/CodeSystem/v2-0074|RAD")]),
            ("指示：別の体系の LAB", "ServiceRequest", [patient, P("category", "http://example.org/other|LAB")]),
            ("指示：体系のない LAB", "ServiceRequest", [patient, P("category", "LAB")]),
            ("指示：authored と occurrence の両方", "ServiceRequest", [patient, lab, P("authored", ge), P("occurrence", ge)]),
            ("指示：authored が3つ", "ServiceRequest", [patient, lab, P("authored", ge), P("authored", ge), P("authored", ge)]),
            ("指示：知らない引数", "ServiceRequest", [patient, lab, P("code", "ZL9001")]),
            ("指示：date は受けない", "ServiceRequest", [patient, lab, P("date", ge)]),
            ("報告：category がない", "DiagnosticReport", [patient]),
            ("報告：patient がない", "DiagnosticReport", [lab]),
            ("報告：LAB 以外", "DiagnosticReport", [patient, P("category", "http://terminology.hl7.org/CodeSystem/v2-0074|RAD")]),
            ("報告：date が3つ", "DiagnosticReport", [patient, lab, P("date", ge), P("date", ge), P("date", ge)]),
            ("報告：知らない引数", "DiagnosticReport", [patient, lab, P("result", "x")]),
            ("報告：authored は受けない", "DiagnosticReport", [patient, lab, P("authored", ge)]),
        };
        foreach (var (label, type, parameters) in bad)
        {
            var result = await FhirAsync(c.S.Clerk, type, null, parameters);
            Assert.True(result.Status == 400, $"{label}：{result.Status}（400 でない）");
            Assert.Equal("OperationOutcome", (string?)result.Node["resourceType"]);
        }

        // 対照：正しい形は 200（すべてを拒む作りで通っていないこと）
        Assert.Equal(200, (await OrdersAsync(c.S.Clerk, c.P1, P("authored", ge))).Status);
        Assert.Equal(200, (await OrdersAsync(c.S.Clerk, c.P1, P("occurrence", ge), P("occurrence", "le" + Iso(c.Today, 30)))).Status);
        Assert.Equal(200, (await ReportsAsync(c.S.Clerk, c.P1, P("date", ge))).Status);
    }

    [Fact]
    [Trait("Req", "LM-3")]
    [Trait("Req", "LM-5")]
    public async Task LM3_LM5_500_orders_are_returned_and_the_501st_makes_the_search_422_with_a_failed_audit_of_its_own_kind()
    {
        var c = await LrSetupAsync();
        await CopyOrdersAsync(c, 499); // 元の O1 と合わせて500件
        var full = await OrdersAsync(c.S.Clerk, c.P1);
        Assert.True(full.Status == 200, $"500件：{full.Status}");
        Assert.Equal(500, full.Resources.Count);

        await CopyOrdersAsync(c, 1);
        var over = await OrdersAsync(c.S.Clerk, c.P1);
        Assert.Equal(422, over.Status);
        Assert.Equal("too-costly", over.IssueCode);
        Assert.Empty(over.Resources); // 一部だけを返して「全部」に見せない
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, OrdersSearched, c.P1, "failed"));
        Assert.Equal(0, await CountAuditAsync(c.S.Tenant, "fhir.encounters_searched", null));
        Assert.Equal(200, (await OrdersAsync(c.S.Clerk, c.P2)).Status); // 別の患者の検索は影響を受けない
    }

    // ---------- LM-4：出さないもの ----------

    private static readonly string[] ServiceRequestPaths =
    [
        "authoredOn", "category.coding.code", "category.coding.system", "encounter.reference", "id", "identifier.system", "identifier.value",
        "intent", "occurrenceDateTime", "resourceType", "status", "subject.reference",
    ];

    private static readonly string[] DiagnosticReportPaths =
    [
        "basedOn.reference", "category.coding.code", "category.coding.system", "code.coding.code", "code.coding.system", "effectiveDateTime", "id",
        "identifier.system", "identifier.value", "resourceType", "status", "subject.reference",
    ];

    /// <summary>値のある末端までの経路。配列は番号を書かない。</summary>
    private static IEnumerable<string> LeafPaths(JsonNode? node, string prefix = "") => node switch
    {
        JsonObject o => o.SelectMany(p => LeafPaths(p.Value, prefix.Length == 0 ? p.Key : $"{prefix}.{p.Key}")),
        JsonArray a => a.SelectMany(x => LeafPaths(x, prefix)),
        _ => [prefix],
    };

    [Fact]
    [Trait("Req", "LM-4")]
    public async Task LM4_the_json_elements_of_both_resources_are_exactly_the_listed_paths_including_nested_ones()
    {
        var c = await LrSetupAsync();
        await FinalizedLabAsync(c.S, c.M, c.P1, c.E1, "same_day");
        await ImportOkAsync(c.S.Clerk, File([R("LR-1", c.O1, c.N1, c.Today)]));

        var orders = await OrdersAsync(c.S.Clerk, c.P1);
        var reports = await ReportsAsync(c.S.Clerk, c.P1);

        Assert.Equal(2, orders.Resources.Count);
        Assert.Single(reports.Resources);
        // subject.display・encounter.display・basedOn.display、符号の表示の文字、meta などが1つ増えても落ちる
        Assert.Equal(ServiceRequestPaths, orders.Resources.SelectMany(r => LeafPaths(r)).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal(DiagnosticReportPaths, reports.Resources.SelectMany(r => LeafPaths(r)).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal("11502-2", (string?)reports.Resources[0]["code"]!["coding"]![0]!["code"]); // 報告の種類（検査の種類ではない）
        Assert.Equal("LAB", (string?)orders.Resources[0]["category"]![0]!["coding"]![0]!["code"]);
    }

    private static Type TypeOf(string assembly, string name) =>
        Assembly.Load(assembly).GetTypes().SingleOrDefault(t => t.Name == name) ?? throw new Xunit.Sdk.XunitException($"{assembly} に型 {name} がない（設計メモ 4.1・4.4）");

    private static string[] PropertyNames(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    [Trait("Req", "LM-4")]
    public void LM4_the_orders_read_types_have_exactly_the_listed_properties_and_only_fhirapi_can_be_given_them()
    {
        const string orders = "Zero.Modules.Orders";
        Assert.Equal(["Cancelled", "EncounterId", "FinalizedAt", "LabOrderId", "OccurrenceDate", "PatientId"], PropertyNames(TypeOf(orders, "StandardLabOrder")));
        Assert.Equal(["CollectedOn", "LabOrderId", "LabReportId", "PatientId"], PropertyNames(TypeOf(orders, "StandardLabReport")));
        var reads = TypeOf(orders, "IStandardApiLabReads");
        Assert.Equal(["ListOrdersForPatientsAsync", "ListReportsForPatientsAsync"], reads.GetMethods().Select(m => m.Name).Order(StringComparer.Ordinal));
        // この口を参照する部品が FhirApi だけであることは、実装の PR で Issue417BatchStructureAcceptanceTests の型の一覧に足して固定する（4.1）
    }

    [Fact]
    [Trait("Req", "LM-4")]
    public void LM4_the_facts_given_to_care_support_have_no_field_that_could_carry_a_test_name_value_or_physician()
    {
        // 事実の型の名前は設計メモに決めがないので、口の戻り値からたどれる診療支援層の型を全部見る。
        var method = TypeOf("Zero.CareSupport.Fhir", "IClinicalSource").GetMethod("ReadLabHistoriesAsync");
        Assert.True(method is not null, "IClinicalSource.ReadLabHistoriesAsync がない（設計メモ 4.4）");
        var seen = new HashSet<Type>();
        Walk(method!.ReturnType);

        void Walk(Type type)
        {
            if (type.IsArray) Walk(type.GetElementType()!);
            foreach (var argument in type.GetGenericArguments()) Walk(argument);
            if (type.Namespace?.StartsWith("Zero.", StringComparison.Ordinal) != true || !seen.Add(type) || type.IsEnum) return;
            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)) Walk(property.PropertyType);
            foreach (var derived in type.Assembly.GetTypes().Where(t => t != type && type.IsAssignableFrom(t))) Walk(derived);
        }

        Assert.NotEmpty(seen);
        // 日付を持つ事実は、指示（参照・状態・確定した日・受診の参照・日付）と報告（指示の参照・採取日）の2つだけで、項目の数も 4.4 のとおり
        var facts = seen.Where(t => !t.IsEnum && t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Any(p => (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType) == typeof(DateOnly))).ToList();
        Assert.Equal([2, 5], facts.Select(t => PropertyNames(t).Length).Order());
        string[] forbidden = ["Name", "Display", "Code", "Value", "Unit", "Specimen", "Physician", "Requester", "Staff", "Urgent", "Priority", "Accession", "Laboratory", "Note", "Text", "Conclusion"];
        var offending = seen.Where(t => !t.IsEnum).SelectMany(t => PropertyNames(t).Select(p => $"{t.Name}.{p}"))
            .Where(p => forbidden.Any(f => p[(p.IndexOf('.', StringComparison.Ordinal) + 1)..].Contains(f, StringComparison.Ordinal))).ToList();
        Assert.True(offending.Count == 0, "診療支援層に渡す事実に、検査の中身や人を運べる項目がある：" + string.Join("、", offending));
    }

    // ---------- LM-5：認可・分離・監査 ----------

    [Fact]
    [Trait("Req", "LM-5")]
    public async Task LM5_another_tenants_orders_and_reports_are_never_returned_in_single_or_batch_reads_and_leave_no_trace_of_the_patient()
    {
        var b = await LrSetupAsync("kakuu-02", "架空第二クリニック");
        await ImportOkAsync(b.S.Clerk, File([R("LR-B", b.O1, b.N1, b.Today)]));
        var a = await LrSetupAsync();
        await ImportOkAsync(a.S.Clerk, File([R("LR-A", a.O1, a.N1, a.Today)]));
        Assert.Equal([b.O1], (await OrdersAsync(b.S.Clerk, b.P1)).Ids); // 対照：B の職員には見える
        Assert.Single((await ReportsAsync(b.S.Clerk, b.P1)).Resources);
        var bAudit = await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action LIKE 'fhir.%'", ("t", b.S.Tenant.Id));
        var missing = Guid.NewGuid().ToString();

        var single = new[] { await OrdersAsync(a.S.Clerk, b.P1), await ReportsAsync(a.S.Clerk, b.P1) };
        var unknown = new[] { await OrdersAsync(a.S.Clerk, missing), await ReportsAsync(a.S.Clerk, missing) };
        var batch = await BatchAsync(a.S.Clerk,
            ("ServiceRequest", LabParams(b.P1)), ("DiagnosticReport", LabParams(b.P1)), ("ServiceRequest", LabParams(a.P1)), ("DiagnosticReport", LabParams(a.P1)));

        foreach (var result in single.Concat(unknown).Concat(batch.Take(2).Select(x => x.Result)))
        {
            Assert.True(result.Status == 200 && result.Resources.Count == 0, $"{result.Status}：{result.Json}"); // いない患者と同じ、0件
            foreach (var id in new[] { b.P1, b.O1, b.E1 }) Assert.DoesNotContain(id, result.Json, StringComparison.Ordinal);
        }

        Assert.Equal([a.O1], batch[2].Result.Ids); // 同じ束の A 自身の患者は読める
        Assert.Single(batch[3].Result.Resources);
        Assert.False(await AuditRowsContainAsync(a.S.Tenant, b.P1), "A の監査に B の患者が出ている");
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM access.authorization_denial d WHERE tenant_id = @t AND to_jsonb(d)::text LIKE '%' || @p || '%'", ("t", a.S.Tenant.Id), ("p", b.P1)));
        Assert.Equal(bAudit, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action LIKE 'fhir.%'", ("t", b.S.Tenant.Id)));
    }

    [Theory]
    [InlineData("ServiceRequest", OrdersSearched)]
    [InlineData("DiagnosticReport", ReportsSearched)]
    [Trait("Req", "LM-5")]
    public async Task LM5_a_client_without_the_search_scope_and_staff_without_the_care_operation_get_403_with_a_denial_record_and_a_denied_audit(string type, string action)
    {
        var c = await LrSetupAsync();
        await ImportOkAsync(c.S.Clerk, File([R("LR-1", c.O1, c.N1, c.Today)]));
        var (admin, _) = await StaffOfAsync(c.S.Tenant, Role.Admin, 91);
        var before = await CountDenialRowsAsync(c.S.Tenant);

        var attempts = new (string Label, Func<Task<FhirResult>> Read)[]
        {
            ("検査の範囲がないクライアント", () => LimitedAsync(c.S.Clerk, ["system/Patient.rs", "system/Encounter.s", "system/Appointment.s"], type, LabParams(c.P1))),
            ("1件の読みの範囲しかないクライアント", () => LimitedAsync(c.S.Clerk, [$"system/{type}.r"], type, LabParams(c.P1))),
            ("もう一方の検査の範囲だけのクライアント", () => LimitedAsync(c.S.Clerk, [type == "ServiceRequest" ? "system/DiagnosticReport.s" : "system/ServiceRequest.s"], type, LabParams(c.P1))),
            ("操作のない職員（管理者）", () => FhirAsync(admin, type, null, LabParams(c.P1))),
        };
        var denied = 0;
        foreach (var (label, read) in attempts)
        {
            var result = await read();
            Assert.True(result.Status == 403, $"{label}：{result.Status}（403 でない）");
            Assert.Equal("forbidden", result.IssueCode);
            Assert.DoesNotContain(c.O1, result.Json, StringComparison.Ordinal);
            denied++;
            Assert.True(await CountDenialRowsAsync(c.S.Tenant) == before + denied, $"{label}：拒否の記録が1件増えていない");
            Assert.True(await CountAuditAsync(c.S.Tenant, action, c.P1, "denied") == denied, $"{label}：監査 {action} の拒否が1件増えていない");
        }

        // 対照：範囲があれば読める
        Assert.Equal(200, (await LimitedAsync(c.S.Clerk, [$"system/{type}.s"], type, LabParams(c.P1))).Status);
        Assert.Equal(0, await CountAuditAsync(c.S.Tenant, "fhir.encounters_searched", null));
    }

    [Fact]
    [Trait("Req", "LM-5")]
    public async Task LM5_every_search_leaves_one_audit_of_its_own_kind_with_the_patient_even_when_nothing_is_found()
    {
        var c = await LrSetupAsync();

        await OrdersAsync(c.S.Clerk, c.P1); // 1件
        await ReportsAsync(c.S.Clerk, c.P1); // 0件
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, OrdersSearched, c.P1, "succeeded"));
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, ReportsSearched, c.P1, "succeeded"));

        var batch = await BatchAsync(c.S.Clerk, ("ServiceRequest", LabParams(c.P1)), ("DiagnosticReport", LabParams(c.P1)), ("ServiceRequest", LabParams(c.P2)));
        Assert.Equal([200, 200, 200], batch.Select(x => x.Status));
        Assert.Equal(2, await CountAuditAsync(c.S.Tenant, OrdersSearched, c.P1, "succeeded")); // 束でも検索ごとに1件
        Assert.Equal(2, await CountAuditAsync(c.S.Tenant, ReportsSearched, c.P1, "succeeded"));
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, OrdersSearched, c.P2, "succeeded"));
        Assert.Equal(0, await CountAuditAsync(c.S.Tenant, "fhir.encounters_searched", null)); // 受診の検索として残らない
    }

    [Fact]
    [Trait("Req", "LM-5")]
    public async Task LM5_reading_one_order_or_report_by_id_is_refused()
    {
        var c = await LrSetupAsync();
        await ImportOkAsync(c.S.Clerk, File([R("LR-1", c.O1, c.N1, c.Today)]));
        Assert.Equal(200, (await OrdersAsync(c.S.Clerk, c.P1)).Status); // 対照：検索はできる

        foreach (var (type, id) in new[] { ("ServiceRequest", c.O1), ("DiagnosticReport", await ReportIdAsync(c, "LR-1")) })
        {
            var result = await FhirAsync(c.S.Clerk, type, id);
            Assert.InRange(result.Status, 400, 499);
            Assert.Equal("OperationOutcome", (string?)result.Node["resourceType"]);
            Assert.DoesNotContain(c.P1, result.Json, StringComparison.Ordinal);
        }
    }

    // ---------- 補助 ----------

    private static void AssertSuccessOrNoContent(HttpResponseMessage response) =>
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent, $"成功のはずが {(int)response.StatusCode}");

    /// <summary>P1 の O1（確定した外注の指示）の行を写して、同じ患者の指示を count 件足す（件数の上限の試験。業務の道では時間がかかるため）。</summary>
    private async Task CopyOrdersAsync(LrCtx c, int count)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task Exec(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            if (sql.Contains("@o", StringComparison.Ordinal)) command.Parameters.AddWithValue("o", Guid.Parse(c.O1));
            if (sql.Contains("@n", StringComparison.Ordinal)) command.Parameters.AddWithValue("n", count);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await Exec("CREATE TEMP TABLE copied ON COMMIT DROP AS SELECT gen_random_uuid() AS oid, gen_random_uuid() AS cid, gen_random_uuid() AS vid FROM generate_series(1, @n)");
        await Exec("""
            INSERT INTO orders.lab_order SELECT r.* FROM orders.lab_order x, copied k,
              LATERAL jsonb_populate_record(NULL::orders.lab_order, to_jsonb(x) || jsonb_build_object('id', k.oid, 'create_request_id', gen_random_uuid())) r
            WHERE x.id = @o
            """);
        await Exec("""
            INSERT INTO orders.lab_order_content SELECT r.* FROM orders.lab_order_content x, copied k,
              LATERAL jsonb_populate_record(NULL::orders.lab_order_content, to_jsonb(x) || jsonb_build_object('id', k.cid, 'lab_order_id', k.oid)) r
            WHERE x.id = (SELECT content_id FROM orders.lab_order_version WHERE lab_order_id = @o)
            """);
        await Exec("""
            INSERT INTO orders.lab_order_item SELECT r.* FROM orders.lab_order_item x, copied k,
              LATERAL jsonb_populate_record(NULL::orders.lab_order_item, to_jsonb(x) || jsonb_build_object('content_id', k.cid)) r
            WHERE x.content_id = (SELECT content_id FROM orders.lab_order_version WHERE lab_order_id = @o)
            """);
        await Exec("""
            INSERT INTO orders.lab_order_version SELECT r.* FROM orders.lab_order_version x, copied k,
              LATERAL jsonb_populate_record(NULL::orders.lab_order_version, to_jsonb(x) || jsonb_build_object('id', k.vid, 'lab_order_id', k.oid, 'content_id', k.cid, 'finalize_request_id', gen_random_uuid())) r
            WHERE x.lab_order_id = @o
            """);
        await tx.CommitAsync(Ct);
    }
}
