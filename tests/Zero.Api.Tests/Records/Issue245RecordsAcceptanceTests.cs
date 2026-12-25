using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 短い記録（SOAPの下書き→確定。#245、リスクA）の受入試験。実装より先に qa が書いた（#245 の実装の PR で Status=Pending を外した）。
/// 条件の出どころ：REQ-303 の1〜3・5、REQ-320 の1〜3・5・6、REQ-701（SOAP は医師だけ）、NFR-012 の3（作成者以外が書けない）、NFR-027 の2〜4のサーバー側
/// （409 record-context-mismatch）、REQ-703（医療機関の分離）、REQ-702（監査）。設計は visit-flow.md の 5.2・6.2・6.3・7.2・8・9.1・11.1 と ADR-0024。
/// この PR の範囲に入れないもの（チケットの「入れないもの」）：訂正・追記・取消・同時編集・値の引用（REQ-303 の4）・テンプレート・REQ-320 の4（要約値）。
/// 複数タブの通し試験（NFR-027 の4）は #247。DB の守りは Issue245RecordsDatabaseTests。
/// 実装の PR（#245）で Status=Pending と、#244 の試験 REQ103_5_encounter_with_a_record_cannot_be_cancelled_… の Skip を外した。
/// </summary>
public sealed class Issue245RecordsAcceptanceTests : RecordsTestBase
{
    // ---------- REQ-303 の1・2・3：下書きの作成・保存・読み出し ----------

    [Fact]
    [Trait("Req", "REQ-303-1")]
    [Trait("Req", "REQ-303-2")]
    [Trait("Req", "REQ-303-3")]
    public async Task REQ303_1_2_3_a_physician_creates_a_draft_saves_four_free_text_fields_and_reads_them_back_without_changing_the_encounter_status()
    {
        var setup = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(setup.Clerk, Person(1));
        var encounterId = await CreateOkAsync(setup.Clerk, CreateBody(patient.Id, setup));
        var acceptedAt = (await GetEncounterAsync(setup.Clerk, encounterId))["acceptedAt"]!.GetValue<DateTimeOffset>();

        var (recordId, revision) = await CreateDraftOkAsync(setup.Physician, encounterId, patient.Id);
        Assert.True(Guid.TryParse(recordId, out _));
        Assert.Equal(1, revision);
        Assert.Equal("accepted", await StatusOfAsync(setup.Clerk, encounterId)); // 作っただけでは受付の状態は変わらない（6.3）

        // 作成の直後（保存の前）の診療の日時は、サーバーが受付時刻から入れた値（REQ-303 の3。6.3 の手順5）
        var created = await ListRecordsOkAsync(setup.Physician, encounterId);
        var createdDraft = Assert.Single(created["myDrafts"]!.AsArray())!;
        Assert.Equal(acceptedAt, createdDraft["clinicalAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal(1, (int)createdDraft["revision"]!);

        var save = await SaveAsync(setup.Physician, recordId, SaveBody(patient.Id, encounterId, revision, "咳が3日続く", "咽頭に軽い発赤", "上気道炎の疑い", "水分をとる", acceptedAt)); // clinicalAt は本文の項目（7.2）。受付時刻のまま送る
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var saved = (await JsonOf(save))!;
        Assert.Equal(2, (int)saved["revision"]!); // 保存のたびに1つ増える
        Assert.False(saved["clinicalAtOutsideServiceDate"]!.GetValue<bool>());
        Assert.NotNull(saved["lastDraftedAt"]);
        var saveText = await save.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("咳が3日続く", saveText, StringComparison.Ordinal); // 書き込みの応答は中身を返さない（7.2）

        var list = await ListRecordsOkAsync(setup.Physician, encounterId);
        Assert.Equal(encounterId, (string)list["encounterId"]!);
        Assert.Equal(patient.Id, (string)list["patientId"]!);
        var draft = Assert.Single(list["myDrafts"]!.AsArray())!;
        Assert.Equal(recordId, (string)draft["recordId"]!);
        Assert.Equal(1, (int)draft["versionNumber"]!);
        Assert.Equal(2, (int)draft["revision"]!);
        Assert.Equal("咳が3日続く", (string)draft["subjective"]!);
        Assert.Equal("咽頭に軽い発赤", (string)draft["objective"]!);
        Assert.Equal("上気道炎の疑い", (string)draft["assessment"]!);
        Assert.Equal("水分をとる", (string)draft["plan"]!);
        // 診療の日時は受付の日時が自動で入る（REQ-303 の3）。記録を書いた日時とは別の項目
        Assert.Equal(acceptedAt, draft["clinicalAt"]!.GetValue<DateTimeOffset>());
        Assert.True(draft["lastDraftedAt"]!.GetValue<DateTimeOffset>() >= acceptedAt);
        Assert.Empty(list["finalizedVersions"]!.AsArray());
        Assert.Empty(list["otherDrafts"]!.AsArray());
        Assert.Equal("accepted", await StatusOfAsync(setup.Clerk, encounterId)); // 保存でも変わらない
    }

    [Fact]
    [Trait("Req", "REQ-303-2")]
    public async Task REQ303_2_a_draft_is_not_lost_when_the_browser_is_closed_and_the_physician_logs_in_again()
    {
        var (s, patientId, encounterId, recordId, _) = await OneDraftAsync("保存した訴え", "保存した所見", "", "");

        var again = NewBrowser();
        Clock.Advance(TimeSpan.FromSeconds(31)); // 同じワンタイムコードを使い回さない（使い回しはログインで拒まれる。Issue234UnlockRequestTokenTests と同じ）
        Assert.Equal(HttpStatusCode.OK, (await again.LoginAsync(s.PhysicianStaff.User, Clock.GetUtcNow())).StatusCode);
        var list = await ListRecordsOkAsync(again, encounterId);

        var draft = Assert.Single(list["myDrafts"]!.AsArray())!;
        Assert.Equal(recordId, (string)draft["recordId"]!);
        Assert.Equal("保存した訴え", (string)draft["subjective"]!);
        Assert.Equal(patientId, (string)list["patientId"]!);
    }

    [Fact]
    [Trait("Req", "REQ-303-1")]
    public async Task REQ303_1_the_save_may_change_the_clinical_time_and_the_recorded_time_stays_separate()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync();
        var before = (await ListRecordsOkAsync(s.Physician, encounterId))["myDrafts"]![0]!;
        var original = before["clinicalAt"]!.GetValue<DateTimeOffset>();
        var firstSavedAt = before["lastDraftedAt"]!.GetValue<DateTimeOffset>();
        var changed = original.AddMinutes(-5); // 受付と同じ日の、受付より少し前（今より前）に直す

        await SaveOkAsync(s.Physician, recordId, patientId, encounterId, revision, "a", "", "", "", changed);

        var after = (await ListRecordsOkAsync(s.Physician, encounterId))["myDrafts"]![0]!;
        Assert.Equal(changed, after["clinicalAt"]!.GetValue<DateTimeOffset>());
        Assert.True(after["lastDraftedAt"]!.GetValue<DateTimeOffset>() >= firstSavedAt); // 記録を書いた日時はサーバーの保存の時刻（診療の日時には引きずられない）
        Assert.NotEqual(after["clinicalAt"]!.GetValue<DateTimeOffset>(), after["lastDraftedAt"]!.GetValue<DateTimeOffset>());
    }

    [Theory]
    [Trait("Req", "REQ-303-1")]
    [InlineData("subjective-over-20000")]
    [InlineData("plan-over-20000")]
    [InlineData("clinical-at-in-the-future")]
    [InlineData("clinical-at-not-a-date")]
    [InlineData("missing-clinical-at")] // 7.2：clinicalAt は本文の項目で省けない
    [InlineData("missing-expected-revision")]
    [InlineData("expected-revision-zero")]
    public async Task REQ303_1_invalid_save_input_is_400_and_the_saved_draft_stays(string defect)
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync("元の訴え", "", "", "");
        var body = SaveBody(patientId, encounterId, revision, "新しい訴え", "", "", "");
        switch (defect)
        {
            case "subjective-over-20000": body["subjective"] = new string('あ', 20001); break;
            case "plan-over-20000": body["plan"] = new string('あ', 20001); break;
            case "clinical-at-in-the-future": body["clinicalAt"] = DateTimeOffset.UtcNow.AddDays(30).ToString("O", System.Globalization.CultureInfo.InvariantCulture); break;
            case "clinical-at-not-a-date": body["clinicalAt"] = "きのう"; break;
            case "missing-clinical-at": body.Remove("clinicalAt"); break;
            case "missing-expected-revision": body.Remove("expectedRevision"); break;
            default: body["expectedRevision"] = 0; break;
        }

        var response = await SaveAsync(s.Physician, recordId, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var draft = (await ListRecordsOkAsync(s.Physician, encounterId))["myDrafts"]![0]!;
        Assert.Equal("元の訴え", (string)draft["subjective"]!);
        Assert.Equal(revision, (int)draft["revision"]!); // 拒まれた保存で版が進まない
    }

    [Fact]
    [Trait("Req", "REQ-303-1")]
    public async Task REQ303_1_a_field_of_exactly_20000_characters_is_saved()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync();
        var text = new string('あ', 20000);

        await SaveOkAsync(s.Physician, recordId, patientId, encounterId, revision, text, "", "", "");

        Assert.Equal(text, (string)(await ListRecordsOkAsync(s.Physician, encounterId))["myDrafts"]![0]!["subjective"]!);
    }

