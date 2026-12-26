using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 記録の保存・確定が、本文で名指しした下書き（versionNumber・attemptNumber・expectedRevision）にだけ届くこと（#1183、HZ-104。REQ-320・321）。
/// 決めた形は <see cref="Issue1183TestBase"/>。医師の記録・追記・栄養指導の記録のどれでも同じ。実装前の受入試験（実装の PR で Pending を外す）。
/// </summary>
public sealed class Issue1183DraftNumbersAcceptanceTests : Issue1183TestBase
{
    private const string TextOfA = "タブAの窓に出ている文";
    private const string TextOfB = "タブBの訂正の書きかけ";

    [Theory]
    [Trait("Req", "REQ-320-5")]
    [Trait("Req", "REQ-321-1")]
    [Trait("Hazard", "HZ-104")]
    [InlineData(Soap, "save")]
    [InlineData(Soap, "finalize")]
    [InlineData(Addendum, "save")]
    [InlineData(Addendum, "finalize")]
    [InlineData(Nutrition, "save")]
    [InlineData(Nutrition, "finalize")]
    public async Task DN1_a_window_left_open_on_version_1_cannot_save_or_finalize_the_correction_with_the_same_revision(string kind, string operation)
    {
        var doc = await SetUpDocAsync(kind);
        var seenByA = await WriteAsync(doc, await SeeAsync(doc), TextOfA);
        var v1 = await FinalizeAnyAsync(doc, seenByA); // タブB が確定し、訂正を書きかける
        var onB = await WriteAsync(doc, await CorrectAsync(doc, v1), TextOfB);
        Assert.Equal((1, 2, seenByA.Revision), (seenByA.VersionNumber, onB.VersionNumber, onB.Revision));

        await AssertRefusedAsync(doc, "draft-already-finalized", () => SendAsync(operation, doc, seenByA, "タブAが書き足した文"));

        await AssertOnlyTheSeenTextIsFinalizedAsync(doc, onB);
    }

    [Theory]
    [Trait("Req", "REQ-321-1")]
    [Trait("Hazard", "HZ-104")]
    [InlineData(Soap, "save")]
    [InlineData(Soap, "finalize")]
    [InlineData(Addendum, "save")]
    [InlineData(Addendum, "finalize")]
    [InlineData(Nutrition, "save")]
    [InlineData(Nutrition, "finalize")]
    public async Task DN2_a_window_left_open_on_a_discarded_attempt_cannot_save_or_finalize_the_next_attempt_with_the_same_revision(string kind, string operation)
    {
        var doc = await SetUpDocAsync(kind);
        var v1 = await FinalizeAnyAsync(doc, await WriteAsync(doc, await SeeAsync(doc), "第1版の文"));
        var seenByA = await WriteAsync(doc, await CorrectAsync(doc, v1), TextOfA, "架空の理由：タブA");
        await ThrowAwayAsync(doc, seenByA); // タブB が訂正をやめ、もう一度訂正を書きかける
        var onB = await WriteAsync(doc, await CorrectAsync(doc, v1), TextOfB);
        Assert.Equal((2, 1), (seenByA.VersionNumber, seenByA.AttemptNumber));
        Assert.Equal((2, 2, seenByA.Revision), (onB.VersionNumber, onB.AttemptNumber, onB.Revision));

        await AssertRefusedAsync(doc, "draft-discarded", () => SendAsync(operation, doc, seenByA, "タブAが書き足した文"));

        await AssertOnlyTheSeenTextIsFinalizedAsync(doc, onB);
    }

    [Theory]
    [Trait("Req", "REQ-321-1")]
    [Trait("Req", "REQ-321-6")]
    [Trait("Hazard", "HZ-104")]
    [InlineData(Soap, "save")]
    [InlineData(Soap, "finalize")]
    [InlineData(Addendum, "save")]
    [InlineData(Addendum, "finalize")]
    [InlineData(Nutrition, "save")]
    [InlineData(Nutrition, "finalize")]
    public async Task DN3_a_window_left_open_on_version_2_cannot_save_or_finalize_the_draft_of_version_3_and_version_2_does_not_change(string kind, string operation)
    {
        var doc = await SetUpDocAsync(kind);
        var v1 = await FinalizeAnyAsync(doc, await WriteAsync(doc, await SeeAsync(doc), "第1版の文"));
        var seenByA = await WriteAsync(doc, await CorrectAsync(doc, v1), TextOfA, "架空の理由：タブA");
        var v2 = await FinalizeAnyAsync(doc, seenByA);
        var onB = await WriteAsync(doc, await CorrectAsync(doc, v2), TextOfB);
        Assert.Equal((2, 3, seenByA.Revision), (seenByA.VersionNumber, onB.VersionNumber, onB.Revision));
        var rowOfV2 = await VersionRowAsync(v2);

        await AssertRefusedAsync(doc, "draft-already-finalized", () => SendAsync(operation, doc, seenByA, "タブAが書き足した文"));

        await AssertOnlyTheSeenTextIsFinalizedAsync(doc, onB);
        Assert.Equal(rowOfV2, await VersionRowAsync(v2));
    }

