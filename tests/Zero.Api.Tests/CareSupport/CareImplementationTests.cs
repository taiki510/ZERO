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

    [Fact]
    public async Task AC_6_1_3_one_malformed_record_marks_only_that_enrollment_and_other_patients_are_still_picked()
    {
        // 1人の患者の予定の参照の形が崩れていても（FHIR としては正しく、厳しい読み方も通る）、抽出全体は止めない。
        // その登録だけを malformed（読めない）として数え、開いた作業には unreadable の印を付け、ほかの患者は拾う（6.1 の3、#335 のコードレビュー必須1）。
        var c = await SetUpCareAsync();
        var d0 = Today();
        await PutSourceAsync(c,
            PatientResource("pt-21", "P-0021"), EncounterResource("enc-21-0", "pt-21", "finished", d0.AddDays(1)),
            PatientResource("pt-22", "P-0022"), EncounterResource("enc-22-0", "pt-22", "finished", d0));
        await UseC2Async(c);
        await EnrollOkAsync(c, "P-0021");
        await EnrollOkAsync(c, "P-0022");
        AdvanceDays(42);
        await ExtractOkAsync(c); // P-0022 だけが42日に当たる
        var taskB = await OpenTaskIdAsync(c, "P-0022");
        Assert.Equal(0, await OpenTaskCountAsync(c, "P-0021"));

        // P-0022 の予定の業務上の識別子に「/」（参照の形に合わない）を入れる
        await PutSourceAsync(c, AppointmentResource("ap-22-x", "pt-22", "noshow", d0.AddDays(40), identifier: "APPT/2026/001"));
        AdvanceDays(1);
        var response = await ExtractAsync(c);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        Assert.Equal(1, await OpenTaskCountAsync(c, "P-0021")); // 関係のない P-0021 は拾われる
        Assert.Equal("malformed", await Db("SELECT last_source_state FROM care.enrollment WHERE tenant_id=@t AND patient_key_value='P-0022'", ("t", c.Tenant.Id)));
        Assert.Equal("readable", await Db("SELECT last_source_state FROM care.enrollment WHERE tenant_id=@t AND patient_key_value='P-0021'", ("t", c.Tenant.Id)));
        Assert.Equal("unreadable", await Db("SELECT last_match_state FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskB)));
        Assert.Equal("open", await TaskStatusAsync(c, taskB)); // 作業は閉じない
        Assert.Equal("completed/1/1", await Db(
            "SELECT outcome || '/' || created_count || '/' || unreadable_count FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id)));
        var review = RawText((await ListTasksAsync(c, c.NurseA))[NeedsCheckField]!);
        Assert.Contains("P-0022", review, StringComparison.Ordinal); // どの患者の記録が原因かが「台帳の要確認」で分かる
        Assert.Contains("連携元の患者の記録の形が正しくない", review, StringComparison.Ordinal);
        Assert.DoesNotContain("P-0021", review, StringComparison.Ordinal);

        // 対照：連携元そのものが読めないときは、同じ事実でも抽出全体を 503 にし、何も書かない（6.1 の4）
        var runsBefore = await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t AND outcome='completed'", ("t", c.Tenant.Id));
        Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = false })).IsSuccessStatusCode);
        AdvanceDays(1);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await ExtractAsync(c)).StatusCode);
        Assert.Equal(runsBefore, await Count("SELECT count(*) FROM care.extraction_run WHERE tenant_id=@t AND outcome='completed'", ("t", c.Tenant.Id)));
        Assert.Equal("source_failed", await Db("SELECT outcome FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id)));
    }

    [Fact]
    public void AC_6_1_3_record_level_shape_errors_are_not_reported_as_the_source_being_unavailable()
    {
        // 1件の記録の形の崩れは ClinicalSourceRecordMalformedException（その登録だけ読めない）で、連携元そのものの失敗の
        // ClinicalSourceUnavailableException（抽出全体を止める）とは別の型である。取り違えると、1件で医療機関の抽出全体が止まる。
        var badRef = new Hl7.Fhir.Model.Appointment
        {
            Id = "ap-1",
            Status = Hl7.Fhir.Model.Appointment.AppointmentStatus.Booked,
            Start = new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.FromHours(9)),
            Identifier = [new Hl7.Fhir.Model.Identifier(AppointmentSystem, "APPT/2026/001")],
        };
        Assert.Throws<ClinicalSourceRecordMalformedException>(() => FhirFacts.ToFact(badRef));
        var noId = new Hl7.Fhir.Model.Patient { Identifier = [new Hl7.Fhir.Model.Identifier(PatientSystem, "P-0001")] };
        Assert.Throws<ClinicalSourceRecordMalformedException>(() => FhirFacts.ToRecord(noId, SourcePatientKey.FromStored(PatientSystem, "P-0001")));
        Assert.False(typeof(ClinicalSourceUnavailableException).IsAssignableFrom(typeof(ClinicalSourceRecordMalformedException)));
        // 対照：形の正しい予定は読める
        badRef.Identifier = [new Hl7.Fhir.Model.Identifier(AppointmentSystem, "APPT-2026-001")];
        Assert.Equal("APPT-2026-001", FhirFacts.ToFact(badRef)!.Ref.Value);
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

    /// <summary>開いた作業がなく、次回の目安の条件を使わないときの判定（#561 で判定の引数が変わったので、ここで合わせる。確かめる中身は変えない）。</summary>
    private static PatientDecision Decide(
        DateOnly today, ExtractionSettings settings, PatientFacts patient, IReadOnlyList<AppointmentFact> appointments, IReadOnlyList<EncounterFact> encounters, ClosedVisitTask? closed = null) =>
        ExtractionRules.Decide(today, settings, patient, appointments, encounters, null, null, closed is null ? [] : [closed]);

    /// <summary>「最終受診からの期間」で拾って閉じた作業。</summary>
    private static ClosedVisitTask Closed(CareTaskStatus status, DateOnly closedOn, string fingerprint) =>
        new(Guid.NewGuid(), status, closedOn, new DateTimeOffset(closedOn.ToDateTime(new TimeOnly(1, 0)), TimeSpan.Zero), closedOn, status == CareTaskStatus.Done ? TaskOutcome.Other : null, null,
            fingerprint, false, [new VisitReason(ConditionKind.SinceLastVisit, "E-1", Today0.AddDays(-50), 42)]);

    [Fact]
    public void HZ203_S26_cancelled_task_does_not_suppress_a_new_task_even_with_the_same_facts()
    {
        IReadOnlyList<EncounterFact> visits = [Visit("1", -50)];
        var fingerprint = ExtractionRules.Fingerprint([], visits);
        var decision = Decide(Today0, Settings(c2: 42), Alive, [], visits, Closed(CareTaskStatus.Cancelled, Today0, fingerprint));
        Assert.Equal(DecisionOutcome.Create, decision.Outcome);
    }

    [Fact]
    public void HZ203_S27_done_task_with_the_same_facts_is_suppressed_until_the_repick_days()
    {
        IReadOnlyList<EncounterFact> visits = [Visit("1", -50)];
        var fingerprint = ExtractionRules.Fingerprint([], visits);
        var closed = Closed(CareTaskStatus.Done, Today0.AddDays(-13), fingerprint);
        Assert.Equal(DecisionOutcome.Suppressed, Decide(Today0, Settings(c2: 42), Alive, [], visits, closed).Outcome);
        Assert.Equal(DecisionOutcome.Suppressed, Decide(Today0, Settings(c2: 42, repick: 14), Alive, [], visits, closed).Outcome);
        Assert.Equal(DecisionOutcome.Create, Decide(Today0.AddDays(1), Settings(c2: 42, repick: 14), Alive, [], visits, closed).Outcome);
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
        var cancelled = Decide(Today0, Settings(c1: 7), Alive, [Appt("1", AppointmentState.Cancelled, -30)], [Visit("1", -60)]);
        Assert.Equal(DecisionOutcome.NotMatching, cancelled.Outcome);
        var noVisit = Decide(Today0, Settings(c2: 42), Alive, [], []);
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
        Assert.Equal(DecisionOutcome.Create, Decide(Today0, Settings(c1: 7), Alive, appointments, visits).Outcome);
        Assert.Equal(DecisionOutcome.NotMatching, Decide(Today0, Settings(c1: 7, early: 3), Alive, appointments, visits).Outcome);
    }

    [Fact]
    public void AC_6_2_inactive_or_deceased_patient_is_out_of_scope_and_both_conditions_give_two_triggers()
    {
        Assert.Equal(DecisionOutcome.OutOfScope, Decide(Today0, Settings(c2: 42), new PatientFacts(false, false), [], []).Outcome);
        Assert.Equal(DecisionOutcome.OutOfScope, Decide(Today0, Settings(c2: 42), new PatientFacts(true, true), [], []).Outcome);
        var both = Decide(Today0, Settings(c1: 7, c2: 42), Alive, [Appt("1", AppointmentState.NoShow, -50)], [Visit("1", -60)]);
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
