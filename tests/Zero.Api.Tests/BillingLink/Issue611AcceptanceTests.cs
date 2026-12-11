using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #611（INS-2）の受入試験：組合せ番号の対応の記録と、保険の訂正・取消がレセコン側の番号と食い違うときの確かめ待ち（REQ-207 の4、HZ-014）。
/// 並び：正常、食い違い（訂正・取消）、直して消える、権限がない、入力が不正、別の患者、状態が合わない、二重・同時、別の医療機関、ログ・監査に患者情報を出さない。
/// 実装の PR で Status=Pending を外す。API の形は <see cref="Issue611Base"/> の推測を参照。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "611")]
public sealed class Issue611AcceptanceTests : Issue611Base
{
    // ======================= 正常 =======================

    [Fact]
    [Trait("Req", "REQ-207-4")]
    public async Task Issue611_REQ207_4_a_combination_of_a_medical_and_a_public_insurance_is_linked_to_the_receipt_number_and_read_back_as_current()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        var pub = await RecordInsuranceAsync(s.Clerk, p.Id, PublicExpense());

        await LinkOkAsync(s.Clerk, p.Id, CombinationNumber, medical, pub);

        var links = await LinksAsync(s.Clerk, p.Id);
        var link = Assert.Single(links)!;
        Assert.Equal(CombinationNumber, (string)link["combinationNumber"]!);
        Assert.Equal("current", (string)link["state"]!);
        var members = (JsonArray)link["members"]!;
        Assert.Equal(2, members.Count);
        Assert.Contains(members.OfType<JsonObject>(), m => (int)m["position"]! == 0 && (string)m["insuranceId"]! == medical.InsuranceId && (string)m["insuranceVersionId"]! == medical.VersionId);
        Assert.Contains(members.OfType<JsonObject>(), m => (int)m["position"]! == 1 && (string)m["insuranceId"]! == pub.InsuranceId && (string)m["insuranceVersionId"]! == pub.VersionId);
        await AssertCountsAsync(s.Tenant, 1, 2);
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "billing_link.insurance_combination_linked", p.Id));

        // 対応づけた保険は、確かめ待ちにも「対応のない保険」にも出ない
        var reviews = await ReviewsAsync(s.Clerk);
        Assert.Null(ReasonFor(reviews, medical.InsuranceId));
        Assert.Null(ReasonFor(reviews, pub.InsuranceId));
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    public async Task Issue611_REQ207_4_a_public_expense_only_combination_is_not_assumed_and_either_works_or_is_refused_without_writing_a_half_row()
    {
        // 設計メモ 9.1節は「主保険のない組（公費だけ）を許すかは INS-2 で決める」。どちらでもよいが、中途半端な行（組だけ・中身だけ）を残さない。
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var pub = await RecordInsuranceAsync(s.Clerk, p.Id, PublicExpense());

        var r = await PostLinkAsync(s.Clerk, p.Id, Combination(p.Id, CombinationNumber, Member(1, pub.InsuranceId, pub.VersionId)));

        if (r.IsSuccessStatusCode) await AssertCountsAsync(s.Tenant, 1, 1);
        else
        {
            Assert.Contains(r.StatusCode, Refusals);
            await AssertCountsAsync(s.Tenant, 0, 0);
        }
    }

    // ======================= 食い違い（HZ-014）：訂正・取消 =======================

    [Fact]
    [Trait("Req", "REQ-207-4")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue611_HZ014_correcting_a_linked_insurance_marks_the_link_stale_and_lists_it_as_awaiting_confirmation()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        await LinkOkAsync(s.Clerk, p.Id, CombinationNumber, medical);
        Assert.Equal("current", StateOfNumber(await LinksAsync(s.Clerk, p.Id), CombinationNumber));

        await CorrectAsync(s.Clerk, p.Id, medical, Medical(number: "5678"));

        Assert.Equal("stale", StateOfNumber(await LinksAsync(s.Clerk, p.Id), CombinationNumber));
        Assert.Equal("link-stale", ReasonFor(await ReviewsAsync(s.Clerk), medical.InsuranceId));
        // 対応の表は変えない（読むときに今の版と比べて決める。9.3節）
        await AssertCountsAsync(s.Tenant, 1, 1);
        // 医師も一覧を読める（billing.operate.view）
        Assert.Equal("link-stale", ReasonFor(await ReviewsAsync(s.Physician), medical.InsuranceId));
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue611_HZ014_retracting_a_linked_insurance_marks_the_link_stale_and_lists_it()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        await LinkOkAsync(s.Clerk, p.Id, CombinationNumber, medical);

        await RetractAsync(s.Clerk, p.Id, medical.InsuranceId, medical.VersionId);

        Assert.Equal("stale", StateOfNumber(await LinksAsync(s.Clerk, p.Id), CombinationNumber));
        Assert.Equal("link-stale", ReasonFor(await ReviewsAsync(s.Clerk), medical.InsuranceId));
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue611_HZ014_correcting_only_the_public_expense_of_a_two_member_combination_makes_the_whole_link_stale()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        var pub = await RecordInsuranceAsync(s.Clerk, p.Id, PublicExpense());
        await LinkOkAsync(s.Clerk, p.Id, CombinationNumber, medical, pub);

        await CorrectAsync(s.Clerk, p.Id, pub, PublicExpense(5));

        Assert.Equal("stale", StateOfNumber(await LinksAsync(s.Clerk, p.Id), CombinationNumber));
        var reviews = await ReviewsAsync(s.Clerk);
        Assert.Equal("link-stale", ReasonFor(reviews, pub.InsuranceId));
        Assert.Null(ReasonFor(reviews, medical.InsuranceId)); // 直していない件は出さない
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue611_HZ014_linking_again_with_the_current_versions_clears_the_awaiting_confirmation()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        await LinkOkAsync(s.Clerk, p.Id, CombinationNumber, medical);
        var v2 = await CorrectAsync(s.Clerk, p.Id, medical, Medical(number: "5678"));
        Assert.Equal("link-stale", ReasonFor(await ReviewsAsync(s.Clerk), medical.InsuranceId));

        await LinkOkAsync(s.Clerk, p.Id, CombinationNumber, new Ins(medical.InsuranceId, v2)); // 付け替え（職員がレセコンの画面と照らして入れ直す）

        Assert.Equal("current", StateOfNumber(await LinksAsync(s.Clerk, p.Id), CombinationNumber));
        Assert.Null(ReasonFor(await ReviewsAsync(s.Clerk), medical.InsuranceId));
        Assert.Single(await LinksAsync(s.Clerk, p.Id)); // 同じ患者の同じ番号の有効な対応は1つ
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue611_HZ014_an_active_insurance_in_no_combination_is_listed_as_not_linked_but_a_retracted_one_is_not()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var unlinked = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        var retracted = await RecordInsuranceAsync(s.Clerk, p.Id, PublicExpense());
        await RetractAsync(s.Clerk, p.Id, retracted.InsuranceId, retracted.VersionId);

        var reviews = await ReviewsAsync(s.Clerk);

        Assert.Equal("not-linked", ReasonFor(reviews, unlinked.InsuranceId));
        Assert.Null(ReasonFor(reviews, retracted.InsuranceId));

        // 対応づければ消える
        await LinkOkAsync(s.Clerk, p.Id, CombinationNumber, unlinked);
        Assert.Null(ReasonFor(await ReviewsAsync(s.Clerk), unlinked.InsuranceId));
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue611_HZ014_a_correction_of_an_insurance_that_was_never_linked_is_not_called_stale()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        await CorrectAsync(s.Clerk, p.Id, medical, Medical(number: "5678"));

        Assert.Equal("not-linked", ReasonFor(await ReviewsAsync(s.Clerk), medical.InsuranceId));
        Assert.Empty(await LinksAsync(s.Clerk, p.Id));
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue611_HZ014_the_stale_mark_belongs_to_the_patient_who_was_corrected_and_not_to_another_patient_with_the_same_insurer()
    {
        var s = await SetUpReceptionAsync();
        var a = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var b = await LinkedPatientAsync(s, 2, "ZQ8842Z");
        var insA = await RecordInsuranceAsync(s.Clerk, a.Id, Medical());
        var insB = await RecordInsuranceAsync(s.Clerk, b.Id, Medical(number: "1235")); // 同じ保険者・家族は別の患者
        await LinkOkAsync(s.Clerk, a.Id, CombinationNumber, insA);
        await LinkOkAsync(s.Clerk, b.Id, CombinationNumber, insB);

        await CorrectAsync(s.Clerk, a.Id, insA, Medical(number: "5678"));

        Assert.Equal("stale", StateOfNumber(await LinksAsync(s.Clerk, a.Id), CombinationNumber));
        Assert.Equal("current", StateOfNumber(await LinksAsync(s.Clerk, b.Id), CombinationNumber));
        var reviews = await ReviewsAsync(s.Clerk);
        Assert.Equal("link-stale", ReasonFor(reviews, insA.InsuranceId));
        Assert.Null(ReasonFor(reviews, insB.InsuranceId));
    }

    // ======================= 権限がない =======================

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task Issue611_REQ701_a_dietitian_and_a_stranger_can_neither_write_nor_read_combination_links_or_the_review_list()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        var (dietitian, _) = await LoginStaffAsync(s.Tenant, "test-user-13", "架空 栄養一", Role.Dietitian);
        var stranger = NewBrowser(); // ログインしていない

        Assert.Equal(HttpStatusCode.Forbidden, (await PostLinkAsync(dietitian, p.Id, Combination(p.Id, CombinationNumber, Member(0, medical.InsuranceId, medical.VersionId)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dietitian.GetAsync(LinkPath(p.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await dietitian.GetAsync(Reviews)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostLinkAsync(stranger, p.Id, Combination(p.Id, CombinationNumber, Member(0, medical.InsuranceId, medical.VersionId)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync(Reviews)).StatusCode);
        await AssertCountsAsync(s.Tenant, 0, 0);
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "billing_link.insurance_combination_linked", null));
    }

    // ======================= 入力が不正 =======================

    [Theory]
    [Trait("Req", "REQ-207-4")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("123")]
    [InlineData("12345")]
    [InlineData("12a4")]
    [InlineData("１２３４")]
    [InlineData(" 1234")]
    [InlineData("1234\n")]
    [InlineData("-123")]
    public async Task Issue611_REQ207_4_a_combination_number_that_is_not_exactly_four_ascii_digits_is_a_400_and_nothing_is_written(string? number)
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());

        var r = await PostLinkAsync(s.Clerk, p.Id, Combination(p.Id, number, Member(0, medical.InsuranceId, medical.VersionId)));

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        await AssertCountsAsync(s.Tenant, 0, 0);
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    public async Task Issue611_REQ207_4_an_empty_member_list_five_public_members_a_repeated_position_or_a_repeated_insurance_are_400_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        var pubs = new List<Ins>();
        for (var i = 0; i < 5; i++) pubs.Add(await RecordInsuranceAsync(s.Clerk, p.Id, PublicExpense(10 + i)));

        var bodies = new[]
        {
            Combination(p.Id, CombinationNumber), // 中身がない
            Combination(p.Id, CombinationNumber, [Member(0, medical.InsuranceId, medical.VersionId), .. pubs.Select((x, i) => Member(i + 1, x.InsuranceId, x.VersionId))]), // 公費が5つ（位置5）
            Combination(p.Id, CombinationNumber, Member(0, medical.InsuranceId, medical.VersionId), Member(0, pubs[0].InsuranceId, pubs[0].VersionId)), // 位置の重なり
            Combination(p.Id, CombinationNumber, Member(0, medical.InsuranceId, medical.VersionId), Member(1, medical.InsuranceId, medical.VersionId)), // 同じ件が2回
            Combination(p.Id, CombinationNumber, Member(-1, medical.InsuranceId, medical.VersionId)),
            Combination(p.Id, CombinationNumber, Member(0, Guid.Empty.ToString(), medical.VersionId)),
        };
        foreach (var body in bodies)
        {
            var r = await PostLinkAsync(s.Clerk, p.Id, body);
            Assert.True(r.StatusCode == HttpStatusCode.BadRequest, $"400 のはずが {(int)r.StatusCode}");
        }

        await AssertCountsAsync(s.Tenant, 0, 0);
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    public async Task Issue611_REQ207_4_an_unknown_field_in_the_body_is_a_400_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        var body = Combination(p.Id, CombinationNumber, Member(0, medical.InsuranceId, medical.VersionId));
        body["tenantId"] = Guid.NewGuid().ToString(); // 医療機関を本文から指す道を作らない

        Assert.Equal(HttpStatusCode.BadRequest, (await PostLinkAsync(s.Clerk, p.Id, body)).StatusCode);
        await AssertCountsAsync(s.Tenant, 0, 0);
    }

    // ======================= 別の患者（HZ-013 と同じ線。共通の【患者の照合】） =======================

    [Fact]
    [Trait("Req", "NFR-027-3")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue611_NFR027_3_a_body_patient_id_that_differs_from_the_path_is_a_409_patient_mismatch_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        var a = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var b = await LinkedPatientAsync(s, 2, "ZQ8842Z");
        var insA = await RecordInsuranceAsync(s.Clerk, a.Id, Medical());

        var r = await PostLinkAsync(s.Clerk, a.Id, Combination(b.Id, CombinationNumber, Member(0, insA.InsuranceId, insA.VersionId)));

        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(Problem("patient-mismatch"), (string?)JsonNode.Parse(await r.Content.ReadAsStringAsync(Ct))?["type"]);
        await AssertCountsAsync(s.Tenant, 0, 0);
        Assert.Empty(await LinksAsync(s.Clerk, a.Id));
        Assert.Empty(await LinksAsync(s.Clerk, b.Id));
    }

    [Fact]
    [Trait("Req", "NFR-027-3")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue611_NFR027_3_an_insurance_of_another_patient_cannot_be_placed_in_the_combination_and_neither_patient_gets_a_row()
    {
        var s = await SetUpReceptionAsync();
        var a = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var b = await LinkedPatientAsync(s, 2, "ZQ8842Z");
        var insA = await RecordInsuranceAsync(s.Clerk, a.Id, Medical());
        var insB = await RecordInsuranceAsync(s.Clerk, b.Id, Medical(number: "1235"));

        // B のパス・B の患者ID で、A の件と A の版を送る。
        var r1 = await PostLinkAsync(s.Clerk, b.Id, Combination(b.Id, CombinationNumber, Member(0, insA.InsuranceId, insA.VersionId)));
        // B の件に A の版を混ぜる（件と版の組が合わない）。
        var r2 = await PostLinkAsync(s.Clerk, b.Id, Combination(b.Id, OtherCombinationNumber, Member(0, insB.InsuranceId, insA.VersionId)));

        Assert.Contains(r1.StatusCode, Refusals);
        Assert.Contains(r2.StatusCode, Refusals);
        await AssertCountsAsync(s.Tenant, 0, 0);
        Assert.Null(ReasonFor(await ReviewsAsync(s.Clerk), "00000000-0000-0000-0000-000000000000"));
    }

    // ======================= 状態が合わない =======================

    [Fact]
    [Trait("Req", "REQ-207-4")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue611_HZ014_a_version_that_is_no_longer_current_a_retracted_insurance_or_a_wrong_kind_for_the_position_is_refused_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var oldMedical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        await CorrectAsync(s.Clerk, p.Id, oldMedical, Medical(number: "5678")); // oldMedical.VersionId は古くなった
        var pub = await RecordInsuranceAsync(s.Clerk, p.Id, PublicExpense());
        var gone = await RecordInsuranceAsync(s.Clerk, p.Id, Medical(7, "9999"));
        await RetractAsync(s.Clerk, p.Id, gone.InsuranceId, gone.VersionId);
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical(8, "7777"));

        var stale = await PostLinkAsync(s.Clerk, p.Id, Combination(p.Id, CombinationNumber, Member(0, oldMedical.InsuranceId, oldMedical.VersionId)));
        var retracted = await PostLinkAsync(s.Clerk, p.Id, Combination(p.Id, CombinationNumber, Member(0, gone.InsuranceId, gone.VersionId)));
        var publicAtMain = await PostLinkAsync(s.Clerk, p.Id, Combination(p.Id, CombinationNumber, Member(0, pub.InsuranceId, pub.VersionId)));
        var medicalAtPublic = await PostLinkAsync(s.Clerk, p.Id, Combination(p.Id, CombinationNumber, Member(0, pub.InsuranceId, pub.VersionId), Member(1, medical.InsuranceId, medical.VersionId)));

        Assert.Contains(stale.StatusCode, Refusals);
        Assert.Contains(retracted.StatusCode, Refusals);
        Assert.Contains(publicAtMain.StatusCode, Refusals);
        Assert.Contains(medicalAtPublic.StatusCode, Refusals);
        await AssertCountsAsync(s.Tenant, 0, 0);
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    public async Task Issue611_REQ207_4_a_patient_without_a_receipt_system_patient_number_link_cannot_be_given_a_combination()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Distinct(1)); // レセコンの患者番号を対応づけていない
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());

        var r = await PostLinkAsync(s.Clerk, p.Id, Combination(p.Id, CombinationNumber, Member(0, medical.InsuranceId, medical.VersionId)));

        Assert.Contains(r.StatusCode, Refusals);
        await AssertCountsAsync(s.Tenant, 0, 0);
    }

    // ======================= 二重・同時 =======================

    [Fact]
    [Trait("Req", "REQ-207-4")]
    public async Task Issue611_REQ207_4_sending_the_same_combination_twice_leaves_one_current_link_for_the_number()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        var body = Combination(p.Id, CombinationNumber, Member(0, medical.InsuranceId, medical.VersionId));

        var first = await PostLinkAsync(s.Clerk, p.Id, body);
        var second = await PostLinkAsync(s.Clerk, p.Id, body);

        Assert.True(first.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created);
        Assert.True((int)second.StatusCode < 500, $"{(int)second.StatusCode}");
        var links = await LinksAsync(s.Clerk, p.Id);
        Assert.Equal(1, links.OfType<JsonObject>().Count(l => (string?)l["combinationNumber"] == CombinationNumber));
        Assert.Equal("current", StateOfNumber(links, CombinationNumber));
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    public async Task Issue611_REQ207_4_two_simultaneous_identical_sends_never_leave_two_current_links_for_the_same_number_nor_a_server_error()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        var body = Combination(p.Id, CombinationNumber, Member(0, medical.InsuranceId, medical.VersionId));

        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => PostLinkAsync(s.Clerk, p.Id, body)));

        Assert.All(responses, r => Assert.True((int)r.StatusCode < 500, $"{(int)r.StatusCode}"));
        Assert.Contains(responses, r => r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created);
        var links = await LinksAsync(s.Clerk, p.Id);
        Assert.Equal(1, links.OfType<JsonObject>().Count(l => (string?)l["combinationNumber"] == CombinationNumber));
    }

    [Fact]
    [Trait("Req", "REQ-207-4")]
    [Trait("Hazard", "HZ-014")]
    public async Task Issue611_HZ014_a_correction_racing_with_the_link_never_leaves_a_current_mark_on_an_old_version()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());

        var link = PostLinkAsync(s.Clerk, p.Id, Combination(p.Id, CombinationNumber, Member(0, medical.InsuranceId, medical.VersionId)));
        var correct = CorrectAsync(s.Clerk, p.Id, medical, Medical(number: "5678"));
        await Task.WhenAll(link, correct);

        // どちらが先でも、対応が残っているなら今の版を指していて「current」と言うか、古い版を指していて「stale」と言う。古い版を指したまま「current」にはならない。
        var items = await LinksAsync(s.Clerk, p.Id);
        var reviews = await ReviewsAsync(s.Clerk);
        if (items.Count == 0)
        {
            Assert.Equal("not-linked", ReasonFor(reviews, medical.InsuranceId)); // 対応が拒まれたなら、対応のない保険として出る
            return;
        }

        var member = ((JsonArray)((JsonObject)items[0]!)["members"]!)[0]!;
        var currentVersion = (string)JsonNode.Parse(await (await s.Clerk.GetAsync($"/api/patients/{p.Id}/insurances")).Content.ReadAsStringAsync(Ct))!["insurances"]![0]!["currentVersion"]!["versionId"]!;
        if ((string)member["insuranceVersionId"]! == currentVersion)
        {
            Assert.Equal("current", StateOfNumber(items, CombinationNumber));
            Assert.Null(ReasonFor(reviews, medical.InsuranceId));
        }
        else
        {
            Assert.Equal("stale", StateOfNumber(items, CombinationNumber));
            Assert.Equal("link-stale", ReasonFor(reviews, medical.InsuranceId));
        }
    }
}
