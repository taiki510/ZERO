using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Fhir;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 検査漏れの抽出（#562 M5-08、リスクA）の受入試験のうち、架空の連携元で規則を確かめるものの共通部分。
/// 実装より先に、実装者とは独立に qa が書いた（設計メモ docs/specs/missed-lab-follow-up.md v0.7 の 5・6・7・10節、ADR-0060）。
/// 実装の PR で Status=Pending を外す。まだない型は参照せず、HTTP（/api/care）と DB の表（care.*。設計メモ 6節の列名）だけを使う。
/// 読みの口・認可・分離と、「検査の読みが0回」は、連携元を本体（zero）にした試験（FhirApi/Issue562*.cs）で確かめる。
///
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモか試験のどちらかを直す。ここだけで済むように補助にまとめた）：
/// L1 架空の連携元の投入口（POST /api/dev/care-source/bundles）が ServiceRequest・DiagnosticReport も受ける。患者・受診・指示の参照は
///    「Patient/&lt;id&gt;」「Encounter/&lt;id&gt;」「ServiceRequest/&lt;id&gt;」の形（今の Appointment・Encounter と同じ）。
/// L2 care.task_trigger.reference_ref に入る指示の参照の形（識別子の値か、id: 付きの論理ID）は決まっていないので、試験の指示は論理IDと識別子の値を同じにし、
///    末尾の一致で見分ける。
/// L3 GET /tasks/{id} の labOrders[] には指示のIDが載らない（7.2）ので、基準の日（basisDate）か指示の日（orderedOn）で見分ける。
/// 架空のデータだけを使う。
/// </summary>
public abstract class Issue562Base : CareTestBase
{
    protected const string LabDays = "care.extraction.lab_overdue_days";
    protected const string LabKind = "missed_lab_follow_up";
    protected const string VisitKind = "missed_visit_follow_up";
    protected const string LabCondition = "lab_order_without_result";
    protected const string LabOrderSystem = ZeroFhirCanonical.SidBase + "lab-order";
    protected const string LabReportSystem = ZeroFhirCanonical.SidBase + "lab-report";
    private const string V20074 = "http://terminology.hl7.org/CodeSystem/v2-0074";

    // ---- 架空の連携元のリソース（4.2 の2つの表の要素だけ） ----

    protected static string Pt(int n) => $"pt-{n}";

    protected static string No(int n) => $"P-{n.ToString("D4", CultureInfo.InvariantCulture)}";

