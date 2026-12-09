using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #434（BL-8）の受入試験：主な防御を、操作の順番を乱数で入れ替えても成り立つかで確かめる（design-and-verification.md 3.5）。
/// 守り：
/// D1 二重の登録をしない・「不明」を自動で送り直さない（HZ-107。受入条件2・3・5）：医師の確定、背景の処理の一回り（dbNow を前へ進める）、医事職員の来院・中途データの送信と送り直し、
///    部品の次の答えを「他端末使用中」か「不明」にする、を乱数で並べても、操作のたびに次が成り立つ：
///    相手に届いた来院・中途データは患者番号ごとに1つまで／自動の送り直しの試行の直前の試行は必ず「他端末使用中」（「不明」・結果のない試行の後に自動の試行がない）／
///    職員の試行から数えた自動の送り直しは設定の回数まで／確定と同時の送信の試行は試行1だけ。
/// D2 医療機関の分離（ADR-0038 決定2）：2つの医療機関で操作と一回りを乱数で並べても、第二（自動の処理を使わない設定）には自動の行が1つもできず、
///    第一の一回りは第二の台帳・受付の状態を変えない。
/// 乱数の種は 434・4340（D1）、4341・43410（D2）。落ちたら種と操作の列（種類と番号だけ）を出す。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue434OrderTests : Issue434Base
{
    [Theory]
    [Trait("Req", "REQ-503-2")]
    [Trait("Req", "REQ-503-3")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(434)]
    [InlineData(4340)]
    public async Task D1_no_double_registration_and_no_automatic_resend_after_unknown_whatever_the_order(int seed)
    {
        var random = new Random(seed);
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var encounters = new List<Ready431>();
        var trace = new List<string>();
        var clock = await DbNowAsync();

        try
        {
            for (var step = 0; step < 18; step++)
            {
                var op = random.Next(6);
                var pick = encounters.Count == 0 ? -1 : random.Next(encounters.Count);
                if (op == 0 && encounters.Count < 4)
                {
                    trace.Add($"finalize#{encounters.Count + 1}");
                    encounters.Add(await FinalizedAsync(s, encounters.Count + 1));
                }
                else if (op == 1 || pick < 0)
                {
                    clock = Max(clock, await DbNowAsync()).AddSeconds(random.Next(0, 4) * 70);
                    trace.Add("round");
                    await RoundAsync(s, clock);
                }
                else if (op == 2)
                {
                    trace.Add($"staff-visit#{pick + 1}");
                    await SubmitAsync(s.Clerk, encounters[pick].EncounterId, encounters[pick].PatientId);
                }
                else if (op == 3)
                {
                    trace.Add($"staff-md#{pick + 1}");
                    await SendMdAsync(s.Clerk, encounters[pick].EncounterId, encounters[pick].PatientId);
                }
                else if (op == 4)
                {
                    var subs = await SubmissionsOfAsync(encounters[pick].EncounterId);
                    if (subs.Count == 0) { trace.Add($"staff-resend#{pick + 1}(none)"); continue; }
                    var target = subs[random.Next(subs.Count)];
                    trace.Add($"staff-resend#{pick + 1}:{target.Kind}");
                    await ResendAsync(s.Clerk, target.Id.ToString(), encounters[pick].PatientId, encounters[pick].EncounterId);
                }
                else
                {
                    var method = random.Next(2) == 0 ? "SubmitVisitAsync" : "SubmitMedicalDataAsync";
                    var busy = random.Next(3) != 0;
                    trace.Add($"next-{method}-{(busy ? "busy" : "unknown")}");
                    if (busy) Respond(method, "OtherTerminalInUse", "90");
                    else Respond(method, "Unknown", "Timeout", null);
                }

                await AssertD1Async(s, encounters, seed, trace);
            }
        }
        finally
        {
            Unscript();
        }
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private async Task AssertD1Async(Setup s, IReadOnlyList<Ready431> encounters, int seed, List<string> trace)
    {
        var where = $"種 {seed}、操作の列 {string.Join(" ", trace)}";
        var receivedVisits = Mock().Received(s.Tenant.Id);
        var receivedMd = Md().Received(s.Tenant.Id);
        foreach (var r in encounters)
        {
            Assert.True(receivedVisits.Count(v => v.Contains(r.R.Number)) <= 1, $"同じ受付の来院が相手に2つ届いた（{where}）");
            Assert.True(receivedMd.Count(v => v.Contains(r.R.Number)) <= 1, $"同じ受付の中途データが相手に2つ届いた（{where}）");
            foreach (var sub in await SubmissionsOfAsync(r.EncounterId))
            {
                var attempts = await AttemptsOfAsync(sub.Id.ToString());
                var sinceStaff = 0;
                for (var i = 0; i < attempts.Count; i++)
                {
                    var a = attempts[i];
                    if (a.Kind == "auto_terminal_busy_resend")
                    {
                        Assert.True(i > 0 && attempts[i - 1].Outcome == "other_terminal_in_use",
                            $"自動の送り直しの直前の試行が「他端末使用中」でない（{attempts[i - 1 < 0 ? 0 : i - 1].Outcome ?? "結果なし"}。{where}）");
                        sinceStaff++;
                        Assert.True(sinceStaff <= DefaultMax, $"自動の送り直しが設定の回数を超えた（{where}）");
                    }
                    else
                    {
                        sinceStaff = 0;
                    }

                    if (a.Kind == "auto_on_finalize") Assert.True(a.Number == 1, $"確定と同時の送信の試行が試行1でない（{where}）");
                }
            }
        }
    }

    [Theory]
    [Trait("Req", "REQ-503-2")]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(4341)]
    [InlineData(43410)]
    public async Task D2_a_round_for_one_clinic_never_touches_another_clinic_whatever_the_order(int seed)
    {
        var random = new Random(seed);
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await UseOnFinalizeAsync(a);
        await SetSettingAsync(b, ResendMaxKey, 0); // 第二は自動の処理を使わない（送信のきっかけは既定の職員の操作）
        var sides = new[] { (S: a, List: new List<Ready431>()), (S: b, List: new List<Ready431>()) };
        var trace = new List<string>();
        var clock = await DbNowAsync();

        try
        {
            for (var step = 0; step < 16; step++)
            {
                var side = random.Next(2);
                var (s, list) = sides[side];
                var name = side == 0 ? "A" : "B";
                var op = random.Next(4);
                if (op == 0 && list.Count < 3)
                {
                    trace.Add($"{name}:finalize#{list.Count + 1}");
                    list.Add(await FinalizedAsync(s, list.Count + 1));
                }
                else if (op == 1 && list.Count > 0)
                {
                    var r = list[random.Next(list.Count)];
                    trace.Add($"{name}:staff-visit");
                    if (random.Next(2) == 0) Respond("SubmitVisitAsync", "OtherTerminalInUse", "90");
                    await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId);
                }
                else
                {
                    clock = Max(clock, await DbNowAsync()).AddSeconds(random.Next(0, 3) * 130);
                    trace.Add($"{name}:round");
                    var other = sides[1 - side].S;
                    var before = await Written431Async(other.Tenant);
                    await RoundAsync(s, clock);
                    Assert.True(before == await Written431Async(other.Tenant), $"一回りが別の医療機関の台帳・受付を変えた（種 {seed}、操作の列 {string.Join(" ", trace)}）");
                }

                var autoInB = await AdminCountAsync("""
                    SELECT (SELECT count(*) FROM billing_link.submission WHERE tenant_id = @t AND requested_by_kind <> 'staff')
                         + (SELECT count(*) FROM billing_link.submission_attempt WHERE tenant_id = @t AND started_by_kind <> 'staff')
                         + (SELECT count(*) FROM billing_link.auto_send_request WHERE tenant_id = @t)
                    """, ("t", b.Tenant.Id));
                Assert.True(autoInB == 0, $"自動の処理を使わない医療機関に自動の行ができた（種 {seed}、操作の列 {string.Join(" ", trace)}）");
            }
        }
        finally
        {
            Unscript();
        }
    }
}
