using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Patients.Background;

/// <summary>区分（docs/specs/patient-background.md 用語）。アレルギーの3分類、既往歴、他院の処方薬。</summary>
public enum K { Drug, Food, Other, History, Outside }

/// <summary>
/// アレルギー・既往歴・他院の処方薬（#89、リスクA）の受入試験の共通部分。実装より先に、実装者とは別に書いた。
/// 設計メモ docs/specs/patient-background.md の5〜7節（API）の形だけを使い、モジュールの型は参照しない。
/// 設計メモが形を決めていなくて推測した点：
///  - 区分の状態の文字：アレルギーの分類は present・none_confirmed・unconfirmed、既往は present・none_confirmed・unconfirmed、他院の薬は active_present・none_confirmed・unconfirmed（7.1・7.2節。なしの文字は 7.2節の status の一覧から写した）
///  - 件の訂正・取り消し・服用終了・変わりないの 2xx の応答は、件の版の ID を versionId、版の番号を version で返す（6節の冒頭の「件・版の ID、版の番号」から）
///  - 「なし」とその「変わりない」の 2xx の応答は、台帳の行の ID を stateEventId で返す（6.1節の作成の応答の項目名から）
///  - 問題の種類は本文の type（urn:zero:problem:…）で見る
/// 管理用の接続で数える表は 4節の5表。架空のデータだけ（「架空薬A」など）。
/// </summary>
public abstract class BackgroundTestBase : PatientsTestBase
{
    protected const string Marker = "架空薬A";

    protected sealed record Entry(string EntryId, string VersionId, string StateEventId, int StateVersion);

    protected sealed record Staff(Browser Doctor, Browser Nurse, Browser Dietitian, Browser Clerk);

    protected static readonly K[] AllKinds = [K.Drug, K.Food, K.Other, K.History, K.Outside];

    protected async Task<(TestTenant Tenant, Staff Staff)> SetUpStaffAsync(string code = "kakuu-01", int offset = 0)
    {
        var tenant = await CreateTenantAsync(code, "架空第一クリニック " + code);
        var doctor = await LoginAsync(tenant, $"test-doc-{offset + 1}", "架空 医師一", Role.Physician);
        var nurse = await LoginAsync(tenant, $"test-nrs-{offset + 1}", "架空 看護一", Role.Nurse);
        var dietitian = await LoginAsync(tenant, $"test-dtt-{offset + 1}", "架空 栄養一", Role.Dietitian);
        var clerk = await LoginAsync(tenant, $"test-clk-{offset + 1}", "架空 事務一", Role.Clerk);
        return (tenant, new Staff(doctor, nurse, dietitian, clerk));
    }

    /// <summary>患者を1人登録する（医事職員が登録する。登録の権限は別のチケットで確かめ済み）。</summary>
    protected static async Task<string> NewPatientAsync(Browser registrar, int i) => (await RegisterOkAsync(registrar, Person(i))).Id;

    // ---- 口の形（5・6節） ----

    protected static string Category(K k) => k switch { K.Drug => "drug", K.Food => "food", K.Other => "other", _ => throw new ArgumentException(k.ToString()) };
    protected static bool IsAllergy(K k) => k is K.Drug or K.Food or K.Other;
    protected static string Section(K k) => k switch { K.History => "medical_history", K.Outside => "outside_medication", _ => "allergy_" + Category(k) };
    protected static string SectionPath(K k) => k switch { K.History => "medical-history", K.Outside => "outside-medications", _ => throw new ArgumentException(k.ToString()) };

    protected static string EntriesBase(string pid, K k) => IsAllergy(k) ? $"{Api}/{pid}/allergies/entries" : $"{Api}/{pid}/medical-background/entries";
    protected static string CreatePath(string pid, K k) => k switch
    {
        K.History => $"{Api}/{pid}/medical-background/medical-history/entries",
        K.Outside => $"{Api}/{pid}/medical-background/outside-medications/entries",
        _ => $"{Api}/{pid}/allergies/entries",
    };

    protected static string ProblemType(JsonNode? body) => (string?)body?["type"] ?? "";
    protected static string Urn(string type) => "urn:zero:problem:" + type;

    protected static JsonObject Content(K k, string tag, string? pid = null)
    {
        var body = k switch
        {
            K.History => new JsonObject { ["conditionName"] = tag, ["period"] = "2015年頃", ["note"] = null, ["source"] = "self_report" },
            K.Outside => new JsonObject
            {
                ["drugName"] = tag,
                ["dosage"] = "1日1回",
                ["prescriber"] = new JsonObject { ["kind"] = "institution", ["name"] = "架空医院" },
                ["source"] = "medication_notebook",
            },
            _ => new JsonObject { ["category"] = Category(k), ["cause"] = tag, ["symptom"] = "全身の発疹" },
        };
        if (pid is not null) body["patientId"] = pid;
        return body;
    }