    // ---------- REQ-303 の1：空の欄と全部空 ----------

    [Fact]
    [Trait("Req", "REQ-303-1")]
    public async Task REQ303_1_an_empty_field_does_not_block_finalizing_but_all_empty_or_blank_fields_do()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));

        // 全部の欄が空（空白・改行だけを含む）：400。版は足されず、受付の状態も変わらない
        var (blankRecord, blankRevision) = await CreateDraftOkAsync(s.Physician, e2, p2.Id);
        blankRevision = await SaveOkAsync(s.Physician, blankRecord, p2.Id, e2, blankRevision, "  ", "\n", "　", "\t");
        var refused = await FinalizeAsync(s.Physician, blankRecord, p2.Id, e2, blankRevision);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(0, await CountVersionsAsync(s.Tenant));
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, e2));

        // 1欄だけ書いてあれば、他の3欄が空でも確定できる
        var (record, revision) = await CreateDraftOkAsync(s.Physician, e1, p1.Id);
        revision = await SaveOkAsync(s.Physician, record, p1.Id, e1, revision, "", "", "", "計画だけ書いた");
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, record, p1.Id, e1, revision)).StatusCode);
        Assert.Equal(1, await CountVersionsAsync(s.Tenant));
    }

    // ---------- REQ-303 の3：診療の日時と受付の診療日 ----------

    [Fact]
    [Trait("Req", "REQ-303-3")]
    public async Task REQ303_3_a_clinical_time_on_another_day_is_saved_with_a_flag_and_blocks_only_the_finalize_until_it_is_fixed()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync("訴え", "", "", "");
        var encounter = await GetEncounterAsync(s.Clerk, encounterId);
        var original = (await ListRecordsOkAsync(s.Physician, encounterId))["myDrafts"]![0]!["clinicalAt"]!.GetValue<DateTimeOffset>();
        var wrongYear = original.AddYears(-1); // 年の打ち間違い。今より前なので日付の違いだけが理由になる
        Assert.NotNull(encounter["serviceDate"]);

        // 保存は受け付け、印を true にする（止めると自動の保存が本文ごと拒まれて入力を失う。6.3）
        var save = await SaveAsync(s.Physician, recordId, SaveBody(patientId, encounterId, revision, "訴え（年を誤った）", "", "", "", wrongYear));
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var saved = (await JsonOf(save))!;
        Assert.True(saved["clinicalAtOutsideServiceDate"]!.GetValue<bool>());
        revision = (int)saved["revision"]!;
        var draft = (await ListRecordsOkAsync(s.Physician, encounterId))["myDrafts"]![0]!;
        Assert.Equal("訴え（年を誤った）", (string)draft["subjective"]!);
        Assert.True(draft["clinicalAtOutsideServiceDate"]!.GetValue<bool>());

        // 確定は止める。版を足さず、受付の状態も変えない
        var refused = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("urn:zero:problem:clinical-at-outside-service-date", await ProblemTypeAsync(refused));
        Assert.Equal(0, await CountVersionsAsync(s.Tenant));
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, encounterId));

        // 日付を直して保存すると印が戻り、確定できる
        var fixedRevision = await SaveOkAsync(s.Physician, recordId, patientId, encounterId, revision, "訴え", "", "", "", original);
        Assert.False((await ListRecordsOkAsync(s.Physician, encounterId))["myDrafts"]![0]!["clinicalAtOutsideServiceDate"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, recordId, patientId, encounterId, fixedRevision)).StatusCode);
    }

    // ---------- REQ-303 の5：別の受付・患者に切り替えても下書きは元に残る ----------

    [Fact]
    [Trait("Req", "REQ-303-5")]
    public async Task REQ303_5_drafts_of_two_patients_stay_with_their_own_encounter()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        var (r1, rev1) = await CreateDraftOkAsync(s.Physician, e1, p1.Id);
        await SaveOkAsync(s.Physician, r1, p1.Id, e1, rev1, "一人目の訴え", "", "", "");
        var (r2, rev2) = await CreateDraftOkAsync(s.Physician, e2, p2.Id);
        await SaveOkAsync(s.Physician, r2, p2.Id, e2, rev2, "二人目の訴え", "", "", "");

        var list1 = await ListRecordsOkAsync(s.Physician, e1);
        var raw1 = await ListRecordsRawAsync(s.Physician, e1);
        var list2 = await ListRecordsOkAsync(s.Physician, e2);

        Assert.Equal(p1.Id, (string)list1["patientId"]!);
        Assert.Equal("一人目の訴え", (string)Assert.Single(list1["myDrafts"]!.AsArray())!["subjective"]!);
        Assert.Equal(p2.Id, (string)list2["patientId"]!);
        Assert.Equal("二人目の訴え", (string)Assert.Single(list2["myDrafts"]!.AsArray())!["subjective"]!);
        Assert.DoesNotContain("二人目", raw1, StringComparison.Ordinal); // 生の本文で比べる（ToJsonString は日本語を \uXXXX にするので必ず通る）
        Assert.Equal(2, await CountRecordsAsync(s.Tenant));
    }

    // ---------- 作成の確かめ（6.3） ----------

    [Fact]
    [Trait("Req", "REQ-303-2")]
    [Trait("Hazard", "HZ-104")]
    public async Task create_with_the_same_request_id_returns_the_first_record_and_other_cases_are_refused()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Diabetes));
        var requestId = Guid.NewGuid();

        var first = await CreateRecordAsync(s.Physician, e1, patient.Id, requestId);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var recordId = (string)(await JsonOf(first))!["recordId"]!;

        // 送り直し（結果が分からなかったとき）：1回目の記録を 200 で返す。open-draft-exists にならない。記録は1つのまま
        var again = await CreateRecordAsync(s.Physician, e1, patient.Id, requestId);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(recordId, (string)(await JsonOf(again))!["recordId"]!);
        Assert.Equal(1, await CountRecordsAsync(s.Tenant));

        // 同じ requestId で別の受付：409 request-id-reused。1回目の記録を返さない
        var reused = await CreateRecordAsync(s.Physician, e2, patient.Id, requestId);
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal("urn:zero:problem:request-id-reused", await ProblemTypeAsync(reused));
        Assert.DoesNotContain(recordId, await reused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        // 違う requestId で同じ受付に2つ目：409 open-draft-exists（既にある記録の ID を返す。二度押しで2つにならない）
        var second = await CreateRecordAsync(s.Physician, e1, patient.Id);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("urn:zero:problem:open-draft-exists", await ProblemTypeAsync(second));
        Assert.Contains(recordId, await second.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(1, await CountRecordsAsync(s.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-303-1")]
    [InlineData("unknown-record-type")]
    [InlineData("nursing-record-type")]
    [InlineData("missing-request-id")]
    [InlineData("missing-patient-id")]
    public async Task invalid_create_input_is_400_and_creates_nothing(string defect)
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var body = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient.Id, ["recordType"] = "physician_soap" };
        switch (defect)
        {
            case "unknown-record-type": body["recordType"] = "free_memo"; break;
            case "nursing-record-type": body["recordType"] = "nursing"; break; // 看護・栄養指導の記録は M3
            case "missing-request-id": body.Remove("requestId"); break;
            default: body.Remove("patientId"); break;
        }

        var response = await s.Physician.PostAsync($"{Enc}/{encounterId}/records", body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountRecordsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-103-5")]
    [Trait("Hazard", "HZ-105")]
    public async Task REQ103_5_encounter_with_a_record_cannot_be_cancelled_and_a_cancelled_encounter_cannot_get_a_record()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var withRecord = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal));
        var cancelled = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Diabetes));
        await CreateDraftOkAsync(s.Physician, withRecord, patient.Id); // 下書きだけでも「記録がある」

        var refused = await CancelAsync(s.Clerk, withRecord, patient.Id, "架空の理由：取り消したい");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("urn:zero:problem:encounter-has-records", await ProblemTypeAsync(refused));
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, withRecord));

        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, cancelled, patient.Id, "架空の理由：選び間違い")).StatusCode);
        var late = await CreateRecordAsync(s.Physician, cancelled, patient.Id);
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal("urn:zero:problem:encounter-cancelled", await ProblemTypeAsync(late));
        Assert.Equal(1, await CountRecordsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-103-5")]
    [Trait("Hazard", "HZ-105")]
    public async Task a_cancel_and_a_record_create_sent_at_the_same_time_never_leave_a_cancelled_encounter_with_a_record()
    {
        for (var round = 0; round < 4; round++)
        {
            var s = await SetUpReceptionAsync($"kakuu-{round + 1:00}", $"架空第{round + 1}クリニック");
            var patient = await RegisterOkAsync(s.Clerk, Person(1));
            var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));

            var cancel = CancelAsync(s.Clerk, encounterId, patient.Id, "架空の理由：同時");
            var create = CreateRecordAsync(s.Physician, encounterId, patient.Id);
            await Task.WhenAll(cancel, create);

            var cancelled = (await cancel).StatusCode == HttpStatusCode.OK;
            var created = (await create).StatusCode == HttpStatusCode.Created;
            Assert.NotEqual(cancelled, created); // どちらか一方だけが成り立つ（取消の受付に記録ができない／記録のある受付が取り消されない）
            Assert.Equal(cancelled ? 0 : 1, await CountRecordsAsync(s.Tenant));
            Assert.Equal(cancelled ? "cancelled" : "accepted", await StatusOfAsync(s.Clerk, encounterId));
        }
    }

    // ---------- REQ-320 の2・6：確定 ----------

    [Fact]
    [Trait("Req", "REQ-320-2")]
    [Trait("Req", "REQ-320-6")]
    [Trait("Req", "REQ-320-5")]
    public async Task REQ320_2_6_finalizing_makes_version_1_by_the_server_and_moves_the_encounter_to_examination_finished()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync("確定する訴え", "確定する所見", "確定する評価", "確定する計画");
        var response = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        Assert.Equal(1, (int)json["versionNumber"]!);
        var versionId = Guid.Parse((string)json["versionId"]!);
        // 確定日時はサーバー（DB）の時計。確定の直後に読んだ DB の今との差が1分未満
        Assert.Equal(true, await ScalarAdminAsync("SELECT abs(extract(epoch FROM (now() - finalized_at))) < 60 FROM records.record_version WHERE id = @i", ("i", versionId)));
        Assert.Equal(s.PhysicianStaff.StaffId, (Guid)(await ScalarAdminAsync("SELECT finalized_by FROM records.record_version WHERE id = @i", ("i", versionId)))!);
        Assert.Equal(s.PhysicianStaff.StaffId, (Guid)(await ScalarAdminAsync("SELECT author FROM records.record_version WHERE id = @i", ("i", versionId)))!);
        Assert.Equal(1, Convert.ToInt32(await ScalarAdminAsync("SELECT version_number FROM records.record_version WHERE id = @i", ("i", versionId)), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(revision, Convert.ToInt32(await ScalarAdminAsync("SELECT finalized_from_revision FROM records.record_version WHERE id = @i", ("i", versionId)), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Null(await ScalarAdminAsync("SELECT supersedes_version_id FROM records.record_version WHERE id = @i", ("i", versionId)));
        Assert.Null(await ScalarAdminAsync("SELECT correction_reason FROM records.record_version WHERE id = @i", ("i", versionId)));
        Assert.True(Convert.ToInt32(await ScalarAdminAsync("SELECT patient_demographics_version FROM records.record_version WHERE id = @i", ("i", versionId)), System.Globalization.CultureInfo.InvariantCulture) >= 1);
        // 確定日時は診療の日時・記録を書いた日時とは別の項目として残る
        Assert.Equal(1L, await ScalarAdminAsync("SELECT count(*) FROM records.record_version WHERE id = @i AND finalized_at >= last_drafted_at", ("i", versionId)));

        // 受付の状態は「診察終了」になり、遷移の行が残る（REQ-320 の6、REQ-105）
        Assert.Equal("examination_finished", await StatusOfAsync(s.Clerk, encounterId));
        Assert.Equal(1L, await ScalarAdminAsync(
            "SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i AND to_status = 'examination_finished' AND changed_by = @by",
            ("i", Guid.Parse(encounterId)), ("by", s.PhysicianStaff.StaffId)));
        Assert.Equal("examination_finished", await ScalarAdminAsync("SELECT status FROM reception.encounter_state WHERE encounter_id = @i", ("i", Guid.Parse(encounterId))));

        // 一覧では、確定した版として中身つきで返り、下書きの欄からは消える
        var list = await ListRecordsOkAsync(s.Physician, encounterId);
        Assert.Empty(list["myDrafts"]!.AsArray());
        var version = Assert.Single(list["finalizedVersions"]!.AsArray())!;
        Assert.Equal(recordId, (string)version["recordId"]!);
        Assert.Equal(1, (int)version["versionNumber"]!);
        Assert.Equal("確定する訴え", (string)version["subjective"]!);
        Assert.Equal("確定する計画", (string)version["plan"]!);
        Assert.Contains("架空 医師一", await ListRecordsRawAsync(s.Physician, encounterId), StringComparison.Ordinal); // 生の本文で比べる（書き手・確定した職員の表示名）
    }

    [Fact]
    [Trait("Req", "REQ-320-2")]
    public async Task REQ320_2_a_finalize_body_with_a_client_finalized_time_or_staff_is_either_refused_untouched_or_ignored()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync();
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionNumber"] = 1,
            ["attemptNumber"] = 1,
            ["expectedRevision"] = revision,
            ["finalizedAt"] = "2000-01-01T00:00:00Z", // 端末から送られた日時・職員は使わない（REQ-320 の2）
            ["finalizedBy"] = Guid.NewGuid().ToString(),
        };

        var response = await s.Physician.PostAsync($"{Rec}/{recordId}/finalize", body);

        if (response.StatusCode == HttpStatusCode.BadRequest)
        {
            // 知らない項目を断る作り：何も変わらない
            Assert.Equal(0, await CountVersionsAsync(s.Tenant));
            Assert.Equal("accepted", await StatusOfAsync(s.Clerk, encounterId));
        }
        else
        {
            // 無視する作り：サーバーの時計と今の職員が入る
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var versionId = Guid.Parse((string)(await JsonOf(response))!["versionId"]!);
            Assert.Equal(true, await ScalarAdminAsync("SELECT abs(extract(epoch FROM (now() - finalized_at))) < 60 FROM records.record_version WHERE id = @i", ("i", versionId)));
            Assert.Equal(s.PhysicianStaff.StaffId, (Guid)(await ScalarAdminAsync("SELECT finalized_by FROM records.record_version WHERE id = @i", ("i", versionId)))!);
        }
    }

    [Fact]
    [Trait("Req", "REQ-320-6")]
    public async Task REQ320_6_a_second_record_or_a_finalize_after_the_status_moved_on_keeps_the_status_and_cancel_is_then_refused()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync();
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, encounterId, patientId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision)).StatusCode);
        Assert.Equal("examination_finished", await StatusOfAsync(s.Clerk, encounterId));

        // 同じ受付に確定した後で2つ目の記録を書いて確定しても、状態は変わらず成功する（6.1）
        var (second, secondRevision) = await CreateDraftOkAsync(s.Physician, encounterId, patientId);
        secondRevision = await SaveOkAsync(s.Physician, second, patientId, encounterId, secondRevision, "追加の記録", "", "", "");
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, second, patientId, encounterId, secondRevision)).StatusCode);
        Assert.Equal("examination_finished", await StatusOfAsync(s.Clerk, encounterId));
        Assert.Equal(2, await CountVersionsAsync(s.Tenant));

        var cancel = await CancelAsync(s.Clerk, encounterId, patientId, "架空の理由");
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        Assert.Equal("urn:zero:problem:encounter-has-records", await ProblemTypeAsync(cancel));
    }

    // ---------- REQ-320 の5：二度送り・同時 ----------

    [Fact]
    [Trait("Req", "REQ-320-5")]
    [Trait("Hazard", "HZ-104")]
    public async Task REQ320_5_finalize_twice_with_the_same_request_id_returns_the_same_version_and_adds_nothing()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync();
        var requestId = Guid.NewGuid();

        var first = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision, requestId);
        var second = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision, requestId);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var a = (await JsonOf(first))!;
        var b = (await JsonOf(second))!;
        Assert.Equal((string)a["versionId"]!, (string)b["versionId"]!);
        Assert.Equal(a["finalizedAt"]!.GetValue<DateTimeOffset>(), b["finalizedAt"]!.GetValue<DateTimeOffset>()); // 確定日時が変わらない
        Assert.Equal(1, await CountVersionsAsync(s.Tenant));
        Assert.Equal(1L, await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i AND to_status = 'examination_finished'", ("i", Guid.Parse(encounterId))));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "record.finalized", patientId)); // 監査も1回分
    }

    [Fact]
    [Trait("Req", "REQ-320-5")]
    [Trait("Hazard", "HZ-104")]
    public async Task REQ320_5_finalize_sent_at_the_same_time_with_the_same_request_id_makes_one_version_and_both_succeed()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync();
        var requestId = Guid.NewGuid();

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision, requestId)));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var ids = new HashSet<string>();
        foreach (var r in responses) ids.Add((string)(await JsonOf(r))!["versionId"]!);
        Assert.Single(ids);
        Assert.Equal(1, await CountVersionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-320-5")]
    [Trait("Hazard", "HZ-104")]
    public async Task REQ320_5_finalize_with_different_request_ids_at_the_same_time_makes_one_version_and_the_other_is_409()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync();

        var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(2, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        foreach (var r in responses.Where(r => r.StatusCode == HttpStatusCode.Conflict))
            Assert.Equal("urn:zero:problem:draft-already-finalized", await ProblemTypeAsync(r));
        Assert.Equal(1, await CountVersionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-320-5")]
    public async Task REQ320_5_a_second_finalize_with_a_new_request_id_is_409_and_the_same_request_id_with_another_revision_is_request_id_reused()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync();
        var requestId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision, requestId)).StatusCode);

        var another = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.Conflict, another.StatusCode);
        Assert.Equal("urn:zero:problem:draft-already-finalized", await ProblemTypeAsync(another));

        var reused = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision + 1, requestId); // 同じキーで別の中身
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal("urn:zero:problem:request-id-reused", await ProblemTypeAsync(reused));
        Assert.Equal(1, await CountVersionsAsync(s.Tenant));
    }

    // ---------- REQ-320 の3：画面・API から確定した版を変えられない ----------

    [Fact]
    [Trait("Req", "REQ-320-3")]
    [Trait("Hazard", "HZ-103")]
    public async Task REQ320_3_after_finalizing_save_is_409_and_no_route_can_change_or_delete_the_finalized_version()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync("確定した訴え", "", "", "");
        var finalized = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.OK, finalized.StatusCode);
        var versionId = (string)(await JsonOf(finalized))!["versionId"]!;

        var save = await SaveAsync(s.Physician, recordId, SaveBody(patientId, encounterId, revision, "確定の後に書き換えたい", "", "", ""));
        Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
        Assert.Equal("urn:zero:problem:draft-already-finalized", await ProblemTypeAsync(save));

        foreach (var (method, path) in new[]
        {
            (HttpMethod.Put, $"{Rec}/{recordId}"),
            (HttpMethod.Patch, $"{Rec}/{recordId}"),
            (HttpMethod.Delete, $"{Rec}/{recordId}"),
            (HttpMethod.Delete, $"{Rec}/{recordId}/draft"),
            (HttpMethod.Put, $"{Rec}/{recordId}/versions/{versionId}"),
            (HttpMethod.Delete, $"{Rec}/{recordId}/versions/{versionId}"),
            (HttpMethod.Put, $"{Rec}/{recordId}/finalize"),
            (HttpMethod.Delete, $"{Rec}/{recordId}/finalize"),
        })
        {
            var response = await s.Physician.SendAsync(method, path, SaveBody(patientId, encounterId, revision, "書き換え", "", "", ""));
            Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.Conflict,
                $"{method} {path}: {(int)response.StatusCode}");
        }

        var version = Assert.Single((await ListRecordsOkAsync(s.Physician, encounterId))["finalizedVersions"]!.AsArray())!;
        Assert.Equal("確定した訴え", (string)version["subjective"]!);
        Assert.Equal("確定した訴え", await ScalarAdminAsync("SELECT subjective FROM records.record_version WHERE id = @i", ("i", Guid.Parse(versionId))));
    }

    // ---------- 古い画面からの保存・確定（revision の食い違い） ----------

    [Fact]
    [Trait("Req", "REQ-320-1")]
    [Trait("Hazard", "HZ-104")]
    public async Task a_stale_revision_is_409_on_save_and_on_finalize_and_nothing_is_overwritten_or_finalized()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync("最初の訴え", "", "", "");
        var newer = await SaveOkAsync(s.Physician, recordId, patientId, encounterId, revision, "別のタブで書いた訴え", "", "", ""); // 別のタブの保存

        var staleSave = await SaveAsync(s.Physician, recordId, SaveBody(patientId, encounterId, revision, "古い画面の訴え", "", "", ""));
        Assert.Equal(HttpStatusCode.Conflict, staleSave.StatusCode);
        Assert.Equal("urn:zero:problem:draft-revision-conflict", await ProblemTypeAsync(staleSave));
        var conflictText = await staleSave.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("別のタブで書いた訴え", conflictText, StringComparison.Ordinal); // 409 は中身を返さない
        Assert.DoesNotContain("古い画面の訴え", conflictText, StringComparison.Ordinal);

        var staleFinalize = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.Conflict, staleFinalize.StatusCode);
        Assert.Equal("urn:zero:problem:draft-revision-conflict", await ProblemTypeAsync(staleFinalize)); // 医師が見ていない内容を確定させない
        Assert.Equal(0, await CountVersionsAsync(s.Tenant));
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, encounterId));

        var draft = (await ListRecordsOkAsync(s.Physician, encounterId))["myDrafts"]![0]!;
        Assert.Equal("別のタブで書いた訴え", (string)draft["subjective"]!);
        Assert.Equal(newer, (int)draft["revision"]!);
    }

    // ---------- NFR-027 の2〜4：患者・受付の食い違い（サーバー側） ----------

    [Fact]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-101")]
    public async Task NFR027_a_body_that_names_another_patient_or_encounter_is_409_record_context_mismatch_and_nothing_is_written()
    {
        var s = await SetUpReceptionAsync();
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var e1 = await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s));
        var e2 = await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s));
        var (r1, rev1) = await CreateDraftOkAsync(s.Physician, e1, p1.Id);
        rev1 = await SaveOkAsync(s.Physician, r1, p1.Id, e1, rev1, "一人目の訴え", "", "", "");

        // 作成：受付 e1 に、別の患者 p2 の ID を付ける
        var create = await CreateRecordAsync(s.Physician, e1, p2.Id);
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        Assert.Equal("urn:zero:problem:record-context-mismatch", await ProblemTypeAsync(create));
        var createText = await create.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(p1.Id, createText, StringComparison.Ordinal); // 作成の応答にも、実際の患者・氏名を入れない
        Assert.DoesNotContain("架空", createText, StringComparison.Ordinal);

        // 保存：記録 r1（患者1・受付1）に、患者2・受付2の本文
        foreach (var (patientId, encounterId) in new[] { (p2.Id, e1), (p1.Id, e2), (p2.Id, e2) })
        {
            var save = await SaveAsync(s.Physician, r1, SaveBody(patientId, encounterId, rev1, "二人目の訴えとして書いた", "", "", "", RememberedAcceptedAt(e1))); // 古い画面は記録の診療の日時をそのまま送る
            Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
            Assert.Equal("urn:zero:problem:record-context-mismatch", await ProblemTypeAsync(save));
            var text = await save.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(p1.Id, text, StringComparison.Ordinal); // 実際の患者・受付の ID・氏名を本文に入れない（7節）
            Assert.DoesNotContain(e1, text, StringComparison.Ordinal);
            Assert.DoesNotContain("架空", text, StringComparison.Ordinal);

            var finalize = await FinalizeAsync(s.Physician, r1, patientId, encounterId, rev1);
            Assert.Equal(HttpStatusCode.Conflict, finalize.StatusCode);
            Assert.Equal("urn:zero:problem:record-context-mismatch", await ProblemTypeAsync(finalize));
        }

        Assert.Equal(1, await CountRecordsAsync(s.Tenant));
        Assert.Equal(0, await CountVersionsAsync(s.Tenant));
        var draft = Assert.Single((await ListRecordsOkAsync(s.Physician, e1))["myDrafts"]!.AsArray())!;
        Assert.Equal("一人目の訴え", (string)draft["subjective"]!);
        Assert.Equal(rev1, (int)draft["revision"]!);
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, e1));
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, e2));
    }

    [Fact]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-101")]
    public async Task NFR027_a_body_that_names_another_encounter_of_the_same_patient_is_409_and_only_the_opened_encounter_can_be_finalized()
    {
        // 同じ患者の別の受付（同じ日の内科と糖尿病内科）。本文の受付の患者だけを照らす作りはここで落ちる
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var eInternal = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal));
        var eDiabetes = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Diabetes));
        var (record, revision) = await CreateDraftOkAsync(s.Physician, eInternal, patient.Id);
        revision = await SaveOkAsync(s.Physician, record, patient.Id, eInternal, revision, "内科の訴え", "", "", "");

        var save = await SaveAsync(s.Physician, record, SaveBody(patient.Id, eDiabetes, revision, "糖尿病内科の受付として書いた", "", "", "", RememberedAcceptedAt(eInternal)));
        Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
        Assert.Equal("urn:zero:problem:record-context-mismatch", await ProblemTypeAsync(save));
        var finalize = await FinalizeAsync(s.Physician, record, patient.Id, eDiabetes, revision);
        Assert.Equal(HttpStatusCode.Conflict, finalize.StatusCode);
        Assert.Equal("urn:zero:problem:record-context-mismatch", await ProblemTypeAsync(finalize));

        Assert.Equal(0, await CountVersionsAsync(s.Tenant));
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, eInternal));
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, eDiabetes)); // 記録を開いていない方の受付が「診察終了」にならない
        Assert.Equal("内科の訴え", (string)(await ListRecordsOkAsync(s.Physician, eInternal))["myDrafts"]![0]!["subjective"]!);
    }

    [Fact]
    [Trait("Req", "NFR-027")]
    public async Task NFR027_a_save_or_finalize_without_the_patient_or_encounter_in_the_body_is_400_and_writes_nothing()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync("訴え", "", "", "");
        var noPatient = SaveBody(patientId, encounterId, revision, "x", "", "", "");
        noPatient.Remove("patientId");
        var noEncounter = SaveBody(patientId, encounterId, revision, "x", "", "", "");
        noEncounter.Remove("encounterId");

        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(s.Physician, recordId, noPatient)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(s.Physician, recordId, noEncounter)).StatusCode);
        var finalizeBody = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["encounterId"] = encounterId, ["versionNumber"] = 1, ["attemptNumber"] = 1, ["expectedRevision"] = revision };
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Physician.PostAsync($"{Rec}/{recordId}/finalize", finalizeBody)).StatusCode);

        Assert.Equal(0, await CountVersionsAsync(s.Tenant));
        Assert.Equal("訴え", (string)(await ListRecordsOkAsync(s.Physician, encounterId))["myDrafts"]![0]!["subjective"]!);
    }

    // ---------- NFR-012 の3・REQ-320 の1：作成者以外 ----------

    [Fact]
    [Trait("Req", "NFR-012-3")]
    [Trait("Req", "REQ-320-1")]
    [Trait("Hazard", "HZ-102")]
    public async Task NFR012_3_a_second_physician_cannot_save_or_finalize_the_first_physicians_draft_and_the_denial_is_recorded()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync("一人目の医師の訴え", "一人目の所見", "", "");
        var (second, secondStaff) = await LoginStaffAsync(s.Tenant, "test-user-15", "架空 医師二", Role.Physician);
        var deniedBefore = Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM access.authorization_denial"), System.Globalization.CultureInfo.InvariantCulture);

        var save = await SaveAsync(second, recordId, SaveBody(patientId, encounterId, revision, "二人目が書き換えた", "", "", ""));
        Assert.Equal(HttpStatusCode.Forbidden, save.StatusCode);
        Assert.Equal("urn:zero:problem:not-draft-author", await ProblemTypeAsync(save));
        var saveText = await save.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("一人目の医師の訴え", saveText, StringComparison.Ordinal); // 中身を返さない
        Assert.DoesNotContain("一人目の所見", saveText, StringComparison.Ordinal);

        var finalize = await FinalizeAsync(second, recordId, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.Forbidden, finalize.StatusCode);
        Assert.Equal("urn:zero:problem:not-draft-author", await ProblemTypeAsync(finalize));
        var finalizeText = await finalize.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("一人目の医師の訴え", finalizeText, StringComparison.Ordinal);

        // 拒否の記録が残る（誰が・いつ・何を。9.1）。下書きは変わらず、版はできない
        Assert.True(await CountAuditAsync(s.Tenant, "record.draft_saved", patientId, "denied") >= 1
                    || await CountAuditAsync(s.Tenant, "record.finalized", patientId, "denied") >= 1
                    || Convert.ToInt64(await ScalarAdminAsync("SELECT count(*) FROM access.authorization_denial"), System.Globalization.CultureInfo.InvariantCulture) > deniedBefore,
            "拒否の記録が監査にも拒否の表にもない");
        Assert.Equal(0, await CountVersionsAsync(s.Tenant));
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, encounterId));
        Assert.Equal(revision, (int)(await ListRecordsOkAsync(s.Physician, encounterId))["myDrafts"]![0]!["revision"]!);
        Assert.Equal(s.PhysicianStaff.StaffId, (Guid)(await ScalarAdminAsync("SELECT author FROM records.record_draft WHERE record_id = @r", ("r", Guid.Parse(recordId))))!);
        Assert.NotEqual(secondStaff.StaffId, s.PhysicianStaff.StaffId);
    }

    [Fact]
    [Trait("Req", "REQ-320-1")]
    [Trait("Hazard", "HZ-102")]
    [Trait("Hazard", "HZ-104")]
    public async Task a_second_physician_reusing_the_first_physicians_request_id_is_still_refused_and_gets_no_version()
    {
        // 冪等の照合（手順3）は同じ職員に限る。限らないと、他の医師が403でなく200で版の ID・確定日時を受け取る
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync();
        var (second, _) = await LoginStaffAsync(s.Tenant, "test-user-15", "架空 医師二", Role.Physician);
        var requestId = Guid.NewGuid();
        var first = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision, requestId);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var versionId = (string)(await JsonOf(first))!["versionId"]!;

        var reuse = await FinalizeAsync(second, recordId, patientId, encounterId, revision, requestId);

        Assert.Equal(HttpStatusCode.Forbidden, reuse.StatusCode);
        Assert.DoesNotContain(versionId, await reuse.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(1, await CountVersionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-302-4")]
    [Trait("Req", "NFR-012-3")]
    [Trait("Hazard", "HZ-102")]
    public async Task the_list_shows_only_the_own_draft_text_and_the_name_of_the_other_author_and_finalized_versions_to_both_physicians()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync("一人目の秘密の訴え", "", "", "");
        var (second, _) = await LoginStaffAsync(s.Tenant, "test-user-15", "架空 医師二", Role.Physician);
        var (secondRecord, secondRevision) = await CreateDraftOkAsync(second, encounterId, patientId); // 作成者ごとに1件なので、別の医師は同じ受付に書ける
        secondRevision = await SaveOkAsync(second, secondRecord, patientId, encounterId, secondRevision, "二人目の秘密の訴え", "", "", "");

        var forFirst = await ListRecordsOkAsync(s.Physician, encounterId);
        var rawFirst = await ListRecordsRawAsync(s.Physician, encounterId);
        var forSecond = await ListRecordsOkAsync(second, encounterId);
        var rawSecond = await ListRecordsRawAsync(second, encounterId);

        Assert.Equal("一人目の秘密の訴え", (string)Assert.Single(forFirst["myDrafts"]!.AsArray())!["subjective"]!);
        var other = Assert.Single(forFirst["otherDrafts"]!.AsArray())!;
        Assert.Equal(secondRecord, (string)other["recordId"]!);
        Assert.Equal("架空 医師二", (string)other["author"]!["displayName"]!);
        Assert.DoesNotContain("二人目の秘密の訴え", rawFirst, StringComparison.Ordinal); // 相手の4欄の文字が本文のどこにも出ない（生の本文で比べる）
        foreach (var field in new[] { "subjective", "objective", "assessment", "plan", "clinicalAt", "revision", "lastDraftedAt" })
            Assert.Null(other[field]); // 項目ごとに、他人の下書きには載せない（7.2）

        Assert.Equal("二人目の秘密の訴え", (string)Assert.Single(forSecond["myDrafts"]!.AsArray())!["subjective"]!);
        Assert.DoesNotContain("一人目の秘密の訴え", rawSecond, StringComparison.Ordinal);
        var otherForSecond = Assert.Single(forSecond["otherDrafts"]!.AsArray())!;
        Assert.Equal("架空 医師一", (string)otherForSecond["author"]!["displayName"]!);
        foreach (var field in new[] { "subjective", "objective", "assessment", "plan", "clinicalAt", "revision", "lastDraftedAt" })
            Assert.Null(otherForSecond[field]);

        // 確定した版は両方の医師に返る（全員分）
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision)).StatusCode);
        Assert.Single((await ListRecordsOkAsync(s.Physician, encounterId))["finalizedVersions"]!.AsArray());
        var seenBySecond = await ListRecordsOkAsync(second, encounterId);
        Assert.Equal("一人目の秘密の訴え", (string)Assert.Single(seenBySecond["finalizedVersions"]!.AsArray())!["subjective"]!);
        Assert.Equal("二人目の秘密の訴え", (string)Assert.Single(seenBySecond["myDrafts"]!.AsArray())!["subjective"]!);
        Assert.Empty(seenBySecond["otherDrafts"]!.AsArray());
    }

    // ---------- REQ-701：SOAP を書けるのは医師だけ ----------

    [Theory]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Admin)]
    public async Task REQ701_only_a_physician_can_create_save_finalize_or_read_records_other_roles_get_403_and_nothing_changes(Role role)
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync("医師の訴え", "", "", "");
        var user = await LoginAsync(s.Tenant, "test-user-16", "架空 職員", role);

        Assert.Equal(HttpStatusCode.Forbidden, (await CreateRecordAsync(user, encounterId, patientId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveAsync(user, recordId, SaveBody(patientId, encounterId, revision, "他職種の記載", "", "", ""))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await FinalizeAsync(user, recordId, patientId, encounterId, revision)).StatusCode);
        var read = await ListRecordsAsync(user, encounterId);
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.DoesNotContain("医師の訴え", await read.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        Assert.Equal(1, await CountRecordsAsync(s.Tenant));
        Assert.Equal(0, await CountVersionsAsync(s.Tenant));
        Assert.Equal(revision, (int)(await ListRecordsOkAsync(s.Physician, encounterId))["myDrafts"]![0]!["revision"]!);
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task REQ701_unauthenticated_requests_to_the_four_record_routes_are_401_and_change_nothing()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync();
        var anonymous = NewBrowser();

        Assert.Equal(HttpStatusCode.Unauthorized, (await CreateRecordAsync(anonymous, encounterId, patientId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ListRecordsAsync(anonymous, encounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SaveAsync(anonymous, recordId, SaveBody(patientId, encounterId, revision, "x", "", "", ""))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await FinalizeAsync(anonymous, recordId, patientId, encounterId, revision)).StatusCode);

        // 偽造リクエスト対策のトークンなしの書き込みは通らない（ログイン済みでも）
        var noToken = await s.Physician.SendAsync(HttpMethod.Put, $"{Rec}/{recordId}/draft", SaveBody(patientId, encounterId, revision, "x", "", "", ""), withAntiforgery: false);
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode); // 既存の試験（#234、#244）と同じ。口が別の形で作られて 404・405 になっても通らないようにする
        var noTokenFinalize = await s.Physician.SendAsync(HttpMethod.Post, $"{Rec}/{recordId}/finalize", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["versionNumber"] = 1, ["attemptNumber"] = 1, ["expectedRevision"] = revision }, withAntiforgery: false);
        Assert.Equal(HttpStatusCode.BadRequest, noTokenFinalize.StatusCode);
        var noTokenCreate = await s.Physician.SendAsync(HttpMethod.Post, $"{Enc}/{encounterId}/records", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["recordType"] = "physician_soap" }, withAntiforgery: false);
        Assert.Equal(HttpStatusCode.BadRequest, noTokenCreate.StatusCode); // 作成の口にも（口の数だけ置く）
        Assert.Equal(0, await CountVersionsAsync(s.Tenant));
        Assert.Equal(1, await CountRecordsAsync(s.Tenant));
    }

    // ---------- REQ-703：別の医療機関 ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task ISO_another_clinics_physician_cannot_read_create_save_or_finalize_and_the_answer_equals_that_of_a_nonexistent_id()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var patientA = await RegisterOkAsync(a.Clerk, Person(1));
        var encounterA = await CreateOkAsync(a.Clerk, CreateBody(patientA.Id, a));
        var (recordA, revisionA) = await CreateDraftOkAsync(a.Physician, encounterA, patientA.Id);
        revisionA = await SaveOkAsync(a.Physician, recordA, patientA.Id, encounterA, revisionA, "Aの訴え", "", "", "");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var missingEncounter = Guid.NewGuid().ToString();
        var missingRecord = Guid.NewGuid().ToString();

        static async Task<(HttpStatusCode, string)> Shape(Task<HttpResponseMessage> call)
        {
            var response = await call;
            return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        }

        var (listStatus, listBody) = await Shape(ListRecordsAsync(b.Physician, encounterA));
        var (missingListStatus, missingListBody) = await Shape(ListRecordsAsync(b.Physician, missingEncounter));
        Assert.Equal(HttpStatusCode.NotFound, listStatus);
        Assert.Equal(missingListStatus, listStatus);
        Assert.Equal(missingListBody.Replace(missingEncounter, "X", StringComparison.Ordinal), listBody.Replace(encounterA, "X", StringComparison.Ordinal));

        var (createStatus, createBody) = await Shape(CreateRecordAsync(b.Physician, encounterA, patientA.Id));
        var (missingCreateStatus, missingCreateBody) = await Shape(CreateRecordAsync(b.Physician, missingEncounter, patientA.Id));
        Assert.Equal(HttpStatusCode.NotFound, createStatus);
        Assert.Equal(missingCreateStatus, createStatus);
        Assert.Equal(missingCreateBody.Replace(missingEncounter, "X", StringComparison.Ordinal), createBody.Replace(encounterA, "X", StringComparison.Ordinal));

        var (saveStatus, saveBody) = await Shape(SaveAsync(b.Physician, recordA, SaveBody(patientA.Id, encounterA, revisionA, "Bが書き換え", "", "", "")));
        var (missingSaveStatus, missingSaveBody) = await Shape(SaveAsync(b.Physician, missingRecord, SaveBody(patientA.Id, encounterA, revisionA, "Bが書き換え", "", "", "")));
        Assert.Equal(HttpStatusCode.NotFound, saveStatus);
        Assert.Equal(missingSaveStatus, saveStatus);
        Assert.Equal(missingSaveBody.Replace(missingRecord, "X", StringComparison.Ordinal), saveBody.Replace(recordA, "X", StringComparison.Ordinal));

        var (finalizeStatus, finalizeBody) = await Shape(FinalizeAsync(b.Physician, recordA, patientA.Id, encounterA, revisionA));
        var (missingFinalizeStatus, missingFinalizeBody) = await Shape(FinalizeAsync(b.Physician, missingRecord, patientA.Id, encounterA, revisionA));
        Assert.Equal(HttpStatusCode.NotFound, finalizeStatus);
        Assert.Equal(missingFinalizeStatus, finalizeStatus);
        Assert.Equal(missingFinalizeBody.Replace(missingRecord, "X", StringComparison.Ordinal), finalizeBody.Replace(recordA, "X", StringComparison.Ordinal));

        Assert.Equal(0, await CountVersionsAsync(b.Tenant));
        Assert.Equal(0, await CountVersionsAsync(a.Tenant));
        Assert.Equal("Aの訴え", (string)(await ListRecordsOkAsync(a.Physician, encounterA))["myDrafts"]![0]!["subjective"]!);
        Assert.Equal(1, await CountRecordsAsync(a.Tenant));
        Assert.Equal(0, await CountRecordsAsync(b.Tenant));
    }

    // ---------- 監査・ログ・途中で止まった場合 ----------

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task AUDIT_create_save_finalize_and_list_leave_records_without_the_soap_text_and_logs_stay_clean()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, encounterId, patient.Id);
        revision = await SaveOkAsync(s.Physician, recordId, patient.Id, encounterId, revision, "秘匿SOAP-S", "秘匿SOAP-O", "秘匿SOAP-A", "秘匿SOAP-P");
        revision = await SaveOkAsync(s.Physician, recordId, patient.Id, encounterId, revision, "秘匿SOAP-S2", "秘匿SOAP-O", "秘匿SOAP-A", "秘匿SOAP-P");
        await ListRecordsOkAsync(s.Physician, encounterId);
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, recordId, patient.Id, encounterId, revision)).StatusCode);

        Assert.Equal(1, await CountAuditAsync(s.Tenant, "record.draft_created", patient.Id));
        Assert.Equal(2, await CountAuditAsync(s.Tenant, "record.draft_saved", patient.Id)); // 保存の操作の回数（作成は draft_created）
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "record.finalized", patient.Id));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "reception.status_changed", patient.Id)); // 確定による遷移（作成・取消を除く）
        Assert.True(await CountAuditAsync(s.Tenant, "patient.viewed", patient.Id) >= 1); // 記録の一覧は患者の閲覧の記録を残す（受付あり）

        foreach (var marker in new[] { "秘匿SOAP-S", "秘匿SOAP-O", "秘匿SOAP-A", "秘匿SOAP-P" })
            Assert.False(await AuditRowsContainAsync(s.Tenant, marker), marker);
        AssertLogsDoNotContain("秘匿SOAP", "架空　太郎", "カクウ");
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    [Trait("Hazard", "HZ-109")]
    public async Task stopped_midway_when_the_audit_cannot_be_written_no_record_draft_change_version_or_transition_is_left()
    {
        // 完了の定義の「途中で止まった」：監査を書けないときは、確定の版も受付の遷移も残らない（同じトランザクション。ADR-0012、11.1）
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync("確定前の訴え", "", "", "");
        var otherPatient = await RegisterOkAsync(s.Clerk, Person(2));
        var otherEncounter = await CreateOkAsync(s.Clerk, CreateBody(otherPatient.Id, s));
        var transitions = await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i", ("i", Guid.Parse(encounterId)));
        await using (var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var revoke = new Npgsql.NpgsqlCommand("REVOKE INSERT ON audit.audit_entry FROM zero_app", admin);
            await revoke.ExecuteNonQueryAsync(Ct);
        }

        var finalize = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);
        var save = await SaveAsync(s.Physician, recordId, SaveBody(patientId, encounterId, revision, "監査が書けない中の保存", "", "", ""));
        var create = await CreateRecordAsync(s.Physician, otherEncounter, otherPatient.Id); // 別の受付（同じ受付には下書きがあり、open-draft-exists で先に返る）

        Assert.All(new[] { finalize, save, create }, r => Assert.True((int)r.StatusCode >= 500, $"{(int)r.StatusCode}"));
        Assert.Equal(0, await CountVersionsAsync(s.Tenant));
        Assert.Equal(1, await CountRecordsAsync(s.Tenant));
        Assert.Equal(transitions, await ScalarAdminAsync("SELECT count(*) FROM reception.encounter_status_change WHERE encounter_id = @i", ("i", Guid.Parse(encounterId))));
        Assert.Equal("accepted", await ScalarAdminAsync("SELECT status FROM reception.encounter_state WHERE encounter_id = @i", ("i", Guid.Parse(encounterId))));
        Assert.Equal("確定前の訴え", await ScalarAdminAsync("SELECT subjective FROM records.record_draft WHERE record_id = @r", ("r", Guid.Parse(recordId))));
        Assert.Equal(revision, Convert.ToInt32(await ScalarAdminAsync("SELECT revision FROM records.record_draft WHERE record_id = @r", ("r", Guid.Parse(recordId))), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Null(await ScalarAdminAsync("SELECT finalized_version_id FROM records.record_draft WHERE record_id = @r", ("r", Guid.Parse(recordId))));
    }

    [Fact]
    [Trait("Req", "REQ-320-6")]
    [Trait("Hazard", "HZ-109")]
    [Trait("Hazard", "HZ-104")]
    public async Task stopped_midway_when_only_the_encounter_transition_cannot_be_written_the_version_is_not_left_either()
    {
        // 11.1：受付の遷移の書き込みだけを失敗させると、版も残らない（記録と受付の遷移は同じトランザクション）。
        // 監査を全体で止める試験では、トランザクションを分けた作りも通る。ここは遷移の表だけを止める
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync("確定前の訴え", "", "", "");
        await using (var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var revoke = new Npgsql.NpgsqlCommand("REVOKE INSERT ON reception.encounter_status_change FROM zero_app", admin);
            await revoke.ExecuteNonQueryAsync(Ct);
        }

        var finalize = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);

        Assert.True((int)finalize.StatusCode >= 500, $"{(int)finalize.StatusCode}");
        Assert.Equal(0, await CountVersionsAsync(s.Tenant)); // 版だけが確定済みとして残らない
        Assert.Null(await ScalarAdminAsync("SELECT finalized_version_id FROM records.record_draft WHERE record_id = @r", ("r", Guid.Parse(recordId))));
        Assert.Equal("accepted", await ScalarAdminAsync("SELECT status FROM reception.encounter_state WHERE encounter_id = @i", ("i", Guid.Parse(encounterId))));
        Assert.Equal(0L, await CountAuditAsync(s.Tenant, "record.finalized", patientId)); // 確定の監査も残らない
    }

    // ---------- 版番号を持ち、訂正を作り直しなしに足せる形（REQ-320 の5、REQ-321 のための形。ADR-0024） ----------

    [Fact]
    [Trait("Req", "REQ-320-5")]
    [Trait("Req", "REQ-321")]
    public async Task the_version_table_takes_a_next_version_row_with_a_reason_without_any_table_change_and_refuses_the_wrong_shapes()
    {
        var (s, patientId, encounterId, recordId, revision) = await OneDraftAsync("確定した訴え", "", "", "");
        var finalized = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.OK, finalized.StatusCode);
        var v1 = Guid.Parse((string)(await JsonOf(finalized))!["versionId"]!);

        // 訂正の API は M3。形だけを、所有者の接続で版2の行を足して確かめる（古い版を UPDATE しない。訂正済みは新しい版の有無で決まる）
        // #422 で置き換えた版の番号の列を足した（前の版を指すときは一つ前の番号。record-corrections.md 5.2）
        const string insert =
            "INSERT INTO records.record_version (id, tenant_id, record_id, patient_id, version_number, supersedes_version_id, supersedes_version_number, correction_reason, subjective, objective, assessment, plan, " +
            "clinical_at, last_drafted_at, author, finalized_by, patient_demographics_version, finalized_from_revision, finalize_request_id) " +
            "SELECT gen_random_uuid(), tenant_id, record_id, patient_id, @n, @sup, @supn, @reason, '訂正した訴え', objective, assessment, plan, clinical_at, last_drafted_at, author, finalized_by, " +
            "patient_demographics_version, 1, gen_random_uuid() FROM records.record_version WHERE id = @v1";

        async Task<string?> TryAsync(int number, Guid? supersedes, string? reason)
        {
            try
            {
                await using var connection = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
                await connection.OpenAsync(Ct);
                await using var command = new Npgsql.NpgsqlCommand(insert, connection);
                command.Parameters.AddWithValue("n", number);
                command.Parameters.AddWithValue("sup", supersedes is null ? DBNull.Value : supersedes);
                command.Parameters.AddWithValue("supn", NpgsqlTypes.NpgsqlDbType.Integer, supersedes is null ? DBNull.Value : number - 1);
                command.Parameters.AddWithValue("reason", reason is null ? DBNull.Value : reason);
                command.Parameters.AddWithValue("v1", v1);
                await command.ExecuteNonQueryAsync(Ct);
                return null;
            }
            catch (Npgsql.PostgresException ex)
            {
                return ex.SqlState;
            }
        }

        Assert.Equal("23514", await TryAsync(2, v1, null)); // 理由なしの訂正
        Assert.Equal("23514", await TryAsync(2, v1, "   ")); // 空白だけの理由
        Assert.Equal("23514", await TryAsync(2, v1, new string('あ', 501)));
        Assert.Equal("23514", await TryAsync(2, null, "架空の理由：誤記の訂正")); // 前の版を指さない
        Assert.Equal("23514", await TryAsync(1, v1, "架空の理由")); // 版1に理由・前の版は付けられない
        Assert.Equal("23505", await TryAsync(1, null, null)); // 版1は一度だけ
        Assert.Null(await TryAsync(2, v1, "架空の理由：誤記の訂正"));
        Assert.Equal("23505", await TryAsync(2, v1, "架空の理由：もう一度")); // 版2も一度だけ
        Assert.Equal(2, await CountVersionsAsync(s.Tenant));
        Assert.Equal("確定した訴え", await ScalarAdminAsync("SELECT subjective FROM records.record_version WHERE id = @i", ("i", v1))); // 古い版は変わらない
    }
}
