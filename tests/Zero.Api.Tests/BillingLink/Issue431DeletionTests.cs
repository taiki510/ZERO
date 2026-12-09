using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #431（BL-5）の受入試験：中途データの削除（設計メモ billing-link-m3.md 12.4 の「削除」・削除の結果・削除の照会。M3B-19 の API の部分）。受入条件3（REQ-505 の2）、HZ-111・HZ-107。
/// DB の制約の部分は <see cref="Issue431DatabaseTests"/>。
/// 並び：受ける状態（受理・警告つき受理・一部だけ登録）→ 受けない状態 → 二重（同じ鍵・別の鍵・同時）→ 結果ごとの扱い（相手にない・拒否・不明）と照会・送り直し。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue431DeletionTests : Issue431Base
{
    private async Task<(Ready431 R, string Md)> SentAsync(string? fault = null, params string[] expected)
    {
        var s = await SetUpReceptionAsync();
        var number = fault is null ? null : FaultNumber(s.Tenant.Id, fault, await DbTodayAsync());
        var r = await Ready431Async(setup: s, number: number);
        return (r, await SendMdIdAsync(r, expected));
    }

    // ======================= 受ける状態 =======================

    [Theory]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    [InlineData(null, "accepted")]
    [InlineData("MedicalDataAcceptedWithWarning", "accepted_with_warning")]
    [InlineData("MedicalDataPartialDrugsOnly", "partial")]
    public async Task M3B19_deleting_accepted_medical_data_adds_a_deletion_submission_on_the_ledger_and_removes_it_from_the_mock(string? fault, string status)
    {
        var (r, md) = await SentAsync(fault, status);
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
        var submissions = await SubmissionsAsync(r.S.Tenant);

        var response = await DeleteMdAsync(r, md);

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"削除が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(submissions + 1, await SubmissionsAsync(r.S.Tenant)); // 削除は新しい送信（台帳は追記だけ）
        var deletion = await DeletionOfAsync(md);
        Assert.NotNull(deletion);
        var row = (string?)await ScalarAdminAsync("""
            SELECT d.generation || '/' || d.target_kind || '/' || (d.encounter_id = m.encounter_id)::text || '/' || (d.patient_id = m.patient_id)::text
              || '/' || (d.visit_link_id = m.visit_link_id)::text || '/' || (d.external_patient_number = m.external_patient_number)::text
            FROM billing_link.submission d JOIN billing_link.submission m ON m.id = d.target_submission_id WHERE d.id = @d
            """, ("d", Guid.Parse(deletion!)));
        Assert.Equal("1/medical_data/true/true/true/true", row); // 消す中途データと同じ世代・受付・患者・鍵
        Assert.Equal(("send", "deleted"), await LastAttemptAsync(deletion));
        Assert.Equal(0, Md().LiveCount(r.S.Tenant.Id));
        Assert.Equal(1, CallsOf("DeleteMedicalDataAsync"));
        Assert.Equal("deleted", await DeletionStatusAsync(r)); // 「削除済み・送り直しが要る」
        Assert.Equal(1, await CountAuditAsync(r.S.Tenant, "billing_link.medical_data_deletion_requested", r.PatientId));

        // 明細の表は持たない（削除の送信に明細の行がない）
        Assert.Equal(0L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_drug_item WHERE submission_id = @d", ("d", Guid.Parse(deletion))));
        // 中途データの送信の行・結果は書き換えない（受理のまま。追記だけ）
        Assert.Equal(status, (string?)(await MdLedgerAsync(md))[0].Outcome);
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B19_a_receipt_system_clinic_deletes_its_own_medical_data_too()
    {
        // どちらの持ち主でも、ZERO が送った中途データは ZERO が消す（12.4・12.6 の「作った側が消す」）
        var r = await Ready431Async(ReceiptSystemOwner);
        var md = await SendMdIdAsync(r);

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);

        Assert.Equal("deleted", await DeletionStatusAsync(r));
        Assert.Equal(0, Md().LiveCount(r.S.Tenant.Id));
        Assert.Equal("receipt_system", (string?)await ScalarAdminAsync("SELECT owner FROM billing_link.submission WHERE id = @d", ("d", Guid.Parse((await DeletionOfAsync(md))!))));
    }

    // ======================= 受けない状態 =======================

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B19_deleting_unknown_medical_data_is_409_inquiry_required_and_nothing_is_written_or_asked()
    {
        var (r, md) = await SentAsync("MedicalDataStoredThenTimeout", "unknown");
        var before = await Written431Async(r.S.Tenant);

        await AssertStatusAsync(await DeleteMdAsync(r, md), HttpStatusCode.Conflict, "inquiry-required");

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("DeleteMedicalDataAsync"));
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));
    }

    [Theory]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    [InlineData("rejected")]
    [InlineData("not_found")]
    public async Task M3B19_deleting_medical_data_that_is_not_at_the_receipt_system_is_409_nothing_to_delete(string how)
    {
        Ready431 r;
        string md;
        if (how == "rejected")
        {
            var s = await SetUpReceptionAsync();
            r = await Ready431Async(setup: s);
            Respond("SubmitMedicalDataAsync", "Rejected", "90");
            md = await SendMdIdAsync(r, "rejected");
        }
        else
        {
            (r, md) = await SentAsync("MedicalDataLostTimeout", "unknown");
            Assert.Equal("not_submitted", Status(await InquireOkAsync(r.S.Clerk, r.AsVisit, md))); // 照会で見つからない（not_found）
        }

        var before = await Written431Async(r.S.Tenant);
        await AssertStatusAsync(await DeleteMdAsync(r, md), HttpStatusCode.Conflict, "nothing-to-delete");
        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("DeleteMedicalDataAsync"));
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B19_a_visit_submission_or_an_older_generation_cannot_be_deleted_and_nothing_is_written()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        var before = await Written431Async(r.S.Tenant);

        // 来院の送信を指した削除（中途データの送信でない）
        var visit = await DeleteMdAsync(r, r.R.VisitSubmissionId!);
        Assert.True(visit.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound, $"来院の送信の削除が {(int)visit.StatusCode}");
        Assert.Equal(before, await Written431Async(r.S.Tenant));

        // 新しい世代の後に、前の世代を消そうとする（最大の世代でない）
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        Assert.Equal("accepted", Status(await StateAsync(await ReplaceMdAsync(r, md), HttpStatusCode.OK)));
        before = await Written431Async(r.S.Tenant);
        var calls = CallsOf("DeleteMedicalDataAsync");
        Assert.Equal(HttpStatusCode.Conflict, (await DeleteMdAsync(r, md)).StatusCode);
        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(calls, CallsOf("DeleteMedicalDataAsync"));
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id)); // 新しい世代は消えていない
    }

    // ======================= 二重 =======================

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B19_the_same_key_returns_the_current_state_without_asking_again_and_another_key_is_409_already_deleting()
    {
        var (r, md) = await SentAsync();
        var key = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md, key)).StatusCode);
        var before = await Written431Async(r.S.Tenant);

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md, key)).StatusCode);
        await AssertStatusAsync(await DeleteMdAsync(r, md), HttpStatusCode.Conflict, "already-deleting");

        Assert.Equal(before, await Written431Async(r.S.Tenant));
        Assert.Equal(1, CallsOf("DeleteMedicalDataAsync"));
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B19_two_simultaneous_deletions_with_different_keys_make_exactly_one_deletion_submission()
    {
        var (r, md) = await SentAsync();
        var a = DeleteMdAsync(r, md);
        var b = DeleteMdAsync(r, md);
        var codes = (await Task.WhenAll(a, b)).Select(x => x.StatusCode).Order().ToArray();

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], codes);
        Assert.Equal(1L, await KindCountAsync(r.S.Tenant, "medical_data_deletion"));
        Assert.Equal(1, CallsOf("DeleteMedicalDataAsync"));
    }

    // ======================= 結果ごとの扱い =======================

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B19_not_found_at_the_receipt_system_reads_as_deleted()
    {
        // 相手で先に消されていた（NotFound）。送り直しの送る前の確かめが残りを数えるので、削除済みと読んでよい（12.4 の表）
        var (r, md) = await SentAsync();
        Respond("DeleteMedicalDataAsync", "NotFound");

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);

        Assert.Equal(("send", "deleted"), await LastAttemptAsync((await DeletionOfAsync(md))!));
        Assert.Equal("deleted", await DeletionStatusAsync(r));
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B19_an_unknown_deletion_that_did_reach_is_found_deleted_by_the_inquiry()
    {
        var (r, md) = await SentAsync();
        ForwardThenRespond("DeleteMedicalDataAsync", "Unknown", "Timeout", null);

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var deletion = (await DeletionOfAsync(md))!;
        Assert.Equal(("send", "unknown"), await LastAttemptAsync(deletion));
        Assert.Equal("unknown", await DeletionStatusAsync(r)); // 「削除の結果が不明」

        // 不明のまま新しい世代は送れない
        await AssertStatusAsync(await ReplaceMdAsync(r, md), HttpStatusCode.Conflict, "replace-not-allowed");

        Assert.Equal(HttpStatusCode.OK, (await InquireAsync(r.S.Clerk, deletion, r.PatientId, r.EncounterId)).StatusCode);
        Assert.Equal(("inquire", "deleted"), await LastAttemptAsync(deletion)); // found・not_found を使い回さない
        Assert.Equal("deleted", await DeletionStatusAsync(r));
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B19_an_unknown_deletion_that_did_not_reach_is_still_present_by_the_inquiry_and_the_resend_deletes_it()
    {
        var (r, md) = await SentAsync();
        Respond("DeleteMedicalDataAsync", "Unknown", "Timeout", null);

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var deletion = (await DeletionOfAsync(md))!;
        Assert.Equal(1, Md().LiveCount(r.S.Tenant.Id));

        Assert.Equal(HttpStatusCode.OK, (await InquireAsync(r.S.Clerk, deletion, r.PatientId, r.EncounterId)).StatusCode);
        Assert.Equal(("inquire", "still_present"), await LastAttemptAsync(deletion));
        Assert.Equal("still_present", await DeletionStatusAsync(r));
        await AssertStatusAsync(await ReplaceMdAsync(r, md), HttpStatusCode.Conflict, "replace-not-allowed"); // まだ相手に残っている

        Assert.Equal(HttpStatusCode.OK, (await ResendAsync(r.S.Clerk, deletion, r.PatientId, r.EncounterId)).StatusCode);
        Assert.Equal(("send", "deleted"), await LastAttemptAsync(deletion));
        Assert.Equal(0, Md().LiveCount(r.S.Tenant.Id));
        Assert.Equal(1L, await KindCountAsync(r.S.Tenant, "medical_data_deletion")); // 試行を増やす（削除の送信は1つ）
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B19_a_deletion_not_delivered_can_be_resent_and_the_state_is_written_apart_from_rejected()
    {
        var (r, md) = await SentAsync();
        Respond("DeleteMedicalDataAsync", "NotDelivered");

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        var deletion = (await DeletionOfAsync(md))!;
        var status = await DeletionStatusAsync(r);
        Assert.NotNull(status);
        Assert.NotEqual("rejected", status); // 「レセコンで訂正が要る」と書き分ける（12.6 の最後の表の注）
        Assert.NotEqual("deleted", status);

        Assert.Equal(HttpStatusCode.OK, (await ResendAsync(r.S.Clerk, deletion, r.PatientId, r.EncounterId)).StatusCode);
        Assert.Equal("deleted", await DeletionStatusAsync(r));
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B19_the_medical_data_state_after_deletion_says_resend_is_needed_and_partial_leads_to_deletion_then_a_new_generation()
    {
        // 「一部だけ登録」からの道は、削除 → 新しい世代（BL-4 メモ 6.3 の最後の項）
        var (r, md) = await SentAsync("MedicalDataPartialDrugsOnly", "partial");
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        Assert.Equal("deleted", await DeletionStatusAsync(r));

        // 「一部だけ」の故障は患者番号に付くので、新しい世代も一部だけになりうる。ここでは世代が作られ、前の世代を指すことまでを見る
        var replaced = await ReplaceMdAsync(r, md);
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var generations = await MdGenerationsAsync(r.EncounterId);
        Assert.Equal(2, generations.Count);
        Assert.Equal(md, (string?)await ScalarAdminAsync("SELECT previous_generation_id::text FROM billing_link.submission WHERE id = @s", ("s", Guid.Parse(generations[1]))));
        Assert.Null(await DeletionStatusAsync(r)); // 新しい世代にはまだ削除がない
    }
}
