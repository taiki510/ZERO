using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantExport;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 記録の印刷の2つの表と、刷っただけの医師の既読を、医療機関の書き出し・取り込みの範囲に入れる（#550 の D。docs/specs/documents.md 7.4.4 の「書き出し」、13.1 の DOC-38）の受入試験。実装より先に qa が書いた。
/// 設計メモが決めていなくて推測した点：ファイルは records/表の名前.ndjson、項目は列の名前の camelCase（今の書き出しと同じ形）。
/// 取り込みの規則の符号は、既読のもの（orders.lab_result_ack_not_reviewer）のほかは決まっていないので、「規則 …」で拒まれること・何も書かれないこと・値と ID が出ないことを見る。符号は、実装の PR で決まったら照らしに足す。
/// 断った取り込みは、取り込み先に無効の医療機関を残すので、細工1つごとに新しい取り込み先を使う。
/// 形の版（1つ上げる・古い版は0件として読む・古い版を名乗ってファイルを持つものは拒む）は、版の番号が決まってから、既にある版の試験（TenantExport/Issue345FormatVersionTests）に足す。
/// </summary>
[Trait("Issue", "550")]
[Trait("Status", "Pending")]
[Trait("Req", "REQ-324")]
public sealed class Issue550RecordPrintExportTests : Issue550RecordPrintBase, IAsyncLifetime
{
    private const string Prints = "records/record_version_print.ndjson";
    private const string Links = "records/record_version_print_lab_link.ndjson";
    private const string Acks = "orders/lab_result_unlink_ack.ndjson";
    private const string NotReviewer = "orders.lab_result_ack_not_reviewer";
    private const string Unknown = "00000000-0000-4000-8000-000000000550";

    private static readonly string[] Tables =
    [
        "records.clinical_record", "records.record_version", "records.record_version_quotation", PrintTable, PrintLinkTable,
        "orders.lab_report", "orders.lab_result_link", "orders.lab_result_unlink", "orders.lab_result_review", "orders.lab_result_unlink_ack",
    ];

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

    // ---------- 部品（Issue550PrintExportTests と同じ形） ----------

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
        var parent = Directory.CreateTempSubdirectory("zero-export-550d-");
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

    private async Task ImportsUnchangedAsync(World w, string folder)
    {
        var target = await NewTargetAsync();
        var (exit, output) = await TenantExportTestBase.ImportAsync(target, folder);
        Assert.True(exit == 0, $"正しい書き出しが取り込めない：{output}");
        foreach (var table in Tables)
        {
            var sql = $"SELECT (to_jsonb(x) - 'tenant_id')::text FROM {table} x WHERE x.tenant_id = @t ORDER BY 1";
            var (expected, actual) = (await TextsAsync(Root.Database, sql, ("t", w.Tenant)), await TextsAsync(target.Database, sql, ("t", w.Tenant)));
            Assert.True(expected.SequenceEqual(actual), $"{table} の行が元と違う（元 {expected.Count} 行、取り込み先 {actual.Count} 行）");
        }
    }

    /// <summary>職種を変える。変更の日時は試験の固定の時計で、印刷は DB の now() で入るので、変更が刷った後に来るよう DB の今にそろえる（Issue550PrintExportTests と同じ）。</summary>
    private async Task ChangeRolesAsync(World w, string staffId, params Role[] roles)
    {
        await PutRolesAsync(w.Admin, Guid.Parse(staffId), "架空の理由：職種の変更", roles);
        await ExecAdminAsync("UPDATE access.staff_role_change SET changed_at = now() WHERE id = (SELECT max(id) FROM access.staff_role_change WHERE staff_id = @n)", ("n", Guid.Parse(staffId)));
    }

    // ---------- 往復：拒まないもの ----------