    protected static Task<HttpResponseMessage> CreateAsync(Browser b, string pid, K k, string tag = Marker, Guid? requestId = null, string? bodyPatientId = null)
    {
        var body = Content(k, tag, bodyPatientId ?? pid);
        body["requestId"] = (requestId ?? Guid.NewGuid()).ToString();
        return b.PostAsync(CreatePath(pid, k), body);
    }

    protected static async Task<Entry> CreateOkAsync(Browser b, string pid, K k, string tag = Marker, Guid? requestId = null)
    {
        var r = await CreateAsync(b, pid, k, tag, requestId);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var j = (await JsonOf(r))!;
        return new Entry((string)j["entryId"]!, (string)j["versionId"]!, (string)j["stateEventId"]!, (int)j["stateVersion"]!);
    }

    protected static Task<HttpResponseMessage> CorrectEntryAsync(Browser b, string pid, K k, string entryId, string expectedVersionId, string tag = "架空薬A改", K? asKind = null, string? bodyPatientId = null)
    {
        var body = Content(asKind ?? k, tag, bodyPatientId ?? pid);
        body["expectedVersionId"] = expectedVersionId;
        if (!IsAllergy(k)) body["section"] = Section(asKind ?? k);
        return b.PostAsync($"{EntriesBase(pid, k)}/{entryId}/versions", body);
    }

    protected static Task<HttpResponseMessage> RetractAsync(Browser b, string pid, K k, string entryId, string expectedVersionId, string? reason = "入力の誤り", string? bodyPatientId = null) =>
        b.PostAsync($"{EntriesBase(pid, k)}/{entryId}/retraction", new JsonObject { ["patientId"] = bodyPatientId ?? pid, ["expectedVersionId"] = expectedVersionId, ["reason"] = reason });

    protected static Task<HttpResponseMessage> DiscontinueAsync(Browser b, string pid, string entryId, string expectedVersionId, string? endedPeriod = "2026年11月", string? bodyPatientId = null) =>
        b.PostAsync($"{EntriesBase(pid, K.Outside)}/{entryId}/discontinuation", new JsonObject { ["patientId"] = bodyPatientId ?? pid, ["expectedVersionId"] = expectedVersionId, ["endedPeriod"] = endedPeriod });

    protected static Task<HttpResponseMessage> ReconfirmAsync(Browser b, string pid, string entryId, string expectedVersionId, string? bodyPatientId = null) =>
        b.PostAsync($"{EntriesBase(pid, K.History)}/{entryId}/reconfirmation", new JsonObject { ["patientId"] = bodyPatientId ?? pid, ["expectedVersionId"] = expectedVersionId });

    protected static Task<HttpResponseMessage> NoneAsync(Browser b, string pid, K k, string? expectedStateEventId, string? source = "self_report", string? bodyPatientId = null)
    {
        var path = IsAllergy(k) ? $"{Api}/{pid}/allergies/categories/{Category(k)}/none-confirmations" : $"{Api}/{pid}/medical-background/sections/{SectionPath(k)}/none-confirmations";
        return b.PostAsync(path, new JsonObject { ["patientId"] = bodyPatientId ?? pid, ["expectedStateEventId"] = expectedStateEventId, ["source"] = source });
    }

    protected static Task<HttpResponseMessage> NoneReconfirmAsync(Browser b, string pid, K k, string? expectedStateEventId, string? bodyPatientId = null) =>
        b.PostAsync($"{Api}/{pid}/medical-background/sections/{SectionPath(k)}/none-reconfirmations",
            new JsonObject { ["patientId"] = bodyPatientId ?? pid, ["expectedStateEventId"] = expectedStateEventId });

