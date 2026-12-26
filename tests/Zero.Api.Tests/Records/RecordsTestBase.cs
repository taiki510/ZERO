using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Reception;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 短い記録（SOAPの下書き→確定。#245、リスクA）の受入試験の共通部分。実装より先に qa が書いた。
/// 設計メモ docs/specs/visit-flow.md の 5.2（表）・6.2（確定）・6.3（下書き）・7.2（API）・8（権限と監査）・9.1・11.1 と ADR-0024 に沿う。
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、設計メモか試験のどちらかを直す）：
/// 確定の応答の項目名は versionId・versionNumber・finalizedAt。受付の状態の項目名は決まっていないので、状態は受付1件の応答（GET /api/encounters/{id}）の status で見る。
/// 作成の応答は recordId・revision。保存の応答は revision・lastDraftedAt・clinicalAtOutsideServiceDate。
/// 一覧（GET /api/encounters/{id}/records）の配列は finalizedVersions・myDrafts・otherDrafts、項目名は 7.2 の表のとおり（書き手は author{staffId,displayName} と推測）。
/// 保存の PUT は Browser.SendAsync で送る（Browser に PutAsync がない）。
/// 保存の本文は clinicalAt を常に送る（7.2 の本文の項目。省けない）。呼び出し側が渡さないときは、その受付の受付時刻（acceptedAt。下書きを作った補助が読んで覚えておく）を入れる。覚えていなければ例外にする（今の時刻を黙って入れない）。
/// 画面は読んだ診療の日時をそのまま送り返すので、実際の使い方に近く、日本時間の0時をまたいでも受付と同じ日のままで不安定にならない。
/// 受付時刻（accepted_at）と診療日は DB の now()（実際の時計）で決まるので、「サーバーの今より後は 400」の判定と last_drafted_at も、
/// 試験のホストの固定の時計（FakeClock）ではなく DB の now() で取る、という前提を置いている。TimeProvider で判定すると、受付時刻が「未来」になって試験は落ちる。
/// 実装のとき食い違えば、設計メモか試験のどちらかを直す。
/// </summary>
public abstract class RecordsTestBase : ReceptionTestBase
{
    protected const string Rec = "/api/records";

    // 受付ごとの受付時刻。CreateDraftOkAsync が読んで覚え、SaveBody の既定の clinicalAt に使う（試験ごとに受付IDは別）。
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> AcceptedAtOf = new();

