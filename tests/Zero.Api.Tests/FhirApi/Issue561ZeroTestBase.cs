using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.CareSupport;
using Zero.Api.Tests.Orders;
using Zero.Contracts.FhirRead;
using Zero.Kernel.Fhir;
using FhirResult = Zero.Api.Tests.FhirApi.Issue562ZeroTestBase.FhirResult;
using PortSpy = Zero.Api.Tests.FhirApi.Issue562ZeroTestBase.PortSpy;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 「次回の目安」による抽出（#561 M5-07、リスクA）の受入試験のうち、本体の目安・予約・受診を、実際の標準の読み（FhirApi）と抽出を通して確かめるものの共通部分。
/// 実装より先に、実装者とは独立に qa が書いた（設計メモ docs/specs/next-visit-follow-up.md v0.3 の 4・5・9.1、判定の正本は docs/specs/next-visit-guide.md 6.7、ADR-0064）。
/// 目安・受付・予約は本体の業務の API で作る（Issue539NextVisitTestBase）。口の包みと探り口は Issue562ZeroTestBase のものを使う。
///
/// 時計：本体の受付・予約・一覧の「今日」は DB の now()、継続管理の「今日」は試験の時計（TimeProvider）で決まる。
/// SyncClock で試験の時計を実際の時刻に合わせてから準備すると、両方の「今日」が同じになる。
/// 過去の受付は、作ってから診療日と受け付けた時刻を一緒にずらす（FHIR の受診の日は受け付けた時刻から作られるため）。ずらすのは目安を記録する前。
///
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモか試験のどちらかを直す）：
/// Y1 目安の ID（ServiceRequest の id と identifier の値）は orders.next_visit_guide.id。作業の理由の参照（care.task_trigger.reference_ref）は、識別子の値か id: 付きの論理ID なので、末尾の36文字で照らす。
/// Y2 詳細の nextVisitGuide の category は、本体の一覧と同じ not_booked・cancelled。
/// Y3 予定の追加の読みは、Appointment の検索をもう一度送る形（4.5「もう一度読む」）。失敗させるのは、同じ束・患者への2回目の検索とする。
/// 架空のデータだけを使う。
/// </summary>
public abstract class Issue561ZeroTestBase : Issue539NextVisitTestBase
{
    protected const string Care = "/api/care";
    protected const string FollowUpCategory = "http://terminology.hl7.org/CodeSystem/v2-0276|FOLLOWUP";
    protected const string LabCategory = "http://terminology.hl7.org/CodeSystem/v2-0074|LAB";
    protected const string PatientNumberSystem = ZeroFhirCanonical.SidBase + "patient-number";
    protected const string GuideSystem = ZeroFhirCanonical.SidBase + "next-visit-guide";
    protected const string GuideDays = "care.extraction.next_visit_overdue_days";
    protected const string OverdueDays = "care.extraction.overdue_days";
    protected const string SinceLastVisitDays = "care.extraction.since_last_visit_days";
    protected const string LabDays = "care.extraction.lab_overdue_days";
    protected const string GuideCondition = "next_visit_unbooked";
    protected const string VisitKind = "missed_visit_follow_up";
    protected const string LabKind = "missed_lab_follow_up";
    protected const int N = 14;

    private readonly Dictionary<string, int> _revisions = [];

