using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;

namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// 部品の口（IReceiptSystemAdapter）の振る舞いの台本（契約の試験。docs/specs/billing-link.md 10.3）。実装より先に qa が書いた（実装前なので全件失敗する）。
/// DB も ZERO のアプリも使わず、部品の口の高さで書く。工場（<see cref="CreateAdapter"/>）を抽象にして、模擬の相手の派生の型が全部を通す。
/// 組C（どの相手にも成り立つはずのもの）だけをこの型に置く。#275 は、この型を継ぐ研究用の派生の型を製品・CI の外に置いて第三者の実装に当て、
/// 落ちた台本をそのまま「模擬とのずれ」として一覧にする。M4 の部品も同じ台本を通す（C9 は M4 の部品の受入条件。13節の8）。
/// 台本の期待は「受理になる・ならない」「照会が同じ1件を指す」のように、相手ごとに違ってよい細部（符号、識別子の形）を縛らない。
/// 模擬の相手の細部（符号・識別子の形）は派生の型の側で確かめる。
/// この型に置いていないもの：読めない応答を Unknown(MalformedResponse) にし、例外を外へ漏らさないこと（PR #282 の code の推奨2。(b)）。
/// 模擬の相手は応答を読み解かないので当てはまらない。応答を読む部品（M4 の HTTP の部品、#275 の研究用の部品）の派生の型が、この型に足す。
/// BillingLink の側の読み替え（null・default の戻り値、例外）は Issue246BillingLinkPartMisbehaviourTests が確かめる。
/// 実装の PR（#246）で Status=Pending を外した。
/// </summary>
public abstract class ReceiptSystemAdapterContract
{
    private static int _counter;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected static readonly DateOnly Day = new(2026, 12, 4);

    /// <summary>試験ごとの部品を作る。部品は、試験ごとに新しい医療機関（<see cref="NewTenant"/>）を使う（「1回目」の数と記憶が医療機関ごとなので、並行の試験が互いに影響しない）。</summary>
    protected abstract object CreateAdapter();

    /// <summary>取り消しの合図まで応答しない患者番号。作れない相手（第三者の実装）は null（C9 は「送る前に合図を出した場合」だけを当てる）。</summary>
    protected virtual string? StallingPatientNumber => null;

    /// <summary>合図を出してから戻るまでの猶予の目安。止まる呼び出しの終わりを待たないことを確かめる（止まる相手なら、合図に従わなければ戻らない）。</summary>
    protected virtual TimeSpan CancelGrace => TimeSpan.FromSeconds(5);

    /// <summary>試験ごとに新しい医療機関ID（乱数を使わず、同じ順で同じ値）。</summary>
    protected static Guid NewTenant() => new(Interlocked.Increment(ref _counter), 0x246, 0, [0, 0, 0, 0, 0, 0, 0, 1]);

    /// <summary>試験ごとに新しい患者番号（故障の値と重ならない英数字）。</summary>
    protected static string NewNumber() => $"C{Interlocked.Increment(ref _counter):D8}";

    protected AdapterHandle Adapter() => new(CreateAdapter());

    private static readonly Regex VisitRefShape = new(@"^[0-9A-Za-z_-]{1,40}\z", RegexOptions.CultureInvariant);

