using System.Net;
using System.Text.Json.Nodes;
using Zero.Modules.Documents;

namespace Zero.Api.Tests.Documents;

/// <summary>設計メモの「実装で決めたこと」（#550、docs/specs/documents.md 21節）のうち、受入テストにない振る舞いの試験。</summary>
[Trait("Issue", "550")]
public sealed class Issue550ImplementationTests : Issue550Base
{
    private static readonly DateOnly Day = new(2026, 12, 1);

    private static FieldCandidates Cut(bool readTruncated, params int[] perDay)
    {
        var field = new TemplateField(1, "labs", FieldKinds.LabList, "検査結果", null, false, null, null, null, [], []);
        var rows = perDay.SelectMany((count, i) => Enumerable.Range(0, count)
            .Select(_ => new CandidateRow(new SourceCopy(new SourceRef(SourceKinds.LabResult, Guid.NewGuid(), null)), Day.AddDays(-i), null, null, true, null)));
        return SourceReader.Cut(field, rows, readTruncated ? ReadCut.Of(perDay.Select((_, i) => Day.AddDays(-i))) : null);
    }

    /// <summary>22.3 の K6：口が切った日は、欄の行でなく口が返した行の全部で決める。全部が1日のものなら、行を出して続きの日を返さない（同じ続きを読み続けない）。</summary>
    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-598")]
    public void K6_HZ598_a_read_cut_with_nothing_for_the_field_still_continues_and_a_read_of_one_day_says_there_is_more_without_repeating_it()
    {
        var field = new TemplateField(1, "labs", FieldKinds.LabList, "検査結果", null, false, null, null, null, [], []);
        static CandidateRow Row(int daysBack) => new(new SourceCopy(new SourceRef(SourceKinds.LabResult, Guid.NewGuid(), null)), Day.AddDays(-daysBack), null, null, true, null);

        var none = SourceReader.Cut(field, [], new ReadCut(Day.AddDays(-9), false));
        Assert.Equal((0, true, (DateOnly?)Day.AddDays(-8)), (none.Rows.Count, none.Truncated, none.NextBefore));
        var gap = SourceReader.Cut(field, [Row(0), Row(9)], new ReadCut(Day.AddDays(-9), false)); // 最も古い日の行は出さず、次の読みに回す
        Assert.Equal((1, true, (DateOnly?)Day.AddDays(-8)), (gap.Rows.Count, gap.Truncated, gap.NextBefore));
        var oneDay = SourceReader.Cut(field, [Row(0), Row(0)], ReadCut.Of([Day, Day]));
        Assert.Equal((2, true, (DateOnly?)null), (oneDay.Rows.Count, oneDay.Truncated, oneDay.NextBefore));
    }