    private static JsonArray LabCategory() =>
        new(new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["system"] = V20074, ["code"] = "LAB" }) });

    /// <summary>検査の指示。occurrence が null なら「次回の受診時」（occurrenceDateTime を出さない）。</summary>
    protected static JsonObject OrderResource(string id, int patient, DateOnly authored, DateOnly? occurrence, string? encounterId = null, string status = "active")
    {
        var resource = new JsonObject
        {
            ["resourceType"] = "ServiceRequest",
            ["id"] = id,
            ["identifier"] = new JsonArray(new JsonObject { ["system"] = LabOrderSystem, ["value"] = id }),
            ["status"] = status,
            ["intent"] = "order",
            ["category"] = LabCategory(),
            ["subject"] = new JsonObject { ["reference"] = $"Patient/{Pt(patient)}" },
        };
        if (encounterId is not null) resource["encounter"] = new JsonObject { ["reference"] = $"Encounter/{encounterId}" };
        if (occurrence is { } day) resource["occurrenceDateTime"] = D(day);
        resource["authoredOn"] = $"{D(authored)}T11:00:00+09:00";
        return resource;
    }

    /// <summary>検査の結果の報告。order が null なら、患者だけに結び付いた報告（basedOn なし）。</summary>
    protected static JsonObject ReportResource(string id, int patient, string? order, DateOnly collected, string status = "final")
    {
        var resource = new JsonObject
        {
            ["resourceType"] = "DiagnosticReport",
            ["id"] = id,
            ["identifier"] = new JsonArray(new JsonObject { ["system"] = LabReportSystem, ["value"] = id }),
        };
        if (order is not null) resource["basedOn"] = new JsonArray(new JsonObject { ["reference"] = $"ServiceRequest/{order}" });
        resource["status"] = status;
        resource["category"] = LabCategory();
        resource["code"] = new JsonObject { ["coding"] = new JsonArray(new JsonObject { ["system"] = "http://loinc.org", ["code"] = "11502-2" }) };
        resource["subject"] = new JsonObject { ["reference"] = $"Patient/{Pt(patient)}" };
        resource["effectiveDateTime"] = D(collected);
        return resource;
    }

    protected static JsonObject VisitResource(string id, int patient, DateOnly day, string status = "finished", string cls = "AMB") =>
        EncounterResource(id, Pt(patient), status, day, cls);

    // ---- 準備 ----

    protected Task UseLabAsync(Ctx c, int? days = 14) => SetDaysAsync(c, LabDays, days);

    /// <summary>患者 n（番号 P-000n）を連携元に入れ、台帳に登録する。</summary>
    protected async Task AddAsync(Ctx c, int n, params JsonObject[] resources)
    {
        await PutSourceAsync(c, [PatientResource(Pt(n), No(n), $"架空　患者{n}"), .. resources]);
        await EnrollOkAsync(c, No(n));
    }

    /// <summary>基準の日から days 日前に当日の指示があり、結果のない患者。指示の ID は so-{n}{suffix}。</summary>
    protected async Task<string> AddWithOverdueOrderAsync(Ctx c, int n, int daysAgo = 14, string suffix = "a")
    {
        var day = Today().AddDays(-daysAgo);
        var order = $"so-{n}{suffix}";
        await AddAsync(c, n, VisitResource($"enc-{n}{suffix}", n, day), OrderResource(order, n, day, day, $"enc-{n}{suffix}"));
        return order;
    }

    /// <summary>抽出する。前の操作と同じ時刻にならないよう、先に時計を1秒進める。応答の本文を返す。</summary>
    protected async Task<JsonNode> RunAsync(Ctx c)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        var response = await ExtractAsync(c);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"抽出が {(int)response.StatusCode}：{text}");
        return JsonNode.Parse(text)!;
    }

    // ---- 作業の読み（種類つき） ----

    protected async Task<List<string>> QueryAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct)) rows.Add(reader.IsDBNull(0) ? "-" : reader.GetString(0));
        return rows;
    }

    /// <summary>開いた作業を持つ患者の番号（種類ごと）。番号の順。</summary>
    protected Task<List<string>> OpenNumbersAsync(Ctx c, string kind = LabKind) =>
        QueryAsync("SELECT patient_key_value FROM care.task WHERE tenant_id=@t AND kind=@k AND status='open' ORDER BY patient_key_value", ("t", c.Tenant.Id), ("k", kind));

    protected async Task<Guid?> OpenTaskOrNullAsync(Ctx c, int n, string kind = LabKind) =>
        await Db("SELECT id FROM care.task WHERE tenant_id=@t AND patient_key_value=@v AND kind=@k AND status='open'", ("t", c.Tenant.Id), ("v", No(n)), ("k", kind)) as Guid?;

    protected async Task<Guid> OpenLabTaskAsync(Ctx c, int n)
    {
        var id = await OpenTaskOrNullAsync(c, n);
        Assert.True(id is not null, $"{No(n)} に開いた検査漏れの作業がない");
        return id!.Value;
    }

    protected Task<long> LabTaskCountAsync(Ctx c, int n) =>
        Count("SELECT count(*) FROM care.task WHERE tenant_id=@t AND patient_key_value=@v AND kind=@k", ("t", c.Tenant.Id), ("v", No(n)), ("k", LabKind));

    protected sealed record Reason(string Ref, string Basis, int Threshold, int Elapsed);

    /// <summary>作業の理由の行（seq の順）。条件・基準の組が検査漏れのものであることも確かめる。</summary>
    protected async Task<List<Reason>> ReasonsAsync(Guid task)
    {
        var rows = await QueryAsync("""
            SELECT concat_ws('|', condition_kind, reference_basis, reference_ref, reference_date::text, threshold_days, elapsed_days)
            FROM care.task_trigger WHERE task_id=@i ORDER BY seq
            """, ("i", task));
        return rows.Select(r => r.Split('|')).Select(p =>
        {
            Assert.Equal(LabCondition, p[0]);
            Assert.Equal("lab_order", p[1]);
            return new Reason(p[2], p[3], int.Parse(p[4], CultureInfo.InvariantCulture), int.Parse(p[5], CultureInfo.InvariantCulture));
        }).ToList();
    }

    /// <summary>作業の理由が、この指示だけ（並びも同じ）であること（L2）。</summary>
    protected async Task AssertReasonOrdersAsync(Guid task, params string[] orders)
    {
        var refs = (await ReasonsAsync(task)).Select(r => r.Ref).ToList();
        Assert.True(refs.Count == orders.Length && refs.Zip(orders).All(x => x.First.EndsWith(x.Second, StringComparison.Ordinal)),
            $"理由の指示が違う。実際：{string.Join(",", refs)} 期待：{string.Join(",", orders)}");
    }

    protected sealed record Marks(string? State, bool Resolved, int Uncovered);

    protected async Task<Marks> MarksAsync(Guid task)
    {
        var p = (await QueryAsync("SELECT concat_ws('|', coalesce(last_match_state,'-'), lab_reasons_resolved, lab_uncovered_count) FROM care.task WHERE id=@i", ("i", task))).Single().Split('|');
        return new Marks(p[0] == "-" ? null : p[0], p[1] == "t" || p[1] == "true", int.Parse(p[2], CultureInfo.InvariantCulture));
    }

    /// <summary>作業の行の全部の列（書き換わっていないことの確かめ）。</summary>
    protected async Task<string> TaskRowAsync(Guid task) =>
        (await QueryAsync("SELECT to_jsonb(t)::text FROM care.task t WHERE id=@i", ("i", task))).Single();

    /// <summary>この医療機関の、抽出の実行の記録を除く継続管理の全部の行（何も変わらないことの確かめ）。</summary>
    protected async Task<string> SnapshotAsync(Ctx c)
    {
        var parts = new List<string>();
        foreach (var table in new[] { "enrollment", "task", "task_trigger", "task_assignment", "contact_attempt" })
            parts.AddRange(await QueryAsync($"SELECT '{table}:' || to_jsonb(x)::text AS r FROM care.{table} x WHERE tenant_id=@t ORDER BY r", ("t", c.Tenant.Id)));
        return string.Join("\n", parts);
    }

    /// <summary>いま有効な登録の「閉じた後も」の列（検査漏れ）が指す作業。</summary>
    protected async Task<Guid?> StillMatchingLabAsync(Ctx c, int n) =>
        await Db("SELECT still_matching_closed_lab_task_id FROM care.enrollment WHERE tenant_id=@t AND patient_key_value=@v AND status='active'",
            ("t", c.Tenant.Id), ("v", No(n))) as Guid?;

    // ---- 応答 ----

    protected async Task<JsonNode> DetailAsync(Ctx c, Guid taskId, TestStaff? by = null)
    {
        var response = await (await As(by ?? c.NurseA)).GetAsync($"{Care}/tasks/{taskId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    /// <summary>一覧の行（作業の ID で引く）。</summary>
    protected static JsonNode RowOf(JsonNode list, Guid task) =>
        list[ItemsField]!.AsArray().SingleOrDefault(r => Guid.Parse((string)r!["taskId"]!) == task)
        ?? throw new Xunit.Sdk.XunitException($"一覧に作業 {task} の行がない：{RawText(list)}");

    protected static List<JsonNode> LabOrdersOf(JsonNode detail) =>
        detail["labOrders"] is JsonArray orders ? orders.Select(o => o!).ToList() : throw new Xunit.Sdk.XunitException($"labOrders がない：{RawText(detail)}");

    /// <summary>基準の日で引く（L3）。</summary>
    protected static JsonNode OrderByBasis(JsonNode detail, DateOnly basis) =>
        LabOrdersOf(detail).SingleOrDefault(o => (string?)o["basisDate"] == D(basis))
        ?? throw new Xunit.Sdk.XunitException($"labOrders に基準の日 {D(basis)} の指示が1件でない：{RawText(detail["labOrders"]!)}");

    /// <summary>項目があり、値が null（項目そのものの付け忘れと見分ける）。</summary>
    protected static void AssertNullField(JsonNode node, string field)
    {
        Assert.True(node.AsObject().ContainsKey(field), $"項目 {field} がない：{RawText(node)}");
        Assert.True(node[field] is null, $"項目 {field} が null でない：{RawText(node)}");
    }

    protected static async Task AssertOutcomeNotAllowedAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.EndsWith("outcome-not-allowed", await ProblemCodeAsync(response), StringComparison.Ordinal);
    }

    // ---- 台帳 ----

    protected async Task<HttpResponseMessage> EndEnrollmentAsync(Ctx c, int n, string reason = "transferred")
    {
        var id = (Guid)(await Db("SELECT id FROM care.enrollment WHERE tenant_id=@t AND patient_key_value=@v AND status='active'", ("t", c.Tenant.Id), ("v", No(n))))!;
        var version = Convert.ToInt32(await Db("SELECT version FROM care.enrollment WHERE id=@i", ("i", id)), CultureInfo.InvariantCulture);
        return await (await As(c.NurseA)).PostAsync($"{Care}/enrollments/{id}/end", new JsonObject
        {
            ["patientKey"] = Key(No(n)), ["expectedVersion"] = version, ["reason"] = reason, ["note"] = "試験",
        });
    }

    protected async Task EndEnrollmentOkAsync(Ctx c, int n) => Assert.Equal(HttpStatusCode.OK, (await EndEnrollmentAsync(c, n)).StatusCode);

    /// <summary>「他院へ移った」で閉じ、台帳も終える（12.7）。</summary>
    protected async Task CloseAndEndOkAsync(Ctx c, Guid task, int n)
    {
        var detail = await DetailAsync(c, task);
        var response = await (await As(c.NurseA)).PostAsync($"{Care}/tasks/{task}/close", new JsonObject
        {
            ["patientKey"] = Key(No(n)), ["expectedVersion"] = (int)detail["version"]!, ["outcome"] = "transferred", ["note"] = "他院へ移った（試験）",
            ["endEnrollment"] = new JsonObject { ["expectedVersion"] = (int)detail["enrollment"]!["version"]! },
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    protected async Task CloseOkAsync(Ctx c, Guid task, int n, string outcome = "other", string? appointmentRef = null)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        var response = await CloseAsync(c, task, No(n), c.NurseA, outcome, appointmentRef);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{outcome} で閉じられない：{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
    }
}
