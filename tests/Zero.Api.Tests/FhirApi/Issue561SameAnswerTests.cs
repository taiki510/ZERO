using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 「次回の目安」による抽出（#561、リスクA）の受入試験：抽出の答えが、本体の「目安はあるが予約がない」の一覧と一致すること（NB-1、NB-6）。
/// 場面は docs/specs/next-visit-guide.md 6.7 の帰結の表の20行。本体の行を、実際の標準の読みを通して抽出する（変換と期間の絞りの食い違いも見つける）。実装前の受入テスト。
/// </summary>
[Trait("Issue", "561")]
[Trait("Status", "Pending")]
public sealed class Issue561SameAnswerTests : Issue561ZeroTestBase
{
    /// <summary>期待する答え。Encounters は基にする目安の受付（同じ日・同じ目安の日の2つのときだけ2つ。5.1）。載らないなら null。</summary>
    private sealed record Expected(string Label, Pat Patient, string? Category, int Target, params string[] Encounters);

    private async Task<Expected> SceneAsync(Zc c, int row, int i)
    {
        var p = await PatAsync(c, i);
        var s = c.S;
        Expected Listed(string category, int target, params string[] encounters) => new($"{row}行目", p, category, target, encounters);
        var none = new Expected($"{row}行目", p, null, 0);
        switch (row)
        {
            case 1: // 会計で予約を取らずに帰った
                return Listed("not_booked", -20, await GuideAtAsync(c, p, -60, -20));
            case 2: // 予約を取り、後で取り消した
            {
                var e = await GuideAtAsync(c, p, -60, -20);
                await CancelApptOkAsync(s, await SeedBookedAsync(s, p.Id, c.Day(10)), p.Id);
                return Listed("cancelled", -20, e);
            }

            case 3: // 取り消した後に取り直した
                await GuideAtAsync(c, p, -60, -20);
                await CancelApptOkAsync(s, await SeedBookedAsync(s, p.Id, c.Day(10)), p.Id);
                await SeedBookedAsync(s, p.Id, c.Day(12));
                return none;
            case 4: // 来院せずだけがある
                await GuideAtAsync(c, p, -60, -20);
                await NoShowOkAsync(s, await SeedBookedAsync(s, p.Id, c.Day(-20)), p.Id);
                return none;
            case 5: // 来院したが受付を取り消し、予約済みに戻った
            {
                await GuideAtAsync(c, p, -60, -20);
                var appointment = await SeedBookedAsync(s, p.Id, c.Today, "00:00");
                await CancelEncounterOkAsync(s, await ArriveOkAsync(s, p.Id, appointment), p.Id);
                Assert.Equal("booked", await ApptStatusAsync(appointment));
                return none;
            }

            case 6: // 目安の受付と同じ日の予約しかない
            {
                var e = await GuideAtAsync(c, p, -60, -20);
                await SeedBookedAsync(s, p.Id, c.Day(-60), "15:00");
                return Listed("not_booked", -20, e);
            }

            case 7: // 目安の前から入っていた後の日の予約が、予約済みのまま
                await SeedBookedAsync(s, p.Id, c.Day(10));
                await GuideAtAsync(c, p, -60, -20);
                return none;
            case 8: // 前からの予約で、目安の日より前に来た（受診済み。その受診で目安なし）
            {
                var e = await GuideAtAsync(c, p, -60, -20);
                var appointment = await SeedBookedAsync(s, p.Id, c.Today, "00:00");
                await MoveVisitedAppointmentAsync(appointment, await ArriveOkAsync(s, p.Id, appointment), -40);
                return Listed("not_booked", -20, e);
            }

            case 9: // 目安から取った予約どおりに来て、新しい目安がない
            {
                var e = await GuideAtAsync(c, p, -60, -20);
                await ArriveOkAsync(s, p.Id, await SeedBookedAsync(s, p.Id, c.Today, "00:00"));
                return Listed("not_booked", -20, e);
            }

            case 10: // 予約なしで受診し、その受診で目安がない
            {
                var e = await GuideAtAsync(c, p, -60, -20);
                await VisitAsync(c, p, -10);
                return Listed("not_booked", -20, e);
            }

            case 11: // 後の受診で新しい目安を記録した
                await GuideAtAsync(c, p, -60, -30);
                return Listed("not_booked", -18, await GuideAtAsync(c, p, -40, -18));
            case 12: // 新しい受付の目安を「出さない」
            {
                await GuideAtAsync(c, p, -60, -20);
                await RemoveGuideOkAsync(s.Physician, await GuideAtAsync(c, p, -40, -18), p.Id, "withdrawn");
                return none;
            }

            case 13: // 新しい受付の目安を「取り違え」：前の目安
            {
                var e = await GuideAtAsync(c, p, -60, -20);
                await RemoveGuideOkAsync(s.Physician, await GuideAtAsync(c, p, -40, -18), p.Id, "mixup");
                return Listed("not_booked", -20, e);
            }

            case 14: // 同じ日の2つの受付：記録と「出さない」
            {
                var e = await GuideAtAsync(c, p, -60, -20);
                await RemoveGuideOkAsync(s.Physician, await GuideAtAsync(c, p, -60, -25, otherDepartment: true), p.Id, "withdrawn");
                return Listed("not_booked", -20, e);
            }

            case 15: // 同じ日の2つの受付がどちらも記録：目安の日の早い方
                await GuideAtAsync(c, p, -60, -15);
                return Listed("not_booked", -20, await GuideAtAsync(c, p, -60, -20, otherDepartment: true));
            case 16: // 同じ日の目安がすべて「出さない」：前の日の目安に戻らない
                await GuideAtAsync(c, p, -60, -20);
                await RemoveGuideOkAsync(s.Physician, await GuideAtAsync(c, p, -40, -18), p.Id, "withdrawn");
                await RemoveGuideOkAsync(s.Physician, await GuideAtAsync(c, p, -40, -18, otherDepartment: true), p.Id, "withdrawn");
                return none;
            case 17: // 「出さない」にした後に、その受付を取り消した：前の目安
            case 18: // 「取り違え」の後に、その受付を取り消した：前の目安
            {
                var e = await GuideAtAsync(c, p, -60, -20);
                var cancelled = await GuideAtAsync(c, p, -40, -18);
                await RemoveGuideOkAsync(s.Physician, cancelled, p.Id, row == 17 ? "withdrawn" : "mixup");
                await CancelEncounterOkAsync(s, cancelled, p.Id);
                return Listed("not_booked", -20, e);
            }

            case 19: // 同じ日の2つの受付とも「出さない」で、一方の受付を取り消した
            case 20: // 両方の受付を取り消した：前の日の目安
            {
                var e = await GuideAtAsync(c, p, -60, -20);
                var first = await GuideAtAsync(c, p, -40, -18);
                var second = await GuideAtAsync(c, p, -40, -18, otherDepartment: true);
                foreach (var encounter in new[] { first, second }) await RemoveGuideOkAsync(s.Physician, encounter, p.Id, "withdrawn");
                await CancelEncounterOkAsync(s, first, p.Id);
                if (row == 20) await CancelEncounterOkAsync(s, second, p.Id);
                return row == 19 ? none : Listed("not_booked", -20, e);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(row), row, "帰結の表にない行です");
        }
    }

