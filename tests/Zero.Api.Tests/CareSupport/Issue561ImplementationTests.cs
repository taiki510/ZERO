using System.Text.Json.Nodes;
using Hl7.Fhir.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;
using Zero.Kernel.Fhir;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.CareSupport;
using Zero.Modules.Platform;
using Zero.Modules.Tenancy;
using Task = System.Threading.Tasks.Task;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 次回の目安の判定（docs/specs/next-visit-follow-up.md 5節）の、実装者の細かい試験（#561）。受入試験（Issue561Base の派生）とは別に、
/// 目安の選び方、予定の数え方の日付の境目、「受診を確かめた」の表、指紋の比べ方だけを、画面・DB を通さずに確かめる。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "561")]
public sealed class Issue561RuleTests
{
    private static readonly DateOnly Today = new(2026, 12, 16);
    private static readonly DateOnly Base = new(2026, 11, 3);
    private static readonly DateOnly Target = new(2026, 12, 1);
    private static readonly IReadOnlySet<string> Amb = new HashSet<string> { "AMB" };
    private static readonly PatientFacts Alive = new(true, false);

    private static SourceRef Ref(string value) => SourceRef.TryCreate(value, out var r) ? r : throw new ArgumentException(value);

    private static DateTimeOffset At(DateOnly day) => new(day.ToDateTime(new TimeOnly(10, 0)), TimeSpan.FromHours(9));

    private static NextVisitGuideFact Guide(string id, DateOnly? day = null, DateOnly? target = null, NextVisitGuideState state = NextVisitGuideState.Set) =>
        new(Ref(id), state, day ?? Base, state == NextVisitGuideState.Set ? target ?? Target : null);

    private static AppointmentFact Appt(AppointmentState state, DateOnly day, string id = "1") => new(Ref("A-" + id), id, state, day, At(day), null);

    private static EncounterFact Visit(DateOnly day, string id = "1") => new(Ref("E-" + id), EncounterState.Finished, "AMB", day, At(day), []);

    // ---- 目安の選び方（5.1 の1・2） ----

    [Fact]
    [Trait("Req", "NB-1")]
    public void The_guide_of_the_latest_day_is_used_and_the_earliest_target_wins_on_the_same_day()
    {
        var chosen = NextVisitRules.Choose([Guide("nv-old", Base.AddDays(-30), Target.AddDays(-20)), Guide("nv-b", target: Target.AddDays(5)), Guide("nv-c"), Guide("nv-a")]);
        Assert.Equal(("nv-a", (DateOnly?)Base), (chosen.Guide!.Ref.Value, chosen.BaseDate)); // 同じ日・同じ目安の日なら参照の順
        Assert.Equal((null, null), NextVisitRules.Choose([]));
    }

    [Fact]
    [Trait("Req", "NB-1")]
    [Trait("Hazard", "HZ-202")]
    public void A_day_whose_guides_are_all_withdrawn_means_no_guide_but_a_guide_entered_in_error_falls_back_to_the_previous_day()
    {
        var old = Guide("nv-old", Base.AddDays(-30), Target.AddDays(-20));
        var withdrawn = NextVisitRules.Choose([old, Guide("nv-1", state: NextVisitGuideState.Withdrawn)]);
        Assert.Equal((null, (DateOnly?)Base), (withdrawn.Guide, withdrawn.BaseDate));
        Assert.Equal("nv-2", NextVisitRules.Choose([old, Guide("nv-1", state: NextVisitGuideState.Withdrawn), Guide("nv-2")]).Guide!.Ref.Value); // 同じ日に記録が1つでもあれば、それ
        Assert.Equal("nv-old", NextVisitRules.Choose([old, Guide("nv-1", state: NextVisitGuideState.EnteredInError)]).Guide!.Ref.Value);
    }

    // ---- 目安の後の予定（5.1 の3） ----

