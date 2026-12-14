using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 病名の取消と、看護師・管理栄養士の病名の読み（#470、リスクA。REQ-406・REQ-407）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/diseases.md 15節（15.3 の表、15.5 の手順、15.8 の監査、15.10 の失敗の扱い、15.12 の DZ-30〜46・DZ-25）と ADR-0048。
/// 危険事象：HZ-125（別の患者に付けた病名）、HZ-127（送った後に変わった）、HZ-152（誤った取消）、HZ-155（開いたままの画面）、HZ-156（送った後の取消）。
/// 取消の型はまだないので、HTTP の形と DB の表（設計メモ 15.3 の名前）だけを直接使う（実装前でも試験の部品全体がコンパイルできるように）。
///
/// 設計メモが決めていなくて推測した点（食い違えば、設計メモか試験のどちらかを直す。名前の合わせ込みはここだけで済むようにしてある）：
/// C1 409 disease-version-conflict の本文の今の版の項目名は決まっていないので、本文の生の文字列に今の版の ID が出ていること、古い版の中身（病名の名前）が出ていないことだけを見る（#466 の DZ07 と同じ）。
/// C2 取消の前の読み（15.5.2）の項目の入れ子は表のとおり：encounterId・patientId・encounter{serviceDate,…}・disease{diseaseId,versionId,versionNumber,displayName,…}・
///    createdEncounter{encounterId,serviceDate,createdInThisEncounter}・versions[{versionNumber,changeKind,encounterId,serviceDate,finalizedAt}]・
///    addableEncounters[{encounterId,serviceDate,status}]・sentEncounters[{encounterId,serviceDate}]。createdInThisEncounter は createdEncounter の中に置く
///    （表の「createdEncounter」の行に並べて書いてあるため）。
/// C3 看護師・管理栄養士の読み（15.5.3）の病名の配列は current、各要素の項目は表のとおり（diseaseId・displayName・coded・startedOn・suspected・primary・outcome・outcomeOn）。
///    outcome は医師の一覧と同じ形（符号の文字列か、kind を持つ入れ子か）を問わず、ここでは中身の文字列に転帰の符号が出ることだけを見る。
/// C4 受付の状態を「予診済み」（pre_examined）・「会計済み」（settled）にするのは、管理用の接続で状態の遷移を足して行う（#421 の試験の ForceAwaitingBillingAsync と同じ形）。
/// </summary>
public abstract class Issue470DiseaseCancelBase : DiseasesTestBase
{
    protected const string CancelReason = "架空の理由：同じ読みの別の患者の受付に付けた";

    // ---------- 取消（15.5.1） ----------