    /// <summary>本体の一覧（印の付いた行）と、抽出（開いた作業の C4 の理由と、詳細の区分）を、期待する答えと1人ずつ比べる。</summary>
    private async Task AssertBothAsync(Zc c, IReadOnlyList<Expected> expected)
    {
        var list = await UnbookedOkAsync(c.S.Clerk);
        Assert.Equal(N, (int)list["condition"]!["overdueAfterDays"]!);
        foreach (var x in expected)
        {
            var row = UnbookedRow(list, x.Patient.Id);
            var overdue = row is not null && (bool)row["overdue"]!;
            Assert.True(overdue == (x.Category is not null), $"{x.Label}：本体の一覧の印が {overdue}（場面の組み立ての誤り）");
            var task = await OpenTaskAsync(c, x.Patient);
            Assert.True(task is not null == overdue, $"{x.Label}：本体の一覧は {(overdue ? "載せる" : "載せない")}が、抽出は{(task is null ? "拾わない" : "拾った")}");
            if (task is null) continue;

            var reason = await GuideReasonAsync(task.Value);
            Assert.True(reason is not null, $"{x.Label}：目安の理由がない");
            var encounter = await EncounterOfGuideAsync(reason!.GuideId);
            var guide = (await TaskDetailAsync(c.S.Clerk, task.Value))["nextVisitGuide"]!;
            Assert.True((x.Category, c.Day(x.Target), -x.Target) == ((string?)row!["category"], ParseD((string)row["targetDate"]!), reason.Elapsed), $"{x.Label}：本体の行が {Summary(row)}");
            Assert.True(((string?)row["category"], (string?)row["targetDate"]) == ((string?)guide["category"], D(reason.Target)), $"{x.Label}：本体は {Summary(row)}、抽出は {(string?)guide["category"]}|{encounter}|{D(reason.Target)}");
            Assert.True((D(reason.Target), (string?)row["baseDate"]) == ((string?)guide["targetDate"], (string?)guide["baseDate"]), $"{x.Label}：詳細の目安が違う");
            Assert.Contains(encounter, x.Encounters);
            if (x.Encounters.Length == 1) Assert.True(encounter == (string?)row["encounterId"], $"{x.Label}：目安の受付が違う");
        }

        Assert.Equal(expected.Count(x => x.Category is not null), (int)list["overdueCount"]!);
    }