    [Theory]
    [Trait("Req", "NB-1")]
    [InlineData(AppointmentState.Booked, 0, NextVisitBooking.Booked)] // 今日の予約はまだ来ていないだけ
    [InlineData(AppointmentState.Pending, 0, NextVisitBooking.Booked)]
    [InlineData(AppointmentState.Booked, -1, NextVisitBooking.NoShowOnly)] // 日が過ぎても予約済みのまま
    [InlineData(AppointmentState.NoShow, -1, NextVisitBooking.NoShowOnly)]
    [InlineData(AppointmentState.Cancelled, 5, NextVisitBooking.Cancelled)]
    [InlineData(AppointmentState.Fulfilled, -1, NextVisitBooking.NotBooked)] // 来院・受診済みは、次の受診の予約ではない
    [InlineData(AppointmentState.Arrived, -1, NextVisitBooking.NotBooked)]
    [InlineData(AppointmentState.CheckedIn, 0, NextVisitBooking.NotBooked)]
    [InlineData(AppointmentState.EnteredInError, 5, NextVisitBooking.NotBooked)]
    [InlineData(AppointmentState.Proposed, 5, NextVisitBooking.NotBooked)]
    [InlineData(AppointmentState.Waitlist, 5, NextVisitBooking.NotBooked)]
    public void Each_state_of_an_appointment_after_the_guide_is_read_as_in_the_list_of_the_main_system(AppointmentState state, int fromToday, NextVisitBooking expected)
    {
        var standing = NextVisitRules.Evaluate(Today, new NextVisitGuideFacts([Guide("nv-1")], null), [Appt(state, Today.AddDays(fromToday))], []);
        Assert.Equal(expected, standing.Booking);
        Assert.Equal(expected is NextVisitBooking.NotBooked or NextVisitBooking.Cancelled, NextVisitRules.TriggerOf(standing, 14) is not null);
    }

    [Fact]
    [Trait("Req", "NB-1")]
    [Trait("Req", "NB-6")]
    public void Appointments_on_or_before_the_day_of_the_guide_do_not_count_and_reread_appointments_replace_the_usual_ones()
    {
        var facts = new NextVisitGuideFacts([Guide("nv-1")], null);
        Assert.Equal(NextVisitBooking.NotBooked, NextVisitRules.Evaluate(Today, facts, [Appt(AppointmentState.NoShow, Base)], []).Booking);
        Assert.Equal(NextVisitBooking.NoShowOnly, NextVisitRules.Evaluate(Today, facts, [Appt(AppointmentState.NoShow, Base.AddDays(1))], []).Booking);
        var reread = facts with { AppointmentsFromBase = [Appt(AppointmentState.NoShow, Base.AddDays(1))] };
        Assert.Equal(NextVisitBooking.NoShowOnly, NextVisitRules.Evaluate(Today, reread, [], []).Booking);
    }

    [Theory]
    [Trait("Req", "NB-2")]
    [InlineData(15, true)]
    [InlineData(16, false)]
    public void The_guide_is_picked_from_the_nth_day(int overdueDays, bool picked) =>
        Assert.Equal(picked, NextVisitRules.TriggerOf(NextVisitRules.Evaluate(Today, new NextVisitGuideFacts([Guide("nv-1")], null), [], []), overdueDays) is { ElapsedDays: 15 });

    // ---- 「受診を確かめた」の表（5.5） ----

    [Theory]
    [Trait("Req", "NB-10")]
    [Trait("Hazard", "HZ-219")]
    [InlineData(true, MatchState.NoLongerMatching, false, false)] // 目安が変わった・取り除かれただけ
    [InlineData(true, MatchState.NoLongerMatching, true, true)]
    [InlineData(true, MatchState.Matching, true, true)] // 受診したが、目安の漏れは残っている
    [InlineData(true, MatchState.Matching, false, false)]
    [InlineData(false, MatchState.NoLongerMatching, false, true)] // 目安の理由がない作業は今までどおり
    [InlineData(false, MatchState.Matching, false, false)]
    [InlineData(false, MatchState.Matching, true, true)]
    [InlineData(false, MatchState.Unreadable, false, false)]
    [InlineData(false, MatchState.OutOfScope, false, false)]
    [InlineData(false, null, false, false)]
    public void Visit_confirmed_can_be_chosen_exactly_as_in_the_table(bool hasGuideReason, MatchState? state, bool found, bool expected)
    {
        Assert.Equal(expected, ExtractionRules.VisitConfirmable(CareTaskKind.MissedVisitFollowUp, hasGuideReason, state, found));
        Assert.False(ExtractionRules.VisitConfirmable(CareTaskKind.MissedLabFollowUp, hasGuideReason, state, found));
    }

    // ---- 片付いているかを、作ったときの予定と比べる（5.3 の6） ----

