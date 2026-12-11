using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #611（INS-2、リスクA）の受入試験の共通部分。保険の組合せ番号とレセコンの番号の対応（REQ-207 の4）。実装より先に、実装者とは別に qa が書いた。
/// 設計メモ：docs/specs/insurance.md 3.4・9節・10節。危険事象：HZ-014（保険の訂正がレセコンに伝わらない）。
/// 設計メモは 9節で「表と口の形の骨組みまで」を決め、API の本文の形は INS-2 の設計に任せている。そのため次のように推測した
/// （実装のときに食い違えば、設計メモか試験のどちらかを直す。PR 本文にも挙げた）：
/// (1) 対応を足す：POST /api/patients/{patientId}/insurance-combination-links。本文は {patientId, combinationNumber, members:[{position, insuranceId, insuranceVersionId}]}。
///     position 0 が主保険、1〜4 が公費（9.1節）。成功は 200 か 201。本文の patientId がパスと違えば 409 patient-mismatch（5.1節と同じ形）。
///     同じ患者・同じ番号の再送は「付け替え」として前の対応を置き換える（9.1節「同じ患者の同じ組合せ番号の有効な対応は1つ」）。
/// (2) 対応を読む：GET 同じパス。応答は {items:[{linkId, combinationNumber, state, members:[{position, insuranceId, insuranceVersionId}]}]}。
///     state は "current"（組の中の全部の版が今の版で、件が取り消されていない）か "stale"（9.3節の古くなった対応）。
/// (3) 確かめ待ちの一覧：GET /api/billing/insurance-link-reviews。応答は {items:[{patientId, insuranceId, reason}]}。
///     reason は "link-stale"（対応のある件が直された・取り消された）か "not-linked"（有効な件がどの対応にも入っていない。9.3節の末尾）。
///     取り消し済みで対応のない件は出さない。
/// (4) 表（9.1節）：billing_link.insurance_combination_link、insurance_combination_member。追記だけ（zero_app に UPDATE・DELETE がない）。
/// (5) 監査の種類：billing_link.insurance_combination_linked（患者IDつき。番号は入れない）。
/// (6) 失敗の状態：入力が不正＝400、パスの患者の実在しない・別の医療機関＝404、状態が合わない（古い版・取り消し済み・位置と種類が違う・レセコンの患者番号の対応がない）＝
///     400・404・409・422 のどれか（設計メモは問題の種類まで決めていない）。
/// 権限は #427 と同じく、書くのは billing.operate（医事職員）、読むのは billing.operate.view。管理栄養士は両方 403。
/// 実装の PR で Status=Pending を外す。
/// </summary>
public abstract class Issue611Base : BillingLinkTestBase
{
    protected const string CombinationNumber = "7421";
    protected const string OtherCombinationNumber = "7433";
    protected const string Reviews = "/api/billing/insurance-link-reviews";

    protected static readonly HttpStatusCode[] Refusals =
        [HttpStatusCode.BadRequest, HttpStatusCode.NotFound, HttpStatusCode.Conflict, HttpStatusCode.UnprocessableEntity];

    // ---- 架空の番号（insurance.md 8.4節：都道府県に当たる桁を 00） ----

    protected static string InsurerNumber(int i = 3) => $"060000{i:D2}";

    protected static string PayerNumber(int i = 4) => $"540000{i:D2}";

    protected static JsonObject Medical(int i = 3, string number = "1234") => new()
    {
        ["kind"] = "medical", ["insurerNumber"] = InsurerNumber(i), ["insuredSymbol"] = "カクウ１", ["insuredNumber"] = number,
        ["insuredBranch"] = "00", ["insuredRelationship"] = "insured", ["validFrom"] = "2026-04-01", ["validTo"] = null,
    };

    protected static JsonObject PublicExpense(int i = 4) => new()
    {
        ["kind"] = "public_expense", ["payerNumber"] = PayerNumber(i), ["recipientNumber"] = "0000001", ["validFrom"] = null, ["validTo"] = null,
    };

    protected sealed record Ins(string InsuranceId, string VersionId);

    protected sealed record Patient(string Id, string Number, string External);

    // ---- 患者・保険 ----

    /// <summary>患者を登録し、レセコンの患者番号を対応づける（組合せの対応を書く前提。9.1節 patient_link_id）。</summary>
    protected static async Task<Patient> LinkedPatientAsync(Setup s, int person, string external)
    {
        var patient = await RegisterOkAsync(s.Clerk, Distinct(person));
        await LinkReceiptOkAsync(s.Clerk, patient.Id, external, patient.Number);
        return new Patient(patient.Id, patient.Number, external);
    }

