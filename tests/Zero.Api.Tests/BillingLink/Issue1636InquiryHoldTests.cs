using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1636 の A：時間切れの「不明」の直後の照会を、待ち時間（60秒）が過ぎるまで止める（orca-adapter.md 5節。OR-09）。
/// 「60秒が過ぎた」は、DB の started_at を前にずらして作る（壁の時計を待たない）。推測した点は <see cref="Issue1636Base"/> の注。
/// </summary>
public sealed class Issue1636InquiryHoldTests : Issue1636Base
{
    private const int Hold60 = 60;

    protected override string InquiryHold => "00:01:00";

    private sealed record Lost(Ready431 R, string Kind, string SubmissionId)
    {
        public Task<HttpResponseMessage> InquireAsync(Guid? key = null, Browser? browser = null) =>
            BillingLinkTestBase.InquireAsync(browser ?? R.S.Clerk, SubmissionId, R.PatientId, R.EncounterId, key);
    }

    /// <summary>送信（来院・中途データ・削除・取消）が相手で済んだうえで「不明」になった受付。</summary>
    private async Task<Lost> LostAsync(Setup s, string kind, string cause, int person = 1)
    {
        var r = kind == "cancellation" ? await CancellableAsync(s, person) : await Ready431Async(setup: s, person: person, link: kind != "visit");
        void Lose(string method)
        {
            if (cause == "AdapterFault") Next(method, (_, _, _) => throw new InvalidOperationException("架空の部品の故障"));
            else ForwardThenRespond(method, "Unknown", cause, null);
        }

        switch (kind)
        {
            case "visit":
                Lose("SubmitVisitAsync");
                return new Lost(r, kind, SubmissionIdOf(await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK)));
            case "md":
                Lose("SubmitMedicalDataAsync");
                return new Lost(r, kind, SubmissionIdOf(await SendMdOkAsync(r.R)));
            case "deletion":
                var md = await SendMdIdAsync(r);
                Lose("DeleteMedicalDataAsync");
                await AssertStatusAsync(await DeleteMdAsync(r, md), HttpStatusCode.OK);
                return new Lost(r, kind, (await DeletionOfAsync(md))!);
            case "cancellation":
                Lose("CancelVisitAsync");
                await AssertStatusAsync(await CancelReceiptVisitAsync(r), HttpStatusCode.OK);
                return new Lost(r, kind, (await CancellationOfAsync(r.EncounterId))!);
            default: throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    /// <summary>状態の応答の、その送信の needsInquiry を返している場所。</summary>
    private static async Task<JsonNode> StateNodeAsync(Lost lost)
    {
        var body = await GetBillingOkAsync(lost.R.S.Clerk, lost.R.EncounterId);
        var node = lost.Kind switch
        {
            "visit" => body["state"],
            "md" => body["medicalData"],
            "deletion" => body["medicalDataDeletion"],
            _ => body["visitCancellation"],
        } ?? throw new Xunit.Sdk.XunitException($"状態の応答に {lost.Kind} がない：{body.ToJsonString()}");
        Assert.NotNull(node["needsInquiry"]);
        return node;
    }

    private async Task<DateTimeOffset> LastStartedAtAsync(Lost lost) =>
        AsOffset(await ScalarAdminAsync("SELECT started_at FROM billing_link.submission_attempt WHERE submission_id = @s ORDER BY attempt_number DESC LIMIT 1", ("s", Guid.Parse(lost.SubmissionId))));

    /// <summary>その送信の試行を、全部 <paramref name="seconds"/> 秒だけ前に動かす（時間がたった形）。</summary>
    private async Task PassAsync(Lost lost, int seconds) =>
        Assert.True(await ExecAdminAsync("UPDATE billing_link.submission_attempt SET started_at = started_at - make_interval(secs => @n) WHERE submission_id = @s",
            ("n", seconds), ("s", Guid.Parse(lost.SubmissionId))) >= 1);

    /// <summary>待ちの2項目が、最後の試行の started_at から60秒の時刻と、その残りの秒（切り上げ。1〜60）であること。</summary>
    private async Task AssertWaitAsync(Lost lost, JsonNode node, int atMost = Hold60)
    {
        var (at, seconds) = WaitOf(node);
        Assert.NotNull(at);
        Assert.NotNull(seconds);
        var expected = (await LastStartedAtAsync(lost)).AddSeconds(Hold60);
        Assert.True((at.Value - expected).Duration() < TimeSpan.FromMilliseconds(1), $"inquirableAt：期待 {expected:O}、実際 {at:O}");
        Assert.InRange(seconds.Value, 1, atMost);
    }

    private async Task AssertTooEarlyAsync(Lost lost, int atMost = Hold60)
    {
        var (written, calls) = (await Written431Async(lost.R.S.Tenant), AllCalls);
        var body = (await AssertStatusAsync(await lost.InquireAsync(), HttpStatusCode.Conflict, "inquiry-too-early"))!;
        await AssertWaitAsync(lost, body["inquirableAt"] is not null ? body : StateOf(body), atMost);
        if (lost.Kind is "visit" or "md") Assert.Equal("unknown", Status(StateOf(body))); // 今の状態も返す
        Assert.Equal(calls, AllCalls);
        Assert.Equal(written, await Written431Async(lost.R.S.Tenant)); // 試行も増えない
    }

    [Theory]
    [InlineData("visit", "Timeout")]
    [InlineData("visit", "Transport")]
    [InlineData("visit", "AdapterFault")]
    [InlineData("md", "Timeout")]
    [InlineData("md", "Transport")]
    [InlineData("md", "AdapterFault")]
    [InlineData("deletion", "Timeout")]
    [InlineData("deletion", "Transport")]
    [InlineData("cancellation", "Timeout")]
    [InlineData("cancellation", "Transport")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task OR09_an_inquiry_right_after_an_unanswered_send_is_409_with_the_wait_and_works_when_the_wait_is_over(string kind, string cause)
    {
        var s = await SetUpReceptionAsync();
        var lost = await LostAsync(s, kind, cause);

        await AssertTooEarlyAsync(lost);
        await AssertWaitAsync(lost, await StateNodeAsync(lost));

        await PassAsync(lost, 30);
        await AssertTooEarlyAsync(lost, atMost: 30);
        await AssertWaitAsync(lost, await StateNodeAsync(lost), atMost: 30);

        await PassAsync(lost, 30); // 送ってから60秒を過ぎた
        Assert.Equal((null, null), WaitOf(await StateNodeAsync(lost)));
        Assert.True((bool)(await StateNodeAsync(lost))["needsInquiry"]!);
        var calls = AllCalls;
        Assert.Equal(HttpStatusCode.OK, (await lost.InquireAsync()).StatusCode);
        Assert.True(AllCalls > calls, "待ち時間の後の照会が部品を呼んでいない");
        Assert.Equal("inquire", (await LastAttemptAsync(lost.SubmissionId)).Mode);
    }

    [Theory]
    [InlineData("visit", "MalformedResponse")]
    [InlineData("visit", "DuplicateSuspected")]
    [InlineData("md", "MalformedResponse")]
    [InlineData("deletion", "MalformedResponse")]
    [InlineData("cancellation", "MalformedResponse")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task OR09_an_unknown_that_did_get_an_answer_can_be_inquired_at_once_and_both_fields_are_null(string kind, string cause)
    {
        var s = await SetUpReceptionAsync();
        var lost = await LostAsync(s, kind, cause);
        Assert.Equal((null, null), WaitOf(await StateNodeAsync(lost)));
        Assert.Equal(HttpStatusCode.OK, (await lost.InquireAsync()).StatusCode);
        Assert.Equal("inquire", (await LastAttemptAsync(lost.SubmissionId)).Mode);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task OR09_an_inquiry_that_itself_timed_out_does_not_make_the_next_inquiry_wait()
    {
        var s = await SetUpReceptionAsync();
        var lost = await LostAsync(s, "visit", "Timeout");
        await PassAsync(lost, Hold60);
        Respond("FindVisitAsync", "Unknown", "Timeout", null);
        Assert.Equal("unknown", Status(await StateAsync(await lost.InquireAsync(), HttpStatusCode.OK)));

        Assert.Equal((null, null), WaitOf(await StateNodeAsync(lost)));
        Assert.Equal("accepted", Status(await StateAsync(await lost.InquireAsync(), HttpStatusCode.OK)));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task OR09_pressing_twice_with_the_same_key_returns_the_current_state_and_not_too_early_even_while_a_resend_makes_others_wait()
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, person: 1, link: false);
        Respond("SubmitVisitAsync", "Unknown", "Timeout", null); // 相手に届いていない
        var lost = new Lost(r, "visit", SubmissionIdOf(await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK)));
        await PassAsync(lost, Hold60);
        var key = Guid.NewGuid();
        Assert.Equal("not_submitted", Status(await StateAsync(await lost.InquireAsync(key), HttpStatusCode.OK)));
        ForwardThenRespond("SubmitVisitAsync", "Unknown", "Timeout", null);
        Assert.Equal("unknown", Status(await StateAsync(await ResendAsync(s.Clerk, lost.SubmissionId, r.PatientId, r.EncounterId), HttpStatusCode.OK)));

        await AssertTooEarlyAsync(lost); // 送り直しの時間切れも待たせる（起点は送り直しの試行）
        var (written, calls) = (await Written431Async(s.Tenant), AllCalls);
        Assert.Equal("unknown", Status(await StateAsync(await lost.InquireAsync(key), HttpStatusCode.OK)));
        Assert.Equal((written, calls), (await Written431Async(s.Tenant), AllCalls));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task OR09_while_waiting_a_resend_is_still_refused_and_an_accepted_send_has_no_wait()
    {
        var s = await SetUpReceptionAsync();
        var lost = await LostAsync(s, "visit", "Timeout");
        await AssertTooEarlyAsync(lost);
        // 照会できないからといって、照会なしの送り直しは通さない（1つの受付に相手の受付が2つできる）
        await AssertStatusAsync(await ResendAsync(s.Clerk, lost.SubmissionId, lost.R.PatientId, lost.R.EncounterId), HttpStatusCode.Conflict, "inquiry-required");

        var fine = await Ready431Async(setup: s, person: 2);
        Assert.Equal((null, null), WaitOf((await GetBillingOkAsync(s.Clerk, fine.EncounterId))["state"]));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701")]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-107")]
    public async Task OR09_permission_and_clinic_are_checked_before_the_wait_is_shown()
    {
        var s = await SetUpReceptionAsync();
        var lost = await LostAsync(s, "visit", "Timeout");
        await AssertTooEarlyAsync(lost);
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        foreach (var (browser, status) in new[] { (s.Physician, HttpStatusCode.Forbidden), (b.Clerk, HttpStatusCode.NotFound) })
        {
            var response = await lost.InquireAsync(browser: browser);
            Assert.Equal(status, response.StatusCode);
            Assert.DoesNotContain("inquirableAt", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }
    }
}