    protected static Task<HttpResponseMessage> CreateRecordAsync(Browser browser, string encounterId, string patientId, Guid? requestId = null, string recordType = "physician_soap") =>
        browser.PostAsync($"{Enc}/{encounterId}/records", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["recordType"] = recordType,
        });

    /// <summary>下書きを作って recordId と revision を返す。</summary>
    protected static async Task<(string RecordId, int Revision)> CreateDraftOkAsync(Browser browser, string encounterId, string patientId)
    {
        var response = await CreateRecordAsync(browser, encounterId, patientId);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        AcceptedAtOf[encounterId] = (await GetEncounterAsync(browser, encounterId))["acceptedAt"]!.GetValue<DateTimeOffset>();
        var json = (await JsonOf(response))!;
        return ((string)json["recordId"]!, (int)json["revision"]!);
    }

    /// <summary>CreateDraftOkAsync が覚えた受付時刻。覚えていなければ例外（今の時刻を黙って使わない）。</summary>
    protected static DateTimeOffset RememberedAcceptedAt(string encounterId) =>
        AcceptedAtOf.TryGetValue(encounterId, out var accepted)
            ? accepted
            : throw new InvalidOperationException("この受付の受付時刻を覚えていません。CreateDraftOkAsync で下書きを作るか、clinicalAt を渡してください。");

    /// <summary>保存の本文。名指しする下書き（版・試み。#1183）は、書き始めの第1版が既定。訂正の下書きには呼ぶ側が番号を渡す。</summary>
    protected static JsonObject SaveBody(string patientId, string encounterId, int expectedRevision,
        string s = "", string o = "", string a = "", string p = "", DateTimeOffset? clinicalAt = null,
        int versionNumber = 1, int attemptNumber = 1)
    {
        var body = new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionNumber"] = versionNumber,
            ["attemptNumber"] = attemptNumber,
            ["expectedRevision"] = expectedRevision,
            ["subjective"] = s,
            ["objective"] = o,
            ["assessment"] = a,
            ["plan"] = p,
        };
        // 受付時刻を覚えていない受付で既定に頼ると、試験の時計（今）で確かめることになり、日本時間0時台に不安定になる。黙って今を入れずに止める（#261 の申し送り）。
        var at = clinicalAt ?? RememberedAcceptedAt(encounterId);
        body["clinicalAt"] = at.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        return body;
    }

    protected static Task<HttpResponseMessage> SaveAsync(Browser browser, string recordId, JsonObject body) =>
        browser.SendAsync(HttpMethod.Put, $"{Rec}/{recordId}/draft", body);

    protected static Task<HttpResponseMessage> FinalizeAsync(Browser browser, string recordId, string patientId, string encounterId, int expectedRevision, Guid? requestId = null,
        int versionNumber = 1, int attemptNumber = 1) =>
        browser.PostAsync($"{Rec}/{recordId}/finalize", new JsonObject
        {
            ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionNumber"] = versionNumber,
            ["attemptNumber"] = attemptNumber,
            ["expectedRevision"] = expectedRevision,
        });

    protected static async Task<int> SaveOkAsync(Browser browser, string recordId, string patientId, string encounterId, int expectedRevision,
        string s = "", string o = "", string a = "", string p = "", DateTimeOffset? clinicalAt = null)
    {
        var response = await SaveAsync(browser, recordId, SaveBody(patientId, encounterId, expectedRevision, s, o, a, p, clinicalAt));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (int)(await JsonOf(response))!["revision"]!;
    }

    protected static Task<HttpResponseMessage> ListRecordsAsync(Browser browser, string encounterId) => browser.GetAsync($"{Enc}/{encounterId}/records");

    protected static async Task<JsonNode> ListRecordsOkAsync(Browser browser, string encounterId)
    {
        var response = await ListRecordsAsync(browser, encounterId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    /// <summary>一覧の応答の生の本文。日本語を含む文字の比べは、JsonNode.ToJsonString()（日本語を \uXXXX に書き換える）でなくこちらで行う。</summary>
    protected static async Task<string> ListRecordsRawAsync(Browser browser, string encounterId)
    {
        var response = await ListRecordsAsync(browser, encounterId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync(Ct);
    }

    protected static async Task<string> StatusOfAsync(Browser browser, string encounterId) =>
        (await GetEncounterAsync(browser, encounterId))["status"]!.GetValue<string>();

    protected async Task<long> CountRecordsAsync(TestTenant tenant) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM records.clinical_record WHERE tenant_id = @t", ("t", tenant.Id)), System.Globalization.CultureInfo.InvariantCulture);

    protected async Task<long> CountVersionsAsync(TestTenant tenant) =>
        Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM records.record_version WHERE tenant_id = @t", ("t", tenant.Id)), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>1つの受付と患者、医師の下書き1件（4欄に書いたもの）まで用意する。</summary>
    protected async Task<(Setup S, string PatientId, string EncounterId, string RecordId, int Revision)> OneDraftAsync(
        string s = "咳が続く", string o = "胸部に雑音なし", string a = "架空の評価", string p = "架空の計画")
    {
        var setup = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(setup.Clerk, Person(1));
        var encounterId = await CreateOkAsync(setup.Clerk, CreateBody(patient.Id, setup));
        var (recordId, revision) = await CreateDraftOkAsync(setup.Physician, encounterId, patient.Id);
        revision = await SaveOkAsync(setup.Physician, recordId, patient.Id, encounterId, revision, s, o, a, p);
        return (setup, patient.Id, encounterId, recordId, revision);
    }
}
