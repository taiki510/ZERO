using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Records;

/// <summary>記録のひな形の API（#547、docs/specs/record-templates.md 7〜9節・15節の RT-01〜07・10・12・14）。</summary>
public sealed class Issue547RecordTemplateTests : RecordsTestBase
{
    private const string Own = "/api/record-templates";
    private const string Admin = "/api/admin/record-templates";
    private static readonly string[] NurseOnlyRole = ["nurse"];

    private sealed record World(Setup S, Browser Physician, Browser Physician2, Browser Nurse, Browser Dietitian, Browser Clerk, Browser AdminUser);

    private async Task<World> WorldAsync()
    {
        var s = await SetUpReceptionAsync();
        var (physician2, _) = await LoginStaffAsync(s.Tenant, "test-user-12", "架空 医師二", Role.Physician);
        var (nurse, _) = await LoginStaffAsync(s.Tenant, "test-user-21", "架空 看護一", Role.Nurse);
        var (dietitian, _) = await LoginStaffAsync(s.Tenant, "test-user-31", "架空 栄養一", Role.Dietitian);
        var (admin, _) = await LoginStaffAsync(s.Tenant, "test-user-41", "架空 管理一", Role.Admin);
        return new World(s, s.Physician, physician2, nurse, dietitian, s.Clerk, admin);
    }

    private static JsonObject Text(string body = "架空の定型文", string section = "subjective") => new() { ["section"] = section, ["kind"] = "text", ["body"] = body };

    private static JsonObject Choice(string label = "架空の喫煙", string selection = "single", string section = "subjective", params string[] choices) => new()
    {
        ["section"] = section,
        ["kind"] = "choice",
        ["label"] = label,
        ["selection"] = selection,
        ["choices"] = new JsonArray((choices.Length == 0 ? ["吸わない", "吸う"] : choices).Select(c => (JsonNode)c).ToArray()),
    };

    private static JsonObject Number(string label = "架空の歩数", string unit = "{steps}/d", int places = 0, string section = "objective") => new()
    {
        ["section"] = section,
        ["kind"] = "number",
        ["label"] = label,
        ["unit"] = unit,
        ["decimalPlaces"] = places,
    };

    private static JsonObject Body(string name, string target = "physician_soap", Guid? requestId = null, bool active = true, int order = 1, params JsonObject[] items) => new()
    {
        ["requestId"] = (requestId ?? Guid.NewGuid()).ToString(),
        ["target"] = target,
        ["name"] = name,
        ["displayOrder"] = order,
        ["active"] = active,
        ["items"] = new JsonArray((items.Length == 0 ? [Text()] : items).Select(i => (JsonNode)i.DeepClone()).ToArray()),
    };

    private static JsonObject Replace(string name, int expectedRevision, bool active = true, params JsonObject[] items) => new()
    {
        ["name"] = name,
        ["displayOrder"] = 2,
        ["active"] = active,
        ["expectedRevision"] = expectedRevision,
        ["items"] = new JsonArray((items.Length == 0 ? [Text("置き換えた本文")] : items).Select(i => (JsonNode)i.DeepClone()).ToArray()),
    };

