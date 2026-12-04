using System.Text.RegularExpressions;

namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// 組F：模擬の相手だけが起こせる故障（docs/specs/billing-link.md 10.1・10.2・10.3）を、部品の口の高さで確かめる（B-24）。
/// 実装より先に qa が書いた（実装前なので全件失敗する）。実装の PR（#246）で Status=Pending を外す。
/// 確かめること：10.2 の表の各行、「1回目」を医療機関・患者番号・操作の種類ごとに数えること、「いつも」の値が何度でも同じ故障になること、
/// PendingCalls の数、Reset(TenantId) がほかの医療機関の記憶と数を消さないこと、医療機関ごとの記憶の分離、模擬の相手の細部（符号・識別子の形・二重登録の疑い）。
/// 試験ごとに新しい医療機関（並行の試験が互いの「1回目」を消さない）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class MockReceiptSystemFaultScriptTests
{
    private static int _counter;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateOnly Day = new(2026, 12, 4);

    private static Guid NewTenant() => new(Interlocked.Increment(ref _counter), 0x247, 0, [0, 0, 0, 0, 0, 0, 0, 2]);

    private static string NewNumber() => $"F{Interlocked.Increment(ref _counter):D8}";

    private static (MockHandle Mock, AdapterHandle Adapter) NewMock()
    {
        var mock = new MockHandle(MockFactory.Create());
        return (mock, mock.Adapter);
    }

    // ---------- 受け付ける（上記以外）：相手の識別子と記憶 ----------

    [Fact]
    [Trait("Req", "REQ-503-5")]
    public async Task F_an_ordinary_number_is_accepted_with_a_reference_of_the_form_date_and_a_five_digit_serial_numbered_per_clinic_and_day_and_remembered_with_what_was_sent()
    {
        var (mock, adapter) = NewMock();
        var tenant = NewTenant();
        var number = NewNumber();
        var encounter = Guid.Parse("0a246000-0000-4000-8000-0000000000e1");
        var physician = Guid.Parse("0a246000-0000-4000-8000-0000000000d1");

        var first = await adapter.SubmitAsync(tenant, number, Day, "03", Ct, "Return", 2, 1, encounter, physician);
        var second = await adapter.SubmitAsync(tenant, NewNumber(), Day, "03", Ct);
        var nextDay = await adapter.SubmitAsync(tenant, NewNumber(), Day.AddDays(1), "03", Ct);

        Assert.True(first.IsAccepted && second.IsAccepted && nextDay.IsAccepted);
        Assert.Matches(new Regex(@"^20261204-\d{5}\z", RegexOptions.CultureInvariant), first.VisitRef!);
        Assert.Matches(new Regex(@"^20261205-\d{5}\z", RegexOptions.CultureInvariant), nextDay.VisitRef!);
        var serialOfFirst = int.Parse(first.VisitRef![9..], System.Globalization.CultureInfo.InvariantCulture);
        var serialOfSecond = int.Parse(second.VisitRef![9..], System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(serialOfFirst + 1, serialOfSecond); // 医療機関・診療日ごとの通し番号

        var received = mock.Received(tenant);
        Assert.Equal(3, received.Count);
        var kept = Assert.Single(received, r => r.Contains(number));
        Assert.Contains(encounter.ToString("D"), kept);
        Assert.Contains(physician.ToString("D"), kept);
        Assert.Contains("2026-12-04", kept);
        Assert.Contains("03", kept);
        Assert.Contains(first.VisitRef!, kept);
        Assert.Contains(kept, v => string.Equals(v, "Return", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("2", kept);
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task F_the_same_key_twice_is_a_suspected_double_registration_with_code_16_and_the_inquiry_points_at_the_first_one_only()
    {
        var (mock, adapter) = NewMock();
        var (tenant, number) = (NewTenant(), NewNumber());
        var first = await adapter.SubmitAsync(tenant, number, Day, "01", Ct);

        var second = await adapter.SubmitAsync(tenant, number, Day, "01", Ct, attemptNumber: 2);

        Assert.Equal("Unknown", second.Kind);
        Assert.Equal("DuplicateSuspected", second.Cause);
        Assert.Equal("16", second.ErrorCode);
        Assert.Equal(1, mock.ReceivedCount(tenant));
        Assert.Equal(first.VisitRef, (await adapter.FindAsync(tenant, number, Day, "01", Ct)).VisitRef);
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    public async Task F_a_send_with_zero_finalized_records_is_rejected_with_E01_and_not_remembered()
    {
        var (mock, adapter) = NewMock();
        var (tenant, number) = (NewTenant(), NewNumber());

        var outcome = await adapter.SubmitAsync(tenant, number, Day, "01", Ct, recordCount: 0);

        Assert.Equal("Rejected", outcome.Kind);
        Assert.Equal("E01", outcome.ErrorCode);
        Assert.Equal(0, mock.ReceivedCount(tenant));
        Assert.Equal("NotFound", (await adapter.FindAsync(tenant, number, Day, "01", Ct)).Kind);
    }

    // ---------- 故障の値（10.2 の表） ----------

    [Fact]
    [Trait("Req", "REQ-503-1")]
    public async Task F_99003_is_always_rejected_with_E99_and_99009_is_rejected_with_E10_and_is_never_found()
    {
        var (mock, adapter) = NewMock();
        var tenant = NewTenant();

        for (var i = 0; i < 3; i++)
        {
            var outcome = await adapter.SubmitAsync(tenant, "99003", Day, "01", Ct, attemptNumber: i + 1);
            Assert.Equal(("Rejected", "E99"), (outcome.Kind, outcome.ErrorCode));
            var other = await adapter.SubmitAsync(tenant, "99009", Day, "01", Ct, attemptNumber: i + 1);
            Assert.Equal(("Rejected", "E10"), (other.Kind, other.ErrorCode));
            Assert.Equal("NotFound", (await adapter.FindAsync(tenant, "99009", Day, "01", Ct)).Kind);
        }

        Assert.Equal(0, mock.ReceivedCount(tenant));
    }

    [Theory]
    [Trait("Req", "REQ-503-1")]
    [InlineData("99004", "NotDelivered", null)]
    [InlineData("99005", "OtherTerminalInUse", "90")]
    [InlineData("99008", "AuthFailure", null)]
    public async Task F_the_first_send_fails_in_the_way_of_the_value_and_nothing_is_remembered_and_the_second_send_is_accepted(string number, string kind, string? code)
    {
        var (mock, adapter) = NewMock();
        var tenant = NewTenant();

        var first = await adapter.SubmitAsync(tenant, number, Day, "01", Ct);
        Assert.Equal(kind, first.Kind);
        Assert.Equal(code, first.ErrorCode);
        Assert.Equal(0, mock.ReceivedCount(tenant));
        Assert.Equal("NotFound", (await adapter.FindAsync(tenant, number, Day, "01", Ct)).Kind);

        var second = await adapter.SubmitAsync(tenant, number, Day, "01", Ct, attemptNumber: 2);

        Assert.True(second.IsAccepted, second.ToString());
        Assert.Equal(1, mock.ReceivedCount(tenant));
    }

    [Fact]
    [Trait("Req", "REQ-503-1")]
    [Trait("Req", "REQ-501-6")]
    public async Task F_99006_throws_on_the_first_send_without_the_number_in_the_message_remembers_nothing_and_the_second_send_is_accepted()
    {
        var (mock, adapter) = NewMock();
        var tenant = NewTenant();

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => adapter.SubmitAsync(tenant, "99006", Day, "01", Ct));

        Assert.DoesNotContain("99006", thrown.Message, StringComparison.Ordinal); // 例外の文言に値を入れない（9節）
        Assert.DoesNotContain("99006", thrown.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, mock.ReceivedCount(tenant));
        Assert.True((await adapter.SubmitAsync(tenant, "99006", Day, "01", Ct, attemptNumber: 2)).IsAccepted);
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task F_99007_the_first_send_is_remembered_but_unknown_timeout_and_the_first_inquiry_is_unknown_too_counted_separately_from_the_send()
    {
        var (mock, adapter) = NewMock();
        var tenant = NewTenant();

        var sent = await adapter.SubmitAsync(tenant, "99007", Day, "01", Ct);
        var firstInquiry = await adapter.FindAsync(tenant, "99007", Day, "01", Ct); // 送信の1回目の後でも、照会の「1回目」
        var secondInquiry = await adapter.FindAsync(tenant, "99007", Day, "01", Ct);

        Assert.Equal(("Unknown", "Timeout"), (sent.Kind, sent.Cause));
        Assert.Equal(1, mock.ReceivedCount(tenant));
        Assert.Equal(("Unknown", "Timeout"), (firstInquiry.Kind, firstInquiry.Cause));
        Assert.True(secondInquiry.IsFound, secondInquiry.ToString());
    }

    [Theory]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    [InlineData("99001", true)] // 記憶に残してから、取り消しの合図まで応答しない。照会すると見つかる
    [InlineData("99002", false)] // 記憶に残さず、取り消しの合図まで応答しない。照会すると見つからない
    public async Task F_99001_and_99002_stall_on_the_first_send_until_the_signal_and_differ_in_whether_the_visit_was_remembered(string number, bool remembered)
    {
        var (mock, adapter) = NewMock();
        var tenant = NewTenant();
        using var signal = new CancellationTokenSource();

        var call = adapter.SubmitAsync(tenant, number, Day, "01", signal.Token);
        await Task.Delay(300, Ct);
        Assert.False(call.IsCompleted, "応答してしまった（合図まで応答しないはず）");
        await signal.CancelAsync();
        var finished = await Task.WhenAny(call, Task.Delay(TimeSpan.FromSeconds(5), Ct));
        Assert.Same(call, finished);
        try { await call; } catch (OperationCanceledException) { }

        Assert.Equal(remembered ? 1 : 0, mock.ReceivedCount(tenant));
        var inquiry = await adapter.FindAsync(tenant, number, Day, "01", Ct); // 照会はふつう
        Assert.Equal(remembered ? "Found" : "NotFound", inquiry.Kind);
        // 2回目の送信はふつう：記憶に残してあるなら二重登録の疑い、残していなければ受理
        var again = await adapter.SubmitAsync(tenant, number, Day, "01", Ct, attemptNumber: 2);
        Assert.Equal(remembered ? "Unknown" : "Accepted", again.Kind);
    }

    [Fact]
    [Trait("Req", "REQ-501-7")]
    [Trait("Hazard", "HZ-110")]
    public async Task F_the_always_stalling_range_stalls_every_send_and_inquiry_every_time_counts_pending_calls_and_remembers_nothing()
    {
        var (mock, adapter) = NewMock();
        var tenant = NewTenant();
        var numbers = new[] { "99010", "99015", "99019" }; // 範囲の中の番号を患者ごとに変えれば、同じ医療機関で何件でも作れる

        for (var round = 0; round < 2; round++) // 「いつも」：何度でも同じ故障（1回目だけではない）
        {
            using var signal = new CancellationTokenSource();
            var calls = numbers.Select(n => adapter.SubmitAsync(tenant, n, Day, "01", signal.Token)).ToList();
            var inquiry = adapter.FindAsync(tenant, "99012", Day, "01", signal.Token);
            var until = DateTime.UtcNow.AddSeconds(15);
            while (mock.PendingCalls(tenant) != 4 && DateTime.UtcNow < until) await Task.Delay(20, Ct);

            Assert.Equal(4, mock.PendingCalls(tenant)); // 止まっている呼び出しの数（送信3件と照会1件）
            Assert.All(calls, c => Assert.False(c.IsCompleted));
            Assert.False(inquiry.IsCompleted);

            await signal.CancelAsync();
            var all = Task.WhenAll(calls.Cast<Task>().Append(inquiry).Select(async t => { try { await t; } catch (OperationCanceledException) { } }));
            Assert.Same(all, await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(5), Ct)));
            Assert.Equal(0, mock.PendingCalls(tenant));
        }

        Assert.Equal(0, mock.ReceivedCount(tenant)); // 記憶に残さない
    }

    [Fact]
    [Trait("Req", "REQ-501-7")]
    [Trait("Hazard", "HZ-110")]
    public async Task F_the_always_not_delivered_range_never_delivers_and_never_finds_however_many_times()
    {
        var (mock, adapter) = NewMock();
        var tenant = NewTenant();

        foreach (var number in new[] { "99020", "99025", "99029" })
        {
            for (var i = 0; i < 3; i++)
            {
                Assert.Equal("NotDelivered", (await adapter.SubmitAsync(tenant, number, Day, "01", Ct, attemptNumber: i + 1)).Kind);
                Assert.Equal("NotFound", (await adapter.FindAsync(tenant, number, Day, "01", Ct)).Kind);
            }
        }

        Assert.Equal(0, mock.ReceivedCount(tenant));
    }

    [Fact]
    [Trait("Req", "REQ-501-7")]
    public async Task F_the_numbers_next_to_the_ranges_are_ordinary_numbers()
    {
        var (mock, adapter) = NewMock();
        var tenant = NewTenant();

        foreach (var number in new[] { "99000", "99030", "9901", "990010", "099010" })
            Assert.True((await adapter.SubmitAsync(tenant, number, Day, "01", Ct)).IsAccepted, number);

        Assert.Equal(5, mock.ReceivedCount(tenant));
    }

    // ---------- 医療機関ごとの分離と Reset(TenantId) ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task F_memory_and_first_failure_counts_are_kept_per_clinic_and_reset_of_one_clinic_does_not_touch_the_other()
    {
        var (mock, adapter) = NewMock();
        var (a, b) = (NewTenant(), NewTenant());
        var number = NewNumber();

        // 同じ患者番号・日・診療科でも、医療機関が違えば二重登録の疑いにならない
        Assert.True((await adapter.SubmitAsync(a, number, Day, "01", Ct)).IsAccepted);
        Assert.True((await adapter.SubmitAsync(b, number, Day, "01", Ct)).IsAccepted);
        Assert.Equal(1, mock.ReceivedCount(a));
        Assert.Equal(1, mock.ReceivedCount(b));
        // 「1回目」の数も医療機関ごと：A で使った 99004 の1回目は、B の1回目をなくさない
        Assert.Equal("NotDelivered", (await adapter.SubmitAsync(a, "99004", Day, "01", Ct)).Kind);
        Assert.Equal("NotDelivered", (await adapter.SubmitAsync(b, "99004", Day, "01", Ct)).Kind);
        Assert.True((await adapter.SubmitAsync(a, "99004", Day, "01", Ct, attemptNumber: 2)).IsAccepted);

        mock.Reset(a); // A の記憶と「1回目」の数だけを空にする

        Assert.Equal(0, mock.ReceivedCount(a));
        Assert.Equal(1, mock.ReceivedCount(b)); // B の記憶は残る
        Assert.Equal("NotDelivered", (await adapter.SubmitAsync(a, "99004", Day, "01", Ct, attemptNumber: 3)).Kind); // A の「1回目」が戻る
        Assert.True((await adapter.SubmitAsync(b, "99004", Day, "01", Ct, attemptNumber: 2)).IsAccepted); // B の数は消えていない（2回目の振る舞いのまま）
        Assert.Equal("Found", (await adapter.FindAsync(b, number, Day, "01", Ct)).Kind);
        Assert.False(mock.HasGlobalReset, "全体を空にする Reset() は作らない（並行の試験の記憶と数を消すため。10.1）");
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task F_pending_calls_are_counted_per_clinic()
    {
        var (mock, adapter) = NewMock();
        var (a, b) = (NewTenant(), NewTenant());
        using var signal = new CancellationTokenSource();

        var call = adapter.SubmitAsync(a, "99011", Day, "01", signal.Token);
        var until = DateTime.UtcNow.AddSeconds(15);
        while (mock.PendingCalls(a) != 1 && DateTime.UtcNow < until) await Task.Delay(20, Ct);

        Assert.Equal(1, mock.PendingCalls(a));
        Assert.Equal(0, mock.PendingCalls(b));
        await signal.CancelAsync();
        try { await call; } catch (OperationCanceledException) { }
        Assert.Equal(0, mock.PendingCalls(a));
    }
}
