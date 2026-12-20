using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 問診の確かめの項目と履歴の版（#546 の QI-29。設計メモ docs/specs/questionnaire-intake.md 12.1 の QI-29、5.7、7.2、17.14）の受入試験。
/// QI-29 は PR #904 で足した条件で、#902 の受入テストに入っていなかったので、実装の PR #933 の上でテスト担当が実装者とは独立に書いた
/// （実装者の試験 Issue546QuestionnaireConfirmationImplementationTests とは別。中身はそちらを写していない）。
/// (a)〜(g) の項目ごとに試験を置き、(b) の場面は1つの医療機関の中で、患者・受付を場面ごとに分けて作る。
/// 職員：医事職員（Setup の Clerk）・医師（Setup の Physician）・看護師 A（World の Nurse）・看護師 B（この試験で足す）。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "546")]
public sealed class Issue546QuestionnaireConfirmationTests : Issue546QuestionnaireTestBase
{
    private const string ClerkName = "架空 事務一";
    private const string PhysicianName = "架空 医師一";
    private const string NurseName = "架空 看護一";
    private const string NurseBName = "架空 看護二";

    private int _nextPerson = 4; // World の P1〜P3 の後

    /// <summary>新しい患者と今日の受付（場面ごとに分ける）。</summary>
    private async Task<Person546> NewPersonAsync(World w)
    {
        var patient = await RegisterOkAsync(w.Clerk, Person(_nextPerson++));
        return new Person546(patient.Id, await CreateOkAsync(w.Clerk, CreateBody(patient.Id, w.S)));
    }

    private static async Task ConfirmOkAsync(Browser b, string q, Person546 p, int expected)
    {
        var r = await ConfirmAsync(b, q, p.PatientId, p.EncounterId, expected);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
    }

    private static async Task<int> TransferOkAsync(Browser b, string q, Person546 p, int expected, string sourceImageId)
    {
        var r = await TransferAsync(b, q, p.PatientId, p.EncounterId, expected, sourceImageId);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (int)(await JsonOf(r))!["changeNumber"]!;
    }

    private static async Task<JsonNode> QuestionnaireAsync(Browser b, Person546 p) => (await ReadOkAsync(b, p)).Json["questionnaire"]!;

    private static async Task<JsonNode> ConfirmationAsync(Browser b, Person546 p) => (await QuestionnaireAsync(b, p))["confirmation"]!;

