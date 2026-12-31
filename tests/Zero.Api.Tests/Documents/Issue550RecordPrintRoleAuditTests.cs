using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 記録の版の印刷の、職種・患者の照合・閲覧の理由・監査・ログ・医療機関の分離（#550 の D。docs/specs/documents.md 7.4.1・8・9節、13.1 の DOC-26・30〜34 の 7.4 の分）の受入試験。実装より先に qa が書いた。
/// 分離の事例の一覧（TenantIsolation/RecordsCases.cs）は、アプリに登録のない口の事例を拒むので、この口の事例は実装の PR で足す。ここでは、正しい形の本文を実際に送って確かめる。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550RecordPrintRoleAuditTests : Issue550RecordPrintBase
{
    private const string WithoutVisit = "patient.viewed_without_appointment";

    private static async Task<string> RawAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        using (response)
        {
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}（期待 {(int)status}）：{raw}");
            return raw;
        }
    }

    // ---------- DOC-32：職種 ----------

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC32_REQ701_only_a_physician_prints_a_version_of_any_kind_of_record_and_nothing_is_read_for_the_others()
    {
        var w = await WorldAsync();
        var original = await WrittenAsync(w.Doctor, w.P1, w.E1, "目印の訴え");
        var guidance = await NutritionAsync(w, s: "目印の聞き取り");
        foreach (var version in new[] { original, await AddendumAsync(w.Doctor, original, "目印の追記"), guidance })
        {
            var (rows, done, denied) = (await RecordPrintsAsync(w), await DoneAsync(w, "output.printed"), await RecordPrintDeniedAsync(w, version));
            foreach (var (role, browser, status) in new[]
                     {
                         ("看護師", w.Nurse, HttpStatusCode.Forbidden), ("管理栄養士", w.Dietitian, HttpStatusCode.Forbidden), ("医事職員", w.Clerk, HttpStatusCode.Forbidden),
                         ("管理者", w.Admin, HttpStatusCode.Forbidden), ("未ログイン", NewBrowser(), HttpStatusCode.Unauthorized),
                     })
            {
                Assert.DoesNotContain("目印", Regex.Unescape(await RawAsync(await RecordPrintRawAsync(browser, version), status)), StringComparison.Ordinal);
                // 1（権限）が先：見つからない版でも、患者が違っても、同じ 403
                await RawAsync(await RecordPrintRawAsync(browser, version with { VersionId = Guid.NewGuid().ToString() }), status);
                await RawAsync(await browser.PostAsync(PrintUrl(version), PrintBodyOf(version with { Draft = version.Draft with { PatientId = w.P2 } })), status);
                Assert.True((rows, done, denied) == (await RecordPrintsAsync(w), await DoneAsync(w, "output.printed"), await RecordPrintDeniedAsync(w, version)), $"{role} を断ったのに、行か監査が増えた");
            }

            await RecordPrintOkAsync(w.DoctorB, version); // 書いた医師でなくても刷れる
        }
    }

    /// <summary>1つの版の読みの sameSpecimenUnlinkExists は、刷れる職員（医師）にだけ返す。看護師・管理栄養士の応答には、項目ごとない。</summary>
    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC32_REQ701_only_a_physician_reads_that_a_link_of_the_same_specimen_was_removed()
    {
        var w = await WorldAsync();
        var (a, x) = (await LabAsync(w.Q, "RL-A"), await LabAsync(w.Q, "RL-X"));
        var value = await ValueAsync(x);
        var version = await QuotedAsync(w, w.Doctor, value);
        await UnlinkOkAsync(w.Q, a, w.P1);
        Assert.Equal(("current", true), await QuoteStateAsync(w.Doctor, version, value)); // 対照
        foreach (var browser in new[] { w.Nurse, w.Dietitian })
        {
            var raw = await RawAsync(await browser.GetAsync($"{Rec}/{version.RecordId}/versions/{version.VersionId}"), HttpStatusCode.OK);
            Assert.Contains(version.VersionId, raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("sameSpecimenUnlinkExists", raw, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public void DOC32_REQ701_the_print_route_of_the_design_is_in_the_app()
    {
        var routes = Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => $"{m} {Regex.Replace((e.RoutePattern.RawText ?? "").Trim('/'), @"\{[^}]*\}", "{}")}"));
        Assert.Contains("POST api/records/{}/versions/{}/prints", routes, StringComparer.OrdinalIgnoreCase);
    }

    // ---------- DOC-31：患者の照合 ----------

    [Fact]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-001")]
    public async Task DOC31_HZ583_HZ001_a_print_with_another_patient_or_another_encounter_is_a_409_makes_no_print_and_a_denial_with_the_purpose_is_recorded()
    {
        var w = await WorldAsync();
        var elsewhere = await SecondEncounterAsync(w.Q, w.P1);
        var version = await WrittenAsync(w.Doctor, w.P1, w.E1, "目印の訴え");
        foreach (var (patient, encounter) in new[] { (w.P2, w.E1), (w.P2, w.E2), (w.P1, w.E2), (w.P1, elsewhere), (Guid.NewGuid().ToString(), w.E1), (w.P1, Guid.NewGuid().ToString()) })
        {
            var denied = await RecordPrintDeniedAsync(w, version, "disclosure_request");
            var body = With(PrintBodyOf(version, "disclosure_request"), ("patientId", patient), ("encounterId", encounter));
            await StopsAsync(w, RecordMismatch, () => w.Doctor.PostAsync(PrintUrl(version), body));
            Assert.Equal(denied + 1, await RecordPrintDeniedAsync(w, version, "disclosure_request")); // 対象は記録、目的つき
        }

        await RecordPrintOkAsync(w.Doctor, version); // 対照
    }

    /// <summary>患者の照らし（3）は、引用の確かめ（5〜7）より先：別の患者の画面から送っても、引用の状態・引用の ID を教えない。</summary>
    [Fact]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-583")]
    public async Task DOC31_HZ583_the_patient_is_checked_before_the_quotations()
    {
        var w = await WorldAsync();
        var a = await LabAsync(w.Q, "PM-A");
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(a));
        await RelinkUnreviewedAsync(w, a, acknowledge: false);
        var wrong = With(PrintBodyOf(version), ("patientId", w.P2), ("encounterId", w.E2));
        await StopsAsync(w, RecordMismatch, () => w.Doctor.PostAsync(PrintUrl(version), wrong.DeepClone()));
        await StopsUnreviewedAsync(w, w.Doctor, version, await ValueAsync(a)); // 対照
        await BreakLabReadsAsync();
        await StopsAsync(w, RecordMismatch, () => w.Doctor.PostAsync(PrintUrl(version), wrong.DeepClone()));
    }

    // ---------- DOC-33：閲覧の理由と記録 ----------

    [Fact]
    [Trait("Req", "REQ-801-1")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC33_REQ801_1_a_print_needs_a_reason_without_an_encounter_today_and_leaves_one_record_of_the_view()
    {
        var w = await WorldAsync();
        var version = await WrittenAsync(w.Doctor, w.P1, w.E1, "目印の訴え");
        await EnableAccessReasonRequiredAsync(w.Q.S.Tenant);
        async Task<(long Seen, long Without, long Denied)> Views() => (await CountAuditAsync(w.Q.S.Tenant, "patient.viewed", w.P1, "succeeded"),
            await CountAuditAsync(w.Q.S.Tenant, WithoutVisit, w.P1, "succeeded"), await CountAuditAsync(w.Q.S.Tenant, WithoutVisit, w.P1, "denied"));

        var today = await Views();
        await RecordPrintOkAsync(w.Doctor, version); // 今日の受付がある：理由は要らない
        Assert.Equal((today.Seen + 1, today.Without, today.Denied), await Views());

        await ShiftServiceDateAsync(w.E1, -1);
        var refused = await Views();
        await StopsAsync(w, "access-reason-required", () => RecordPrintRawAsync(w.Doctor, version), status: HttpStatusCode.Forbidden);
        Assert.Equal((refused.Seen, refused.Without, refused.Denied + 1), await Views());

        await RecordPrintedAsync(await w.Doctor.PostAsync(PrintUrl(version), PrintBodyOf(version, reason: "result_followup")));
        Assert.Equal((refused.Seen, refused.Without + 1, refused.Denied + 1), await Views());
        Assert.Equal(2, (await RecordPrintRowsAsync(version.VersionId)).Length);
    }

    // ---------- DOC-34：操作の記録 ----------

    [Fact]
    [Trait("Req", "REQ-801")]
    [Trait("Req", "REQ-324")]
    public async Task DOC34_REQ801_REQ324_each_print_leaves_one_entry_with_the_patient_the_version_the_staff_and_the_purpose()
    {
        var w = await WorldAsync();
        var version = await WrittenAsync(w.Doctor, w.P1, w.E1, "架空の訴え");
        foreach (var (browser, staff, purpose) in new[] { (w.Doctor, w.DoctorId, "disclosure_request"), (w.DoctorB, w.DoctorBId, "referral"), (w.DoctorB, w.DoctorBId, "other") })
        {
            await RecordPrintOkAsync(browser, version, purpose);
            Assert.True(1 == await CountAsync("""
                SELECT count(*) FROM audit.audit_entry a JOIN access.staff s ON s.tenant_id = a.tenant_id AND s.user_id = a.actor_user_id
                WHERE a.tenant_id = @t AND a.chain_kind = 'audit' AND a.action = 'output.printed' AND a.outcome = 'succeeded' AND a.patient_id = @p AND a.target_id = @v AND s.id = @s AND a.purpose = @u
                """, ("t", w.Tenant), ("p", Guid.Parse(w.P1)), ("v", Guid.Parse(version.VersionId)), ("s", Guid.Parse(staff)), ("u", purpose)), $"{purpose} の監査の患者・対象の版・職員・目的のどれかが違う");
            Assert.Single(await RecordPrintRowsAsync(version.VersionId), r => (string)r["purpose"]! == purpose && (string)r["printed_by"]! == staff);
        }

        Assert.Equal(3, await DoneAsync(w, "output.printed"));
    }

    /// <summary>
    /// 途中で止まる：印刷の行・結び付けの行・操作の記録のどれかを書けなければ、どれも残らず、紙を返さない。直った後に送ると1件ずつできる。
    /// </summary>
    [Theory]
    [InlineData("audit.audit_entry", "WHEN (NEW.action = 'output.printed')")]
    [InlineData("records.record_version_print", "")]
    [InlineData("records.record_version_print_lab_link", "")]
    [Trait("Req", "REQ-801")]
    [Trait("Req", "REQ-324")]
    [Trait("Hazard", "HZ-528")]
    public async Task DOC34_HZ528_stopped_midway_when_one_of_the_rows_cannot_be_written_nothing_is_left_and_no_paper_is_returned(string table, string when)
    {
        var w = await WorldAsync();
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(await LabAsync(w.Q, "MW-A")));
        var (rows, done) = (await RecordPrintsAsync(w), await DoneAsync(w, "output.printed"));
        await ExecAdminAsync($"""
            CREATE FUNCTION public.qa550_block() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'qa550: insert blocked'; END $$;
            CREATE TRIGGER qa550_block BEFORE INSERT ON {table} FOR EACH ROW {when} EXECUTE FUNCTION public.qa550_block();
            """);
        try
        {
            using var response = await RecordPrintRawAsync(w.Doctor, version);
            var raw = Regex.Unescape(await response.Content.ReadAsStringAsync(Ct));
            Assert.True((int)response.StatusCode >= 500, $"{table} に書けないのに {(int)response.StatusCode}：{raw}");
            foreach (var word in new[] { "\"paper\"", "\"pages\"", "架空の", "太郎" }) Assert.False(raw.Contains(word, StringComparison.Ordinal), $"止まった応答に {word} がある");
        }
        finally
        {
            await ExecAdminAsync($"DROP TRIGGER qa550_block ON {table}; DROP FUNCTION public.qa550_block()");
        }

        Assert.True(rows == await RecordPrintsAsync(w), $"{table} に書けなかったのに、印刷の行が残った");
        Assert.Equal(done, await DoneAsync(w, "output.printed"));
        Assert.Single(await PrintedLinksAsync(await RecordPrintOkAsync(w.Doctor, version)));
        Assert.Equal(done + 1, await DoneAsync(w, "output.printed"));
    }

    // ---------- DOC-30：値を出さない ----------

    [Fact]
    [Trait("Req", "NFR-027")]
    [Trait("Req", "REQ-801")]
    public async Task DOC30_the_logs_the_audit_and_the_refusals_have_no_name_no_value_no_text_of_the_record_and_no_reason()
    {
        var w = await WorldAsync();
        var (a, x) = (await LabAsync(w.Q, "LG-A", hba1c: "7.45"), await LabAsync(w.Q, "LG-X", hba1c: "6.91"));
        var (valueA, valueX) = (await ValueAsync(a), await ValueAsync(x));
        var first = await QuotedAsync(w, w.Doctor, valueA, valueX);
        var version = await CorrectedAsync(w.Doctor, first, reason: "目印の訂正の理由", s: "目印の訴え", o: "目印の所見");
        await RecordPrintOkAsync(w.Doctor, version);
        await UnlinkOkAsync(w.Q, a, w.P1);
        var refusals = new List<string>
        {
            (await FailAsync(await w.Doctor.PostAsync(PrintUrl(version), With(PrintBodyOf(version), ("patientId", w.P2))), HttpStatusCode.Conflict, RecordMismatch)).Raw,
            (await FailAsync(await RecordPrintRawAsync(w.Doctor, version), HttpStatusCode.Conflict, Unreviewed)).Raw,
        };
        await ReviewCurrentOkAsync(w.DoctorB, x, w.P1);
        refusals.Add((await FailAsync(await RecordPrintRawAsync(w.Doctor, version), HttpStatusCode.Conflict, CopyUnlinked)).Raw);
        await RecordPrintOkAsync(w.Doctor, version, unlinked: [await QuotationIdAsync(version, valueA)]);
        await BreakLabReadsAsync();
        refusals.Add((await FailAsync(await RecordPrintRawAsync(w.Doctor, version), HttpStatusCode.ServiceUnavailable, QuotationUnreadable)).Raw);

        string[] values = ["目印", "架空の評価", "太郎", "7.45", "6.91", "HbA1c"];
        foreach (var raw in refusals)
            foreach (var value in values.Concat([w.P1, w.P2, a, x, valueA.Id, valueX.Id])) Assert.False(IdentifierNoise.StripTimingFractions(Regex.Unescape(raw)).Contains(value, StringComparison.OrdinalIgnoreCase), $"断りに {value} が出た：{raw}");
        foreach (var value in new[] { "目印", "架空の評価", "太郎", "7.45 %", "6.91 %" }) Assert.False(await AuditRowsContainAsync(w.Q.S.Tenant, value), $"監査に {value} が出た");
        AssertLogsDoNotContain("目印", "架空の評価", "太郎", "7.45 %", "6.91 %");
    }

    // ---------- DOC-26：医療機関の分離 ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Req", "NFR-015-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task DOC26_NFR015_1_another_clinics_record_and_version_are_the_same_404_as_unknown_ids_and_nothing_is_written_in_either_clinic()
    {
        var a = await WorldAsync();
        var b = await WorldAsync("kakuu-02", "架空第二クリニック", 50);
        var report = await LabAsync(a.Q, "IS-A");
        var theirs = await QuotedAsync(a, a.Doctor, await ValueAsync(report));
        var own = await WrittenAsync(b.Doctor, b.P1, b.E1, "架空の訴え");
        await RecordPrintOkAsync(a.Doctor, theirs);
        await RecordPrintOkAsync(b.Doctor, own);
        await UnlinkOkAsync(a.Q, report, a.P1);
        async Task<(string, string, long, long, long, long)> State() => (await RecordPrintsAsync(a), await RecordPrintsAsync(b), await DoneAsync(a, "output.printed"), await DoneAsync(b, "output.printed"),
            await RecordPrintDeniedAsync(a, theirs), await RecordPrintDeniedAsync(b, theirs));
        var before = await State();

        string Unknown() => Guid.NewGuid().ToString();
        foreach (var (what, foreign, unknown) in new[]
                 {
                     ("記録と版", theirs, theirs with { VersionId = Unknown(), Draft = theirs.Draft with { RecordId = Unknown() } }), ("自分の記録に別の医療機関の版", own with { VersionId = theirs.VersionId }, own with { VersionId = Unknown() }),
                     ("別の医療機関の記録に自分の版", own with { Draft = own.Draft with { RecordId = theirs.RecordId } }, own with { Draft = own.Draft with { RecordId = Unknown() } }),
                 })
        {
            var (left, right) = (await RawAsync(await RecordPrintRawAsync(b.Doctor, foreign), HttpStatusCode.NotFound), await RawAsync(await RecordPrintRawAsync(b.Doctor, unknown), HttpStatusCode.NotFound));
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(left, right), $"{what}：別の医療機関と見つからない ID で本文が違う");
        }

        Assert.Equal(before, await State());
        // 自分の記録に、別の医療機関の患者・受付：見つからない ID と同じ 409（あることを教えない）
        foreach (var (key, id) in new[] { ("patientId", a.P1), ("encounterId", a.E1) })
        {
            var (left, right) = ((await FailAsync(await b.Doctor.PostAsync(PrintUrl(own), With(PrintBodyOf(own), (key, id))), HttpStatusCode.Conflict, RecordMismatch)).Raw,
                (await FailAsync(await b.Doctor.PostAsync(PrintUrl(own), With(PrintBodyOf(own), (key, Unknown()))), HttpStatusCode.Conflict, RecordMismatch)).Raw);
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(left, right), $"{key}：本文が違う");
        }

        // 取消の知らせ：別の医療機関の医師には、記録の版も報告も出ず、既読も 404
        Assert.NotNull(await NoticeAsync(a.Doctor, report)); // 対照：刷った医師には出る
        var pending = (await PendingOkAsync(b.Doctor)).ToJsonString();
        foreach (var id in new[] { report, theirs.VersionId, theirs.RecordId }) Assert.DoesNotContain(id, pending, StringComparison.OrdinalIgnoreCase);
        await RawAsync(await UnlinkAckAsync(b.Doctor, report, 1, a.P1), HttpStatusCode.NotFound);
        Assert.Equal((0, 0), (await AckRowsAsync(a), await AckRowsAsync(b)));
    }
}
