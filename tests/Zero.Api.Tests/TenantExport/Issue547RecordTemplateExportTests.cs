using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.TenantExport;

/// <summary>記録のひな形の書き出し・取り込み（#547、docs/specs/record-templates.md 9節・15節の RT-13、tenant-export.md 28節）。</summary>
public sealed class Issue547RecordTemplateExportTests : TenantExportTestBase
{
    private const string TemplateFile = "records/record_template.ndjson";
    private const string ItemFile = "records/record_template_item.ndjson";
    private const string ChoiceFile = "records/record_template_choice.ndjson";

    private static JsonObject Body(string name, JsonArray items, bool active = true) => new()
    {
        ["requestId"] = Guid.NewGuid().ToString(), ["target"] = "physician_soap", ["name"] = name, ["displayOrder"] = 1, ["active"] = active, ["items"] = items,
    };

    private static JsonArray OneText() => new(new JsonObject { ["section"] = "subjective", ["kind"] = "text", ["body"] = "架空の定型文" });

    private static async Task CreatedAsync(Task<HttpResponseMessage> send)
    {
        using var response = await send;
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT13_the_largest_template_and_more_own_templates_than_the_limit_round_trip()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        // 上限いっぱいの形：50項目、選択肢20個、名前50文字、見出し40文字、選択肢30文字、文は合計10000文字。
        var items = new JsonArray();
        for (var i = 0; i < 5; i++) items.Add(new JsonObject { ["section"] = "subjective", ["kind"] = "text", ["body"] = new string('文', 2000) });
        items.Add(new JsonObject
        {
            ["section"] = "objective", ["kind"] = "choice", ["label"] = new string('見', 40), ["selection"] = "multiple",
            ["choices"] = new JsonArray(Enumerable.Range(10, 20).Select(n => (JsonNode)(new string('選', 28) + n)).ToArray()),
        });
        while (items.Count < 50) items.Add(new JsonObject { ["section"] = "plan", ["kind"] = "number", ["label"] = "架空の値", ["unit"] = "kg", ["decimalPlaces"] = 2 });
        await CreatedAsync(s.Setup.Physician.PostAsync("/api/record-templates", Body(new string('名', 50), items)));

        // 作成の口の上限（100）まで作り、残りは管理用の接続で足して101件を超える（取り込みは上限で拒まない）。
        for (var i = 0; i < 100 - 2; i++) await CreatedAsync(s.Setup.Physician.PostAsync("/api/record-templates", Body($"使わない型 {i}", OneText(), active: false)));
        using (var over = await s.Setup.Physician.PostAsync("/api/record-templates", Body("上限の次", OneText(), active: false)))
        {
            Assert.Equal(HttpStatusCode.Conflict, over.StatusCode);
            Assert.Contains("record-template-limit-reached", await over.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        }

        await CopyOneOwnTemplateAsync(s.Tenant.Id, s.Setup.PhysicianStaff.StaffId);
        Assert.True(await CountAsync(Root.Database, "SELECT count(*) FROM records.record_template WHERE tenant_id = @t AND owner_staff_id = @o",
            ("t", s.Tenant.Id), ("o", s.Setup.PhysicianStaff.StaffId)) > 100);

        var before = await SnapshotAsync(Root.Database, s.Tenant.Id);
        var (target, _) = await RoundTripAsync(s.Tenant);

        AssertSnapshotsEqual(before, await SnapshotAsync(target.Database, s.Tenant.Id));
    }

    private async Task CopyOneOwnTemplateAsync(Guid tenant, Guid owner)
    {
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("""
            WITH source AS (
              SELECT id FROM records.record_template WHERE tenant_id = @t AND owner_staff_id = @o AND NOT active ORDER BY name LIMIT 1),
            copy AS (
              INSERT INTO records.record_template (tenant_id, id, owner_staff_id, target, name, display_order, active, revision, created_at, created_by, updated_at, updated_by, create_request_id)
              SELECT t.tenant_id, gen_random_uuid(), t.owner_staff_id, t.target, extra.name, t.display_order, false, 1, t.created_at, t.created_by, t.updated_at, t.updated_by, gen_random_uuid()
              FROM records.record_template t JOIN source ON source.id = t.id CROSS JOIN (VALUES ('上限超え 1'), ('上限超え 2'), ('上限超え 3')) AS extra(name)
              WHERE t.tenant_id = @t
              RETURNING tenant_id, id, target)
            INSERT INTO records.record_template_item (tenant_id, template_id, item_no, target, section, kind, body)
            SELECT tenant_id, id, 1, target, 'subjective', 'text', '架空の定型文' FROM copy
            """, connection);
        command.Parameters.AddWithValue("t", tenant);
        command.Parameters.AddWithValue("o", owner);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Theory]
    [Trait("Req", "REQ-304")]
    [InlineData("missing_creator", "reference.missing")]
    [InlineData("tenant_template_by_a_clerk", "role.not_held_at_time")]
    [InlineData("choice_with_one_option", "records.template_invalid")]
    [InlineData("gap_in_item_numbers", "records.template_invalid")]
    [InlineData("invisible_character_in_name", "records.template_invalid")]
    [InlineData("only_the_owner_is_another_staff", "records.template_invalid")]
    [InlineData("only_the_updater_is_another_staff", "records.template_invalid")]
    [InlineData("duplicate_active_name", "value.duplicate")]
    [InlineData("choice_of_a_missing_item", "reference.missing")]
    public async Task RT13_import_refuses_each_tamper_and_writes_nothing(string tamper, string rule)
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        // 同じ持ち主・場所の使っているひな形を2つにする（名前の重なりの細工に使う）。
        await CreatedAsync(s.Setup.Physician.PostAsync("/api/record-templates", Body("私の2つ目の型", OneText())));
        var folder = Clone(await ExportOkAsync(s.Tenant));
        var file = Tamper(tamper, s, folder);
        var target = await NewTargetAsync();

        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit != 0, $"{tamper}：拒まれなかった");
        Assert.True(output.Contains($"規則 {rule} ", StringComparison.Ordinal), $"{tamper}：規則 {rule} で拒まれなかった（出力：{output}）");
        Assert.True(output.Contains(file, StringComparison.Ordinal), $"{tamper}：ファイル {file} が出ない（出力：{output}）");
        Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal);
        Assert.DoesNotContain("私の2つ目の型", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM records.record_template WHERE tenant_id = @t", ("t", s.Tenant.Id)));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", s.Tenant.Id)));
    }

    /// <summary>細工を当て、報告されるはずのファイルを返す。</summary>
    private static string Tamper(string tamper, Scenario s, string folder)
    {
        static bool IsOwn(JsonObject r) => r["ownerStaffId"] is not null;
        var clerk = s.Setup.ClerkStaffId.ToString();

        void Edit(string file, Func<JsonObject, bool> when, Action<JsonObject> edit) => Rewrite(folder, file, rows =>
        {
            var hit = rows.FirstOrDefault(when);
            Assert.NotNull(hit);
            edit(hit);
            return rows;
        });

        switch (tamper)
        {
            case "missing_creator":
                Edit(TemplateFile, r => !IsOwn(r), r => r["createdBy"] = Guid.NewGuid().ToString());
                return TemplateFile;
            case "tenant_template_by_a_clerk":
                Edit(TemplateFile, r => !IsOwn(r), r => r["createdBy"] = clerk);
                return TemplateFile;
            case "choice_with_one_option":
                Rewrite(folder, ChoiceFile, rows => rows.Where(r => (int)r["choiceNo"]! == 1).ToList());
                return TemplateFile; // 項目・選択肢の形の誤りは、そのひな形の行で報告する
            case "gap_in_item_numbers":
                Edit(ItemFile, r => (int)r["itemNo"]! == 3, r => r["itemNo"] = 4);
                return TemplateFile;
            case "invisible_character_in_name":
                Edit(TemplateFile, r => !IsOwn(r), r => r["name"] = "型\u200B");
                return TemplateFile;
            case "only_the_owner_is_another_staff":
                Edit(TemplateFile, IsOwn, r => r["ownerStaffId"] = s.AdminStaff2.StaffId.ToString());
                return TemplateFile;
            case "only_the_updater_is_another_staff":
                Edit(TemplateFile, IsOwn, r => r["updatedBy"] = s.AdminStaff2.StaffId.ToString());
                return TemplateFile;
            case "duplicate_active_name":
                var name = (string)RowsOf(folder, TemplateFile).First(IsOwn)["name"]!;
                Edit(TemplateFile, r => IsOwn(r) && (string?)r["name"] != name, r => r["name"] = name);
                return TemplateFile;
            case "choice_of_a_missing_item":
                Edit(ChoiceFile, _ => true, r => r["itemNo"] = 40);
                return ChoiceFile;
            default:
                throw new ArgumentOutOfRangeException(nameof(tamper));
        }
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT13_a_version_27_export_is_imported_as_having_no_templates()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = Clone(await ExportOkAsync(s.Tenant));
        Issue345FormatVersionTests.MakeVersion27(folder);
        var target = await NewTargetAsync();

        await ImportOkAsync(target, folder);

        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM records.record_template WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT13_an_older_version_that_still_has_template_files_is_refused()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = Clone(await ExportOkAsync(s.Tenant));
        Issue345FormatVersionTests.MakeVersion28(folder); // 版29で足したO欄への引用（#535）を先に除き、拒む理由がひな形のファイルだけになるようにする
        RewriteManifest(folder, m => m["formatVersion"] = 27);
        var target = await NewTargetAsync();

        var (exit, _) = await ImportAsync(target, folder);

        Assert.NotEqual(0, exit);
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM records.record_template WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }
}
