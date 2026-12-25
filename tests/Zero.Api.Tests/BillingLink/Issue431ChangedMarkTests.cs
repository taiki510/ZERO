using System.Net;

using Npgsql;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #431（BL-5）の受入試験：送った後に変わった印（設計メモ billing-link-m3.md 12.3。M3B-17）。受入条件2（REQ-505 の1）、HZ-111・HZ-123。
/// 印は、送った時点の写し（記録の数・処方の版の集まり）と今の中身の比べで決まり、時計の前後に頼らない。記録の基準 R は受付で1つ（中途データの最大の世代、なければ来院の送信）。
/// 並び：部分ごとに印が出る → 出ないもの（下書き・送った直後の不変条件）→ 時計の見落とし → 記録の基準 R → 消え方 → 出さない受付。
/// 実装の PR（#431）で Status=Pending を外した。
/// </summary>
public sealed class Issue431ChangedMarkTests : Issue431Base
{
    // ======================= 部分ごとに印が出る =======================

    [Theory]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    [InlineData("zero", "correct", "records")]
    [InlineData("zero", "void", "records")]
    [InlineData("zero", "second-record", "records")]
    [InlineData("zero", "prescription-version", "prescriptions")]
    [InlineData("receipt_system", "correct", "records")]
    [InlineData("receipt_system", "void", "records")]
    [InlineData("receipt_system", "second-record", "records")]
    [InlineData("receipt_system", "prescription-version", "prescriptions")]
    public async Task M3B17_after_sending_medical_data_each_change_marks_its_part_and_the_list_and_screen_B_agree(string owner, string change, string part)
    {
        var r = await Ready431Async(owner);
        await SendMdIdAsync(r);
        AssertParts(await ChangedPartsAsync(r), "送った直後");

        switch (change)
        {
            case "correct":
                await CorrectRecordAsync(r, r.RecordVersionId);
                break;
            case "void":
                await VoidRecordAsync(r, r.RecordVersionId);
                break;
            case "second-record":
                await SecondRecordAsync(r);
                break;
            default:
                await AddPrescriptionVersionAsync(r.R.Prescriptions[0].VersionId);
                break;
        }

        AssertParts(await ChangedPartsAsync(r), $"{owner} で送った後に {change}", part);
    }

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B17_a_correction_and_a_new_prescription_version_together_mark_both_parts()
    {
        var r = await Ready431Async();
        await SendMdIdAsync(r);
        await CorrectRecordAsync(r, r.RecordVersionId);
        await AddPrescriptionVersionAsync(r.R.Prescriptions[0].VersionId);

        AssertParts(await ChangedPartsAsync(r), "訂正と処方の版の追加", "prescriptions", "records");
    }

