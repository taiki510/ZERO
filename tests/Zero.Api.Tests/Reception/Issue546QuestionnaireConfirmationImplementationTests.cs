using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 問診の確かめの項目と履歴の版（QI-29 の一部。設計メモ 17.14・5.7）の実装者の確かめ。QI-29 は #902 の受入テストに入っていないので、
/// 受入テストはテスト担当が足す。ここでは (a) 確かめた版の番号と入力の職員、(b) 同じ職員が直して確かめ直したときの印の一部、
/// (c) 確かめた時点の標準の答え（今の版の値でない）、(d) 履歴の種類・確かめの列・版ごとの未入力・直した理由、(e) 移した直後の lastChangeKind を見る。
/// </summary>
[Trait("Issue", "546")]
public sealed class Issue546QuestionnaireConfirmationImplementationTests : Issue546QuestionnaireTestBase
{
    private static async Task<int> EntryWithReasonOkAsync(Browser b, string q, Person546 p, int expected, JsonObject answer, string reason)
    {
        var r = await b.PostAsync($"{QBase}/{q}/entries", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p.PatientId, ["encounterId"] = p.EncounterId, ["expectedChangeNumber"] = expected,
            ["answers"] = new JsonArray(answer), ["correctionReason"] = reason,
        });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (int)(await JsonOf(r))!["changeNumber"]!;
    }

    private static async Task<int> ConfirmOkAsync(Browser b, string q, Person546 p, int expected)
    {
        var r = await ConfirmAsync(b, q, p.PatientId, p.EncounterId, expected);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (int)(await JsonOf(r))!["changeNumber"]!;
    }

    private static JsonNode StandardAnswer(JsonNode confirmation, string kind) =>
        confirmation["confirmedStandardAnswers"]!.AsArray().Single(a => (string?)a!["standardKind"] == kind)!;

    [Fact]
    [Trait("Req", "REQ-102")]
    public async Task QI29_confirmation_fields_follow_the_confirmed_version_and_the_history_lists_display_kinds_and_confirmations_separately()
    {
        var w = await WorldAsync();
        var p = w.P1;
        var q = await CreateQOkAsync(w.Clerk, p);
        var (image, n) = await AttachOkAsync(w.Clerk, q, p, 1);
        (_, n) = await EntryOkAsync(w.Clerk, q, p, n, null, Answer(w.Item["allergies"], "yes", "架空の薬A"));

        // 看護師が版1を確かめる：版1・入力は医事職員・看護師は確かめの範囲で何も変えていない・確かめた時点の答え
        n = await ConfirmOkAsync(w.Nurse, q, p, n);
        var c = (await ReadOkAsync(w.Nurse, p)).Json["questionnaire"]!["confirmation"]!;
        Assert.Equal("confirmed", (string?)c["state"]);
        Assert.Equal(1, (int?)c["confirmedEntryVersionNumber"]);
        Assert.NotEqual(w.NurseStaff.StaffId.ToString(), (string?)c["confirmedEntryEnteredBy"]!["staffId"]);
        Assert.False((bool)c["confirmedByAlsoChanged"]!);
        Assert.Equal(["allergies", "current_medications"], c["confirmedStandardAnswers"]!.AsArray().Select(a => (string?)a!["standardKind"]));
        Assert.True((bool)StandardAnswer(c, "allergies")["answered"]!);
        Assert.Equal("yes", (string?)StandardAnswer(c, "allergies")["presence"]);
        Assert.False((bool)StandardAnswer(c, "current_medications")["answered"]!);
        Assert.Null(StandardAnswer(c, "current_medications")["presence"]);

        // 看護師が直して（アレルギー「なし」・理由つき）、確かめ直す前：確かめた時点の値（あり）のまま
        n = await EntryWithReasonOkAsync(w.Nurse, q, p, n, Answer(w.Item["allergies"], "no"), "架空の書き写しの誤り");
        c = (await ReadOkAsync(w.Nurse, p)).Json["questionnaire"]!["confirmation"]!;
        Assert.Equal("changed-after-confirmation", (string?)c["state"]);
        Assert.Equal("yes", (string?)StandardAnswer(c, "allergies")["presence"]);

        // 看護師が確かめ直す：版2・入力は看護師・同じ職員が範囲の中で直した
        n = await ConfirmOkAsync(w.Nurse, q, p, n);
        c = (await ReadOkAsync(w.Nurse, p)).Json["questionnaire"]!["confirmation"]!;
        Assert.Equal(2, (int?)c["confirmedEntryVersionNumber"]);
        Assert.Equal(w.NurseStaff.StaffId.ToString(), (string?)c["confirmedEntryEnteredBy"]!["staffId"]);
        Assert.True((bool)c["confirmedByAlsoChanged"]!);
        Assert.Equal("no", (string?)StandardAnswer(c, "allergies")["presence"]);

        // 履歴：確かめは changes に混ざらず confirmations に番号つきで出る。版ごとの未入力はその版の答えから。直した理由は版2だけ
        var history = await HistoryAsync(w.Nurse, q, p.PatientId, p.EncounterId);
        Assert.Equal(HttpStatusCode.OK, history.StatusCode);
        var h = (await JsonOf(history))!;
        var kinds = h["changes"]!.AsArray().Select(x => (string?)x!["kind"]).ToList();
        Assert.DoesNotContain("confirmed", kinds);
        Assert.Equal(["image_attached", "entry_saved", "entry_saved"], kinds.Skip(1));
        Assert.Equal(h["changes"]!.AsArray().Count, h["changes"]!.AsArray().Select(x => (int)x!["changeNumber"]!).Distinct().Count());
        Assert.Equal([3, 4], h["confirmations"]!.AsArray().Select(x => (int)x!["confirmedThroughChangeNumber"]!));
        var entries = h["entries"]!.AsArray();
        Assert.DoesNotContain("allergies", entries[0]!["unansweredStandardKinds"]!.AsArray().Select(x => (string?)x));
        Assert.Null((string?)entries[0]!["correctionReason"]);
        Assert.Equal("架空の書き写しの誤り", (string?)entries[1]!["correctionReason"]);

        // (e) 別の患者のものとして取り除いた画像を P2 の問診へ移した直後：lastChangeKind と履歴の種類が image_transferred
        await RemoveOkAsync(w.Nurse, q, image, p, n, "wrong_patient");
        var q2 = await CreateQOkAsync(w.Clerk, w.P2);
        var moved = await TransferAsync(w.Clerk, q2, w.P2.PatientId, w.P2.EncounterId, 1, image);
        Assert.Equal(HttpStatusCode.Created, moved.StatusCode);
        Assert.Equal("image_transferred", (string?)(await ReadOkAsync(w.Clerk, w.P2)).Json["questionnaire"]!["lastChangeKind"]);
        var h2 = (await JsonOf(await HistoryAsync(w.Clerk, q2, w.P2.PatientId, w.P2.EncounterId)))!;
        Assert.Equal("image_transferred", (string?)h2["changes"]!.AsArray()[^1]!["kind"]);
    }
}
