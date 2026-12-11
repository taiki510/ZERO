using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査の指示（#532、リスクA）の受入試験のうち、作成・保存・確定・取消の流れと、権限、患者と受付の照合（H2）、二度送り、記録の確定との関係（H1）、マスタ、セット、時系列。
/// 実装より先に qa が書いた。設計メモの対応：LO-3・LO-4・LO-5・LO-8・LO-9・LO-10（11.1）。
/// 受入条件：「検査マスタとセットから選び、日（当日・次回の受診時・日付）と外注か院内かを付けて指示できる」「確定できるのは医師だけ」
/// 「受付の患者と指示の患者が一致しなければ保存できない（サーバーで確かめる）」「確定した指示が患者の時系列に出る」「確定は REQ-410 の3の取消まで（訂正は作らない）」。
/// </summary>
public sealed class Issue532LabOrderAcceptanceTests : Issue532LabTestBase
{
    // ---------- 流れ（REQ-410 の1〜3） ----------

    [Fact]
    [Trait("Req", "REQ-410-1")]
    [Trait("Req", "REQ-410-2")]
    public async Task LO_flow_physician_picks_tests_date_and_destination_saves_and_finalizes_and_the_list_shows_the_current_version_with_master_source_and_version()
    {
        var c = await TwoLabPatientsAsync();
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);

        // 作成した直後の中身は空のまま：日も外注か院内かも、サーバーは既定を入れない（4.4）
        var empty = await ListLabOkAsync(c.S.Physician, c.E1);
        Assert.Equal(c.E1, (string)empty["encounterId"]!);
        Assert.Equal(c.P1, (string)empty["patientId"]!);
        var draft = Assert.Single(empty["myDrafts"]!.AsArray())!;
        Assert.Null(draft["timing"]);
        Assert.Null(draft["destination"]);
        Assert.Empty(draft["items"]!.AsArray());