    [Theory]
    [Trait("Req", "NB-9")]
    [Trait("Hazard", "HZ-203")]
    [InlineData("v=E-1|a=A-1:Cancelled", false)] // 作ったときから取り消されていた
    [InlineData("v=E-1|a=A-1:Booked", true)] // 作った後に取り消された
    [InlineData("v=E-1|a=-", true)] // 作った後に予約して、取り消された
    [InlineData("この形で作っていない指紋", true)] // 取り込んだ行。比べられないので、隠さず拾う（例外で抽出全体を止めない）
    public void A_guide_dealt_with_is_picked_again_only_when_the_last_appointment_was_lost_after_the_task_was_created(string fingerprint, bool picked)
    {
        var closedOn = Today.AddDays(-1);
        var closed = new ClosedVisitTask(Guid.NewGuid(), CareTaskStatus.Done, closedOn, At(closedOn), closedOn, TaskOutcome.Other, null, fingerprint, false,
            [new VisitReason(ConditionKind.NextVisitUnbooked, "nv-1", Target, 14)]);
        var settings = new ExtractionSettings(null, null, null, null, Amb) { NextVisitOverdueDays = 14 };
        var decision = ExtractionRules.Decide(Today, settings, Alive, [Appt(AppointmentState.Cancelled, Today.AddDays(3))], [Visit(Base)], new NextVisitGuideFacts([Guide("nv-1")], null), null, [closed]);
        Assert.Equal(picked ? DecisionOutcome.Create : DecisionOutcome.Suppressed, decision.Outcome);
        Assert.Equal(picked ? null : closed.TaskId, decision.StillMatchingTaskId);
    }

    [Fact]
    [Trait("Req", "NB-11")]
    public void Judging_with_the_guide_condition_but_without_reading_the_guides_is_an_error_and_not_a_patient_who_does_not_match() =>
        Assert.Throws<ArgumentException>(() => ExtractionRules.Decide(
            Today, new ExtractionSettings(null, null, null, null, Amb) { NextVisitOverdueDays = 14 }, Alive, [], [], null, null, []));

    // ---- FHIR からの読み替え（4.5） ----

    private static ServiceRequest Request(RequestStatus? status = RequestStatus.Active, string? occurrence = "2026-12-01", string? authored = "2026-11-03", string? id = "nv-1", string reference = "nv-1") => new()
    {
        Id = id, Status = status, Intent = RequestIntent.Plan, AuthoredOn = authored, Occurrence = occurrence is null ? null : new FhirDateTime(occurrence),
        Identifier = [new Identifier(ZeroFhirNamespaces.NextVisitGuide, reference)], Category = [new CodeableConcept(ZeroFhirNamespaces.AppointmentReason, ZeroFhirNamespaces.FollowUpCategoryCode)],
    };

    [Fact]
    [Trait("Req", "NB-12")]
    public void Each_status_of_a_guide_is_read_and_a_guide_that_cannot_be_understood_is_a_broken_record_and_not_a_missing_guide()
    {
        static NextVisitGuideState StateOf(ServiceRequest r) => Assert.Single(FhirFacts.ToNextVisitGuides([r], Base)).State;
        Assert.Equal(NextVisitGuideState.Set, StateOf(Request()));
        Assert.Equal(NextVisitGuideState.Withdrawn, StateOf(Request(RequestStatus.Revoked, null)));
        Assert.Equal(NextVisitGuideState.Withdrawn, StateOf(Request(RequestStatus.Completed, null)));
        Assert.Equal(NextVisitGuideState.EnteredInError, StateOf(Request(RequestStatus.EnteredInError, null)));
        Assert.Empty(FhirFacts.ToNextVisitGuides([Request()], Base.AddDays(1))); // 遡る期間より前の基準の日

        ServiceRequest[][] broken =
        [
            [Request(RequestStatus.Draft)], [Request(RequestStatus.OnHold)], [Request(RequestStatus.Unknown)], [Request(status: null)],
            [Request(occurrence: null)], [Request(authored: null)], [Request(id: null)], [Request(authored: "2026-11")],
            [Request(), Request(id: "nv-2")], // 違う目安が同じ参照
        ];
        foreach (var records in broken)
        {
            Assert.Throws<ClinicalSourceRecordMalformedException>(() => FhirFacts.ToNextVisitGuides(records, Base));
        }
    }

    [Fact]
    [Trait("Req", "NB-7")]
    public void A_request_that_is_not_a_guide_stops_the_reading()
    {
        FhirFacts.EnsureNextVisitGuides([Request()]);
        var order = Request();
        order.Intent = RequestIntent.Order;
        var lab = Request();
        lab.Category = [new CodeableConcept(ZeroFhirNamespaces.DiagnosticServiceSection, ZeroFhirNamespaces.LaboratoryCategoryCode)];
        foreach (var other in new[] { order, lab })
        {
            Assert.Throws<ClinicalSourceUnavailableException>(() => FhirFacts.EnsureNextVisitGuides([Request(), other]));
        }
    }
}

