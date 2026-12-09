using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #432（BL-6）の受入試験：照合の結果の分け方・印・開く先・失敗したとき（受入条件2〜4・6、REQ-504 の1・2。HZ-107）。
/// 並び：4つに分ける → 持ち主の兆し → encounter_already_linked の印 → 行から開く → 照合できなかった → 書かない・別の日と別の医療機関。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue432ReconciliationTests : Issue432Base
{
    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_a_run_for_a_date_sorts_visits_into_match_mismatch_zero_only_and_receipt_only()
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var match = await SentAsync(s, 1);
        var different = await SentAsync(s, 2);
        Means().FixReceiptSide(s.Tenant.Id, different.R.Number, today, "01", new TimeOnly(9, 30, 0), "D0002"); // レセコンの側で医師が直された
        var unsent = await UnsentUnknownAsync(s, 3);
        var receiptOnly = ReceiptSide(s.Tenant.Id, NewNumber(), today, "ﾃｽﾄ", new DateOnly(1980, 1, 1));

        var run = await RunOkAsync(s.Clerk, today);

        Assert.Equal("completed", (string?)run["outcome"]);
        Assert.Equal("match", KindOf(ItemOfEncounter(run, match.EncounterId)!));
        Assert.Equal("mismatch", KindOf(ItemOfEncounter(run, different.EncounterId)!));
        Assert.Equal("zero_only", KindOf(ItemOfEncounter(run, unsent.EncounterId)!));
        var only = ItemOfVisit(run, receiptOnly);
        Assert.NotNull(only);
        Assert.Equal("receipt_only", KindOf(only!));
        Assert.Null((string?)only!["encounterId"]);
        Assert.Equal(4, ItemsOf(run).Count);
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_a_visit_cancelled_at_the_receipt_system_after_linking_is_neither_a_match_nor_receipt_only()
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1);
        Means().CancelReceiptSide(s.Tenant.Id, await VisitRefOfAsync(r));

        var item = ItemOfEncounter(await RunOkAsync(s.Clerk, r.R.Today), r.EncounterId);

        Assert.NotNull(item);
        Assert.Contains(KindOf(item!), NotMatchOrReceiptOnly);
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_with_nothing_to_compare_the_run_is_completed_and_empty()
    {
        var s = await SetUpReceptionAsync();

        var run = await RunOkAsync(s.Clerk, await DbTodayAsync());

        Assert.Equal("completed", (string?)run["outcome"]);
        Assert.Empty(ItemsOf(run));
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_a_run_lists_only_the_given_date()
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1);
        var tomorrow = r.R.Today.AddDays(1);

        var other = await RunOkAsync(s.Clerk, tomorrow);

        Assert.Null(ItemOfEncounter(other, r.EncounterId));
        Assert.Empty(ItemsOf(other));
        Assert.NotNull(ItemOfEncounter(await RunOkAsync(s.Clerk, r.R.Today), r.EncounterId));
    }

    // ======================= 持ち主が2つになった兆し =======================

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_a_receipt_only_visit_in_a_zero_owner_clinic_carries_the_owner_split_sign()
    {
        var s = await SetUpReceptionAsync(); // 持ち主の既定は zero
        var today = await DbTodayAsync();
        var number = NewNumber();
        var p = await PatientAsync(s, 1, number);
        var visit = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate); // ORCA の受付画面で受け付けた

        var item = ItemOfVisit(await RunOkAsync(s.Clerk, today), visit);

        Assert.Equal("receipt_only", KindOf(item!));
        Assert.True(Flag(item, "ownerSplitSign"), $"持ち主が zero でレセコンにだけある受付に兆しの印がない：{item!.ToJsonString()}");
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_in_a_receipt_system_owner_clinic_a_receipt_only_visit_has_no_owner_split_sign()
    {
        var s = await SetUpReceptionAsync();
        await SetOwnerAsync(s, ReceiptSystemOwner);
        var today = await DbTodayAsync();
        var visit = ReceiptSide(s.Tenant.Id, NewNumber(), today, "ﾃｽﾄ", new DateOnly(1980, 1, 1));

        var item = ItemOfVisit(await RunOkAsync(s.Clerk, today), visit);

        Assert.Equal("receipt_only", KindOf(item!));
        Assert.False(Flag(item, "ownerSplitSign"), "持ち主がレセコンなら、レセコンの受付があるのは普通（兆しにしない）");
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_a_matched_visit_never_carries_the_owner_split_sign()
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1);

        var item = ItemOfEncounter(await RunOkAsync(s.Clerk, r.R.Today), r.EncounterId);

        Assert.False(Flag(item, "ownerSplitSign"));
        Assert.False(Flag(item, "encounterAlreadyLinkedUnknown"));
    }

    // ======================= encounter_already_linked の「不明」の印（受入条件3。6.2） =======================

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC3_an_encounter_already_linked_unknown_is_marked_and_the_visit_it_made_at_the_receipt_system_is_receipt_only()
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();
        var r = await Ready431Async(setup: s, person: 1, link: false);
        var otherRef = $"QA{Guid.NewGuid().ToString("N")[..10]}";
        // 確かめの後・受理を書く前に、その受付に結び付けが重なった組（6.2）。相手には受付ができる
        Next("SubmitVisitAsync", (m, a, inner) =>
        {
            InsertVisitLinkAsOwnerAsync(s, r.EncounterId, r.PatientId, r.R.Number, today, otherRef).GetAwaiter().GetResult();
            return ForwardPlain(m, a, inner);
        });
        var state = await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK);
        Assert.Equal("unknown", Status(state));
        Assert.Equal("encounter_already_linked", (await LedgerAsync(SubmissionIdOf(state)))[^1].Cause);

        var run = await RunOkAsync(s.Clerk, today);

        var item = ItemOfEncounter(run, r.EncounterId);
        Assert.NotNull(item);
        Assert.True(Flag(item, "encounterAlreadyLinkedUnknown"), $"原因 encounter_already_linked の不明の受付に印がない：{item!.ToJsonString()}");
        // 相手にできた受付は、ZERO のどの受付にも結び付いていない（レセコンにだけある）。取り消すよう促す側の行
        var orphan = ItemsOf(run).FirstOrDefault(i => KindOf(i!) == "receipt_only");
        Assert.NotNull(orphan);
        Assert.True(Flag(orphan, "ownerSplitSign"));
        AssertNoWordInLogs(otherRef);
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC3_an_ordinary_unknown_is_not_marked_as_encounter_already_linked()
    {
        var s = await SetUpReceptionAsync();
        var r = await UnsentUnknownAsync(s, 1);

        var item = ItemOfEncounter(await RunOkAsync(s.Clerk, r.R.Today), r.EncounterId);

        Assert.False(Flag(item, "encounterAlreadyLinkedUnknown"), "原因が違う不明に印を付けると、取り消さなくてよい受付の取消を促す");
    }

    // ======================= 食い違いの行から開く（REQ-504 の2） =======================

    [Fact]
    [Trait("Req", "REQ-504-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC4_a_mismatch_row_names_the_encounter_and_submission_and_the_ledger_opens_from_it()
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1);
        Means().FixReceiptSide(s.Tenant.Id, r.R.Number, r.R.Today, "01", new TimeOnly(9, 30, 0), "D0002");

        var item = ItemOfEncounter(await RunOkAsync(s.Clerk, r.R.Today), r.EncounterId);

        Assert.Equal("mismatch", KindOf(item!));
        var ledger = await GetBillingOkAsync(s.Clerk, (string)item!["encounterId"]!);
        Assert.Contains((string)item["submissionId"]!, ledger.ToJsonString(), StringComparison.Ordinal);
    }

    // ======================= 相手が止まっているとき =======================

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC5_when_the_receipt_system_cannot_list_the_run_says_could_not_reconcile_and_shows_no_match_or_no_difference()
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1);
        FailVisitList(s.Tenant.Id, r.R.Today);

        var run = await RunOkAsync(s.Clerk, r.R.Today);

        Assert.Equal("could_not_reconcile", (string?)run["outcome"]);
        Assert.DoesNotContain(ItemsOf(run), i => KindOf(i!) == "match"); // 「一致」を作らない（食い違いなしと取り違えない）
        Assert.Empty(ItemsOf(run));
    }

    [Fact]
    [Trait("Req", "REQ-504-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC5_a_run_that_could_not_reconcile_is_kept_with_that_outcome_and_the_next_run_works()
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1);
        FailVisitList(s.Tenant.Id, r.R.Today);
        var runs = await RunsAsync(s.Tenant);
        var items = await ItemRowsAsync(s.Tenant);

        var failed = await RunOkAsync(s.Clerk, r.R.Today);

        Assert.Equal(runs + 1, await RunsAsync(s.Tenant));
        Assert.Equal(items, await ItemRowsAsync(s.Tenant)); // 一覧を読めなかった照合に、行は付けない
        Assert.Contains("could_not_reconcile", (string?)await ScalarAdminAsync("SELECT string_agg(t::text, ' ') FROM billing_link.reconciliation_run t WHERE tenant_id = @t", ("t", s.Tenant.Id)), StringComparison.Ordinal);
        FailVisitList(s.Tenant.Id, r.R.Today, restore: true);
        var again = await RunOkAsync(s.Clerk, r.R.Today);
        Assert.Equal("completed", (string?)again["outcome"]);
        Assert.Equal("match", KindOf(ItemOfEncounter(again, r.EncounterId)!));
        Assert.NotEqual((string?)failed["runId"], (string?)again["runId"]);
    }

    private static object ForwardPlain(System.Reflection.MethodInfo method, object?[] args, object? inner)
    {
        try
        {
            return method.Invoke(inner, args)!;
        }
        catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}
