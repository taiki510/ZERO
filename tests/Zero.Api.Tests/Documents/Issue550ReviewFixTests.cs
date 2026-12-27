using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.TenantExport;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;
using Issue1244Support = Zero.Api.Tests.Records.Issue1244Support;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 実装の PR #1187 の最初のレビューの必須の指摘を守る試験（#550、docs/specs/documents.md 6.5・6.7・7.1・11節）：
/// 結び付け直した検査結果の取消の知らせ、下書きの読みと保存の重なり、出所の側が受け付ける見えない文字の入った写しの往復。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550ReviewFixTests : Issue550Base, IAsyncLifetime
{
    /// <summary>幅のない空白。処方の補足・測定の項目の名前・職員の氏名の入口は受け付け、文書の入口は拒む。</summary>
    private const string Invisible = "\u200B";

    private readonly List<DirectoryInfo> _directories = [];
    private readonly List<TargetSite> _targets = [];

    public new ValueTask InitializeAsync() => base.InitializeAsync();

    public new async ValueTask DisposeAsync()
    {
        foreach (var target in _targets) await target.DisposeAsync();
        foreach (var directory in _directories) directory.Delete(recursive: true);
        await base.DisposeAsync();
    }

    // ---------- 6.7：結び付けの取消の知らせ ----------

    /// <summary>その報告の取消の知らせ：結び付けの番号 → 添えた文書（ID と版の番号。下書きは「下書き」を付ける）。</summary>
    private static async Task<Dictionary<int, string[]>> NoticesOfReportAsync(World w, string report) =>
        Items(await PendingOkAsync(w.Doctor), "unlinkNotices").Where(n => (string)n["reportId"]! == report).ToDictionary(
            n => (int)n["linkNo"]!,
            n => n["documentVersions"]!.AsArray().Select(d => $"{(string)d!["documentId"]!}/{(int)d["versionNumber"]!}{((bool)d["draft"]! ? "/下書き" : "")}").Order(StringComparer.Ordinal).ToArray());

    private async Task RelinkAsync(World w, string report, string patient, int linkNo)
    {
        AssertSuccess(await LinkNoOrderAsync(w.Q.C, report, patient, expectedLinkNo: linkNo, reason: "結び直し（試験の理由）"));
        await ReviewCurrentOkAsync(w.Doctor, report, patient);
    }

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-589")]
    [Trait("Hazard", "HZ-528")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DOC17_HZ589_cancelling_the_link_made_again_to_the_same_patient_also_names_the_documents_filled_under_the_first_link(bool firstNoticeAcked)
    {
        var w = await WorldAsync();
        var report = await ReviewedLabAsync(w, "SRC-1");
        var value = await LabAsync(report);
        var plan = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", value));
        var version = await FinalizeDocAsync(w.Doctor, plan);
        var letter = await SaveDocAsync(w.Doctor, (await LetterAsync(w)).List("labs", value)); // 書きかけのまま

        await UnlinkOkAsync(w.Q, report, w.P1);
        string[] early = [.. new[] { $"{plan.Id}/1", $"{letter.Id}/1/下書き" }.Order(StringComparer.Ordinal)];
        Assert.Equal(early, (await NoticesOfReportAsync(w, report))[1]);
        if (firstNoticeAcked) AssertSuccess(await UnlinkAckAsync(w.Doctor, report, 1, w.P1));

        // 同じ患者へ結び付け直すと、前の結び付けのときに差し込んだ文書も渡せる状態に戻る
        await RelinkAsync(w, report, w.P1, 2);
        Assert.Null(BlockOf(VersionIn(DocRowIn(await PatientDocsAsync(w.Clerk, w.P1), plan.Id), version)));
        var later = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", value)); // 結び付け直した後に差し込んだ文書
        var laterVersion = await FinalizeDocAsync(w.Doctor, later);
        Assert.NotEmpty(laterVersion);

        await UnlinkOkAsync(w.Q, report, w.P1);

        var notices = await NoticesOfReportAsync(w, report);
        Assert.Equal([.. early.Append($"{later.Id}/1").Order(StringComparer.Ordinal)], notices[2]);
        Assert.Equal("document-source-changed", BlockOf(VersionIn(DocRowIn(await PatientDocsAsync(w.Clerk, w.P1), plan.Id), version)));

        // 1つ目の取消の知らせには、その後の結び付けの値を差し込んだ文書を混ぜない
        if (firstNoticeAcked) Assert.False(notices.ContainsKey(1));
        else Assert.Equal(early, notices[1]);
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-589")]
    [Trait("Hazard", "HZ-583")]
    public async Task DOC17_HZ589_a_report_moved_between_patients_names_only_the_documents_of_the_patient_whose_link_was_cancelled()
    {
        var w = await WorldAsync();
        var report = await ReviewedLabAsync(w, "SRC-1");
        var value = await LabAsync(report);
        var ours = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", value));
        await FinalizeDocAsync(w.Doctor, ours);
        await UnlinkOkAsync(w.Q, report, w.P1);
        await RelinkAsync(w, report, w.P2, 2);
        var theirs = await SaveDocAsync(w.Doctor, (await PlanAsync(w, null, w.E2, w.P2)).Source("hba1c", value));
        await FinalizeDocAsync(w.Doctor, theirs);
        await UnlinkOkAsync(w.Q, report, w.P2);

        var notices = await NoticesOfReportAsync(w, report);

        Assert.Equal([$"{ours.Id}/1"], notices[1]);
        Assert.Equal([$"{theirs.Id}/1"], notices[2]);
    }

    // ---------- 6.5・7.1：下書きの読みと保存の重なり ----------

    /// <summary>
    /// 読みを、下書きの中身を読んだ後（患者の表の手前）で待たせ、その間に同じ医師の保存を送る。応答の revision と中身は同じ保存のもので、その revision では、
    /// 見ていない中身を確定できない。読みが文書のロックを取らないと、中身は「甲」のまま revision だけが「乙」の保存のものになる。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-330")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-103")]
    public async Task DOC11_HZ103_a_draft_read_while_it_is_being_saved_returns_the_contents_and_the_revision_of_the_same_save()
    {
        var w = await WorldAsync();
        var doc = await PlanAsync(w, goal: "架空の目標甲");
        var before = doc.Revision;
        var body = SaveBodyOf((await LoadAsync(doc.Id)).Text("goal", "架空の目標乙"));

        await using var holder = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await holder.OpenAsync(Ct);
        await using var tx = await holder.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand("LOCK TABLE patients.patient IN ACCESS EXCLUSIVE MODE", holder, tx)) await command.ExecuteNonQueryAsync(Ct);
        async Task<long> WaitingAsync() => await CountAsync("SELECT count(*) FROM pg_stat_activity a WHERE a.datname = current_database() AND cardinality(pg_blocking_pids(a.pid)) > 0");

        var reading = Task.Run(() => w.Doctor.GetAsync(At(doc)), Ct);
        while (await WaitingAsync() == 0)
        {
            Assert.False(reading.IsCompleted, "読みが、患者の表の手前で待たなかった");
            await Task.Delay(10, Ct);
        }

        // 保存は、読みのロックを待つか、（ロックがなければ）読みの途中で終わる
        var saving = Task.Run(() => SaveRawAsync(w.Doctor, doc, body), Ct);
        while (!saving.IsCompleted && await WaitingAsync() < 2) await Task.Delay(10, Ct);
        await tx.RollbackAsync(Ct);

        var draft = (await ReadAsync(await reading))["draft"]!;
        AssertSuccess(await saving);
        var (revision, goal) = ((int)draft["revision"]!, (string)FieldIn(draft, "goal")["text"]!);
        Assert.Equal((before, "架空の目標甲"), (revision, goal));

        using var refused = await FinalizeRawAsync(w.Doctor, doc); // 読んだときの revision で確定する
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("draft-revision-conflict", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(0, await DocVersionsAsync(w));
        var now = (await GetDocAsync(w.Doctor, doc))["draft"]!;
        Assert.Equal((before + 1, "架空の目標乙"), ((int)now["revision"]!, (string)FieldIn(now, "goal")["text"]!));
    }

    // ---------- 11節：出所の側が受け付ける文字の入った写し ----------

    /// <summary>
    /// 処方の補足・測定の項目の名前・確定した医師の氏名に、文書の入口が拒む文字（幅のない空白・行の区切り）が入っていても、その書き出しは取り込める（DOC-27 の「拒まないもの」）。
    /// 拒むと、文書だけでなく医療機関の書き出しの全体を戻せなくなり、確定した版は直せないので取り除けない。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-315")]
    public async Task DOC27_HZ315_copies_with_invisible_characters_accepted_at_their_own_entrance_round_trip_unchanged()
    {
        var w = await WorldAsync(catalogDrugs: true);
        var item = w.Q.Items[Weight];
        // 項目の名前は #1244 で変えられなくなり、見えない文字も断るようになったので、その前にできた行を管理用の接続で作る
        await Issue1244Support.RenamedBefore1244Async(Root.Database, item, $"体{Invisible}重",
            Guid.Parse(await Issue1244Support.TextAsync(Root.Database, "SELECT changed_by FROM records.measurement_item_change WHERE item_id = @i AND revision = 1", ("i", Guid.Parse(item)))));
        await ExecAdminAsync("UPDATE access.user_account SET display_name = display_name || @z WHERE tenant_id = @t", ("z", $"{Invisible}架"), ("t", w.Tenant));
        var weight = await PreAsync(await PreinterviewAsync(w.Q, w.P1, w.E1, (Weight, "72.5")), Weight);
        var (rx, revision) = await CreateRxOkAsync(w.Doctor, w.E1, w.P1);
        revision = await SaveRxOkAsync(w.Doctor, rx, w.P1, w.E1, revision, Line(w.Drugs, 1, w.Tablet, Uniform("1.5"), Tid, "28", note: $"架空の{Invisible}補足\u2028つづき"));
        var prescription = new Src(RxSource, await FinalizeRxOkAsync(w.Doctor, rx, w.P1, w.E1, revision));
        var letter = (await LetterAsync(w)).List("drugs", prescription).List("measurements", weight);
        await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, letter));

        // 場面に、確かめたい文字がある
        async Task<long> WithAsync(string table, string column) => await CountAsync($"SELECT count(*) FROM documents.{table} WHERE strpos({column}, @z) > 0", ("z", Invisible));
        Assert.Equal((1, 1, 1, 1, 1), (await WithAsync("draft_source", "text"), await WithAsync("version_source", "text"), await WithAsync("draft_source", "item_name"),
            await WithAsync("version_source", "item_name"), await WithAsync("document_version", "physician_name")));

        var parent = Directory.CreateTempSubdirectory("zero-export-550f-");
        _directories.Add(parent);
        var folder = Path.Combine(parent.FullName, "out");
        var (exported, log) = await RunAsync(Root.Database, "", "--export-tenant", w.Q.S.Tenant.Code, folder);
        Assert.True(exported == 0, log);
        var root = new ZeroApiFactory();
        await root.InitializeAsync();
        var target = new TargetSite(root, Clock);
        _targets.Add(target);
        (var migrated, log) = await RunAsync(root.Database, "", "--migrate");
        Assert.True(migrated == 0, log);

        var (exit, output) = await TenantExportTestBase.ImportAsync(target, folder);

        Assert.True(exit == 0, $"正しい書き出しが取り込めない：{output}");
        foreach (var table in DocumentTables)
        {
            var sql = $"SELECT (to_jsonb(x) - 'tenant_id')::text FROM {table} x WHERE x.tenant_id = @t ORDER BY 1";
            Assert.Equal(await TextsAsync(Root.Database, sql, ("t", w.Tenant)), await TextsAsync(target.Database, sql, ("t", w.Tenant)));
        }
    }
}
