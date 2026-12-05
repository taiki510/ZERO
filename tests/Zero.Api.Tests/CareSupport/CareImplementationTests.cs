using System.Net;
using System.Text.Json.Nodes;
using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 継続管理の実装担当が足した試験（#273）。受入試験（qa が先に書いたもの）とは別に、設計メモ 9.1節の「Core の判定」「コード」と、
/// PR #329 の実装前の確かめで臨床安全が挙げた細部（途中で失敗したときに、開いた作業の印 last_match_state を書き換えないこと）を確かめる。
/// </summary>
[Trait("Issue", "273")]
public sealed class CareImplementationTests : CareTestBase
{
    [Fact]
    public async Task AC_6_1_4_source_failing_mid_extraction_does_not_touch_the_mark_of_an_open_task()
    {
        // 開いた作業がある患者で途中失敗させる。作業の印（last_run_id・last_match_state）も、登録の状態も、前の抽出のまま変わらない（6.1 の4）。
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        await PutSourceAsync(c, PatientResource("pt-11", "P-0011"), EncounterResource("enc-11-0", "pt-11", "finished", Today()));
        await EnrollOkAsync(c, "P-0011");
        await ExtractOkAsync(c);
        var markBefore = await Db("SELECT last_match_state || '/' || last_run_id::text FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId));
        var enrollmentBefore = await Db("SELECT string_agg(last_source_state || '/' || last_run_id::text, ',' ORDER BY patient_key_value) FROM care.enrollment WHERE tenant_id=@t", ("t", c.Tenant.Id));
        // P-0002 は予約を取ったので、読めれば「条件に当たらなくなった」に変わるはずの事実にしておく
        await PutSourceAsync(c, AppointmentResource("ap-2-60", "pt-2", "booked", Today().AddDays(10)));
        AdvanceDays(1);
        for (var failAfter = 1; failAfter <= 5; failAfter++) // 2人 × 3つの読み ＝ 6。最後の読みの手前まで
        {
            Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability,
                new JsonObject { ["available"] = true, ["failAfterReads"] = failAfter })).IsSuccessStatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await ExtractAsync(c)).StatusCode);
            Assert.Equal(markBefore, await Db("SELECT last_match_state || '/' || last_run_id::text FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));
            Assert.Equal(enrollmentBefore, await Db("SELECT string_agg(last_source_state || '/' || last_run_id::text, ',' ORDER BY patient_key_value) FROM care.enrollment WHERE tenant_id=@t", ("t", c.Tenant.Id)));
        }

        // 対照：読めれば、同じ事実で印が変わる（上の確かめが空振りでないこと）
        Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = true })).IsSuccessStatusCode);
        await ExtractOkAsync(c);
        Assert.Equal("no_longer_matching", await Db("SELECT last_match_state FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));
    }

    // ---- Core の判定（9.1節。E2 の筋書きのうち、通し試験で確かめていない境目） ----

    private static readonly DateOnly Today0 = new(2026, 12, 2);
    private static readonly IReadOnlySet<string> Amb = new HashSet<string> { "AMB" };

    private static SourceRef Ref(string value) => SourceRef.TryCreate(value, out var r) ? r : throw new ArgumentException(value);

    private static AppointmentFact Appt(string id, AppointmentState state, int dayOffset) =>
        new(Ref("A-" + id), id, state, Today0.AddDays(dayOffset), new DateTimeOffset(Today0.AddDays(dayOffset).ToDateTime(new TimeOnly(1, 0)), TimeSpan.Zero), null);

    private static EncounterFact Visit(string id, int dayOffset, string cls = "AMB", EncounterState state = EncounterState.Finished, params string[] appointments) =>
        new(Ref("E-" + id), state, cls, Today0.AddDays(dayOffset), new DateTimeOffset(Today0.AddDays(dayOffset).ToDateTime(new TimeOnly(0, 30)), TimeSpan.Zero), appointments);

    private static ExtractionSettings Settings(int? c1 = null, int? c2 = null, int? repick = null, int? early = null) => new(c1, c2, early, repick, Amb);

    private static readonly PatientFacts Alive = new(true, false);

    [Fact]
    public void HZ203_S26_cancelled_task_does_not_suppress_a_new_task_even_with_the_same_facts()
    {
        IReadOnlyList<EncounterFact> visits = [Visit("1", -50)];
        var fingerprint = ExtractionRules.Fingerprint([], visits);
        var decision = ExtractionRules.Decide(Today0, Settings(c2: 42), Alive, [], visits, false, new ClosedTaskInfo(CareTaskStatus.Cancelled, Today0, fingerprint, false));
        Assert.Equal(DecisionOutcome.Create, decision.Outcome);
    }

    [Fact]
    public void HZ203_S27_done_task_with_the_same_facts_is_suppressed_until_the_repick_days()
    {
        IReadOnlyList<EncounterFact> visits = [Visit("1", -50)];
        var fingerprint = ExtractionRules.Fingerprint([], visits);
        var closed = new ClosedTaskInfo(CareTaskStatus.Done, Today0.AddDays(-13), fingerprint, false);
        Assert.Equal(DecisionOutcome.Suppressed, ExtractionRules.Decide(Today0, Settings(c2: 42), Alive, [], visits, false, closed).Outcome);
        Assert.Equal(DecisionOutcome.Suppressed, ExtractionRules.Decide(Today0, Settings(c2: 42, repick: 14), Alive, [], visits, false, closed).Outcome);
        Assert.Equal(DecisionOutcome.Create, ExtractionRules.Decide(Today0.AddDays(1), Settings(c2: 42, repick: 14), Alive, [], visits, false, closed).Outcome);
    }

    [Fact]
    public void AC_6_4_fingerprint_takes_the_latest_appointment_by_start_then_by_reference()
    {
        // 同じ開始日時なら参照の文字列の順の大きい方
        var a = ExtractionRules.Fingerprint([Appt("1", AppointmentState.Booked, -3), Appt("2", AppointmentState.Cancelled, -3)], []);
        var b = ExtractionRules.Fingerprint([Appt("2", AppointmentState.Cancelled, -3), Appt("1", AppointmentState.Booked, -3)], []);
        Assert.Equal(a, b);
        Assert.Contains("A-2:Cancelled", a, StringComparison.Ordinal);
    }

    [Fact]
    public void HZ202_E2_S10_S25_C1_alone_does_not_pick_cancelled_or_unbooked_but_C2_does_with_no_visit_in_lookback()
    {
        var cancelled = ExtractionRules.Decide(Today0, Settings(c1: 7), Alive, [Appt("1", AppointmentState.Cancelled, -30)], [Visit("1", -60)], false, null);
        Assert.Equal(DecisionOutcome.NotMatching, cancelled.Outcome);
        var noVisit = ExtractionRules.Decide(Today0, Settings(c2: 42), Alive, [], [], false, null);
        Assert.Equal(DecisionOutcome.Create, noVisit.Outcome);
        var trigger = Assert.Single(noVisit.Triggers);
        Assert.Equal(ReferenceBasis.NoVisitInLookback, trigger.Basis);
        Assert.Equal(ExtractionRules.LookbackDays, trigger.ElapsedDays);
    }

    [Fact]
    public void AC_6_2_early_window_counts_a_visit_a_little_before_the_appointment_as_fulfilling_it()
    {
        IReadOnlyList<AppointmentFact> appointments = [Appt("1", AppointmentState.Booked, -10)];
        IReadOnlyList<EncounterFact> visits = [Visit("1", -12)];
        Assert.Equal(DecisionOutcome.Create, ExtractionRules.Decide(Today0, Settings(c1: 7), Alive, appointments, visits, false, null).Outcome);
        Assert.Equal(DecisionOutcome.NotMatching, ExtractionRules.Decide(Today0, Settings(c1: 7, early: 3), Alive, appointments, visits, false, null).Outcome);
    }

    [Fact]
    public void AC_6_2_inactive_or_deceased_patient_is_out_of_scope_and_both_conditions_give_two_triggers()
    {
        Assert.Equal(DecisionOutcome.OutOfScope, ExtractionRules.Decide(Today0, Settings(c2: 42), new PatientFacts(false, false), [], [], false, null).Outcome);
        Assert.Equal(DecisionOutcome.OutOfScope, ExtractionRules.Decide(Today0, Settings(c2: 42), new PatientFacts(true, true), [], [], false, null).Outcome);
        var both = ExtractionRules.Decide(Today0, Settings(c1: 7, c2: 42), Alive, [Appt("1", AppointmentState.NoShow, -50)], [Visit("1", -60)], false, null);
        Assert.Equal(2, both.Triggers.Count);
    }

    // ---- コード（9.1節・7.3節） ----

    [Fact]
    public void AC_range7_task_written_as_fhir_reads_back_strictly_with_the_same_kind_and_unknown_codes_are_rejected()
    {
        SourcePatientKey.TryCreate(PatientSystem, "P-0002", out var key);
        var json = CareSupportCodeSystems.ToFhirTaskJson(Guid.NewGuid(), CareTaskKind.MissedVisitFollowUp, CareTaskStatus.Open, key, "試験 看護師A", DateTimeOffset.UnixEpoch);
        Assert.True(CareSupportCodeSystems.TryReadTaskKind(json, out var kind));
        Assert.Equal(CareTaskKind.MissedVisitFollowUp, kind);
        Assert.False(CareSupportCodeSystems.TryReadTaskKind(json.Replace(CareSupportCodeSystems.MissedVisitFollowUpCode, "missed-visit", StringComparison.Ordinal), out _));
        Assert.False(CareSupportCodeSystems.TryParseTaskKind("http://example.invalid/other", CareSupportCodeSystems.MissedVisitFollowUpCode, out _));
    }

    [Theory]
    [InlineData("P-0002,P-0003")]
    [InlineData("P|1")]
    [InlineData("P$1")]
    [InlineData("P\\1")]
    [InlineData("")]
    public void AC_10_patient_key_rejects_characters_meaningful_in_fhir_search(string value) =>
        Assert.False(SourcePatientKey.TryCreate(PatientSystem, value, out _));
}