    private protected PortSpy Spy { get; } = new();

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        Issue562ZeroTestBase.AddSpyAndProbe(builder, Spy);
    }

    // ---------- 準備 ----------

    /// <summary>試験の時計を実際の時刻に合わせる（職員のログインより前に呼ぶ）。</summary>
    protected void SyncClock() => Clock.Advance(DateTimeOffset.UtcNow - Clock.GetUtcNow());

    /// <summary>本体の医療機関（連携元は本体）と、サーバーの今日、管理者。</summary>
    protected sealed record Zc(Setup S, DateOnly Today, Browser Admin)
    {
        public DateOnly Day(int offset) => Today.AddDays(offset);
    }

    protected async Task<Zc> ZeroAsync()
    {
        SyncClock();
        var (s, today) = await NvAsync();
        return new Zc(s, today, (await RoleAsync(s, Role.Admin, 44)).Browser); // 本体の設定を変える SetOverdueAsync が、別の管理者（AdminAsync）を作る
    }

    private static readonly string[] Digits = ["〇", "一", "二", "三", "四", "五", "六", "七", "八", "九"];
    private static readonly string[] DigitKana = ["ゼロ", "イチ", "ニ", "サン", "ヨン", "ゴ", "ロク", "ナナ", "ハチ", "キュウ"];

    protected static DateOnly BirthOf(int i) => new DateOnly(1950, 1, 10).AddDays(397 * i);

    protected sealed record Pat(int Index, string Id, string Number);

    /// <summary>名前・読み・生年月日がほかと重ならない架空の患者（0〜49）。enroll なら台帳にも登録する。</summary>
    protected static async Task<Pat> PatAsync(Zc c, int i, bool enroll = true)
    {
        var registered = await RegisterOkAsync(c.S.Clerk, new JsonObject
        {
            ["name"] = $"試験　第{Digits[i / 10]}{Digits[i % 10]}号",
            ["nameKana"] = $"シケン　ダイ{DigitKana[i / 10]}{DigitKana[i % 10]}ゴウ",
            ["birthDate"] = D(BirthOf(i)),
            ["sex"] = i % 2 == 0 ? "male" : "female",
            ["postalCode"] = "1000001",
            ["address"] = "架空県架空市9-9-9",
            ["phone"] = $"000-9999-{i:D4}",
            ["duplicateDecision"] = null,
        });
        var patient = new Pat(i, registered.Id, registered.Number);
        if (enroll) await EnrollAsync(c.S.Physician, patient);
        return patient;
    }

    protected static JsonObject CareKey(string number) => new() { ["system"] = PatientNumberSystem, ["value"] = number };

    protected static async Task EnrollAsync(Browser browser, Pat patient)
    {
        var body = EnrollmentSteps.BodyOf(await EnrollmentSteps.UsableLookupAsync(browser, CareKey(patient.Number)));
        body["confirmedBirthDate"] = D(BirthOf(patient.Index));
        var response = await EnrollmentSteps.SendEnrollAsync(browser, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"台帳の登録が {(int)response.StatusCode}");
    }

    /// <summary>受付を作り、診療日と受け付けた時刻を今日から offset 日ずらす。</summary>
    protected async Task<string> VisitAsync(Zc c, Pat p, int offset, bool otherDepartment = false)
    {
        var encounter = await EncounterAtAsync(c.S, p.Id, offset, otherDepartment ? c.S.Internal : c.S.Diabetes);
        if (offset != 0) await ShiftAcceptedAtAsync(encounter, offset);
        return encounter;
    }

    protected async Task ShiftAcceptedAtAsync(string encounter, int days) =>
        Assert.Equal(1, await CountAsync("WITH u AS (UPDATE reception.encounter SET accepted_at = accepted_at + make_interval(days => @d) WHERE id = @e RETURNING 1) SELECT count(*) FROM u",
            ("d", days), ("e", Guid.Parse(encounter))));

    /// <summary>offset 日の受付で、target 日を目安に記録する。受付の ID を返す。</summary>
    protected async Task<string> GuideAtAsync(Zc c, Pat p, int offset, int target, bool otherDepartment = false, string? memo = null)
    {
        var encounter = await VisitAsync(c, p, offset, otherDepartment);
        await SetDateGuideOkAsync(c.S.Physician, encounter, p.Id, c.Day(target), memo);
        return encounter;
    }

    /// <summary>今日の予約で来院した受付と予約を、まとめて過去の日へずらす（来院は今日の予約からしか作れないため。追記だけの表も動かすので、この接続だけトリガーを止める）。</summary>
    protected async Task MoveVisitedAppointmentAsync(string appointment, string encounter, int days)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        foreach (var sql in new[]
        {
            "SET LOCAL session_replication_role = replica",
            "UPDATE reception.appointment_event SET service_date = service_date + @d WHERE appointment_id = @a",
            "UPDATE reception.appointment_state SET service_date = service_date + @d WHERE appointment_id = @a",
            "UPDATE reception.encounter SET service_date = service_date + @d, accepted_at = accepted_at + make_interval(days => @d) WHERE id = @e",
        })
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            if (sql.Contains("@d", StringComparison.Ordinal)) command.Parameters.AddWithValue("d", days);
            if (sql.Contains("@a", StringComparison.Ordinal)) command.Parameters.AddWithValue("a", Guid.Parse(appointment));
            if (sql.Contains("@e", StringComparison.Ordinal)) command.Parameters.AddWithValue("e", Guid.Parse(encounter));
            var rows = await command.ExecuteNonQueryAsync(Ct);
            if (sql.StartsWith("UPDATE", StringComparison.Ordinal)) Assert.True(rows > 0, "ずらす行がない（試験の前提）");
        }

        await tx.CommitAsync(Ct);
    }

    protected async Task<string> GuideIdAsync(string encounter) =>
        (string)(await ScalarAdminAsync("SELECT id::text FROM orders.next_visit_guide WHERE encounter_id = @e", ("e", Guid.Parse(encounter))))!;

    // ---------- 設定 ----------

    protected async Task SetDaysAsync(Browser admin, string key, int? days)
    {
        _revisions.TryGetValue(key, out var revision);
        var response = await admin.SendAsync(HttpMethod.Put, $"/api/settings/{key}", new JsonObject
        {
            ["value"] = days is null ? new JsonObject { ["off"] = true } : new JsonObject { ["days"] = days },
            ["useDefault"] = false,
            ["expectedRevision"] = revision,
            ["reason"] = "試験の設定",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"設定 {key} が {(int)response.StatusCode}");
        _revisions[key] = revision + 1;
    }

    protected Task UseGuideAsync(Zc c, int? days = N) => SetDaysAsync(c.Admin, GuideDays, days);

    // ---------- 抽出と作業 ----------

    protected static Task<HttpResponseMessage> ExtractAsync(Browser browser) => browser.PostAsync($"{Care}/extraction-runs");

    protected async Task<JsonNode> ExtractOkAsync(Browser browser)
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        var response = await ExtractAsync(browser);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"抽出が {(int)response.StatusCode}：{text}");
        return JsonNode.Parse(text)!;
    }

    protected async Task<Guid?> OpenTaskAsync(Zc c, Pat p, string kind = VisitKind) =>
        await ScalarAdminAsync("SELECT id FROM care.task WHERE tenant_id = @t AND patient_key_value = @n AND kind = @k AND status = 'open'",
            ("t", c.S.Tenant.Id), ("n", p.Number), ("k", kind)) as Guid?;

    protected static async Task<JsonNode> TaskDetailAsync(Browser browser, Guid task)
    {
        var response = await browser.GetAsync($"{Care}/tasks/{task}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    /// <summary>作業の C4 の理由の行（目安の ID、目安の日、N、経過日数）。なければ null。</summary>
    protected sealed record GuideReason(string GuideId, DateOnly Target, int Threshold, int Elapsed);

    protected async Task<GuideReason?> GuideReasonAsync(Guid task)
    {
        var row = (string?)await ScalarAdminAsync("""
            SELECT jsonb_build_array(right(reference_ref, 36), reference_date::text, threshold_days, elapsed_days, reference_basis)::text
            FROM care.task_trigger WHERE task_id = @i AND condition_kind = 'next_visit_unbooked'
            """, ("i", task));
        if (row is null) return null;
        var p = JsonNode.Parse(row)!;
        Assert.Equal("next_visit_guide", (string?)p[4]);
        return new GuideReason((string)p[0]!, ParseD((string)p[1]!), (int)p[2]!, (int)p[3]!);
    }

    /// <summary>目安の ID から、その目安を記録した受付を引く。</summary>
    protected async Task<string> EncounterOfGuideAsync(string guideId) =>
        (string?)await ScalarAdminAsync("SELECT encounter_id::text FROM orders.next_visit_guide WHERE id = @g", ("g", Guid.Parse(guideId)))
        ?? throw new Xunit.Sdk.XunitException($"理由の参照 {guideId} の目安が本体にない");

    protected async Task<string> CareSnapshotAsync(Zc c)
    {
        var parts = new List<string>();
        foreach (var table in new[] { "enrollment", "task", "task_trigger", "task_assignment", "contact_attempt" })
            parts.Add($"{table}：" + (string?)await ScalarAdminAsync($"SELECT coalesce(string_agg(to_jsonb(x)::text, ' ' ORDER BY to_jsonb(x)::text), '') FROM care.{table} x WHERE tenant_id = @t", ("t", c.S.Tenant.Id)));
        return string.Join('\n', parts);
    }

    protected Task<long> RunCountAsync(Zc c, string outcome) =>
        CountAsync("SELECT count(*) FROM care.extraction_run WHERE tenant_id = @t AND outcome = @o", ("t", c.S.Tenant.Id), ("o", outcome));

    // ---------- 標準の読み ----------

    protected static (string, string) P(string name, string value) => (name, value);

    protected static (string Name, string Value)[] GuideParams(string patient, params (string Name, string Value)[] more) =>
        [P("patient", patient), P("category", FollowUpCategory), .. more];

    private protected static Task<FhirResult> GuidesAsync(Browser browser, string patient, params (string Name, string Value)[] more) =>
        Issue562ZeroTestBase.FhirAsync(browser, "ServiceRequest", null, GuideParams(patient, more));

    protected static bool IsGuideRead(FhirReadRequest r) =>
        r.ResourceType == "ServiceRequest" && r.Parameters.Any(p => p.Key == "category" && p.Value == FollowUpCategory);

    protected static bool IsFor(FhirReadRequest r, string patient) => r.Parameters.Any(p => p.Key == "patient" && p.Value == patient);

    /// <summary>この患者の、この読みの応答（searchset）のリソースだけを書き換える。</summary>
    protected static Action<FhirReadRequest, JsonNode> Rewrite(Func<FhirReadRequest, bool> which, Action<JsonArray> change) => (request, entry) =>
    {
        if (which(request) && entry["resource"]?["entry"] is JsonArray entries) change(entries);
    };
}
