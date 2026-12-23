using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 窓で見た中身と刷る中身の照らし（previewDigest）・再発行どうしの競合・前の日の処方の初めての印刷・使用期間と保険の期間の、発行の前の知らせの受入試験
/// （#996、M3-12d、リスクA。prescription-slips.md 7.1 の手順6・8.1・9.2、12.1 の PS-08・PS-13・PS-26・PS-40 に足した分と PS-50・PS-51・PS-52）。
/// 実装より先に qa が、実装者とは独立に書いた。
///
/// 日付：「今日」は DB の now() の東京の日付なので、時計は進められない。日付をまたぐ代わりに、DB の行を過去へずらす（<see cref="Issue541SlipTestBase.AgeAsync"/>）。
/// この手では、まだ一度も刷っていない処方の見本の交付年月日（＝今日）は変わらないので、「日付をまたぐと、またぐ前の要約値で第1回が止まる」（PS-50 (d)・PS-52 の最後の文）は
/// ここでは確かめていない。前の紙のある処方では、前の紙の交付年月日がずれるので見本が変わり、要約値に交付年月日が入っていることは確かめられる。
/// 第1回の日付またぎは、要約値を作る関数の単体の試験で確かめる（実装の PR。PR 本文に書いた）。
/// </summary>
[Trait("Issue", "996")]
public sealed class Issue996SlipPreviewTests : Issue541SlipTestBase
{
    private const string SignatureSetting = "orders.prescription_slip.signature_mode";
    private static readonly string[] ProblemKeys = ["type", "title", "status", "detail", "instance", "traceId"];

    /// <summary>8.1 の、その処方の件と要約値。</summary>
    private sealed record Seen(JsonNode Entry, string Digest)
    {
        public JsonNode Preview => Entry["preview"]!;
    }

    private static async Task<Seen> SeeAsync(Browser browser, RxOf r)
    {
        var entry = RxEntry(await SlipsOfOkAsync(browser, r.At.E), r.Rx);
        var digest = (string?)entry["previewDigest"];
        Assert.True(digest is not null, "刷れる処方なのに previewDigest がない（8.1）");
        Assert.Matches("^[0-9a-f]{64}$", digest);
        return new Seen(entry, digest!);
    }

    private static Task<HttpResponseMessage> PostWithAsync(Browser browser, RxOf r, string digest, string? cause = null, Guid? requestId = null)
    {
        var body = IssueBody(r, requestId, cause);
        body["previewDigest"] = digest;
        return PostIssueAsync(browser, r.Rx, body);
    }

    /// <summary>409 slip-preview-changed で、行が増えず、拒否の記録が残り、中身も何が変わったかも返らないことを確かめる。</summary>
    private async Task AssertPreviewChangedAsync(World w, RxOf r, string digest, string? cause = null)
    {
        var rows = await SlipRowsAsync(w.Tenant);
        var printed = await CountAuditAsync(w.Tenant, "prescription.printed", null, "succeeded");
        var denials = await DenialsAsync(w.Tenant);
        var problem = await ProblemAsync(await PostWithAsync(w.Clerk, r, digest, cause), HttpStatusCode.Conflict, "slip-preview-changed");
        Assert.Empty(problem.AsObject().Select(p => p.Key).Except(ProblemKeys));
        Assert.DoesNotContain(TextsOf(problem), t => t.Contains(digest, StringComparison.Ordinal));
        Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
        Assert.Equal(printed, await CountAuditAsync(w.Tenant, "prescription.printed", null, "succeeded"));
        Assert.True(await DenialsAsync(w.Tenant) > denials, "slip-preview-changed の拒否の記録が残っていない（9.2）");
    }

