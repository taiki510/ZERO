using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計連携の中途データの画面（#543 の残り）と、下見の閲覧の記録・送り直しの止まる理由（#1039）の、API の側の受入試験の共通部分。
/// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト。実装がないと落ちる試験に Status=Pending を付けた。実装の PR で外す）。
/// 設計：docs/specs/billing-link-m3-ui.md 14節（14.5・14.10 の1・14.12 の MD-V7）と、設計担当の答え
/// （https://github.com/taiki510/ZERO/pull/1020#issuecomment-7945883141 。印の材料・比べる場所・足す試験 1〜8）、
/// #1039（セキュリティのレビュー E1・E2。REQ-702 の2・3、prescriptions.md 15.8 の0）。
/// 前の受入試験（LN-01〜LN-16。PR #937）が確かめていることは書き直さない。
/// 架空の値だけを使う。
/// </summary>
public abstract class Issue543ScreenBase : Issue543Base
{
    protected const string ContentsVersionPattern = "^[A-Za-z0-9_-]{43}$";

    // ---------- 下見の印（14.10 の1） ----------

    /// <summary>下見を読み、窓で見た内容の印を返す。止まる理由があるか、印がない・形が違えば落ちる。</summary>
    protected static async Task<string> LookAsync(Browser browser, string encounterId)
    {
        var preview = await PreviewOkAsync(browser, encounterId);
        Assert.Empty(BlockersOf(preview));
        Assert.True(preview["contentsVersion"] is JsonValue, "下見の応答に contentsVersion がない（14.10 の1）");
        var version = (string)preview["contentsVersion"]!;
        Assert.Matches(ContentsVersionPattern, version);
        return version;
    }

    /// <summary>送信の本文を自分で決めて送る。<paramref name="seen"/> は見た内容の印、<paramref name="replaces"/> は新しい世代の置き換える送信。</summary>
    protected static Task<HttpResponseMessage> PostMdAsync(Browser browser, string encounterId, string patientId, string? seen, Guid? key = null, string? replaces = null)
    {
        var body = new JsonObject { ["patientId"] = patientId, ["idempotencyKey"] = (key ?? Guid.NewGuid()).ToString() };
        if (seen is not null) body["expectedContentsVersion"] = seen;
        if (replaces is not null) body["replacesSubmissionId"] = replaces;
        return browser.PostAsync(MdPath(encounterId), body);
    }

    protected static Task<HttpResponseMessage> PostMdAsync(Ready543 r, string? seen, Guid? key = null, string? replaces = null) =>
        PostMdAsync(r.S.Clerk, r.EncounterId, r.PatientId, seen, key, replaces);