    protected static async Task<Ins> RecordInsuranceAsync(Browser b, string patientId, JsonObject content)
    {
        var body = (JsonObject)content.DeepClone();
        body["patientId"] = patientId;
        body["requestId"] = Guid.NewGuid().ToString();
        var r = await b.PostAsync($"/api/patients/{patientId}/insurances", body);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var j = JsonNode.Parse(await r.Content.ReadAsStringAsync(Ct))!;
        return new Ins((string)j["insuranceId"]!, (string)j["version"]!["versionId"]!);
    }

    /// <summary>直す。新しい版の ID を返す。</summary>
    protected static async Task<string> CorrectAsync(Browser b, string patientId, Ins ins, JsonObject content, string? expectedVersionId = null)
    {
        var body = (JsonObject)content.DeepClone();
        body.Remove("kind");
        body["patientId"] = patientId;
        body["expectedVersionId"] = expectedVersionId ?? ins.VersionId;
        body["reason"] = "架空の訂正";
        var r = await b.PostAsync($"/api/patients/{patientId}/insurances/{ins.InsuranceId}/versions", body);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (string)JsonNode.Parse(await r.Content.ReadAsStringAsync(Ct))!["version"]!["versionId"]!;
    }

    protected static async Task RetractAsync(Browser b, string patientId, string insuranceId, string versionId)
    {
        var r = await b.PostAsync($"/api/patients/{patientId}/insurances/{insuranceId}/retraction",
            new JsonObject { ["patientId"] = patientId, ["expectedVersionId"] = versionId, ["reason"] = "架空の取り消し" });
        Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"取り消しが {(int)r.StatusCode}");
    }

    // ---- 組合せの対応 ----

    protected static string LinkPath(string patientId) => $"/api/patients/{patientId}/insurance-combination-links";

    protected static JsonObject Member(int position, string insuranceId, string versionId) =>
        new() { ["position"] = position, ["insuranceId"] = insuranceId, ["insuranceVersionId"] = versionId };

    protected static JsonObject Combination(string patientId, string? number, params JsonObject[] members) => new()
    {
        ["patientId"] = patientId, ["combinationNumber"] = number, ["members"] = new JsonArray(members.Select(m => (JsonNode)m.DeepClone()).ToArray()),
    };

    protected static Task<HttpResponseMessage> PostLinkAsync(Browser b, string patientId, JsonObject body) => b.PostAsync(LinkPath(patientId), body);

    protected static async Task LinkOkAsync(Browser b, string patientId, string number, params Ins[] members)
    {
        var r = await PostLinkAsync(b, patientId, Combination(patientId, number, members.Select((m, i) => Member(i, m.InsuranceId, m.VersionId)).ToArray()));
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"組合せの対応が {(int)r.StatusCode}: {text}");
    }

    protected static async Task<JsonArray> LinksAsync(Browser b, string patientId)
    {
        var r = await b.GetAsync(LinkPath(patientId));
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == HttpStatusCode.OK, $"対応の一覧が {(int)r.StatusCode}: {text}");
        return (JsonNode.Parse(text)!["items"] as JsonArray) ?? throw new Xunit.Sdk.XunitException($"items の配列がない（試験の推測 (2)）：{text}");
    }

    protected static async Task<JsonArray> ReviewsAsync(Browser b)
    {
        var r = await b.GetAsync(Reviews);
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == HttpStatusCode.OK, $"確かめ待ちの一覧が {(int)r.StatusCode}: {text}");
        return (JsonNode.Parse(text)!["items"] as JsonArray) ?? throw new Xunit.Sdk.XunitException($"items の配列がない（試験の推測 (3)）：{text}");
    }

    /// <summary>確かめ待ちの一覧から、その件の行の reason（なければ null）。</summary>
    protected static string? ReasonFor(JsonArray reviews, string insuranceId) =>
        reviews.OfType<JsonObject>().Where(r => (string?)r["insuranceId"] == insuranceId).Select(r => (string?)r["reason"]).SingleOrDefault();

    protected static string? StateOfNumber(JsonArray links, string number) =>
        links.OfType<JsonObject>().Where(l => (string?)l["combinationNumber"] == number).Select(l => (string?)l["state"]).SingleOrDefault();

    // ---- 管理用の接続 ----

    protected Task<long> LinkRowsAsync(TestTenant t) => CountAsync("insurance_combination_link", t);

    protected Task<long> MemberRowsAsync(TestTenant t) => CountAsync("insurance_combination_member", t);

    protected async Task<long[]> CombinationCountsAsync(TestTenant t) => [await LinkRowsAsync(t), await MemberRowsAsync(t)];

    protected async Task AssertCountsAsync(TestTenant t, long links, long members)
    {
        var actual = await CombinationCountsAsync(t);
        Assert.True(actual[0] == links && actual[1] == members, $"組合せの表の行数が（組 {actual[0]}、中身 {actual[1]}）。期待は（組 {links}、中身 {members}）");
    }

    protected async Task<T> AdminScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var result = await command.ExecuteScalarAsync(Ct);
        return result is null or DBNull ? default! : (T)Convert.ChangeType(result, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }
}