    /// <summary>写しが、読んだ見本と同じこと。見本で決まらない項目（写しの版・様式・発行の番号・回・再発行の区分）は比べない（7.1 の手順6）。</summary>
    private static void AssertSameAsPreview(JsonNode preview, JsonNode document)
    {
        foreach (var name in new[] { "patient", "insurance", "facility", "prescriber", "slipDate", "slipDateText", "pages", "remarks" })
        {
            Assert.True(preview.AsObject().ContainsKey(name), $"見本に {name} がない（8.1）");
            Assert.True(JsonNode.DeepEquals(preview[name], document[name]), $"写しの {name} が、読んだ見本と違う");
        }

        Assert.Equal(((string?)preview["reissue"]?["headline"], (string?)preview["reissue"]?["remark"]), ((string?)document["reissue"]?["headline"], (string?)document["reissue"]?["remark"]));
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ======================= PS-50：窓で見た中身と違えば止まる =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-511-1")]
    [Trait("Hazard", "HZ-564")]
    [InlineData("insurance")] // (a)
    [InlineData("name")] // (b)
    [InlineData("facility")] // (c)
    [InlineData("signature")]
    public async Task PS50_a_change_after_the_window_was_read_stops_the_print_and_the_reread_preview_is_what_gets_printed(string change)
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w, selectNoInsurance: false);
        var first = await RecordInsAsync(w, at, MedicalBody("1234"));
        var second = await RecordInsAsync(w, at, MedicalBody("5678", from: "2026-05-01"));
        var selection = await SelectAsync(w, at, first.VersionId, [], null);
        var r = await FinalizedAsync(w, at);
        var seen = await SeeAsync(w.Clerk, r);
        Assert.Equal("1234", (string)seen.Preview["insurance"]!["main"]!["number"]!);