    [Theory]
    [Trait("Req", "REQ-320-5")]
    [Trait("Hazard", "HZ-104")]
    [InlineData(Soap)]
    [InlineData(Addendum)]
    [InlineData(Nutrition)]
    public async Task DN4_numbers_of_a_draft_that_does_not_exist_are_409_draft_not_found_and_an_older_revision_is_still_draft_revision_conflict(string kind)
    {
        var doc = await SetUpDocAsync(kind);
        var first = await SeeAsync(doc);
        var draft = await WriteAsync(doc, first, TextOfA);
        foreach (var operation in new[] { "save", "finalize" })
        {
            await AssertRefusedAsync(doc, "draft-not-found", () => SendAsync(operation, doc, draft with { VersionNumber = 2 }, "x"));
            await AssertRefusedAsync(doc, "draft-not-found", () => SendAsync(operation, doc, draft with { AttemptNumber = 2 }, "x"));
            var old = await AssertRefusedAsync(doc, "draft-revision-conflict", () => SendAsync(operation, doc, first, "x")); // 同じ下書きが別のタブで保存されただけ
            Assert.Equal(draft.Revision, (int)old["currentRevision"]!);
        }

        await AssertOnlyTheSeenTextIsFinalizedAsync(doc, draft);
    }

    [Theory]
    [Trait("Req", "REQ-320-5")]
    [Trait("Hazard", "HZ-104")]
    [InlineData(Soap)]
    [InlineData(Addendum)]
    [InlineData(Nutrition)]
    public async Task DN5_missing_or_malformed_numbers_are_400_on_save_and_finalize_and_write_nothing(string kind)
    {
        var doc = await SetUpDocAsync(kind);
        var draft = await WriteAsync(doc, await SeeAsync(doc), TextOfA); // 正しい番号は受け付ける
        var before = await StateAsync(doc.S);

        foreach (var name in new[] { "versionNumber", "attemptNumber" })
        {
            string[] bads = ["（なし）", "null", "0", "-1", "1.5", "\"1\"", "2147483648"];
            // 試みの番号の列は smallint：上限を超える値を桁落ちさせると、65537 が試み1に化けて通る（#1208 のセキュリティ R1）
            if (name == "attemptNumber") bads = [.. bads, "32768", "65537"];
            foreach (var bad in bads)
            {
                var save = await SaveBodyOfAsync(doc, draft, "x", null);
                var finalize = FinalizeBodyOf(doc, draft);
                foreach (var body in new[] { save, finalize })
                {
                    body.Remove(name);
                    if (bad != "（なし）") body[name] = JsonNode.Parse(bad);
                }

                foreach (var (operation, response) in new[] { ("保存", await PutDraftAsync(doc, save)), ("確定", await PostFinalizeAsync(doc, finalize)) })
                {
                    var text = await response.Content.ReadAsStringAsync(Ct);
                    Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{operation}の {name} = {bad} が {(int)response.StatusCode}: {text}");
                    Assert.NotNull(JsonNode.Parse(text)!["errors"]?[name]); // ほかの項目の誤りの 400 ではない
                }
            }
        }

        Assert.Equal(before, await StateAsync(doc.S));
    }

    [Theory]
    [Trait("Req", "REQ-320-5")]
    [Trait("Hazard", "HZ-104")]
    [InlineData(Soap)]
    [InlineData(Addendum)]
    [InlineData(Nutrition)]
    public async Task DN6_resending_the_same_finalize_after_a_correction_was_started_returns_the_first_version_and_never_finalizes_the_correction(string kind)
    {
        // 確定の応答だけが届かず（途中で止まった）、その間に別のタブで訂正が始まっていた。画面は同じ requestId・同じ本文で確かめ直す
        var doc = await SetUpDocAsync(kind);
        var draft = await WriteAsync(doc, await SeeAsync(doc), TextOfA);
        var requestId = Guid.NewGuid();
        var v1 = (string)(await OkAsync(await PostFinalizeAsync(doc, FinalizeBodyOf(doc, draft, requestId))))["versionId"]!;
        var onB = await WriteAsync(doc, await CorrectAsync(doc, v1), TextOfB);
        Assert.Equal(draft.Revision, onB.Revision);
        var before = await StateAsync(doc.S);

        var again = await OkAsync(await PostFinalizeAsync(doc, FinalizeBodyOf(doc, draft, requestId)));
        Assert.Equal((v1, 1), ((string)again["versionId"]!, (int)again["versionNumber"]!));
        Assert.Equal(before, await StateAsync(doc.S));

        // 同じ requestId で訂正の下書きを名指ししても、1回目の結果を「訂正が確定した」と返さない
        await AssertRefusedAsync(doc, "request-id-reused", () => PostFinalizeAsync(doc, FinalizeBodyOf(doc, onB, requestId)));
        await AssertOnlyTheSeenTextIsFinalizedAsync(doc, onB);
    }

