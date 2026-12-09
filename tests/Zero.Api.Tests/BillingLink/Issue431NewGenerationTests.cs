using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #431（BL-5）の受入試験：確定し直した内容の送り直し（新しい世代）と、同じ世代の送り直しの確かめ（設計メモ billing-link-m3.md 12.4 の「送り直し」「同じ世代の送り直しに足す確かめ」。M3B-20）。
/// 受入条件3（REQ-505 の2）、HZ-111・HZ-107。DB の世代の外部キーは <see cref="Issue431DatabaseTests"/>。
/// 並び：削除の後の新しい世代 → 作れない場合 → レセコンにない世代からの新しい世代 → 同じ世代の送り直し → 削除を受理と読んだのに相手に残っている → 二重。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue431NewGenerationTests : Issue431Base
{
    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B20_after_deletion_the_new_generation_rereads_the_prescriptions_and_is_accepted_as_generation_2_pointing_at_generation_1()
    {
        var r = await Ready431Async(prescriptions: m => [[OnceLine(m, 1)], [PrnLine(m, 1)]]);
        var md = await SendMdIdAsync(r);
        var oldItems = (await DrugItemRowsAsync(r.EncounterId)).Select(i => i.VersionId).ToHashSet();
        var newVersion = await AddPrescriptionVersionAsync(r.R.Prescriptions[0].VersionId);
        await CorrectRecordAsync(r, r.RecordVersionId);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var countBefore = (int?)await ScalarAdminAsync("SELECT record_change_count FROM billing_link.submission WHERE id = @s", ("s", Guid.Parse(md)));

        var state = await StateAsync(await ReplaceMdAsync(r, md), HttpStatusCode.OK);

        Assert.Equal("accepted", Status(state));
        var generations = await MdGenerationsAsync(r.EncounterId);
        Assert.Equal(2, generations.Count);
        var g2 = generations[1];
        Assert.Equal(g2, SubmissionIdOf(state));
        Assert.Equal($"2/{md}", (string?)await ScalarAdminAsync("SELECT generation || '/' || previous_generation_id::text FROM billing_link.submission WHERE id = @s", ("s", Guid.Parse(g2))));
        // 処方を読み直した明細（新しい版を指し、古い版を指さない）
        var g2Versions = (await AdminCountAsync("SELECT count(*) FROM billing_link.submission_drug_item WHERE submission_id = @s AND prescription_version_id = @v",
            ("s", Guid.Parse(g2)), ("v", Guid.Parse(newVersion))));
        Assert.Equal(1L, g2Versions);
        Assert.Equal(0L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_drug_item WHERE submission_id = @s AND prescription_version_id = @v",
            ("s", Guid.Parse(g2)), ("v", Guid.Parse(r.R.Prescriptions[0].VersionId))));
        Assert.Contains(Guid.Parse(r.R.Prescriptions[0].VersionId), oldItems); // 前の世代の明細はそのまま（追記だけ）
        // 記録の数も読み直す（訂正で1つ増えた）
        Assert.Equal(countBefore + 1, (int?)await ScalarAdminAsync("SELECT record_change_count FROM billing_link.submission WHERE id = @s", ("s", Guid.Parse(g2))));
        // 模擬の相手には新しい世代だけが生きている
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
        AssertParts(await ChangedPartsAsync(r), "新しい世代の受理の後");
        Assert.Equal("accepted", await ListedMdStatusAsync(r.S.Clerk, r.EncounterId)); // 中途データの状態は最大の世代で決まる
    }

    // ======================= 作れない場合 =======================

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B20_a_new_generation_before_deletion_is_409_replace_not_allowed_and_nothing_is_sent()
    {
        // 削除していない受理済みの中途データがあるのに送ると、レセコンで二重の会計になる
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        await CorrectRecordAsync(r, r.RecordVersionId);
        var before = await Written431Async(r.S.Tenant);
        var calls = CallsOf("SubmitMedicalDataAsync");

        await AssertStatusAsync(await ReplaceMdAsync(r, md), HttpStatusCode.Conflict, "replace-not-allowed");

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(calls, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
    }

    [Theory]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    [InlineData("MedicalDataStoredThenTimeout")]
    [InlineData("MedicalDataPartialDrugsOnly")]
    public async Task M3B20_a_new_generation_over_unknown_or_partial_without_deletion_is_409_replace_not_allowed(string fault)
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, number: FaultNumber(s.Tenant.Id, fault, await DbTodayAsync()));
        var md = await SendMdIdAsync(r, "unknown", "partial");
        await CorrectRecordAsync(r, r.RecordVersionId);
        var before = await Written431Async(r.S.Tenant);

        await AssertStatusAsync(await ReplaceMdAsync(r, md), HttpStatusCode.Conflict, "replace-not-allowed");

        Assert.Equal(before, await Written431Async(r.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B20_replacing_a_generation_that_is_not_the_latest_is_409_not_latest_generation()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        Assert.Equal("accepted", Status(await StateAsync(await ReplaceMdAsync(r, md), HttpStatusCode.OK)));
        var g2 = (await MdGenerationsAsync(r.EncounterId))[1];
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, g2)).StatusCode);
        var before = await Written431Async(r.S.Tenant);

        await AssertStatusAsync(await ReplaceMdAsync(r, md), HttpStatusCode.Conflict, "not-latest-generation");

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal("accepted", Status(await StateAsync(await ReplaceMdAsync(r, g2), HttpStatusCode.OK))); // 最新を指せば3つ目の世代
        Assert.Equal(3, (await MdGenerationsAsync(r.EncounterId)).Count);
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B20_a_replacement_pointing_at_another_encounters_submission_is_rejected_and_nothing_is_written()
    {
        var a = await Ready431Async();
        var mdA = await SendMdIdAsync(a);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(a, mdA)).StatusCode);
        var b = await Ready431Async(setup: a.S, masters: a.R.M, person: 2);
        var mdB = await SendMdIdAsync(b);
        var before = await Written431Async(a.S.Tenant);

        // b の受付に、a の（削除済みの）世代を指して送る
        var response = await ReplaceMdAsync(b, mdA);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(before, await Written431Async(a.S.Tenant));
        Assert.Single(await MdGenerationsAsync(b.EncounterId));
        _ = mdB;
    }

    // ======================= レセコンにない世代からの新しい世代（12.4 の(b)） =======================

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B20_a_rejected_generation_gets_a_new_generation_only_after_its_contents_changed()
    {
        var r = await Ready431Async();
        Respond("SubmitMedicalDataAsync", "Rejected", "90");
        var md = await SendMdIdAsync(r, "rejected");

        // 中身が同じなら新しい世代にしない（同じ世代の送り直しで足りる）
        await AssertStatusAsync(await ReplaceMdAsync(r, md), HttpStatusCode.Conflict, "replace-not-allowed");
        Assert.Single(await MdGenerationsAsync(r.EncounterId));

        await AddPrescriptionVersionAsync(r.R.Prescriptions[0].VersionId);
        var state = await StateAsync(await ReplaceMdAsync(r, md), HttpStatusCode.OK);

        Assert.Equal("accepted", Status(state));
        Assert.Equal(2, (await MdGenerationsAsync(r.EncounterId)).Count);
        Assert.Null(await DeletionOfAsync(md)); // レセコンにない世代は削除しない
    }

    // ======================= 同じ世代の送り直し（HZ-111） =======================

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B20_resending_the_same_generation_after_the_contents_changed_is_409_source_changed_since_submission_and_does_not_reach_the_mock()
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, number: FaultNumber(s.Tenant.Id, "MedicalDataLostTimeout", await DbTodayAsync()));
        var md = await SendMdIdAsync(r, "unknown");
        Assert.Equal("not_submitted", Status(await InquireOkAsync(s.Clerk, r.AsVisit, md)));
        await AddPrescriptionVersionAsync(r.R.Prescriptions[0].VersionId);
        var before = await Written431Async(s.Tenant);
        var calls = CallsOf("SubmitMedicalDataAsync");

        await AssertStatusAsync(await ResendAsync(s.Clerk, md, r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "source-changed-since-submission");

        Assert.Equal(before, await Written431Async(s.Tenant));
        Assert.Equal(calls, CallsOf("SubmitMedicalDataAsync")); // 古い明細を送らない
        Assert.Equal(0, Md().LiveCount(s.Tenant.Id));

        // 照会は止めない（中身を送らない）。新しい世代の送り直しへ進める
        Assert.Equal(HttpStatusCode.OK, (await InquireAsync(s.Clerk, md, r.PatientId, r.EncounterId)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B20_a_record_correction_also_blocks_resending_the_same_generation()
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, number: FaultNumber(s.Tenant.Id, "MedicalDataLostTimeout", await DbTodayAsync()));
        var md = await SendMdIdAsync(r, "unknown");
        Assert.Equal("not_submitted", Status(await InquireOkAsync(s.Clerk, r.AsVisit, md)));
        await CorrectRecordAsync(r, r.RecordVersionId);

        await AssertStatusAsync(await ResendAsync(s.Clerk, md, r.PatientId, r.EncounterId), HttpStatusCode.Conflict, "source-changed-since-submission");
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B20_resending_the_same_generation_without_changes_still_works()
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, number: FaultNumber(s.Tenant.Id, "MedicalDataLostTimeout", await DbTodayAsync()));
        var md = await SendMdIdAsync(r, "unknown");
        Assert.Equal("not_submitted", Status(await InquireOkAsync(s.Clerk, r.AsVisit, md)));

        Assert.Equal("accepted", Status(await ResendOkAsync(s.Clerk, r.AsVisit, md)));
    }

    // ======================= 削除を受理と読んだのに相手に残っている（HZ-107） =======================

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B20_when_a_deletion_read_as_deleted_left_the_data_at_the_receipt_system_the_new_generation_is_409_receipt_medical_data_exists()
    {
        // 送る前の確かめは、削除済みの世代の識別子を除かずに数える（除くと二重に送る）
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        Respond("DeleteMedicalDataAsync", "Deleted"); // 相手に届けずに Deleted を返す（相手には残る）
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        Assert.Equal("deleted", await DeletionStatusAsync(r));
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
        var before = await Written431Async(r.S.Tenant);
        var calls = CallsOf("SubmitMedicalDataAsync");

        await AssertStatusAsync(await ReplaceMdAsync(r, md), HttpStatusCode.Conflict, "receipt-medical-data-exists");

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(calls, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
    }

    // ======================= 二重 =======================

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B20_the_same_key_twice_returns_the_current_state_and_another_key_after_it_is_409()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var key = Guid.NewGuid();
        Assert.Equal("accepted", Status(await StateAsync(await ReplaceMdAsync(r, md, key), HttpStatusCode.OK)));
        var before = await Written431Async(r.S.Tenant);

        Assert.Equal(HttpStatusCode.OK, (await ReplaceMdAsync(r, md, key)).StatusCode); // 同じ鍵は今の状態
        Assert.Equal(HttpStatusCode.Conflict, (await ReplaceMdAsync(r, md)).StatusCode); // 別の鍵：md はもう最新でない

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(2, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B20_two_simultaneous_replacements_with_different_keys_make_one_new_generation()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);

        var codes = (await Task.WhenAll(ReplaceMdAsync(r, md), ReplaceMdAsync(r, md))).Select(x => x.StatusCode).Order().ToArray();

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], codes);
        Assert.Equal(2, (await MdGenerationsAsync(r.EncounterId)).Count);
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
        Assert.Equal(2, CallsOf("SubmitMedicalDataAsync")); // 1つ目の世代と、新しい世代の1回だけ
    }
}