        switch (change)
        {
            case "insurance": await SelectAsync(w, at, second.VersionId, [], selection); break;
            case "name":
                Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(w.Clerk, at.P, await OpenAsync(w.Clerk, at.P), name: "架空　改太郎", reason: "試験用の訂正")).StatusCode);
                break;
            case "facility": await RecordFacilityAsync(w.Admin, 1, "架空新内科"); break;
            case "signature": Assert.Equal(HttpStatusCode.OK, (await PutSettingAsync(w.Admin, SignatureSetting, "signature")).StatusCode); break;
        }

        await AssertPreviewChangedAsync(w, r, seen.Digest);

        var again = await SeeAsync(w.Clerk, r);
        Assert.NotEqual(seen.Digest, again.Digest);
        var issued = await OkAsync(await PostWithAsync(w.Clerk, r, again.Digest), HttpStatusCode.Created);
        AssertSameAsPreview(again.Preview, issued["document"]!);
        Assert.False(JsonNode.DeepEquals(seen.Preview, again.Preview), "見本が変わっていない（変え方の誤り）");
        if (change == "insurance") Assert.Equal("5678", (string)issued["document"]!["insurance"]!["main"]!["number"]!);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-511-1")]
    [Trait("Hazard", "HZ-564")]
    public async Task PS50_a_slip_date_that_moved_after_the_window_was_read_stops_the_reissue()
    {
        // (d)（同じ版の再発行だけ。第1回の日付またぎは、この試験の DB の行をずらす手では作れない。クラスの注）
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w));
        await IssueOkAsync(w, r);
        await AgeAsync(w.Tenant, 3);
        var seen = await SeeAsync(w.Clerk, r);
        await AgeAsync(w.Tenant, 1);
        await AssertPreviewChangedAsync(w, r, seen.Digest, "lost");
        await OkAsync(await PostWithAsync(w.Clerk, r, (await SeeAsync(w.Clerk, r)).Digest, "lost"), HttpStatusCode.Created);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-511-1")]
    [Trait("Hazard", "HZ-564")]
    public async Task PS50_a_change_that_does_not_reach_the_paper_does_not_stop_the_print()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        var seen = await SeeAsync(w.Clerk, r);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(w.Clerk, at.P, await OpenAsync(w.Clerk, at.P), nameKana: "カクウ　カイタロウ", reason: "試験用の訂正")).StatusCode);
        Assert.Equal(seen.Digest, (await SeeAsync(w.Clerk, r)).Digest);
        AssertSameAsPreview(seen.Preview, (await OkAsync(await PostWithAsync(w.Clerk, r, seen.Digest), HttpStatusCode.Created))["document"]!);
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-511-1")]
    [InlineData("missing")]
    [InlineData("null")]
    [InlineData("empty")]
    [InlineData("uppercase")]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("not-hex")]
    [InlineData("newline")]
    [InlineData("number")]
    public async Task PS50_a_missing_or_malformed_digest_is_400_and_writes_nothing(string shape)
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w));
        var seen = await SeeAsync(w.Clerk, r);
        var body = IssueBody(r);
        if (shape != "missing")
        {
            body["previewDigest"] = shape switch
            {
                "null" => null,
                "empty" => "",
                "uppercase" => new string('A', 64),
                "short" => seen.Digest[..63],
                "long" => seen.Digest + "0",
                "not-hex" => "g" + seen.Digest[1..],
                "newline" => seen.Digest + "\n",
                _ => 1,
            };
        }

        var rows = await SlipRowsAsync(w.Tenant);
        var response = await PostIssueAsync(w.Clerk, r.Rx, body);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{shape}：{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
        await OkAsync(await PostWithAsync(w.Clerk, r, seen.Digest), HttpStatusCode.Created); // 正しい値なら刷れる（400 がほかの理由でないこと）
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-511-1")]
    [Trait("Hazard", "HZ-562")]
    public async Task PS50_the_digest_of_the_other_patient_with_the_same_kana_or_of_the_other_prescription_does_not_print_this_one()
    {
        var w = await WorldAsync();
        var at1 = await VisitAsync(w, 1);
        var r1 = await FinalizedAsync(w, at1);
        var sameVisit = await FinalizedAsync(w, at1, StandardLine(w.M, 1, "2"));
        var r2 = await FinalizedAsync(w, await VisitAsync(w, 2)); // P1'：氏名・カナが同じ。生年月日と患者番号だけが違う
        await AssertPreviewChangedAsync(w, r1, (await SeeAsync(w.Clerk, r2)).Digest);
        await AssertPreviewChangedAsync(w, r1, (await SeeAsync(w.Clerk, sameVisit)).Digest);
        Assert.Equal((0L, 0L), (await SlipsOfPatientAsync(at1.P), await SlipsOfPatientAsync(r2.At.P)));
    }

    /// <summary>照らしは最後（7.1 の手順6）。ほかの止める理由があるときは、要約値が違っていても、その理由の符号が返る（画面が理由ごとの文を出せる）。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-511-4")]
    [Trait("Hazard", "HZ-560")]
    public async Task PS50_every_other_refusal_comes_before_the_comparison_and_the_digest_of_an_unprintable_prescription_is_null()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w, selectNoInsurance: false);
        var r = await FinalizedAsync(w, at);
        async Task RefusedAsync(RxOf target, string code, string? cause = null, HttpStatusCode status = HttpStatusCode.Conflict)
        {
            var rows = await SlipRowsAsync(w.Tenant);
            await ProblemAsync(await PostWithAsync(w.Clerk, target, UnknownDigest, cause), status, code);
            Assert.Equal(rows, await SlipRowsAsync(w.Tenant));
        }

        async Task NoDigestAsync(RxOf target)
        {
            var entry = await RxEntryAsync(w, target);
            Assert.False(entry["printable"]!.GetValue<bool>());
            Assert.True(entry.AsObject().ContainsKey("previewDigest"));
            Assert.Null(entry["previewDigest"]);
        }

        await RefusedAsync(r, "slip-not-printable"); // 保険を選んでいない
        await NoDigestAsync(r);
        await SelectAsync(w, at, null, [], null);

        var correcting = await StartCorrectingAsync(w, r);
        await RefusedAsync(r, "correction-in-progress");
        await NoDigestAsync(r);
        await DiscardCorrectingAsync(w, r, correcting);

        await OkAsync(await PostWithAsync(w.Clerk, r, (await SeeAsync(w.Clerk, r)).Digest), HttpStatusCode.Created);
        await RefusedAsync(r, "slip-already-issued");
        await RefusedAsync(r, "reissue-cause-mismatch", "correction", HttpStatusCode.BadRequest);

        var (v2, _) = await CorrectAsync(w, r);
        await RefusedAsync(r, "version-not-latest", "lost");
        await OkAsync(await WaiveAsync(w.Physician, v2), HttpStatusCode.OK);
        await RefusedAsync(v2, "slip-waived", "correction");

        await CancelRxAsync(w, v2);
        await RefusedAsync(v2, "prescription-cancelled", "correction"); // 窓を開いている間の取消（17.6）
        await NoDigestAsync(v2);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-801-1")]
    [Trait("Req", "REQ-511-3")]
    public async Task PS50_the_digest_reaches_neither_the_audit_nor_the_log()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var r = await FinalizedAsync(w, at);
        var stale = await SeeAsync(w.Clerk, r);
        await RecordFacilityAsync(w.Admin, 1, "架空新内科");
        await AssertPreviewChangedAsync(w, r, stale.Digest);
        var seen = await SeeAsync(w.Clerk, r);
        await OkAsync(await PostWithAsync(w.Clerk, r, seen.Digest), HttpStatusCode.Created);
        foreach (var digest in new[] { stale.Digest, seen.Digest })
        {
            Assert.False(await AuditRowsContainAsync(w.Tenant, digest));
            Assert.DoesNotContain(Logs.Lines, line => line.Contains(digest, StringComparison.OrdinalIgnoreCase));
        }
    }

    // ======================= PS-08（送り直し）に足した分 =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-565")]
    public async Task PS08_resending_returns_the_same_document_even_when_the_name_the_insurance_or_the_digest_has_changed_since()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w, selectNoInsurance: false);
        var main = await RecordInsAsync(w, at, MedicalBody("1234"));
        var selection = await SelectAsync(w, at, main.VersionId, [], null);
        var r = await FinalizedAsync(w, at);
        var seen = await SeeAsync(w.Clerk, r);
        var requestId = Guid.NewGuid();
        var first = await OkAsync(await PostWithAsync(w.Clerk, r, seen.Digest, requestId: requestId), HttpStatusCode.Created);

        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(w.Clerk, at.P, await OpenAsync(w.Clerk, at.P), name: "架空　改太郎", reason: "試験用の訂正")).StatusCode);
        await SelectAsync(w, at, null, [], selection);

        foreach (var digest in new[] { seen.Digest, (await SeeAsync(w.Clerk, r)).Digest, UnknownDigest })
            Assert.True(JsonNode.DeepEquals(first, await OkAsync(await PostWithAsync(w.Clerk, r, digest, requestId: requestId), HttpStatusCode.OK)), "送り直しの応答が、最初の応答と違う");
        Assert.Equal(1, (await SlipRowsAsync(w.Tenant))[0]);
    }

    // ======================= PS-51：再発行どうしの競合 =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-561")]
    [Trait("Hazard", "HZ-565")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PS51_two_terminals_that_saw_the_same_second_slip_make_only_one_and_the_later_one_must_look_again(bool simultaneous)
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w));
        await OkAsync(await PostWithAsync(w.Clerk, r, (await SeeAsync(w.Clerk, r)).Digest), HttpStatusCode.Created);
        var (one, two) = (await SeeAsync(w.Clerk, r), await SeeAsync(w.Physician, r));
        Assert.Equal(one.Digest, two.Digest);
        Assert.Equal("再発行（第2回）", (string)one.Preview["reissue"]!["headline"]!);
        Assert.Null(one.Preview["reissue"]!["cause"]); // 同じ版の再発行の理由は、まだ決まっていない（17.4 の表）

        HttpResponseMessage[] responses;
        if (simultaneous) responses = await Task.WhenAll(PostWithAsync(w.Clerk, r, one.Digest, "lost"), PostWithAsync(w.Physician, r, two.Digest, "lost"));
        else responses = [await PostWithAsync(w.Clerk, r, one.Digest, "lost"), await PostWithAsync(w.Physician, r, two.Digest, "lost")];
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(x => x.StatusCode).Order());
        var late = (await JsonOf(responses.Single(x => x.StatusCode == HttpStatusCode.Conflict)))!;
        Assert.Contains((string)late["type"]!, simultaneous ? [ProblemOf("slip-preview-changed"), ProblemOf("slip-already-issued")] : new[] { ProblemOf("slip-preview-changed") });
        Assert.Null(late["document"]);
        Assert.Equal(2, (await SlipRowsAsync(w.Tenant))[0]); // 黙って第3回を作らない

        var third = await SeeAsync(w.Physician, r);
        Assert.Equal("再発行（第3回）", (string)third.Preview["reissue"]!["headline"]!);
        var issued = await OkAsync(await PostWithAsync(w.Physician, r, third.Digest, "lost"), HttpStatusCode.Created);
        Assert.Equal(3, (int)issued["issueNumber"]!);
        AssertSameAsPreview(third.Preview, issued["document"]!);
    }

    // ======================= PS-52：前の日の受付の処方を初めて刷る =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-511-1")]
    [Trait("Hazard", "HZ-561")]
    public async Task PS52_only_a_never_printed_prescription_of_an_earlier_day_is_marked_and_it_can_still_be_printed()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var never = await FinalizedAsync(w, at);
        var printed = await FinalizedAsync(w, at);
        var settled = await FinalizedAsync(w, at);
        var corrected = await FinalizedAsync(w, at);
        var unselectedAt = await VisitAsync(w, 2, selectNoInsurance: false);
        var unselected = await FinalizedAsync(w, unselectedAt);
        await IssueOkAsync(w, printed);
        await OkAsync(await SettleAsync(w.Clerk, (await IssueOkAsync(w, settled)).Id, at, "retrieved"), HttpStatusCode.OK);
        await IssueOkAsync(w, corrected);

        async Task<bool> MarkAsync(RxOf r) => (await RxEntryAsync(w, r))["firstSlipAfterServiceDate"]!.GetValue<bool>();
        var list = await SlipsOfOkAsync(w.Clerk, at.E);
        Assert.Equal((Iso(await TodayAsync()), true), ((string)list["serviceDate"]!, list["serviceDateIsToday"]!.GetValue<bool>()));
        Assert.False(await MarkAsync(never)); // (b) 今日の受付
        Assert.False(await MarkAsync(unselected));

        await AgeAsync(w.Tenant, 1);
        (corrected, _) = await CorrectAsync(w, corrected);
        list = await SlipsOfOkAsync(w.Clerk, at.E);
        Assert.Equal((Iso((await TodayAsync()).AddDays(-1)), false), ((string)list["serviceDate"]!, list["serviceDateIsToday"]!.GetValue<bool>()));
        Assert.True(await MarkAsync(never)); // (a)
        Assert.False((await RxEntryAsync(w, unselected))["printable"]!.GetValue<bool>());
        Assert.True(await MarkAsync(unselected)); // (a) 刷れなくても分かる（保険を選び直しに行く前）
        Assert.False(await MarkAsync(printed)); // (c)
        Assert.False(await MarkAsync(settled)); // (c) 紙を始末した後も
        Assert.False(await MarkAsync(corrected)); // (d)

        var seen = await SeeAsync(w.Clerk, never);
        await OkAsync(await PostWithAsync(w.Clerk, never, seen.Digest), HttpStatusCode.Created); // 止めはしない（医師に確かめたことは、サーバーでは確かめられない。18節の8）
        Assert.False(await MarkAsync(never));
    }

    // ======================= PS-13・PS-26 に足した分：発行の前に分かる =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-561")]
    [InlineData(3, false)] // 交付の日を含めて4日目
    [InlineData(4, true)] // 5日目
    public async Task PS13_the_end_of_the_use_period_is_told_before_the_reissue_and_agrees_with_the_response(int daysAfter, bool elapsed)
    {
        var w = await WorldAsync();
        var r = await FinalizedAsync(w, await VisitAsync(w));
        await IssueOkAsync(w, r);
        await AgeAsync(w.Tenant, daysAfter);
        var seen = await SeeAsync(w.Clerk, r);
        Assert.Equal((elapsed, Iso((await TodayAsync()).AddDays(3 - daysAfter))), (seen.Entry["usePeriodElapsed"]!.GetValue<bool>(), (string)seen.Entry["usePeriodLastDate"]!));
        var issued = await OkAsync(await PostWithAsync(w.Clerk, r, seen.Digest, "lost"), HttpStatusCode.Created);
        Assert.Equal(elapsed, issued["usePeriodElapsed"]!.GetValue<bool>());
        AssertSameAsPreview(seen.Preview, issued["document"]!);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-564")]
    public async Task PS26_two_prescriptions_of_one_visit_tell_the_insurance_period_each_on_its_own_slip_date()
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w, selectNoInsurance: false);
        var yesterday = Iso((await TodayAsync()).AddDays(-1));
        var insurance = await RecordInsAsync(w, at, MedicalBody(from: "2026-04-01", to: yesterday)); // 昨日まで有効、今日は期限切れ
        await SelectAsync(w, at, insurance.VersionId, [], null);
        var printed = await FinalizedAsync(w, at);
        var other = await FinalizedAsync(w, at);
        await IssueOkAsync(w, printed);
        await AgeAsync(w.Tenant, 1); // 交付年月日が昨日になる

        foreach (var (r, cause, outOfPeriod) in new[] { (printed, (string?)"lost", false), (other, null, true) })
        {
            var seen = await SeeAsync(w.Clerk, r);
            Assert.Equal(outOfPeriod, seen.Entry["insuranceOutOfPeriod"]!.GetValue<bool>());
            Assert.Equal(outOfPeriod, (await OkAsync(await PostWithAsync(w.Clerk, r, seen.Digest, cause), HttpStatusCode.Created))["insuranceOutOfPeriod"]!.GetValue<bool>());
        }
    }

    // ======================= PS-40 に足した分：間に何をはさんでも、刷れたなら見たものと同じ =======================

    private enum Between { Nothing, Kana, Name, Facility, Insurance, OtherTerminalPrints, StartCorrection, DiscardCorrection, FinishCorrection, SettleCurrent, NextDay }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-511-1")]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-561")]
    [Trait("Hazard", "HZ-562")]
    [Trait("Hazard", "HZ-564")]
    [InlineData(996)]
    [InlineData(1046)]
    public async Task PS40_whatever_happens_between_the_window_and_the_print_an_issued_slip_equals_the_preview_that_was_read(int seed)
    {
        var w = await WorldAsync();
        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var visits = new[] { await VisitAsync(w, 1), await VisitAsync(w, 2) };
        var selections = new string?[2];
        var insurances = new List<string>[2];
        var held = new RxOf[2];
        var open = new Correcting?[2];
        for (var k = 0; k < 2; k++)
        {
            insurances[k] = [(await RecordInsAsync(w, visits[k], MedicalBody($"11{k}1"))).VersionId, (await RecordInsAsync(w, visits[k], MedicalBody($"22{k}2", from: "2026-05-01"))).VersionId];
            selections[k] = (string?)await ScalarAdminAsync("SELECT id::text FROM reception.encounter_insurance_selection WHERE encounter_id = @e ORDER BY sequence DESC LIMIT 1", ("e", Guid.Parse(visits[k].E)));
            held[k] = await FinalizedAsync(w, visits[k]);
        }

        var (issued, stopped, names, facility) = (0, 0, 0, 1);
        try
        {
            for (var step = 0; step < 60; step++)
            {
                var k = random.Next(2);
                var r = held[k];
                var entry = await RxEntryAsync(w, r);
                var digest = (string?)entry["previewDigest"];
                var preview = entry["preview"]!;
                Assert.Equal(entry["printable"]!.GetValue<bool>(), digest is not null);
                var others = await SlipsOfPatientAsync(visits[1 - k].P);

                var op = (Between)random.Next(Enum.GetValues<Between>().Length);
                log.AppendLine(CultureInfo.InvariantCulture, $"{step}: 処方 #{k} を読んだ後に {op}");
                switch (op)
                {
                    case Between.Kana:
                        await OkAsync(await CorrectAsync(w.Clerk, visits[k].P, await OpenAsync(w.Clerk, visits[k].P), nameKana: $"カクウ　{new string('ア', ++names)}", reason: "試験用の訂正"), HttpStatusCode.Created);
                        break;
                    case Between.Name:
                        await OkAsync(await CorrectAsync(w.Clerk, visits[k].P, await OpenAsync(w.Clerk, visits[k].P), name: $"架空　{new string('改', ++names % 7 + 1)}太郎", reason: "試験用の訂正"), HttpStatusCode.Created);
                        break;
                    case Between.Facility:
                        await RecordFacilityAsync(w.Admin, facility, $"架空内科第{++facility}");
                        break;
                    case Between.Insurance:
                        selections[k] = await SelectAsync(w, visits[k], insurances[k][random.Next(2)], [], selections[k]);
                        break;
                    case Between.OtherTerminalPrints when digest is not null:
                        var reissue = preview["reissue"];
                        await OkAsync(await PostWithAsync(w.Physician, r, digest, reissue is null ? null : (string?)reissue["cause"] ?? "damaged"), HttpStatusCode.Created);
                        break;
                    case Between.StartCorrection when open[k] is null:
                        open[k] = await StartCorrectingAsync(w, r);
                        break;
                    case Between.DiscardCorrection when open[k] is { } discarded:
                        await DiscardCorrectingAsync(w, r, discarded);
                        open[k] = null;
                        break;
                    case Between.FinishCorrection when open[k] is { } finished:
                        (held[k], _) = await FinishCorrectingAsync(w, r, finished, "outside", StandardLine(w.M, 1, random.Next(1, 4).ToString(CultureInfo.InvariantCulture)));
                        open[k] = null;
                        break;
                    case Between.SettleCurrent when entry["slips"]!.AsArray().FirstOrDefault(s => (string)s!["status"]! == "current") is { } current:
                        await OkAsync(await SettleAsync(w.Clerk, (string)current["slipId"]!, r.At, "retrieved"), HttpStatusCode.OK);
                        break;
                    case Between.NextDay:
                        await AgeAsync(w.Tenant, 1);
                        break;
                }

                // 窓を開いたときの版・理由の形・要約値のまま送る
                var before = await SlipsOfPatientAsync(visits[k].P);
                var shape = preview["reissue"];
                var response = await PostWithAsync(w.Clerk, r, digest ?? UnknownDigest, shape is null ? null : (string?)shape["cause"] ?? "lost");
                var text = await response.Content.ReadAsStringAsync(Ct);
                log.AppendLine(CultureInfo.InvariantCulture, $"    → {(int)response.StatusCode}");
                Assert.Equal(others, await SlipsOfPatientAsync(visits[1 - k].P));
                if (response.StatusCode == HttpStatusCode.Created)
                {
                    issued++;
                    Assert.NotNull(digest);
                    AssertSameAsPreview(preview, JsonNode.Parse(text)!["document"]!);
                    Assert.Equal(visits[k].Number, (string)JsonNode.Parse(text)!["document"]!["patient"]!["patientNumber"]!);
                    Assert.Equal(before + 1, await SlipsOfPatientAsync(visits[k].P));
                }
                else
                {
                    stopped++;
                    Assert.True(response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest, $"{(int)response.StatusCode} {text}");
                    Assert.Null(JsonNode.Parse(text)!["document"]);
                    Assert.Equal(before, await SlipsOfPatientAsync(visits[k].P));
                    if (digest is not null) Assert.False(op is Between.Nothing or Between.Kana, $"紙の中身が変わらないのに止まった：{text}");
                }

                if (op == Between.OtherTerminalPrints && digest is not null) Assert.NotEqual(HttpStatusCode.Created, response.StatusCode); // PS-51
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{log}\n{e}");
        }

        Assert.True(issued > 5 && stopped > 5, $"発行と止まりのどちらかがほとんど流れていない（{issued}・{stopped}。種を替える）");
    }
}
