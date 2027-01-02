using System.Net;

using Zero.Api.Tests.Auth;
using Zero.Kernel.Identifiers;
using Zero.Modules.BillingLink;
using Zero.ReceiptSystem.Mock;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1636 の A：実装の PR で足した試験（受入テスト <see cref="Issue1636LinkTests"/>・<see cref="Issue1636PreSendTests"/> などとは別）。
/// 起動を止める守り（orca-adapter.md 4.5・5節）、番号のゆるい形（4.3）、模擬の相手の患者の照会（4.5）。
/// </summary>
public sealed class Issue1636AdapterRuleTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(60);

    private static BillingLinkOptions Options(TimeSpan hold) => new(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30), hold);

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public void An_adapter_that_is_not_the_mock_and_claims_that_one_inquiry_is_optional_stops_the_start(bool patient, bool institution, bool insurance)
    {
        var traits = new ReceiptSystemTraits(patient, institution, insurance);
        var error = Assert.Throws<InvalidOperationException>(() => BillingLinkModule.EnsureAdapterTraits(traits, Options(Deadline), mock: false));
        Assert.Contains("4.5", error.Message, StringComparison.Ordinal);
        BillingLinkModule.EnsureAdapterTraits(traits, Options(Deadline), mock: true); // 模擬だけは省いてよい
    }

    [Theory]
    [InlineData(0)]
    [InlineData(59)]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-107")]
    public void An_inquiry_hold_shorter_than_the_attempt_deadline_stops_the_start_unless_the_adapter_is_the_mock(int seconds)
    {
        var strict = new ReceiptSystemTraits(false, false, false);
        var error = Assert.Throws<InvalidOperationException>(() => BillingLinkModule.EnsureAdapterTraits(strict, Options(TimeSpan.FromSeconds(seconds)), mock: false));
        Assert.Contains("BillingLink:InquiryHold", error.Message, StringComparison.Ordinal);
        BillingLinkModule.EnsureAdapterTraits(strict, Options(TimeSpan.FromSeconds(seconds)), mock: true);
        BillingLinkModule.EnsureAdapterTraits(strict, Options(Deadline), mock: false); // 期限と同じなら起動する
    }

    [Theory]
    [InlineData("123", "0000123", true)]
    [InlineData("0", "000", true)]
    [InlineData("AB12", "ab12", true)]
    [InlineData("123", "1230", false)]
    [InlineData("0AB12", "AB12", false)]
    [Trait("Req", "REQ-501-1")]
    public void Two_spellings_of_one_number_are_the_same_number_and_an_unverified_value_is_never_the_same(string a, string b, bool same)
    {
        Assert.Equal(same, Number(a).IsSameNumberAs(Number(b)));
        Assert.Equal(same, Number(b).IsSameNumberAs(Number(a)));
        Assert.False(default(ExternalPatientNumber).IsSameNumberAs(Number(a)));
        Assert.False(Number(a).IsSameNumberAs(default));
        Assert.False(default(ExternalPatientNumber).IsSameNumberAs(default));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task The_mock_answers_with_the_number_of_its_ledger_only_within_the_tenant_and_says_not_found_only_when_told_to()
    {
        var ct = TestContext.Current.CancellationToken;
        var mock = new MockReceiptSystem();
        var control = new MockReceiptSystemControl(mock);
        var (a, b) = (new TenantId(Guid.NewGuid()), new TenantId(Guid.NewGuid()));
        control.RegisterPatient(a, Number("0000123"), new ReceiptPatientIdentity("カクウ　メジルシ", new DateOnly(1960, 4, 1), ReceiptSex.Female));

        var found = Assert.IsType<ReceiptPatientOutcome.Found>(await mock.FindPatientAsync(new ReceiptPatientQuery(a, Number("123")), ct));
        Assert.Equal("0000123", found.Patient.Number.Value);
        Assert.Equal(ReceiptSex.Female, found.Patient.Identity.Sex);
        foreach (var text in new[] { found.ToString(), found.Patient.ToString(), new ReceiptPatientQuery(a, Number("0000123")).ToString() })
        {
            foreach (var word in new[] { "0000123", "メジルシ", "1960", "Female" }) Assert.DoesNotContain(word, text, StringComparison.Ordinal);
        }

        Assert.IsType<ReceiptPatientOutcome.NotSupported>(await mock.FindPatientAsync(new ReceiptPatientQuery(a, Number("124")), ct));
        Assert.IsType<ReceiptPatientOutcome.NotSupported>(await mock.FindPatientAsync(new ReceiptPatientQuery(b, Number("0000123")), ct)); // 別の医療機関の患者は返さない
        control.AnswerNotFoundForUnknownPatients(a);
        Assert.IsType<ReceiptPatientOutcome.NotFound>(await mock.FindPatientAsync(new ReceiptPatientQuery(a, Number("124")), ct));
        Assert.IsType<ReceiptPatientOutcome.NotSupported>(await mock.FindPatientAsync(new ReceiptPatientQuery(b, Number("124")), ct));

        using var signal = new CancellationTokenSource();
        await signal.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => mock.FindPatientAsync(new ReceiptPatientQuery(a, Number("123")), signal.Token));
    }

    private static ExternalPatientNumber Number(string text) => ExternalPatientNumber.TryParse(text, out var n) ? n : throw new Xunit.Sdk.XunitException("番号の形が誤っている");
}

