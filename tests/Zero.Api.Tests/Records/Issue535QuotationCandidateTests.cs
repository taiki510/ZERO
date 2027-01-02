using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 引用の候補の読み（#535、リスクA。docs/specs/record-quotations.md 6.0・6.1・7.1、11.1 の QT-01・QT-04・QT-10・QT-12・QT-16 の候補の側）の受入試験。実装より先に qa が書いた。
/// 候補の患者は記録の行の患者で、クエリの患者ではない。今の値だけを出す。危険事象：HZ-133・HZ-528（別の患者の値を見て引用する）、HZ-006。
/// </summary>
[Trait("Issue", "535")]
public sealed class Issue535QuotationCandidateTests : Issue535QuotationTestBase
{
    // ---------- QT-01：今の値だけ ----------

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task QT01_REQ303_4_candidates_contain_only_the_current_measurements_and_current_lab_values_of_the_records_patient()
    {
        var q = await QSetupAsync();
        var second = await SecondEncounterAsync(q, q.P1);
        var old = await PreinterviewAsync(q, q.P1, q.E1, (Sbp, "138"), (Pulse, "72"), (Weight, "58.4"));
        var current = await CorrectPreAsync(q, old, (Sbp, "136"), (Weight, "58.4")); // 脈拍は訂正で消えた
        var previous = await PreinterviewAsync(q, q.P1, second, (Sbp, "141"));
        await VoidPreAsync(q, await PreinterviewAsync(q, q.P1, q.E1, (Sbp, "199")));
        var report = await LabAsync(q, "Q-1");
        await CorrectLabAsync(q, "Q-1", hba1c: "7.10"); // HbA1c だけ版2
        await UnlinkOkAsync(q, await LabAsync(q, "Q-2", hba1c: "9.90"), q.P1);
        await PreinterviewAsync(q, q.P2, q.E2, (Sbp, "187"));
        await LabAsync(q, "Q-3", person: 2, hba1c: "8.30");
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);

        var json = await CandidatesAsync(q.Doctor, draft);

