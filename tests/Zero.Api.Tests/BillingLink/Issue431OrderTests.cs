using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #431（BL-5）の受入試験：主な防御を、操作の順番を乱数で入れ替えても成り立つかで確かめる（design-and-verification.md 3.5。設計メモ billing-link-m3.md 12.3〜12.6）。
/// 守り：
/// J1 印は、送った時点の写しと今の中身が違うときだけ、違う部分に出る（HZ-111）。期待は試験の中の小さな模型（記録の数・処方の版の集まり・基準の写し）で決め、実装の読み方に頼らない。
/// J2 模擬の相手に生きている中途データは、削除していない最新の世代の分だけ（二重の会計にしない。HZ-107）。
/// J3 削除の送信は同じ受付・同じ世代の中途データだけを指し、2つ目以降の世代の前の世代は削除済み（12.4 の(a)）。
/// J4 取り違えた患者・別の医療機関の操作は何も書かない（HZ-106）。削除済みの世代（新しい世代を送る前）を指す「直した」は 409 で何も書かない（#431 のPMの記録）。
/// K1 zero の受付は、レセコンの受付が生きている間は ZERO で取消にならない（HZ-123・HZ-106）。取消の結果が cancelled ならレセコンの受付はない。
/// 乱数の種は 431・4310・43100（J）と 4311・43110・431100（K）。落ちたら種と操作の列（種類と受付の番号だけ。氏名などは出さない）を出す。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue431OrderTests : Issue431Base
{
    private sealed class Model(Ready431 r)
    {
        public Ready431 R { get; } = r;

        public string RecordVersion { get; set; } = r.RecordVersionId;

        public int Records { get; set; } = 1;

        public int BasisRecords { get; set; } = 1; // 来院の送信の写し

        public List<string> Rx { get; } = r.R.Prescriptions.Select(p => p.VersionId).ToList();

        public List<string> BasisRx { get; set; } = [];

        public string? LatestMd { get; set; }

        public bool Deleted { get; set; }

        public bool HasMd => LatestMd is not null;

        public string[] Expected()
        {
            var parts = new List<string>();
            if (HasMd && !Deleted && !Rx.Order(StringComparer.Ordinal).SequenceEqual(BasisRx.Order(StringComparer.Ordinal))) parts.Add("prescriptions");
            if (Records != BasisRecords) parts.Add("records");
            return parts.ToArray();
        }

        public void TakeBasis()
        {
            BasisRecords = Records;
            BasisRx = [.. Rx];
        }
    }

    [Theory]
    [Trait("Req", "REQ-505-1")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Hazard", "HZ-106")]
    [InlineData(431)]
    [InlineData(4310)]
    [InlineData(43100)]
    public async Task Order_corrections_prescription_changes_sends_deletions_new_generations_and_resolutions_in_any_order_keep_the_mark_and_ledger_guards(int seed)
    {
        var s = await SetUpReceptionAsync();
        var masters = await SeedMastersAsync(s.Tenant);
        var models = new List<Model>
        {
            new(await Ready431Async(setup: s, masters: masters, person: 1, prescriptions: m => [[OnceLine(m, 1)]])),
            new(await Ready431Async(setup: s, masters: masters, person: 2, prescriptions: m => [[TimedLine(m, 1)], [PrnLine(m, 1)]])),
        };
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var otherBefore = await Written431Async(other.Tenant);
        var random = new Random(seed);
        var log = new List<string>();

        for (var step = 0; step < 30; step++)
        {
            var i = random.Next(models.Count);
            var m = models[i];
            var j = models[(i + 1) % models.Count];
            var op = random.Next(8);
            var where = () => $"種 {seed}、操作 {string.Join(" ", log)}";
            HttpResponseMessage? response = null;
            switch (op)
            {
                case 0:
                    log.Add($"correct({i})");
                    m.RecordVersion = await CorrectRecordAsync(m.R, m.RecordVersion);
                    m.Records++;
                    break;
                case 1:
                    log.Add($"rx-version({i})");
                    var k = random.Next(m.Rx.Count);
                    m.Rx[k] = await AddPrescriptionVersionAsync(m.Rx[k]);
                    break;
                case 2:
                    log.Add($"send({i})");
                    response = await SendMdAsync(m.R.R);
                    if (!m.HasMd)
                    {
                        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{where()}：最初の中途データの送信が {(int)response.StatusCode}");
                        m.LatestMd = SubmissionIdOf(await StateAsync(response, HttpStatusCode.OK));
                        m.TakeBasis();
                    }

                    break;
                case 3:
                    if (!m.HasMd)
                    {
                        log.Add($"skip({i})");
                        continue;
                    }

                    log.Add($"delete({i})");
                    response = await DeleteMdAsync(m.R, m.LatestMd!);
                    if (m.Deleted) Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{where()}：2つ目の削除が {(int)response.StatusCode}");
                    else
                    {
                        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{where()}：削除が {(int)response.StatusCode}");
                        m.Deleted = true;
                    }

                    break;
                case 4:
                    if (!m.HasMd)
                    {
                        log.Add($"skip({i})");
                        continue;
                    }

                    log.Add($"replace({i})");
                    response = await ReplaceMdAsync(m.R, m.LatestMd!);
                    if (!m.Deleted) Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{where()}：削除していない世代の置き換えが {(int)response.StatusCode}");
                    else
                    {
                        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{where()}：削除の後の新しい世代が {(int)response.StatusCode}");
                        m.LatestMd = (await MdGenerationsAsync(m.R.EncounterId))[^1];
                        m.Deleted = false;
                        m.TakeBasis();
                    }

                    break;
                case 5:
                    log.Add($"fixed-at-receipt({i})");
                    var beforeFix = await Written431Async(s.Tenant);
                    response = await FixedAtReceiptAsync(m.R, m.LatestMd ?? m.R.R.VisitSubmissionId!);
                    if (m.Deleted)
                    {
                        // 削除済みの世代（今の R）を指す「直した」は受けない（#431 のPMの記録。12.5）。印は消さない
                        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{where()}：削除済みの世代への「直した」が {(int)response.StatusCode}");
                        Assert.True(beforeFix == await Written431Async(s.Tenant), $"{where()}：削除済みの世代への「直した」が何かを書いた");
                    }
                    else if (m.Expected().Length > 0)
                    {
                        Assert.True(response.IsSuccessStatusCode, $"{where()}：印のある受付への「直した」が {(int)response.StatusCode}");
                        m.TakeBasis();
                    }
                    else
                    {
                        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{where()}：印のない受付への「直した」が {(int)response.StatusCode}");
                    }

                    break;
                case 6:
                    if (!m.HasMd)
                    {
                        log.Add($"skip({i})");
                        continue;
                    }

                    log.Add($"swapped({i}<-{models.IndexOf(j)})");
                    var before = await Written431Async(s.Tenant);
                    response = random.Next(2) == 0
                        ? await DeleteMdAsync(s.Clerk, m.LatestMd!, j.R.PatientId, m.R.EncounterId)
                        : await ResolveAsync(s.Clerk, m.R.EncounterId, j.R.PatientId, "fixed_at_receipt", m.LatestMd);
                    Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{where()}：取り違えた患者の操作が {(int)response.StatusCode}");
                    Assert.True(before == await Written431Async(s.Tenant), $"{where()}：取り違えた患者の操作が何かを書いた");
                    break;
                default:
                    if (!m.HasMd)
                    {
                        log.Add($"skip({i})");
                        continue;
                    }

                    log.Add($"other-clinic({i})");
                    response = await DeleteMdAsync(other.Clerk, m.LatestMd!, m.R.PatientId, m.R.EncounterId);
                    Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{where()}：別の医療機関の削除が {(int)response.StatusCode}");
                    break;
            }

            if (response is not null) Assert.True((int)response.StatusCode < 500, $"{where()}：{(int)response.StatusCode}");

            // J1：印
            foreach (var model in models)
            {
                var actual = await ChangedPartsAsync(model.R);
                var expected = model.Expected();
                Assert.True(expected.Length == 0 ? actual is null : actual is not null && actual.SequenceEqual(expected.Order(StringComparer.Ordinal)),
                    $"{where()}：受付 {models.IndexOf(model)} の印が {Show(actual)}、期待 {Show(expected.Length == 0 ? null : expected.Order(StringComparer.Ordinal).ToArray())}");
            }

            // J2：生きている中途データ
            Assert.True(Md().LiveCount(s.Tenant.Id) == models.Count(x => x.HasMd && !x.Deleted), $"{where()}：模擬に生きている中途データの数が違う");

            // J3：台帳の削除と世代
            Assert.True(0 == await AdminCountAsync("""
                SELECT count(*) FROM billing_link.submission d JOIN billing_link.submission m ON m.id = d.target_submission_id
                WHERE d.tenant_id = @t AND d.kind = 'medical_data_deletion' AND (m.kind <> 'medical_data' OR m.encounter_id <> d.encounter_id OR m.generation <> d.generation)
                """, ("t", s.Tenant.Id)), $"{where()}：削除の送信が別の受付・別の世代を指す");
            Assert.True(0 == await AdminCountAsync("""
                SELECT count(*) FROM billing_link.submission g
                WHERE g.tenant_id = @t AND g.kind = 'medical_data' AND g.generation > 1 AND NOT EXISTS (
                  SELECT 1 FROM billing_link.submission d
                  JOIN billing_link.submission_attempt a ON a.tenant_id = d.tenant_id AND a.submission_id = d.id
                  JOIN billing_link.submission_attempt_result r ON r.tenant_id = a.tenant_id AND r.attempt_id = a.id
                  WHERE d.kind = 'medical_data_deletion' AND d.target_submission_id = g.previous_generation_id AND r.outcome = 'deleted')
                """, ("t", s.Tenant.Id)), $"{where()}：前の世代を削除せずに新しい世代がある");

            // J4：別の医療機関
            Assert.True(otherBefore == await Written431Async(other.Tenant), $"{where()}：別の医療機関に何かが書かれた");
        }
    }

    [Theory]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    [Trait("Hazard", "HZ-106")]
    [InlineData(4311)]
    [InlineData(43110)]
    [InlineData(431100)]
    public async Task Order_receipt_visit_cancellations_inquiries_resends_reception_cancels_and_hand_cancellations_in_any_order_never_cancel_a_zero_encounter_whose_receipt_visit_is_alive(int seed)
    {
        var s = await SetUpReceptionAsync();
        var masters = await SeedMastersAsync(s.Tenant);
        var encounters = new List<Ready431>();
        for (var n = 1; n <= 2; n++)
        {
            var r = await Ready431Async(setup: s, masters: masters, person: n, prescriptions: _ => [], withAppointment: true);
            await VoidRecordAsync(r, r.RecordVersionId);
            encounters.Add(r);
        }

        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var otherBefore = await Written431Async(other.Tenant);
        string[] outcomes = ["forward", "Rejected", "Unknown-reached", "Unknown-lost", "NotDelivered"];
        var random = new Random(seed);
        var log = new List<string>();

        for (var step = 0; step < 24; step++)
        {
            var i = random.Next(encounters.Count);
            var r = encounters[i];
            var where = () => $"種 {seed}、操作 {string.Join(" ", log)}";
            var cancellation = await CancellationOfAsync(r.EncounterId);
            var last = cancellation is null ? null : (await LastAttemptAsync(cancellation)).Outcome;
            var encounterCancelled = await EncounterStatusAsync(r.EncounterId) == "cancelled";
            void Script()
            {
                var pick = outcomes[random.Next(outcomes.Length)];
                log.Add($"[{pick}]");
                switch (pick)
                {
                    case "Rejected": Respond("CancelVisitAsync", "Rejected", "90"); break;
                    case "Unknown-reached": ForwardThenRespond("CancelVisitAsync", "Unknown", "Timeout", null); break;
                    case "Unknown-lost": Respond("CancelVisitAsync", "Unknown", "Timeout", null); break;
                    case "NotDelivered": Respond("CancelVisitAsync", "NotDelivered"); break;
                }
            }

            HttpResponseMessage response;
            switch (random.Next(6))
            {
                case 0:
                    log.Add($"cancel({i})");
                    if (cancellation is null && !encounterCancelled) Script();
                    response = await CancelReceiptVisitAsync(r);
                    break;
                case 1:
                    if (cancellation is null)
                    {
                        log.Add($"skip({i})");
                        continue;
                    }

                    log.Add($"inquire({i})");
                    response = await InquireAsync(s.Clerk, cancellation, r.PatientId, r.EncounterId);
                    break;
                case 2:
                    if (cancellation is null)
                    {
                        log.Add($"skip({i})");
                        continue;
                    }

                    log.Add($"resend({i})");
                    if (!encounterCancelled && last is "rejected" or "still_present" or "not_delivered") Script();
                    response = await ResendAsync(s.Clerk, cancellation, r.PatientId, r.EncounterId);
                    break;
                case 3:
                    log.Add($"reception-cancel({i})");
                    response = await CancelAsync(s.Clerk, r.EncounterId, r.PatientId, "架空の理由：別の患者で受け付けた");
                    break;
                case 4:
                    if (cancellation is null || encounterCancelled || last is not ("unknown" or "rejected" or "still_present" or "not_delivered"))
                    {
                        log.Add($"skip({i})");
                        continue;
                    }

                    {
                        // J4（取消）：取り違えた患者・受付は 409、別の医療機関は 404。部品を呼ばず、何も書かず、受付は取消にならない（12.6 の入口の照会・送り直し）
                        var o = encounters[(i + 1) % encounters.Count];
                        var how = random.Next(4);
                        var inquire = last == "unknown"; // 状態として受けられる操作で確かめる（状態の確かめと照らし合わせの順に頼らない）
                        log.Add($"{(inquire ? "inquire" : "resend")}-{how switch { 0 => "other-patient", 1 => "other-encounter", 2 => "other-clinic", _ => "other-clinic-without-appointment-manage" }}({i})");
                        var (browser, patient, encounter) = how switch
                        {
                            0 => (s.Clerk, o.PatientId, r.EncounterId),
                            1 => (s.Clerk, r.PatientId, o.EncounterId),
                            _ => (other.Clerk, r.PatientId, r.EncounterId),
                        };
                        if (how == 3) WithoutAppointmentManage.Add(other.ClerkStaffId);
                        var beforeSwap = await Written431Async(s.Tenant);
                        var calls = CallsOf("FindVisitAsync") + CallsOf("CancelVisitAsync");
                        response = inquire
                            ? await InquireAsync(browser, cancellation, patient, encounter)
                            : await ResendAsync(browser, cancellation, patient, encounter);
                        WithoutAppointmentManage.Remove(other.ClerkStaffId);
                        var expectedStatus = how < 2 ? HttpStatusCode.Conflict : HttpStatusCode.NotFound;
                        Assert.True(response.StatusCode == expectedStatus, $"{where()}：取り違え・別の医療機関の取消の照会・送り直しが {(int)response.StatusCode}");
                        Assert.True(beforeSwap == await Written431Async(s.Tenant), $"{where()}：取り違え・別の医療機関の取消の照会・送り直しが何かを書いた");
                        Assert.True(calls == CallsOf("FindVisitAsync") + CallsOf("CancelVisitAsync"), $"{where()}：取り違え・別の医療機関の取消の照会・送り直しが部品を呼んだ");
                        Assert.True(otherBefore == await Written431Async(other.Tenant), $"{where()}：別の医療機関に何かが書かれた");
                    }

                    break;
                default:
                    log.Add($"hand-cancel-at-receipt({i})");
                    if (await ReceiptVisitAliveAsync(r)) Means().CancelReceiptSide(s.Tenant.Id, (string)(await VisitLinkRowAsync(r.EncounterId))!["external_visit_ref"]!);
                    continue;
            }

            Assert.True((int)response.StatusCode < 500, $"{where()}：{(int)response.StatusCode}");

            // K1：ZERO で取消なら、レセコンの受付はない。取消の結果が cancelled なら、レセコンの受付はない
            foreach (var e in encounters)
            {
                var alive = await ReceiptVisitAliveAsync(e);
                var cancelled = await EncounterStatusAsync(e.EncounterId) == "cancelled";
                Assert.False(cancelled && alive, $"{where()}：受付 {encounters.IndexOf(e)} は ZERO で取消なのに、レセコンの受付が生きている");
                var id = await CancellationOfAsync(e.EncounterId);
                var hasCancelledResult = id is not null && (await MdLedgerAsync(id)).Any(x => x.Outcome == "cancelled");
                Assert.True(!hasCancelledResult || !alive, $"{where()}：受付 {encounters.IndexOf(e)} の取消の結果が cancelled なのに、レセコンの受付が生きている");
                Assert.True(!cancelled || hasCancelledResult, $"{where()}：受付 {encounters.IndexOf(e)} は、取消の結果なしに ZERO で取消になった");
            }
        }

        // どの順番の後でも、受付を閉じられる（拒まれた・届かなかった・不明の後に先へ進む道がある。#474 の臨床安全の推奨1）：
        // 職員がレセコンの側で受付を取り消し、ZERO から取消の口・照会・送り直しのどれかで確かめると、ZERO の受付も取消になる
        ClearScripts();
        foreach (var e in encounters)
        {
            var where = $"種 {seed}、操作 {string.Join(" ", log)}、締めの受付 {encounters.IndexOf(e)}";
            if (await EncounterStatusAsync(e.EncounterId) == "cancelled") continue;
            if (await ReceiptVisitAliveAsync(e)) Means().CancelReceiptSide(s.Tenant.Id, (string)(await VisitLinkRowAsync(e.EncounterId))!["external_visit_ref"]!);
            var id = await CancellationOfAsync(e.EncounterId);
            if (id is null)
            {
                Assert.True((await CancelReceiptVisitAsync(e)).StatusCode == HttpStatusCode.OK, $"{where}：取消の口");
            }
            else
            {
                await InquireAsync(s.Clerk, id, e.PatientId, e.EncounterId);
                if (await EncounterStatusAsync(e.EncounterId) != "cancelled") await ResendAsync(s.Clerk, id, e.PatientId, e.EncounterId);
            }

            Assert.True(await EncounterStatusAsync(e.EncounterId) == "cancelled", $"{where}：レセコンの受付がないのに、ZERO の受付を閉じられない");
            Assert.Equal("booked", await AppointmentStatusAsync(e.AppointmentId!));
        }
    }
}
