using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.TenantExport;
using Zero.Modules.Documents;
using static Zero.Api.Tests.TenantExport.TenantExportTestBase;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 文書の取り込みの規則（#550、docs/specs/documents.md 11節の X1〜X5・X7・X8）を、当たった規則の名前まで照らす実装の試験。
/// 受入テスト（Issue550ExportTests）が実装の PR に回した「要約値も作り直した細工」（E3）を含む。取り込み先に薬のマスターが要らないように、処方は差し込まない。
/// 前の作り方の text_schema の文は、作り方の版がまだ1つなので作れない。知らない番号を拒むことだけを確かめる。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550PortabilityRuleTests : Issue550Base, IAsyncLifetime
{
    private const string Unknown = "00000000-0000-4000-8000-000000000550";
    private const string LetterText = "架空の病名甲";

    private readonly List<DirectoryInfo> _directories = [];
    private readonly List<TargetSite> _targets = [];

    public new ValueTask InitializeAsync() => base.InitializeAsync();

    public new async ValueTask DisposeAsync()
    {
        foreach (var target in _targets) await target.DisposeAsync();
        foreach (var directory in _directories) directory.Delete(recursive: true);
        await base.DisposeAsync();
    }

    private sealed record Scene(World W, string Folder, string Letter, string LetterVersion, string Plan, Src Hba1c, Src Weight, Src Sbp, Src Dbp, Src OtherWeight, Src Disease);

    /// <summary>P1 の確定した紹介状（病名・検査結果・体重）と、P1 の療養計画書の下書き（HbA1c・体重・血圧）。P1' に予診だけ。</summary>
    private async Task<Scene> SeedAsync()
    {
        var q = await QSetupAsync("kakuu-01", "架空第一クリニック", 0);
        var w = new World(q, new MasterIds(Guid.Empty, Guid.Empty), await CreateTemplateOkAsync(q.V.Admin, "care_plan", "架空の療養計画書", CareFields(q)),
            await CreateTemplateOkAsync(q.V.Admin, "referral", "架空の紹介状", ReferralFields()));
        var pre = await PreinterviewAsync(q, w.P1, w.E1, [(Weight, "72.5"), (Sbp, "152"), (Dbp, "94")]);
        var other = await PreinterviewAsync(q, w.P2, w.E2, [(Weight, "87.3")]);
        var hba1c = await LabAsync(await ReviewedLabAsync(w, "SRC-1", 1, "7.45", "130"));
        var (weight, sbp, dbp) = (await PreAsync(pre, Weight), await PreAsync(pre, Sbp), await PreAsync(pre, Dbp));
        var (_, disease) = await DiseaseAsync(w, w.E1, w.P1, LetterText);
        var letter = await SaveDocAsync(w.Doctor, (await LetterAsync(w)).List("diseases", disease).List("labs", hba1c).List("measurements", weight));
        var version = await FinalizeDocAsync(w.Doctor, letter);
        var plan = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("hba1c", hba1c).Source("weight", weight).Source("bp", sbp, dbp.Id));

        var parent = Directory.CreateTempSubdirectory("zero-export-550r-");
        _directories.Add(parent);
        var folder = Path.Combine(parent.FullName, "out");
        var (exit, output) = await RunAsync(Root.Database, "", "--export-tenant", q.S.Tenant.Code, folder);
        Assert.True(exit == 0, output);
        return new Scene(w, folder, letter.Id, version, plan.Id, hba1c, weight, sbp, dbp, await PreAsync(other, Weight), disease);
    }

    private async Task<(int Exit, string Output, TargetSite Target)> ImportAsync(string folder)
    {
        var root = new ZeroApiFactory();
        await root.InitializeAsync();
        var target = new TargetSite(root, Clock);
        _targets.Add(target);
        var (migrated, log) = await RunAsync(root.Database, "", "--migrate");
        Assert.True(migrated == 0, log);
        var (exit, output) = await TenantExportTestBase.ImportAsync(target, folder);
        return (exit, output, target);
    }

    private static string FileOf(string table) => $"documents/{table}.ndjson";

    private static void Edit(string folder, string table, Func<JsonObject, bool> which, Action<JsonObject> edit) => Rewrite(folder, FileOf(table), rows =>
    {
        var hits = rows.Where(which).ToList();
        Assert.NotEmpty(hits);
        hits.ForEach(edit);
        return rows;
    });

    /// <summary>細工した版の要約値を、本物の計算（<see cref="DocumentContent.Hash"/>）で作り直す。</summary>
    internal static void Rehash(string folder, string version)
    {
        static Guid? Id(JsonNode? v) => v is null ? null : Guid.Parse((string)v!);
        static DateTimeOffset? At(JsonNode? v) => v is null ? null : DateTimeOffset.Parse((string)v!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        static DateOnly? On(JsonNode? v) => v is null ? null : DateOnly.Parse((string)v!, CultureInfo.InvariantCulture);
        List<JsonObject> Rows(string table) => [.. RowsOf(folder, FileOf(table)).Where(r => (string?)r["versionId"] == version)];
        var content = new ContentRows(
            [.. Rows("version_field").Select(r => new FieldRow((short)(int)r["fieldNo"]!, (string)r["kind"]!, (string?)r["text"], (string?)r["valueText"], (string?)r["value2Text"], On(r["valueDate"]),
                (bool?)r["checked"], Id(r["copiedFromVersionId"]), (short?)(int?)r["copiedFromFieldNo"]))],
            [.. Rows("version_choice").Select(r => new ChoiceRow((short)(int)r["fieldNo"]!, (string)r["kind"]!, (short)(int)r["choiceNo"]!, (bool)r["selected"]!))],
            [.. Rows("version_source").Select(r => new SourceRow(Id(r["id"])!.Value, (short)(int)r["fieldNo"]!, (string)r["fieldKind"]!, (short)(int)r["position"]!,
                new SourceCopy(new SourceRef((string)r["sourceKind"]!, Id(r["sourceId"])!.Value, Id(r["source2Id"])))
                {
                    PreinterviewVersionId = Id(r["preinterviewVersionId"]), LabReportId = Id(r["labReportId"]), LabLinkId = Id(r["labLinkId"]), LabResultVersion = (int?)r["labResultVersion"],
                    LabSourceId = Id(r["labSourceId"]), ItemCode = (string?)r["itemCode"], ItemName = (string?)r["itemName"], Value = (string?)r["valueText"], Value2 = (string?)r["value2Text"],
                    Unit = (string?)r["unit"], MeasuredAt = At(r["measuredAt"]), RecordedBy = Id(r["recordedBy"]), CollectedOn = On(r["collectedOn"]),
                    SourceVersionNumber = (int?)r["sourceVersionNumber"], SourceFinalizedAt = At(r["sourceFinalizedAt"]), Text = (string?)r["text"], TextSchema = (int?)r["textSchema"],
                }, At(r["insertedAt"])!.Value, Id(r["insertedBy"])!.Value, false))]);
        Edit(folder, "document_version", r => (string?)r["id"] == version, r =>
        {
            var row = new VersionRow(Id(r["id"])!.Value, Id(r["documentId"])!.Value, Id(r["patientId"])!.Value, (int)r["versionNumber"]!, Id(r["templateVersionId"])!.Value,
                (short)(int)r["draftAttemptNumber"]!, Id(r["finalizedBy"])!.Value, At(r["finalizedAt"])!.Value, (int)r["finalizedFromRevision"]!, Id(r["finalizeRequestId"])!.Value,
                (string?)r["correctionReason"], On(r["entryDate"]), (string?)r["planRoundKind"], (short?)(int?)r["planRoundNumber"], (int)r["patientDemographicsVersion"]!,
                Id(r["facilityProfileVersionId"]), (string)r["physicianName"]!, (int)r["contentSchema"]!);
            r["contentSha256"] = Convert.ToHexStringLower(DocumentContent.Hash(row, content));
        });
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-308")]
    public async Task DOC27_the_rebuilt_digest_of_an_untouched_version_is_the_stored_one_and_the_export_imports_with_every_row_equal()
    {
        var x = await SeedAsync();
        var before = (string?)RowsOf(x.Folder, FileOf("document_version")).Single()["contentSha256"];
        Rehash(x.Folder, x.LetterVersion);
        Assert.Equal(before, (string?)RowsOf(x.Folder, FileOf("document_version")).Single()["contentSha256"]);

        var (exit, output, target) = await ImportAsync(x.Folder);
        Assert.True(exit == 0, output);
        foreach (var table in TemplateTables.Concat(DocumentTables))
        {
            var sql = $"SELECT (to_jsonb(x) - 'tenant_id')::text FROM {table} x WHERE x.tenant_id = @t ORDER BY 1";
            Assert.Equal(await TextsAsync(Root.Database, sql, ("t", x.W.Tenant)), await TextsAsync(target.Database, sql, ("t", x.W.Tenant)));
        }
    }

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-308")]
    [InlineData("X1 文書の患者", "documents.encounter_patient")]
    [InlineData("X1 下書きの患者", "documents.document_patient")]
    [InlineData("X2 予診の値を別の患者のものに", "documents.source_not_of_patient")]
    [InlineData("X2 見つからない検査結果", "documents.source_not_of_patient")]
    [InlineData("X2 写しの値", "documents.source_copy")]
    [InlineData("X3 血圧の下に体重", "documents.blood_pressure_pair")]
    [InlineData("X4 体重の欄に検査結果", "documents.source_field")]
    [InlineData("X5 要約値も作り直した、版だけの文", "documents.version_content")]
    [InlineData("X5 要約値も作り直した、版と下書きの病名の写し", "documents.source_copy")]
    [InlineData("X5 要約値も作り直した、版と下書きの検査の値", "documents.source_copy")]
    [InlineData("X5 要約値だけ", "documents.content_sha256")]
    [InlineData("X7 写した元が見つからない", "documents.copied_from")]
    [InlineData("X8 見つからない基本情報の版", "documents.demographics_version")]
    [InlineData("知らない text_schema", "documents.text_schema_unknown")]
    [InlineData("X8 文書の文に見えない文字", "documents.text_characters")]
    [InlineData("X8 写しに見えない文字を足す", "documents.source_copy")]
    [InlineData("X8 写しに NUL", "documents.text_characters")]
    [InlineData("行の重なり：文書", "value.duplicate")]
    [InlineData("行の重なり：下書きの差し込み", "value.duplicate")]
    [InlineData("行の重なり：版の番号", "value.duplicate")]
    [InlineData("桁の範囲の外の試みの番号", "value.out_of_range")]
    public async Task DOC27_HZ308_a_tampered_row_is_refused_by_the_rule_that_guards_it_even_when_the_digest_was_rebuilt(string tamper, string rule)
    {
        var x = await SeedAsync();
        void Draft(Src source, Action<JsonObject> edit) => Edit(x.Folder, "draft_source", r => (string?)r["documentId"] == x.Plan && (string?)r["sourceId"] == source.Id, edit);
        void Letter(Src source, Action<JsonObject> edit)
        {
            Edit(x.Folder, "draft_source", r => (string?)r["documentId"] == x.Letter && (string?)r["sourceId"] == source.Id, edit);
            Edit(x.Folder, "version_source", r => (string?)r["versionId"] == x.LetterVersion && (string?)r["sourceId"] == source.Id, edit);
            Rehash(x.Folder, x.LetterVersion);
        }

        switch (tamper)
        {
            case "X1 文書の患者": Edit(x.Folder, "document", r => (string?)r["id"] == x.Plan, r => r["patientId"] = x.W.P2); break;
            case "X1 下書きの患者": Edit(x.Folder, "document_draft", r => (string?)r["documentId"] == x.Plan, r => r["patientId"] = x.W.P2); break;
            case "X2 予診の値を別の患者のものに": Draft(x.Weight, r => r["sourceId"] = x.OtherWeight.Id); break;
            case "X2 見つからない検査結果": Draft(x.Hba1c, r => r["sourceId"] = Unknown); break;
            case "X2 写しの値": Draft(x.Hba1c, r => r["valueText"] = "8.3"); break;
            case "X3 血圧の下に体重": Draft(x.Sbp, r => r["source2Id"] = x.Weight.Id); break;
            case "X4 体重の欄に検査結果": 
                // 同じ患者の、実在する検査結果の写しを、列ごとそっくり体重の欄に入れる（欄が受ける出所だけが違う）
                var lab = RowsOf(x.Folder, FileOf("draft_source")).Single(r => (string?)r["documentId"] == x.Plan && (string?)r["sourceId"] == x.Hba1c.Id);
                Draft(x.Weight, r => { foreach (var (key, value) in lab.Where(p => p.Key is not ("id" or "fieldNo"))) r[key] = value?.DeepClone(); });
                break;
            case "X5 要約値も作り直した、版だけの文":
                Edit(x.Folder, "version_field", r => (string?)r["versionId"] == x.LetterVersion && r["text"] is not null, r => r["text"] = "架空の書き換え");
                Rehash(x.Folder, x.LetterVersion);
                break;
            case "X5 要約値も作り直した、版と下書きの病名の写し": Letter(x.Disease, r => r["text"] = "架空の書き換え"); break;
            case "X5 要約値も作り直した、版と下書きの検査の値": Letter(x.Hba1c, r => r["valueText"] = "8.3"); break;
            case "X5 要約値だけ": Edit(x.Folder, "document_version", _ => true, r => r["contentSha256"] = new string('0', 64)); break;
            case "X7 写した元が見つからない":
                Edit(x.Folder, "draft_field", r => (string?)r["documentId"] == x.Plan && (string?)r["kind"] == "text" && r["text"] is not null, r => { r["copiedFromVersionId"] = Unknown; r["copiedFromFieldNo"] = 12; });
                break;
            case "X8 見つからない基本情報の版":
                Edit(x.Folder, "document_version", _ => true, r => r["patientDemographicsVersion"] = 900);
                Rehash(x.Folder, x.LetterVersion);
                break;
            case "X8 文書の文に見えない文字": Edit(x.Folder, "draft_field", r => (string?)r["documentId"] == x.Plan && r["text"] is not null, r => r["text"] = "架空の\u200B書き換え"); break;
            case "X8 写しに見えない文字を足す": Letter(x.Disease, r => r["text"] = LetterText + "\u200B"); break;
            case "X8 写しに NUL": Draft(x.Hba1c, r => r["itemName"] = "架空\0"); break;
            case "行の重なり：文書": Rewrite(x.Folder, FileOf("document"), rows => [.. rows, rows[0].DeepClone().AsObject()]); break;
            case "行の重なり：下書きの差し込み": Rewrite(x.Folder, FileOf("draft_source"), rows => [.. rows, rows[0].DeepClone().AsObject()]); break;
            case "行の重なり：版の番号":
                Rewrite(x.Folder, FileOf("document_version"), rows =>
                {
                    var twin = rows[0].DeepClone().AsObject();
                    twin["id"] = Unknown;
                    return [.. rows, twin];
                });
                break;
            case "桁の範囲の外の試みの番号": Edit(x.Folder, "document_draft", r => (string?)r["documentId"] == x.Plan, r => r["attemptNumber"] = 65537); break;
            default: Letter(x.Disease, r => r["textSchema"] = 900); break;
        }

        var (exit, output, target) = await ImportAsync(x.Folder);
        Assert.True(exit != 0, $"細工した書き出しが入った：{tamper}");
        Assert.Equal(rule, Assert.Single(Regex.Matches(output, @"規則 (\S+) ").Select(m => m.Groups[1].Value).Distinct()));
        foreach (var secret in new[] { x.W.P1, x.W.P2, x.Letter, x.Plan, x.Weight.Id, x.OtherWeight.Id, Unknown, LetterText, "架空の書き換え", "8.3", "65537" }) Assert.DoesNotContain(secret, IdentifierNoise.StripTimingFractions(output), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("0", (await TextsAsync(target.Database, "SELECT count(*) FROM documents.document")).Single());
    }

    /// <summary>書き出す列の一覧が、表の列（医療機関の ID を除く）のちょうど全部か。列を足したときに、書き出しから黙って落ちないようにする。</summary>
    [Fact]
    [Trait("Req", "REQ-331")]
    public async Task DOC27_the_exported_columns_are_exactly_the_columns_of_every_document_table()
    {
        foreach (var table in DocumentsPortableSection.Tables)
        {
            var columns = await TextsAsync(Root.Database, "SELECT column_name FROM information_schema.columns WHERE table_schema = 'documents' AND table_name = @n AND column_name <> 'tenant_id' ORDER BY 1", ("n", table.Name));
            Assert.Equal(columns.Order(StringComparer.Ordinal), table.Columns.Select(c => c.Column).Order(StringComparer.Ordinal));
        }

    }
}