    private static async Task<string> CreateTemplateOkAsync(Browser browser, string url, JsonObject body)
    {
        var response = await browser.PostAsync(url, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (string)(await JsonOf(response))!["templateId"]!;
    }

    private static Task<HttpResponseMessage> PutAsync(Browser browser, string url, JsonObject body) => browser.SendAsync(HttpMethod.Put, url, body);

    private static async Task<List<string>> NamesAsync(Browser browser, string query)
    {
        var response = await browser.GetAsync($"{Own}?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!["templates"]!.AsArray().Select(t => (string)t!["name"]!).ToList();
    }

    private async Task<long> CountAdminAsync(string sql, params (string, object)[] parameters) =>
        Convert.ToInt64(await ScalarAdminAsync(sql, parameters), CultureInfo.InvariantCulture);

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT05_targets_require_the_operation_of_the_place_and_clerk_is_refused()
    {
        var w = await WorldAsync();
        var (soap, nutrition, preinterview) = ("physician_soap", "nutrition_guidance", "preinterview_interview");

        await CreateTemplateOkAsync(w.Physician, Own, Body("医師の型", soap));
        await CreateTemplateOkAsync(w.Physician, Own, Body("医師の問診型", preinterview, items: Text(section: "interview")));
        await CreateTemplateOkAsync(w.Dietitian, Own, Body("栄養士の型", nutrition));
        await CreateTemplateOkAsync(w.Nurse, Own, Body("看護の型", preinterview, items: Text(section: "interview")));

        foreach (var (browser, target) in new[] { (w.Nurse, soap), (w.Dietitian, soap), (w.Physician, nutrition), (w.Dietitian, preinterview) })
        {
            var section = target == preinterview ? "interview" : "subjective";
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync(Own, Body("拒まれる型", target, items: Text(section: section)))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync($"{Own}?target={target}")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await w.Clerk.GetAsync($"{Own}?target={soap}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await w.Clerk.PostAsync(Own, Body("事務の型"))).StatusCode);
        Assert.Equal(4, await CountAdminAsync("SELECT count(*) FROM records.record_template"));
        Assert.True(await CountAdminAsync("SELECT count(*) FROM access.authorization_denial") >= 10, "拒否の記録が残っていない");
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT05_reading_by_id_requires_the_operation_of_the_place_and_the_denial_is_recorded()
    {
        var w = await WorldAsync();
        var soap = await CreateTemplateOkAsync(w.AdminUser, Admin, Body("共通の医師の型"));
        var nutrition = await CreateTemplateOkAsync(w.AdminUser, Admin, Body("共通の栄養の型", "nutrition_guidance"));

        foreach (var (browser, id) in new[] { (w.Nurse, soap), (w.Dietitian, soap), (w.Physician, nutrition) })
        {
            var denials = await CountAdminAsync("SELECT count(*) FROM access.authorization_denial");
            var response = await browser.GetAsync($"{Own}/{id}");

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain("共通の", await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal(denials + 1, await CountAdminAsync("SELECT count(*) FROM access.authorization_denial"));
        }
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT05_own_template_is_not_read_or_replaced_after_the_role_of_the_place_is_removed()
    {
        var w = await WorldAsync();
        var (former, formerStaff) = await LoginStaffAsync(w.S.Tenant, "test-user-71", "架空 元医師", Role.Physician);
        var id = await CreateTemplateOkAsync(former, Own, Body("元の医師の型"));

        using var changed = await w.AdminUser.SendAsync(
            HttpMethod.Put, $"/api/admin/staff/{formerStaff.StaffId}/roles", new { roles = NurseOnlyRole, reason = "架空の理由：職種の変更", rolesRevision = await AllowSelfApprovalAndReadRolesRevisionAsync(w.AdminUser, formerStaff.StaffId) });
        Assert.True(changed.IsSuccessStatusCode, $"職種の変更が {(int)changed.StatusCode}");

        Assert.Equal(HttpStatusCode.Forbidden, (await former.GetAsync($"{Own}/{id}")).StatusCode);
        var denials = await CountAdminAsync("SELECT count(*) FROM access.authorization_denial");
        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(former, $"{Own}/{id}", Replace("職種を外した後", 1))).StatusCode);
        Assert.Equal(denials + 1, await CountAdminAsync("SELECT count(*) FROM access.authorization_denial"));
        Assert.Equal(1, await CountAdminAsync("SELECT count(*) FROM records.record_template WHERE name = '元の医師の型' AND revision = 1"));
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT04_every_unit_of_the_closed_list_can_be_saved()
    {
        var w = await WorldAsync();
        string[] units =
        [
            "mm[Hg]", "/min", "Cel", "cm", "kg", "%", "mg/dL",
            "/d", "{steps}/d", "min/d", "h/d", "{cigarettes}/d", "/wk", "d/wk", "a", "kcal/d", "g/d",
        ];

        var id = await CreateTemplateOkAsync(w.Physician, Own, Body("単位の型", items: units.Select(u => Number(unit: u)).ToArray()));

        var read = (await JsonOf(await w.Physician.GetAsync($"{Own}/{id}")))!["items"]!.AsArray();
        Assert.Equal(units, read.Select(i => (string)i!["unit"]!));
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT01_admin_and_physician_templates_of_all_three_kinds_are_read_back_as_written()
    {
        var w = await WorldAsync();
        var items = new[] { Text("一行目\n二行目"), Choice(selection: "multiple", choices: ["口渇", "多尿", "なし"]), Number("架空の体重", "kg", 1) };

        foreach (var (writer, url, reader) in new[] { (w.AdminUser, Admin, w.AdminUser), (w.Physician, Own, w.Physician) })
        {
            var id = await CreateTemplateOkAsync(writer, url, Body("三つの型", items: items));
            var read = (await JsonOf(await reader.GetAsync($"{url}/{id}")))!["items"]!.AsArray();
            Assert.Equal(["text", "choice", "number"], read.Select(i => (string)i!["kind"]!));
            Assert.Equal("一行目\n二行目", (string)read[0]!["body"]!);
            Assert.Equal(["口渇", "多尿", "なし"], read[1]!["choices"]!.AsArray().Select(c => (string)c!));
            Assert.Equal(("kg", 1), ((string)read[2]!["unit"]!, (int)read[2]!["decimalPlaces"]!));
        }
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT06_the_same_request_id_on_the_other_door_is_409_and_simultaneous_sends_make_one()
    {
        var w = await WorldAsync();
        var (both, _) = await LoginStaffAsync(w.S.Tenant, "test-user-61", "架空 兼任一", Role.Admin, Role.Physician);
        var requestId = Guid.NewGuid();
        await CreateTemplateOkAsync(both, Own, Body("二つの口", requestId: requestId));

        var other = await both.PostAsync(Admin, Body("二つの口", requestId: requestId));

        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        Assert.Equal("urn:zero:problem:request-id-reused", await ProblemTypeAsync(other));

        // 同じ requestId で使う場所だけが違うのも 409。
        var (dual, _) = await LoginStaffAsync(w.S.Tenant, "test-user-62", "架空 兼任二", Role.Physician, Role.Dietitian);
        var targetRequest = Guid.NewGuid();
        await CreateTemplateOkAsync(dual, Own, Body("場所の型", requestId: targetRequest));
        var otherTarget = await dual.PostAsync(Own, Body("場所の型", "nutrition_guidance", requestId: targetRequest));
        Assert.Equal(HttpStatusCode.Conflict, otherTarget.StatusCode);
        Assert.Equal("urn:zero:problem:request-id-reused", await ProblemTypeAsync(otherTarget));

        var body = Body("同時の型", requestId: Guid.NewGuid());
        var responses = await Task.WhenAll(
            w.Physician.PostAsync(Own, (JsonObject)body.DeepClone()),
            w.Physician.PostAsync(Own, (JsonObject)body.DeepClone()));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Created], responses.Select(r => r.StatusCode).Order());
        Assert.Equal(1, await CountAdminAsync("SELECT count(*) FROM records.record_template WHERE name = '同時の型'"));
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT07_simultaneous_replacements_of_one_template_pass_only_once_and_names_with_invisible_characters_are_400()
    {
        var w = await WorldAsync();
        var id = await CreateTemplateOkAsync(w.Physician, Own, Body("同じ版の型"));

        var responses = await Task.WhenAll(
            PutAsync(w.Physician, $"{Own}/{id}", Replace("甲", 1)),
            PutAsync(w.Physician, $"{Own}/{id}", Replace("乙", 1)));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        foreach (var name in new[] { "型\u200B", "型\u0007", "型\n名", "型\u2029名" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await w.Physician.PostAsync(Own, Body(name))).StatusCode);
        }
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT10_tables_have_no_target_range_formula_or_default_columns_and_unknown_fields_are_400()
    {
        var w = await WorldAsync();

        async Task<string?> ColumnsAsync(string table) => (string?)await ScalarAdminAsync(
            "SELECT string_agg(column_name::text, ',' ORDER BY column_name) FROM information_schema.columns WHERE table_schema = 'records' AND table_name = @t", ("t", table));

        Assert.Equal("active,create_request_id,created_at,created_by,display_order,id,name,owner_staff_id,revision,target,tenant_id,updated_at,updated_by", await ColumnsAsync("record_template"));
        Assert.Equal("body,decimal_places,item_no,kind,label,section,selection,target,template_id,tenant_id,unit", await ColumnsAsync("record_template_item"));
        Assert.Equal("choice_no,item_no,kind,label,template_id,tenant_id", await ColumnsAsync("record_template_choice"));

        var extra = Body("余分な項目");
        extra["goal"] = "架空";
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Physician.PostAsync(Own, extra)).StatusCode);
        var item = Number();
        item["rangeHigh"] = 10;
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Physician.PostAsync(Own, Body("範囲つき", items: item))).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT12_a_finalized_record_written_from_a_template_is_unchanged_after_the_template_is_replaced_and_retired()
    {
        var w = await WorldAsync();
        var id = await CreateTemplateOkAsync(w.Physician, Own, Body("記録に使う型", items: Text("ひな形の文")));
        var patient = await RegisterOkAsync(w.S.Clerk, Person(1));
        var encounterId = await CreateOkAsync(w.S.Clerk, CreateBody(patient.Id, w.S));
        var (recordId, revision) = await CreateDraftOkAsync(w.Physician, encounterId, patient.Id);
        revision = await SaveOkAsync(w.Physician, recordId, patient.Id, encounterId, revision, "ひな形の文");
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(w.Physician, recordId, patient.Id, encounterId, revision)).StatusCode);
        var before = await ListRecordsRawAsync(w.Physician, encounterId);

        Assert.Equal(HttpStatusCode.OK, (await PutAsync(w.Physician, $"{Own}/{id}", Replace("記録に使う型", 1, active: false))).StatusCode);

        Assert.Equal(before, await ListRecordsRawAsync(w.Physician, encounterId));
        Assert.Contains("ひな形の文", before, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT02_own_templates_of_others_are_404_even_for_a_caller_without_the_target_operation()
    {
        var w = await WorldAsync();
        var mine = await CreateTemplateOkAsync(w.Physician, Own, Body("私の型"));

        foreach (var other in new[] { w.Physician2, w.Nurse, w.Dietitian })
        {
            // 403 でなく 404（403 だと「あること」が分かる）。存在しない ID と同じ本文。
            await AssertSameAsNonexistentAsync(other, Own, mine);
        }

        Assert.DoesNotContain("私の型", await NamesAsync(w.Physician2, "target=physician_soap"));
        // 管理者の口は医療機関のひな形だけ。
        Assert.Equal(HttpStatusCode.NotFound, (await w.AdminUser.GetAsync($"{Admin}/{mine}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(w.AdminUser, $"{Admin}/{mine}", Replace("管理者", 1))).StatusCode);
        var adminList = await w.AdminUser.GetAsync(Admin);
        Assert.DoesNotContain("私の型", await adminList.Content.ReadAsStringAsync(Ct));
        Assert.Equal("私の型", (string)(await JsonOf(await w.Physician.GetAsync($"{Own}/{mine}")))!["name"]!);

        // 医療機関のひな形は、職員の口からは置き換えられない。
        var shared = await CreateTemplateOkAsync(w.AdminUser, Admin, Body("共通の型"));
        Assert.Equal(HttpStatusCode.NotFound, (await PutAsync(w.Physician, $"{Own}/{shared}", Replace("職員の変更", 1))).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT03_templates_of_another_tenant_are_not_visible_and_look_nonexistent()
    {
        var w = await WorldAsync();
        var otherTenant = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var (otherPhysician, _) = await LoginStaffAsync(otherTenant, "test-user-51", "架空 医師三", Role.Physician);
        var (otherAdmin, _) = await LoginStaffAsync(otherTenant, "test-user-52", "架空 管理三", Role.Admin);
        var own = await CreateTemplateOkAsync(w.Physician, Own, Body("よその私の型"));
        var shared = await CreateTemplateOkAsync(w.AdminUser, Admin, Body("よその共通の型"));

        Assert.Empty(await NamesAsync(otherPhysician, "target=physician_soap"));
        foreach (var id in new[] { own, shared })
        {
            await AssertSameAsNonexistentAsync(otherPhysician, Own, id);
            await AssertSameAsNonexistentAsync(otherAdmin, Admin, id);
        }
    }

    /// <summary>読みと置き換えの両方で、そのひな形への応答が、どこにもない ID への応答と追跡IDを除いて同じ。</summary>
    private static async Task AssertSameAsNonexistentAsync(Browser browser, string url, string id)
    {
        var nowhere = Guid.NewGuid();
        await AssertSameNotFoundAsync(await browser.GetAsync($"{url}/{nowhere}"), await browser.GetAsync($"{url}/{id}"));
        await AssertSameNotFoundAsync(
            await PutAsync(browser, $"{url}/{nowhere}", Replace("越境", 1)), await PutAsync(browser, $"{url}/{id}", Replace("越境", 1)));
    }

    private static async Task AssertSameNotFoundAsync(HttpResponseMessage missing, HttpResponseMessage theirs)
    {
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (missing.StatusCode, theirs.StatusCode));
        var (expected, actual) = (await missing.Content.ReadAsStringAsync(Ct), await theirs.Content.ReadAsStringAsync(Ct));
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(expected, actual), $"存在しない ID と本文が違う：{actual}");
    }

    [Theory]
    [Trait("Req", "REQ-304")]
    [InlineData("section")]
    [InlineData("kind")]
    [InlineData("choice-count")]
    [InlineData("duplicate-choice")]
    [InlineData("unit")]
    [InlineData("places")]
    [InlineData("long-body")]
    [InlineData("total")]
    [InlineData("item-count")]
    [InlineData("control")]
    [InlineData("line-separator")]
    [InlineData("name")]
    [InlineData("extra-column")]
    [InlineData("interview-section")]
    public async Task RT04_invalid_contents_are_400_and_nothing_is_saved(string what)
    {
        var w = await WorldAsync();
        var target = "physician_soap";
        var name = "形の型";
        JsonObject[] items = what switch
        {
            "section" => [Text(section: "interview")],
            "kind" => [new JsonObject { ["section"] = "subjective", ["kind"] = "date", ["label"] = "架空" }],
            "choice-count" => [Choice(choices: "一つだけ")],
            "duplicate-choice" => [Choice(choices: ["同じ", "同じ"])],
            "unit" => [Number(unit: "架空単位")],
            "places" => [Number(places: 3)],
            "long-body" => [Text(new string('あ', 2001))],
            "total" => Enumerable.Range(0, 6).Select(_ => Text(new string('あ', 2000))).ToArray(),
            "item-count" => Enumerable.Range(0, 51).Select(_ => Text()).ToArray(),
            "control" => [Text("前\u0007後")],
            "line-separator" => [Text("前\u2028後")],
            "extra-column" => [new JsonObject { ["section"] = "subjective", ["kind"] = "text", ["body"] = "本文", ["unit"] = "kg" }],
            "interview-section" => [Text(section: "subjective")],
            _ => [Text()],
        };
        if (what == "interview-section")
        {
            target = "preinterview_interview";
        }

        if (what == "name")
        {
            name = "改\n行";
        }

        var response = await w.Physician.PostAsync(Own, Body(name, target, items: items));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountAdminAsync("SELECT count(*) FROM records.record_template"));
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT04_database_rejects_wrong_kind_columns_and_ignores_no_null()
    {
        var w = await WorldAsync();
        var id = Guid.Parse(await CreateTemplateOkAsync(w.Physician, Own, Body("DBの型", items: Choice())));
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);

        async Task<string?> TryAsync(string sql)
        {
            await using var tx = await connection.BeginTransactionAsync(Ct);
            try
            {
                await using var command = new NpgsqlCommand(sql, connection, tx);
                command.Parameters.AddWithValue("t", w.S.Tenant.Id);
                command.Parameters.AddWithValue("i", id);
                await command.ExecuteNonQueryAsync(Ct);
                return null;
            }
            catch (PostgresException ex)
            {
                return ex.SqlState;
            }
            finally
            {
                await tx.RollbackAsync(Ct);
            }
        }

        static string Item(string section, string kind, string body, string label, string selection, string unit, string places) =>
            "INSERT INTO records.record_template_item (tenant_id, template_id, item_no, target, section, kind, body, label, selection, unit, decimal_places) " +
            $"VALUES (@t, @i, 9, 'physician_soap', {section}, {kind}, {body}, {label}, {selection}, {unit}, {places})";

        Assert.Null(await TryAsync(Item("'plan'", "'text'", "'本文'", "NULL", "NULL", "NULL", "NULL"))); // 対照
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryAsync(Item("'plan'", "'text'", "NULL", "NULL", "NULL", "NULL", "NULL")));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryAsync(Item("'plan'", "'choice'", "NULL", "'見出し'", "NULL", "NULL", "NULL")));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryAsync(Item("'plan'", "'choice'", "NULL", "NULL", "'single'", "NULL", "NULL")));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryAsync(Item("'plan'", "'number'", "NULL", "'見出し'", "NULL", "NULL", "0")));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryAsync(Item("'plan'", "'number'", "NULL", "'見出し'", "NULL", "'kg'", "NULL")));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryAsync(Item("'interview'", "'text'", "'本文'", "NULL", "NULL", "NULL", "NULL")));
        Assert.Equal(PostgresErrorCodes.CheckViolation, await TryAsync(Item("'plan'", "'number'", "NULL", "'見出し'", "NULL", "'架空'", "0")));
        // 文の項目に選択肢は作れない（選択の項目の行の種類に外部キーを張る）。対照は選択の項目への追加。
        static string ChoiceRow(string template) =>
            $"INSERT INTO records.record_template_choice (tenant_id, template_id, item_no, choice_no, kind, label) VALUES (@t, {template}, 1, 3, 'choice', '架空')";
        var textOnly = Guid.Parse(await CreateTemplateOkAsync(w.Physician, Own, Body("文だけの型")));
        Assert.Null(await TryAsync(ChoiceRow("@i")));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, await TryAsync(ChoiceRow($"'{textOnly}'")));
        // 職員のひな形で、作成者・最後の変更者が持ち主でない行は作れない。
        foreach (var column in new[] { "created_by", "updated_by" })
        {
            Assert.Equal(PostgresErrorCodes.CheckViolation, await TryAsync(
                $"UPDATE records.record_template SET {column} = gen_random_uuid() WHERE tenant_id = @t AND id = @i"));
        }
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT07_target_and_scope_cannot_be_changed_by_replacing()
    {
        var w = await WorldAsync();
        var id = await CreateTemplateOkAsync(w.Physician, Own, Body("固定の型"));

        foreach (var (field, value) in new[] { ("target", "nutrition_guidance"), ("scope", "tenant") })
        {
            var body = Replace("固定の型", 1);
            body[field] = value;
            var response = await PutAsync(w.Physician, $"{Own}/{id}", body);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("urn:zero:problem:record-template-immutable-field", await ProblemTypeAsync(response));
        }

        var after = (await JsonOf(await w.Physician.GetAsync($"{Own}/{id}")))!;
        Assert.Equal(("physician_soap", "own", 1), ((string)after["target"]!, (string)after["scope"]!, (int)after["revision"]!));
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT06_RT07_request_id_is_idempotent_and_a_stale_revision_is_409()
    {
        var w = await WorldAsync();
        var requestId = Guid.NewGuid();
        var body = Body("二重の型", requestId: requestId, items: Choice());
        var id = await CreateTemplateOkAsync(w.Physician, Own, (JsonObject)body.DeepClone());

        var again = await w.Physician.PostAsync(Own, (JsonObject)body.DeepClone());
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(id, (string)(await JsonOf(again))!["templateId"]!);

        var changed = await w.Physician.PostAsync(Own, Body("別の中身", requestId: requestId));
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.Equal("urn:zero:problem:request-id-reused", await ProblemTypeAsync(changed));
        Assert.Equal(1, await CountAdminAsync("SELECT count(*) FROM records.record_template"));

        Assert.Equal(HttpStatusCode.OK, (await PutAsync(w.Physician, $"{Own}/{id}", Replace("二重の型", 1))).StatusCode);
        var stale = await PutAsync(w.Physician, $"{Own}/{id}", Replace("古い版で上書き", 1));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("urn:zero:problem:record-template-revision-conflict", await ProblemTypeAsync(stale));
        var after = (await JsonOf(await w.Physician.GetAsync($"{Own}/{id}")))!;
        Assert.Equal(("二重の型", 2), ((string)after["name"]!, (int)after["revision"]!));

        // 置き換えた後の同じ requestId は、同じ中身でないので 409。
        Assert.Equal("urn:zero:problem:request-id-reused", await ProblemTypeAsync(await w.Physician.PostAsync(Own, (JsonObject)body.DeepClone())));
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT07_active_names_are_unique_per_owner_and_target_and_inactive_names_do_not_count()
    {
        var w = await WorldAsync();
        var first = await CreateTemplateOkAsync(w.Physician, Own, Body("同じ名前"));

        var duplicate = await w.Physician.PostAsync(Own, Body("同じ名前"));
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("urn:zero:problem:record-template-name-in-use", await ProblemTypeAsync(duplicate));

        // 別の持ち主・別の場所・医療機関のひな形・使わないものは重ならない。
        await CreateTemplateOkAsync(w.Physician2, Own, Body("同じ名前"));
        await CreateTemplateOkAsync(w.Physician, Own, Body("同じ名前", "preinterview_interview", items: Text(section: "interview")));
        await CreateTemplateOkAsync(w.AdminUser, Admin, Body("同じ名前"));
        Assert.Equal("urn:zero:problem:record-template-name-in-use", await ProblemTypeAsync(await w.AdminUser.PostAsync(Admin, Body("同じ名前"))));
        var second = await CreateTemplateOkAsync(w.Physician, Own, Body("同じ名前", active: false));

        // 使うに戻す・改名で重なるのも 409。
        Assert.Equal("urn:zero:problem:record-template-name-in-use", await ProblemTypeAsync(await PutAsync(w.Physician, $"{Own}/{second}", Replace("同じ名前", 1))));
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(w.Physician, $"{Own}/{first}", Replace("同じ名前", 1, active: false))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(w.Physician, $"{Own}/{second}", Replace("同じ名前", 1))).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT07_concurrent_renames_to_one_name_leave_one_winner_and_the_other_gets_409()
    {
        var w = await WorldAsync();
        var a = await CreateTemplateOkAsync(w.Physician, Own, Body("甲の型"));
        var b = await CreateTemplateOkAsync(w.Physician, Own, Body("乙の型"));

        var responses = await Task.WhenAll(
            PutAsync(w.Physician, $"{Own}/{a}", Replace("揃える名前", 1)),
            PutAsync(w.Physician, $"{Own}/{b}", Replace("揃える名前", 1)));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        var lost = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("urn:zero:problem:record-template-name-in-use", await ProblemTypeAsync(lost));
        Assert.Equal(1, await CountAdminAsync("SELECT count(*) FROM records.record_template WHERE name = '揃える名前'"));
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task list_shows_own_before_tenant_and_inactive_ones_only_when_asked_for_own()
    {
        var w = await WorldAsync();
        await CreateTemplateOkAsync(w.Physician, Own, Body("使う型", order: 2));
        await CreateTemplateOkAsync(w.Physician, Own, Body("やめた型", active: false));
        await CreateTemplateOkAsync(w.AdminUser, Admin, Body("共通で使う型", order: 1));
        await CreateTemplateOkAsync(w.AdminUser, Admin, Body("共通でやめた型", active: false));

        // 自分のもの → 医療機関のもの。
        Assert.Equal(["使う型", "共通で使う型"], await NamesAsync(w.Physician, "target=physician_soap"));
        var all = await NamesAsync(w.Physician, "target=physician_soap&includeInactive=true");
        Assert.Equal(["やめた型", "使う型", "共通で使う型"], all);
        Assert.Contains("共通でやめた型", await (await w.AdminUser.GetAsync(Admin)).Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Physician.GetAsync(Own)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Physician.GetAsync($"{Own}?target=physician_soap&includeInactive=1")).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT14_audit_has_the_id_and_neither_audit_nor_log_has_name_or_content()
    {
        var w = await WorldAsync();
        var id = await CreateTemplateOkAsync(w.Physician, Own, Body("監査に出ない名前", items: Text("監査に出ない本文")));
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(w.Physician, $"{Own}/{id}", Replace("監査に出ない改名", 1, items: Text("監査に出ない置き換え")))).StatusCode);
        // 断られる要求（名前の重なり・古い版・誤った中身）の値もログに出さない。
        Assert.Equal(HttpStatusCode.Conflict, (await w.Physician.PostAsync(Own, Body("監査に出ない改名"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PutAsync(w.Physician, $"{Own}/{id}", Replace("監査に出ない古い版", 1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await w.Physician.PostAsync(Own, Body("監査に出ない誤り", items: Text("監査に出ない\u0007本文")))).StatusCode);

        Assert.NotEmpty(Logs.Lines);
        Assert.DoesNotContain(Logs.Lines, line => line.Contains("監査に出ない", StringComparison.Ordinal));
        Assert.Equal(2, await CountAdminAsync(
            "SELECT count(*) FROM audit.audit_entry WHERE action IN ('record_template.created', 'record_template.updated') AND target_id = @i", ("i", Guid.Parse(id))));
        Assert.Equal(0, await CountAdminAsync(
            "SELECT count(*) FROM audit.audit_entry e WHERE to_jsonb(e)::text LIKE '%監査に出ない%'"));
    }

    [Fact]
    [Trait("Req", "REQ-304")]
    public async Task RT05_only_settings_update_writes_tenant_templates()
    {
        var w = await WorldAsync();
        var shared = await CreateTemplateOkAsync(w.AdminUser, Admin, Body("管理の型"));

        foreach (var browser in new[] { w.Physician, w.Nurse, w.Dietitian, w.Clerk })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsync(Admin, Body("勝手な共通の型"))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(browser, $"{Admin}/{shared}", Replace("勝手な置き換え", 1))).StatusCode);

            // 管理者の口は読みも断り、本文に名前を出さない（#992 の TV-19）。
            foreach (var url in new[] { Admin, $"{Admin}/{shared}" })
            {
                var read = await browser.GetAsync(url);
                Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);
                Assert.DoesNotContain("管理の型", await read.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
            }
        }

        // 管理者は記録を書く操作がないので、職員の口は使えない。
        Assert.Equal(HttpStatusCode.Forbidden, (await w.AdminUser.PostAsync(Own, Body("管理者の自分の型"))).StatusCode);
        Assert.Equal(1, await CountAdminAsync("SELECT count(*) FROM records.record_template"));
    }
}