        Assert.Equal(Sorted(await MeasuredAsync(current, Sbp), await MeasuredAsync(current, Weight), await MeasuredAsync(previous, Sbp)), SourceIds(json, "preinterviewMeasurements"));
        Assert.Equal(Sorted(await LabValueAsync(report, "HBA1C", 2), await LabValueAsync(report, "FPG")), SourceIds(json, "labValues"));
        Assert.False((bool)json["preinterviewTruncated"]!);
        Assert.False((bool)json["labTruncated"]!);
    }

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task QT01_REQ303_4_a_candidate_carries_the_source_the_value_as_recorded_and_whether_it_is_from_this_encounter_and_already_quoted()
    {
        var q = await QSetupAsync();
        var pre = await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4"));
        var previous = await PreinterviewAsync(q, q.P1, await SecondEncounterAsync(q, q.P1), (Weight, "59.0"));
        var report = await LabAsync(q, "Q-1", hba1c: "7.40");
        var weight = await MeasuredAsync(pre, Weight);
        var hba1c = await LabValueAsync(report);
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        (draft, _) = await QuoteAsync(q.Doctor, draft, weight);

        var json = await CandidatesAsync(q.Doctor, draft);

        var m = json["preinterviewMeasurements"]!.AsArray().Single(x => (string)x!["sourceId"]! == weight.Id)!;
        Assert.Equal(Measurement, (string)m["sourceKind"]!);
        Assert.Equal(pre.Id, (string)m["preinterviewId"]!);
        Assert.Equal(pre.VersionId, (string)m["versionId"]!);
        Assert.Equal(1, (int)m["versionNumber"]!);
        Assert.Equal(q.E1, (string)m["encounterId"]!);
        Assert.True((bool)m["sameEncounter"]!);
        Assert.Equal(Weight, (string)m["standardKind"]!);
        Assert.Equal("58.4", (string)m["value"]!);
        Assert.Equal("kg", (string)m["unit"]!);
        Assert.Equal((await AcceptedAtAsync(q.E1)).ToUniversalTime(), m["measuredAt"]!.GetValue<DateTimeOffset>().ToUniversalTime());
        Assert.Equal(q.NurseStaff.StaffId.ToString(), (string)m["recordedBy"]!["staffId"]!);
        Assert.Equal("試験 職員42", (string)m["recordedBy"]!["displayName"]!);
        Assert.True((bool)m["quoted"]!);

        // 前の受付の値は、桁をそろえた文字（59.0）のまま、この受付の値ではないと分かる
        var before = json["preinterviewMeasurements"]!.AsArray().Single(x => (string)x!["preinterviewId"]! == previous.Id)!;
        Assert.False((bool)before["sameEncounter"]!);
        Assert.Equal("59.0", (string)before["value"]!);
        Assert.False((bool)before["quoted"]!);

        var l = json["labValues"]!.AsArray().Single(x => (string)x!["sourceId"]! == hba1c.Id)!;
        Assert.Equal(LabResult, (string)l["sourceKind"]!);
        Assert.Equal(report, (string)l["reportId"]!);
        Assert.Equal(1, (int)l["linkNo"]!);
        Assert.Equal(1, (int)l["versionNumber"]!);
        Assert.Equal("HBA1C", (string)l["itemCode"]!);
        Assert.Equal("HbA1c", (string)l["itemName"]!);
        Assert.Equal("7.40", (string)l["valueText"]!); // 届いた文字のまま（HZ-529）
        Assert.Equal("%", (string)l["unit"]!);
        Assert.Equal(Yesterday(q.C), (string)l["collectedOn"]!);
        Assert.Equal(Yesterday(q.C), (string)l["reportedOn"]!);
        Assert.Equal("架空検査センター", (string)l["sourceName"]!);
        Assert.Equal("none", (string)l["correctionState"]!);
        Assert.False((bool)l["blockedCorrection"]!);
        Assert.False((bool)l["quoted"]!);
    }

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task QT01_the_period_uses_the_japanese_date_measured_or_collected_and_a_cut_list_says_it_is_cut()
    {
        var q = await QSetupAsync();
        await PreinterviewAsync(q, q.P1, q.E1, (Sbp, "138"), (Dbp, "82"));
        await LabAsync(q, "Q-1"); // 昨日の採取
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        var today = q.C.Today;

        var fromToday = await CandidatesAsync(q.Doctor, draft, $"&from={today}");
        Assert.Equal(2, fromToday["preinterviewMeasurements"]!.AsArray().Count);
        Assert.Empty(fromToday["labValues"]!.AsArray());

        var beforeToday = await CandidatesAsync(q.Doctor, draft, $"&before={today}");
        Assert.Empty(beforeToday["preinterviewMeasurements"]!.AsArray());
        Assert.Equal(2, beforeToday["labValues"]!.AsArray().Count);

        var cut = await CandidatesAsync(q.Doctor, draft, "&limit=1");
        Assert.Single(cut["preinterviewMeasurements"]!.AsArray());
        Assert.Single(cut["labValues"]!.AsArray());
        Assert.True((bool)cut["preinterviewTruncated"]!);
        Assert.True((bool)cut["labTruncated"]!);

        // ちょうどの件数では「切った」と言わない
        var exact = await CandidatesAsync(q.Doctor, draft, "&limit=2");
        Assert.False((bool)exact["preinterviewTruncated"]!);
        Assert.False((bool)exact["labTruncated"]!);
        using var over = await CandidatesRawAsync(q.Doctor, draft.RecordId, q.P1, q.E1, "&limit=501");
        Assert.Equal(HttpStatusCode.BadRequest, over.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-303-4")]
    public async Task QT01_a_candidate_from_a_report_with_a_correction_that_could_not_be_taken_in_is_marked()
    {
        var q = await QSetupAsync();
        var report = await LabAsync(q, "Q-1");
        await BlockCorrectionAsync(q, "Q-1");
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);

        var json = await CandidatesAsync(q.Doctor, draft);

        var value = json["labValues"]!.AsArray().Single(x => (string)x!["reportId"]! == report && (string)x["itemCode"]! == "HBA1C")!;
        Assert.True((bool)value["blockedCorrection"]!);
    }

    // ---------- QT-04：【患者の照合】読む側 ----------

    [Fact]
    [Trait("Req", "REQ-303-6")]
    [Trait("Hazard", "HZ-528")]
    public async Task QT04_HZ528_CASE01_S1_the_record_of_P1_never_offers_the_values_of_the_same_kana_patient_and_the_other_way_round()
    {
        var q = await QSetupAsync();
        var mine = await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4"));
        var theirs = await PreinterviewAsync(q, q.P2, q.E2, (Weight, "87.3"));
        var myReport = await LabAsync(q, "Q-1", hba1c: "7.20");
        var theirReport = await LabAsync(q, "Q-2", person: 2, hba1c: "8.30");
        var d1 = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        var d2 = await NewDraftAsync(q.Doctor, q.P2, q.E2);

        var c1 = await CandidatesAsync(q.Doctor, d1);
        var c2 = await CandidatesAsync(q.Doctor, d2);

        Assert.Equal(Sorted(await MeasuredAsync(mine, Weight)), SourceIds(c1, "preinterviewMeasurements"));
        Assert.Equal(Sorted(await LabValueAsync(myReport), await LabValueAsync(myReport, "FPG")), SourceIds(c1, "labValues"));
        Assert.Equal(Sorted(await MeasuredAsync(theirs, Weight)), SourceIds(c2, "preinterviewMeasurements"));
        Assert.Equal(Sorted(await LabValueAsync(theirReport), await LabValueAsync(theirReport, "FPG")), SourceIds(c2, "labValues"));
    }

    [Theory]
    [Trait("Req", "REQ-303-6")]
    [Trait("Hazard", "HZ-528")]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task QT04_HZ528_reading_the_candidates_of_P1s_record_with_another_patient_or_encounter_is_refused_audited_and_returns_no_value(bool otherPatient, bool otherEncounter)
    {
        var q = await QSetupAsync();
        await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4"));
        var theirs = await PreinterviewAsync(q, q.P2, q.E2, (Weight, "87.3"));
        var theirReport = await LabAsync(q, "Q-2", person: 2, hba1c: "8.30");
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);

        var (raw, _) = await UnchangedAsync(q, draft, 1, async () => await FailAsync(
            await CandidatesRawAsync(q.Doctor, draft.RecordId, otherPatient ? q.P2 : q.P1, otherEncounter ? q.E2 : q.E1),
            HttpStatusCode.Conflict, "record-context-mismatch"));

        foreach (var leaked in new[] { "58.4", "87.3", "8.30", (await MeasuredAsync(theirs, Weight)).Id, theirReport, q.P2 })
            Assert.DoesNotContain(leaked, IdentifierNoise.StripTimingFractions(raw), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "REQ-303-6")]
    public async Task QT04_a_report_unlinked_from_P2_and_linked_to_P1_moves_from_the_candidates_of_one_to_the_other()
    {
        var q = await QSetupAsync();
        var report = await LabAsync(q, "Q-1", person: 2, hba1c: "8.30");
        await UnlinkOkAsync(q, report, q.P2);
        AssertSuccess(await LinkNoOrderAsync(q.C, report, q.P1, expectedLinkNo: 2, reason: "結び付けの確かめのやり直し（試験）"));

        Assert.Equal(Sorted(await LabValueAsync(report), await LabValueAsync(report, "FPG")), SourceIds(await CandidatesAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P1, q.E1)), "labValues"));
        Assert.Empty(SourceIds(await CandidatesAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P2, q.E2)), "labValues"));
    }

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task QT04_reading_the_candidates_leaves_a_view_of_the_records_patient_in_the_audit()
    {
        var q = await QSetupAsync();
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        const string Sql = "SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = 'patient.viewed' AND outcome = 'succeeded' AND patient_id = @p";
        var (own, other) = (await CountAsync(Sql, ("t", q.Tenant), ("p", Guid.Parse(q.P1))), await CountAsync(Sql, ("t", q.Tenant), ("p", Guid.Parse(q.P2))));

        await CandidatesAsync(q.Doctor, draft);

        Assert.Equal(own + 1, await CountAsync(Sql, ("t", q.Tenant), ("p", Guid.Parse(q.P1))));
        Assert.Equal(other, await CountAsync(Sql, ("t", q.Tenant), ("p", Guid.Parse(q.P2))));
    }

    // ---------- QT-10：権限（読み） ----------

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task QT10_REQ701_clerk_nurse_dietitian_and_admin_cannot_read_the_candidates_and_the_refusal_is_audited()
    {
        var q = await QSetupAsync();
        await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4"));
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        foreach (var (role, browser) in new[] { ("医事職員", q.S.Clerk), ("看護師", q.Nurse), ("管理栄養士", q.V.Dietitian), ("管理者", q.V.Admin) })
        {
            var denied = await DeniedCountAsync(q.S.Tenant);
            using var response = await CandidatesRawAsync(browser, draft.RecordId, q.P1, q.E1);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{role} の候補の読みが {(int)response.StatusCode}");
            Assert.DoesNotContain("58.4", IdentifierNoise.StripTimingFractions(await response.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
            Assert.Equal(denied + 1, await DeniedCountAsync(q.S.Tenant));
        }

        using var anonymous = await CandidatesRawAsync(NewBrowser(), draft.RecordId, q.P1, q.E1);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    // ---------- QT-12：医療機関の分離（読み） ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task QT12_REQ703_the_candidates_of_a_record_of_another_clinic_look_the_same_as_a_record_that_does_not_exist()
    {
        var q = await QSetupAsync();
        await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4"));
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        var other = await QSetupAsync("kakuu-02", "架空第二クリニック", 50);
        // 先に、この口があって本人の医療機関では読めること（口がないための 404 と取り違えない）
        await CandidatesAsync(q.Doctor, draft);

        using var foreign = await CandidatesRawAsync(other.Doctor, draft.RecordId, q.P1, q.E1);
        using var missing = await CandidatesRawAsync(other.Doctor, Guid.NewGuid().ToString(), q.P1, q.E1);

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
            await foreign.Content.ReadAsStringAsync(Ct), await missing.Content.ReadAsStringAsync(Ct)), "本文が存在しない記録のときと違う");
    }

    // ---------- QT-16：候補の標準の種類と、権限のない種類・値のない種類 ----------

    [Fact]
    public async Task QT16_the_standard_kind_is_that_of_the_item_and_null_for_an_item_the_clinic_added()
    {
        var q = await QSetupAsync();
        var glucose = (string)(await ReadAsync(await q.V.Admin.PostAsync("/api/admin/measurement-items", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["code"] = "blood_glucose", ["name"] = "血圧（上）簡易", ["unit"] = "mg/dL", ["decimalPlaces"] = 0, ["displayOrder"] = 90,
        })))["itemId"]!;
        var pre = await PreinterviewAsync(q, q.P1, q.E1, (Sbp, "138"), (Dbp, "82"), (glucose, "126"));
        var json = await CandidatesAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P1, q.E1));

        async Task<JsonNode> Of(string kind)
        {
            var id = (await MeasuredAsync(pre, kind)).Id;
            return json["preinterviewMeasurements"]!.AsArray().Single(x => (string)x!["sourceId"]! == id)!;
        }

        Assert.Equal(Sbp, (string?)(await Of(Sbp))["standardKind"]);
        Assert.Equal(Dbp, (string?)(await Of(Dbp))["standardKind"]);
        var custom = (await Of(glucose)).AsObject();
        Assert.True(custom.ContainsKey("standardKind") && custom["standardKind"] is null, "医療機関が足した項目の standardKind は null（名前から種類を決めない）");
    }

    [Fact]
    public async Task QT16_a_kind_the_doctor_may_read_but_has_no_value_is_an_empty_list_not_null()
    {
        var q = await QSetupAsync();
        var json = await CandidatesAsync(q.Doctor, await NewDraftAsync(q.Doctor, q.P1, q.E1));
        Assert.Empty(Assert.IsType<JsonArray>(json["preinterviewMeasurements"]));
        Assert.Empty(Assert.IsType<JsonArray>(json["labValues"]));
        Assert.False((bool)json["preinterviewTruncated"]!);
        Assert.False((bool)json["labTruncated"]!);
    }

    /// <summary>取り込めていない訂正（識別の欄の患者番号が変わった再報告）を作る。</summary>
    private async Task BlockCorrectionAsync(QCtx q, string accession)
    {
        var rejected = await ImportAsync(q.S.Clerk, Batch(TwoItems(q.C, accession, 1, "7.90", collected: Yesterday(q.C), reported: Yesterday(q.C), number: q.C.N2, viaOrder: false)));
        Assert.Equal(HttpStatusCode.BadRequest, rejected.Status);
    }
}