    /// <summary>「なし（確認済み）」を、読んだ今の台帳の先頭で記録する（2xx を確かめる）。</summary>
    protected static async Task<string> NoneOkAsync(Browser b, string pid, K k)
    {
        var r = await NoneAsync(b, pid, k, await StateEventIdAsync(b, pid, k));
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync(Ct));
        return (string)(await JsonOf(r))!["stateEventId"]!;
    }

    // ---- 読む口（7節） ----

    protected static async Task<JsonNode> ReadAllergiesAsync(Browser b, string pid, string? include = null)
    {
        var r = await b.GetAsync($"{Api}/{pid}/allergies" + (include is null ? "" : $"?include={include}"));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await JsonOf(r))!;
    }

    protected static async Task<JsonNode> ReadMedicalAsync(Browser b, string pid, string? include = null)
    {
        var r = await b.GetAsync($"{Api}/{pid}/medical-background" + (include is null ? "" : $"?include={include}"));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await JsonOf(r))!;
    }

    /// <summary>区分の部分（アレルギーなら categories の1要素、既往・他院の薬ならその欄）。</summary>
    protected static async Task<JsonNode> SectionOfAsync(Browser b, string pid, K k)
    {
        if (IsAllergy(k))
            return (await ReadAllergiesAsync(b, pid))["categories"]!.AsArray().Single(c => (string)c!["category"]! == Category(k))!;
        var m = await ReadMedicalAsync(b, pid);
        return k == K.History ? m["medicalHistory"]! : m["outsideMedications"]!;
    }

    protected static async Task<string> StatusAsync(Browser b, string pid, K k) => (string)(await SectionOfAsync(b, pid, k))["status"]!;

    protected static async Task<string?> StateEventIdAsync(Browser b, string pid, K k) => (string?)(await SectionOfAsync(b, pid, k))["stateEventId"];

    protected static JsonArray ActiveEntries(JsonNode section, K k) => (k == K.Outside ? section["activeEntries"] : section["entries"])!.AsArray();

    protected static async Task<string> CurrentVersionOfAsync(Browser b, string pid, K k, string entryId)
    {
        var s = await SectionOfAsync(b, pid, k);
        return (string)ActiveEntries(s, k).Single(e => (string)e!["entryId"]! == entryId)!["versionId"]!;
    }

    // ---- 管理用の接続での数え（4節の5表） ----

    protected static string VersionTable(K k) => k switch
    {
        K.History => "patients.medical_history_entry_version",
        K.Outside => "patients.outside_medication_entry_version",
        _ => "patients.allergy_entry_version",
    };

    protected async Task<long[]> BackgroundCountsAsync(TestTenant tenant) =>
    [
        await CountRowsAsync("patients.background_entry", tenant),
        await CountRowsAsync("patients.allergy_entry_version", tenant),
        await CountRowsAsync("patients.medical_history_entry_version", tenant),
        await CountRowsAsync("patients.outside_medication_entry_version", tenant),
        await CountRowsAsync("patients.background_section_event", tenant),
    ];

    protected static async Task AssertBodyHasNoContentAsync(HttpResponseMessage r, params string[] texts)
    {
        var text = await r.Content.ReadAsStringAsync(Ct);
        foreach (var t in texts) Assert.DoesNotContain(t, text, StringComparison.Ordinal);
    }

    /// <summary>
    /// 閲覧の記録の件数（patientId を渡すとその患者の分）。設計メモ 9節のとおり、記録は既存の patient.viewed（今日の受付がある）か
    /// patient.viewed_without_appointment（ない）の1件なので、両方を数える。試験の患者には受付がないので、増えるのは後者。
    /// </summary>
    protected async Task<long> CountViewsAsync(TestTenant tenant, string? patientId) =>
        await CountAuditAsync(tenant, "patient.viewed", patientId) + await CountAuditAsync(tenant, "patient.viewed_without_appointment", patientId);

    private static readonly JsonSerializerOptions Unescaped = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// 応答の一部を、日本語を \uXXXX にしない文字列にする（文字の有無の照らし用）。既定の ToJsonString() は日本語を逃がすので、
    /// Contains は正しい実装でも落ち、DoesNotContain は何も確かめない（lessons の「試験」）。
    /// </summary>
    protected static string Text(JsonNode node) => node.ToJsonString(Unescaped);

    /// <summary>応答から、読むたびに変わる項目（readAt・openToken）を除いた文字列。範囲の外の分類で応答が変わらないことの比較用。</summary>
    protected static string Stable(JsonNode json)
    {
        var copy = (JsonObject)JsonNode.Parse(json.ToJsonString())!;
        copy.Remove("readAt");
        copy.Remove("openToken");
        return copy.ToJsonString();
    }

    /// <summary>試験の補助：台帳の件数と件の数を食い違わせる（管理用の接続でアレルギーの件の版の行を消す。10.2節の REQ-205 の10・7）。</summary>
    protected async Task BreakAllergyCountAsync(TestTenant tenant, string patientId)
    {
        // 表は FORCE ROW LEVEL SECURITY なので、所有者の接続では行が見えず0行しか消えない。管理用の接続で消し、食い違いを作れたことを確かめる。
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("DELETE FROM patients.allergy_entry_version WHERE tenant_id = @t AND patient_id = @p", connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        command.Parameters.AddWithValue("p", Guid.Parse(patientId));
        Assert.True(await command.ExecuteNonQueryAsync(Ct) > 0, "食い違いを作れなかった（件の版の行が消えていない）");
    }
}

