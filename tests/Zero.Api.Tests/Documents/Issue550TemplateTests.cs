using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 様式（#550 の A。docs/specs/documents.md 5.2・6.1・7.2、13.1 の DOC-01 と、DOC-23・26・32・34 の様式の分）の受入試験。実装より先に qa が書いた。
/// DB が直接の INSERT を拒むことは Issue550DatabaseTests、書き出しは Issue550ExportTests。渡し方（標準の3つ）は C の受入試験に置く。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550TemplateTests : Issue550Base
{
    private async Task<string> TemplatesPrintAsync(Guid tenant) => await DocumentsFingerprintAsync(tenant, TemplateTables);

    // ---------- DOC-01：欄の種類 ----------

    [Fact]
    [Trait("Req", "REQ-330")]
    [Trait("Req", "REQ-331")]
    public async Task DOC01_a_care_plan_template_with_every_field_kind_of_the_design_is_created_and_read_back()
    {
        var q = await QSetupAsync();
        JsonObject[] fields =
        [
            .. CareFields(q),
            F("sex", "patient_sex", "性別"), F("age", "patient_age", "年齢"), F("number", "patient_number", "患者番号"), F("address", "patient_address", "住所"),
            F("facility", "facility", "医療機関"), F("diseases", "disease_list", "病名"), F("drugs", "prescription_list", "処方"), F("labs", "lab_list", "検査結果"), F("measurements", "measurement_list", "測定値"),
        ];

        var json = await ReadAsync(await q.V.Admin.PostAsync(Templates, TemplateBody("care_plan", "架空の全種類", fields)));

        Assert.Equal(1, (int)json["versionNumber"]!);
        var version = Guid.Parse((string)json["versionId"]!);
        Assert.Equal(fields.Length, await CountAsync("SELECT count(*) FROM documents.template_field WHERE version_id = @v", ("v", version)));
        Assert.Equal(string.Join(",", fields.Select(f => (string)f["fieldKey"]!)),
            (string)(await ScalarAdminAsync("SELECT string_agg(field_key, ',' ORDER BY field_no) FROM documents.template_field WHERE version_id = @v", ("v", version)))!);
        Assert.Equal("%:lab", (string)(await ScalarAdminAsync("SELECT unit_text || ':' || value_origin FROM documents.template_field WHERE version_id = @v AND field_key = 'hba1c'", ("v", version)))!);
        // 使っている様式は、医師にも管理者にも出る
        foreach (var browser in new[] { q.Doctor, q.V.Admin })
            Assert.Contains((string)json["templateId"]!, (await ReadAsync(await browser.GetAsync(Templates))).ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-590")]
    [InlineData("氏名の欄がない")]
    [InlineData("氏名の欄が2つ")]
    public async Task DOC01_HZ590_REQ331_11_a_template_without_exactly_one_patient_identity_field_is_refused_when_created_and_when_a_version_is_added(string shape)
    {
        var q = await QSetupAsync();
        var good = CareFields(q);
        JsonObject[] bad = shape == "氏名の欄がない" ? good[1..] : [.. good, F("identity2", "patient_identity", "患者（2つ目）")];
        var template = await CreateTemplateOkAsync(q.V.Admin, "care_plan", "架空の療養計画書", good);
        var before = await TemplatesPrintAsync(q.Tenant);

        await FailAsync(await q.V.Admin.PostAsync(Templates, TemplateBody("care_plan", "架空の別の様式", bad)), HttpStatusCode.BadRequest, "template-patient-identity-required");
        await FailAsync(await q.V.Admin.PostAsync($"{Templates}/{template}/versions", TemplateVersionBody(1, "改定", bad)), HttpStatusCode.BadRequest, "template-patient-identity-required");

        Assert.Equal(before, await TemplatesPrintAsync(q.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-586")]
    [InlineData("欄の符号の重なり")]
    [InlineData("検査の欄に対応がない")]
    [InlineData("検査の対応が21")]
    [InlineData("測定の項目がこの医療機関のものでない")]
    [InlineData("測定の項目と欄の単位が違う")]
    [InlineData("文の欄に単位")]
    [InlineData("値の欄に選択肢")]
    [InlineData("紹介状に回の欄")]
    [InlineData("選択肢が31")]
    [InlineData("知らない種類")]
    [InlineData("目標値という知らない項目")]
    [InlineData("欄の名前が61字")]
    public async Task DOC01_HZ586_a_template_that_would_take_a_wrong_item_or_unit_or_has_an_unknown_shape_is_a_400_and_nothing_is_written(string shape)
    {
        var q = await QSetupAsync();
        var kind = shape == "紹介状に回の欄" ? "referral" : "care_plan";
        var fields = CareFields(q).ToList();
        JsonObject Of(string key) => fields.Single(f => (string)f["fieldKey"]! == key);
        switch (shape)
        {
            case "欄の符号の重なり": fields.Add(F("goal", "text", "もう1つの目標", "goal")); break;
            case "検査の欄に対応がない": Of("hba1c")["labItems"] = new JsonArray(); break;
            case "検査の対応が21": Of("hba1c")["labItems"] = LabItems(Enumerable.Range(1, 21).Select(i => (q.C.SourceId.ToString(), $"X{i}")).ToArray()); break;
            case "測定の項目がこの医療機関のものでない": Of("weight")["measurementItemId"] = Guid.NewGuid().ToString(); break;
            case "測定の項目と欄の単位が違う": Of("weight")["unitText"] = "cm"; break;
            case "文の欄に単位": Of("goal")["unitText"] = "kg"; break;
            case "値の欄に選択肢": Of("weight")["choices"] = Choices(("a", "甲")); break;
            case "紹介状に回の欄": break; // CareFields は plan_round を持つ
            case "選択肢が31": Of("focus")["choices"] = Choices(Enumerable.Range(1, 31).Select(i => ($"c{i}", $"選択肢{i}")).ToArray()); break;
            case "知らない種類": fields.Add(F("html", "html", "自由な形")); break;
            case "目標値という知らない項目": Of("hba1c")["targetValue"] = "7.0"; break; // 5.2：目標値・範囲・計算式・既定の答えの列を持たない
            default: Of("goal")["label"] = new string('目', 61); break;
        }

        using var response = await q.V.Admin.PostAsync(Templates, TemplateBody(kind, "架空の様式", fields));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        foreach (var table in TemplateTables) Assert.Equal(0, await CountAsync($"SELECT count(*) FROM {table}"));
        if (shape != "紹介状に回の欄") await CreateTemplateOkAsync(q.V.Admin, "care_plan", "架空の様式", CareFields(q)); // 対照：直せば通る
    }

    // ---------- DOC-01：版を足す・使わない ----------

    [Fact]
    [Trait("Req", "REQ-330")]
    public async Task DOC01_a_new_template_version_does_not_change_finalized_documents_or_open_drafts_and_the_correction_keeps_the_old_template_version()
    {
        var w = await WorldAsync();
        var (done, v1) = await FinalPlanAsync(w);
        var open = await PlanAsync(w, w.DoctorB, goal: "架空の目標乙");
        var (finalized, drafts) = (await VersionPrintAsync(v1), await DocumentsFingerprintAsync(w.Tenant));
        var changed = CareFields(w.Q).Where(f => (string)f["fieldKey"]! != "behavior").ToArray();
        changed.Single(f => (string)f["fieldKey"]! == "goal")["label"] = "改定した目標の欄";

        var added = await ReadAsync(await w.Admin.PostAsync($"{Templates}/{w.Care}/versions", TemplateVersionBody(1, "架空の療養計画書（改定）", changed)));

        Assert.Equal(2, (int)added["versionNumber"]!);
        Assert.Equal(finalized, await VersionPrintAsync(v1));
        Assert.Equal(drafts, await DocumentsFingerprintAsync(w.Tenant));
        await FinalizeDocAsync(w.DoctorB, await LoadAsync(open.Id)); // 書きかけは、使った版のまま確定できる
        async Task<int> TemplateVersionOf(string document) => (int)(await CountAsync("""
            SELECT t.version_number FROM documents.document_draft d JOIN documents.template_version t ON t.tenant_id = d.tenant_id AND t.id = d.template_version_id
            WHERE d.document_id = @d ORDER BY d.version_number DESC, d.attempt_number DESC LIMIT 1
            """, ("d", Guid.Parse(document))));
        Assert.Equal(1, await TemplateVersionOf(open.Id));
        await CorrectAsync(w.Doctor, done, v1);
        Assert.Equal(1, await TemplateVersionOf(done.Id)); // 訂正の下書きは、元の版と同じ様式の版
        var next = await NewDocAsync(w.Doctor, w.E2, w.P2, w.Care);
        Assert.Equal(2, await TemplateVersionOf(next.Id));
        Assert.DoesNotContain(next.Fields, f => (string)f["fieldKey"]! == "behavior");
    }

    [Fact]
    [Trait("Req", "REQ-330")]
    public async Task DOC01_a_version_added_on_top_of_a_version_the_admin_did_not_see_is_a_409()
    {
        var w = await WorldAsync();
        await ReadAsync(await w.Admin.PostAsync($"{Templates}/{w.Care}/versions", TemplateVersionBody(1, "改定1", CareFields(w.Q))));
        var before = await TemplatesPrintAsync(w.Tenant);

        using var stale = await w.Admin.PostAsync($"{Templates}/{w.Care}/versions", TemplateVersionBody(1, "改定2", CareFields(w.Q)));

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(before, await TemplatesPrintAsync(w.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-330")]
    public async Task DOC01_a_template_out_of_use_cannot_start_a_new_document_but_its_documents_stay_readable_and_can_be_finalized()
    {
        var w = await WorldAsync();
        var (done, v1) = await FinalPlanAsync(w);
        var open = await PlanAsync(w, w.DoctorB);
        var revision = await CountAsync("SELECT revision FROM documents.template WHERE id = @i", ("i", Guid.Parse(w.Care)));
        await ReadAsync(await w.Admin.SendAsync(HttpMethod.Patch, $"{Templates}/{w.Care}", new JsonObject { ["expectedRevision"] = revision, ["active"] = false }));
        var before = await DocumentsFingerprintAsync(w.Tenant);

        using (var refused = await CreateDocRawAsync(w.Doctor, w.E2, w.P2, w.Care))
            Assert.True(refused.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest, $"使わない様式で文書を作れた（{(int)refused.StatusCode}）");

        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
        Assert.Equal("架空の目標甲", (string)FieldIn(VersionIn(await GetDocAsync(w.Doctor, done), v1), "goal")["text"]!);
        await FinalizeDocAsync(w.DoctorB, open);
        Assert.DoesNotContain(w.Care, (await ReadAsync(await w.Doctor.GetAsync(Templates))).ToJsonString(), StringComparison.OrdinalIgnoreCase); // 医師には使っている様式だけ
        Assert.Contains(w.Care, (await ReadAsync(await w.Admin.GetAsync(Templates))).ToJsonString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Req", "REQ-330")]
    public async Task DOC01_the_names_of_templates_in_use_are_unique_in_the_kind_and_the_kind_cannot_be_changed()
    {
        var w = await WorldAsync();
        var before = await TemplatesPrintAsync(w.Tenant);

        using (var same = await w.Admin.PostAsync(Templates, TemplateBody("care_plan", "架空の療養計画書", CareFields(w.Q))))
            Assert.True(same.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest, $"同じ名前の様式ができた（{(int)same.StatusCode}）");
        using (var kind = await w.Admin.SendAsync(HttpMethod.Patch, $"{Templates}/{w.Care}", new JsonObject { ["expectedRevision"] = 1, ["kind"] = "referral" }))
            Assert.Equal(HttpStatusCode.BadRequest, kind.StatusCode);

        Assert.Equal(before, await TemplatesPrintAsync(w.Tenant));
    }

    // ---------- 権限・二重送信・分離・記録 ----------

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task DOC32_REQ701_only_the_administrator_can_change_templates_and_read_the_lab_item_list()
    {
        var w = await WorldAsync();
        var before = await TemplatesPrintAsync(w.Tenant);
        foreach (var (name, browser) in new[] { ("医師", w.Doctor), ("看護師", w.Nurse), ("管理栄養士", w.Dietitian), ("医事職員", w.Clerk) })
        {
            foreach (var (what, response) in new[]
                     {
                         ("作る", await browser.PostAsync(Templates, TemplateBody("other", "架空の様式", ReferralFields()))),
                         ("版を足す", await browser.PostAsync($"{Templates}/{w.Care}/versions", TemplateVersionBody(1, "改定", CareFields(w.Q)))),
                         ("変える", await browser.SendAsync(HttpMethod.Patch, $"{Templates}/{w.Care}", new JsonObject { ["expectedRevision"] = 1, ["active"] = false })),
                         ("検査の項目の一覧", await browser.GetAsync($"{Templates}/lab-items")),
                     })
            {
                using (response) Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{name}が様式を{what}：{(int)response.StatusCode}");
            }
        }

        foreach (var (name, browser) in new[] { ("看護師", w.Nurse), ("管理栄養士", w.Dietitian), ("医事職員", w.Clerk) })
            using (var response = await browser.GetAsync(Templates)) Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{name}が様式の一覧を読めた（{(int)response.StatusCode}）");
        using (var anonymous = await NewBrowser().PostAsync(Templates, TemplateBody("other", "架空の様式", ReferralFields()))) Assert.False(anonymous.IsSuccessStatusCode);
        using (var forged = await w.Admin.SendAsync(HttpMethod.Post, Templates, TemplateBody("other", "架空の様式", ReferralFields()), withAntiforgery: false)) Assert.False(forged.IsSuccessStatusCode);
        Assert.Equal(before, await TemplatesPrintAsync(w.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-330")]
    public async Task DOC23_the_same_request_makes_one_template_or_one_version_and_reusing_it_for_other_contents_is_a_409()
    {
        var q = await QSetupAsync();
        var (make, add) = (Guid.NewGuid(), Guid.NewGuid());
        var first = await ReadAsync(await q.V.Admin.PostAsync(Templates, TemplateBody("care_plan", "架空の様式", CareFields(q), make)));
        var again = await ReadAsync(await q.V.Admin.PostAsync(Templates, TemplateBody("care_plan", "架空の様式", CareFields(q), make)));
        var id = (string)first["templateId"]!;
        Assert.Equal(id, (string)again["templateId"]!);
        await FailAsync(await q.V.Admin.PostAsync(Templates, TemplateBody("care_plan", "架空の様式", CareFields(q)[..^1], make)), HttpStatusCode.Conflict, "request-id-reused");

        var v2 = await ReadAsync(await q.V.Admin.PostAsync($"{Templates}/{id}/versions", TemplateVersionBody(1, "改定", CareFields(q), add)));
        var v2Again = await ReadAsync(await q.V.Admin.PostAsync($"{Templates}/{id}/versions", TemplateVersionBody(1, "改定", CareFields(q), add)));
        Assert.Equal((string)v2["versionId"]!, (string)v2Again["versionId"]!);

        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.template WHERE tenant_id = @t", ("t", q.Tenant)));
        Assert.Equal(2, await CountAsync("SELECT count(*) FROM documents.template_version WHERE tenant_id = @t", ("t", q.Tenant)));
        Assert.Equal(2, await CountAuditAsync(q.S.Tenant, "document.template_saved", null, "succeeded")); // DOC-34：作成と版の追加で1件ずつ。患者なし
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'document.template_saved' AND patient_id IS NOT NULL", ("t", q.Tenant)));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Req", "NFR-015-1")]
    public async Task DOC26_NFR015_1_another_clinics_template_and_items_cannot_be_read_changed_or_used()
    {
        var a = await WorldAsync();
        var b = await QSetupAsync("kakuu-02", "架空第二クリニック", 50);
        var marked = CareFields(b);
        marked.Single(f => (string)f["fieldKey"]! == "goal")["label"] = "目印乙の欄";
        var theirs = await CreateTemplateOkAsync(b.V.Admin, "care_plan", "目印乙の様式", marked);
        var before = await TemplatesPrintAsync(b.Tenant) + await TemplatesPrintAsync(a.Tenant) + await DocumentsFingerprintAsync(a.Tenant);

        foreach (var browser in new[] { a.Doctor, a.Admin })
        {
            using var list = await browser.GetAsync(Templates);
            var raw = await list.Content.ReadAsStringAsync(Ct);
            Assert.True(list.IsSuccessStatusCode, raw);
            Assert.DoesNotContain(theirs, raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("目印乙", raw, StringComparison.Ordinal);
        }

        async Task SameAsMissing(Func<string, Task<HttpResponseMessage>> call)
        {
            using var other = await call(theirs);
            using var missing = await call(Guid.NewGuid().ToString());
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.Equal(missing.StatusCode, other.StatusCode);
            Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await missing.Content.ReadAsStringAsync(Ct), await other.Content.ReadAsStringAsync(Ct)), "別の医療機関の様式と、見つからない様式の応答が違う");
        }

        await SameAsMissing(id => a.Admin.PostAsync($"{Templates}/{id}/versions", TemplateVersionBody(1, "改定", CareFields(a.Q))));
        await SameAsMissing(id => a.Admin.SendAsync(HttpMethod.Patch, $"{Templates}/{id}", new JsonObject { ["expectedRevision"] = 1, ["active"] = false }));
        using (var used = await CreateDocRawAsync(a.Doctor, a.E1, a.P1, theirs)) Assert.False(used.IsSuccessStatusCode, "別の医療機関の様式で文書を作れた");
        // 別の医療機関の測定の項目・検査会社を、欄の対応に入れられない
        var item = CareFields(a.Q);
        item.Single(f => (string)f["fieldKey"]! == "weight")["measurementItemId"] = b.Items[Weight];
        using (var response = await a.Admin.PostAsync(Templates, TemplateBody("care_plan", "架空の別の様式", item))) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(b.C.SourceId.ToString(), await (await a.Admin.GetAsync($"{Templates}/lab-items")).Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);

        Assert.Equal(before, await TemplatesPrintAsync(b.Tenant) + await TemplatesPrintAsync(a.Tenant) + await DocumentsFingerprintAsync(a.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    public async Task DOC01_the_lab_item_list_shows_the_codes_names_and_units_that_arrived_and_no_patient_information()
    {
        var w = await WorldAsync();
        await LabAsync(w.Q, "Q-1", hba1c: "7.43");

        using var response = await w.Admin.GetAsync($"{Templates}/lab-items");
        var raw = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(response.IsSuccessStatusCode, raw);
        foreach (var shown in new[] { "HBA1C", "HbA1c", "FPG", "mg/dL" }) Assert.Contains(shown, raw, StringComparison.Ordinal);
        Assert.Contains(w.Q.C.SourceId.ToString(), raw, StringComparison.OrdinalIgnoreCase);
        foreach (var hidden in new[] { "7.43", w.P1, "Q-1", "カクウ" }) Assert.DoesNotContain(hidden, IdentifierNoise.StripTimingFractions(raw), StringComparison.OrdinalIgnoreCase);
    }
}