    /// <summary>
    /// 正しい操作の後にできる形を集め、全部が往復する：3種類の記録の印刷、刷った後の取消、取り消されたまま確かめて刷った印刷（結び付けの行がない。後で結び直されたものも）、
    /// 確認も指示もせず刷っただけの医師の既読（A を刷った医師と、残っている X だけを刷った医師。xUnlinkedLater は、後の1人の既読の後に X も取り消した形）、刷った後に管理者だけに変わった医師。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Hazard", "HZ-301")]
    [Trait("Hazard", "HZ-528")]
    public async Task DOC38_HZ301_prints_and_the_acknowledgements_of_doctors_who_only_printed_round_trip_unchanged(bool xUnlinkedLater)
    {
        var w = await WorldAsync(catalogDrugs: true);
        var ((c, idC), (e, idE), (f, idF)) = (await AnotherDoctorAsync(w, 71), await AnotherDoctorAsync(w, 72), await AnotherDoctorAsync(w, 73));
        var original = await WrittenAsync(w.Doctor, w.P1, w.E1, "架空の訴え");
        foreach (var version in new[] { original, await AddendumAsync(w.Doctor, original), await NutritionAsync(w) }) await RecordPrintOkAsync(c, version, "disclosure_request");
        var (a, x) = (await LabAsync(w.Q, "EX-A"), await LabAsync(w.Q, "EX-X"));
        var value = await ValueAsync(a);
        var (quotesA, quotesX) = (await QuotedAsync(w, w.Doctor, value), await QuotedAsync(w, w.Doctor, await ValueAsync(x)));
        await RecordPrintOkAsync(c, quotesA);
        await RecordPrintOkAsync(e, quotesX);
        await RecordPrintOkAsync(f, quotesA, "other");
        await UnlinkOkAsync(w.Q, a, w.P1);
        foreach (var doctor in new[] { c, e }) AssertSuccess(await UnlinkAckAsync(doctor, a, 1, w.P1));
        var without = await RecordPrintOkAsync(c, quotesA, unlinked: [await QuotationIdAsync(quotesA, value)]);
        await LinkAgainAsync(w, a, 2);
        if (xUnlinkedLater) await UnlinkOkAsync(w.Q, x, w.P1);
        await ChangeRolesAsync(w, idF, Role.Admin);

        var folder = await ExportOkAsync(w);

        // 場面に、確かめたい行がある
        Assert.Equal(7, RowsOf(folder, Prints).Count);
        Assert.Equal(3, RowsOf(folder, Links).Count);
        Assert.DoesNotContain(RowsOf(folder, Links), r => (string?)r["printId"] == (string)without["printId"]!);
        Assert.Contains(RowsOf(folder, Prints), r => (string?)r["printedBy"] == idF);
        Assert.Equal(new[] { idC, idE }.Order(StringComparer.Ordinal), RowsOf(folder, Acks).Select(r => (string)r["staffId"]!).Order(StringComparer.Ordinal));
        await ImportsUnchangedAsync(w, folder);
    }

    // ---------- 細工 ----------

