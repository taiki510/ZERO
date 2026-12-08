using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #429（BL-3）の受入試験：receipt_system の医療機関の、レセコンの受付の一覧と、既存の ZERO の受付への結び付け
/// （設計メモ 6.4・6.4.2。受入条件4・6・8、M3B-07・M3B-12、HZ-106・HZ-107・HZ-108）。
/// 並び：正常（一覧・結び付け・冪等）→ 入力が不正（identityConfirmed）→ 別の患者（record-context-mismatch・識別情報が合わない）→ 内容が合わない（mismatch）
/// → 二重（同じ受付・同じレセコンの受付）→ 取り消した受付 → 一覧の日付・故障・別の医療機関。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue429LinkTests : Issue429Base
{
    private sealed record Ready(Setup S, Person429 P, string Number, DateOnly Today, string EncounterId, string VisitRef);

    /// <summary>receipt_system の医療機関に、患者 P（番号 N を対応づけ）、今日の内科の受付 E、レセコンの側の受付 R（N・今日・01・D0001・P と同じ識別情報）を用意する。</summary>
    private async Task<Ready> ReadyAsync(string physician = "D0001", string department = "01")
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var today = await DbTodayAsync();
        var e = await EncounterAsync(s, p.PatientId);
        var visitRef = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate, department, physician);
        return new Ready(s, p, number, today, e, visitRef);
    }

    // ======================= 正常 =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-108")]
    public async Task AC4_AC6_the_list_shows_both_identities_with_match_and_linking_makes_one_receipt_system_link_returns_the_patient_and_is_audited()
    {
        var r = await ReadyAsync();

        var item = ItemOf(await ReceiptItemsOkAsync(r.S.Clerk, r.Today), r.VisitRef);
        Assert.Equal("match", (string?)item["identityMatch"]);
        Assert.Equal(r.P.PatientId, (string?)item["zeroPatient"]?["patientId"]);
        Assert.Null((string?)item["linkedEncounterId"]);
        var text = item.ToJsonString();
        Assert.Contains(r.P.NameKana, text, StringComparison.Ordinal); // 2つの識別情報を並べて示す（レセコンの側と ZERO の側）
        // 6.2・6.4：相手の側の患者番号・氏名カナ・生年月日はログに出さない（一覧の成功の経路）
        AssertNoWordInLogs(r.Number, r.P.NameKana, r.P.BirthDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));

        var body = await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef), HttpStatusCode.OK);
        Assert.Equal(r.P.PatientId, (string?)body!["patient"]?["patientId"]);
        Assert.Equal(r.P.ZeroNumber, (string?)body["patient"]?["patientNumber"]);
        Assert.False((bool?)body["physicianDiffers"] ?? true);

        var link = await VisitLinkRowAsync(r.EncounterId);
        Assert.NotNull(link);
        Assert.Equal("receipt_system", (string?)link!["owner"]);
        Assert.Null(link["source_attempt_id"]);
        Assert.Equal(Guid.Parse(r.P.PatientId), (Guid)link["patient_id"]!);
        Assert.Equal(r.Number, (string?)link["external_patient_number"]);
        Assert.Equal("01", (string?)link["receipt_department_code"]);
        Assert.Equal(r.VisitRef, (string?)link["external_visit_ref"]);
        Assert.Equal(1, await CountAuditAsync(r.S.Tenant, "billing_link.receipt_visit_linked", r.P.PatientId));

        Assert.Equal(r.EncounterId, (string?)ItemOf(await ReceiptItemsOkAsync(r.S.Clerk, r.Today), r.VisitRef)["linkedEncounterId"]);
        // 結び付けた受付は来院を送らない
        await AssertStatusAsync(await SubmitAsync(r.S.Clerk, r.EncounterId, r.P.PatientId), HttpStatusCode.Conflict, "visit-registration-not-used");
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    public async Task AC8_linking_the_same_receipt_visit_to_the_same_encounter_again_is_200_with_nothing_added()
    {
        var r = await ReadyAsync();
        await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef), HttpStatusCode.OK);
        var again = await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef), HttpStatusCode.OK);
        Assert.Equal(r.P.PatientId, (string?)again!["patient"]?["patientId"]);
        Assert.Equal(1, await VisitLinksAsync(r.S.Tenant));
        Assert.Equal(1, await CountAuditAsync(r.S.Tenant, "billing_link.receipt_visit_linked", r.P.PatientId));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-106")]
    public async Task AC4_a_different_physician_does_not_stop_the_link_but_is_shown()
    {
        var r = await ReadyAsync(physician: "D0002");
        var body = await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef), HttpStatusCode.OK);
        Assert.True((bool?)body!["physicianDiffers"]);
        Assert.Equal(1, await VisitLinksAsync(r.S.Tenant));
    }

    // ======================= 入力が不正 =======================

    [Theory]
    [Trait("Req", "REQ-103-7")]
    [Trait("Hazard", "HZ-108")]
    [InlineData(null)]
    [InlineData(false)]
    public async Task M3B12_a_link_without_identity_confirmed_true_is_400_and_nothing_is_written(bool? confirmed)
    {
        var r = await ReadyAsync();
        var before = await WrittenAsync(r.S.Tenant);
        await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef, confirmed), HttpStatusCode.BadRequest);
        Assert.Equal(before, await WrittenAsync(r.S.Tenant));
    }

    // ======================= 別の患者 =======================

    [Fact]
    [Trait("Req", "REQ-103-7")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B12_a_link_whose_body_patient_is_not_the_patient_of_the_encounter_is_409_record_context_mismatch()
    {
        var r = await ReadyAsync();
        var other = await PatientAsync(r.S, 2, NewNumber());
        await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, r.EncounterId, other.PatientId, r.Today, r.VisitRef), HttpStatusCode.Conflict, "record-context-mismatch");
        Assert.Equal(0, await VisitLinksAsync(r.S.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-103-7")]
    [Trait("Hazard", "HZ-108")]
    [Trait("Hazard", "HZ-106")]
    [InlineData("kana", "mismatch")]
    [InlineData("birth", "mismatch")]
    [InlineData("missing", "not_comparable")]
    [InlineData("kana-missing", "not_comparable")]
    [InlineData("birth-missing", "not_comparable")]
    public async Task M3B12_a_wrong_patient_link_whose_receipt_identity_differs_or_cannot_be_compared_stops_the_link_with_409_identity_mismatch_and_is_audited(string variant, string expectedMatch)
    {
        // 誤った患者の対応（別人のレセコンの患者番号）を入れた患者：レセコンの受付の識別情報が ZERO の患者と合わない
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var today = await DbTodayAsync();
        var e = await EncounterAsync(s, p.PatientId);
        var (kana, birth) = variant switch
        {
            "kana" => ("ベツジン　ハナコ", (DateOnly?)p.BirthDate),
            "birth" => (p.NameKana, (DateOnly?)p.BirthDate.AddYears(-3)),
            "kana-missing" => (null, (DateOnly?)p.BirthDate),
            "birth-missing" => (p.NameKana, null),
            _ => ((string?)null, (DateOnly?)null),
        };
        var visitRef = ReceiptSide(s.Tenant.Id, number, today, kana, birth);

        Assert.Equal(expectedMatch, (string?)ItemOf(await ReceiptItemsOkAsync(s.Clerk, today), visitRef)["identityMatch"]);
        var auditBefore = await AuditRowsOfPatientAsync(s.Tenant, p.PatientId);
        // 職員の確かめ（identityConfirmed: true）でも越えられない
        await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e, p.PatientId, today, visitRef), HttpStatusCode.Conflict, "receipt-patient-identity-mismatch");
        Assert.Equal(0, await VisitLinksAsync(s.Tenant));
        Assert.True(await AuditRowsOfPatientAsync(s.Tenant, p.PatientId) > auditBefore, "止めた 409 も患者IDつきで監査に残す（6.4）");
        // 6.2：食い違いの原因を調べやすくするために、相手の識別情報をログに出さない
        AssertNoWordInLogs(number, "ベツジン", "ハナコ", p.BirthDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), p.BirthDate.AddYears(-3).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    [Trait("Req", "REQ-103-7")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B12_the_kana_is_compared_by_the_reading_key_so_spacing_and_width_differences_still_match()
    {
        // カナの読みの鍵（REQ-202 の3 の正規化）で比べる。区切りの空白の違いだけなら合う
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var today = await DbTodayAsync();
        var e = await EncounterAsync(s, p.PatientId);
        var visitRef = ReceiptSide(s.Tenant.Id, number, today, p.NameKana.Replace("　", " ", StringComparison.Ordinal), p.BirthDate);
        Assert.Equal("match", (string?)ItemOf(await ReceiptItemsOkAsync(s.Clerk, today), visitRef)["identityMatch"]);
        await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e, p.PatientId, today, visitRef), HttpStatusCode.OK);
    }

    [Fact]
    [Trait("Req", "REQ-103-7")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B12_the_server_reads_the_identity_again_from_the_other_side_and_does_not_trust_the_list_the_screen_saw()
    {
        // 画面が一覧を見た後に、レセコンの側の受付が取り消されて別人の受付になった（同じ番号の取り違え）：サーバーは読み直して止める
        var r = await ReadyAsync();
        Assert.Equal("match", (string?)ItemOf(await ReceiptItemsOkAsync(r.S.Clerk, r.Today), r.VisitRef)["identityMatch"]);
        Means().CancelReceiptSide(r.S.Tenant.Id, r.VisitRef);
        await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef), HttpStatusCode.Conflict);
        Assert.Equal(0, await VisitLinksAsync(r.S.Tenant));
    }

    // ======================= 内容が合わない（M3B-07） =======================

    [Theory]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-107")]
    [InlineData("department")]
    [InlineData("number")]
    [InlineData("date")]
    public async Task M3B07_a_receipt_visit_whose_patient_number_service_date_or_department_differs_is_409_receipt_visit_mismatch(string variant)
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var today = await DbTodayAsync();
        var e = await EncounterAsync(s, p.PatientId); // 内科（01）
        var (visitNumber, date, department) = variant switch
        {
            "department" => (number, today, "03"),
            "number" => (NewNumber(), today, "01"), // 識別情報は同じでも、患者番号が患者の対応と違う
            _ => (number, today.AddDays(-1), "01"),
        };
        var visitRef = ReceiptSide(s.Tenant.Id, visitNumber, date, p.NameKana, p.BirthDate, department);

        await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e, p.PatientId, date, visitRef), HttpStatusCode.Conflict, "receipt-visit-mismatch");
        Assert.Equal(0, await VisitLinksAsync(s.Tenant));
    }

    // ======================= 二重（両向きの一意） =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B07_a_second_receipt_visit_cannot_be_linked_to_an_encounter_that_already_has_one_409_encounter_already_linked()
    {
        var r = await ReadyAsync();
        await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef), HttpStatusCode.OK);
        var second = ReceiptSide(r.S.Tenant.Id, r.Number, r.Today, r.P.NameKana, r.P.BirthDate, time: new TimeOnly(15, 0, 0));
        await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, r.EncounterId, r.P.PatientId, r.Today, second), HttpStatusCode.Conflict, "encounter-already-linked");
        Assert.Equal(1, await VisitLinksAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B07_one_receipt_visit_cannot_be_linked_to_a_second_encounter_409_receipt_visit_already_linked()
    {
        var r = await ReadyAsync();
        await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef), HttpStatusCode.OK);
        var e2 = await EncounterAsync(r.S, r.P.PatientId, sameDayReason: "同じ日の再診（試験）");
        await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, e2, r.P.PatientId, r.Today, r.VisitRef), HttpStatusCode.Conflict, "receipt-visit-already-linked");
        Assert.Equal(1, await VisitLinksAsync(r.S.Tenant));
        Assert.Equal(0, await VisitLinksOfAsync(e2));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B07_concurrent_links_of_one_receipt_visit_to_two_encounters_and_of_two_receipt_visits_to_one_encounter_leave_one_link_each()
    {
        var r = await ReadyAsync();
        var e2 = await EncounterAsync(r.S, r.P.PatientId, sameDayReason: "同じ日の再診（試験）");
        var both = await Task.WhenAll(
            LinkVisitAsync(r.S.Clerk, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef),
            LinkVisitAsync(r.S.Clerk, e2, r.P.PatientId, r.Today, r.VisitRef));
        Assert.Single(both, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Single(both, x => x.StatusCode == HttpStatusCode.Conflict); // 5xx にしない（一意制約の違反はやり直して 409）
        Assert.Equal(1, await VisitLinksAsync(r.S.Tenant));

        // 同じ受付（まだ結び付けのない e3）に、2つのレセコンの受付を同時に
        var p3 = await PatientAsync(r.S, 3, NewNumber());
        var number3 = (string)(await ScalarAdminAsync("SELECT external_patient_number FROM billing_link.patient_link_current WHERE patient_id = @p", ("p", Guid.Parse(p3.PatientId))))!;
        var e3 = await EncounterAsync(r.S, p3.PatientId);
        var a = ReceiptSide(r.S.Tenant.Id, number3, r.Today, p3.NameKana, p3.BirthDate, time: new TimeOnly(9, 0, 0));
        var b = ReceiptSide(r.S.Tenant.Id, number3, r.Today, p3.NameKana, p3.BirthDate, time: new TimeOnly(9, 5, 0));
        var pair = await Task.WhenAll(
            LinkVisitAsync(r.S.Clerk, e3, p3.PatientId, r.Today, a),
            LinkVisitAsync(r.S.Clerk, e3, p3.PatientId, r.Today, b));
        Assert.Single(pair, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Single(pair, x => x.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal(1, await VisitLinksOfAsync(e3));
    }

    // ======================= 取り消した受付・状態 =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    public async Task AC4_a_cancelled_encounter_cannot_be_linked_409_encounter_cancelled()
    {
        var r = await ReadyAsync();
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(r.S.Clerk, r.EncounterId, r.P.PatientId, "試験の取消")).StatusCode);
        await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef), HttpStatusCode.Conflict, "encounter-cancelled");
        Assert.Equal(0, await VisitLinksAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    public async Task AC4_a_receipt_visit_cancelled_on_the_other_side_disappears_from_the_list_and_cannot_be_linked()
    {
        var r = await ReadyAsync();
        Means().CancelReceiptSide(r.S.Tenant.Id, r.VisitRef);
        Assert.DoesNotContain(await ReceiptItemsOkAsync(r.S.Clerk, r.Today), i => (string?)i!["externalVisitRef"] == r.VisitRef);
        await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef), HttpStatusCode.Conflict);
        Assert.Equal(0, await VisitLinksAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    public async Task AC4_a_link_to_an_encounter_of_another_clinic_is_404_and_nothing_is_written_in_either_clinic()
    {
        var r = await ReadyAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await SetOwnerAsync(b, ReceiptSystemOwner);
        var response = await LinkVisitAsync(b.Clerk, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await VisitLinksAsync(r.S.Tenant));
        Assert.Equal(0, await VisitLinksAsync(b.Tenant));
    }

    // ======================= 一覧の日付・故障・別の医療機関 =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    public async Task AC4_the_list_takes_today_and_past_days_a_future_day_is_400_and_a_list_failure_is_503_not_an_empty_list()
    {
        var r = await ReadyAsync();
        Assert.Single(await ReceiptItemsOkAsync(r.S.Clerk, r.Today));
        Assert.Empty(await ReceiptItemsOkAsync(r.S.Clerk, r.Today.AddDays(-1)));
        Assert.Equal(HttpStatusCode.BadRequest, (await ListReceiptVisitsAsync(r.S.Clerk, r.Today.AddDays(1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await r.S.Clerk.GetAsync($"{ReceiptVisits}?date=2026-13-40")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await r.S.Clerk.GetAsync(ReceiptVisits)).StatusCode);

        FailVisitList(r.S.Tenant.Id, r.Today);
        await AssertStatusAsync(await ListReceiptVisitsAsync(r.S.Clerk, r.Today), HttpStatusCode.ServiceUnavailable, "receipt-visit-list-unavailable");
        await AssertStatusAsync(await LinkVisitAsync(r.S.Clerk, r.EncounterId, r.P.PatientId, r.Today, r.VisitRef), HttpStatusCode.ServiceUnavailable, "receipt-visit-list-unavailable");
        Assert.Equal(0, await VisitLinksAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-108")]
    public async Task AC4_the_list_of_one_clinic_does_not_show_the_receipt_visits_or_the_patients_of_another_clinic()
    {
        var r = await ReadyAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await SetOwnerAsync(b, ReceiptSystemOwner);
        var items = await ReceiptItemsOkAsync(b.Clerk, r.Today);
        Assert.Empty(items);
        Assert.DoesNotContain(r.P.NameKana, items.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-108")]
    public async Task AC4_a_receipt_visit_whose_patient_number_has_no_zero_patient_is_listed_without_a_zero_patient()
    {
        var r = await ReadyAsync();
        var unlinked = ReceiptSide(r.S.Tenant.Id, NewNumber(), r.Today, "シケン　ミタイオウ", new DateOnly(1975, 5, 5), time: new TimeOnly(10, 10, 0));
        var item = ItemOf(await ReceiptItemsOkAsync(r.S.Clerk, r.Today), unlinked);
        Assert.Null(item["zeroPatient"]);
        Assert.Equal("not_comparable", (string?)item["identityMatch"]);
    }
}