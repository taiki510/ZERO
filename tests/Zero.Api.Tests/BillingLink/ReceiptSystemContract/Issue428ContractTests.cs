namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// 組C に足す台本（#428、BL-2、M3B-10。docs/specs/billing-link-m3.md 5節・7.1、billing-link.md 10.3）。実装より先に qa が書いた（実装前なので全件失敗する。Status=Pending）。
/// C10：鍵が同じで受付時刻の違う2つの受付の照会。C11：医師コードのない送信・知らない医師コード・知らない診療科の送信は受理にならない。
/// C12：一覧（ListVisitsAsync）は、問い合わせた医療機関の受付だけを返す（5節。PR #435 のセキュリティの推奨1）。
/// 既存の <see cref="ReceiptSystemAdapterContract"/> と同じく、相手ごとに違ってよい細部（符号、識別子の形）は縛らない。
/// 実装の PR で、この型の台本を <see cref="ReceiptSystemAdapterContract"/> に移してもよい（そのときは <see cref="PrepareTenant"/> も移し、既存の C1〜C9 の前にも呼ぶ。
/// 模擬が知らない医師・診療科を拒むようになると、既存の台本は医療機関ごとに知る符号を入れないと通らない）。
/// </summary>
[Trait("Status", "Pending")]
public abstract class ReceiptSystemAdapterContractM3
{
    private static int _counter;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected static readonly DateOnly Day = new(2026, 12, 8);

    protected static readonly TimeOnly Morning = new(9, 15, 0);

    protected static readonly TimeOnly Noon = new(11, 40, 0);

    /// <summary>試験ごとの部品を作る。</summary>
    protected abstract object CreateAdapter();

    /// <summary>その医療機関で相手が知る医師コード・診療科コードを入れる（模擬は試験の工場の手段。第三者の実装は、相手に登録済みの符号を使うなら何もしない）。</summary>
    protected abstract void PrepareTenant(object adapter, Guid tenant);

    /// <summary>相手が知る医師コード。</summary>
    protected virtual string KnownPhysician => "D0001";

    /// <summary>相手が知る、もう1人の医師コード。</summary>
    protected virtual string OtherKnownPhysician => "D0002";

    /// <summary>相手が知る診療科コード。</summary>
    protected virtual string KnownDepartment => "01";

    /// <summary>相手が知らない医師コード（形は正しい）。</summary>
    protected virtual string UnknownPhysician => "D9999";

    /// <summary>相手が知らない診療科コード（形は正しい）。</summary>
    protected virtual string UnknownDepartment => "99";

    /// <summary>同じ鍵に受付時刻の違う2つの受付を作り、相手の識別子を返す。作れない相手（第三者の実装で手段がない）は null（C10 を当てない）。</summary>
    protected abstract (string First, string Second)? TryAddTwoVisitsOnSameKey(object adapter, Guid tenant, string patient, DateOnly serviceDate, string department, TimeOnly first, TimeOnly second, string physician);

    /// <summary>試験ごとに新しい医療機関ID（乱数を使わず、同じ順で同じ値）。</summary>
    protected static Guid NewTenant() => new(Interlocked.Increment(ref _counter), 0x428, 0, [0, 0, 0, 0, 0, 0, 0, 3]);

    /// <summary>試験ごとに新しい患者番号（故障の値と重ならない英数字）。</summary>
    protected static string NewNumber() => $"K{Interlocked.Increment(ref _counter):D8}";

    private (object Adapter, Guid Tenant) Ready()
    {
        var adapter = CreateAdapter();
        var tenant = NewTenant();
        PrepareTenant(adapter, tenant);
        return (adapter, tenant);
    }