/// <summary>
/// 出所の種類の読みの操作がない医師（QT-16・QT-10。7節・7.1・7.2）。今の権限の表では医師は両方の操作を持つので、職員の操作の口を差し替えて起こす（T6）。
/// </summary>
[Trait("Issue", "535")]
public sealed class Issue535QuotationKindPermissionTests : Issue535QuotationTestBase
{
    private readonly OperationSwitch _switch = new();

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureServices(services =>
        {
            var original = services.Last(d => d.ServiceType == typeof(IStaffDirectory));
            services.RemoveAll<IStaffDirectory>();
            services.Add(new ServiceDescriptor(typeof(IStaffDirectory), provider => new SwitchedStaffDirectory(
                (IStaffDirectory)(original.ImplementationFactory?.Invoke(provider) ?? ActivatorUtilities.CreateInstance(provider, original.ImplementationType!)), _switch), original.Lifetime));
        });
    }

    [Theory]
    [Trait("Req", "REQ-701")]
    [InlineData(Measurement)]
    [InlineData(LabResult)]
    public async Task QT16_QT10_a_kind_the_doctor_may_not_read_is_null_without_an_audit_and_quoting_it_is_refused_with_one(string kind)
    {
        var q = await QSetupAsync();
        var weight = await MeasuredAsync(await PreinterviewAsync(q, q.P1, q.E1, (Weight, "58.4")), Weight);
        var hba1c = await LabValueAsync(await LabAsync(q, "Q-1"));
        var draft = await NewDraftAsync(q.Doctor, q.P1, q.E1);
        _switch.Denied = kind == Measurement ? Operation.PreinterviewRecordView : Operation.RecordHistoryReadView;
        var (withheld, withheldCut, shown, denied, allowed) = kind == Measurement
            ? ("preinterviewMeasurements", "preinterviewTruncated", "labValues", weight, hba1c)
            : ("labValues", "labTruncated", "preinterviewMeasurements", hba1c, weight);

        var deniedBefore = await DeniedCountAsync(q.S.Tenant);
        var json = (await CandidatesAsync(q.Doctor, draft)).AsObject();
        Assert.True(json.ContainsKey(withheld) && json[withheld] is null, "読めない種類は null（空の一覧と区別する）");
        Assert.False((bool)json[withheldCut]!);
        Assert.Contains(json[shown]!.AsArray(), x => (string)x!["sourceId"]! == allowed.Id);
        Assert.Equal(deniedBefore, await DeniedCountAsync(q.S.Tenant)); // 画面を開くたびに拒否の記録を積まない

        await UnchangedAsync(q, draft, 1, async () =>
        {
            using var response = await QuoteRawAsync(q.Doctor, draft, denied);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            return 0;
        });
        var (_, saved) = await QuoteAsync(q.Doctor, draft, allowed); // 読める種類は引用できる
        Assert.Equal([allowed.Id], QuotesOf(saved).Select(x => (string)x["sourceId"]!));
    }

    private sealed class OperationSwitch
    {
        public Operation? Denied { get; set; }
    }

    private sealed class SwitchedStaffDirectory(IStaffDirectory inner, OperationSwitch control) : IStaffDirectory
    {
        public Task<IReadOnlyDictionary<StaffId, string>> GetDisplayNamesAsync(IReadOnlyCollection<StaffId> staff, CancellationToken cancellationToken) =>
            inner.GetDisplayNamesAsync(staff, cancellationToken);

        public Task<IReadOnlyList<PhysicianCandidate>> ListActivePhysiciansAsync(CancellationToken cancellationToken) => inner.ListActivePhysiciansAsync(cancellationToken);

        public Task<bool> IsActivePhysicianAsync(StaffId staff, CancellationToken cancellationToken) => inner.IsActivePhysicianAsync(staff, cancellationToken);

        public Task<bool> HasPhysicianRoleAsync(StaffId staff, CancellationToken cancellationToken) => inner.HasPhysicianRoleAsync(staff, cancellationToken);

        public Task<IReadOnlyList<PhysicianRoleStaff>> ListPhysicianRoleStaffAsync(IReadOnlyCollection<StaffId> alsoInclude, CancellationToken cancellationToken) =>
            inner.ListPhysicianRoleStaffAsync(alsoInclude, cancellationToken);

        public Task<IReadOnlyDictionary<StaffId, StaffAccount>> GetAccountsAsync(IReadOnlyCollection<StaffId> staff, CancellationToken cancellationToken) =>
            inner.GetAccountsAsync(staff, cancellationToken);

        public Task<IReadOnlyDictionary<StaffId, bool>> GetLoginStatesAsync(IReadOnlyCollection<StaffId> staff, CancellationToken cancellationToken) =>
            inner.GetLoginStatesAsync(staff, cancellationToken);

        public async Task<bool> CanStaffPerformAsync(StaffId staff, Operation operation, CancellationToken cancellationToken) =>
            operation != control.Denied && await inner.CanStaffPerformAsync(staff, operation, cancellationToken);

        public Task<IReadOnlyList<StaffWithRoles>> ListStaffWithOperationAsync(Operation operation, CancellationToken cancellationToken) =>
            inner.ListStaffWithOperationAsync(operation, cancellationToken);

        public async Task<IReadOnlyDictionary<StaffId, bool>> GetStaffOperationStatesAsync(IReadOnlyCollection<StaffId> staff, Operation operation, CancellationToken cancellationToken)
        {
            var states = await inner.GetStaffOperationStatesAsync(staff, operation, cancellationToken);
            return operation == control.Denied ? states.ToDictionary(x => x.Key, _ => false) : states;
        }

        public Task<IReadOnlyList<IReadOnlyList<string>>> GetRolesAtAsync(IReadOnlyList<(StaffId Staff, DateTimeOffset At)> uses, CancellationToken cancellationToken) =>
            inner.GetRolesAtAsync(uses, cancellationToken);
    }
}