        // 日と外注か院内かを選ぶ前は確定できない（400 lab-order-incomplete）
        revision = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, null, null, null, LabItem(c.M, 1, Hba1c)));
        var incomplete = await FinalizeLabAsync(c.S.Physician, id, c.P1, c.E1, revision);
        Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);
        Assert.Equal(ProblemOf("lab-order-incomplete"), await ProblemTypeAsync(incomplete));
        Assert.Equal(0, await CountLabVersionsAsync(c.S.Tenant));

        // 検査がないままでも確定できない
        revision = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "next_visit", "outside", null));
        var noItems = await FinalizeLabAsync(c.S.Physician, id, c.P1, c.E1, revision);
        Assert.Equal(HttpStatusCode.BadRequest, noItems.StatusCode);
        Assert.Equal(ProblemOf("lab-order-incomplete"), await ProblemTypeAsync(noItems));

        revision = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "next_visit", "outside", null, LabItem(c.M, 1, Hba1c), LabItem(c.M, 2, Fpg)));
        var versionId = await FinalizeLabOkAsync(c.S.Physician, id, c.P1, c.E1, revision);

        var list = await ListLabOkAsync(c.S.Physician, c.E1);
        Assert.Empty(list["myDrafts"]!.AsArray());
        var finalized = Assert.Single(list["finalized"]!.AsArray())!;
        Assert.Equal(id, (string)finalized["labOrderId"]!);
        Assert.Equal(versionId, (string)finalized["versionId"]!);
        Assert.Equal("next_visit", (string)finalized["timing"]!);
        Assert.Equal("outside", (string)finalized["destination"]!);
        Assert.Equal(["HbA1c", "空腹時血糖"], finalized["items"]!.AsArray().Select(i => (string)i!["name"]!).ToArray());
        Assert.All(finalized["items"]!.AsArray(), i =>
        {
            Assert.Equal(LabSource, (string)i!["source"]!); // 行ごとの出典と版が残る（ADR-0036 の決定2）
            Assert.Equal("2026.12.1", (string)i["version"]!);
        });
        Assert.Equal(1, await CountLabVersionsAsync(c.S.Tenant));
        // 確定しても受付の状態は変わらない（6.3）
        Assert.Equal("accepted", await StatusOfAsync(c.S.Clerk, c.E1));
        // 進み具合は、結果（M3-04）がない間は「指示済み」だけ（4.3）
        Assert.Equal("Ordered", (string)finalized["progress"]!, ignoreCase: true);
    }

    [Fact]
    [Trait("Req", "REQ-410-2")]
    public async Task LO_date_timing_needs_a_date_after_the_order_day_and_the_date_is_kept_on_the_finalized_version()
    {
        var c = await TwoLabPatientsAsync();
        var today = await ServiceDateOfAsync(c.S.Clerk, c.E1);
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);

        // 診療日と同じ日・以前の日付は 400（当日は same_day を使う）。DB の CHECK も拒む（LO-1）
        foreach (var bad in new[] { today, Iso(today, -1) })
        {
            var response = await SaveLabAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "date", "inside", bad, LabItem(c.M, 1, Hba1c)));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(ProblemOf("scheduled-on-not-after-order-date"), await ProblemTypeAsync(response));
        }

        // 日付がないのに date、date でないのに日付、が 400
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveLabAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "date", "inside", null, LabItem(c.M, 1, Hba1c)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveLabAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "next_visit", "inside", Iso(today, 7), LabItem(c.M, 1, Hba1c)))).StatusCode);
        // 知らない値・知らない項目
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveLabAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "tomorrow", "inside", null, LabItem(c.M, 1, Hba1c)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveLabAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "same_day", "home", null, LabItem(c.M, 1, Hba1c)))).StatusCode);
        var unknownField = LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(c.M, 1, Hba1c));
        unknownField["recommended"] = true;
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveLabAsync(c.S.Physician, id, unknownField)).StatusCode);

        var target = Iso(today, 14);
        revision = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "date", "inside", target, LabItem(c.M, 1, Urine)));
        await FinalizeLabOkAsync(c.S.Physician, id, c.P1, c.E1, revision);
        var finalized = Assert.Single((await ListLabOkAsync(c.S.Physician, c.E1))["finalized"]!.AsArray())!;
        Assert.Equal("date", (string)finalized["timing"]!);
        Assert.Equal(target, (string)finalized["scheduledOn"]!);
        Assert.Equal("inside", (string)finalized["destination"]!);
    }

    [Fact]
    [Trait("Req", "REQ-410-1")]
    public async Task LO_master_the_same_test_twice_or_an_unknown_or_unavailable_code_or_an_old_release_is_refused_and_a_retired_test_cannot_be_finalized()
    {
        var c = await TwoLabPatientsAsync();
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);

        var twice = await SaveLabAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(c.M, 1, Hba1c), LabItem(c.M, 2, Hba1c)));
        Assert.Equal(HttpStatusCode.BadRequest, twice.StatusCode);
        Assert.Equal(ProblemOf("duplicate-lab-test"), await ProblemTypeAsync(twice));

        // 書式が違う符号・マスタにない符号は保存できない（符号を信じない）
        foreach (var code in new[] { "ZL99", "XX0001", "ZL0001 ", "zl9001", "ZL9999" })
        {
            var response = await SaveLabAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(c.M, 1, code)));
            Assert.InRange((int)response.StatusCode, 400, 409);
        }

        // 画面が検索した版が今の版でない
        var oldRelease = await SaveLabAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(c.M, 1, Hba1c, Guid.NewGuid())));
        Assert.Equal(HttpStatusCode.Conflict, oldRelease.StatusCode);
        Assert.Equal(ProblemOf("master-release-changed"), await ProblemTypeAsync(oldRelease));

        // 保存の後に検査が使えなくなった（available = false の版が今の版になった）→ 確定は 409 master-entry-unavailable
        revision = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(c.M, 1, Hba1c)));
        var newer = await SeedLabMasterAsync(c.S.Tenant, "2026.12.2", Hba1c);
        var stale = await FinalizeLabAsync(c.S.Physician, id, c.P1, c.E1, revision);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains(await ProblemTypeAsync(stale), new[] { ProblemOf("master-entry-unavailable"), ProblemOf("master-release-changed") });
        Assert.Equal(0, await CountLabVersionsAsync(c.S.Tenant));

        // 今の版の使える検査で入れ直せば確定できる
        revision = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(newer, 1, Fpg)));
        await FinalizeLabOkAsync(c.S.Physician, id, c.P1, c.E1, revision);
    }

    [Fact]
    [Trait("Req", "REQ-410-1")]
    public async Task LO_a_medical_institution_without_the_lab_master_searches_nothing_and_cannot_save()
    {
        var s = await SetUpReceptionAsync();
        var p = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
        var search = await s.Physician.GetAsync("/api/order-masters/lab-tests?q=HbA");
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        Assert.Empty(((await JsonOf(search))!["items"] ?? (await JsonOf(search))!).AsArray());
        var (id, revision) = await CreateLabOkAsync(s.Physician, e, p.Id);
        var fake = new LabMaster(Guid.NewGuid());
        var save = await SaveLabAsync(s.Physician, id, LabSaveBody(p.Id, e, revision, "same_day", "inside", null, LabItem(fake, 1, Hba1c)));
        Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
        Assert.Equal(ProblemOf("master-not-loaded"), await ProblemTypeAsync(save));
    }

    [Fact]
    [Trait("Req", "REQ-410-1")]
    public async Task LO_search_finds_current_available_tests_by_name_kana_or_code_prefix_only_and_is_closed_to_clerks_and_dietitians()
    {
        var c = await TwoLabPatientsAsync();
        static async Task<string[]> Codes(Browser b, string q)
        {
            var response = await b.GetAsync($"/api/order-masters/lab-tests?q={Uri.EscapeDataString(q)}&limit=50");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = (await JsonOf(response))!;
            return (json["items"] as JsonArray ?? json.AsArray()).Select(i => (string)i!["code"]!).ToArray();
        }

        Assert.Equal([Hba1c], await Codes(c.S.Physician, "HbA"));
        Assert.Equal([Fpg], await Codes(c.S.Physician, "クウフク"));
        Assert.Equal([Fpg], await Codes(c.S.Physician, Fpg));
        Assert.Empty(await Codes(c.S.Physician, "使わない")); // available = false は出さない
        var clerk = await s_ClerkSearch(c.S);
        Assert.Equal(HttpStatusCode.Forbidden, clerk);
        var (dietitian, _) = await StaffOfAsync(c.S.Tenant, Role.Dietitian, 31);
        Assert.Equal(HttpStatusCode.Forbidden, (await dietitian.GetAsync("/api/order-masters/lab-tests?q=HbA")).StatusCode);

        static async Task<HttpStatusCode> s_ClerkSearch(Setup s) => (await s.Clerk.GetAsync("/api/order-masters/lab-tests?q=HbA")).StatusCode;
    }

    // ---------- 権限（LO-4、REQ-410 の3） ----------

    [Fact]
    [Trait("Req", "REQ-410-3")]
    [Trait("Hazard", "HZ-101")]
    public async Task LO4_only_a_physician_can_finalize_and_nurse_dietitian_clerk_and_admin_get_403_and_nothing_is_written()
    {
        var c = await TwoLabPatientsAsync();
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        revision = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "next_visit", "outside", null, LabItem(c.M, 1, Hba1c)));
        var others = new List<(string Name, Browser Browser)> { ("clerk", c.S.Clerk) };
        foreach (var (role, n) in new[] { (Role.Nurse, 32), (Role.Dietitian, 33), (Role.Admin, 34) })
        {
            others.Add((role.ToString(), (await StaffOfAsync(c.S.Tenant, role, n)).Browser));
        }

        foreach (var (name, browser) in others)
        {
            Assert.True(HttpStatusCode.Forbidden == (await FinalizeLabAsync(browser, id, c.P1, c.E1, revision)).StatusCode, $"{name} の確定が 403 でない");
            Assert.True(HttpStatusCode.Forbidden == (await CreateLabAsync(browser, c.E1, c.P1)).StatusCode, $"{name} の作成が 403 でない");
            Assert.True(HttpStatusCode.Forbidden == (await SaveLabAsync(browser, id, LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(c.M, 1, Fpg)))).StatusCode, $"{name} の保存が 403 でない");
        }

        Assert.Equal(0, await CountLabVersionsAsync(c.S.Tenant));
        Assert.Equal(1, await CountLabOrdersAsync(c.S.Tenant));
        // 作成者でない医師の確定・保存は、書き手だけの下書きなので拒まれる
        var other = await StaffOfAsync(c.S.Tenant, Role.Physician, 35);
        var response = await FinalizeLabAsync(other.Browser, id, c.P1, c.E1, revision);
        Assert.InRange((int)response.StatusCode, 403, 404);
        Assert.Equal(0, await CountLabVersionsAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-410-3")]
    public async Task LO4_finalizing_twice_with_the_same_request_gives_one_version_and_a_second_request_after_finalizing_is_refused()
    {
        var c = await TwoLabPatientsAsync();
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        revision = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "next_visit", "outside", null, LabItem(c.M, 1, Hba1c)));
        var request = Guid.NewGuid();
        var first = await FinalizeLabAsync(c.S.Physician, id, c.P1, c.E1, revision, request);
        var second = await FinalizeLabAsync(c.S.Physician, id, c.P1, c.E1, revision, request);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal((string)(await JsonOf(first))!["versionId"]!, (string)(await JsonOf(second))!["versionId"]!);
        Assert.Equal(1, await CountLabVersionsAsync(c.S.Tenant));

        // 別の requestId で確定し直しても版は増えない（確定した下書きは書き換えられない）
        var third = await FinalizeLabAsync(c.S.Physician, id, c.P1, c.E1, revision);
        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);
        Assert.Equal(1, await CountLabVersionsAsync(c.S.Tenant));
        // 確定したあとの保存は拒まれ、確定した版は変わらない
        var save = await SaveLabAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(c.M, 1, Fpg)));
        Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
        var finalized = Assert.Single((await ListLabOkAsync(c.S.Physician, c.E1))["finalized"]!.AsArray())!;
        Assert.Equal("next_visit", (string)finalized["timing"]!);
    }

    [Fact]
    [Trait("Req", "REQ-410-3")]
    public async Task LO_a_stale_revision_save_is_409_and_a_discarded_draft_cannot_be_saved_or_finalized()
    {
        var c = await TwoLabPatientsAsync();
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        var saved = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(c.M, 1, Hba1c)));
        var stale = await SaveLabAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(c.M, 1, Fpg)));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(Hba1c, (string)(await ListLabOkAsync(c.S.Physician, c.E1))["myDrafts"]![0]!["items"]![0]!["code"]!);

        Assert.Equal(HttpStatusCode.OK, (await DiscardLabAsync(c.S.Physician, id, c.P1, c.E1, saved)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SaveLabAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, saved, "same_day", "inside", null, LabItem(c.M, 1, Hba1c)))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await FinalizeLabAsync(c.S.Physician, id, c.P1, c.E1, saved)).StatusCode);
        Assert.Equal(0, await CountLabVersionsAsync(c.S.Tenant));
        Assert.Empty((await ListLabOkAsync(c.S.Physician, c.E1))["myDrafts"]!.AsArray());
    }

    // ---------- 患者と受付の照合（LO-3、H2、REQ-410 の6） ----------

    [Fact]
    [Trait("Req", "REQ-410-6")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-008")]
    public async Task LO3_H2_a_body_that_names_another_patient_or_encounter_is_409_lab_order_context_mismatch_and_nothing_is_written()
    {
        var c = await TwoLabPatientsAsync();
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        revision = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "next_visit", "outside", null, LabItem(c.M, 1, Hba1c)));
        var p1Before = await LabRowsOfPatientAsync(c.P1);
        var p2Before = await LabRowsOfPatientAsync(c.P2);

        var create = await CreateLabAsync(c.S.Physician, c.E1, c.P2);
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        Assert.Equal(ProblemOf("lab-order-context-mismatch"), await ProblemTypeAsync(create));
        var createText = await create.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(c.P1, createText, StringComparison.Ordinal);
        Assert.DoesNotContain("架空", createText, StringComparison.Ordinal);

        foreach (var (patientId, encounterId) in new[] { (c.P2, c.E1), (c.P1, c.E2), (c.P2, c.E2) })
        {
            var save = await SaveLabAsync(c.S.Physician, id, LabSaveBody(patientId, encounterId, revision, "same_day", "inside", null, LabItem(c.M, 1, Fpg)));
            Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
            Assert.Equal(ProblemOf("lab-order-context-mismatch"), await ProblemTypeAsync(save));
            var text = await save.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(c.P1, text, StringComparison.Ordinal);
            Assert.DoesNotContain("HbA1c", text, StringComparison.Ordinal); // 書き込みの 409 は指示の中身を返さない

            var finalize = await FinalizeLabAsync(c.S.Physician, id, patientId, encounterId, revision);
            Assert.Equal(HttpStatusCode.Conflict, finalize.StatusCode);
            Assert.Equal(ProblemOf("lab-order-context-mismatch"), await ProblemTypeAsync(finalize));

            var discard = await DiscardLabAsync(c.S.Physician, id, patientId, encounterId, revision);
            Assert.Equal(HttpStatusCode.Conflict, discard.StatusCode);
            Assert.Equal(ProblemOf("lab-order-context-mismatch"), await ProblemTypeAsync(discard));
        }

        Assert.Equal(p1Before, await LabRowsOfPatientAsync(c.P1));
        Assert.Equal(p2Before, await LabRowsOfPatientAsync(c.P2));
        Assert.Equal((0L, 0L, 0L, 0L, 0L), p2Before);
        Assert.Equal(0, await CountLabVersionsAsync(c.S.Tenant));
        var draft = Assert.Single((await ListLabOkAsync(c.S.Physician, c.E1))["myDrafts"]!.AsArray())!;
        Assert.Equal(revision, (int)draft["revision"]!);
        Assert.Equal("next_visit", (string)draft["timing"]!);
        Assert.Empty((await ListLabOkAsync(c.S.Physician, c.E2))["myDrafts"]!.AsArray());
        Assert.True(await CountAuditAsync(c.S.Tenant, "lab_order.finalized", null, "denied") >= 1
                    || await CountAsync("SELECT count(*) FROM access.authorization_denial") >= 1, "照合の誤りの拒否の記録がない");
    }

    [Fact]
    [Trait("Req", "REQ-410-6")]
    [Trait("Hazard", "HZ-101")]
    public async Task LO3_H2_a_body_that_names_another_encounter_of_the_same_patient_is_409_and_only_the_opened_encounter_gets_the_order()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedLabMasterAsync(s.Tenant);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var eInternal = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal));
        var eDiabetes = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Diabetes));
        var (id, revision) = await CreateLabOkAsync(s.Physician, eInternal, patient.Id);
        revision = await SaveLabOkAsync(s.Physician, id, LabSaveBody(patient.Id, eInternal, revision, "next_visit", "inside", null, LabItem(m, 1, Hba1c)));

        var save = await SaveLabAsync(s.Physician, id, LabSaveBody(patient.Id, eDiabetes, revision, "same_day", "inside", null, LabItem(m, 1, Fpg)));
        Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
        Assert.Equal(ProblemOf("lab-order-context-mismatch"), await ProblemTypeAsync(save));
        var finalize = await FinalizeLabAsync(s.Physician, id, patient.Id, eDiabetes, revision);
        Assert.Equal(HttpStatusCode.Conflict, finalize.StatusCode);
        Assert.Equal(0, await CountLabVersionsAsync(s.Tenant));

        await FinalizeLabOkAsync(s.Physician, id, patient.Id, eInternal, revision);
        Assert.Single((await ListLabOkAsync(s.Physician, eInternal))["finalized"]!.AsArray());
        Assert.Empty((await ListLabOkAsync(s.Physician, eDiabetes))["finalized"]!.AsArray());
    }

    /// <summary>
    /// 実装の PR で足した（#617 の臨床安全の確かめの申し送り1）：取消の照合は患者だけでなく受付も見る。同じ患者の別の受付（糖尿病内科）の画面から、
    /// 内科の受付で確定した指示を取り消そうとすると 409 で、取消の行は増えず、指示は内科の受付の今の指示のまま残る。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-410-6")]
    [Trait("Hazard", "HZ-503")]
    public async Task LO3_H2_cancel_with_another_encounter_of_the_same_patient_is_409_and_nothing_is_cancelled()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedLabMasterAsync(s.Tenant);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var eInternal = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal));
        var eDiabetes = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Diabetes));
        var (id, version) = await FinalizedLabAsync(s, m, patient.Id, eInternal);

        var cancel = await CancelLabAsync(s.Physician, id, patient.Id, eDiabetes, version);
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        Assert.Equal(ProblemOf("lab-order-context-mismatch"), await ProblemTypeAsync(cancel));
        Assert.Equal(0, await CountLabCancellationsAsync(s.Tenant));
        Assert.Single((await ListLabOkAsync(s.Physician, eInternal))["finalized"]!.AsArray());
        Assert.True(await CountAuditAsync(s.Tenant, "lab_order.cancelled", patient.Id, "denied") >= 1, "取消の照合の誤りの拒否の記録がない");
    }

    [Fact]
    [Trait("Req", "REQ-410-6")]
    public async Task LO3_H2_a_body_without_the_patient_or_encounter_and_an_unknown_order_id_are_400_or_404_and_write_nothing()
    {
        var c = await TwoLabPatientsAsync();
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        foreach (var missing in new[] { "patientId", "encounterId" })
        {
            var save = LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(c.M, 1, Hba1c));
            save.Remove(missing);
            Assert.Equal(HttpStatusCode.BadRequest, (await SaveLabAsync(c.S.Physician, id, save)).StatusCode);
            var finalize = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = c.P1, ["encounterId"] = c.E1, ["expectedRevision"] = revision };
            finalize.Remove(missing);
            Assert.Equal(HttpStatusCode.BadRequest, (await c.S.Physician.PostAsync($"{Lab}/{id}/finalize", finalize)).StatusCode);
        }

        var unknown = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.NotFound, (await SaveLabAsync(c.S.Physician, unknown, LabSaveBody(c.P1, c.E1, 1, "same_day", "inside", null, LabItem(c.M, 1, Hba1c)))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FinalizeLabAsync(c.S.Physician, unknown, c.P1, c.E1, 1)).StatusCode);
        Assert.Equal(0, await CountLabVersionsAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-410-6")]
    [Trait("Hazard", "HZ-011")]
    public async Task LO3_an_order_and_an_encounter_of_another_medical_institution_are_404_and_nothing_is_written_there()
    {
        var a = await TwoLabPatientsAsync();
        var (id, revision) = await CreateLabOkAsync(a.S.Physician, a.E1, a.P1);
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await SeedLabMasterAsync(b.Tenant);
        var pb = await RegisterOkAsync(b.Clerk, Person(3));
        var eb = await CreateOkAsync(b.Clerk, CreateBody(pb.Id, b));

        // B の医師が A の指示・A の受付を指定する
        Assert.Equal(HttpStatusCode.NotFound, (await SaveLabAsync(b.Physician, id, LabSaveBody(a.P1, a.E1, revision, "same_day", "inside", null, LabItem(a.M, 1, Hba1c)))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await FinalizeLabAsync(b.Physician, id, a.P1, a.E1, revision)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CreateLabAsync(b.Physician, a.E1, a.P1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ListLabAsync(b.Physician, a.E1)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DueAsync(b.Physician, a.E1)).StatusCode);
        Assert.Equal(0L, await CountAsync("SELECT count(*) FROM orders.lab_order WHERE tenant_id = @t", ("t", b.Tenant.Id)));
        Assert.Equal(1L, await CountLabOrdersAsync(a.S.Tenant));
        _ = (pb, eb);
    }

    // ---------- 二度送り・冪等キー（LO-10、6.2 の2・6.4 の2） ----------

    [Fact]
    [Trait("Req", "REQ-410-3")]
    [Trait("Hazard", "HZ-101")]
    public async Task LO10_create_with_the_same_request_gives_the_same_order_and_the_same_request_for_another_patient_is_409_request_id_reused_and_adds_nothing()
    {
        var c = await TwoLabPatientsAsync();
        var r = Guid.NewGuid();
        var first = await CreateLabAsync(c.S.Physician, c.E1, c.P1, r);
        var again = await CreateLabAsync(c.S.Physician, c.E1, c.P1, r);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal((string)(await JsonOf(first))!["labOrderId"]!, (string)(await JsonOf(again))!["labOrderId"]!);
        Assert.Equal(1, await CountLabOrdersAsync(c.S.Tenant));

        var reused = await CreateLabAsync(c.S.Physician, c.E2, c.P2, r);
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(reused));
        var text = await reused.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain((string)(await JsonOf(first))!["labOrderId"]!, text, StringComparison.Ordinal);
        Assert.Equal(1, await CountLabOrdersAsync(c.S.Tenant));
        Assert.Equal((0L, 0L, 0L, 0L, 0L), await LabRowsOfPatientAsync(c.P2));
    }

    [Fact]
    [Trait("Req", "REQ-410-3")]
    [Trait("Hazard", "HZ-101")]
    public async Task LO10_cancel_is_for_the_author_only_with_the_current_version_and_the_same_request_for_another_order_or_version_is_409_request_id_reused_and_cancels_nothing()
    {
        var c = await TwoLabPatientsAsync();
        var (a, va) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1);
        var (b, vb) = await FinalizedLabAsync(c.S, c.M, c.P2, c.E2);
        var r = Guid.NewGuid();

        // 取り違えの照合：本文が別の患者・別の受付のとき
        var mismatch = await CancelLabAsync(c.S.Physician, a, c.P2, c.E1, va, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
        Assert.Equal(ProblemOf("lab-order-context-mismatch"), await ProblemTypeAsync(mismatch));
        Assert.Equal(0, await CountLabCancellationsAsync(c.S.Tenant));

        // 書き手以外・医師以外は取り消せない
        var otherDoctor = await StaffOfAsync(c.S.Tenant, Role.Physician, 36);
        Assert.Equal(HttpStatusCode.Forbidden, (await CancelLabAsync(otherDoctor.Browser, a, c.P1, c.E1, va, Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CancelLabAsync(c.S.Clerk, a, c.P1, c.E1, va, Guid.NewGuid())).StatusCode);
        Assert.Equal(0, await CountLabCancellationsAsync(c.S.Tenant));

        // 取消の理由がない・知らない原因は 400
        var noReason = await CancelLabAsync(c.S.Physician, a, c.P1, c.E1, va, Guid.NewGuid(), "other", "");
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await CancelLabAsync(c.S.Physician, a, c.P1, c.E1, va, Guid.NewGuid(), "whim", "気まぐれ")).StatusCode);

        // 版が違う取消は 409 lab-order-version-conflict
        var wrongVersion = await CancelLabAsync(c.S.Physician, a, c.P1, c.E1, vb, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Conflict, wrongVersion.StatusCode);
        Assert.Equal(ProblemOf("lab-order-version-conflict"), await ProblemTypeAsync(wrongVersion));
        Assert.Equal(0, await CountLabCancellationsAsync(c.S.Tenant));

        var ok = await CancelLabAsync(c.S.Physician, a, c.P1, c.E1, va, r);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.NotNull((await JsonOf(ok))!["cancelledAt"]);
        Assert.Equal(1, await CountLabCancellationsAsync(c.S.Tenant));

        // 同じ requestId を別の指示 B（P1'）に送る → 409 request-id-reused。B は取り消されず、応答に A・P1 の中身が入らない
        var reused = await CancelLabAsync(c.S.Physician, b, c.P2, c.E2, vb, r);
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(reused));
        var reusedText = await reused.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(c.P1, reusedText, StringComparison.Ordinal);
        Assert.DoesNotContain(a, reusedText, StringComparison.Ordinal);
        Assert.Equal(1, await CountLabCancellationsAsync(c.S.Tenant));
        Assert.Single((await ListLabOkAsync(c.S.Physician, c.E2))["finalized"]!.AsArray());

        // 同じ指示 A に同じ r で expectedVersionId だけを変えて送る → 409 request-id-reused
        var versionSwapped = await CancelLabAsync(c.S.Physician, a, c.P1, c.E1, vb, r);
        Assert.Equal(HttpStatusCode.Conflict, versionSwapped.StatusCode);
        Assert.Equal(ProblemOf("request-id-reused"), await ProblemTypeAsync(versionSwapped));

        // 同じ本文で送り直すと 200 で、取消の行は1つのまま
        var retry = await CancelLabAsync(c.S.Physician, a, c.P1, c.E1, va, r);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(1, await CountLabCancellationsAsync(c.S.Tenant));

        // 別の requestId の取消は 409 already-cancelled
        var already = await CancelLabAsync(c.S.Physician, a, c.P1, c.E1, va, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Conflict, already.StatusCode);
        Assert.Equal(ProblemOf("already-cancelled"), await ProblemTypeAsync(already));
        Assert.Equal(1, await CountLabCancellationsAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-410-3")]
    public async Task LO10_two_simultaneous_cancels_with_the_same_request_both_succeed_and_leave_one_cancellation_row()
    {
        var c = await TwoLabPatientsAsync();
        var (a, va) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1);
        var r = Guid.NewGuid();
        var responses = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => CancelLabAsync(c.S.Physician, a, c.P1, c.E1, va, r)));
        Assert.All(responses, x => Assert.Equal(HttpStatusCode.OK, x.StatusCode));
        Assert.Equal(1, await CountLabCancellationsAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-410-3")]
    public async Task LO_a_draft_cannot_be_cancelled_and_a_cancelled_order_is_shown_as_cancelled_and_not_as_current_and_can_still_be_cancelled_after_examination_finished()
    {
        var c = await TwoLabPatientsAsync();
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        revision = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(c.M, 1, Hba1c)));
        var draftCancel = await CancelLabAsync(c.S.Physician, id, c.P1, c.E1, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Conflict, draftCancel.StatusCode);
        Assert.Equal(ProblemOf("lab-order-not-finalized"), await ProblemTypeAsync(draftCancel));

        var versionId = await FinalizeLabOkAsync(c.S.Physician, id, c.P1, c.E1, revision);
        // 記録を確定して「診察終了」にしても、取消はできる（取消は下書きを作らない。6.4 の7）
        var (record, recordRevision) = await CreateDraftOkAsync(c.S.Physician, c.E1, c.P1);
        recordRevision = await SaveOkAsync(c.S.Physician, record, c.P1, c.E1, recordRevision, "架空の訴え", "", "", "");
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(c.S.Physician, record, c.P1, c.E1, recordRevision)).StatusCode);
        Assert.Equal("examination_finished", await StatusOfAsync(c.S.Clerk, c.E1));
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(c.S.Physician, id, c.P1, c.E1, versionId, null, "other", "検査が不要になった")).StatusCode);

        var list = await ListLabOkAsync(c.S.Physician, c.E1);
        Assert.Empty(list["finalized"]!.AsArray());
        var cancelled = Assert.Single(list["cancelled"]!.AsArray())!;
        Assert.Equal(id, (string)cancelled["labOrderId"]!);
        Assert.Equal("other", (string)cancelled["cause"]!);
        Assert.Equal(1, await CountLabVersionsAsync(c.S.Tenant)); // 取消しても確定した版は残る
        // 診察終了の受付に新しい指示は作れない
        Assert.Equal(HttpStatusCode.Conflict, (await CreateLabAsync(c.S.Physician, c.E1, c.P1)).StatusCode);
    }

    // ---------- 記録の確定・受付の取消との関係（LO-5、H1） ----------

    [Fact]
    [Trait("Req", "REQ-410-3")]
    [Trait("Hazard", "HZ-103")]
    public async Task LO5_H1_a_lab_order_draft_blocks_the_record_finalize_with_open_order_drafts_and_a_prescription_draft_too_gives_open_prescription_drafts_and_encounter_finishes_only_after_it_is_settled()
    {
        var s = await SetUpReceptionAsync();
        var lab = await SeedLabMasterAsync(s.Tenant);
        _ = await SeedMastersAsync(s.Tenant);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var e = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var (record, recordRevision) = await CreateDraftOkAsync(s.Physician, e, patient.Id);
        recordRevision = await SaveOkAsync(s.Physician, record, patient.Id, e, recordRevision, "架空の訴え", "", "", "");
        var (id, revision) = await CreateLabOkAsync(s.Physician, e, patient.Id);

        var blocked = await FinalizeAsync(s.Physician, record, patient.Id, e, recordRevision);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(ProblemOf("open-order-drafts"), await ProblemTypeAsync(blocked));
        var blockedText = await blocked.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("HbA1c", blockedText, StringComparison.Ordinal); // 中身は返さない
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, e));

        // 処方の下書きもあれば処方の符号が優先される
        var (rx, _) = await CreateRxOkAsync(s.Physician, e, patient.Id);
        var both = await FinalizeAsync(s.Physician, record, patient.Id, e, recordRevision);
        Assert.Equal(HttpStatusCode.Conflict, both.StatusCode);
        Assert.Equal(ProblemOf("open-prescription-drafts"), await ProblemTypeAsync(both));
        Assert.Equal(HttpStatusCode.OK, (await DiscardRxAsync(s.Physician, rx, patient.Id, e, 1)).StatusCode);

        // 検査の下書きを確定すれば、記録の確定が通り、診察終了になる
        revision = await SaveLabOkAsync(s.Physician, id, LabSaveBody(patient.Id, e, revision, "next_visit", "outside", null, LabItem(lab, 1, Hba1c)));
        await FinalizeLabOkAsync(s.Physician, id, patient.Id, e, revision);
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, record, patient.Id, e, recordRevision)).StatusCode);
        Assert.Equal("examination_finished", await StatusOfAsync(s.Clerk, e));
        var after = await CreateLabAsync(s.Physician, e, patient.Id);
        Assert.Equal(HttpStatusCode.Conflict, after.StatusCode);
        Assert.Equal(ProblemOf("encounter-examination-finished"), await ProblemTypeAsync(after));
        Assert.Equal(1, await CountLabOrdersAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-410-3")]
    [Trait("Hazard", "HZ-103")]
    public async Task LO5_H1_a_discarded_lab_order_draft_lets_the_record_finalize_pass()
    {
        var c = await TwoLabPatientsAsync();
        var (record, recordRevision) = await CreateDraftOkAsync(c.S.Physician, c.E1, c.P1);
        recordRevision = await SaveOkAsync(c.S.Physician, record, c.P1, c.E1, recordRevision, "架空の訴え", "", "", "");
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        Assert.Equal(HttpStatusCode.Conflict, (await FinalizeAsync(c.S.Physician, record, c.P1, c.E1, recordRevision)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await DiscardLabAsync(c.S.Physician, id, c.P1, c.E1, revision)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(c.S.Physician, record, c.P1, c.E1, recordRevision)).StatusCode);
        Assert.Equal("examination_finished", await StatusOfAsync(c.S.Clerk, c.E1));
    }

    [Fact]
    [Trait("Req", "REQ-410-3")]
    public async Task LO5_an_encounter_with_a_live_lab_order_cannot_be_cancelled_until_the_order_is_discarded_or_cancelled()
    {
        var c = await TwoLabPatientsAsync();
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        var withDraft = await CancelAsync(c.S.Clerk, c.E1, c.P1, "誤って受付");
        Assert.Equal(HttpStatusCode.Conflict, withDraft.StatusCode);
        Assert.Equal(ProblemOf("encounter-has-records"), await ProblemTypeAsync(withDraft));
        revision = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(c.M, 1, Hba1c)));
        var versionId = await FinalizeLabOkAsync(c.S.Physician, id, c.P1, c.E1, revision);
        Assert.Equal(HttpStatusCode.Conflict, (await CancelAsync(c.S.Clerk, c.E1, c.P1, "誤って受付")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(c.S.Physician, id, c.P1, c.E1, versionId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(c.S.Clerk, c.E1, c.P1, "誤って受付")).StatusCode);
    }

    // ---------- 読みの権限と患者の取り違え（7節） ----------

    [Fact]
    [Trait("Req", "REQ-410-3")]
    public async Task LO_the_list_of_orders_is_for_physicians_and_other_physicians_drafts_are_listed_only_as_other_drafts_without_content()
    {
        var c = await TwoLabPatientsAsync();
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "same_day", "inside", null, LabItem(c.M, 1, Hba1c)));
        var other = await StaffOfAsync(c.S.Tenant, Role.Physician, 37);
        var view = await ListLabOkAsync(other.Browser, c.E1);
        Assert.Empty(view["myDrafts"]!.AsArray());
        var otherDraft = Assert.Single(view["otherDrafts"]!.AsArray())!;
        Assert.DoesNotContain("HbA1c", otherDraft.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await ListLabAsync(c.S.Clerk, c.E1)).StatusCode);
        // 読みの先頭は、受付から決めた受付・患者
        Assert.Equal(c.P1, (string)view["patientId"]!);
        Assert.Equal(c.E1, (string)view["encounterId"]!);
    }

    // ---------- セット（LO-8、REQ-410 の1） ----------

    private static async Task<JsonArray> SetsOf(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!;
        return json as JsonArray ?? json["sets"] as JsonArray ?? json["items"]!.AsArray();
    }

    private static JsonObject SetBody(string name, int order, bool active, params string[] codes) => new()
    {
        ["name"] = name,
        ["displayOrder"] = order,
        ["active"] = active,
        ["items"] = new JsonArray(codes.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
    };

    [Fact]
    [Trait("Req", "REQ-410-1")]
    public async Task LO8_only_the_admin_creates_and_updates_sets_and_a_set_with_an_unknown_code_is_400_and_physicians_read_active_sets_with_availability()
    {
        var c = await TwoLabPatientsAsync();
        var (admin, _) = await StaffOfAsync(c.S.Tenant, Role.Admin, 40);

        foreach (var browser in new[] { c.S.Physician, c.S.Clerk, (await StaffOfAsync(c.S.Tenant, Role.Nurse, 41)).Browser })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync("/api/admin/lab-sets", SetBody("糖尿病の定期", 1, true, Hba1c, Fpg))).StatusCode);
        }

        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.lab_set WHERE tenant_id = @t", ("t", c.S.Tenant.Id)));
        var unknown = await admin.PostAsync("/api/admin/lab-sets", SetBody("糖尿病の定期", 1, true, Hba1c, "ZL9999"));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(ProblemOf("lab-test-unavailable"), await ProblemTypeAsync(unknown));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync("/api/admin/lab-sets", SetBody("糖尿病の定期", 1, true, Hba1c, Hba1c))).StatusCode); // 同じ検査の二度入れ

        var created = await admin.PostAsync("/api/admin/lab-sets", SetBody("糖尿病の定期", 1, true, Hba1c, Fpg));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var setId = (string)(await JsonOf(created))!["setId"]!;
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync("/api/admin/lab-sets", SetBody("外した組み合わせ", 2, false, Urine))).StatusCode);

        var sets = await SetsOf(await c.S.Physician.GetAsync("/api/lab-sets"));
        var set = Assert.Single(sets)!; // active のセットだけ
        Assert.Equal("糖尿病の定期", (string)set["name"]!);
        Assert.Equal([Hba1c, Fpg], set["items"]!.AsArray().Select(i => (string)i!["code"]!).ToArray());
        Assert.All(set["items"]!.AsArray(), i => Assert.Equal("ok", (string)i!["availability"]!));
        Assert.Equal(2, (await SetsOf(await admin.GetAsync("/api/admin/lab-sets"))).Count); // 管理者は外したものも読む
        Assert.Equal(HttpStatusCode.Forbidden, (await c.S.Physician.GetAsync("/api/admin/lab-sets")).StatusCode);

        // 同じ名前は作れない
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync("/api/admin/lab-sets", SetBody("糖尿病の定期", 3, true, Urine))).StatusCode);

        // マスタの版が上がって使えなくなった符号は availability の印つきで返る（セットは直さない）
        await SeedLabMasterAsync(c.S.Tenant, "2026.12.2", Fpg);
        var after = Assert.Single(await SetsOf(await c.S.Physician.GetAsync("/api/lab-sets")))!;
        var statuses = after["items"]!.AsArray().ToDictionary(i => (string)i!["code"]!, i => (string)i!["availability"]!);
        Assert.Equal("ok", statuses[Hba1c]);
        Assert.NotEqual("ok", statuses[Fpg]);

        // 更新で中身を置き換える
        Assert.Equal(HttpStatusCode.OK, (await admin.SendAsync(HttpMethod.Put, $"/api/admin/lab-sets/{setId}", SetBody("糖尿病の定期", 1, true, Hba1c, Urine))).StatusCode);
        var updated = Assert.Single(await SetsOf(await c.S.Physician.GetAsync("/api/lab-sets")))!;
        Assert.Equal([Hba1c, Urine], updated["items"]!.AsArray().Select(i => (string)i!["code"]!).ToArray());
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, "lab_set.updated", null));
    }

    [Fact]
    [Trait("Req", "REQ-410-1")]
    public async Task LO8_a_finalized_order_does_not_point_to_the_set_and_changing_the_set_does_not_change_it()
    {
        var c = await TwoLabPatientsAsync();
        var (admin, _) = await StaffOfAsync(c.S.Tenant, Role.Admin, 42);
        var created = await admin.PostAsync("/api/admin/lab-sets", SetBody("定期", 1, true, Hba1c, Fpg));
        var setId = (string)(await JsonOf(created))!["setId"]!;
        // 画面がセットを展開して items に足す。指示はセットを指さない
        var (id, _) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1);
        Assert.Equal(HttpStatusCode.OK, (await admin.SendAsync(HttpMethod.Put, $"/api/admin/lab-sets/{setId}", SetBody("定期", 1, true, Urine))).StatusCode);
        var finalized = Assert.Single((await ListLabOkAsync(c.S.Physician, c.E1))["finalized"]!.AsArray())!;
        Assert.Equal(id, (string)finalized["labOrderId"]!);
        Assert.Equal(["HbA1c", "空腹時血糖"], finalized["items"]!.AsArray().Select(i => (string)i!["name"]!).ToArray());
    }

    // ---------- 時系列（LO-9） ----------

    [Fact]
    [Trait("Req", "REQ-410-3")]
    [Trait("Hazard", "HZ-113")]
    public async Task LO9_a_finalized_order_appears_in_this_patients_timeline_only_and_a_cancelled_one_only_with_include_voided_and_clerks_and_dietitians_do_not_see_it()
    {
        var c = await TwoLabPatientsAsync();
        var (id, version) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1);
        var (otherId, _) = await FinalizedLabAsync(c.S, c.M, c.P2, c.E2);
        var (draftId, _) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1); // 下書きは出さない

        static async Task<string> Timeline(Browser b, string patient, string query = "")
        {
            var response = await b.GetAsync($"/api/record-history/{patient}{query}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync(Ct);
        }

        var text = await Timeline(c.S.Physician, c.P1);
        Assert.Contains(id, text, StringComparison.Ordinal);
        Assert.DoesNotContain(otherId, text, StringComparison.Ordinal);
        Assert.DoesNotContain(draftId, text, StringComparison.Ordinal);
        // 医事職員は過去の記録の時系列そのものを読めない（REQ-701 の表。record.history.read は医師・看護師・管理栄養士だけ）ので 403。中身も出ない
        var clerkTimeline = await c.S.Clerk.GetAsync($"/api/record-history/{c.P1}");
        Assert.Equal(HttpStatusCode.Forbidden, clerkTimeline.StatusCode);
        Assert.DoesNotContain("HbA1c", await clerkTimeline.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        var (dietitian, _) = await StaffOfAsync(c.S.Tenant, Role.Dietitian, 43);
        Assert.DoesNotContain(id, await Timeline(dietitian, c.P1), StringComparison.Ordinal);
        var (nurse, _) = await StaffOfAsync(c.S.Tenant, Role.Nurse, 44);
        Assert.Contains(id, await Timeline(nurse, c.P1), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(c.S.Physician, id, c.P1, c.E1, version)).StatusCode);
        Assert.DoesNotContain(id, await Timeline(c.S.Physician, c.P1), StringComparison.Ordinal);
        Assert.Contains(id, await Timeline(c.S.Physician, c.P1, "?includeVoided=true"), StringComparison.Ordinal);
    }

    // ---------- 監査と記録の中身（8節） ----------

    [Fact]
    [Trait("Req", "REQ-704-1")]
    public async Task LO_each_step_is_audited_with_the_patient_and_the_test_names_are_not_in_the_audit_rows()
    {
        var c = await TwoLabPatientsAsync();
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        revision = await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(c.P1, c.E1, revision, "next_visit", "outside", null, LabItem(c.M, 1, Hba1c)));
        var version = await FinalizeLabOkAsync(c.S.Physician, id, c.P1, c.E1, revision);
        await CancelLabAsync(c.S.Physician, id, c.P1, c.E1, version);
        var (id2, rev2) = await CreateLabOkAsync(c.S.Physician, c.E2, c.P2);
        await DiscardLabAsync(c.S.Physician, id2, c.P2, c.E2, rev2);

        foreach (var action in new[] { "lab_order.draft_created", "lab_order.draft_saved", "lab_order.finalized", "lab_order.cancelled" })
        {
            Assert.Equal(1, await CountAuditAsync(c.S.Tenant, action, c.P1));
        }

        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, "lab_order.draft_discarded", c.P2));
        Assert.False(await AuditRowsContainAsync(c.S.Tenant, "HbA1c"));
        Assert.False(await AuditRowsContainAsync(c.S.Tenant, "別の患者の指示だった"));
        AssertLogsDoNotContain("HbA1c", "空腹時血糖");
    }

    // ---------- 別の医療機関（REQ-703）。実装の PR で足した（分離の事例 TenantIsolation/OrdersCases.cs の裏付け） ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task ISO_another_clinics_staff_cannot_read_create_save_finalize_discard_cancel_or_update_a_set_and_the_answer_equals_that_of_a_nonexistent_id()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var ma = await SeedLabMasterAsync(a.Tenant);
        var patientA = await RegisterOkAsync(a.Clerk, Person(1));
        var encounterA = await CreateOkAsync(a.Clerk, CreateBody(patientA.Id, a));
        var (finalizedA, versionA) = await FinalizedLabAsync(a, ma, patientA.Id, encounterA, timing: "same_day");
        var (draftA, revA) = await CreateLabOkAsync(a.Physician, encounterA, patientA.Id);
        revA = await SaveLabOkAsync(a.Physician, draftA, LabSaveBody(patientA.Id, encounterA, revA, "same_day", "inside", null, LabItem(ma, 1, Hba1c)));
        var (adminA, _) = await StaffOfAsync(a.Tenant, Role.Admin, 40);
        var createdSet = await adminA.PostAsync("/api/admin/lab-sets", SetBody("糖尿病の定期", 1, true, Hba1c, Fpg));
        Assert.Equal(HttpStatusCode.Created, createdSet.StatusCode);
        var setA = (string)(await JsonOf(createdSet))!["setId"]!;

        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var mb = await SeedLabMasterAsync(b.Tenant);
        var (adminB, _) = await StaffOfAsync(b.Tenant, Role.Admin, 40);
        var missingEncounter = Guid.NewGuid().ToString();
        var missingOrder = Guid.NewGuid().ToString();
        var missingSet = Guid.NewGuid().ToString();

        static async Task SameAsMissing(Task<HttpResponseMessage> real, Task<HttpResponseMessage> missing, string realId, string missingId)
        {
            var response = await real;
            var body = await response.Content.ReadAsStringAsync(Ct);
            var missingResponse = await missing;
            var missingBody = await missingResponse.Content.ReadAsStringAsync(Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(missingResponse.StatusCode, response.StatusCode);
            Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
                missingBody.Replace(missingId, "X", StringComparison.Ordinal), body.Replace(realId, "X", StringComparison.Ordinal)));
        }

        await SameAsMissing(ListLabAsync(b.Physician, encounterA), ListLabAsync(b.Physician, missingEncounter), encounterA, missingEncounter);
        await SameAsMissing(DueAsync(b.Physician, encounterA), DueAsync(b.Physician, missingEncounter), encounterA, missingEncounter);
        await SameAsMissing(CreateLabAsync(b.Physician, encounterA, patientA.Id), CreateLabAsync(b.Physician, missingEncounter, patientA.Id), encounterA, missingEncounter);
        await SameAsMissing(SaveLabAsync(b.Physician, draftA, LabSaveBody(patientA.Id, encounterA, revA, "same_day", "inside", null, LabItem(mb, 1, Hba1c))),
            SaveLabAsync(b.Physician, missingOrder, LabSaveBody(patientA.Id, encounterA, revA, "same_day", "inside", null, LabItem(mb, 1, Hba1c))), draftA, missingOrder);
        await SameAsMissing(FinalizeLabAsync(b.Physician, draftA, patientA.Id, encounterA, revA), FinalizeLabAsync(b.Physician, missingOrder, patientA.Id, encounterA, revA), draftA, missingOrder);
        await SameAsMissing(DiscardLabAsync(b.Physician, draftA, patientA.Id, encounterA, revA), DiscardLabAsync(b.Physician, missingOrder, patientA.Id, encounterA, revA), draftA, missingOrder);
        await SameAsMissing(CancelLabAsync(b.Physician, finalizedA, patientA.Id, encounterA, versionA), CancelLabAsync(b.Physician, missingOrder, patientA.Id, encounterA, versionA), finalizedA, missingOrder);
        await SameAsMissing(adminB.SendAsync(HttpMethod.Put, $"/api/admin/lab-sets/{setA}", SetBody("書き換え", 1, true, Hba1c)),
            adminB.SendAsync(HttpMethod.Put, $"/api/admin/lab-sets/{missingSet}", SetBody("書き換え", 1, true, Hba1c)), setA, missingSet);

        // 一覧の口は医療機関を入力に取らず、B には A のセット・指示が出ない
        Assert.DoesNotContain(setA, await (await b.Physician.GetAsync("/api/lab-sets")).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.DoesNotContain(setA, await (await adminB.GetAsync("/api/admin/lab-sets")).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        Assert.Equal(0, await CountLabOrdersAsync(b.Tenant));
        Assert.Equal(0, await CountLabCancellationsAsync(a.Tenant));
        Assert.Equal(1, await CountLabVersionsAsync(a.Tenant));
        Assert.Single((await ListLabOkAsync(a.Physician, encounterA))["myDrafts"]!.AsArray());
    }
}