    /// <summary>
    /// 409 <paramref name="code"/> で断られ、台帳・監査・受付の状態（<paramref name="before"/>）も、レセコンへの送信の数（<paramref name="submits"/>）も変わらないこと。応答の本文を返す。
    /// </summary>
    protected async Task<string> AssertRefusedAsync(HttpResponseMessage response, string code, Ready543 r, string before, int submits)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"409 {code} のはずが {(int)response.StatusCode}: {text}");
        Assert.Equal(Problem(code), (string?)JsonNode.Parse(text)!["type"]);
        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(submits, CallsOf("SubmitMedicalDataAsync"));
        return text;
    }

    /// <summary>送信の明細の版の ID（処方・病名・検査・栄養指導。重なりを除き、並べたもの）。</summary>
    protected async Task<Guid[]> SentVersionsAsync(string submissionId) =>
        (await RowsAdminAsync("""
            SELECT prescription_version_id AS v FROM billing_link.submission_drug_item WHERE submission_id = @s
            UNION SELECT disease_version_id FROM billing_link.submission_disease_item WHERE submission_id = @s
            UNION SELECT lab_order_version_id FROM billing_link.submission_lab_item WHERE submission_id = @s
            UNION SELECT record_version_id FROM billing_link.submission_nutrition_item WHERE submission_id = @s
            """, ("s", Guid.Parse(submissionId)))).Select(x => (Guid)x["v"]!).Order().ToArray();

    // ---------- 処方の訂正の下書き（prescriptions.md 15.8 の0。Issue540BillingTests と同じ本文） ----------

    protected sealed record RxDraft(string PrescriptionId, int VersionNumber, int AttemptNumber, int Revision);

    /// <summary>医師が処方の訂正の下書きを作る（確定しない）。今の確定版は変わらない。</summary>
    protected static async Task<RxDraft> StartRxCorrectionAsync(Ready543 r, Rx430 rx)
    {
        var started = await r.S.Physician.PostAsync($"/api/prescriptions/{rx.PrescriptionId}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["baseVersionId"] = rx.VersionId,
        });
        Assert.True(started.StatusCode == HttpStatusCode.Created, $"処方の訂正の作成が {(int)started.StatusCode}: {await started.Content.ReadAsStringAsync(Ct)}");
        var json = (await JsonOf(started))!;
        return new RxDraft(rx.PrescriptionId, (int)json["versionNumber"]!, (int?)json["attemptNumber"] ?? 1, (int)json["revision"]!);
    }

    protected static async Task DiscardRxCorrectionAsync(Ready543 r, RxDraft draft)
    {
        var discarded = await r.S.Physician.PostAsync($"/api/prescriptions/{draft.PrescriptionId}/discard", new JsonObject
        {
            ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["versionNumber"] = draft.VersionNumber, ["attemptNumber"] = draft.AttemptNumber,
            ["expectedRevision"] = draft.Revision,
        });
        Assert.True(discarded.StatusCode == HttpStatusCode.OK, $"処方の訂正の破棄が {(int)discarded.StatusCode}: {await discarded.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>
    /// 医師が処方1件（1行）を <paramref name="line"/> に訂正して確定し、新しい確定版を返す（処方の ID と行の数は変わらず、版と中身だけが変わる）。
    /// 本文は Issue540BillingTests の CorrectRxAsync と同じ。
    /// </summary>
    protected static async Task<Rx430> CorrectRxAsync(Ready543 r, Rx430 rx, JsonObject line)
    {
        var draft = await StartRxCorrectionAsync(r, rx);
        var saved = await r.S.Physician.SendAsync(HttpMethod.Put, $"/api/prescriptions/{rx.PrescriptionId}/draft", new JsonObject
        {
            ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["expectedRevision"] = draft.Revision, ["dispensing"] = "outside",
            ["correctionReason"] = "架空の理由：量の誤り", ["lines"] = new JsonArray(line),
        });
        Assert.True(saved.StatusCode == HttpStatusCode.OK, $"処方の訂正の保存が {(int)saved.StatusCode}: {await saved.Content.ReadAsStringAsync(Ct)}");
        var finalized = await r.S.Physician.PostAsync($"/api/prescriptions/{rx.PrescriptionId}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId,
            ["expectedRevision"] = (int)(await JsonOf(saved))!["revision"]!, ["acknowledgedNoteLines"] = new JsonArray(),
        });
        Assert.True(finalized.StatusCode == HttpStatusCode.OK, $"処方の訂正の確定が {(int)finalized.StatusCode}: {await finalized.Content.ReadAsStringAsync(Ct)}");
        var corrected = new Rx430(rx.PrescriptionId, (string)(await JsonOf(finalized))!["versionId"]!);
        Assert.NotEqual(rx.VersionId, corrected.VersionId);
        return corrected;
    }

    // ---------- 病名（diseases.md 6.2・15.5。Issue467Base と同じ本文。マスタを使わない未コード化の病名） ----------

    protected const string DiseaseName543 = "架空の未コード化病名甲";

    protected sealed record Disease543(string DiseaseId, string VersionId);

    /// <summary>
    /// この受付で、未コード化の病名を付けて確定する。記録の確定の後は付けられない（409 <c>encounter-examination-finished</c>）ので、
    /// <c>Ready543Async</c> の <c>beforeRecordFinalized</c> の中で呼ぶ。
    /// </summary>
    protected static async Task<Disease543> AddDiseaseAsync(Setup s, string patientId, string encounterId, string name = DiseaseName543)
    {
        var response = await s.Physician.PostAsync($"{Enc}/{encounterId}/diseases", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["disease"] = new JsonObject
            {
                ["name"] = new JsonObject { ["coded"] = false, ["text"] = name },
                ["modifiers"] = new JsonArray(),
                ["startedOn"] = "2025-04-01",
                ["suspected"] = false,
                ["primary"] = false,
                ["outcome"] = new JsonObject { ["kind"] = "none" },
            },
        });
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"病名を付けるのが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        var json = (await JsonOf(response))!;
        return new Disease543((string)json["diseaseId"]!, (string)json["versionId"]!);
    }

    /// <summary>医師が病名を取消す（記録の確定の後でもできる。取消した病名は送る内容に入らない）。</summary>
    protected static async Task CancelDiseaseAsync(Ready543 r, Disease543 disease)
    {
        var response = await r.S.Physician.PostAsync($"/api/diseases/{disease.DiseaseId}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["versionId"] = disease.VersionId,
            ["cause"] = "mixup", ["reason"] = "架空の理由：同じ読みの別の患者の受付に付けた",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"病名の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    // ---------- 送り直せる状態 ----------

    /// <summary>中途データを送り、レセコンが拒否した（符号 90）状態にして送信の ID を返す（同じ世代の送り直しを受ける状態）。</summary>
    protected async Task<string> RejectedMdAsync(Ready543 r)
    {
        Respond("SubmitMedicalDataAsync", "Rejected", "90");
        var state = await SendMdOkAsync(r.R);
        Assert.Equal("rejected", Status(state));
        return SubmissionIdOf(state);
    }

    protected static Task<HttpResponseMessage> ResendMdAsync(Ready543 r, string submissionId, Guid? key = null) =>
        ResendAsync(r.S.Clerk, submissionId, r.PatientId, r.EncounterId, key);
}