    // ---------- C10：鍵が同じで受付時刻の違う2つの受付の照会（M3B-06 の土台。HZ-107） ----------

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task C10_with_two_visits_on_the_same_key_the_inquiry_by_visit_time_points_at_the_visit_of_that_time()
    {
        var (adapter, tenant) = Ready();
        var number = NewNumber();
        var made = TryAddTwoVisitsOnSameKey(adapter, tenant, number, Day, KnownDepartment, Morning, Noon, KnownPhysician);
        if (made is null) return; // 2つの受付を作れない相手には当てない
        var (first, second) = made.Value;
        Assert.NotEqual(first, second);

        var morning = await M3Port.FindAsync(adapter, M3Port.MakeQuery(tenant, number, Day, KnownDepartment, Morning), Ct);
        var noon = await M3Port.FindAsync(adapter, M3Port.MakeQuery(tenant, number, Day, KnownDepartment, Noon), Ct);

        Assert.True(morning.IsFound, morning.ToString());
        Assert.True(noon.IsFound, noon.ToString());
        Assert.Equal(first, morning.VisitRef);
        Assert.Equal(second, noon.VisitRef);
        Assert.Equal(Morning, morning.Facts?.VisitTime);
        Assert.Equal(Noon, noon.Facts?.VisitTime);
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task C10_with_two_visits_on_the_same_key_the_inquiry_by_a_known_reference_points_at_that_visit_even_with_another_time()
    {
        var (adapter, tenant) = Ready();
        var number = NewNumber();
        var made = TryAddTwoVisitsOnSameKey(adapter, tenant, number, Day, KnownDepartment, Morning, Noon, KnownPhysician);
        if (made is null) return;
        var (_, second) = made.Value;

        var found = await M3Port.FindAsync(adapter, M3Port.MakeQuery(tenant, number, Day, KnownDepartment, Morning, knownRef: second), Ct);

        Assert.True(found.IsFound, found.ToString());
        Assert.Equal(second, found.VisitRef); // KnownRef があればそれで探す（5節）
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task C10_with_two_visits_on_the_same_key_an_inquiry_whose_time_matches_neither_is_not_found_as_one_of_them()
    {
        var (adapter, tenant) = Ready();
        var number = NewNumber();
        var made = TryAddTwoVisitsOnSameKey(adapter, tenant, number, Day, KnownDepartment, Morning, Noon, KnownPhysician);
        if (made is null) return;

        var found = await M3Port.FindAsync(adapter, M3Port.MakeQuery(tenant, number, Day, KnownDepartment, new TimeOnly(15, 5, 0)), Ct);

        // どれかを選んで Found にしない（どの受付が ZERO の送信のものか言い切れない。5節）
        Assert.False(found.IsFound, "受付時刻で絞れないのに、2つのうちのどちらかを Found で返した：" + found);
    }

    // ---------- C11：医師コードのない送信・知らない医師コード・知らない診療科（ORCA のエラー03・14・13） ----------

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task C11_a_send_without_a_physician_code_is_not_accepted_and_leaves_nothing_on_the_other_side()
    {
        var (adapter, tenant) = Ready();
        var number = NewNumber();

        Outcome outcome;
        try
        {
            outcome = await M3Port.SubmitAsync(adapter, M3Port.MakeSubmission(tenant, number, Day, KnownDepartment, Morning, physicianCode: null), Ct);
        }
        catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
        {
            Assert.Fail("医師コードのない送信で、決まった結果でなく例外を投げた（受理にならない結果で返す。#428）：" + ex.GetType().Name);
            return;
        }

        Assert.False(outcome.IsAccepted, "医師コードのない送信が受理された：" + outcome);
        Assert.False((await M3Port.FindAsync(adapter, M3Port.MakeQuery(tenant, number, Day, KnownDepartment, Morning), Ct)).IsFound);
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task C11_a_send_with_a_physician_code_the_other_side_does_not_know_is_not_accepted()
    {
        var (adapter, tenant) = Ready();
        var number = NewNumber();

        var outcome = await M3Port.SubmitAsync(adapter, M3Port.MakeSubmission(tenant, number, Day, KnownDepartment, Morning, UnknownPhysician), Ct);

        Assert.False(outcome.IsAccepted, "知らない医師コードの送信が受理された：" + outcome);
        Assert.False((await M3Port.FindAsync(adapter, M3Port.MakeQuery(tenant, number, Day, KnownDepartment, Morning), Ct)).IsFound);
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task C11_a_send_with_a_department_the_other_side_does_not_know_is_not_accepted()
    {
        var (adapter, tenant) = Ready();
        var number = NewNumber();

        var outcome = await M3Port.SubmitAsync(adapter, M3Port.MakeSubmission(tenant, number, Day, UnknownDepartment, Morning, KnownPhysician), Ct);

        Assert.False(outcome.IsAccepted, "知らない診療科の送信が受理された：" + outcome);
        Assert.False((await M3Port.FindAsync(adapter, M3Port.MakeQuery(tenant, number, Day, UnknownDepartment, Morning), Ct)).IsFound);
    }

    [Fact]
    [Trait("Req", "REQ-501-5")]
    public async Task C11_a_send_with_a_known_physician_and_department_is_accepted_and_the_inquiry_returns_what_was_sent()
    {
        var (adapter, tenant) = Ready();
        var number = NewNumber();

        var sent = await M3Port.SubmitAsync(adapter, M3Port.MakeSubmission(tenant, number, Day, KnownDepartment, Morning, OtherKnownPhysician), Ct);
        var found = await M3Port.FindAsync(adapter, M3Port.MakeQuery(tenant, number, Day, KnownDepartment, Morning), Ct);

        Assert.True(sent.IsAccepted, sent.ToString()); // 拒む守りが、知っている符号の送信まで止めていない
        Assert.True(found.IsFound, found.ToString());
        Assert.Equal(sent.VisitRef, found.VisitRef);
        Assert.Equal(new FactsView(OtherKnownPhysician, KnownDepartment, Morning), found.Facts); // Found に医師・診療科・受付時刻（5節）
    }

    // ---------- C12：一覧は医療機関ごとに分ける（5節。HZ-108・REQ-703） ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-108")]
    public async Task C12_the_list_returns_only_the_visits_of_the_clinic_asked_and_never_those_of_another_clinic()
    {
        var adapter = CreateAdapter();
        var (a, b) = (NewTenant(), NewTenant());
        PrepareTenant(adapter, a);
        PrepareTenant(adapter, b);
        var (numberA, numberB) = (NewNumber(), NewNumber());

        var sentA = await M3Port.SubmitAsync(adapter, M3Port.MakeSubmission(a, numberA, Day, KnownDepartment, Morning, KnownPhysician), Ct);
        var sentB = await M3Port.SubmitAsync(adapter, M3Port.MakeSubmission(b, numberB, Day, KnownDepartment, Noon, KnownPhysician), Ct);
        Assert.True(sentA.IsAccepted && sentB.IsAccepted, $"{sentA} / {sentB}");

        var listA = await M3Port.ListAsync(adapter, a, Day, Ct);
        var listB = await M3Port.ListAsync(adapter, b, Day, Ct);

        Assert.True(listA.IsListed, listA.Kind);
        Assert.True(listB.IsListed, listB.Kind);
        var itemA = Assert.Single(listA.Items);
        var itemB = Assert.Single(listB.Items);
        Assert.Equal((sentA.VisitRef, numberA), (itemA.Ref, itemA.Patient));
        Assert.Equal((sentB.VisitRef, numberB), (itemB.Ref, itemB.Patient));
        Assert.DoesNotContain(listA.Items, i => i.Patient == numberB);
        Assert.DoesNotContain(listB.Items, i => i.Patient == numberA);
        Assert.Equal(new FactsView(KnownPhysician, KnownDepartment, Morning), itemA.Facts);
        Assert.Equal(Day, itemA.ServiceDate);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-108")]
    public async Task C12_an_inquiry_in_one_clinic_with_a_known_reference_that_exists_only_in_another_clinic_is_not_found()
    {
        // 照会の KnownRef は、問い合わせた医療機関の受付の中だけで探す（PR #457 の臨床安全の必須2）。
        // 医療機関 A にだけ受付があり、B には何もない。B の照会は、医療機関のほかは A の受付と同じ鍵・受付時刻・識別子にする。
        var adapter = CreateAdapter();
        var (a, b) = (NewTenant(), NewTenant());
        PrepareTenant(adapter, a);
        PrepareTenant(adapter, b);
        var number = NewNumber(); // 患者番号は医療機関ごとの値なので、同じ文字が別の医療機関の別の患者を指しうる
        var sentA = await M3Port.SubmitAsync(adapter, M3Port.MakeSubmission(a, number, Day, KnownDepartment, Morning, KnownPhysician), Ct);
        Assert.True(sentA.IsAccepted, sentA.ToString());

        var inB = await M3Port.FindAsync(adapter, M3Port.MakeQuery(b, number, Day, KnownDepartment, Morning, knownRef: sentA.VisitRef), Ct);

        Assert.False(inB.IsFound, "別の医療機関にだけある受付の識別子で照会して Found になった（医療機関を越えて探した）：" + inB);
        Assert.True((await M3Port.FindAsync(adapter, M3Port.MakeQuery(a, number, Day, KnownDepartment, Morning, knownRef: sentA.VisitRef), Ct)).IsFound); // A からは見つかる
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-108")]
    public async Task C12_an_inquiry_with_a_known_reference_returns_the_visit_of_the_clinic_asked_even_when_another_clinic_has_the_same_reference_text()
    {
        // 識別子の文字は医療機関をまたいで同じになりうる（模擬は医療機関・診療日ごとの通し番号）。同じ患者番号・鍵で、医師と受付時刻だけを
        // 医療機関ごとに変えて送り、B の KnownRef の照会が B の受付（B の医師・受付時刻）を返すことを見る。
        var adapter = CreateAdapter();
        var (a, b) = (NewTenant(), NewTenant());
        PrepareTenant(adapter, a);
        PrepareTenant(adapter, b);
        var number = NewNumber();
        var sentA = await M3Port.SubmitAsync(adapter, M3Port.MakeSubmission(a, number, Day, KnownDepartment, Morning, KnownPhysician), Ct);
        var sentB = await M3Port.SubmitAsync(adapter, M3Port.MakeSubmission(b, number, Day, KnownDepartment, Noon, OtherKnownPhysician), Ct);
        Assert.True(sentA.IsAccepted && sentB.IsAccepted, $"{sentA} / {sentB}");

        var inB = await M3Port.FindAsync(adapter, M3Port.MakeQuery(b, number, Day, KnownDepartment, Noon, knownRef: sentB.VisitRef), Ct);
        var inA = await M3Port.FindAsync(adapter, M3Port.MakeQuery(a, number, Day, KnownDepartment, Morning, knownRef: sentA.VisitRef), Ct);

        Assert.True(inB.IsFound, inB.ToString());
        Assert.Equal(sentB.VisitRef, inB.VisitRef);
        Assert.Equal(new FactsView(OtherKnownPhysician, KnownDepartment, Noon), inB.Facts); // A の受付（A の医師・朝の時刻）ではない
        Assert.True(inA.IsFound, inA.ToString());
        Assert.Equal(new FactsView(KnownPhysician, KnownDepartment, Morning), inA.Facts);
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    public async Task C12_the_list_of_another_day_does_not_include_the_visits_of_this_day()
    {
        var (adapter, tenant) = Ready();
        var sent = await M3Port.SubmitAsync(adapter, M3Port.MakeSubmission(tenant, NewNumber(), Day, KnownDepartment, Morning, KnownPhysician), Ct);
        Assert.True(sent.IsAccepted, sent.ToString());

        var nextDay = await M3Port.ListAsync(adapter, tenant, Day.AddDays(1), Ct);

        Assert.True(nextDay.IsListed, nextDay.Kind);
        Assert.Empty(nextDay.Items);
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    public async Task C9_a_signal_given_before_the_list_call_cancels_or_returns_a_result_that_is_not_listed()
    {
        var (adapter, tenant) = Ready();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        try
        {
            var outcome = await M3Port.ListAsync(adapter, tenant, Day, cancelled.Token);
            Assert.False(outcome.IsListed, "合図の後に一覧を読み、Listed を返した");
        }
        catch (OperationCanceledException)
        {
        }
    }
}

/// <summary>#428 の組C の追加を、模擬の相手に当てる（M3B-10）。知る符号と2つの受付は、模擬の相手の試験用の手段（<see cref="MockTestMeans"/>）で入れる。</summary>
[Trait("Status", "Pending")]
public sealed class MockReceiptSystemContractM3Tests : ReceiptSystemAdapterContractM3
{
    protected override object CreateAdapter() => MockFactory.Create();

    protected override void PrepareTenant(object adapter, Guid tenant) =>
        new MockTestMeans(adapter).Know(tenant, [KnownPhysician, OtherKnownPhysician], [KnownDepartment, "03"]);

    protected override (string First, string Second)? TryAddTwoVisitsOnSameKey(object adapter, Guid tenant, string patient, DateOnly serviceDate, string department, TimeOnly first, TimeOnly second, string physician) =>
        new MockTestMeans(adapter).AddTwoVisitsOnSameKey(tenant, patient, serviceDate, department, first, second, physician);
}