/// <summary>実装の PR で足した、API の試験（推測した点・部品の包みは <see cref="Issue1636Base"/>）。</summary>
public sealed class Issue1636ImplementationTests : Issue1636Base
{
    /// <summary>
    /// 受入テスト OR05_only_the_sex_… の後半（ZERO の性別が「その他」「不明」）を、送る操作ごとに1つの医療機関で確かめる。
    /// </summary>
    [Theory]
    [InlineData("visit", "other")]
    [InlineData("visit", "unknown")]
    [InlineData("md", "other")]
    [InlineData("md", "unknown")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task A_zero_sex_that_is_other_or_unknown_does_not_stop_the_send_while_the_kana_and_the_birth_date_match(string kind, string zeroSex)
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, person: 1, number: NewNumber(), link: kind == "md");
        var opened = await OpenAsync(s.Clerk, r.PatientId);
        Assert.True((await CorrectAsync(s.Clerk, r.PatientId, opened, sex: zeroSex, reason: "架空の理由：本人の申し出")).IsSuccessStatusCode);
        Task<HttpResponseMessage> Send() => kind == "md" ? SendMdAsync(s.Clerk, r.EncounterId, r.PatientId) : SubmitAsync(s.Clerk, r.EncounterId, r.PatientId);

        AnswerPatient(r.R.Number, KanaOf(1), StrangerBirth, "male"); // 生年月日が違えば、性別が比べられなくても止まる
        await AssertNothingSentAsync(s, async () =>
        {
            var body = await AssertStatusAsync(await Send(), HttpStatusCode.Conflict, "receipt-patient-identity-mismatch");
            Assert.Equal(["birthDate"], Items(body, "differentItems"));
            Assert.Equal(["sex"], Items(body, "notComparableItems"));
        });

        AnswerSame(r, 1, "male");
        var writes = Writes();
        Assert.Equal("accepted", Status(await StateAsync(await Send(), HttpStatusCode.OK)));
        Assert.Equal(writes + 1, Writes());
    }

    /// <summary>重なりの一覧の生の本文：ZERO の患者の値は読め（空白の前後を分けて照らす）、レセコンの番号・住所・電話番号はどこにもない。</summary>
    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task The_raw_body_of_the_overlap_list_has_the_zero_kana_but_no_receipt_number_address_or_phone()
    {
        var s = await SetUpReceptionAsync();
        var (p, q) = (await ZeroPatientAsync(s, 1), await ZeroPatientAsync(s, 2));
        await LinkAsOwnerAsync(s, p.Id, "QXMARK17", 1);
        await LinkAsOwnerAsync(s, q.Id, "qxmark17", 2);

        var response = await s.Clerk.GetAsync(LinkReviews);
        var raw = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        foreach (var part in p.Kana.Split('　').Concat(q.Kana.Split('　'))) Assert.Contains(part, raw, StringComparison.Ordinal);
        foreach (var word in new[] { "QXMARK17", "qxmark17", "架空県", "000-0000-", "1000001" }) Assert.DoesNotContain(word, raw, StringComparison.Ordinal);
    }

    /// <summary>DB で比べるゆるい形と、C# のゆるい形が同じ答えになる（どちらかだけが変わると、重なりを見逃す）。</summary>
    [Theory]
    [InlineData("123")]
    [InlineData("0000123")]
    [InlineData("000")]
    [InlineData("0Ab9")]
    [InlineData("ABCxyz009")]
    [Trait("Req", "REQ-501-1")]
    public async Task The_database_and_the_code_make_the_same_loose_form(string number) =>
        Assert.Equal(ExternalPatientNumber.LooseForm(number),
            (string?)await ScalarAdminAsync($"SELECT {SubmissionLedger.LooseNumberSql} FROM (SELECT @n::text AS external_patient_number) c", ("n", number)));

    /// <summary>性別を確かめた印が真偽値でなければ 400 で、照会もしない。</summary>
    [Fact]
    [Trait("Req", "REQ-501-1")]
    public async Task A_sex_confirmation_that_is_not_a_boolean_is_400_and_the_receipt_system_is_not_asked()
    {
        var s = await SetUpReceptionAsync();
        var p = await ZeroPatientAsync(s, 1);
        var body = new System.Text.Json.Nodes.JsonObject { ["externalPatientNumber"] = "123", ["confirmedPatientNumber"] = p.Number, ["sexNotComparedConfirmed"] = "true" };
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Clerk.PostAsync($"/api/patients/{p.Id}/receipt-system-link", body)).StatusCode);
        Assert.Equal(0, CallsOf(FindPatient));
        await AssertNotLinkedAsync(p);
    }
}