    [Theory]
    [Trait("Req", "REQ-320-1")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-104")]
    [InlineData(Soap)]
    [InlineData(Addendum)]
    [InlineData(Nutrition)]
    public async Task DN7_right_numbers_do_not_open_the_draft_to_another_patient_another_author_another_role_or_another_facility(string kind)
    {
        var doc = await SetUpDocAsync(kind);
        var draft = await WriteAsync(doc, await SeeAsync(doc), TextOfA);
        var other = await NewDocAsync(kind, doc.S, doc.Author, person: 2); // 同じ読みの別の患者の、同じ番号の下書き
        var colleague = kind == Nutrition ? await DietitianAsync(doc.S.Tenant, 61) : (await SecondPhysicianAsync(doc.S)).Browser;
        var facility = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var outsider = await AuthorOfAsync(kind, facility);
        var before = await StateAsync(doc.S);

        foreach (var operation in new[] { "save", "finalize" })
        {
            async Task<HttpResponseMessage> AsAsync(Browser by, string patientId, string encounterId, int? attemptNumber = null)
            {
                var body = operation == "save" ? await SaveBodyOfAsync(doc, draft, "x", null) : FinalizeBodyOf(doc, draft);
                (body["patientId"], body["encounterId"]) = (patientId, encounterId);
                if (attemptNumber is not null) body["attemptNumber"] = attemptNumber;
                return operation == "save" ? await PutDraftAsync(doc, body, by) : await PostFinalizeAsync(doc, body, by);
            }

            await AssertProblemAsync(await AsAsync(doc.Author, other.PatientId, other.EncounterId), HttpStatusCode.Conflict, "record-context-mismatch");
            await AssertProblemAsync(await AsAsync(doc.Author, other.PatientId, doc.EncounterId), HttpStatusCode.Conflict, "record-context-mismatch");
            await AssertProblemAsync(await AsAsync(doc.Author, doc.PatientId, other.EncounterId), HttpStatusCode.Conflict, "record-context-mismatch");
            await AssertProblemAsync(await AsAsync(colleague, doc.PatientId, doc.EncounterId), HttpStatusCode.Forbidden, "not-draft-author");
            // ない番号を名指ししても同じ 403（409 draft-not-found だと、別の職員に下書きの有無が分かる。#1208 のセキュリティ R2）
            await AssertProblemAsync(await AsAsync(colleague, doc.PatientId, doc.EncounterId, attemptNumber: 9), HttpStatusCode.Forbidden, "not-draft-author");
            Assert.Equal(HttpStatusCode.Forbidden, (await AsAsync(doc.S.Clerk, doc.PatientId, doc.EncounterId)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await AsAsync(outsider, doc.PatientId, doc.EncounterId)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await AsAsync(NewBrowser(), doc.PatientId, doc.EncounterId)).StatusCode);
        }

        Assert.Equal(before, await StateAsync(doc.S));
        await AssertOnlyTheSeenTextIsFinalizedAsync(doc, draft);
    }

    [Theory]
    [Trait("Req", "REQ-320-5")]
    [Trait("Hazard", "HZ-104")]
    [InlineData(Soap)]
    [InlineData(Addendum)]
    [InlineData(Nutrition)]
    public async Task DN8_finalizing_the_same_draft_from_two_tabs_makes_one_version_and_the_second_is_409_draft_already_finalized(string kind)
    {
        var doc = await SetUpDocAsync(kind);
        var draft = await WriteAsync(doc, await SeeAsync(doc), TextOfA);
        await FinalizeAnyAsync(doc, draft);

        await AssertRefusedAsync(doc, "draft-already-finalized", () => PostFinalizeAsync(doc, FinalizeBodyOf(doc, draft)));
        Assert.Equal(1, await VersionCountAsync(doc));
    }

    // ---------- 確かめ ----------

    /// <summary>409 で断られ、記録の表・受付の状態・保存と確定の監査が何も変わらず、応答に下書きの中身（文・理由）が出ない。</summary>
    private async Task<JsonNode> AssertRefusedAsync(Doc doc, string code, Func<Task<HttpResponseMessage>> send)
    {
        var before = await StateAsync(doc.S);
        var response = await send();
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal(before, await StateAsync(doc.S)); // 先に中身を照らす（断られたのに書かれていた、を見つける）
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"期待 409 {code}、実際 {(int)response.StatusCode}: {body}");
        var json = JsonNode.Parse(body)!;
        Assert.Equal(Problem(code), (string?)json["type"]);
        foreach (var secret in new[] { TextOfA, TextOfB, ReasonOfB }) Assert.DoesNotContain(secret, body, StringComparison.Ordinal);
        return json;
    }

    /// <summary>生きている下書きは見ていたときのままで、見ている番号でなら確定でき、確定するのはその文と理由。</summary>
    private async Task AssertOnlyTheSeenTextIsFinalizedAsync(Doc doc, Seen seen)
    {
        Assert.Equal(seen, await SeeAsync(doc));
        var version = await FinalizeAnyAsync(doc, seen);
        Assert.Equal(seen.Text, await TextOfVersionAsync(version));
        Assert.Equal(seen.Reason, (string?)await ScalarAdminAsync("SELECT correction_reason FROM records.record_version WHERE id = @v", ("v", Guid.Parse(version))));
        Assert.Null(await SeeOrNullAsync(doc));
    }
}
