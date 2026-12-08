using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;

using Zero.Api.Tests.BillingLink.ReceiptSystemContract;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #429（BL-3）の受入試験：照会の絞り方と内容の比べ（「相違」）、受付時刻の細かさ、受理のときの結び付け（設計メモ 5節・6.2・6.2.1・6.3・6.6。受入条件3・8の後半・11、
/// M3B-04・05・06・07 の encounter_already_linked・15・16）。
/// 照会に回すための「不明」は、部品の差し替え（送信を模擬の相手に届けた後に例外にする・届けずに例外にする）で作る（模擬の相手の故障の値の多くは、
/// 送る前の確かめ（6.1）で先に止まるため）。差し替えはこのクラスの中だけ（<see cref="BillingLinkTestBase.AdapterBehavior"/>）。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue429InquiryTests : Issue429Base
{
    private enum SendMode
    {
        Forward,
        ForwardThenFail,
        FailWithoutForward,
    }

    private SendMode _send = SendMode.Forward;
    private Func<Task>? _beforeSubmit;
    private readonly List<string?> _knownRefs = [];

    protected override Func<MethodInfo, object?[], object?, object?>? AdapterBehavior => (method, args, inner) =>
    {
        if (method.Name == "SubmitVisitAsync")
        {
            var before = _beforeSubmit;
            _beforeSubmit = null;
            return typeof(Issue429InquiryTests).GetMethod(nameof(RunAsync), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(method.ReturnType.GetGenericArguments()[0])
                .Invoke(null, [method, args, inner, before, _send != SendMode.FailWithoutForward, _send != SendMode.Forward]);
        }

        if (method.Name == "FindVisitAsync")
        {
            var known = args[0]!.GetType().GetProperty("KnownRef")?.GetValue(args[0]);
            lock (_knownRefs) _knownRefs.Add(BillingReflection.Flat(known));
        }

        return method.Invoke(inner, args);
    };

    private static async Task<T> RunAsync<T>(MethodInfo method, object?[] args, object? inner, Func<Task>? before, bool forward, bool fail)
    {
        if (before is not null) await before();
        var result = default(T);
        if (forward) result = await (Task<T>)method.Invoke(inner, args)!;
        if (fail) throw new InvalidOperationException("試験：部品が例外を投げた");
        return result!;
    }

    private async Task<string> VisitTimeTextAsync(string encounterId) =>
        (string)(await ScalarAdminAsync("SELECT visit_time::text FROM billing_link.submission WHERE encounter_id = @e AND kind = 'visit_registration' AND generation = 1", ("e", Guid.Parse(encounterId))))!;

    private async Task<TimeOnly> VisitTimeAsync(string encounterId) => TimeOnly.Parse(await VisitTimeTextAsync(encounterId), System.Globalization.CultureInfo.InvariantCulture);

    private async Task SetVisitTimeAsOwnerAsync(string encounterId, TimeOnly time) =>
        await ScalarAdminAsync("UPDATE billing_link.submission SET visit_time = @v WHERE encounter_id = @e AND kind = 'visit_registration'", ("v", time), ("e", Guid.Parse(encounterId)));

    private static List<string> DifferentItems(JsonNode state) =>
        (state["differentItems"] as JsonArray ?? throw new Xunit.Sdk.XunitException($"相違の状態に differentItems の配列がない（推測 (5)）：{state.ToJsonString()}"))
            .Select(x => (string)x!).Order(StringComparer.Ordinal).ToList();

    /// <summary>不明の送信を作る（mode のとおり模擬の相手に届けて・届けずに、部品の例外で不明にする）。</summary>
    private async Task<(Visit V, string SubmissionId)> UnknownAsync(Setup s, int person, string number, SendMode mode, string? existingPatientId = null, string? existingZeroNumber = null)
    {
        var v = await FinalizedVisitAsync(s, person, number, existingPatientId: existingPatientId, existingZeroNumber: existingZeroNumber);
        _send = mode;
        var state = await SubmitOkAsync(s.Clerk, v);
        _send = SendMode.Forward;
        Assert.Equal("unknown", Status(state));
        var id = SubmissionIdOf(state);
        await MakeAttemptsOldAsync(s.Tenant, id);
        return (v, id);
    }

    // ======================= M3B-04：別の内容の受付がすでにある → 16 → 不明 → 照会 → 相違 =======================

    [Fact]
    [Trait("Req", "REQ-502-1")]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B04_a_different_visit_already_there_goes_16_unknown_then_conflict_with_the_physician_and_visit_time_and_no_link_and_shows_as_conflict_in_the_list()
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var number = Means().Arrange(s.Tenant.Id, Issue428Fault.DifferentVisitAlreadyThere, today, "01");
        var v = await FinalizedVisitAsync(s, 1, number);
        var sent = await SubmitOkAsync(s.Clerk, v);
        Assert.Equal("unknown", Status(sent));
        var id = SubmissionIdOf(sent);
        await MakeAttemptsOldAsync(s.Tenant, id);

        var conflict = await InquireOkAsync(s.Clerk, v, id);
        Assert.Equal("conflict", Status(conflict));
        Assert.Equal(["physician", "visit_time"], DifferentItems(conflict));
        Assert.Equal(0, await VisitLinksAsync(s.Tenant));
        var last = (await LedgerAsync(id))[^1];
        Assert.Equal("found_different", last.Outcome);
        Assert.NotNull(last.Ref); // 職員がレセコンで探せるよう識別子は残す

        // 受付一覧・GET の状態が同じ「相違」。受理・不明と同じ値にしない
        var listed = await AssertListAndStateAgreeAsync(s.Clerk, v.EncounterId);
        Assert.Equal("conflict", Status(listed));
        var row = RowOf(await ListAsync(s.Clerk), v.EncounterId)!["billing"]!;
        Assert.Equal(["physician", "visit_time"], DifferentItems(row));

        // 「相違」から照会し直しても相違のまま（受理と読まない）
        Assert.Equal("conflict", Status(await InquireOkAsync(s.Clerk, v, id)));
        Assert.Equal(0, await VisitLinksAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B04_a_resend_from_conflict_is_409_exists_elsewhere_while_the_other_visit_stands_and_accepted_after_it_is_cancelled()
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var number = Means().Arrange(s.Tenant.Id, Issue428Fault.DifferentVisitAlreadyThere, today, "01");
        var v = await FinalizedVisitAsync(s, 1, number);
        var id = SubmissionIdOf(await SubmitOkAsync(s.Clerk, v));
        await MakeAttemptsOldAsync(s.Tenant, id);
        Assert.Equal("conflict", Status(await InquireOkAsync(s.Clerk, v, id)));
        var otherRef = (await LedgerAsync(id))[^1].Ref!;

        var attempts = await AttemptsAsync(s.Tenant);
        await AssertStatusAsync(await ResendAsync(s.Clerk, id, v.PatientId, v.EncounterId), HttpStatusCode.Conflict, "receipt-visit-exists-elsewhere");
        Assert.Equal(attempts, await AttemptsAsync(s.Tenant));

        Means().CancelReceiptSide(s.Tenant.Id, otherRef);
        var resent = await ResendOkAsync(s.Clerk, v, id);
        Assert.Equal("accepted", Status(resent));
        Assert.Equal(1, await VisitLinksOfAsync(v.EncounterId));
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B04_after_the_receipt_side_is_fixed_to_the_sent_content_an_inquiry_from_conflict_reads_found_and_links_with_owner_zero()
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var number = Means().Arrange(s.Tenant.Id, Issue428Fault.DifferentVisitAlreadyThere, today, "01");
        var v = await FinalizedVisitAsync(s, 1, number);
        var id = SubmissionIdOf(await SubmitOkAsync(s.Clerk, v));
        await MakeAttemptsOldAsync(s.Tenant, id);
        Assert.Equal("conflict", Status(await InquireOkAsync(s.Clerk, v, id)));

        Means().FixReceiptSide(s.Tenant.Id, number, today, "01", await VisitTimeAsync(v.EncounterId), "D0001");
        var found = await InquireOkAsync(s.Clerk, v, id);
        Assert.Equal("accepted", Status(found));
        Assert.Equal("found", (await LedgerAsync(id))[^1].Outcome);
        var link = await VisitLinkRowAsync(v.EncounterId);
        Assert.Equal("zero", (string?)link!["owner"]);
        Assert.NotNull(link["source_attempt_id"]);
        Assert.Equal(Guid.Parse(v.PatientId), (Guid)link["patient_id"]!);
    }

    // ======================= M3B-05：Found の項目が欠ける =======================

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B05_a_found_with_missing_facts_is_conflict_not_accepted_and_the_missing_items_are_listed_as_different()
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var number = Means().Arrange(s.Tenant.Id, Issue428Fault.FoundFactsMissing, today, "01");
        var (v, id) = await UnknownAsync(s, 1, number, SendMode.ForwardThenFail);

        var state = await InquireOkAsync(s.Clerk, v, id);
        Assert.Equal("conflict", Status(state));
        Assert.Contains("physician", DifferentItems(state));
        Assert.Contains("visit_time", DifferentItems(state));
        Assert.Equal(0, await VisitLinksAsync(s.Tenant));
    }

    // ======================= M3B-06：同じ鍵に受付時刻の違う2つの受付 =======================

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B06_two_visits_on_the_same_key_are_narrowed_by_the_visit_time_and_the_one_of_the_sent_minute_is_linked()
    {
        var s = await SetUpReceptionAsync();
        var number = NewNumber();
        var (v, id) = await UnknownAsync(s, 1, number, SendMode.FailWithoutForward); // 相手には届いていない
        var minute = await VisitTimeAsync(v.EncounterId);
        var today = await DbTodayAsync();
        var (mine, other) = Means().AddTwoVisitsOnSameKey(s.Tenant.Id, number, today, "01", minute.Add(TimeSpan.FromSeconds(20)), minute.AddMinutes(-7), "D0001");

        var state = await InquireOkAsync(s.Clerk, v, id);
        Assert.Equal("accepted", Status(state));
        Assert.Equal(mine, (string?)(await VisitLinkRowAsync(v.EncounterId))!["external_visit_ref"]);
        Assert.NotEqual(other, mine);
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B06_M3B16_two_visits_in_the_same_minute_are_unknown_ambiguous_match_recorded_as_is_and_not_linked()
    {
        var s = await SetUpReceptionAsync();
        var number = NewNumber();
        var (v, id) = await UnknownAsync(s, 1, number, SendMode.FailWithoutForward);
        var minute = await VisitTimeAsync(v.EncounterId);
        var today = await DbTodayAsync();
        _ = Means().AddTwoVisitsOnSameKey(s.Tenant.Id, number, today, "01", minute.Add(TimeSpan.FromSeconds(5)), minute.Add(TimeSpan.FromSeconds(50)), "D0001");

        var state = await InquireOkAsync(s.Clerk, v, id);
        Assert.Equal("unknown", Status(state));
        var last = (await LedgerAsync(id))[^1];
        Assert.Equal("unknown", last.Outcome);
        Assert.Equal("ambiguous_match", last.Cause); // malformed_response に読み替えない（6.6）
        Assert.Equal(0, await VisitLinksAsync(s.Tenant));
    }

    // ======================= M3B-15：受付時刻は分の単位 =======================

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B15_the_visit_time_in_the_ledger_row_and_in_what_the_mock_received_has_zero_seconds()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, NewNumber());
        Assert.Equal("accepted", Status(await SubmitOkAsync(s.Clerk, v)));

        var stored = await VisitTimeAsync(v.EncounterId);
        Assert.Equal(0, stored.Second);
        var accepted = (DateTime)(await ScalarAdminAsync("SELECT (accepted_at AT TIME ZONE 'Asia/Tokyo') FROM reception.encounter WHERE id = @e", ("e", Guid.Parse(v.EncounterId))))!;
        Assert.Equal(new TimeOnly(accepted.Hour, accepted.Minute, 0), stored);

        var received = Assert.Single(Mock().Received(s.Tenant.Id));
        Assert.Contains(received, value => value == stored.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) || value == stored.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture)
            || value == stored.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B15_an_existing_row_with_seconds_is_not_conflict_for_the_seconds_alone_but_a_different_minute_is_conflict_on_visit_time()
    {
        var s = await SetUpReceptionAsync();
        var (v, id) = await UnknownAsync(s, 1, NewNumber(), SendMode.ForwardThenFail); // 相手には分の単位の時刻で届いた
        var minute = await VisitTimeAsync(v.EncounterId);

        // 秒のある既存の行（BL-1 の行。所有者の接続で入れる）：秒の違いだけでは相違にならない
        await SetVisitTimeAsOwnerAsync(v.EncounterId, minute.Add(TimeSpan.FromSeconds(37)));
        Assert.Equal("accepted", Status(await InquireOkAsync(s.Clerk, v, id)));

        // 別の受付で、分が違えば相違（visit_time）
        var (w, id2) = await UnknownAsync(s, 2, NewNumber(), SendMode.ForwardThenFail);
        var minute2 = await VisitTimeAsync(w.EncounterId);
        await SetVisitTimeAsOwnerAsync(w.EncounterId, minute2.AddMinutes(1));
        var state = await InquireOkAsync(s.Clerk, w, id2);
        Assert.Equal("conflict", Status(state));
        Assert.Equal(["visit_time"], DifferentItems(state));
        Assert.Equal(0, await VisitLinksOfAsync(w.EncounterId));
    }

    // ======================= M3B-16：KnownRef =======================

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Hazard", "HZ-108")]
    public async Task M3B16_after_a_conflict_the_next_inquiry_passes_the_known_reference_and_a_reference_to_a_visit_of_another_department_is_never_found()
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var number = Means().Arrange(s.Tenant.Id, Issue428Fault.DifferentVisitAlreadyThere, today, "01");
        var v = await FinalizedVisitAsync(s, 1, number);
        var id = SubmissionIdOf(await SubmitOkAsync(s.Clerk, v));
        await MakeAttemptsOldAsync(s.Tenant, id);
        lock (_knownRefs) _knownRefs.Clear();
        Assert.Equal("conflict", Status(await InquireOkAsync(s.Clerk, v, id)));
        var conflictRef = (await LedgerAsync(id))[^1].Ref!;
        lock (_knownRefs) Assert.Null(Assert.Single(_knownRefs)); // 最初の照会は識別子なし

        _ = await InquireOkAsync(s.Clerk, v, id);
        lock (_knownRefs) Assert.Equal(conflictRef, _knownRefs[^1]); // 相違の識別子を KnownRef に渡す

        // 前の結果の識別子を、同じ患者・同じ日の別の診療科（03）の受付に向けた（所有者の接続）：その照会は found にならない（模擬の探し方と内容の比べの二重の守り）
        var otherDepartment = ReceiptSide(s.Tenant.Id, number, today, null, null, department: "03", physician: "D0001", time: await VisitTimeAsync(v.EncounterId));
        await ScalarAdminAsync("UPDATE billing_link.submission_attempt_result SET external_visit_ref = @r WHERE tenant_id = @t AND external_visit_ref = @old",
            ("r", otherDepartment), ("t", s.Tenant.Id), ("old", conflictRef));
        var state = await InquireOkAsync(s.Clerk, v, id);
        Assert.NotEqual("accepted", Status(state));
        Assert.NotEqual("found", (await LedgerAsync(id))[^1].Outcome);
        Assert.Equal(0, await VisitLinksAsync(s.Tenant));
    }

    // ======================= M3B-07（後半）：受理のときに ZERO の受付の側にすでに結び付けがある =======================

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B07_when_the_encounter_already_has_a_visit_link_at_transaction_2_the_acceptance_is_unknown_encounter_already_linked_and_no_second_link_is_made()
    {
        // 先の読みを外す変異でも、一意制約の違反をやり直して同じ結果になる（500 にしない、結果を書かずに残さない）
        var s = await SetUpReceptionAsync();
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var v = await FinalizedVisitAsync(s, 1, number, existingPatientId: p.PatientId, existingZeroNumber: p.ZeroNumber);
        var today = await DbTodayAsync();
        // 送る前の確かめ（一覧）の後・トランザクション2の前に、その受付に結び付けができた組（起きないはずの組を、所有者の接続で作る）
        var otherRef = $"QA{Guid.NewGuid().ToString("N")[..10]}";
        _beforeSubmit = () => InsertVisitLinkAsOwnerAsync(s, v.EncounterId, p.PatientId, number, today, otherRef);

        var response = await SubmitAsync(s.Clerk, v.EncounterId, v.PatientId);
        var state = await StateAsync(response, HttpStatusCode.OK);
        Assert.Equal("unknown", Status(state));
        var last = (await LedgerAsync(SubmissionIdOf(state)))[^1];
        Assert.Equal("encounter_already_linked", last.Cause);
        Assert.Equal(1, await VisitLinksOfAsync(v.EncounterId));
        Assert.Equal(otherRef, (string?)(await VisitLinkRowAsync(v.EncounterId))!["external_visit_ref"]);
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "billing_link.visit_link_conflict", v.PatientId));
        AssertNoWordInLogs(otherRef);

        // この「不明」は照会・送り直しが 409 visit-registration-not-used で進まない
        await MakeAttemptsOldAsync(s.Tenant, SubmissionIdOf(state));
        await AssertStatusAsync(await InquireAsync(s.Clerk, SubmissionIdOf(state), v.PatientId, v.EncounterId), HttpStatusCode.Conflict, "visit-registration-not-used");
    }

    // ======================= 照会を受ける状態は unknown と conflict だけ（6.2） =======================

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC3_an_inquiry_is_taken_from_unknown_and_conflict_only_and_one_from_accepted_is_still_refused()
    {
        var s = await SetUpReceptionAsync();
        var v = await FinalizedVisitAsync(s, 1, NewNumber());
        var state = await SubmitOkAsync(s.Clerk, v);
        Assert.Equal("accepted", Status(state));
        var response = await InquireAsync(s.Clerk, SubmissionIdOf(state), v.PatientId, v.EncounterId);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode); // 受理からは照会しない（今のまま）
        Assert.Equal(1, await VisitLinksAsync(s.Tenant));
    }
}