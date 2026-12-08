using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方の入力と確定（#421、リスクA）の受入試験のうち、確定（REQ-404）と、記録の確定・受付の状態との関係（H1、ADR-0036 の決定3）、権限・監査・途中で止まった場合。
/// 実装より先に qa が書いた。実装前なので Status=Pending。
/// 受入条件：「確定は医師だけで、看護師・管理栄養士・医事職員は 403 で何も書かれない」「確定した医師・日時が残り、確定した処方はアプリの接続から UPDATE・DELETE できない
/// （DB は Issue421PrescriptionDatabaseTests）」「二度送っても処方は一つで確定日時は変わらない」「確定の直前の確認に薬・量と単位と基準・1回量と1日量の併記・用法・日数の一覧が出る」
/// 「記録の確定と処方の確定の関係を設計メモで決め、決めたとおりに受付の状態が動く（3.3 の表）」。
/// 危険事象：HZ-104（二度押し）、HZ-105（処方のある受付の取消）、HZ-109（途中で止まる）。アレルギーの状態（REQ-402 の8、HZ-401）は画面の条件なので通し試験（web/e2e/prescription-mixups.e2e.ts）で見る。
/// 実装の PR で hazards.md に足す「記録の確定の後の処方の下書きが『診察終了』のまま漏れる」の事象は、H1_… の試験と結び付ける。
/// </summary>
public sealed class Issue421PrescriptionFinalizeAcceptanceTests : OrdersTestBase
{
    private async Task ForceAwaitingBillingAsync(Setup s, string encounterId)
    {
        // 会計連携の送信（BL-4）からの遷移は API の入口がこの試験から使えないので、管理用の接続で遷移の行と今の状態を足す（TenantExportTestBase と同じ形）
        await using var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("""
            WITH last AS (SELECT sequence, to_status FROM reception.encounter_status_change WHERE tenant_id = @t AND encounter_id = @e ORDER BY sequence DESC LIMIT 1),
            ins AS (
              INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, reason, source_id, changed_at, changed_by)
              SELECT gen_random_uuid(), @t, @e, sequence + 1, to_status, 'awaiting_billing', 'billing_submitted', NULL, gen_random_uuid(), now(), @by FROM last
              RETURNING sequence, changed_at)
            UPDATE reception.encounter_state st SET status = 'awaiting_billing', last_sequence = ins.sequence, updated_at = ins.changed_at
            FROM ins WHERE st.tenant_id = @t AND st.encounter_id = @e
            """, admin);
        command.Parameters.AddWithValue("t", s.Tenant.Id);
        command.Parameters.AddWithValue("e", Guid.Parse(encounterId));
        command.Parameters.AddWithValue("by", s.ClerkStaffId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }

    /// <summary>医師の SOAP の記録を作り、1文字書いて確定を送る（応答を返す）。</summary>
    private static async Task<HttpResponseMessage> FinalizeSoapAsync(Setup s, string patientId, string encounterId)
    {
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, encounterId, patientId);
        revision = await SaveOkAsync(s.Physician, recordId, patientId, encounterId, revision, "架空の訴え", "", "", "");
        return await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision);
    }

    // ---------- REQ-404 の1・2：確定 ----------

    [Fact]
    [Trait("Req", "REQ-404-1")]
    [Trait("Req", "REQ-404-2")]
    public async Task REQ404_1_2_a_physician_finalizes_and_the_server_records_who_and_when_and_the_encounter_status_does_not_change()
    {
        var (s, m, patientId, encounterId) = await OneEncounterAsync();
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, encounterId, patientId)).StatusCode);
        var (rx, revision) = await CreateRxOkAsync(s.Physician, encounterId, patientId);
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision, StandardLine(m, 1), Line(m, 2, DrugZ, Uniform("1"), Qd, "28"));

        var response = await FinalizeRxAsync(s.Physician, rx, patientId, encounterId, revision);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        Assert.Equal(rx, (string)json["prescriptionId"]!);
        Assert.Equal(1, (int)json["versionNumber"]!);
        Assert.Equal("in_examination", (string)json["encounterStatus"]!); // 処方の確定は受付の状態を変えない（3.3）
        Assert.Equal("in_examination", await StatusOfAsync(s.Clerk, encounterId));
        Assert.DoesNotContain(DrugAName, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal); // 書き込みの応答は中身を返さない

        var finalized = Assert.Single((await ListRxOkAsync(s.Physician, encounterId))["finalized"]!.AsArray())!;
        Assert.Equal((string)json["versionId"]!, (string)finalized["versionId"]!);
        Assert.Equal(s.PhysicianStaff.StaffId.ToString(), (string)finalized["finalizedBy"]!["staffId"]!);
        Assert.False(string.IsNullOrEmpty((string?)finalized["finalizedBy"]!["displayName"]));
        var finalizedAt = finalized["finalizedAt"]!.GetValue<DateTimeOffset>();
        Assert.Equal(json["finalizedAt"]!.GetValue<DateTimeOffset>(), finalizedAt);
        Assert.Equal(2, finalized["lines"]!.AsArray().Count);
        Assert.Null(finalized["lines"]![0]!["availability"]); // 確定した版の行には availability を付けない（7.3）
        Assert.Empty((await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]!.AsArray());

        // DB：確定した人はサーバーが ICurrentUser から入れ、時刻は DB の now()
        Assert.Equal(s.PhysicianStaff.StaffId, (Guid)(await ScalarAdminAsync("SELECT finalized_by FROM orders.prescription_version WHERE prescription_id = @r", ("r", Guid.Parse(rx))))!);
        Assert.Equal(revision, Convert.ToInt32(await ScalarAdminAsync("SELECT finalized_from_revision FROM orders.prescription_version WHERE prescription_id = @r", ("r", Guid.Parse(rx))), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "prescription.finalized", patientId));
    }

    [Fact]
    [Trait("Req", "REQ-404-2")]
    public async Task REQ404_2_a_finalize_body_with_a_client_finalized_time_or_staff_is_refused_or_ignored()
    {
        var (s, m, patientId, encounterId, rx, revision) = await OneRxDraftAsync();
        var (_, otherStaff) = await LoginStaffAsync(s.Tenant, "test-user-22", "架空 医師三", Role.Physician);
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = revision,
            ["acknowledgedNoteLines"] = new JsonArray(), ["finalizedAt"] = "2020-01-01T00:00:00Z", ["finalizedBy"] = otherStaff.StaffId.ToString(),
        };

        var response = await s.Physician.PostAsync($"{Rx}/{rx}/finalize", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); // 本文の知らない項目は 400（7節）
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
        _ = m;
    }

    [Theory]
    [Trait("Req", "REQ-404-1")]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Admin)]
    public async Task REQ404_1_only_a_physician_can_create_save_finalize_discard_or_read_prescriptions_other_roles_get_403_and_nothing_is_written(Role role)
    {
        var (s, m, patientId, encounterId, rx, revision) = await OneRxDraftAsync();
        var user = await LoginAsync(s.Tenant, "test-user-23", "架空 職員", role);
        var contents = await CountRxContentsAsync(s.Tenant);

        Assert.Equal(HttpStatusCode.Forbidden, (await CreateRxAsync(user, encounterId, patientId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SaveRxAsync(user, rx, RxSaveBody(patientId, encounterId, revision, StandardLine(m, 1, "3")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await FinalizeRxAsync(user, rx, patientId, encounterId, revision)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await DiscardRxAsync(user, rx, patientId, encounterId, revision)).StatusCode);
        var read = await ListRxAsync(user, encounterId);
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
        Assert.DoesNotContain(DrugAName, await read.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await SourcesAsync(user, encounterId)).StatusCode);

        Assert.Equal(1, await CountPrescriptionsAsync(s.Tenant));
        Assert.Equal(contents, await CountRxContentsAsync(s.Tenant));
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
        Assert.Null(await ScalarAdminAsync("SELECT discarded_at FROM orders.prescription_draft WHERE prescription_id = @r", ("r", Guid.Parse(rx))));
        Assert.True(await CountAsync("SELECT count(*) FROM access.authorization_denial") >= 1); // 拒否の記録は残す（6.3）
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task REQ701_unauthenticated_or_antiforgery_less_requests_to_the_prescription_routes_change_nothing()
    {
        var (s, m, patientId, encounterId, rx, revision) = await OneRxDraftAsync();
        var anonymous = NewBrowser();

        Assert.Equal(HttpStatusCode.Unauthorized, (await CreateRxAsync(anonymous, encounterId, patientId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ListRxAsync(anonymous, encounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SourcesAsync(anonymous, encounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SaveRxAsync(anonymous, rx, RxSaveBody(patientId, encounterId, revision, StandardLine(m)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await FinalizeRxAsync(anonymous, rx, patientId, encounterId, revision)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await DiscardRxAsync(anonymous, rx, patientId, encounterId, revision)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Masters}/drugs?q=ZX")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Masters}/usages")).StatusCode);

        // 偽造リクエスト対策のトークンなしの書き込みは、口の数だけ通らない
        var finalizeBody = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = revision, ["acknowledgedNoteLines"] = new JsonArray() };
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Physician.SendAsync(HttpMethod.Post, $"{Rx}/{rx}/finalize", finalizeBody, withAntiforgery: false)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Physician.SendAsync(HttpMethod.Put, $"{Rx}/{rx}/draft", RxSaveBody(patientId, encounterId, revision, StandardLine(m)), withAntiforgery: false)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Physician.SendAsync(HttpMethod.Post, $"{Rx}/{rx}/discard", new JsonObject { ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = revision }, withAntiforgery: false)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Physician.SendAsync(HttpMethod.Post, $"{Enc}/{encounterId}/prescriptions", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId }, withAntiforgery: false)).StatusCode);

        Assert.Equal(1, await CountPrescriptionsAsync(s.Tenant));
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
    }

    // ---------- REQ-404 の3：二度送り ----------

    [Fact]
    [Trait("Req", "REQ-404-3")]
    [Trait("Hazard", "HZ-104")]
    public async Task REQ404_3_finalize_twice_with_the_same_request_id_returns_the_same_version_and_the_finalized_time_does_not_change()
    {
        var (s, _, patientId, encounterId, rx, revision) = await OneRxDraftAsync();
        var requestId = Guid.NewGuid();

        var first = await FinalizeRxAsync(s.Physician, rx, patientId, encounterId, revision, requestId);
        var firstJson = (await JsonOf(first))!;
        Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await FinalizeRxAsync(s.Physician, rx, patientId, encounterId, revision, requestId);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var secondJson = (await JsonOf(second))!;
        Assert.Equal((string)firstJson["versionId"]!, (string)secondJson["versionId"]!);
        Assert.Equal(firstJson["finalizedAt"]!.GetValue<DateTimeOffset>(), secondJson["finalizedAt"]!.GetValue<DateTimeOffset>());
        Assert.Equal(1, await CountRxVersionsAsync(s.Tenant));
        Assert.Equal(1, await CountPrescriptionsAsync(s.Tenant));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "prescription.finalized", patientId));

        // 新しい requestId での2回目は確定済み（409）、同じ requestId で別の revision は使い回し（409）
        var again = await FinalizeRxAsync(s.Physician, rx, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(ProblemOf("draft-already-finalized"), await ProblemTypeAsync(again));
        var reused = await FinalizeRxAsync(s.Physician, rx, patientId, encounterId, revision + 1, requestId);
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(reused));
        Assert.Equal(1, await CountRxVersionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-404-3")]
    [Trait("Hazard", "HZ-104")]
    public async Task REQ404_3_finalize_sent_at_the_same_time_with_or_without_the_same_request_id_makes_one_version()
    {
        var (s, _, patientId, encounterId, rx, revision) = await OneRxDraftAsync();
        var requestId = Guid.NewGuid();

        var same = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => FinalizeRxAsync(s.Physician, rx, patientId, encounterId, revision, requestId)));
        Assert.All(same, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Single((await Task.WhenAll(same.Select(async r => (string)(await JsonOf(r))!["versionId"]!))).Distinct());
        Assert.Equal(1, await CountRxVersionsAsync(s.Tenant));

        // 別の処方で、別々の requestId を同時に送る：版は1つ、ほかは 409
        var (rx2, rev2) = await CreateRxOkAsync(s.Physician, encounterId, patientId);
        rev2 = await SaveRxOkAsync(s.Physician, rx2, patientId, encounterId, rev2, StandardLine(await OrdersMasterOfAsync(s), 1));
        var different = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => FinalizeRxAsync(s.Physician, rx2, patientId, encounterId, rev2)));
        Assert.Equal(1, different.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(different.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        Assert.Equal(2, await CountRxVersionsAsync(s.Tenant));
    }

    private async Task<MasterIds> OrdersMasterOfAsync(Setup s) => new(
        (Guid)(await ScalarAdminAsync("SELECT release_id FROM orders.master_current WHERE tenant_id = @t AND kind = 'drug'", ("t", s.Tenant.Id)))!,
        (Guid)(await ScalarAdminAsync("SELECT release_id FROM orders.master_current WHERE tenant_id = @t AND kind = 'usage'", ("t", s.Tenant.Id)))!);

    [Fact]
    [Trait("Req", "REQ-404-3")]
    [Trait("Hazard", "HZ-104")]
    public async Task REQ404_3_create_twice_with_the_same_request_id_makes_one_prescription_and_reuse_for_another_encounter_is_409()
    {
        var (s, _, p1, e1, p2, e2) = await TwoPatientsAsync();
        var requestId = Guid.NewGuid();
        var first = await CreateRxAsync(s.Physician, e1, p1, requestId);
        var second = await CreateRxAsync(s.Physician, e1, p1, requestId);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.True(second.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created);
        Assert.Equal((string)(await JsonOf(first))!["prescriptionId"]!, (string)(await JsonOf(second))!["prescriptionId"]!);
        var other = await CreateRxAsync(s.Physician, e2, p2, requestId);
        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(other));
        Assert.Equal(1, await CountPrescriptionsAsync(s.Tenant));
        Assert.Equal((0L, 0L, 0L, 0L), await RowsOfPatientAsync(p2));
    }

    [Fact]
    [Trait("Req", "REQ-404-5")]
    [Trait("Hazard", "HZ-104")]
    public async Task REQ404_5_a_stale_revision_is_409_on_save_finalize_and_discard_and_the_physician_only_finalizes_what_was_reviewed()
    {
        var (s, m, patientId, encounterId, rx, revision) = await OneRxDraftAsync();
        var reviewed = revision;
        var newer = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision, StandardLine(m, 1, "3")); // 別のタブで量を変えた

        var save = await SaveRxAsync(s.Physician, rx, RxSaveBody(patientId, encounterId, reviewed, StandardLine(m, 1, "2")));
        Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
        Assert.Equal(ProblemOf("draft-revision-conflict"), await ProblemTypeAsync(save));
        var finalize = await FinalizeRxAsync(s.Physician, rx, patientId, encounterId, reviewed);
        Assert.Equal(HttpStatusCode.Conflict, finalize.StatusCode);
        Assert.Equal(ProblemOf("draft-revision-conflict"), await ProblemTypeAsync(finalize));
        var discard = await DiscardRxAsync(s.Physician, rx, patientId, encounterId, reviewed);
        Assert.Equal(HttpStatusCode.Conflict, discard.StatusCode);
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));

        // 見た revision で確定すると、確定した版はその revision の中身（3錠）そのものを指す
        var versionId = await FinalizeRxOkAsync(s.Physician, rx, patientId, encounterId, newer);
        Assert.Equal(3m, Dec((await ListRxOkAsync(s.Physician, encounterId))["finalized"]![0]!["lines"]![0]!["dose"]!["amount"]));
        Assert.Equal(
            (Guid)(await ScalarAdminAsync("SELECT content_id FROM orders.prescription_draft WHERE prescription_id = @r", ("r", Guid.Parse(rx))))!,
            (Guid)(await ScalarAdminAsync("SELECT content_id FROM orders.prescription_version WHERE id = @v", ("v", Guid.Parse(versionId))))!);
    }

    [Fact]
    [Trait("Req", "REQ-404-5")]
    [Trait("Req", "REQ-402-14")]
    public async Task REQ404_5_the_review_before_finalize_lists_drug_amount_unit_basis_once_and_daily_usage_and_days_for_every_line()
    {
        // OneRxDraftAsync の既定の1行（架空薬A錠 1.5錠 1回量・製剤量、1日3回毎食後、28日）で確かめる
        var (s, _, _, encounterId, _, _) = await OneRxDraftAsync();
        var draft = (await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]![0]!;
        var line = draft["lines"]![0]!;
        Assert.Equal(DrugAName, (string)line["drugName"]!);
        Assert.Equal("錠", (string)line["unitLabel"]!);
        Assert.Equal("1日3回 毎食後", (string)line["usageName"]!);
        Assert.Equal(28m, Dec(line["duration"]!["value"]));
        Assert.Equal("days", (string)line["duration"]!["kind"]!);
        var review = ReviewLine(draft, 1);
        Assert.Equal(1.5m, Dec(review["once"]!["amount"]));
        Assert.Equal("錠", (string)review["once"]!["unitLabel"]!);
        Assert.Equal("once", (string)review["once"]!["per"]!);
        Assert.Equal("product", (string)review["once"]!["substance"]!);
        Assert.Equal(4.5m, Dec(review["daily"]!["amount"]));
        Assert.Empty(review["blocking"]!.AsArray());
    }

    // ---------- H1：記録の確定・受付の状態（3.3 の表、6.5） ----------

    [Fact]
    [Trait("Req", "REQ-404")]
    [Trait("Req", "REQ-320-6")]
    public async Task H1_a_record_cannot_be_finalized_while_a_prescription_draft_is_open_and_after_finalizing_or_discarding_it_the_encounter_moves_to_examination_finished()
    {
        var (s, m, patientId, encounterId) = await OneEncounterAsync();
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, encounterId, patientId)).StatusCode);
        var (kept, keptRev) = await CreateRxOkAsync(s.Physician, encounterId, patientId);
        keptRev = await SaveRxOkAsync(s.Physician, kept, patientId, encounterId, keptRev, StandardLine(m));
        var (dropped, droppedRev) = await CreateRxOkAsync(s.Physician, encounterId, patientId);
        var (recordId, recordRev) = await CreateDraftOkAsync(s.Physician, encounterId, patientId);
        recordRev = await SaveOkAsync(s.Physician, recordId, patientId, encounterId, recordRev, "架空の訴え", "", "", "");

        // 下書きが2件ある：記録の確定は 409 open-prescription-drafts、状態は変わらない、記録の版もできない
        var refused = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, recordRev);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemOf("open-prescription-drafts"), await ProblemTypeAsync(refused));
        Assert.DoesNotContain(DrugAName, await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal); // 件数と作成者だけ（中身を返さない）
        Assert.Equal("in_examination", await StatusOfAsync(s.Clerk, encounterId));
        Assert.Equal(0, await CountVersionsAsync(s.Tenant));

        // 1件を確定しても、もう1件が残る間は記録を確定できない（処方の確定は状態を変えない）
        await FinalizeRxOkAsync(s.Physician, kept, patientId, encounterId, keptRev);
        Assert.Equal("in_examination", await StatusOfAsync(s.Clerk, encounterId));
        Assert.Equal(HttpStatusCode.Conflict, (await FinalizeAsync(s.Physician, recordId, patientId, encounterId, recordRev)).StatusCode);

        // 残りを破棄する（行は消さない。二度目も同じ 200）
        Assert.Equal(HttpStatusCode.OK, (await DiscardRxAsync(s.Physician, dropped, patientId, encounterId, droppedRev)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await DiscardRxAsync(s.Physician, dropped, patientId, encounterId, droppedRev)).StatusCode);
        Assert.Equal(2, await CountPrescriptionsAsync(s.Tenant));
        Assert.NotNull(await ScalarAdminAsync("SELECT discarded_at FROM orders.prescription_draft WHERE prescription_id = @r", ("r", Guid.Parse(dropped))));
        Assert.Equal(s.PhysicianStaff.StaffId, (Guid)(await ScalarAdminAsync("SELECT discarded_by FROM orders.prescription_draft WHERE prescription_id = @r", ("r", Guid.Parse(dropped))))!);
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "prescription.draft_discarded", patientId));
        // 破棄した下書きは確定できない
        var finalizeDiscarded = await FinalizeRxAsync(s.Physician, dropped, patientId, encounterId, droppedRev);
        Assert.Equal(HttpStatusCode.Conflict, finalizeDiscarded.StatusCode);
        Assert.Equal(ProblemOf("draft-discarded"), await ProblemTypeAsync(finalizeDiscarded));

        var finalize = await FinalizeAsync(s.Physician, recordId, patientId, encounterId, recordRev);
        Assert.Equal(HttpStatusCode.OK, finalize.StatusCode);
        Assert.Equal("examination_finished", await StatusOfAsync(s.Clerk, encounterId));
    }

    [Fact]
    [Trait("Req", "REQ-404")]
    [Trait("Req", "REQ-320-6")]
    [Trait("Req", "NFR-012-3")]
    public async Task H1_another_physicians_open_prescription_draft_also_blocks_the_record_finalize()
    {
        var (s, m, patientId, encounterId) = await OneEncounterAsync();
        var (second, _) = await LoginStaffAsync(s.Tenant, "test-user-24", "架空 医師四", Role.Physician);
        var (rx, _) = await CreateRxOkAsync(second, encounterId, patientId);
        _ = rx;

        var response = await FinalizeSoapAsync(s, patientId, encounterId);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ProblemOf("open-prescription-drafts"), await ProblemTypeAsync(response));
        Assert.NotEqual("examination_finished", await StatusOfAsync(s.Clerk, encounterId));
        _ = m;
    }

    [Theory]
    [Trait("Req", "REQ-404")]
    [Trait("Req", "REQ-320-6")]
    [InlineData("examination_finished", false)]
    [InlineData("examination_finished", true)]
    [InlineData("awaiting_billing", false)]
    [InlineData("awaiting_billing", true)]
    public async Task H1_after_the_record_is_finalized_creating_or_copying_a_prescription_is_409_encounter_examination_finished_and_adds_no_row(string status, bool copy)
    {
        var (s, m, patientId, encounterId) = await OneEncounterAsync();
        var (_, source) = await FinalizedRxAsync(s, m, patientId, encounterId);
        Assert.Equal(HttpStatusCode.OK, (await FinalizeSoapAsync(s, patientId, encounterId)).StatusCode);
        if (status == "awaiting_billing") await ForceAwaitingBillingAsync(s, encounterId);
        Assert.Equal(status, await StatusOfAsync(s.Clerk, encounterId));
        var before = await RowsOfPatientAsync(patientId);

        var response = await CreateRxAsync(s.Physician, encounterId, patientId, copyFromVersionId: copy ? source : null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ProblemOf("encounter-examination-finished"), await ProblemTypeAsync(response));
        Assert.Equal(before, await RowsOfPatientAsync(patientId));
        Assert.Equal(status, await StatusOfAsync(s.Clerk, encounterId));
    }

    [Fact]
    [Trait("Req", "REQ-103-5")]
    [Trait("Hazard", "HZ-105")]
    public async Task H1_an_encounter_with_a_prescription_draft_or_version_cannot_be_cancelled_and_a_cancelled_encounter_cannot_get_or_finalize_a_prescription()
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var (rx, _) = await CreateRxOkAsync(s.Physician, e1, p1);
        _ = rx;

        var cancel = await CancelAsync(s.Clerk, e1, p1, "試験の取消");
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        Assert.Equal(ProblemOf("encounter-has-records"), await ProblemTypeAsync(cancel));
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, e1));

        // 取消の受付には処方を作れない（写すときも）
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, e2, p2, "試験の取消")).StatusCode);
        var create = await CreateRxAsync(s.Physician, e2, p2);
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        Assert.Equal(ProblemOf("encounter-cancelled"), await ProblemTypeAsync(create));
        Assert.Equal((0L, 0L, 0L, 0L), await RowsOfPatientAsync(p2));
        _ = m;
    }

    [Fact]
    [Trait("Req", "REQ-103-5")]
    [Trait("Hazard", "HZ-105")]
    public async Task H1_a_cancel_and_a_prescription_create_sent_at_the_same_time_never_leave_a_cancelled_encounter_with_a_prescription()
    {
        // 医療機関とマスタは1回だけ用意し（同じ医療機関コードを繰り返し作らない）、繰り返しごとに別の患者と受付を作る。
        var (s, _, _, _) = await OneEncounterAsync();
        for (var i = 0; i < 5; i++)
        {
            var patientId = (await RegisterOkAsync(s.Clerk, Person(i + 2))).Id;
            var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patientId, s));
            var create = CreateRxAsync(s.Physician, encounterId, patientId);
            var cancel = CancelAsync(s.Clerk, encounterId, patientId, "試験の同時の取消");
            await Task.WhenAll(create, cancel);
            var status = await StatusOfAsync(s.Clerk, encounterId);
            var rows = (await RowsOfEncounterAsync(encounterId)).Prescriptions;
            Assert.False(status == "cancelled" && rows > 0, $"取消の受付に処方が {rows} 件ある（{i} 回目）");
        }
    }

    // ---------- 監査・ログ・途中で止まった場合 ----------

    [Fact]
    [Trait("Req", "REQ-702")]
    public async Task AUDIT_create_save_finalize_discard_and_list_leave_audit_entries_without_drug_names_amounts_or_notes_and_logs_stay_clean()
    {
        var (s, m, patientId, encounterId) = await OneEncounterAsync();
        var (rx, revision) = await CreateRxOkAsync(s.Physician, encounterId, patientId);
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision, StandardLine(m, 1, "1.5", "秘匿補足ノート"));
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision, StandardLine(m, 1, "2.5", "秘匿補足ノート"));
        await ListRxOkAsync(s.Physician, encounterId);
        await FinalizeRxOkAsync(s.Physician, rx, patientId, encounterId, revision);
        var (rx2, rev2) = await CreateRxOkAsync(s.Physician, encounterId, patientId);
        Assert.Equal(HttpStatusCode.OK, (await DiscardRxAsync(s.Physician, rx2, patientId, encounterId, rev2)).StatusCode);

        Assert.Equal(2, await CountAuditAsync(s.Tenant, "prescription.draft_created", patientId));
        Assert.Equal(2, await CountAuditAsync(s.Tenant, "prescription.draft_saved", patientId));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "prescription.finalized", patientId));
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "prescription.draft_discarded", patientId));
        Assert.True(await CountAuditAsync(s.Tenant, "patient.viewed", patientId) >= 1); // 一覧は患者の閲覧の記録を残す（7節）

        foreach (var marker in new[] { "秘匿補足ノート", DrugAName, "架空薬A" })
            Assert.False(await AuditRowsContainAsync(s.Tenant, marker), marker);
        AssertLogsDoNotContain("秘匿補足ノート", "架空薬A", "架空　太郎", "カクウ");
    }

    [Fact]
    [Trait("Req", "REQ-702")]
    [Trait("Hazard", "HZ-109")]
    public async Task stopped_midway_when_the_audit_cannot_be_written_no_prescription_content_version_or_discard_is_left()
    {
        var (s, m, patientId, encounterId, rx, revision) = await OneRxDraftAsync();
        var otherPatient = await RegisterOkAsync(s.Clerk, Person(2));
        var otherEncounter = await CreateOkAsync(s.Clerk, CreateBody(otherPatient.Id, s));
        var contents = await CountRxContentsAsync(s.Tenant);
        await using (var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var revoke = new Npgsql.NpgsqlCommand("REVOKE INSERT ON audit.audit_entry FROM zero_app", admin);
            await revoke.ExecuteNonQueryAsync(Ct);
        }

        var finalize = await FinalizeRxAsync(s.Physician, rx, patientId, encounterId, revision);
        var save = await SaveRxAsync(s.Physician, rx, RxSaveBody(patientId, encounterId, revision, StandardLine(m, 1, "3")));
        var discard = await DiscardRxAsync(s.Physician, rx, patientId, encounterId, revision);
        var create = await CreateRxAsync(s.Physician, otherEncounter, otherPatient.Id);

        Assert.All(new[] { finalize, save, discard, create }, r => Assert.True((int)r.StatusCode >= 500, $"{(int)r.StatusCode}"));
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
        Assert.Equal(contents, await CountRxContentsAsync(s.Tenant));
        Assert.Equal(1, await CountPrescriptionsAsync(s.Tenant));
        Assert.Null(await ScalarAdminAsync("SELECT finalized_version_id FROM orders.prescription_draft WHERE prescription_id = @r", ("r", Guid.Parse(rx))));
        Assert.Null(await ScalarAdminAsync("SELECT discarded_at FROM orders.prescription_draft WHERE prescription_id = @r", ("r", Guid.Parse(rx))));
        Assert.Equal(revision, Convert.ToInt32(await ScalarAdminAsync("SELECT revision FROM orders.prescription_draft WHERE prescription_id = @r", ("r", Guid.Parse(rx))), System.Globalization.CultureInfo.InvariantCulture));
    }
}
