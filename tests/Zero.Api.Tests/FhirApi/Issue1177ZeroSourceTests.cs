using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 今日の予約がある患者を C2 で拾わない（#1177、リスクA）の受入試験のうち、本体の予約・来院・来院せず・取り消しを、実際の標準の読み（FhirApi）と抽出を通して確かめるもの。
/// 実装前の受入テスト（実装の PR で Status=Pending を外す）。扱いの決め方は CareSupport/Issue1177TodaysAppointmentTests、土台は <see cref="Issue561ZeroTestBase"/>。架空のデータだけ。
/// </summary>
[Trait("Issue", "1177")]
[Trait("Req", "REQ-803")]
public sealed class Issue1177ZeroSourceTests : Issue561ZeroTestBase
{
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Hazard", "HZ-202")]
    [Trait("Hazard", "HZ-218")]
    public async Task AC1_AC2_AC3_with_the_main_system_as_source_the_morning_list_is_empty_and_only_those_who_did_not_come_are_picked()
    {
        var c = await ZeroAsync();
        await SetDaysAsync(c.Admin, SinceLastVisitDays, 42);
        var people = new List<(Pat Pat, string Appointment)>();
        for (var i = 1; i <= 4; i++)
        {
            var pat = await PatAsync(c, i);
            await VisitAsync(c, pat, -50);
            people.Add((pat, await SeedBookedAsync(c.S, pat.Id, c.Today, "00:00")));
        }

        // 朝：4人とも、今日の予約がありまだ来ていない
        var morning = await ExtractOkAsync(c.S.Clerk);
        Assert.Equal((0, 4, 0), ((int)morning["createdCount"]!, (int)morning["notMatchingCount"]!, (int)morning["unreadableCount"]!));
        foreach (var (pat, _) in people) Assert.Null(await OpenTaskAsync(c, pat));

        // 1 はまだ来ない、2 は来院した、3 は来院せず、4 は取り消し
        await ArriveOkAsync(c.S, people[1].Pat.Id, people[1].Appointment);
        await NoShowOkAsync(c.S, people[2].Appointment, people[2].Pat.Id);
        await CancelApptOkAsync(c.S, people[3].Appointment, people[3].Pat.Id);
        await ExtractOkAsync(c.S.Clerk);
        Assert.Equal([false, false, true, true], await PickedAsync());

        // 翌日：来なかった1 も拾う。来院した2 は拾わない
        Clock.Advance(TimeSpan.FromDays(1));
        var (nextDay, _) = await RoleAsync(c.S, Role.Nurse, 45);
        await ExtractOkAsync(nextDay);
        Assert.Equal([true, false, true, true], await PickedAsync());

        async Task<List<bool>> PickedAsync()
        {
            var picked = new List<bool>();
            foreach (var (pat, _) in people) picked.Add(await OpenTaskAsync(c, pat) is not null);
            return picked;
        }
    }
}