    [Fact]
    [Trait("Req", "NB-1")]
    [Trait("Req", "REQ-813")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB1_all_20_rows_of_the_table_give_the_same_patients_guide_date_encounter_and_category_as_the_list_of_the_main_system()
    {
        var c = await ZeroAsync();
        await SetOverdueAsync(c.S, N);
        await UseGuideAsync(c);
        var expected = new List<Expected>();
        for (var row = 1; row <= 20; row++) expected.Add(await SceneAsync(c, row, row));

        // 同じ日の2つの受付に、同じ目安の日：患者・目安の日・区分は同じで、受付はどちらでもよい（5.1）
        var twin = await PatAsync(c, 21);
        expected.Add(new Expected("同じ日・同じ目安の日", twin, "not_booked", -20, await GuideAtAsync(c, twin, -60, -20), await GuideAtAsync(c, twin, -60, -20, otherDepartment: true)));
        // 日数の境目：14日は載り、13日は載らない
        var exact = await PatAsync(c, 22);
        expected.Add(new Expected("ちょうど N 日", exact, "not_booked", -N, await GuideAtAsync(c, exact, -60, -N)));
        var early = await PatAsync(c, 23);
        await GuideAtAsync(c, early, -60, -N + 1);
        expected.Add(new Expected("N−1 日", early, null, 0));

        var run = await ExtractOkAsync(c.S.Clerk);

        await AssertBothAsync(c, expected);
        Assert.Equal((expected.Count(x => x.Category is not null), 0), ((int)run["createdCount"]!, (int)run["unreadableCount"]!));
    }

    // ======================= NB-6 期間（FHIR の口を通して） =======================

    [Fact]
    [Trait("Req", "NB-6")]
    [Trait("Req", "REQ-813")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB6_guides_older_than_400_days_agree_with_the_list_and_only_those_patients_have_their_appointments_read_again()
    {
        var c = await ZeroAsync();
        await SetOverdueAsync(c.S, N);
        await UseGuideAsync(c);
        var plain = await PatAsync(c, 1);
        var noShow = await PatAsync(c, 2);
        var cancelled = await PatAsync(c, 3);
        var recent = await PatAsync(c, 4);
        var oldest = await PatAsync(c, 5);
        var expected = new List<Expected>
        {
            new("500日前", plain, "not_booked", -450, await GuideAtAsync(c, plain, -500, -450)),
            new("500日前・来院せず", noShow, null, 0),
            new("500日前・取り消し", cancelled, "cancelled", -450, await GuideAtAsync(c, cancelled, -500, -450)),
            new("60日前", recent, "not_booked", -20, await GuideAtAsync(c, recent, -60, -20)),
            new("1,200日前", oldest, "not_booked", -500, await GuideAtAsync(c, oldest, -1200, -500)),
        };
        await GuideAtAsync(c, noShow, -500, -450);
        await NoShowOkAsync(c.S, await SeedBookedAsync(c.S, noShow.Id, c.Day(-430)), noShow.Id);
        await CancelApptOkAsync(c.S, await SeedBookedAsync(c.S, cancelled.Id, c.Day(-430)), cancelled.Id);
        Spy.Clear();

        await ExtractOkAsync(c.S.Clerk);

        int AppointmentReads(Pat p) => Spy.Requests.Count(r => r.ResourceType == "Appointment" && IsFor(r, p.Id));
        foreach (var old in new[] { plain, noShow, cancelled, oldest })
            Assert.True(AppointmentReads(old) > AppointmentReads(recent), "基準の日が400日より前の患者の予定を、もう一度読んでいない");
        await AssertBothAsync(c, expected);
    }

    [Fact]
    [Trait("Req", "NB-6")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB6_a_guide_recorded_1201_days_ago_is_not_read_while_the_list_still_shows_it()
    {
        var c = await ZeroAsync();
        await SetOverdueAsync(c.S, N);
        await UseGuideAsync(c);
        var p = await PatAsync(c, 1);
        await GuideAtAsync(c, p, -1201, -500);
        Spy.Clear();

        await ExtractOkAsync(c.S.Clerk);

        Assert.True((bool)UnbookedRow(await UnbookedOkAsync(c.S.Clerk), p.Id)!["overdue"]!); // 本体には期間の限りがない（conditions の「拾えないもの」に出す。NB-11）
        Assert.Null(await OpenTaskAsync(c, p));
        var read = Assert.Single(Spy.Requests, r => IsGuideRead(r) && IsFor(r, p.Id));
        Assert.Equal([$"ge{D(c.Day(-1200))}"], read.Parameters.Where(x => x.Key == "authored").Select(x => x.Value));
    }
}
