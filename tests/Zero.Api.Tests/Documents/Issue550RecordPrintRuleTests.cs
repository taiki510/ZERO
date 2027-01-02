using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 記録の版の印刷（#550 の D）の、実装で決めたことの試験。実装者が足した（受入試験は <see cref="Issue550RecordPrintTests"/> ほか）。
/// 受入試験が「確かめていない」と書いた所（同じ指示・違う採取日、取り込みの規則の符号、形の版）と、実装で足した振る舞い（残る報告を差し込んだ書きかけの文書、所有者の接続での書き換えの拒否）を確かめる。
/// </summary>
[Trait("Issue", "550")]
[Trait("Req", "REQ-324")]
public sealed class Issue550RecordPrintRuleTests : Issue550RecordPrintBase, IAsyncLifetime
{
    private const string Prints = "records/record_version_print.ndjson";
    private const string Links = "records/record_version_print_lab_link.ndjson";
    private const string Unknown = "00000000-0000-4000-8000-000000000550";

    private readonly List<DirectoryInfo> _directories = [];
    private readonly List<TargetSite> _targets = [];

    public new ValueTask InitializeAsync() => base.InitializeAsync();

    public new async ValueTask DisposeAsync()
    {
        foreach (var target in _targets) await target.DisposeAsync();
        foreach (var directory in _directories)
        {
            try { directory.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        await base.DisposeAsync();
    }

    // ---------- 疑いの取消 (b)：同じ指示・違う採取日 ----------

    /// <summary>報告のファイルの指示が同じなら、採取日が違っても同じ検体かもしれない（取り込みメモ 6.2.1）。指示も採取日も違えば当たらない（R18）。</summary>
    [Fact]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-596")]
    public async Task R14_HZ528_a_removed_report_of_the_same_order_but_another_collection_day_also_stops_the_print()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var order = Guid.NewGuid().ToString(); // ファイルの指示の識別子（この医療機関にない指示でも、2つの報告が同じ指示を指すことは分かる）
        async Task<string> OfOrderAsync(string accession, string collected)
        {
            await ImportOkAsync(w.Clerk, Batch([R(accession, order, "", w.Q.C.Today, reported: w.Today, collected: collected)]));
            var report = await ReportIdAsync(w.Q.C, accession);
            AssertSuccess(await LinkNoOrderAsync(w.Q.C, report, w.P1, reason: "架空の理由：採取日を確かめた"));
            return report;
        }

        var (a, x) = (await OfOrderAsync("SO-A", DaysFrom(w.Today, -1)), await OfOrderAsync("SO-X", w.Today));
        Assert.Equal(2, await CountAsync("SELECT count(DISTINCT collected_on) FROM orders.lab_report WHERE id = ANY(@r) AND order_ref_text = @o", ("r", new[] { Guid.Parse(a), Guid.Parse(x) }), ("o", order))); // 場面：同じ指示で、採取日が違う
        var value = await ValueAsync(x);
        var version = await QuotedAsync(w, w.Doctor, value);
        await UnlinkOkAsync(w.Q, a, w.P1);

        await StopsUnreviewedAsync(w, c, version, value);
        Assert.Equal(("current", true), await QuoteStateAsync(c, version, value));
        await ReviewCurrentOkAsync(w.DoctorB, x, w.P1);
        Assert.Empty(StatesOf(await RecordPrintOkAsync(c, version)));
        AssertOnlyPrinted(await NoticeOkAsync(c, a));
    }

    // ---------- 取消の知らせ ----------

    /// <summary>
    /// 残っている報告を差し込んだ書きかけの文書も、remaining[].documentVersions[] に出す。残る側は結び付けが生きていて、文書の確定が止まらず、書き手に「取り消された」の印も出ないため。
    /// </summary>
    [Fact]
    [Trait("Hazard", "HZ-589")]
    public async Task HZ589_a_draft_document_with_the_resend_is_listed_at_the_side_of_the_resend()
    {
        var w = await WorldAsync();
        var (a, x) = (await LabAsync(w.Q, "DR-A"), await LabAsync(w.Q, "DR-X"));
        await ReviewCurrentOkAsync(w.DoctorB, x, w.P1);
        var doc = await PlanAsync(w);
        doc.Source("hba1c", await LabAsync(x));
        doc = await SaveDocAsync(w.Doctor, doc);
        await UnlinkOkAsync(w.Q, a, w.P1);

        var notice = await NoticeOkAsync(w.DoctorB, a);
        Assert.Empty(notice["documentVersions"]!.AsArray());
        var row = Assert.Single(RemainingOf(notice, x)["documentVersions"]!.AsArray())!;
        Assert.Equal((doc.Id, false, (string?)null), ((string)row["documentId"]!, (bool)row["handedOver"]!, (string?)row["versionId"]));
    }

    /// <summary>足した項目は、対応の一覧のどの範囲（自分の役・自分が指示したもの・すべて）にも出ない。対応の一覧に X の行が出ていることも確かめる。</summary>
    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-600")]
    public async Task HZ600_the_added_items_are_in_no_scope_of_the_follow_up_list()
    {
        var w = await WorldAsync();
        var (c, _) = await AnotherDoctorAsync(w, 71);
        var (a, x) = (await LabAsync(w.Q, "FL-A"), await LabAsync(w.Q, "FL-X"));
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(a), await ValueAsync(x));
        await RecordPrintOkAsync(c, version);
        await ReviewAndInstructAsync(w, c, x);
        await UnlinkOkAsync(w.Q, a, w.P1);
        string[] added = ["recordVersions", "documentVersions", "myInvolvement", "myLastPrintedOn", version.VersionId, version.RecordId];
        var notices = (await PendingOkAsync(c)).ToJsonString();
        foreach (var word in added) Assert.Contains(word, notices, StringComparison.OrdinalIgnoreCase); // 対照

        foreach (var (role, browser, scope) in new[] { ("医師", c, "instructed"), ("医師", c, "all"), ("看護師", w.Nurse, "role"), ("看護師", w.Nurse, "all") })
        {
            using var response = await browser.GetAsync($"/api/lab-followups?scope={scope}");
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK && raw.Contains(x, StringComparison.OrdinalIgnoreCase), $"{role} の {scope} に X の対応がない（場面の誤り）：{(int)response.StatusCode}");
            foreach (var word in added) Assert.False(raw.Contains(word, StringComparison.OrdinalIgnoreCase), $"{role} の {scope} に {word} が出た");
        }
    }

    /// <summary>印刷の窓のための「登録が変わった項目」は、刷れる職員（医師）の版の読みにだけある。ほかの職員の応答には項目ごと入れない（24節の3）。</summary>
    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-600")]
    public async Task DOC32_REQ701_only_a_physician_reads_that_the_registration_changed()
    {
        var w = await WorldAsync();
        var version = await WrittenAsync(w.Doctor, w.P1, w.E1, "架空の訴え");
        await ChangePatientAsync(w, "架空　花太郎");
        Assert.Equal(["name"], (await ReadVersionAsync(w.Doctor, version))["patientDemographicsChanged"]!.AsArray().Select(x => (string)x!)); // 対照
        foreach (var browser in new[] { w.Nurse, w.Dietitian })
        {
            using var response = await browser.GetAsync($"{version.Api}/{version.RecordId}/versions/{version.VersionId}");
            var raw = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK && raw.Contains(version.VersionId, StringComparison.OrdinalIgnoreCase), $"版の読みが {(int)response.StatusCode}");
            Assert.DoesNotContain("patientDemographicsChanged", raw, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>紙の患者番号も、画面と同じく7桁にそろえる（patients-ui.md 4.1。診察券の番号と見比べるときに、桁の違いで迷わない）。</summary>
    [Fact]
    [Trait("Hazard", "HZ-001")]
    public async Task DOC28_HZ001_the_patient_number_on_the_paper_has_seven_digits_as_on_the_screens()
    {
        var w = await WorldAsync();
        var paper = await RecordPrintOkAsync(w.Doctor, await WrittenAsync(w.Doctor, w.P1, w.E1, "架空の訴え"));
        Assert.All(PagesOf(paper), page => Assert.Equal("患者番号 " + w.Q.C.N1.PadLeft(7, '0'), (string)page["referenceText"]!));
        Assert.True(w.Q.C.N1.Length < 7, "場面の誤り：番号が7桁より短くない");
    }

    // ---------- DB ----------

    /// <summary>所有者の接続でも、CHECK を満たす値の書き換え・削除・切り詰めを、追記だけのトリガー（ZR003）が拒む。</summary>
    [Fact]
    [Trait("Hazard", "HZ-528")]
    public async Task DOC38_HZ528_even_the_owner_cannot_change_or_remove_the_rows()
    {
        var w = await WorldAsync();
        await RecordPrintOkAsync(w.Doctor, await QuotedAsync(w, w.Doctor, await ValueAsync(await LabAsync(w.Q, "OW-A"))));
        await using var connection = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task<string?> StateAsync(string sql)
        {
            await tx.SaveAsync("s", Ct);
            try
            {
                await using var command = new NpgsqlCommand(sql, connection, tx);
                await command.ExecuteNonQueryAsync(Ct);
                return null;
            }
            catch (PostgresException ex)
            {
                return ex.SqlState;
            }
            finally
            {
                await tx.RollbackAsync("s", Ct);
            }
        }

        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", w.Tenant.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        foreach (var (table, change) in new[] { (PrintTable, "purpose = 'other'"), (PrintLinkTable, "lab_link_id = gen_random_uuid()") })
        {
            Assert.Equal("ZR003", await StateAsync($"UPDATE {table} SET {change}"));
            Assert.Equal("ZR003", await StateAsync($"DELETE FROM {table}"));
            Assert.Equal("ZR003", await StateAsync($"TRUNCATE {table} CASCADE"));
        }
    }

    // ---------- 書き出し・取り込み ----------

    private async Task<TargetSite> NewTargetAsync()
    {
        var root = new ZeroApiFactory();
        await root.InitializeAsync();
        var target = new TargetSite(root, Clock);
        _targets.Add(target);
        var (exit, output) = await TenantExportTestBase.RunAsync(root.Database, "", "--migrate");
        Assert.True(exit == 0, output);
        return target;
    }

    private string NewFolder()
    {
        var parent = Directory.CreateTempSubdirectory("zero-export-550d2-");
        _directories.Add(parent);
        return Path.Combine(parent.FullName, "out");
    }

    private async Task<string> ExportOkAsync(World w)
    {
        var folder = NewFolder();
        var (exit, output) = await TenantExportTestBase.RunAsync(Root.Database, "", "--export-tenant", w.Q.S.Tenant.Code, folder);
        Assert.True(exit == 0, output);
        return folder;
    }

    private string CopyOf(string folder)
    {
        var copy = NewFolder();
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(copy, Path.GetRelativePath(folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            System.IO.File.Copy(file, to);
        }

        return copy;
    }

    /// <summary>取り込みの規則を、名指した符号で拒む（別の規則で偶然に止まっていないこと）。何も書かれず、出力に細工した行の ID も、書き込んだ値も出ない。</summary>
    [Fact]
    [Trait("Hazard", "HZ-301")]
    [Trait("Hazard", "HZ-528")]
    public async Task DOC38_HZ301_each_tampering_of_a_print_is_refused_by_its_own_rule()
    {
        var w = await WorldAsync(catalogDrugs: true);
        var (a, x) = (await LabAsync(w.Q, "RU-A"), await OtherSpecimenAsync(w, "RU-X"));
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(a));
        var other = await WrittenAsync(w.Doctor, w.P1, w.E1, "架空の別の訴え");
        var printed = await RecordPrintOkAsync(w.Doctor, version);
        var linkX = await LinkIdAsync(x, 1);
        string[] readers = [(await StaffOfAsync(w.Q.S.Tenant, Role.Nurse, 76)).Staff.StaffId.ToString(), (await StaffOfAsync(w.Q.S.Tenant, Role.Dietitian, 77)).Staff.StaffId.ToString()];
        var folder = await ExportOkAsync(w);
        string[] hidden = [w.P1, w.P2, version.VersionId, other.VersionId, (string)printed["printId"]!, a, x, linkX, w.DoctorId, Unknown, "handout", "太郎", .. readers];

        async Task Refused(string rule, string field, string file, Func<List<JsonObject>, List<JsonObject>> edit)
        {
            var copy = CopyOf(folder);
            Rewrite(copy, file, edit);
            var target = await NewTargetAsync();
            var (exit, output) = await TenantExportTestBase.ImportAsync(target, copy);
            Assert.True(exit != 0, $"細工した書き出しが入った：{rule}（{field}）");
            Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal) && output.Contains(field, StringComparison.Ordinal) && output.Contains(file, StringComparison.Ordinal),
                $"{rule}（{file} の {field}）で拒んでいない：{output}");
            foreach (var value in hidden) Assert.False(output.Contains(value, StringComparison.OrdinalIgnoreCase), $"{rule}：出力に値か ID が出た");
            Assert.Equal("0", (await TextsAsync(target.Database, "SELECT count(*) FROM records.clinical_record WHERE tenant_id = @t", ("t", w.Tenant))).Single());
        }

        static Func<List<JsonObject>, List<JsonObject>> Set(params (string Key, JsonNode Value)[] edits) => rows =>
        {
            foreach (var (key, value) in edits) Assert.Single(rows)[key] = value.DeepClone();
            return rows;
        };

        static List<JsonObject> Twice(List<JsonObject> rows) => [.. rows, rows[0].DeepClone().AsObject()];

        // 印刷の行（Records の取り込み）
        await Refused("value.duplicate", "id", Prints, Twice);
        await Refused("reference.missing", "versionId", Prints, Set(("versionId", Unknown)));
        await Refused("reference.missing", "versionId", Prints, Set(("versionId", other.VersionId))); // 記録と合わない版
        await Refused("reference.patient_mismatch", "patientId", Prints, Set(("patientId", w.P2)));
        await Refused("value.invalid", "purpose", Prints, Set(("purpose", "handout")));
        await Refused("value.out_of_range", "pageCount", Prints, Set(("pageCount", 0)));
        await Refused("value.out_of_range", "layoutVersion", Prints, Set(("layoutVersion", 0)));
        await Refused("role.not_held_at_time", "printedBy", Prints, Set(("printedBy", w.Q.V.AdminStaff.StaffId.ToString())));
        foreach (var reader in readers) await Refused("role.not_held_at_time", "printedBy", Prints, Set(("printedBy", reader))); // 版を画面で読める職員でも、刷れない（操作 record.version.print）

        // 結び付けの行
        await Refused("reference.missing", "printId", Links, Set(("printId", Unknown)));
        await Refused("reference.patient_mismatch", "patientId", Links, Set(("patientId", w.P2)));
        await Refused("value.duplicate", "labReportId", Links, Twice);
        await Refused("records.print_link_not_quoted", "labReportId", Links, Set(("labReportId", x), ("labLinkId", linkX)));
        await Refused("reference.missing", "labLinkId", Links, Set(("labLinkId", Unknown)));
        await Refused("orders.record_print_link_mismatch", "labLinkId", Links, Set(("labLinkId", linkX)));
        var missing = CopyOf(folder);
        Rewrite(missing, Links, _ => []);
        var empty = await NewTargetAsync();
        var (refused, message) = await TenantExportTestBase.ImportAsync(empty, missing);
        Assert.True(refused != 0 && message.Contains("規則 orders.record_print_link_missing ", StringComparison.Ordinal), message);

        // 対照：直していない書き出しは入る
        var (ok, all) = await TenantExportTestBase.ImportAsync(await NewTargetAsync(), folder);
        Assert.True(ok == 0, all);
    }

    /// <summary>形の版36（記録の印刷より前）の書き出しは、印刷0件として入る。版36を名乗って印刷のファイルを持つものは拒む。</summary>
    [Fact]
    [Trait("Hazard", "HZ-301")]
    public async Task DOC38_HZ301_a_version_36_export_is_read_without_prints_and_one_claiming_36_with_the_files_is_refused()
    {
        var w = await WorldAsync(catalogDrugs: true);
        await RecordPrintOkAsync(w.Doctor, await QuotedAsync(w, w.Doctor, await ValueAsync(await LabAsync(w.Q, "OV-A"))));
        var folder = await ExportOkAsync(w);
        Assert.Equal((40, 1, 1), ((int)ManifestOf(folder)["formatVersion"]!, RowsOf(folder, Prints).Count, RowsOf(folder, Links).Count));

        var old = CopyOf(folder);
        Issue345FormatVersionTests.MakeVersion36(old);
        var target = await NewTargetAsync();
        var (exit, output) = await TenantExportTestBase.ImportAsync(target, old);
        Assert.True(exit == 0, output);
        async Task<string> CountedAsync(TargetSite site, string table) => (await TextsAsync(site.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", w.Tenant))).Single();
        Assert.Equal(("1", "0", "0"), (await CountedAsync(target, "records.record_version"), await CountedAsync(target, PrintTable), await CountedAsync(target, PrintLinkTable)));

        RewriteManifest(folder, m => m["formatVersion"] = 36);
        var refused = await NewTargetAsync();
        Assert.NotEqual(0, (await TenantExportTestBase.ImportAsync(refused, folder)).Exit);
        Assert.Equal("0", await CountedAsync(refused, "records.record_version"));
    }
}