    [Fact]
    [Trait("Req", "REQ-330")]
    [Trait("Hazard", "HZ-598")]
    public void HZ598_candidates_are_cut_only_between_days_and_the_answer_says_where_to_continue()
    {
        var whole = Cut(false, 150, 50);
        Assert.Equal((200, false, (DateOnly?)null), (whole.Rows.Count, whole.Truncated, whole.NextBefore));

        // 2日目を入れると上限を超えるので、2日目は1件も出さない（途中まで出さない）
        var between = Cut(false, 150, 51, 3);
        Assert.Equal((150, true, (DateOnly?)Day), (between.Rows.Count, between.Truncated, between.NextBefore));

        // 1日だけで上限を超えるときは、その日を全部出す
        var oneDay = Cut(false, 230, 1);
        Assert.Equal((230, true, (DateOnly?)Day), (oneDay.Rows.Count, oneDay.Truncated, oneDay.NextBefore));

        // 読みの口が件数で切ったときは、途中までかもしれない最も古い日を出さない
        var read = Cut(true, 10, 10, 10);
        Assert.Equal((20, true, (DateOnly?)Day.AddDays(-1)), (read.Rows.Count, read.Truncated, read.NextBefore));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    public async Task DOC01_an_inactive_template_cannot_start_a_document_but_a_draft_already_written_can_be_finalized()
    {
        var w = await WorldAsync();
        var plan = await PlanAsync(w);
        await ReadAsync(await w.Admin.SendAsync(HttpMethod.Patch, $"{Templates}/{w.Care}", new JsonObject { ["expectedRevision"] = 1, ["active"] = false }));

        var refused = await w.Doctor.PostAsync($"{Enc}/{w.E2}/documents", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = w.P2, ["templateId"] = w.Care });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("template-inactive", await refused.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.document WHERE tenant_id = @t", ("t", w.Tenant)));

        await FinalizeDocAsync(w.Doctor, plan);
    }

    /// <summary>
    /// 受付に残るものの件数（openWork。reception-list-remaining.md 4.4・5.2）に、文書が種類 document で出る。書きかけと、取消していない確定した文書だけを、その受付の分だけ数える。
    /// 訂正中の文書は「確定」の1件で、書きかけには数えない（先に破棄してから取消す、という1つの始末なので二重に数えない）。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-105")]
    [Trait("Hazard", "HZ-158")]
    public async Task DOC15_HZ105_HZ158_the_documents_left_on_an_encounter_are_counted_by_state_and_not_mixed_with_another_encounter()
    {
        var w = await WorldAsync();
        AssertSuccess(await StartAsync(w.Doctor, w.E1, w.P1)); // 件数は、状態を戻せる受付でだけ返る
        async Task<string> LeftAsync()
        {
            var work = (await ReadAsync(await w.Doctor.GetAsync($"{Enc}/{w.E1}")))["openWork"]!.AsArray();
            return string.Join(",", work.Select(i => $"{(string)i!["kind"]!}/{(string)i["state"]!}={(int)i["count"]!}"));
        }

        // 同じ患者の別の受付の文書は数えない
        await NewDocAsync(w.Doctor, await SecondEncounterAsync(w.Q, w.P1), w.P1, w.Care);
        Assert.Equal("", await LeftAsync());

        var (doc, version) = await FinalPlanAsync(w);
        Assert.Equal("document/finalized=1", await LeftAsync());
        var plan = await PlanAsync(w);
        await NewDocAsync(w.DoctorB, w.E1, w.P1, w.Referral);
        Assert.Equal("document/draft=2,document/finalized=1", await LeftAsync());

        var correction = await CorrectAsync(w.Doctor, doc, version);
        Assert.Equal("document/draft=2,document/finalized=1", await LeftAsync());

        await DiscardDocAsync(w.Doctor, correction);
        await DiscardDocAsync(w.Doctor, plan);
        Assert.Equal("document/draft=1,document/finalized=1", await LeftAsync());

        await CancelDocAsync(w.Doctor, doc, version);
        Assert.Equal("document/draft=1", await LeftAsync());
    }

    /// <summary>
    /// 移行を、行のある DB に当てる。文書の行がある DB にもう一度当てても（アプリの起動のたびに起きる）どの行も変わらない。文書の表がまだなく、患者・受付・予診のある DB に当てると、
    /// 文書の表だけができ、ほかのモジュールの行は変わらない。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-330")]
    public async Task DOC01_the_migration_leaves_documents_and_the_rows_of_the_other_modules_unchanged()
    {
        var w = await WorldAsync();
        await PreinterviewAsync(w.Q, w.P1, w.E1, (Weight, "72.5"));
        await FinalPlanAsync(w);
        await PlanAsync(w);
        var owner = Root.Database.OwnerConnectionString;
        async Task<string> OthersAsync()
        {
            var parts = new List<string>();
            foreach (var table in new[] { "patients.patient", "reception.encounter", "records.preinterview_measurement" })
                parts.Add((string)(await ScalarAdminAsync($"SELECT string_agg(to_jsonb(x)::text, E'\\n' ORDER BY to_jsonb(x)::text) FROM {table} x WHERE x.tenant_id = @t", ("t", w.Tenant)))!);
            return string.Join("\n--\n", parts);
        }

        var (documents, others) = (await DocumentsFingerprintAsync(w.Tenant), await OthersAsync());
        await DocumentsModule.MigrateAsync(owner, Ct);
        Assert.Equal(documents, await DocumentsFingerprintAsync(w.Tenant));

        await ExecAdminAsync("DROP SCHEMA documents CASCADE");
        await DocumentsModule.MigrateAsync(owner, Ct);
        Assert.Equal(others, await OthersAsync());
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM documents.document"));
    }

    /// <summary>アプリの符号の一覧と、移行の CHECK の一覧が同じ（片方だけに足すと、保存が 500 になるか、取り込みで拒まれる）。差し込みの出所の種類は、ほかの列と組の CHECK なのでここでは照らさない。</summary>
    [Fact]
    [Trait("Req", "REQ-331")]
    public async Task DOC26_the_codes_of_the_application_are_the_codes_the_database_accepts()
    {
        async Task Same(string table, string column, IEnumerable<string> codes)
        {
            var checks = (string)(await ScalarAdminAsync("""
                SELECT string_agg(pg_get_constraintdef(c.oid), ' ') FROM pg_constraint c JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = ANY (c.conkey)
                WHERE c.contype = 'c' AND c.conrelid = @t::regclass AND a.attname = @c AND cardinality(c.conkey) = 1
                """, ("t", "documents." + table), ("c", column)))!;
            Assert.Equal(codes.Order(StringComparer.Ordinal),
                System.Text.RegularExpressions.Regex.Matches(checks, "'([a-z0-9_]+)'").Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));
        }

        await Same("template", "kind", DocumentKinds.All);
        await Same("template_field", "kind", FieldKinds.All);
        await Same("document_notice_ack", "kind", NoticeKinds.All);
    }
}
