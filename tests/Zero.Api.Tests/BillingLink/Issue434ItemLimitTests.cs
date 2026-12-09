using System.Collections.Concurrent;
using System.Reflection;

using Microsoft.AspNetCore.Hosting;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #434（BL-8）の受入試験：件数の上限で送信が抜けない（BL8-17。設計メモ billing-automation.md 5節の4・8.1。HZ-107）。
/// 構成 <c>BillingLink:Automation:MaxItemsPerTenant</c> を 2 にする（推測 (4)：整数）。
/// 上限は「手順の中心を呼んだ件数」だけを数え、見つける読みには掛けない。候補は順に回す。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue434ItemLimitTests : Issue434Base
{
    private const int Limit = 2;

    /// <summary>部品の口に渡った患者番号（口の名前ごと。呼ばれた順）。</summary>
    private readonly ConcurrentQueue<(string Method, IReadOnlyList<string> Values)> _seen = new();

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("BillingLink:Automation:MaxItemsPerTenant", Limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    protected override Func<MethodInfo, object?[], object?, object?>? AdapterBehavior => (method, args, inner) =>
    {
        if (args.Length > 0 && args[0] is { } first) _seen.Enqueue((method.Name, BillingReflection.FlatValues(first)));
        return base.AdapterBehavior!(method, args, inner);
    };

    private int CallsWith(string method, string number) => _seen.Count(x => x.Method == method && x.Values.Contains(number));

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_17_1_encounters_waiting_for_a_link_do_not_hide_an_encounter_finalized_later()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        for (var i = 1; i <= Limit + 1; i++) await FinalizedAsync(s, i); // 結び付けを待つ「診察終了」の受付が上限より多く残る
        await RoundAsync(s);
        Assert.Equal(Limit + 1, await JobsAsync(s.Tenant));

        var later = await FinalizedAsync(s, Limit + 2);
        await RoundAsync(s);
        Assert.NotNull(await JobAsync(later.EncounterId));

        await LinkLaterAsync(later, Limit + 2);
        await RoundAsync(s);
        await RoundAsync(s);

        Assert.Equal("submitted", (await JobOutcomeAsync(later.EncounterId))?.Outcome);
        Assert.Equal("medical_data", Assert.Single(await SubmissionsOfAsync(later.EncounterId)).Kind);
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_17_2_more_finalized_encounters_than_the_limit_are_all_sent_within_a_few_rounds()
    {
        var s = await SetUpReceptionAsync();
        await UseOnFinalizeAsync(s);
        var all = new List<Ready431>();
        for (var i = 1; i <= Limit + 1; i++) all.Add(await FinalizedAsync(s, i));

        for (var round = 0; round < 6; round++) await RoundAsync(s);

        foreach (var r in all)
        {
            Assert.Equal("submitted", (await JobOutcomeAsync(r.EncounterId))?.Outcome);
            Assert.Equal(1, await SubmissionCountAsync(r.EncounterId, "visit_registration"));
            Assert.Equal(1, await SubmissionCountAsync(r.EncounterId, "medical_data"));
        }
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_17_2_one_round_calls_the_procedure_for_at_most_the_limit()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var all = new List<Ready431>();
        for (var i = 1; i <= Limit + 2; i++)
        {
            var r = await FinalizedAsync(s, i);
            await LinkLaterAsync(r, i);
            all.Add(r);
        }

        await RoundAsync(s);

        Assert.Equal(Limit + 2, await JobsAsync(s.Tenant)); // 見つける段は上限で数えない
        Assert.Equal(Limit, CallsOf("SubmitMedicalDataAsync"));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_17_3_jobs_that_keep_getting_503_take_turns_so_every_job_is_tried_within_two_rounds()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var all = new List<Ready431>();
        for (var i = 1; i <= Limit + 1; i++)
        {
            var r = await FinalizedAsync(s, i);
            await LinkLaterAsync(r, i);
            Md().FailList(s.Tenant.Id, r.R.Number, r.R.Today, "01"); // 送る前の確かめで相手の中途データが読めない（503。仕事は終わらない）
            all.Add(r);
        }

        await RoundAsync(s);
        await RoundAsync(s);

        foreach (var r in all)
        {
            Assert.True(CallsWith("FindMedicalDataAsync", r.R.Number) >= 1, $"2回の一回りのうちに一度も手順の中心を呼ばれない仕事がある（順に回していない）");
            Assert.Null(await JobOutcomeAsync(r.EncounterId));
        }

        Assert.Equal(0, await SubmissionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-501-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task BL8_17_4_an_encounter_whose_finalize_change_is_older_than_one_already_found_still_gets_a_job()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        await UseOnFinalizeAsync(s);
        var first = await FinalizedAsync(s, 1);
        var second = await FinalizedAsync(s, 2);
        await RoundAsync(s);
        var late = await FinalizedAsync(s, 3);
        // 確定のトランザクションが遅れてコミットした形：変化の時刻が、すでに仕事のある受付より前
        Assert.Equal(1, await ExecAdminAsync("""
            UPDATE reception.encounter_status_change SET changed_at = (
              SELECT min(changed_at) - interval '1 millisecond' FROM reception.encounter_status_change WHERE encounter_id = @first AND cause = 'record_finalized')
            WHERE encounter_id = @late AND cause = 'record_finalized'
            """, ("first", Guid.Parse(first.EncounterId)), ("late", Guid.Parse(late.EncounterId))));

        await RoundAsync(s);

        Assert.NotNull(await JobAsync(late.EncounterId));
        Assert.Equal(3, await JobsAsync(s.Tenant));
        _ = second;
    }
}