/// <summary>印の文のうち、いまの条件には当たらないのに拾った理由が残っている作業（7.3 の表の最後の行）。一覧と詳細が同じ文を出す（実装者の試験）。</summary>
[Trait("Issue", "561")]
public sealed class Issue561MarkTextTests : Issue561Base
{
    private const string OnlyReason = "いまの条件には当たらないが、拾った理由が残っている";

    private async Task<string?> TextAsync(Ctx c, Guid task)
    {
        var text = (string?)(await DetailAsync(c, task))["matchStateText"];
        Assert.Equal(text, (string?)RowOf(await ListTasksAsync(c, c.NurseA), task)["matchStateText"]);
        return text;
    }

    [Fact]
    [Trait("Req", "NB-16")]
    [Trait("Hazard", "HZ-218")]
    public async Task A_task_whose_condition_was_loosened_says_that_the_reason_remains_until_a_booking_is_made()
    {
        var (c, task) = await PickedByGuideAsync();
        Assert.Null(await TextAsync(c, task)); // 対照：いまも当たっている

        await UseC4Async(c, 200);
        await RunAsync(c);
        Assert.Equal(new VisitMarks("matching", false), await VisitMarksAsync(task));
        Assert.Contains(OnlyReason, await TextAsync(c, task) ?? "", StringComparison.Ordinal);

        // 条件をどれも使わなくしても同じ（目安を読まないでも決まる）
        await UseC4Async(c, null);
        Assert.Contains(OnlyReason, await TextAsync(c, task) ?? "", StringComparison.Ordinal);

        // 抽出の後に予約が入ったら、「先の予約も確かめられていない」とは言わない（印は次の抽出で直る）
        await UseC4Async(c, 200);
        await PutSourceAsync(c, Appt("ap-1", 1, Dec(25)));
        Assert.Null(await TextAsync(c, task));
        await RunAsync(c);
        Assert.Contains("先の予約か、作業の後の受診がある", await TextAsync(c, task) ?? "", StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NB-10")]
    [Trait("Hazard", "HZ-219")]
    public async Task A_visit_without_a_booking_or_a_new_guide_is_said_as_it_is()
    {
        var (c, task) = await PickedByGuideAsync();
        await PutSourceAsync(c, VisitResource("enc-1-later", 1, PickDay));
        await RunAsync(c);
        Assert.Equal("作業の後に受診があるが、先の予約も新しい次回の目安もない", await TextAsync(c, task));
        await CloseOkAsync(c, task, 1, "visit_confirmed");
        Assert.False((bool)(await DetailAsync(c, task))["visitConfirmable"]!); // 閉じた作業は、もう閉じられない
    }
}

/// <summary>
/// #561 の移行（NextVisitFollowUp）を、作業・理由・抽出の実行のある DB に当てる（docs/specs/next-visit-follow-up.md 6.1・9.2。実装者の試験）。
/// 前からある行は、足した列が NULL・false になるだけで残り、閉じた作業の守りも効いたまま。戻すときは、次回の目安の理由の行があれば拒む。
/// スキーマを途中の版で止めて行を入れるので、この試験だけの使い捨ての DB を使う（Issue557MigrationTests と同じ形）。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "561")]
public sealed class Issue561MigrationTests
{
    private const string Before = "20261224042415_EnrollmentConfirmationAndPrimaryStaffHistory";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "NB-14")]
    public async Task The_migration_keeps_tasks_reasons_and_runs_from_before_and_cannot_be_undone_once_a_guide_reason_exists()
    {
        await using var database = new TestDatabase();
        await database.CreateAsync();
        var owner = database.OwnerConnectionString;
        await PlatformModule.MigrateAsync(owner, Ct);
        await AuditModule.MigrateAsync(owner, Ct);
        await TenancyModule.MigrateAsync(owner, Ct);
        await AccessModule.MigrateAsync(owner, Ct);
        async Task MigrateAsync(string? version)
        {
            var options = new DbContextOptionsBuilder<CareSupportDbContext>();
            CareSupportDbContext.Configure(options, owner);
            await using var db = new CareSupportDbContext(options.Options);
            await db.GetService<IMigrator>().MigrateAsync(version, cancellationToken: Ct);
        }

        await MigrateAsync(Before);
        var tenant = await TenancyModule.CreateTenantAsync(owner, TenantCode.Parse("kakuu-01"), "架空第一クリニック", Ct);
        var ids = new (string, Guid)[] { ("t", tenant.Value), ("e", Guid.NewGuid()), ("r", Guid.NewGuid()), ("open", Guid.NewGuid()), ("done", Guid.NewGuid()), ("s", Guid.NewGuid()) };
        async Task<object?> RunAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync(Ct);
            await using var transaction = await TenantIsolation.IsolationDb.BeginForAsync(connection, tenant.Value.ToString());
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            foreach (var (name, value) in ids)
            {
                command.Parameters.AddWithValue(name, value);
            }

            var result = await command.ExecuteScalarAsync(Ct);
            await transaction.CommitAsync(Ct);
            return result;
        }