    private static async Task<JsonNode> HistoryOkAsync(Browser b, string q, Person546 p)
    {
        var r = await HistoryAsync(b, q, p.PatientId, p.EncounterId);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await JsonOf(r))!;
    }

    private static JsonNode Standard(JsonNode confirmation, string kind) =>
        confirmation["confirmedStandardAnswers"]!.AsArray().Single(a => (string?)a!["standardKind"] == kind)!;

    private static void AssertStaff(JsonNode? node, Guid staffId, string displayName, string what)
    {
        Assert.True(node is JsonObject, $"{what} が {{staffId, displayName}} の形でない");
        Assert.Equal(["displayName", "staffId"], node!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal(staffId.ToString(), (string?)node["staffId"]);
        Assert.Equal(displayName, (string?)node["displayName"]);
    }

    private static string[] Kinds(JsonNode? array) => [.. array!.AsArray().Select(x => (string)x!).Order(StringComparer.Ordinal)];

    /// <summary>別の患者のものとして取り除いた画像を count 枚持つ、移す元の問診（P1 の受付）。画像の ID を返す。</summary>
    private static async Task<string[]> MisfiledImagesAsync(World w, int count)
    {
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var n = 1;
        var images = new List<string>();
        for (var i = 0; i < count; i++)
        {
            string image;
            (image, n) = await AttachOkAsync(w.Clerk, q, w.P1, n, Issue546ImageSamples.Jpeg(new() { Width = 20 + i, Height = 9 }));
            images.Add(image);
        }

        foreach (var image in images) n = await RemoveOkAsync(w.Clerk, q, image, w.P1, n, "wrong_patient");
        return [.. images];
    }

    /// <summary>
    /// (b) の土台：医事職員が問診を作り、画像2枚を添付し、版1（主訴）を保存し、看護師 A が確かめた（前の確かめ。番号 4）。
    /// </summary>
    private async Task<(Person546 P, string Q, string Image2, int N)> ConfirmedByAAsync(World w)
    {
        var p = await NewPersonAsync(w);
        var q = await CreateQOkAsync(w.Clerk, p);
        var (_, n) = await AttachOkAsync(w.Clerk, q, p, 1);
        (var image2, n) = await AttachOkAsync(w.Clerk, q, p, n, Issue546ImageSamples.Png());
        (_, n) = await EntryOkAsync(w.Clerk, q, p, n, null, Answer(w.Item["chief_complaint"], text: "架空の主訴"));
        Assert.Equal(4, n);
        await ConfirmOkAsync(w.Nurse, q, p, n);
        return (p, q, image2, n);
    }

    // ======================= (a) confirmedEntryVersionNumber・confirmedEntryEnteredBy =======================

    [Fact]
    [Trait("Req", "REQ-102-4")]
    public async Task QI29_a_the_confirmed_entry_version_is_the_one_at_the_confirmation_not_the_latest_and_null_for_an_image_only_confirmation()
    {
        var w = await WorldAsync();

        // 版1を保存（看護師）→ 画像を添付 → 医師が確かめ → 版2を保存（医事職員）：確かめた版は1、その版の入力は看護師
        var p = await NewPersonAsync(w);
        var q = await CreateQOkAsync(w.Clerk, p);
        var (_, n) = await EntryOkAsync(w.Nurse, q, p, 1, "架空の自由記述", Answer(w.Item["allergies"], "yes", "架空の薬A"));
        (_, n) = await AttachOkAsync(w.Clerk, q, p, n);
        await ConfirmOkAsync(w.Physician, q, p, n);
        (var version2, _) = await CorrectOkAsync(w.Clerk, q, p, n, "架空の自由記述（直し）", Answer(w.Item["allergies"], "no"));
        Assert.Equal(2, version2);
        var c = await ConfirmationAsync(w.Clerk, p);
        Assert.Equal("changed-after-confirmation", (string?)c["state"]);
        Assert.Equal(1, (int?)c["confirmedEntryVersionNumber"]);
        AssertStaff(c["confirmedEntryEnteredBy"], w.NurseStaff.StaffId, NurseName, "confirmedEntryEnteredBy");

        // 版のない（画像だけの）問診の確かめ：null
        var p2 = await NewPersonAsync(w);
        var q2 = await CreateQOkAsync(w.Clerk, p2);
        (_, n) = await AttachOkAsync(w.Clerk, q2, p2, 1);
        await ConfirmOkAsync(w.Nurse, q2, p2, n);
        var c2 = await ConfirmationAsync(w.Clerk, p2);
        Assert.Equal("confirmed", (string?)c2["state"]);
        Assert.Null(c2["confirmedEntryVersionNumber"]);
        Assert.Null(c2["confirmedEntryEnteredBy"]);
    }

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI29_a_after_relinking_the_version_saved_under_the_previous_link_is_the_confirmed_entry_version()
    {
        // 前の結び付けの間に看護師が版1を保存 → 取消 → 別の患者の受付へ結び付け直し → 版を足さずに医師が確かめる
        var w = await WorldAsync();
        var from = await NewPersonAsync(w);
        var to = await NewPersonAsync(w);
        var q = await CreateQOkAsync(w.Clerk, from);
        var (_, n) = await EntryOkAsync(w.Nurse, q, from, 1, null, Answer(w.Item["allergies"], "yes", "架空の薬A"));
        n = await UnlinkOkAsync(w.Clerk, q, from, n);
        n = await RelinkOkAsync(w.Clerk, to, q, n);
        await ConfirmOkAsync(w.Physician, q, to, n);

        var c = await ConfirmationAsync(w.Clerk, to);
        Assert.Equal("confirmed", (string?)c["state"]);
        Assert.Equal(1, (int?)c["confirmedEntryVersionNumber"]);
        AssertStaff(c["confirmedEntryEnteredBy"], w.NurseStaff.StaffId, NurseName, "confirmedEntryEnteredBy");
        Assert.Equal("yes", (string?)Standard(c, "allergies")["presence"]);
    }

    // ======================= (b) confirmedByAlsoChanged =======================

    [Fact]
    [Trait("Req", "REQ-102-4")]
    public async Task QI29_b_also_changed_is_true_when_the_confirming_nurse_herself_corrected_removed_or_transferred_in_the_range()
    {
        var w = await WorldAsync();
        var misfiled = await MisfiledImagesAsync(w, 1);

        // A が書き写しを直して確かめ直す
        var (p, q, _, n) = await ConfirmedByAAsync(w);
        (_, n) = await CorrectOkAsync(w.Nurse, q, p, n, null, Answer(w.Item["chief_complaint"], text: "架空の主訴（直し）"));
        await ConfirmOkAsync(w.Nurse, q, p, n);
        Assert.True((bool?)(await ConfirmationAsync(w.Clerk, p))["confirmedByAlsoChanged"], "A が直して確かめ直したのに false");

        // A が画像を取り除いて確かめ直す
        (p, q, var image2, n) = await ConfirmedByAAsync(w);
        n = await RemoveOkAsync(w.Nurse, q, image2, p, n, "unreadable");
        await ConfirmOkAsync(w.Nurse, q, p, n);
        Assert.True((bool?)(await ConfirmationAsync(w.Clerk, p))["confirmedByAlsoChanged"], "A が取り除いて確かめ直したのに false");

        // A が別の患者のものとして取り除いた画像を移して確かめ直す
        (p, q, _, n) = await ConfirmedByAAsync(w);
        n = await TransferOkAsync(w.Nurse, q, p, n, misfiled[0]);
        await ConfirmOkAsync(w.Nurse, q, p, n);
        Assert.True((bool?)(await ConfirmationAsync(w.Clerk, p))["confirmedByAlsoChanged"], "A が画像を移して確かめ直したのに false");
    }

    [Fact]
    [Trait("Req", "REQ-102-4")]
    public async Task QI29_b_also_changed_is_false_when_another_staff_made_the_changes_or_the_nurse_only_attached_a_file()
    {
        var w = await WorldAsync();
        var (nurseB, _) = await LoginStaffAsync(w.Tenant, "test-user-22", NurseBName, Role.Nurse);
        var misfiled = await MisfiledImagesAsync(w, 1);

        // B が直して、A が確かめ直す
        var (p, q, _, n) = await ConfirmedByAAsync(w);
        (_, n) = await CorrectOkAsync(nurseB, q, p, n, null, Answer(w.Item["chief_complaint"], text: "架空の主訴（直し）"));
        await ConfirmOkAsync(w.Nurse, q, p, n);
        Assert.False((bool?)(await ConfirmationAsync(w.Clerk, p))["confirmedByAlsoChanged"] ?? true, "B の直しを A の変更に数えた");

        // B が取り除いて、A が確かめ直す
        (p, q, var image2, n) = await ConfirmedByAAsync(w);
        n = await RemoveOkAsync(nurseB, q, image2, p, n, "unreadable");
        await ConfirmOkAsync(w.Nurse, q, p, n);
        Assert.False((bool?)(await ConfirmationAsync(w.Clerk, p))["confirmedByAlsoChanged"] ?? true, "B の取り除きを A の変更に数えた");

        // B が移して、A が確かめ直す
        (p, q, _, n) = await ConfirmedByAAsync(w);
        n = await TransferOkAsync(nurseB, q, p, n, misfiled[0]);
        await ConfirmOkAsync(w.Nurse, q, p, n);
        Assert.False((bool?)(await ConfirmationAsync(w.Clerk, p))["confirmedByAlsoChanged"] ?? true, "B の移しを A の変更に数えた");

        // A がファイルから画像を添付しただけで確かめ直す（添付は数えない）
        (p, q, _, n) = await ConfirmedByAAsync(w);
        (_, n) = await AttachOkAsync(w.Nurse, q, p, n, Issue546ImageSamples.Jpeg(new() { Width = 12, Height = 7 }));
        await ConfirmOkAsync(w.Nurse, q, p, n);
        var c = await ConfirmationAsync(w.Clerk, p);
        Assert.Equal("confirmed", (string?)c["state"]);
        Assert.False((bool?)c["confirmedByAlsoChanged"] ?? true, "ファイルからの添付を数えた");
    }

    [Fact]
    [Trait("Req", "REQ-102-4")]
    public async Task QI29_b_the_range_starts_after_the_previous_confirmation_or_the_current_link_and_same_number_confirmations_do_not_empty_it()
    {
        var w = await WorldAsync();
        var (nurseB, nurseBStaff) = await LoginStaffAsync(w.Tenant, "test-user-22", NurseBName, Role.Nurse);

        // A の変更が前の確かめより前だけ：A が書き写して確かめ、医事職員が添付し、A が確かめ直す → false
        var p = await NewPersonAsync(w);
        var q = await CreateQOkAsync(w.Clerk, p);
        var (_, n) = await EntryOkAsync(w.Nurse, q, p, 1, null, Answer(w.Item["chief_complaint"], text: "架空の主訴"));
        await ConfirmOkAsync(w.Nurse, q, p, n);
        (_, n) = await AttachOkAsync(w.Clerk, q, p, n);
        await ConfirmOkAsync(w.Nurse, q, p, n);
        Assert.False((bool?)(await ConfirmationAsync(w.Clerk, p))["confirmedByAlsoChanged"] ?? true, "前の確かめより前の A の書き写しを数えた");

        // 前の確かめがなく、結び付けた後に A が書き写して A が確かめる → true
        p = await NewPersonAsync(w);
        q = await CreateQOkAsync(w.Clerk, p);
        (_, n) = await EntryOkAsync(w.Nurse, q, p, 1, null, Answer(w.Item["chief_complaint"], text: "架空の主訴"));
        await ConfirmOkAsync(w.Nurse, q, p, n);
        Assert.True((bool?)(await ConfirmationAsync(w.Clerk, p))["confirmedByAlsoChanged"], "前の確かめがないとき、結び付けの後の A の書き写しを数えていない");

        // 結び付け直した問診：前の結び付けの間に A が書き写していても数えない
        var from = await NewPersonAsync(w);
        var to = await NewPersonAsync(w);
        q = await CreateQOkAsync(w.Clerk, from);
        (_, n) = await EntryOkAsync(w.Nurse, q, from, 1, null, Answer(w.Item["chief_complaint"], text: "架空の主訴"));
        n = await UnlinkOkAsync(w.Clerk, q, from, n);
        n = await RelinkOkAsync(w.Clerk, to, q, n);
        await ConfirmOkAsync(w.Nurse, q, to, n);
        var c = await ConfirmationAsync(w.Clerk, to);
        AssertStaff(c["confirmedBy"], w.NurseStaff.StaffId, NurseName, "confirmedBy");
        Assert.False((bool?)c["confirmedByAlsoChanged"] ?? true, "前の結び付けの間の A の書き写しを数えた");

        // 同じ番号の確かめ：B が取り除き、同じ番号を A が先・B が後に確かめる → 今の確かめは B、前の確かめは A の最初の確かめ（番号 4）で、B の取り除きが範囲に入る
        (p, q, var image2, n) = await ConfirmedByAAsync(w);
        n = await RemoveOkAsync(nurseB, q, image2, p, n, "duplicate");
        await ConfirmOkAsync(w.Nurse, q, p, n);
        c = await ConfirmationAsync(w.Clerk, p);
        AssertStaff(c["confirmedBy"], w.NurseStaff.StaffId, NurseName, "A が確かめた後の confirmedBy");
        Assert.False((bool?)c["confirmedByAlsoChanged"] ?? true, "A は範囲で何も変えていないのに true");
        await ConfirmOkAsync(nurseB, q, p, n);
        c = await ConfirmationAsync(w.Clerk, p);
        AssertStaff(c["confirmedBy"], nurseBStaff.StaffId, NurseBName, "同じ番号を後に確かめた B が今の確かめになっていない。confirmedBy");
        Assert.Equal(n, (int?)c["confirmedThroughChangeNumber"]);
        Assert.True((bool?)c["confirmedByAlsoChanged"], "同じ番号の A の確かめを前の確かめにして、範囲が空になった");
    }

    // ======================= (c) confirmedStandardAnswers =======================

    [Fact]
    [Trait("Req", "REQ-102-4")]
    [Trait("Hazard", "HZ-401")]
    public async Task QI29_c_confirmed_standard_answers_are_the_two_kinds_from_the_confirmed_version_and_unanswered_is_not_no()
    {
        var w = await WorldAsync();

        // 確かめた版：アレルギー「あり」・服用中の薬は答えの行なし。今の版：アレルギー「なし」・服用中の薬「あり」
        var p = await NewPersonAsync(w);
        var q = await CreateQOkAsync(w.Clerk, p);
        var (_, n) = await EntryOkAsync(w.Clerk, q, p, 1, null, Answer(w.Item["allergies"], "yes", "架空の薬A"));
        await ConfirmOkAsync(w.Nurse, q, p, n);
        (_, n) = await CorrectOkAsync(w.Clerk, q, p, n, null, Answer(w.Item["allergies"], "no"), Answer(w.Item["current_medications"], "yes", "架空の薬B"));
        var (read, _) = await ReadOkAsync(w.Physician, p);
        var c = read["questionnaire"]!["confirmation"]!;
        Assert.Equal(["allergies", "current_medications"], c["confirmedStandardAnswers"]!.AsArray().Select(a => (string?)a!["standardKind"]));
        var allergies = Standard(c, "allergies");
        Assert.True((bool?)allergies["answered"]);
        Assert.Equal("yes", (string?)allergies["presence"]); // 今の版の "no" でない
        Assert.Equal("架空の薬A", (string?)allergies["text"]);
        var medications = Standard(c, "current_medications");
        Assert.False((bool?)medications["answered"] ?? true);
        Assert.Null(medications["presence"]); // 「なし」でない（今の版の "yes" でもない）
        Assert.Null(medications["text"]);

        // 自動の読み直しの口の応答も同じ値（openToken つき）
        var refresh = await w.Physician.SendWithHeaderAsync(HttpMethod.Get, $"{Enc}/{p.EncounterId}/questionnaire/refresh?patientId={p.PatientId}", null,
            "X-Zero-Open-Token", (string)read["openToken"]!);
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        var refreshed = (await JsonOf(refresh))!["questionnaire"]!["confirmation"]!;
        Assert.True(JsonNode.DeepEquals(c, refreshed), "自動の読み直しの confirmation が人の口の応答と違う");

        // 確かめた版にアレルギーの答えの行がない（主訴だけ）：answered false・presence null
        var p2 = await NewPersonAsync(w);
        var q2 = await CreateQOkAsync(w.Clerk, p2);
        (_, n) = await EntryOkAsync(w.Clerk, q2, p2, 1, null, Answer(w.Item["chief_complaint"], text: "架空の主訴"));
        await ConfirmOkAsync(w.Nurse, q2, p2, n);
        var c2 = await ConfirmationAsync(w.Clerk, p2);
        Assert.Equal(["allergies", "current_medications"], c2["confirmedStandardAnswers"]!.AsArray().Select(a => (string?)a!["standardKind"]));
        Assert.False((bool?)Standard(c2, "allergies")["answered"] ?? true);
        Assert.Null(Standard(c2, "allergies")["presence"]);

        // 画像だけの確かめ：2つとも answered false
        var p3 = await NewPersonAsync(w);
        var q3 = await CreateQOkAsync(w.Clerk, p3);
        (_, n) = await AttachOkAsync(w.Clerk, q3, p3, 1);
        await ConfirmOkAsync(w.Nurse, q3, p3, n);
        var c3 = await ConfirmationAsync(w.Clerk, p3);
        Assert.Equal(["allergies", "current_medications"], c3["confirmedStandardAnswers"]!.AsArray().Select(a => (string?)a!["standardKind"]));
        foreach (var a in c3["confirmedStandardAnswers"]!.AsArray())
        {
            Assert.False((bool?)a!["answered"] ?? true);
            Assert.Null(a["presence"]);
            Assert.Null(a["text"]);
        }
    }

    [Fact]
    [Trait("Req", "REQ-102-4")]
    public async Task QI29_c_an_unconfirmed_questionnaire_has_only_the_state_and_every_other_confirmation_field_null()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        await EntryOkAsync(w.Clerk, q, w.P1, 1, null, Answer(w.Item["allergies"], "yes", "架空の薬A"));
        var c = await ConfirmationAsync(w.Clerk, w.P1);
        Assert.Equal("unconfirmed", (string?)c["state"]);
        foreach (var field in new[]
        {
            "confirmedAt", "confirmedBy", "confirmedProfession", "confirmedThroughChangeNumber", "confirmedEntryVersionNumber",
            "confirmedEntryEnteredBy", "confirmedByAlsoChanged", "confirmedStandardAnswers",
        })
        {
            Assert.True(c[field] is null, $"未確認の問診の {field} が null でない");
        }
    }

    // ======================= (d) 履歴・(e) lastChangeKind =======================

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI29_d_e_history_kinds_separate_confirmations_per_version_unanswered_kinds_and_last_change_kind_after_a_transfer()
    {
        var w = await WorldAsync();
        var misfiled = await MisfiledImagesAsync(w, 1);
        var p = await NewPersonAsync(w);
        var to = await NewPersonAsync(w);
        var q = await CreateQOkAsync(w.Clerk, p); // 1 linked
        var (image1, n) = await AttachOkAsync(w.Clerk, q, p, 1); // 2 image_attached
        Assert.Equal("image_attached", (string?)(await QuestionnaireAsync(w.Clerk, p))["lastChangeKind"]);
        (_, n) = await EntryOkAsync(w.Nurse, q, p, n, null, Answer(w.Item["allergies"], "yes", "架空の薬A")); // 3 entry_saved（版1）
        Assert.Equal("entry_saved", (string?)(await QuestionnaireAsync(w.Clerk, p))["lastChangeKind"]);
        await ConfirmOkAsync(w.Physician, q, p, n); // 確かめ（番号 3）
        (_, n) = await AttachOkAsync(w.Clerk, q, p, n, Issue546ImageSamples.Png()); // 4 image_attached
        (_, n) = await CorrectOkAsync(w.Clerk, q, p, n, null, Answer(w.Item["chief_complaint"], text: "架空の主訴")); // 5 entry_saved（版2。確かめの後なので理由つき）
        n = await RemoveOkAsync(w.Clerk, q, image1, p, n, "unreadable"); // 6 image_removed
        Assert.Equal("image_removed", (string?)(await QuestionnaireAsync(w.Clerk, p))["lastChangeKind"]);
        n = await TransferOkAsync(w.Clerk, q, p, n, misfiled[0]); // 7 image_transferred（DB は image_attached）
        Assert.Equal(7, n);

        // (e) 移した直後の lastChangeKind（人の口と自動の読み直しの口）
        var (read, _) = await ReadOkAsync(w.Clerk, p);
        Assert.Equal("image_transferred", (string?)read["questionnaire"]!["lastChangeKind"]);
        var refresh = await w.Clerk.SendWithHeaderAsync(HttpMethod.Get, $"{Enc}/{p.EncounterId}/questionnaire/refresh?patientId={p.PatientId}", null,
            "X-Zero-Open-Token", (string)read["openToken"]!);
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        Assert.Equal("image_transferred", (string?)(await JsonOf(refresh))!["questionnaire"]!["lastChangeKind"]);

        await ConfirmOkAsync(w.Nurse, q, p, n); // 確かめ（番号 7）

        // (d) 履歴：changes は表示用の種類で、確かめの種類はなく、番号は1から7まで1つずつ
        var h = await HistoryOkAsync(w.Clerk, q, p);
        var changes = h["changes"]!.AsArray();
        Assert.Equal(["linked", "image_attached", "entry_saved", "image_attached", "entry_saved", "image_removed", "image_transferred"],
            changes.OrderBy(c => (int)c!["changeNumber"]!).Select(c => (string?)c!["kind"]));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7], changes.Select(c => (int)c!["changeNumber"]!).Order());
        // 確かめは confirmations に、確かめた番号つきで出る（同じ番号の行が changes に2つ並ばない）
        var confirmations = h["confirmations"]!.AsArray().OrderBy(c => (int)c!["confirmedThroughChangeNumber"]!).ToList();
        Assert.Equal([3, 7], confirmations.Select(c => (int)c!["confirmedThroughChangeNumber"]!));
        AssertStaff(confirmations[0]!["confirmedBy"], w.S.PhysicianStaff.StaffId, PhysicianName, "履歴の確かめ（番号3）の confirmedBy");
        Assert.Equal("physician", (string?)confirmations[0]!["confirmedProfession"]);
        AssertStaff(confirmations[1]!["confirmedBy"], w.NurseStaff.StaffId, NurseName, "履歴の確かめ（番号7）の confirmedBy");
        Assert.Equal("nurse", (string?)confirmations[1]!["confirmedProfession"]);

        // 版ごとの未入力は、その版の答えから決まる（今の版の値を返さない）
        var entries = h["entries"]!.AsArray();
        var v1 = entries.Single(e => (int)e!["versionNumber"]! == 1)!;
        var v2 = entries.Single(e => (int)e!["versionNumber"]! == 2)!;
        Assert.Equal(["chief_complaint", "current_medications", "onset"], Kinds(v1["unansweredStandardKinds"]));
        Assert.Equal(["allergies", "current_medications", "onset"], Kinds(v2["unansweredStandardKinds"]));
        Assert.Equal(["allergies", "current_medications", "onset"], Kinds((await QuestionnaireAsync(w.Clerk, p))["unansweredStandardKinds"]));

        // 表示用の種類を DB に足していない：移した画像の変更も DB では image_attached
        Assert.Equal(3L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_change WHERE questionnaire_id = @q AND kind = 'image_attached'", ("q", Guid.Parse(q))));

        // 取消と結び付け直しは DB の種類のまま（unlinked・linked）
        n = await UnlinkOkAsync(w.Clerk, q, p, n);
        n = await RelinkOkAsync(w.Clerk, to, q, n);
        var after = (await HistoryOkAsync(w.Clerk, q, to))["changes"]!.AsArray().OrderBy(c => (int)c!["changeNumber"]!).ToList();
        Assert.Equal(["unlinked", "linked"], after.Skip(7).Select(c => (string?)c!["kind"]));
        Assert.Equal("linked", (string?)(await QuestionnaireAsync(w.Clerk, to))["lastChangeKind"]);
    }

    // ======================= (f) 職員の項目 =======================

    [Fact]
    [Trait("Req", "REQ-102-4")]
    public async Task QI29_f_every_staff_field_is_staff_id_and_display_name_of_the_staff_who_did_it()
    {
        // 結び付け：医事職員、添付：医師、入力：看護師 A、確かめ：看護師 B（どの項目も別の職員にして、取り違えを見分ける）
        var w = await WorldAsync();
        var (nurseB, nurseBStaff) = await LoginStaffAsync(w.Tenant, "test-user-22", NurseBName, Role.Nurse);
        var p = w.P1;
        var q = await CreateQOkAsync(w.Clerk, p);
        var (_, n) = await AttachOkAsync(w.Physician, q, p, 1);
        (_, n) = await EntryOkAsync(w.Nurse, q, p, n, null, Answer(w.Item["allergies"], "no"));
        await ConfirmOkAsync(nurseB, q, p, n);

        var qn = await QuestionnaireAsync(w.Clerk, p);
        var clerk = w.S.ClerkStaffId;
        var physician = w.S.PhysicianStaff.StaffId;
        var nurse = w.NurseStaff.StaffId;
        AssertStaff(qn["linkedBy"], clerk, ClerkName, "linkedBy");
        AssertStaff(qn["entry"]!["enteredBy"], nurse, NurseName, "entry.enteredBy");
        AssertStaff(Assert.Single(qn["images"]!.AsArray())!["attachedBy"], physician, PhysicianName, "images[].attachedBy");
        AssertStaff(qn["confirmation"]!["confirmedBy"], nurseBStaff.StaffId, NurseBName, "confirmation.confirmedBy");
        AssertStaff(qn["confirmation"]!["confirmedEntryEnteredBy"], nurse, NurseName, "confirmation.confirmedEntryEnteredBy");

        var h = await HistoryOkAsync(w.Clerk, q, p);
        var changes = h["changes"]!.AsArray().OrderBy(c => (int)c!["changeNumber"]!).ToList();
        AssertStaff(changes[0]!["by"], clerk, ClerkName, "履歴の linked の by");
        AssertStaff(changes[1]!["by"], physician, PhysicianName, "履歴の image_attached の by");
        AssertStaff(changes[2]!["by"], nurse, NurseName, "履歴の entry_saved の by");
        AssertStaff(Assert.Single(h["confirmations"]!.AsArray())!["confirmedBy"], nurseBStaff.StaffId, NurseBName, "履歴の confirmations の confirmedBy");
    }

    // ======================= (g) 表示用の種類を DB に足していない =======================

    [Fact]
    [Trait("Req", "REQ-102-6")]
    public async Task QI29_g_a_change_row_of_the_display_kinds_image_transferred_or_confirmed_is_refused_by_the_check()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (_, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1);
        const string change = "INSERT INTO reception.questionnaire_change (tenant_id, questionnaire_id, change_number, previous_change_number, kind, changed_by) VALUES (@t, @q, @next, @n, @kind, @by);";
        const string entry = """
            INSERT INTO reception.questionnaire_entry_version (id, tenant_id, questionnaire_id, version_number, previous_version_number, change_number, change_kind, free_text, entered_by, request_id)
            VALUES (gen_random_uuid(), @t, @q, 1, NULL, @next, 'entry_saved', '架空', @by, gen_random_uuid());
            UPDATE reception.questionnaire_state SET last_change_number = @next WHERE questionnaire_id = @q;
            """;
        Task<string?> Run(string sql, string kind) => AppSqlStateAsync(w.Tenant.Id, sql,
            ("t", w.Tenant.Id), ("q", Guid.Parse(q)), ("next", n + 1), ("n", n), ("kind", kind), ("by", w.S.ClerkStaffId));

        Assert.Equal("23514", await Run(change, "image_transferred"));
        Assert.Equal("23514", await Run(change, "confirmed"));
        Assert.Null(await Run(change + entry, "entry_saved")); // 同じ文で DB の種類なら通る（試験の SQL が別の理由で落ちていない）
    }
}
