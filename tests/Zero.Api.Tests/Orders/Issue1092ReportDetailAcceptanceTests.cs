using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1092 の A2（7.7 の結び付けの患者・指示・byMe）、A3（7.4 の患者の印）、A5（値を読めない職員に値の並べを返さない。13.12 の LI-V11）。実装前の受入テスト。
/// 設計は docs/specs/lab-results-import.md 13.13・13.8・13.9・7.4・7.7。推測した名前は <see cref="Issue1092LabReadsTestBase"/> の W2・W3・W5。
/// </summary>
[Trait("Issue", "1092")]
[Trait("Status", "Pending")]
public sealed class Issue1092ReportDetailAcceptanceTests : Issue1092LabReadsTestBase
{
    // ---------- A2 ----------

    [Fact]
    [Trait("Req", "REQ-602-5")]
    [Trait("Req", "REQ-602-6")]
    public async Task A2_each_link_carries_the_current_identity_of_its_own_patient_and_its_own_order_and_never_the_ones_of_another_link()
    {
        var w = await WorldAsync();
        // 番号1 P1 の指示（自動）→ 取消 → 番号2 P1'（指示なし）→ 取消 → 番号3 P3 の10日前の指示（医師B）
        await ImportOkAsync(w.Clerk, Batch(ThreeItems(w.C, "ZQN-1")));
        var reportId = await ReportIdAsync(w.C, "ZQN-1");
        AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 1, w.P1.Id));
        await LinkToAsync(w, w.Clerk, reportId, w.P2, 2);
        AssertSuccess(await UnlinkAsync(w.Nurse, reportId, 2, w.P2.Id));
        await LinkToAsync(w, w.Nurse, reportId, w.P3, 3, w.O3);

        foreach (var (name, browser) in new[] { ("医事職員", w.Clerk), ("看護師", w.Nurse), ("医師", w.DoctorA) })
        {
            var detail = await DetailOkAsync(browser, reportId);
            Assert.Equal(w.P3.Id, (string?)detail["patientId"]);
            Assert.Equal(3, Items(detail, "links").Length);
            foreach (var (linkNo, patient) in new[] { (1, w.P1), (2, w.P2), (3, w.P3) })
            {
                var link = LinkOf(detail, linkNo);
                Assert.Equal(patient.Id, (string?)link["patientId"]);
                AssertIdentity(link["patient"], patient, $"{name}・番号{linkNo}");
                Assert.Equal(patient.Id, (string?)link["patient"]!["patientId"]); // 見せる情報と、取消で送る患者が同じ組
            }

            AssertOrder(LinkOf(detail, 1)["order"], w.C.O1, w.C.Today, w.C.S.PhysicianStaff.StaffId, DoctorAName);
            Assert.Null(LinkOf(detail, 2)["order"]); // 指示なしの結び付け。ほかの結び付けの指示を出さない
            AssertOrder(LinkOf(detail, 3)["order"], w.O3, w.O3Date, w.V.DoctorBStaff.StaffId, "試験 職員41");
        }

        Assert.NotEqual(w.C.Today, w.O3Date); // 診療日の取り違えを見分けられる場面であること
    }

    private static void AssertOrder(JsonNode? order, string labOrderId, string serviceDate, Guid author, string authorName)
    {
        Assert.NotNull(order);
        Assert.Equal(labOrderId, (string?)order["labOrderId"]);
        Assert.Equal(serviceDate, (string?)order["serviceDate"]);
        Assert.Equal(author.ToString(), (string?)order["author"]!["staffId"]);
        Assert.Equal(authorName, (string?)order["author"]!["displayName"]);
        Assert.Equal(["HbA1c", "空腹時血糖"], order["testNames"]!.AsArray().Select(n => (string)n!).Order(StringComparer.Ordinal));
    }

    [Fact]
    [Trait("Req", "REQ-602-4")]
    public async Task A2_byMe_is_decided_separately_for_the_link_and_for_its_unlink_by_the_reading_staff()
    {
        var w = await WorldAsync();
        var reportId = await NeverLinkedAsync(w, "ZQO-1");
        await LinkToAsync(w, w.Clerk, reportId, w.P1, 1);
        AssertSuccess(await UnlinkAsync(w.Nurse, reportId, 1, w.P1.Id));
        await LinkToAsync(w, w.Nurse, reportId, w.P2, 2);

        foreach (var (name, browser, linked1, unlinked1, linked2) in new[]
                 {
                     ("医事職員", w.Clerk, true, false, false),
                     ("看護師", w.Nurse, false, true, true),
                     ("医師", w.DoctorA, false, false, false),
                 })
        {
            var detail = await DetailOkAsync(browser, reportId);
            Assert.True((bool?)LinkOf(detail, 1)["byMe"] == linked1, $"{name}：番号1の結び付け");
            Assert.True((bool?)LinkOf(detail, 1)["unlink"]!["byMe"] == unlinked1, $"{name}：番号1の取消");
            Assert.True((bool?)LinkOf(detail, 2)["byMe"] == linked2, $"{name}：番号2の結び付け");
            Assert.Null(LinkOf(detail, 2)["unlink"]);
        }
    }

    [Fact]
    [Trait("Req", "REQ-602-5")]
    public async Task A2_a_previous_links_order_is_still_shown_after_that_order_was_cancelled()
    {
        // 結び付けを取り消すと指示を取り消せるようになる。その後も LM3 の「前の結び付け」が読める（途中で落ちない）
        var w = await WorldAsync();
        await ImportOkAsync(w.Clerk, Batch(ThreeItems(w.C, "ZQP-1")));
        var reportId = await ReportIdAsync(w.C, "ZQP-1");
        AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 1, w.P1.Id));
        AssertSuccess(await CancelLabAsync(w.DoctorA, w.C.O1, w.P1.Id, w.C.E1, w.C.V1));

        var link = LinkOf(await DetailOkAsync(w.Clerk, reportId), 1);
        AssertIdentity(link["patient"], w.P1, "取り消した指示の結び付け");
        Assert.Equal(w.C.O1, (string?)link["order"]!["labOrderId"]);
        Assert.Equal(w.C.Today, (string?)link["order"]!["serviceDate"]);
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Req", "REQ-702")]
    public async Task A2_the_dietitian_gets_only_the_live_link_with_its_patient_and_nothing_of_the_previous_patient_and_leaves_no_view_of_the_previous_patient()
    {
        // PR #1091 のセキュリティ R1：患者の情報を足すと、管理栄養士に絞っていた「前の患者」が新しい欄から漏れうる
        var w = await WorldAsync();
        var reportId = await NeverLinkedAsync(w, "ZQQ-1");
        await LinkToAsync(w, w.Clerk, reportId, w.P3, 1, w.O3, reason: "前の結び付けの理由");
        AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 1, w.P3.Id, reason: "前の取消の理由"));
        await LinkToAsync(w, w.Clerk, reportId, w.P1, 2);
        var (p1, p3) = (await ViewsAsync(w, w.P1.Id), await ViewsAsync(w, w.P3.Id));
        var unlinked = await UnlinkedViewsAsync(w.Tenant);

        var raw = await OkRawAsync(DetailAsync(w.Dietitian, reportId), "管理栄養士");
        var link = Assert.Single(Items(JsonNode.Parse(raw)!, "links"));
        Assert.Equal(2, (int)link["linkNo"]!);
        AssertIdentity(link["patient"], w.P1, "管理栄養士");
        AssertNoneAppears(raw, "花子", "ハナコ", w.P3.Birth, "前の結び付けの理由", "前の取消の理由", w.O3Date);
        Assert.DoesNotContain(LeafTexts(JsonNode.Parse(raw)), l => l == w.P3.Number);
        foreach (var id in new[] { w.P3.Id, w.O3 }) Assert.DoesNotContain(id, raw, StringComparison.OrdinalIgnoreCase);
        AssertValuesReturned(raw, 3, "管理栄養士");

        Assert.Equal(p1 + 1, await ViewsAsync(w, w.P1.Id));
        Assert.Equal(p3, await ViewsAsync(w, w.P3.Id));
        Assert.Equal(unlinked, await UnlinkedViewsAsync(w.Tenant));
    }

    // ---------- A3 ----------

    [Fact]
    [Trait("Req", "REQ-602-2")]
    [Trait("Req", "REQ-703")]
    public async Task A3_the_link_preview_patient_has_age_same_reading_and_suspected_same_person_marks_of_the_chosen_patient_within_the_clinic()
    {
        var w = await WorldAsync();
        var reportId = await NeverLinkedAsync(w, "ZQR-1");
        // 別の医療機関に、P3 と同じ読みの患者がいても、印は付かない
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await RegisterOkAsync(other.Clerk, Hanako());

        async Task CheckAsync(Known patient, bool sameKana, bool identityLink)
        {
            var raw = await OkRawAsync(w.Clerk.GetAsync($"{Reports}/{reportId}/link-preview?patientId={patient.Id}"), "並べ");
            var preview = JsonNode.Parse(raw)!;
            Assert.Equal(patient.Id, (string?)preview["patientId"]);
            AssertIdentity(preview["patient"], patient, "並べ");
            Assert.Equal(sameKana, (bool?)preview["patient"]!["hasSameKana"]);
            Assert.Equal(identityLink, (bool?)preview["patient"]!["hasActiveIdentityLink"]);
        }

        await CheckAsync(w.P1, sameKana: true, identityLink: false);
        await CheckAsync(w.P3, sameKana: false, identityLink: false);
        // P1' と P3 に同一人物の疑いの印を付ける：印の付いた2人だけが真になり、P1 は偽のまま
        Assert.Equal(HttpStatusCode.Created, (await w.Clerk.PostAsync($"{Api}/{w.P2.Id}/identity-links",
            new JsonObject { ["otherPatientId"] = w.P3.Id, ["reason"] = "架空の同一人物の疑い" })).StatusCode);
        await CheckAsync(w.P2, sameKana: true, identityLink: true);
        await CheckAsync(w.P3, sameKana: false, identityLink: true);
        await CheckAsync(w.P1, sameKana: true, identityLink: false);
    }

    // ---------- A5（LI-V11） ----------

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task A5_LI_V11_a_linked_report_the_clerk_gets_item_names_only_and_no_value_list_value_id_or_reviewed_values_while_nurse_physician_and_dietitian_get_values()
    {
        var w = await WorldAsync();
        await ImportOkAsync(w.Clerk, Batch(ThreeItems(w.C, "ZQS-1")));
        var reportId = await ReportIdAsync(w.C, "ZQS-1");
        await ReviewCurrentOkAsync(w.DoctorA, reportId, w.P1.Id);
        await ImportOkAsync(w.Clerk, Batch(ThreeItems(w.C, "ZQS-1", hba1c: "10.21"))); // 訂正（版2）
        await ReviewCurrentOkAsync(w.DoctorA, reportId, w.P1.Id);
        var ids = await AllResultIdsAsync(reportId);
        Assert.Equal(4, ids.Length);

        var readers = new[] { ("看護師", w.Nurse), ("医師", w.DoctorA), ("別の医師", w.DoctorB), ("管理栄養士", w.Dietitian) };
        var shown = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, browser) in readers)
        {
            var full = await OkRawAsync(DetailAsync(browser, reportId), name);
            AssertValuesReturned(full, 3, name);
            Assert.Equal(4, Items(JsonNode.Parse(full)!, "history").Length);
            foreach (var secret in ThreeItemSecrets) Assert.Contains(LeafTexts(JsonNode.Parse(full)), l => l.Contains(secret, StringComparison.Ordinal)); // 照らす文字が本当に出る場面であること
            foreach (var value in Items(JsonNode.Parse(full)!, "history"))
                foreach (var field in WithheldFields.Where(f => f != "resultId"))
                    if (value[field] is JsonValue v && v.ToString() is { Length: > 0 } text) shown.Add(text);
            var reviews = Items(LinkOf(JsonNode.Parse(full)!, 1), "reviews");
            Assert.Equal(2, reviews.Length);
            Assert.All(reviews, r => Assert.Equal(3, Items(r).Length));
        }

        // 印「H」「LL」、比べ「above」「below」のような短い符号も、値の並べにあったものは、医事職員の応答のどの値とも一致しない
        Assert.Contains("LL", shown);
        Assert.Contains("above", shown);
        var raw = await OkRawAsync(DetailAsync(w.Clerk, reportId), "医事職員");
        AssertValuesWithheld(raw, ThreeItemNames, ids, "医事職員", ThreeItemSecrets);
        Assert.DoesNotContain(LeafTexts(JsonNode.Parse(raw)), shown.Contains);

        // 照合に要るものは返し続ける：結果の側の情報、採取日、結び付け、確認した医師と日時
        var clerk = JsonNode.Parse(raw)!;
        Assert.Equal("架空　太郎", (string?)clerk["subject"]!["name"]);
        Assert.Equal(w.C.Today, (string?)clerk["collectedOn"]);
        AssertIdentity(LinkOf(clerk, 1)["patient"], w.P1, "医事職員");
        var reviewed = Items(LinkOf(clerk, 1), "reviews");
        Assert.Equal(2, reviewed.Length);
        Assert.All(reviewed, r =>
        {
            Assert.Equal(w.C.S.PhysicianStaff.StaffId.ToString(), (string?)r["reviewedBy"]!["staffId"]);
            Assert.NotNull((DateTimeOffset?)r["reviewedAt"]);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Req", "REQ-701")]
    public async Task A5_LI_V11_a_never_linked_or_unlinked_report_withholds_values_from_the_clerk_only_and_the_dietitian_is_403(bool onceLinked)
    {
        var w = await WorldAsync();
        var reportId = await NeverLinkedAsync(w, "ZQT-1");
        if (onceLinked)
        {
            await LinkToAsync(w, w.Clerk, reportId, w.P1, 1);
            await ReviewCurrentOkAsync(w.DoctorA, reportId, w.P1.Id);
            AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 1, w.P1.Id)); // 取り消した結び付けの確認の履歴からも、値の ID を返さない
        }

        AssertValuesWithheld(await OkRawAsync(DetailAsync(w.Clerk, reportId), "医事職員"), ThreeItemNames, await AllResultIdsAsync(reportId), "医事職員", ThreeItemSecrets);
        AssertValuesReturned(await OkRawAsync(DetailAsync(w.Nurse, reportId), "看護師"), 3, "看護師");
        AssertValuesReturned(await OkRawAsync(DetailAsync(w.DoctorA, reportId), "医師"), 3, "医師");

        var refused = await DetailAsync(w.Dietitian, reportId);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        AssertNoneAppears(await refused.Content.ReadAsStringAsync(Ct), ["太郎", "カクウ", .. ThreeItemSecrets]);

        // 一覧の緊急・異常の印の有無は、医事職員にも返し続ける（埋もれを防ぐ。A5 の最後）
        var row = Assert.Single(Items(await UnmatchedAsync(w.Clerk)));
        Assert.True((bool)row["hasUrgentFlag"]!);
        Assert.True((bool)row["hasAbnormalFlag"]!);
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task A5_the_decision_follows_the_permission_and_not_the_clerk_role_a_clerk_who_is_also_a_nurse_gets_values()
    {
        var w = await WorldAsync();
        var reportId = await NeverLinkedAsync(w, "ZQU-1");
        var (both, _) = await LoginStaffAsync(w.Tenant, "test-user-61", "試験 職員61", Role.Clerk, Role.Nurse);
        AssertValuesReturned(await OkRawAsync(DetailAsync(both, reportId), "医事職員と看護師の兼務"), 3, "医事職員と看護師の兼務");
    }
}