    /// <summary>
    /// 1つの正しい書き出しを写しては1か所だけ直し、どれも拒まれて何も書かれないこと、最後に、直していない書き出しが入ること（止まった理由が細工であることの対照）。
    /// 場面：A は先に P1' に結び付いて取り消され（結び付け1）、P1 に結び直された（結び付け2。P1 への結び付けは取り消していない）。Z は P1 に結び付いて刷った後に取り消され、刷った医師 C が既読にした。X は刷った版が引用していない。
    /// </summary>
    [Fact]
    [Trait("Hazard", "HZ-301")]
    [Trait("Hazard", "HZ-528")]
    [Trait("Hazard", "HZ-583")]
    public async Task DOC38_HZ301_a_tampered_print_link_or_acknowledgement_is_refused_and_nothing_is_written()
    {
        var w = await WorldAsync(catalogDrugs: true);
        var b = await WorldAsync("kakuu-02", "架空第二クリニック", 50, catalogDrugs: true); // 同じ DB に実在する、別の医療機関
        var foreignReport = await LabAsync(b.Q, "TB-A");
        var foreignVersion = await QuotedAsync(b, b.Doctor, await ValueAsync(foreignReport));
        var foreignLink = await LinkIdAsync(foreignReport, 1);
        var ((c, idC), (_, idD)) = (await AnotherDoctorAsync(w, 71), await AnotherDoctorAsync(w, 72));
        var dietitian = (await StaffOfAsync(w.Q.S.Tenant, Role.Dietitian, 74)).Staff.StaffId.ToString();
        var laterDoctor = (await StaffOfAsync(w.Q.S.Tenant, Role.Nurse, 75)).Staff.StaffId.ToString();

        await ImportOkAsync(w.Clerk, Batch(TwoItems(w.Q.C, "TP-A", 1, collected: Yesterday(w.Q.C), reported: Yesterday(w.Q.C), viaOrder: false)));
        var a = await ReportIdAsync(w.Q.C, "TP-A");
        AssertSuccess(await LinkSeeingUnlinksAsync(w.Clerk, a, w.P2, await DemographicsVersionOfAsync(w.Clerk, w.P2), reviewer: w.Q.C.S.PhysicianStaff.StaffId, reason: "架空の理由：受付の控えと合った"));
        await UnlinkOkAsync(w.Q, a, w.P2);
        await LinkAgainAsync(w, a, 2);
        var (x, z) = (await LabAsync(w.Q, "TP-X"), await OtherSpecimenAsync(w, "TP-Z"));
        var version = await QuotedAsync(w, w.Doctor, await ValueAsync(a), await ValueAsync(z));
        var other = await WrittenAsync(w.Doctor, w.P1, w.E1, "架空の別の訴え");
        var theirs = await WrittenAsync(w.Doctor, w.P2, w.E2, "架空の別の患者の訴え");
        await RecordPrintOkAsync(c, version);
        await UnlinkOkAsync(w.Q, z, w.P1);
        AssertSuccess(await UnlinkAckAsync(c, z, 1, w.P1));
        await ChangeRolesAsync(w, laterDoctor, Role.Physician); // 今は医師だが、刷った時点では看護師だった
        var (linkOther, linkX, linkZ) = (await LinkIdAsync(a, 1), await LinkIdAsync(x, 1), await LinkIdAsync(z, 1));

        var folder = await ExportOkAsync(w);
        string[] secrets = [w.P1, w.P2, version.VersionId, version.RecordId, other.VersionId, theirs.VersionId, a, x, z, linkOther, linkX, linkZ, foreignLink, foreignReport, foreignVersion.VersionId, idC, idD, dietitian, laterDoctor, Unknown, "太郎", "TP-"];

        async Task Refused(string what, string file, Func<List<JsonObject>, List<JsonObject>> edit, string? rule = null)
        {
            var copy = CopyOf(folder);
            Rewrite(copy, file, edit);
            var target = await NewTargetAsync();
            var (exit, output) = await TenantExportTestBase.ImportAsync(target, copy);
            Assert.True(exit != 0, $"細工した書き出しが入った：{what}");
            Assert.True(output.Contains(rule is null ? "規則 " : $"規則 {rule} ", StringComparison.Ordinal), $"{what}：取り込みの規則で拒んでいない：{output}");
            Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal);
            foreach (var secret in secrets) Assert.False(output.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{what}：出力に値か ID が出た");
            foreach (var table in Tables.Append("patients.patient"))
                Assert.True((await TextsAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", w.Tenant))).Single() == "0", $"{what}：{table} に行が入った");
        }

        // その行の項目を替える
        static Func<List<JsonObject>, List<JsonObject>> Set(Func<JsonObject, bool> which, params (string Key, string Value)[] edits) => rows =>
        {
            var row = Assert.Single(rows, r => which(r));
            foreach (var (key, value) in edits)
            {
                Assert.True(row.ContainsKey(key), $"書き出しの行に {key} がない");
                row[key] = value;
            }

            return rows;
        };
        bool OfA(JsonObject r) => (string?)r["labReportId"] == a;
        static bool Any(JsonObject r) => true;

        // 結び付けの行
        await Refused("結び付けを、同じ報告の別の患者（P1'）へのものに", Links, Set(OfA, ("labLinkId", linkOther)));
        await Refused("結び付けを、同じ患者の別の報告のものに", Links, Set(OfA, ("labLinkId", linkX)));
        await Refused("報告と結び付けを、その版が引用していない報告のものに", Links, Set(OfA, ("labReportId", x), ("labLinkId", linkX)));
        await Refused("結び付けを、別の医療機関のものに", Links, Set(OfA, ("labLinkId", foreignLink)));
        await Refused("報告と結び付けを、別の医療機関のものに", Links, Set(OfA, ("labReportId", foreignReport), ("labLinkId", foreignLink)));
        await Refused("結び付けを、見つからないものに", Links, Set(OfA, ("labLinkId", Unknown)));
        await Refused("結び付けの行の患者を P1' に", Links, Set(OfA, ("patientId", w.P2)));
        await Refused("P1 への結び付けを取り消したことのない報告の行を落とす", Links, rows =>
        {
            Assert.Equal(1, rows.RemoveAll(r => OfA(r)));
            return rows;
        });
        await Refused("同じ印刷に、同じ報告の行を2つ", Links, rows => [.. rows, rows.Single(OfA).DeepClone().AsObject()]);
        // 印刷の行
        await Refused("刷った職員を、管理栄養士に", Prints, Set(Any, ("printedBy", dietitian)));
        await Refused("刷った職員を、その時点では看護師だった職員に", Prints, Set(Any, ("printedBy", laterDoctor)));
        await Refused("刷った職員を、管理者に", Prints, Set(Any, ("printedBy", w.Q.V.AdminStaff.StaffId.ToString())));
        await Refused("印刷の患者を P1' に", Prints, Set(Any, ("patientId", w.P2)));
        await Refused("印刷の版を、別の記録のものに", Prints, Set(Any, ("versionId", other.VersionId)));
        await Refused("印刷の版と記録を、別の患者のものに", Prints, Set(Any, ("versionId", theirs.VersionId), ("recordId", theirs.RecordId)));
        await Refused("印刷の版を、別の医療機関のものに", Prints, Set(Any, ("versionId", foreignVersion.VersionId), ("recordId", foreignVersion.RecordId)));
        await Refused("知らない目的", Prints, Set(Any, ("purpose", "handout")));
        // 既読：刷った医師のものは通り、関わりのない医師のものは拒む
        await Refused("既読の職員を、関わりのない医師に", Acks, Set(Any, ("staffId", idD)), NotReviewer);

        await ImportsUnchangedAsync(w, folder); // 対照
    }

    /// <summary>
    /// 既読の照らしを緩めすぎない：取り消されたまま確かめて刷った医師は、知らせの相手でない（既読の口も 403）。その医師の既読に書き換えた書き出しも拒む。
    /// </summary>
    [Fact]
    [Trait("Hazard", "HZ-528")]
    public async Task DOC38_HZ528_an_acknowledgement_rewritten_to_a_doctor_who_printed_only_while_the_link_was_removed_is_refused()
    {
        var w = await WorldAsync(catalogDrugs: true);
        var ((c, _), (d, idD)) = (await AnotherDoctorAsync(w, 71), await AnotherDoctorAsync(w, 72));
        var a = await LabAsync(w.Q, "TA-A");
        var value = await ValueAsync(a);
        var version = await QuotedAsync(w, w.Doctor, value);
        await RecordPrintOkAsync(c, version);
        await UnlinkOkAsync(w.Q, a, w.P1);
        AssertSuccess(await UnlinkAckAsync(c, a, 1, w.P1));
        await RecordPrintOkAsync(d, version, unlinked: [await QuotationIdAsync(version, value)]);
        var folder = await ExportOkAsync(w);
        await ImportsUnchangedAsync(w, folder); // 対照

        Rewrite(folder, Acks, rows =>
        {
            Assert.Single(rows)["staffId"] = idD;
            return rows;
        });
        var target = await NewTargetAsync();
        var (exit, output) = await TenantExportTestBase.ImportAsync(target, folder);

        Assert.True(exit != 0, "関わりのない医師の既読が入った");
        Assert.Contains($"規則 {NotReviewer} ", output, StringComparison.Ordinal);
        foreach (var table in Tables) Assert.Equal("0", (await TextsAsync(target.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", w.Tenant))).Single());
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Req", "NFR-015-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task DOC38_REQ703_the_export_of_one_clinic_has_no_print_of_the_other_clinic()
    {
        async Task<(World W, string[] Marks)> Seed(string code, string name, int slot)
        {
            var w = await WorldAsync(code, name, slot, catalogDrugs: true);
            var report = await LabAsync(w.Q, "ON-A");
            var version = await QuotedAsync(w, w.Doctor, await ValueAsync(report));
            return (w, [(string)(await RecordPrintOkAsync(w.Doctor, version))["printId"]!, version.VersionId, await LinkIdAsync(report, 1), w.Tenant.ToString()]);
        }

        var a = await Seed("kakuu-01", "架空第一クリニック", 0);
        var b = await Seed("kakuu-02", "架空第二クリニック", 50);
        var folder = await ExportOkAsync(a.W);
        Assert.Equal((1, 1), (RowsOf(folder, Prints).Count, RowsOf(folder, Links).Count));
        var raw = RawOf(folder);
        foreach (var own in a.Marks) Assert.Contains(own, raw, StringComparison.OrdinalIgnoreCase);
        foreach (var other in b.Marks) Assert.False(raw.Contains(other, StringComparison.OrdinalIgnoreCase), "別の医療機関の印刷の行か ID が、書き出しにある");
    }
}
