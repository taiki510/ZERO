using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 記録の保存・確定の要求が、画面で見ている下書き（版・試み・revision）を名指しすること（#1183、リスクA、HZ-104。REQ-320・321）の受入試験の共通部分。
/// 実装より先に、実装者とは別に qa が書いた。
///
/// この試験が決めた API の形（医師の記録・追記は /api/records/{id}、栄養指導の記録は /api/nutrition-records/{id}。破棄の本文と同じ項目）：
/// (1) PUT …/draft と POST …/finalize の本文に versionNumber（1以上の整数）と attemptNumber（1〜32767 の整数）を必ず入れる。ない・形が違えば 400（何も書かない）。
///     処方（#1071）と違い、省いた本文を「最新の下書き」と読まない。前の版の画面を開いたままのタブが、同じ穴から見ていない下書きに届くため。
/// (2) サーバーは最新の下書きではなく、本文が名指しした下書きを見る。その下書きが確定済みなら 409 draft-already-finalized、破棄済みなら 409 draft-discarded、
///     そもそもなければ 409 draft-not-found、生きているが revision が違えば今までどおり 409 draft-revision-conflict。どれも何も書かず、本文に記録の中身を入れない。
/// (3) 患者・受付の食い違い（409 record-context-mismatch）、書き手でない（403 not-draft-author）、別の医療機関（404）の判定は今のまま変えない。
/// (4) 同じ requestId の確定の送り直しは、同じ記録・同じ版・同じ revision なら1回目の結果を 200 で返す。版が違えば 409 request-id-reused。
///
/// 記録の種類は、確定の要求を通るものを全部（RecordsEndpoints.cs の FinalizeCoreAsync を通る口：医師の記録・追記・栄養指導の記録）。予診は下書きを持たない。
/// </summary>
public abstract class Issue1183TestBase : Issue422TestBase
{
    protected const string Soap = "physician_soap";
    protected const string Addendum = "physician_addendum";
    protected const string Nutrition = "nutrition_guidance";
    protected const string ReasonOfB = "架空の理由：別のタブで直した";

    /// <summary>記録1件と、それを書いた職員（同じ職員が2つのタブで開く。セッションは同じ）。</summary>
    protected sealed record Doc(string Kind, Setup S, Browser Author, string PatientId, string EncounterId, string RecordId)
    {
        public string Path => $"{(Kind == Nutrition ? "/api/nutrition-records" : Rec)}/{RecordId}";
    }

    /// <summary>画面が見ている下書き。画面と同じに、受付ごとの一覧の自分の下書き（myDrafts）から読む。</summary>
    protected sealed record Seen(int VersionNumber, int AttemptNumber, int Revision, string Text, string? Reason);

    // ---------- 準備 ----------