        await RunAsync("""
            INSERT INTO care.extraction_run (id, tenant_id, run_at, as_of_date, run_by, since_last_visit_days, visit_classes, outcome,
                                             enrolled_count, created_count, already_open_count, suppressed_count, unreadable_count, out_of_scope_count, not_matching_count)
            VALUES (@r, @t, now(), current_date, @s, 42, '{AMB}', 'completed', 1, 1, 0, 0, 0, 0, 0);
            INSERT INTO care.enrollment (id, tenant_id, patient_key_system, patient_key_value, program, status, started_at, started_by, version, identity_birth_date)
            VALUES (@e, @t, 'https://example.invalid/sid/p', '11', 'diabetes', 'active', now(), @s, 1, DATE '1980-01-01');
            INSERT INTO care.task (id, tenant_id, kind, enrollment_id, patient_key_system, patient_key_value, status, created_at, created_by_run_id, fact_fingerprint, outcome,
                                   closed_at, closed_by, last_run_id, last_match_state, version)
            VALUES (@done, @t, 'missed_visit_follow_up', @e, 'https://example.invalid/sid/p', '11', 'done', now(), @r, 'v=-|a=-', 'visit_confirmed', now(), @s, @r, 'no_longer_matching', 2),
                   (@open, @t, 'missed_visit_follow_up', @e, 'https://example.invalid/sid/p', '11', 'open', now(), @r, 'v=-|a=-', NULL, NULL, NULL, @r, 'matching', 1);
            INSERT INTO care.task_trigger (tenant_id, task_id, seq, condition_kind, reference_basis, reference_ref, reference_date, threshold_days, elapsed_days, as_of_date)
            SELECT @t, x, 1, 'since_last_visit', 'no_visit_in_lookback', NULL, current_date - 400, 42, 400, current_date FROM unnest(ARRAY[@open, @done]) x;
            """);

        await CareSupportModule.MigrateAsync(owner, Ct);

        Assert.Equal(1L, await RunAsync("SELECT count(*) FROM care.extraction_run WHERE id = @r AND next_visit_overdue_days IS NULL AND since_last_visit_days = 42"));
        Assert.Equal(2L, await RunAsync("SELECT count(*) FROM care.task WHERE id IN (@open, @done) AND NOT visit_or_booking_found")); // 前から「受診を確かめた」で閉じた作業も、値を埋めずに残る
        Assert.Equal(2L, await RunAsync("SELECT count(*) FROM care.task_trigger WHERE task_id IN (@open, @done) AND condition_kind = 'since_last_visit'"));
        Assert.Equal("ZC001", (await Assert.ThrowsAsync<PostgresException>(() => RunAsync("UPDATE care.task SET visit_or_booking_found = true WHERE id = @done"))).SqlState);
        Assert.Equal(1L, await RunAsync("WITH u AS (UPDATE care.task SET visit_or_booking_found = true WHERE id = @open RETURNING 1) SELECT count(*) FROM u"));

        // 戻す：次回の目安の理由の行がある間は拒み、行は残る。なければ戻せる。
        await RunAsync("""
            INSERT INTO care.task_trigger (tenant_id, task_id, seq, condition_kind, reference_basis, reference_ref, reference_date, threshold_days, elapsed_days, as_of_date)
            VALUES (@t, @open, 2, 'next_visit_unbooked', 'next_visit_guide', 'nv-1', current_date - 15, 14, 15, current_date)
            """);
        Assert.Equal(PostgresErrorCodes.CheckViolation, (await Assert.ThrowsAsync<PostgresException>(() => MigrateAsync(Before))).SqlState);
        Assert.Equal(1L, await RunAsync("SELECT count(*) FROM care.task_trigger WHERE task_id = @open AND condition_kind = 'next_visit_unbooked'"));
    }
}