    protected static JsonObject CancelBody(string patientId, string encounterId, string versionId, string cause = "mixup", string? reason = CancelReason,
        Guid? requestId = null)
    {
        var body = new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionId"] = versionId,
            ["cause"] = cause,
        };
        if (reason is not null) body["reason"] = reason;
        return body;
    }

    protected static Task<HttpResponseMessage> CancelDiseaseAsync(Browser browser, string diseaseId, JsonObject body) =>
        browser.PostAsync($"{Dz}/{diseaseId}/cancel", body);

    protected static Task<HttpResponseMessage> CancelDiseaseAsync(Browser browser, string diseaseId, string patientId, string encounterId, string versionId,
        string cause = "mixup", string? reason = CancelReason, Guid? requestId = null) =>
        CancelDiseaseAsync(browser, diseaseId, CancelBody(patientId, encounterId, versionId, cause, reason, requestId));

    /// <summary>取消して、応答の本文を返す（200 でなければ落とす）。</summary>
    protected static async Task<JsonNode> CancelDiseaseOkAsync(Browser browser, string diseaseId, string patientId, string encounterId, string versionId,
        string cause = "mixup", string? reason = CancelReason)
    {
        var response = await CancelDiseaseAsync(browser, diseaseId, patientId, encounterId, versionId, cause, reason);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"病名の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await JsonOf(response))!;
    }

    // ---------- 取消の前の読み（15.5.2）・看護師と管理栄養士の読み（15.5.3） ----------

    protected static Task<HttpResponseMessage> PreviewAsync(Browser browser, string diseaseId, string? encounterId) =>
        browser.GetAsync(encounterId is null ? $"{Dz}/{diseaseId}/cancellation-preview" : $"{Dz}/{diseaseId}/cancellation-preview?encounterId={encounterId}");

    protected static async Task<JsonNode> PreviewOkAsync(Browser browser, string diseaseId, string encounterId)
    {
        var response = await PreviewAsync(browser, diseaseId, encounterId);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"取消の前の読みが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await JsonOf(response))!;
    }

    protected static Task<HttpResponseMessage> CurrentDiseasesAsync(Browser browser, string encounterId) =>
        browser.GetAsync($"{Enc}/{encounterId}/diseases/current");

    protected static async Task<JsonNode> CurrentDiseasesOkAsync(Browser browser, string encounterId)
    {
        var response = await CurrentDiseasesAsync(browser, encounterId);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"今の病名の読みが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await JsonOf(response))!;
    }

    /// <summary>医師の一覧（6.4）の current の病名の ID。</summary>
    protected static string[] CurrentIds(JsonNode list) => list["current"]!.AsArray().Select(x => (string)x!["diseaseId"]!).ToArray();

    /// <summary>医師の一覧（15.5.4）の cancelled の病名の ID。</summary>
    protected static string[] CancelledIds(JsonNode list) => list["cancelled"]!.AsArray().Select(x => (string)x!["diseaseId"]!).ToArray();

    // ---------- DB（管理用の接続） ----------

    protected Task<long> CancellationRowsAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM orders.disease_cancellation WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> CancellationRowsOfDiseaseAsync(string diseaseId) =>
        CountAsync("SELECT count(*) FROM orders.disease_cancellation WHERE disease_id = @d", ("d", Guid.Parse(diseaseId)));

    protected Task<long> VersionsOfDiseaseAsync(string diseaseId) =>
        CountAsync("SELECT count(*) FROM orders.disease_version WHERE disease_id = @d", ("d", Guid.Parse(diseaseId)));

    /// <summary>取消の行の、試験で照らす列（15.3）。</summary>
    protected sealed record CancellationRow(Guid PatientId, Guid CancelledVersionId, int CancelledVersionNumber, Guid EncounterId, string Cause, string Reason,
        Guid CancelledBy);

    protected async Task<CancellationRow?> CancellationRowAsync(string diseaseId)
    {
        await using var admin = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT patient_id, cancelled_version_id, cancelled_version_number, encounter_id, cause, reason, cancelled_by
            FROM orders.disease_cancellation WHERE disease_id = @d
            """, admin);
        command.Parameters.AddWithValue("d", Guid.Parse(diseaseId));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        if (!await reader.ReadAsync(Ct)) return null;
        var row = new CancellationRow(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt32(2), reader.GetGuid(3), reader.GetString(4), reader.GetString(5), reader.GetGuid(6));
        Assert.False(await reader.ReadAsync(Ct), "同じ病名の取消の行が2つある");
        return row;
    }

    /// <summary>その病名のすべての版の指紋（版・中身・修飾語。取消の前後で変わらないこと。REQ-406 の2）。</summary>
    protected async Task<string> AllVersionFingerprintsAsync(string diseaseId)
    {
        var ids = new List<string>();
        await using (var admin = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("SELECT id FROM orders.disease_version WHERE disease_id = @d ORDER BY version_number", admin);
            command.Parameters.AddWithValue("d", Guid.Parse(diseaseId));
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct)) ids.Add(reader.GetGuid(0).ToString());
        }

        var parts = new List<string>();
        foreach (var id in ids) parts.Add(await DiseaseVersionFingerprintAsync(id));
        return string.Join("\n", parts);
    }

    // ---------- 受付の状態を進める（C4） ----------

    /// <summary>
    /// 管理用の接続で、受付の状態を <paramref name="to"/> に進める遷移を1つ足す（試験の準備。遷移の口の確かめは各チケットの試験が持つ）。
    /// cause は遷移の種類の CHECK（reception.encounter_status_change）に合わせる。
    /// </summary>
    protected async Task ForceStatusAsync(Setup s, string encounterId, string to)
    {
        var cause = to switch
        {
            "pre_examined" => "preinterview_recorded",
            "awaiting_billing" => "billing_submitted",
            "settled" => "settlement_confirmed",
            _ => throw new ArgumentOutOfRangeException(nameof(to), to, "この準備で進められない状態"),
        };
        await using var admin = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            WITH last AS (SELECT sequence, to_status FROM reception.encounter_status_change WHERE tenant_id = @t AND encounter_id = @e ORDER BY sequence DESC LIMIT 1),
            ins AS (
              INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, reason, source_id, changed_at, changed_by)
              SELECT gen_random_uuid(), @t, @e, sequence + 1, to_status, @to, @cause, NULL, gen_random_uuid(), now(), @by FROM last
              RETURNING sequence, changed_at)
            UPDATE reception.encounter_state st SET status = @to, last_sequence = ins.sequence, updated_at = ins.changed_at
            FROM ins WHERE st.tenant_id = @t AND st.encounter_id = @e
            """, admin);
        command.Parameters.AddWithValue("t", s.Tenant.Id);
        command.Parameters.AddWithValue("e", Guid.Parse(encounterId));
        command.Parameters.AddWithValue("to", to);
        command.Parameters.AddWithValue("cause", cause);
        command.Parameters.AddWithValue("by", s.ClerkStaffId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        Assert.Equal(to, await StatusOfAsync(s.Clerk, encounterId));
    }
}