    /// <summary>患者1人と受付を足し、その種類の記録の、まだ何も書いていない第1版の下書きを作る。</summary>
    protected async Task<Doc> NewDocAsync(string kind, Setup s, Browser author, int person = 1)
    {
        var patient = await RegisterOkAsync(s.Clerk, Person(person));
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        switch (kind)
        {
            case Soap:
                return new Doc(kind, s, author, patient.Id, encounterId, (await CreateDraftOkAsync(author, encounterId, patient.Id)).RecordId);
            case Addendum:
                var (original, version) = await OriginalAsync(s, author, encounterId, patient.Id);
                var addendum = await author.PostAsync($"{Rec}/{original}/addenda", new JsonObject
                {
                    ["requestId"] = Guid.NewGuid().ToString(),
                    ["patientId"] = patient.Id,
                    ["encounterId"] = encounterId,
                    ["baseVersionId"] = version,
                });
                return new Doc(kind, s, author, patient.Id, encounterId, (string)(await OkAsync(addendum, HttpStatusCode.Created))["recordId"]!);
            case Nutrition:
                var created = await author.PostAsync($"{Enc}/{encounterId}/nutrition-records", new JsonObject
                {
                    ["requestId"] = Guid.NewGuid().ToString(),
                    ["patientId"] = patient.Id,
                    ["nutritionRequestId"] = null,
                });
                return new Doc(kind, s, author, patient.Id, encounterId, (string)(await OkAsync(created, HttpStatusCode.Created))["recordId"]!);
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "知らない種類");
        }
    }

    /// <summary>追記の元の、確定した医師の記録。この試験の対象の口（保存・確定）を通るので、対象と同じ形の本文で送る。</summary>
    private async Task<(string RecordId, string VersionId)> OriginalAsync(Setup s, Browser author, string encounterId, string patientId)
    {
        var doc = new Doc(Soap, s, author, patientId, encounterId, (await CreateDraftOkAsync(author, encounterId, patientId)).RecordId);
        var draft = await WriteAsync(doc, await SeeAsync(doc), "追記の元の訴え");
        return (doc.RecordId, await FinalizeAnyAsync(doc, draft));
    }

    protected async Task<Doc> SetUpDocAsync(string kind)
    {
        var s = await SetUpReceptionAsync();
        return await NewDocAsync(kind, s, await AuthorOfAsync(kind, s));
    }

    /// <summary>その種類の記録を書ける職員（医師の記録・追記は医師、栄養指導の記録は管理栄養士）。</summary>
    protected async Task<Browser> AuthorOfAsync(string kind, Setup s) => kind == Nutrition ? await DietitianAsync(s.Tenant, 60) : s.Physician;

    protected async Task<Browser> DietitianAsync(TestTenant tenant, int n) =>
        (await LoginStaffAsync(tenant, $"test-user-{n}", $"架空 栄養士{n}", Role.Dietitian)).Browser;

    // ---------- 読む ----------

    /// <summary>自分の下書き。生きている下書きがなければ null。</summary>
    protected static async Task<Seen?> SeeOrNullAsync(Doc doc)
    {
        var response = await doc.Author.GetAsync($"{Enc}/{doc.EncounterId}/{(doc.Kind == Nutrition ? "nutrition-records" : "records")}");
        var row = (await OkAsync(response))["myDrafts"]!.AsArray().SingleOrDefault(d => (string)d!["recordId"]! == doc.RecordId);
        return row is null ? null : new Seen((int)row["versionNumber"]!, (int)row["attemptNumber"]!, (int)row["revision"]!, (string)row["subjective"]!, (string?)row["correctionReason"]);
    }

    protected static async Task<Seen> SeeAsync(Doc doc) => await SeeOrNullAsync(doc) ?? throw new InvalidOperationException("自分の下書きがありません。");

    // ---------- 送る ----------

    protected async Task<JsonObject> SaveBodyOfAsync(Doc doc, Seen seen, string text, string? reason)
    {
        var body = new JsonObject
        {
            ["patientId"] = doc.PatientId,
            ["encounterId"] = doc.EncounterId,
            ["versionNumber"] = seen.VersionNumber,
            ["attemptNumber"] = seen.AttemptNumber,
            ["expectedRevision"] = seen.Revision,
            ["subjective"] = text,
            ["objective"] = "架空の所見",
            ["assessment"] = "架空の評価",
            ["plan"] = "架空の計画",
        };
        if (doc.Kind != Addendum) body["clinicalAt"] = (await AcceptedAtInDbAsync(doc.EncounterId)).ToString("O", CultureInfo.InvariantCulture); // 追記は送らない（400 になる）
        if (doc.Kind == Nutrition)
        {
            body["guidanceMinutes"] = 30;
            body["guidanceForm"] = "individual";
        }

        if (seen.VersionNumber > 1) body["correctionReason"] = reason; // 画面と同じに、訂正の下書きにだけ送る
        return body;
    }

    protected static JsonObject FinalizeBodyOf(Doc doc, Seen seen, Guid? requestId = null) => new()
    {
        ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
        ["patientId"] = doc.PatientId,
        ["encounterId"] = doc.EncounterId,
        ["versionNumber"] = seen.VersionNumber,
        ["attemptNumber"] = seen.AttemptNumber,
        ["expectedRevision"] = seen.Revision,
    };

    protected static Task<HttpResponseMessage> PutDraftAsync(Doc doc, JsonObject body, Browser? by = null) => (by ?? doc.Author).SendAsync(HttpMethod.Put, $"{doc.Path}/draft", body);

    protected static Task<HttpResponseMessage> PostFinalizeAsync(Doc doc, JsonObject body, Browser? by = null) => (by ?? doc.Author).PostAsync($"{doc.Path}/finalize", body);

    /// <summary>画面で見ている下書きを名指しして、保存か確定を送る。</summary>
    protected async Task<HttpResponseMessage> SendAsync(string operation, Doc doc, Seen seen, string text) =>
        operation == "save"
            ? await PutDraftAsync(doc, await SaveBodyOfAsync(doc, seen, text, "架空の理由：前のタブの理由"))
            : await PostFinalizeAsync(doc, FinalizeBodyOf(doc, seen));

    /// <summary>名指しした下書きに書いて、保存できた後の下書きを返す。</summary>
    protected virtual async Task<Seen> WriteAsync(Doc doc, Seen seen, string text, string? reason = ReasonOfB)
    {
        var saved = await OkAsync(await PutDraftAsync(doc, await SaveBodyOfAsync(doc, seen, text, reason)));
        return seen with { Revision = (int)saved["revision"]!, Text = text, Reason = seen.VersionNumber > 1 ? reason : null };
    }

    /// <summary>名指しした下書きを確定し、できた版の ID を返す。</summary>
    protected virtual async Task<string> FinalizeAnyAsync(Doc doc, Seen seen) => (string)(await OkAsync(await PostFinalizeAsync(doc, FinalizeBodyOf(doc, seen))))["versionId"]!;

    /// <summary>［訂正する］を押し、一覧から訂正の下書きを読む。</summary>
    protected static async Task<Seen> CorrectAsync(Doc doc, string baseVersionId)
    {
        await OkAsync(await doc.Author.PostAsync($"{doc.Path}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = doc.PatientId,
            ["encounterId"] = doc.EncounterId,
            ["baseVersionId"] = baseVersionId,
        }), HttpStatusCode.Created);
        return await SeeAsync(doc);
    }

    protected static async Task ThrowAwayAsync(Doc doc, Seen seen) =>
        await OkAsync(await doc.Author.PostAsync($"{doc.Path}/discard", new JsonObject
        {
            ["patientId"] = doc.PatientId,
            ["encounterId"] = doc.EncounterId,
            ["versionNumber"] = seen.VersionNumber,
            ["attemptNumber"] = seen.AttemptNumber,
            ["expectedRevision"] = seen.Revision,
            ["reason"] = "架空の理由：訂正をやめる",
        }));

    protected static async Task<JsonNode> OkAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(status == response.StatusCode, $"期待 {(int)status}、実際 {(int)response.StatusCode}（{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.AbsolutePath}）: {body}");
        return JsonNode.Parse(body)!;
    }

    // ---------- DB を読む ----------

    /// <summary>
    /// 記録の表の全行・全列と、受付の状態と、保存・確定の監査の数。「断られたら何も変わらない」を中身で比べる
    /// （一覧を読むと閲覧の監査が増えるので、監査は保存・確定だけを数える）。
    /// </summary>
    protected async Task<string> StateAsync(Setup s) => string.Join('\n',
        await RecordTablesFingerprintAsync(s.Tenant),
        "受付：" + await ScalarAdminAsync("SELECT coalesce(string_agg(encounter_id::text || ':' || status, ',' ORDER BY encounter_id), '') FROM reception.encounter_state WHERE tenant_id = @t", ("t", s.Tenant.Id)),
        "保存の監査：" + await CountSucceededAuditAsync(s.Tenant, "record.draft_saved"),
        "確定の監査：" + await CountSucceededAuditAsync(s.Tenant, "record.finalized"));

    protected Task<long> VersionCountAsync(Doc doc) =>
        CountAdminAsync("SELECT count(*) FROM records.record_version WHERE record_id = @r", ("r", Guid.Parse(doc.RecordId)));

    /// <summary>確定した版の S 欄。</summary>
    protected async Task<string> TextOfVersionAsync(string versionId) =>
        (string)(await ScalarAdminAsync("SELECT subjective FROM records.record_version WHERE id = @v", ("v", Guid.Parse(versionId))))!;
}