    // ======================= 出ないもの =======================

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B17_saving_and_discarding_a_correction_draft_after_sending_does_not_mark()
    {
        var r = await Ready431Async();
        await SendMdIdAsync(r);

        await DraftThenDiscardCorrectionAsync(r, r.RecordVersionId);

        AssertParts(await ChangedPartsAsync(r), "下書きの保存と破棄だけ");

        // 対照：確定すれば印が出る
        await CorrectRecordAsync(r, r.RecordVersionId, attemptNumber: 2);
        AssertParts(await ChangedPartsAsync(r), "対照：訂正の確定", "records");
    }

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B17_the_sent_drug_items_cover_exactly_the_current_finalized_versions_so_nothing_is_marked_right_after_sending_even_with_prescriptions_that_make_no_items()
    {
        // 不変条件（12.3）：送った明細の版の集まり＝送った時点の CurrentVersions。
        // #431 の臨床安全の推奨5：明細を作らない処方の版（行が0の処方、院内の処方など）があれば、送った直後から印が付いてしまう。作れる形を混ぜて確かめる。
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        var r = await Ready431Async(setup: s, masters: m, prescriptions: mm => [[OnceLine(mm, 1), TimedLine(mm, 2)], [PrnLine(mm, 1)]], link: false);

        // 院内の処方（dispensing = inside）を足す。記録の確定の後は処方を作れないので、記録の前に作れる受付を別に用意する
        var p = await PatientAsync(s, 2, NewNumber());
        var e = await EncounterAsync(s, p.PatientId);
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p.PatientId);
        revision = await SaveOkAsync(s.Physician, recordId, p.PatientId, e, revision, "咳", "所見", "評価", "計画");
        await FinalizedRxAsync(s, e, p.PatientId, OnceLine(m, 1));
        var inside = await s.Physician.PostAsync($"{Enc}/{e}/prescriptions", new System.Text.Json.Nodes.JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = p.PatientId,
            ["dispensing"] = "inside",
        });
        Assert.Equal(HttpStatusCode.Created, inside.StatusCode);
        var insideId = (string)(await JsonOf(inside))!["prescriptionId"]!;
        var insideRevision = (int)(await JsonOf(inside))!["revision"]!;
        var insideSaved = await s.Physician.SendAsync(HttpMethod.Put, $"/api/prescriptions/{insideId}/draft", new System.Text.Json.Nodes.JsonObject
        {
            ["patientId"] = p.PatientId,
            ["encounterId"] = e,
            ["expectedRevision"] = insideRevision,
            ["dispensing"] = "inside",
            ["lines"] = new System.Text.Json.Nodes.JsonArray(IngredientDailyLine(m, 1)),
        });
        Assert.Equal(HttpStatusCode.OK, insideSaved.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await s.Physician.PostAsync($"/api/prescriptions/{insideId}/finalize", new System.Text.Json.Nodes.JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = p.PatientId,
            ["encounterId"] = e,
            ["expectedRevision"] = (int)(await JsonOf(insideSaved))!["revision"]!,
            ["acknowledgedNoteLines"] = new System.Text.Json.Nodes.JsonArray(),
        })).StatusCode);

        // 行が0の処方：確定できるなら混ぜる（確定できないなら、明細を作らない版は生まれない）
        var empty = await s.Physician.PostAsync($"{Enc}/{e}/prescriptions", new System.Text.Json.Nodes.JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p.PatientId });
        Assert.Equal(HttpStatusCode.Created, empty.StatusCode);
        var emptyJson = (await JsonOf(empty))!;
        var emptyFinalize = await s.Physician.PostAsync($"/api/prescriptions/{(string)emptyJson["prescriptionId"]!}/finalize", new System.Text.Json.Nodes.JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = p.PatientId,
            ["encounterId"] = e,
            ["expectedRevision"] = (int)emptyJson["revision"]!,
            ["acknowledgedNoteLines"] = new System.Text.Json.Nodes.JsonArray(),
        });
        if (emptyFinalize.StatusCode != HttpStatusCode.OK)
        {
            // 確定できない処方は今の確定版に入らないので、下書きのまま破棄する（記録の確定を止めないため）
            Assert.Equal(HttpStatusCode.OK, (await s.Physician.PostAsync($"/api/prescriptions/{(string)emptyJson["prescriptionId"]!}/discard", new System.Text.Json.Nodes.JsonObject
            {
                ["patientId"] = p.PatientId,
                ["encounterId"] = e,
                ["expectedRevision"] = (int)emptyJson["revision"]!,
                ["versionNumber"] = 1,
                ["attemptNumber"] = 1,
            })).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, recordId, p.PatientId, e, revision)).StatusCode);
        Assert.Equal("accepted", Status(await StateAsync(await SubmitAsync(s.Clerk, e, p.PatientId), HttpStatusCode.OK)));
        var both = new[] { (r.EncounterId, r.PatientId), (e, p.PatientId) };
        Assert.Equal("accepted", Status(await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK)));

        foreach (var (encounter, patient) in both)
        {
            var sent = await StateAsync(await SendMdAsync(s.Clerk, encounter, patient), HttpStatusCode.OK);
            Assert.Equal("accepted", Status(sent));
            var current = await CurrentPrescriptionVersionsAsync(encounter);
            var itemVersions = (await DrugItemRowsAsync(encounter)).Select(i => i.VersionId).Distinct().Order().ToList();
            Assert.Equal(current.Order().ToList(), itemVersions); // 送った明細の版の集まり＝送った時点の今の確定版
            AssertParts(await ChangedPartsAsync(s.Clerk, encounter), "送った直後（明細を作らない処方の候補を含む）");
        }

        // 対照：処方の版を足せば印が出る（印の項目がない作りで、上の「出ない」が素通りしないように）
        await AddPrescriptionVersionAsync(r.R.Prescriptions[0].VersionId);
        AssertParts(await ChangedPartsAsync(r), "対照：処方の版の追加", "prescriptions");
    }

    // ======================= 時計の見落とし（12.2 の1） =======================

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B17_HZ111_a_voiding_whose_transaction_began_before_the_send_and_committed_after_it_still_marks_the_record_part()
    {
        // 取消のトランザクションを送信のトランザクション1より先に始め（now() が早い）、送信がコミットした後に取消の行を足す。
        // 取消の時刻は送信の requested_at より前になるが、数は送信の写しより増えているので印が出る（時刻で比べる作りだと出ない）。
        var r = await Ready431Async();
        await using var early = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await early.OpenAsync(Ct);
        await using var tx = await early.BeginTransactionAsync(Ct);
        await using (var start = new NpgsqlCommand("SELECT now()", early, tx)) await start.ExecuteScalarAsync(Ct);
        await Task.Delay(50, Ct); // 送信の now() が確かに後になるように（判定には使わない。下で前後を確かめる）

        var md = await SendMdIdAsync(r);

        await using (var voiding = new NpgsqlCommand("""
            SELECT set_config('zero.tenant_id', @t, true);
            INSERT INTO records.record_voiding (tenant_id, record_id, patient_id, author, voided_version_id, voided_version_number, reason, voided_by, voided_at, void_request_id)
            SELECT tenant_id, record_id, patient_id, author, id, version_number, '架空の理由：試験の取消', author, now(), gen_random_uuid()
            FROM records.record_version WHERE id = @v
            """, early, tx))
        {
            voiding.Parameters.AddWithValue("t", r.S.Tenant.Id.ToString());
            voiding.Parameters.AddWithValue("v", Guid.Parse(r.RecordVersionId));
            await voiding.ExecuteNonQueryAsync(Ct);
        }

        await tx.CommitAsync(Ct);

        var voidedAt = (DateTime)(await ScalarAdminAsync("SELECT voided_at FROM records.record_voiding WHERE record_id = @r", ("r", Guid.Parse(r.RecordId))))!;
        var requestedAt = (DateTime)(await ScalarAdminAsync("SELECT requested_at FROM billing_link.submission WHERE id = @s", ("s", Guid.Parse(md))))!;
        Assert.True(voidedAt < requestedAt, "試験の前提：取消の時刻が送信の時刻より前（時計の前後では見落とす形）");

        AssertParts(await ChangedPartsAsync(r), "送信より前に始まり後にコミットした取消", "records");
    }

    // ======================= 記録の基準 R（12.3 の2） =======================

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B17_a_visit_only_encounter_is_not_marked_by_a_prescription_change_is_marked_by_a_correction_and_fixed_at_receipt_clears_it()
    {
        var r = await Ready431Async(); // zero：来院だけを送って受理
        AssertParts(await ChangedPartsAsync(r), "来院を送った直後");

        await AddPrescriptionVersionAsync(r.R.Prescriptions[0].VersionId);
        AssertParts(await ChangedPartsAsync(r), "来院だけの受付で処方が変わった（処方の部分は中途データの送信にだけ当てる）");

        await CorrectRecordAsync(r, r.RecordVersionId);
        AssertParts(await ChangedPartsAsync(r), "来院だけの受付で記録を訂正", "records");

        await FixedAtReceiptOkAsync(r, r.R.VisitSubmissionId!);
        AssertParts(await ChangedPartsAsync(r), "来院の送信に「レセコンで直した」を記録した後");
    }

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B17_a_correction_after_the_visit_and_before_the_medical_data_send_does_not_mark_because_the_basis_is_the_medical_data()
    {
        // 来院の送信 V の古い数と比べる作りだと、正しく今の中身を送った後も印が残り、印を見慣れる（PR #474 の臨床安全の必須1）
        var r = await Ready431Async();
        await CorrectRecordAsync(r, r.RecordVersionId);
        AssertParts(await ChangedPartsAsync(r), "来院の後に訂正（まだ中途データを送っていない）", "records");

        await SendMdIdAsync(r);

        AssertParts(await ChangedPartsAsync(r), "訂正の後に中途データを送った");
    }

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B17_after_deletion_and_before_the_new_generation_the_record_mark_stays_and_the_accepted_new_generation_clears_it()
    {
        var r = await Ready431Async();
        var md = await SendMdIdAsync(r);
        var v2 = await CorrectRecordAsync(r, r.RecordVersionId);
        await AddPrescriptionVersionAsync(r.R.Prescriptions[0].VersionId);
        AssertParts(await ChangedPartsAsync(r), "訂正と処方の変更", "prescriptions", "records");

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r, md)).StatusCode);
        // 削除の後・新しい世代の前：処方・病名は「削除済み・送り直しが要る」で示し、記録の部分は R（削除した世代）の写しと比べて出る
        AssertParts(await ChangedPartsAsync(r), "削除の後・送り直しの前", "records");
        Assert.Equal("deleted", await DeletionStatusAsync(r));

        Assert.Equal("accepted", Status(await StateAsync(await ReplaceMdAsync(r, md), HttpStatusCode.OK)));
        AssertParts(await ChangedPartsAsync(r), "新しい世代が受理された後");

        // 新しい世代の後にさらに訂正すれば、また出る（基準が新しい世代に移った）
        await CorrectRecordAsync(r, v2);
        AssertParts(await ChangedPartsAsync(r), "新しい世代の後の訂正", "records");
    }

    [Theory]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-123")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task M3B17_HZ123_voiding_every_record_marks_whether_the_basis_is_the_visit_or_the_medical_data(bool withMedicalData)
    {
        var r = await Ready431Async();
        if (withMedicalData) await SendMdIdAsync(r);

        await VoidRecordAsync(r, r.RecordVersionId);

        AssertParts(await ChangedPartsAsync(r), withMedicalData ? "中途データの後に記録をすべて取消" : "来院の後に記録をすべて取消", "records");
        Assert.True(RowOf(await ListAsync(r.S.Clerk), r.EncounterId)!["recordsAllVoided"]!.GetValue<bool>()); // #422 の印も出たまま
    }

    // ======================= 出さない受付 =======================

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B17_an_encounter_whose_visit_send_was_rejected_is_not_marked_after_a_correction()
    {
        // レセコンに来院がないので、ZERO の中身が会計に入る道がない（12.3 の1）
        var s = await SetUpReceptionAsync();
        Respond("SubmitVisitAsync", "Rejected", "90");
        var r = await Ready431Async(setup: s, link: false);
        var state = await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK);
        Assert.Equal("rejected", Status(state));

        await CorrectRecordAsync(r, r.RecordVersionId);

        AssertParts(await ChangedPartsAsync(r), "来院の送信が拒まれた受付の訂正");

        // 対照：同じ医療機関で来院が受理された受付なら、訂正で印が出る
        var accepted = await Ready431Async(setup: s, masters: r.R.M, person: 2);
        await CorrectRecordAsync(accepted, accepted.RecordVersionId);
        AssertParts(await ChangedPartsAsync(accepted), "対照：来院が受理された受付の訂正", "records");
    }

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B17_an_encounter_never_sent_is_not_marked()
    {
        var r = await Ready431Async(link: false);
        await CorrectRecordAsync(r, r.RecordVersionId);
        AssertParts(await ChangedPartsAsync(r), "送っていない受付の訂正");

        // 対照：来院を送った後の訂正なら印が出る
        Assert.Equal("accepted", Status(await StateAsync(await SubmitAsync(r.S.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK)));
        var latest = (string)(await ScalarAdminAsync(
            "SELECT id::text FROM records.record_version WHERE record_id = @r ORDER BY version_number DESC LIMIT 1", ("r", Guid.Parse(r.RecordId))))!;
        await CorrectRecordAsync(r, latest);
        AssertParts(await ChangedPartsAsync(r), "対照：送った後の訂正", "records");
    }

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B17_the_mark_does_not_block_sending()
    {
        // 印は送信を止めない（止めるのは 12.4 の送り直しの確かめだけ）。来院だけを送った受付で訂正 → 印 → 中途データは送れる
        var r = await Ready431Async();
        await CorrectRecordAsync(r, r.RecordVersionId);
        AssertParts(await ChangedPartsAsync(r), "来院の後の訂正", "records");

        Assert.Equal("accepted", Status(await SendMdOkAsync(r.R)));
    }
}