    [Fact]
    [Trait("Req", "REQ-503-5")]
    public async Task C1_a_new_patient_number_date_and_department_is_accepted_with_a_visit_reference_of_the_shape()
    {
        var outcome = await Adapter().SubmitAsync(NewTenant(), NewNumber(), Day, "01", Ct);

        Assert.True(outcome.IsAccepted, outcome.ToString());
        Assert.Matches(VisitRefShape, outcome.VisitRef!);
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    public async Task C2_an_inquiry_after_a_send_finds_the_same_visit_reference()
    {
        var adapter = Adapter();
        var (tenant, number) = (NewTenant(), NewNumber());
        var sent = await adapter.SubmitAsync(tenant, number, Day, "01", Ct);

        var found = await adapter.FindAsync(tenant, number, Day, "01", Ct);

        Assert.True(sent.IsAccepted, sent.ToString());
        Assert.True(found.IsFound, found.ToString());
        Assert.Equal(sent.VisitRef, found.VisitRef);
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    public async Task C3_an_inquiry_for_a_key_that_was_never_sent_is_not_found()
    {
        var outcome = await Adapter().FindAsync(NewTenant(), NewNumber(), Day, "01", Ct);

        Assert.Equal("NotFound", outcome.Kind);
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    [Trait("Hazard", "HZ-107")]
    public async Task C4_sending_the_same_key_again_is_not_accepted_and_the_inquiry_afterwards_still_points_at_the_one_visit()
    {
        var adapter = Adapter();
        var (tenant, number) = (NewTenant(), NewNumber());
        var first = await adapter.SubmitAsync(tenant, number, Day, "01", Ct);

        var second = await adapter.SubmitAsync(tenant, number, Day, "01", Ct, attemptNumber: 2);
        var found = await adapter.FindAsync(tenant, number, Day, "01", Ct);

        Assert.True(first.IsAccepted, first.ToString());
        Assert.False(second.IsAccepted, "同じキーの二つ目の送信が受理された（二重に登録される）：" + second);
        Assert.True(found.IsFound, found.ToString());
        Assert.Equal(first.VisitRef, found.VisitRef); // 同じ1件だけ
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    public async Task C5_the_same_patient_and_day_in_another_department_is_accepted_as_another_visit()
    {
        var adapter = Adapter();
        var (tenant, number) = (NewTenant(), NewNumber());

        var internalMedicine = await adapter.SubmitAsync(tenant, number, Day, "01", Ct);
        var diabetes = await adapter.SubmitAsync(tenant, number, Day, "03", Ct);

        Assert.True(internalMedicine.IsAccepted, internalMedicine.ToString());
        Assert.True(diabetes.IsAccepted, diabetes.ToString());
        Assert.NotEqual(internalMedicine.VisitRef, diabetes.VisitRef);
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    public async Task C6_the_same_patient_and_department_on_another_day_is_accepted()
    {
        var adapter = Adapter();
        var (tenant, number) = (NewTenant(), NewNumber());

        var today = await adapter.SubmitAsync(tenant, number, Day, "01", Ct);
        var nextDay = await adapter.SubmitAsync(tenant, number, Day.AddDays(1), "01", Ct);

        Assert.True(today.IsAccepted, today.ToString());
        Assert.True(nextDay.IsAccepted, nextDay.ToString());
    }

    [Fact]
    [Trait("Req", "REQ-503-5")]
    public async Task C9_a_signal_given_before_the_call_returns_a_non_accepted_result_or_cancels_and_nothing_is_sent()
    {
        var adapter = Adapter();
        var (tenant, number) = (NewTenant(), NewNumber());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        try
        {
            var outcome = await adapter.SubmitAsync(tenant, number, Day, "01", cancelled.Token);
            Assert.False(outcome.IsAccepted, "合図の後に相手へ送り、受理された：" + outcome);
        }
        catch (OperationCanceledException)
        {
            // 合図で戻る形も許す
        }

        // 合図の後に相手へ新しく送り始めない：照会しても見つからない
        Assert.Equal("NotFound", (await adapter.FindAsync(tenant, number, Day, "01", Ct)).Kind);

        try
        {
            var inquiry = await adapter.FindAsync(tenant, number, Day, "01", cancelled.Token);
            Assert.False(inquiry.IsFound);
        }
        catch (OperationCanceledException)
        {
        }
    }

    [Fact]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task C9_a_signal_given_while_the_other_side_is_not_answering_ends_the_call_soon_and_nothing_is_sent_afterwards()
    {
        var stalling = StallingPatientNumber;
        if (stalling is null) return; // 止まる相手を作れない第三者の実装は、送る前に合図を出した場合（上の台本）だけを当てる（10.3 の C9）

        var adapter = Adapter();
        var tenant = NewTenant();
        using var signal = new CancellationTokenSource();
        var call = adapter.SubmitAsync(tenant, stalling, Day, "01", signal.Token);
        await Task.Delay(300, Ct); // 相手で止まるまでの間（止まる値は、合図まで応答しない。待ちの長さが条件の台本）
        Assert.False(call.IsCompleted, "止まる呼び出しが、合図の前に終わった");

        await signal.CancelAsync();
        var finished = await Task.WhenAny(call, Task.Delay(CancelGrace, Ct));

        Assert.Same(call, finished); // 合図に従い、止まる呼び出しの終わりを待たずに戻る
        try
        {
            var outcome = await call;
            Assert.False(outcome.IsAccepted, outcome.ToString());
        }
        catch (OperationCanceledException)
        {
        }
    }

}

/// <summary>組C を、模擬の相手（MockReceiptSystem）に当てる（B-24）。止まる値は 99010（取り消しの合図まで応答しない。10.2）。</summary>
public sealed class MockReceiptSystemContractTests : ReceiptSystemAdapterContract
{
    protected override object CreateAdapter() => MockFactory.CreateKnowingTestCodes();

    protected override string? StallingPatientNumber => "99010";
}

internal static class MockFactory
{
    /// <summary>模擬の相手を、DI の部品（TimeProvider・ログ）を渡して作る。構築子の形は設計メモにない（引数なしでも、DI の部品を受けてもよい）。</summary>
    public static object Create()
    {
        var type = BillingReflection.Find("MockReceiptSystem");
        var services = new ServiceCollection().AddLogging().AddSingleton(TimeProvider.System).BuildServiceProvider();
        return ActivatorUtilities.CreateInstance(services, type);
    }

    /// <summary>試験の医師コード（D0001。<see cref="AdapterHandle.MakeSubmission"/> の値）と診療科（01・03）を、どの医療機関でも知る模擬の相手（#428 の後、組C・組F の台本のため）。</summary>
    public static object CreateKnowingTestCodes()
    {
        var mock = (Zero.ReceiptSystem.Mock.MockReceiptSystem)Create();
        string[] departments = ["01", "03"];
        new Zero.ReceiptSystem.Mock.MockReceiptSystemControl(mock).KnowForEveryTenant(
            [Zero.Modules.BillingLink.ReceiptPhysicianCode.TryParse("D0001", out var physician) ? physician : default],
            departments.Select(c => Zero.Modules.BillingLink.ReceiptDepartmentCode.TryParse(c, out var d) ? d : default));
        return mock;
    }
}
