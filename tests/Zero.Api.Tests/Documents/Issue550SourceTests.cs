using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 差し込みの候補と保存、手で直した値、前回の写し（#550 の B。docs/specs/documents.md 4節の「病名・処方の文」・5.3・5.4・6.3・6.4、13.1 の DOC-04〜09・35）の受入試験。
/// 実装より先に qa が書いた。別の患者の値を拒むことは Issue550PatientMatchTests。
///
/// 設計メモが決めていなくて推測した点：
/// S1 候補の行は sourceId・value（血圧は value2）・unit・itemName（検査は itemCode）・date・insertable・reason。欄ごとの入れ物は fieldKey と truncated を持つ。
///    試験は、行を sourceId で応答の全体から探し、insertable・reason のほかは生の文字で照らす。
/// S2 「差し込み・手で直した・手で入れた」は origin（inserted・edited・manual）で返る（6.4 と DOC-08 の edited から）。日付なしは valueDate が null。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550SourceTests : Issue550Base
{
    /// <summary>候補の応答から、その出所の行（insertable を持つもの）を探す。</summary>
    private static JsonObject[] RowsOf(JsonNode candidates, string sourceId) =>
        [.. Objects(candidates).Where(o => o.ContainsKey("insertable") && (string?)o["sourceId"] == sourceId)];

    private static JsonObject CandidateField(JsonNode candidates, string fieldKey) =>
        Objects(candidates).FirstOrDefault(o => (string?)o["fieldKey"] == fieldKey && o.ContainsKey("truncated")) ?? throw new Xunit.Sdk.XunitException($"候補に欄 {fieldKey}（truncated つき）がない");

    private async Task BadSaveAsync(World w, Doc doc, Doc bad, string code) => await RefusedAsync(w, doc, 0, HttpStatusCode.BadRequest, code, () => SaveRawAsync(w.Doctor, bad));

    // ---------- DOC-04・05：候補は今の、確認済みの値 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-588")]
    public async Task DOC04_the_candidates_are_the_current_versions_only_and_older_or_cancelled_or_unfinished_ones_cannot_be_saved()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var (goneDisease, gone) = await DiseaseAsync(w, w.E1, w.P1, "付け誤りの病名");
        await CancelDiseaseAsync(w, w.E1, w.P1, goneDisease, gone.Id);
        var (goneRx, goneRxVersion) = await RxAsync(w, w.E1, w.P1, "3");
        await CancelRxAsync(w, w.E1, w.P1, goneRx, goneRxVersion.Id);
        var voided = await PreinterviewAsync(w.Q, w.P1, await SecondEncounterAsync(w.Q, w.P1), (Weight, "99.9"));
        var voidedWeight = await PreAsync(voided, Weight);
        await VoidPreAsync(w.Q, voided);
        var unlinked = await ReviewedLabAsync(w, "Q-9", hba1c: "9.99");
        var unlinkedValue = await LabAsync(unlinked);
        await UnlinkOkAsync(w.Q, unlinked, w.P1);
        var corrected = await CorrectPreAsync(w.Q, s.Pre, (Height, "165.2"), (Weight, "73.1"), (Sbp, "152"), (Dbp, "94"));
        await CorrectLabAsync(w.Q, s.Accession, hba1c: "7.95");
        await ReviewCurrentOkAsync(w.Doctor, s.Report, w.P1);
        var newDisease = await ChangeDiseaseAsync(w, w.E1, w.P1, s.DiseaseId, s.Disease.Id, "corrected", DiseaseOf("架空の病名丙"));
        var newRx = await CorrectRxAsync(w, w.E1, w.P1, s.RxId, s.Rx.Id, "2");
        var (draftRx, _) = await CreateRxOkAsync(w.Doctor, w.E1, w.P1);
        var (plan, letter) = (await PlanAsync(w), await LetterAsync(w));

        var all = new JsonArray(await CandidatesOfAsync(w.Doctor, plan), await CandidatesOfAsync(w.Doctor, letter));

        foreach (var now in new[] { await PreAsync(corrected, Weight), await LabAsync(s.Report, version: 2), newDisease, newRx }) Assert.NotEmpty(RowsOf(all, now.Id));
        var raw = all.ToJsonString(Plain);
        foreach (var old in new[] { s.Weight.Id, s.Hba1c.Id, s.Disease.Id, s.Rx.Id, gone.Id, goneRxVersion.Id, voidedWeight.Id, unlinkedValue.Id, draftRx, "99.9", "9.99", "付け誤りの病名" })
            Assert.DoesNotContain(old, IdentifierNoise.StripTimingFractions(raw), StringComparison.OrdinalIgnoreCase);

        // 送っても拒む
        foreach (var (field, old) in new[] { ("weight", s.Weight), ("weight", voidedWeight), ("hba1c", s.Hba1c), ("hba1c", unlinkedValue) })
            await RefusedAsync(w, plan, 0, HttpStatusCode.Conflict, "document-source-not-current", async () => await SaveRawAsync(w.Doctor, (await LoadAsync(plan.Id)).Source(field, old).Text("goal", "混ざった変更")));
        foreach (var (field, old) in new[] { ("diseases", s.Disease), ("diseases", gone), ("drugs", s.Rx), ("drugs", goneRxVersion) })
            await RefusedAsync(w, letter, 0, HttpStatusCode.Conflict, "document-source-not-current", async () => await SaveRawAsync(w.Doctor, (await LoadAsync(letter.Id)).List(field, old)));
        // 下書きの処方は、版の ID がないので処方の ID を送っても「その患者の値でない」
        await RefusedAsync(w, letter, 1, HttpStatusCode.Conflict, "document-source-not-of-patient", async () => await SaveRawAsync(w.Doctor, (await LoadAsync(letter.Id)).List("drugs", new Src(RxSource, draftRx))));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Req", "REQ-604")]
    [Trait("Hazard", "HZ-585")]
    public async Task DOC05_HZ585_a_lab_result_that_no_physician_has_reviewed_is_shown_as_unreviewed_and_cannot_be_inserted()
    {
        var w = await WorldAsync();
        var report = await LabAsync(w.Q, "Q-1", hba1c: "7.45"); // 結び付いているが未確認
        var value = await LabAsync(report);
        var (plan, letter) = (await PlanAsync(w), await LetterAsync(w));

        async Task Refused(Src lab)
        {
            foreach (var doc in new[] { plan, letter })
            {
                var row = RowsOf(await CandidatesOfAsync(w.Doctor, doc), lab.Id)[0];
                Assert.False((bool)row["insertable"]!);
                Assert.Equal("unreviewed", (string)row["reason"]!);
                Assert.Contains(report, row.ToJsonString(), StringComparison.OrdinalIgnoreCase); // 確認の画面へ進むための報告の ID
            }

            await RefusedAsync(w, plan, 0, HttpStatusCode.Conflict, "lab-result-unreviewed", async () => await SaveRawAsync(w.Doctor, (await LoadAsync(plan.Id)).Source("hba1c", lab)));
            await RefusedAsync(w, letter, 0, HttpStatusCode.Conflict, "lab-result-unreviewed", async () => await SaveRawAsync(w.Doctor, (await LoadAsync(letter.Id)).List("labs", lab)));
        }

        await Refused(value);
        await ReviewCurrentOkAsync(w.Doctor, report, w.P1);
        Assert.True((bool)RowsOf(await CandidatesOfAsync(w.Doctor, plan), value.Id)[0]["insertable"]!);
        await SaveDocAsync(w.Doctor, (await LoadAsync(plan.Id)).Source("hba1c", value));
        await SaveDocAsync(w.Doctor, (await LoadAsync(plan.Id)).Source("hba1c", null));

        // 確認の後に訂正が届いて、未確認に戻った報告（訂正された項目も、変わっていない項目も）
        await CorrectLabAsync(w.Q, "Q-1", hba1c: "7.95");
        await Refused(await LabAsync(report, version: 2));
        await RefusedAsync(w, plan, 0, HttpStatusCode.Conflict, "lab-result-unreviewed", async () => await SaveRawAsync(w.Doctor, (await LoadAsync(plan.Id)).Source("fpg", await LabAsync(report, "FPG"))));
    }

    // ---------- DOC-06・07：項目・単位・桁 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-586")]
    public async Task DOC06_HZ586_a_blood_pressure_is_the_upper_and_the_lower_of_one_measurement_and_never_half_or_reversed()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var second = await SecondEncounterAsync(w.Q, w.P1);
        var onlyUpper = await PreinterviewAsync(w.Q, w.P1, second, (Sbp, "141"));
        var doc = await PlanAsync(w);
        var raw = (await CandidatesOfAsync(w.Doctor, doc)).ToJsonString();
        Assert.Contains(s.Sbp.Id, raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain((await PreAsync(onlyUpper, Sbp)).Id, raw, StringComparison.OrdinalIgnoreCase); // 上だけの予診

        var other = await PreinterviewAsync(w.Q, w.P1, second, (Sbp, "133"), (Dbp, "81"));
        foreach (var (what, upper, lower) in new (string, Src, string?)[]
                 {
                     ("上だけ", s.Sbp, null), ("上下が逆", s.Dbp, s.Sbp.Id), ("別の測定の下", s.Sbp, (await PreAsync(other, Dbp)).Id), ("下に体重", s.Sbp, s.Weight.Id), ("上も下も上", s.Sbp, s.Sbp.Id),
                 })
        {
            var before = await DocumentsFingerprintAsync(w.Tenant);
            using var response = await SaveRawAsync(w.Doctor, (await LoadAsync(doc.Id)).Source("bp", upper, lower));
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{what}：{(int)response.StatusCode}");
            Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
        }

        await SaveDocAsync(w.Doctor, (await LoadAsync(doc.Id)).Source("bp", s.Sbp, s.Dbp.Id));
        var field = await DraftFieldAsync(doc, "bp");
        Assert.Equal(("152", "94"), ((string)field["value_text"]!, (string)field["value2_text"]!));
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-586")]
    public async Task DOC07_HZ586_the_values_are_inserted_with_the_digits_that_arrived_and_the_copy_keeps_where_they_came_from()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var trailingZero = await ReviewedLabAsync(w, "Q-0", hba1c: "7.40", fpg: "98");
        var doc = await SaveDocAsync(w.Doctor, WithValues(await PlanAsync(w), s));
        foreach (var (key, value) in new[] { ("height", "165.2"), ("weight", "72.5"), ("hba1c", "7.45"), ("fpg", "130") })
        {
            var field = await DraftFieldAsync(doc, key);
            Assert.Equal((value, null), ((string)field["value_text"]!, (string?)field["value_date"])); // 差し込みのままの値の日付は出所の日付
        }

        doc = await SaveDocAsync(w.Doctor, doc.Source("hba1c", await LabAsync(trailingZero)));
        Assert.Equal("7.40", (string)(await DraftFieldAsync(doc, "hba1c"))["value_text"]!);

        var version = await FinalizeDocAsync(w.Doctor, doc);
        foreach (var (key, value) in new[] { ("height", "165.2"), ("weight", "72.5"), ("hba1c", "7.40"), ("fpg", "130") }) Assert.Equal(value, (string)(await VersionFieldAsync(version, key))["value_text"]!);
        var read = VersionIn(await GetVersionAsync(w.Doctor, doc, version), version).ToJsonString(Plain);
        foreach (var shown in new[] { "7.40", "HbA1c", "HBA1C", DaysFrom(w.Today, -1) }) Assert.Contains(shown, read, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-586")]
    [InlineData("身長の欄に体重", "source-field-mismatch")]
    [InlineData("体重の欄に血圧", "source-field-mismatch")]
    [InlineData("HbA1c の欄に血糖", "source-field-mismatch")]
    [InlineData("HbA1c の欄に別の検査会社の同じ符号", "source-field-mismatch")]
    [InlineData("検査の欄に予診の値", "source-field-mismatch")]
    [InlineData("手で入れる欄に予診の値", "source-field-mismatch")]
    [InlineData("文の欄に差し込み", "")]
    [InlineData("病名の一覧に処方", "source-field-mismatch")]
    [InlineData("検査の単位が違う", "source-unit-mismatch")]
    public async Task DOC07_HZ586_a_value_of_another_item_another_laboratory_or_another_unit_is_a_400_and_nothing_is_written(string what, string code)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var care = w.Care;
        if (what is "HbA1c の欄に別の検査会社の同じ符号" or "検査の単位が違う")
        {
            var fields = CareFields(w.Q);
            var hba1c = fields.Single(f => (string)f["fieldKey"]! == "hba1c");
            if (what == "検査の単位が違う")
            {
                hba1c["unitText"] = "mmol/mol";
            }
            else
            {
                var source = await ReadAsync(await w.Admin.PostAsync("/api/admin/lab-result-sources", new JsonObject { ["code"] = "LABY", ["name"] = "架空検査センター乙", ["format"] = "zero-fictional-v1", ["active"] = true }));
                hba1c["labItems"] = LabItems(((string)source["sourceId"]!, "HBA1C")); // 欄が受けるのは検査会社乙の HBA1C だけ
            }

            care = await CreateTemplateOkAsync(w.Admin, "care_plan", "架空の別の療養計画書", fields);
        }

        var doc = await NewDocAsync(w.Doctor, w.E1, w.P1, what == "病名の一覧に処方" ? w.Referral : care);
        var bad = await LoadAsync(doc.Id);
        _ = what switch
        {
            "身長の欄に体重" => bad.Source("height", s.Weight),
            "体重の欄に血圧" => bad.Source("weight", s.Sbp),
            "HbA1c の欄に血糖" => bad.Source("hba1c", s.Fpg),
            "検査の欄に予診の値" => bad.Source("hba1c", s.Weight),
            "手で入れる欄に予診の値" => bad.Source("bmi", s.Weight),
            "文の欄に差し込み" => bad.Source("goal", s.Weight),
            "病名の一覧に処方" => bad.List("diseases", s.Rx),
            _ => bad.Source("hba1c", s.Hba1c),
        };
        var before = await DocumentsFingerprintAsync(w.Tenant);

        if (code.Length > 0) await BadSaveAsync(w, doc, bad, code);
        else using (var response = await SaveRawAsync(w.Doctor, bad)) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);

        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
        if (what == "検査の単位が違う")
        {
            var row = RowsOf(await CandidatesOfAsync(w.Doctor, doc), s.Hba1c.Id)[0];
            Assert.Equal((false, "unit-mismatch"), ((bool)row["insertable"]!, (string)row["reason"]!));
        }
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-586")]
    public async Task DOC07_HZ586_when_the_administrator_mapped_the_wrong_item_the_physician_sees_the_name_and_code_of_the_source()
    {
        var w = await WorldAsync();
        var yesterday = Yesterday(w.Q.C);
        // LDL という名前の欄に、HDL の符号を対応させた様式（単位は同じ）
        await ImportOkAsync(w.Clerk, Batch(R("Q-7", "", "", w.Today, item: "HDLC", itemName: "HDLコレステロール", value: "58", unit: "mg/dL", low: "40", high: "90", collected: yesterday, reported: yesterday)));
        var report = await ReportIdAsync(w.Q.C, "Q-7");
        AssertSuccess(await LinkNoOrderAsync(w.Q.C, report, w.P1));
        await ReviewCurrentOkAsync(w.Doctor, report, w.P1);
        var template = await CreateTemplateOkAsync(w.Admin, "other", "対応を誤った様式", F("identity", "patient_identity", "患者"), FromLab(w.Q, "ldl", "LDLコレステロール", "HDLC", "mg/dL"));
        var hdl = await LabAsync(report, "HDLC");
        var doc = await NewDocAsync(w.Doctor, w.E1, w.P1, template);

        var row = RowsOf(await CandidatesOfAsync(w.Doctor, doc), hdl.Id)[0].ToJsonString(Plain);
        foreach (var shown in new[] { "HDLコレステロール", "HDLC" }) Assert.Contains(shown, row, StringComparison.Ordinal);

        doc = await SaveDocAsync(w.Doctor, doc.Source("ldl", hdl));
        var version = await FinalizeDocAsync(w.Doctor, doc);
        var field = FieldIn(VersionIn(await GetVersionAsync(w.Doctor, doc, version), version), "ldl").ToJsonString(Plain);
        foreach (var shown in new[] { "HDLコレステロール", "HDLC" }) Assert.Contains(shown, field, StringComparison.Ordinal);
    }

    // ---------- DOC-08：手で直した値と、残る値 ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-587")]
    [Trait("Hazard", "HZ-597")]
    public async Task DOC08_HZ587_a_value_corrected_by_hand_is_told_apart_from_its_source_and_does_not_take_the_date_of_the_source()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var doc = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("weight", s.Weight).Value("bmi", "26.6"));
        static JsonObject Field(JsonNode json, string key) => FieldIn(json["draft"]!, key);
        Assert.Equal("inserted", (string)Field(await GetDocAsync(w.Doctor, doc), "weight")["origin"]!);

        doc = await SaveDocAsync(w.Doctor, doc.Value("weight", "71.9"));
        var read = await GetDocAsync(w.Doctor, doc);
        var edited = Field(read, "weight");
        Assert.Equal(("edited", "71.9", null), ((string)edited["origin"]!, (string)edited["value"]!, (string?)edited["valueDate"]));
        Assert.Contains("72.5", edited.ToJsonString(Plain), StringComparison.Ordinal); // 出所の値を並べる
        var manual = Field(read, "bmi");
        Assert.Equal(("manual", "26.6", null), ((string)manual["origin"]!, (string)manual["value"]!, (string?)manual["valueDate"]));

        doc = await SaveDocAsync(w.Doctor, doc.Value("weight", "71.9", w.Today).Value("bmi", "26.6", DaysFrom(w.Today, -3)));
        Assert.Equal((w.Today, DaysFrom(w.Today, -3)), ((string)(await DraftFieldAsync(doc, "weight"))["value_date"]!, (string)(await DraftFieldAsync(doc, "bmi"))["value_date"]!));

        // 元の値に戻すと差し込みに戻る（日付は持てない）
        await BadSaveAsync(w, doc, (await LoadAsync(doc.Id)).Value("weight", "72.5", w.Today), "value-date-not-allowed");
        doc = await SaveDocAsync(w.Doctor, doc.Value("weight", "72.5"));
        Assert.Equal("inserted", (string)Field(await GetDocAsync(w.Doctor, doc), "weight")["origin"]!);
        // 今日より後の日付
        await BadSaveAsync(w, doc, (await LoadAsync(doc.Id)).Value("weight", "71.9", DaysFrom(w.Today, 1)), "value-date-in-future");
        await BadSaveAsync(w, doc, (await LoadAsync(doc.Id)).Value("bmi", "26.6", DaysFrom(w.Today, 1)), "value-date-in-future");

        var version = await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, (await LoadAsync(doc.Id)).Value("weight", "71.9")));
        var final = FieldIn(VersionIn(await GetVersionAsync(w.Doctor, doc, version), version), "weight");
        Assert.Equal(("edited", "71.9", null), ((string)final["origin"]!, (string)final["value"]!, (string?)final["valueDate"]));
    }

    [Theory]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-583")]
    [Trait("Hazard", "HZ-587")]
    [InlineData("外す", false)]
    [InlineData("入れ替える", false)]
    [InlineData("外す", true)]
    [InlineData("入れ替える", true)]
    public async Task DOC08_HZ587_when_a_source_is_removed_or_replaced_no_value_is_accepted_with_it_and_nothing_of_the_old_value_remains(string change, bool editedFirst)
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var next = await PreinterviewAsync(w.Q, w.P1, await SecondEncounterAsync(w.Q, w.P1), (Weight, "68.8"), (Sbp, "133"), (Dbp, "81"));
        var (nextWeight, nextSbp, nextDbp) = (await PreAsync(next, Weight), await PreAsync(next, Sbp), await PreAsync(next, Dbp));
        var doc = await SaveDocAsync(w.Doctor, (await PlanAsync(w)).Source("weight", s.Weight).Source("bp", s.Sbp, s.Dbp.Id));
        if (editedFirst) doc = await SaveDocAsync(w.Doctor, doc.Value("weight", "55.5", w.Today).Value("bp", "177", w.Today, "99"));

        Doc Changed(Doc d) => change == "外す" ? d.Source("weight", null).Source("bp", null) : d.Source("weight", nextWeight).Source("bp", nextSbp, nextDbp.Id);
        foreach (var (field, name, value) in new[]
                 {
                     ("weight", "value", "72.5"), ("weight", "value", "68.8"), ("weight", "value", "55.5"), ("weight", "valueDate", w.Today),
                     ("bp", "value", "152"), ("bp", "value2", "81"), ("bp", "value2", "99"), ("bp", "valueDate", w.Today),
                 })
        {
            var bad = Changed(await LoadAsync(doc.Id));
            bad[field][name] = value;
            await BadSaveAsync(w, doc, bad, "value-with-source-change");
        }

        await SaveDocAsync(w.Doctor, Changed(await LoadAsync(doc.Id)));

        var (weight, bp) = (await DraftFieldAsync(doc, "weight"), await DraftFieldAsync(doc, "bp"));
        Assert.Equal(change == "外す" ? (null, null, null) : ("68.8", "133", "81"), ((string?)weight["value_text"], (string?)bp["value_text"], (string?)bp["value2_text"]));
        Assert.Equal((null, null), ((string?)weight["value_date"], (string?)bp["value_date"]));
        foreach (var row in new[] { weight, bp })
            foreach (var old in new[] { "72.5", "55.5", "152", "177" }) Assert.DoesNotContain($"\"{old}\"", row.ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "REQ-331")]
    [InlineData("7,4")]
    [InlineData("約7")]
    [InlineData("-7")]
    [InlineData("7.4 %")]
    [InlineData("12345678901")]
    [InlineData("7.4H")]
    public async Task DOC08_a_value_typed_by_hand_is_only_digits_a_point_and_a_leading_less_or_greater(string value)
    {
        var w = await WorldAsync();
        var doc = await PlanAsync(w);
        var before = await DocumentsFingerprintAsync(w.Tenant);
        using (var response = await SaveRawAsync(w.Doctor, (await LoadAsync(doc.Id)).Value("bmi", value))) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
        foreach (var good in new[] { "<0.5", ">200", "7.40" }) await SaveDocAsync(w.Doctor, (await LoadAsync(doc.Id)).Value("bmi", good));
        Assert.Equal("7.40", (string)(await DraftFieldAsync(doc, "bmi"))["value_text"]!);
    }

    // ---------- DOC-09：前回の写し ----------

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-584")]
    [Trait("Hazard", "HZ-593")]
    public async Task DOC09_HZ584_the_goal_the_focus_and_the_guidance_are_copied_with_where_they_came_from_and_nothing_else()
    {
        var w = await WorldAsync();
        var s = await SourcesAsync(w);
        var previous = await SaveDocAsync(w.Doctor, WithValues(await PlanAsync(w), s).Text("behavior", "架空の行動目標").Value("bmi", "26.6").Select("focus", "diet", "drug").Check("understood"));
        var source = await FinalizeDocAsync(w.Doctor, previous);
        var doc = await NewDocAsync(w.Doctor, w.E1, w.P1, w.Care);
        Assert.Null(doc.Round); // 回は空で始まる

        await CopyAsync(w.Doctor, doc, source, ["goal", "behavior", "guidance", "focus"]);

        var copied = await LoadAsync(doc.Id);
        Assert.Equal(("架空の目標甲", "架空の行動目標", "架空の指導甲"), ((string)copied["goal"]["text"]!, (string)copied["behavior"]["text"]!, (string)copied["guidance"]["text"]!));
        Assert.Equal(["diet", "drug"], copied["focus"]["selected"]!.AsArray().Select(x => (string)x!).Order(StringComparer.Ordinal));
        Assert.Equal("", (string?)copied["achievement"]["text"] ?? "");
        Assert.Empty(copied["main_disease"]["selected"]!.AsArray());
        Assert.Null(copied.Round);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM documents.draft_source WHERE document_id = @d", ("d", Guid.Parse(doc.Id))));
        foreach (var key in new[] { "height", "weight", "bp", "hba1c", "bmi" }) Assert.Null((string?)copied[key]["value"]);
        foreach (var key in new[] { "goal", "behavior", "guidance", "focus" }) Assert.Equal(source, (string?)(await DraftFieldAsync(doc, key))["copied_from_version_id"]);
        Assert.Null((string?)(await DraftFieldAsync(doc, "achievement"))["copied_from_version_id"]);

        // 値・主病・達成の状況・回・理解の確かめは、名指しても写さない
        foreach (var key in new[] { "weight", "main_disease", "achievement", "round", "understood", "entry" })
        {
            using var response = await CopyRawAsync(w.Doctor, await LoadAsync(doc.Id), source, [key]);
            Assert.True((int)response.StatusCode is 200 or 400, $"{key}：{(int)response.StatusCode}");
        }

        var still = await LoadAsync(doc.Id);
        Assert.Equal("", (string?)still["achievement"]["text"] ?? "");
        Assert.Empty(still["main_disease"]["selected"]!.AsArray());
        Assert.Null((string?)still["weight"]["value"]);
        Assert.False((bool)still["understood"]["checked"]!);
        Assert.Null(still.Round);

        // 写した後に直しても、写した元は残る
        await SaveDocAsync(w.Doctor, still.Text("goal", "今回の目標"));
        Assert.Equal(source, (string?)(await DraftFieldAsync(doc, "goal"))["copied_from_version_id"]);
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-584")]
    public async Task DOC09_HZ584_another_patients_plan_an_old_version_and_a_cancelled_document_cannot_be_copied_from()
    {
        var w = await WorldAsync();
        var (_, theirs) = await FinalPlanAsync(w, w.E2, w.P2, "目印乙の目標");
        var b = await WorldAsync("kakuu-02", "架空第二クリニック", 50);
        var (_, elsewhere) = await FinalPlanAsync(b, goal: "目印丙の目標");
        var (old, v1) = await FinalPlanAsync(w);
        var correction = await CorrectAsync(w.Doctor, old, v1);
        correction.CorrectionReason = "架空の理由：直し";
        var v2 = await FinalizeDocAsync(w.Doctor, await SaveDocAsync(w.Doctor, correction.Text("goal", "直した目標")));
        var (gone, goneVersion) = await FinalPlanAsync(w);
        await CancelDocAsync(w.Doctor, gone, goneVersion);
        var letter = await FinalizeDocAsync(w.Doctor, await LetterAsync(w));
        var doc = await NewDocAsync(w.Doctor, w.E1, w.P1, w.Care);

        foreach (var wrong in new[] { theirs, elsewhere, Guid.NewGuid().ToString() })
        {
            var (raw, _) = await RefusedAsync(w, doc, 1, HttpStatusCode.Conflict, "copy-source-not-of-patient", () => CopyRawAsync(w.Doctor, doc, wrong, ["goal", "guidance"]));
            Assert.DoesNotContain("目印", raw, StringComparison.Ordinal);
        }

        foreach (var stale in new[] { v1, goneVersion }) await RefusedAsync(w, doc, 0, HttpStatusCode.Conflict, "copy-source-not-current", () => CopyRawAsync(w.Doctor, doc, stale, ["goal"]));
        var before = await DocumentsFingerprintAsync(w.Tenant);
        using (var kind = await CopyRawAsync(w.Doctor, doc, letter, ["goal"])) Assert.False(kind.IsSuccessStatusCode, "紹介状から写せた"); // 写す元は療養計画書だけ
        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
        Assert.Equal("直した目標", (string)(await CopyAsync(w.Doctor, doc, v2, ["goal"]))["goal"]["text"]!); // 対照
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-593")]
    public async Task DOC09_a_field_that_already_has_text_is_replaced_only_when_it_is_named_and_missing_fields_are_told()
    {
        var w = await WorldAsync();
        var (_, source) = await FinalPlanAsync(w);
        var doc = await SaveDocAsync(w.Doctor, (await NewDocAsync(w.Doctor, w.E1, w.P1, w.Care)).Text("goal", "書きかけの目標"));

        var kept = await CopyRawAsync(w.Doctor, doc, source, ["goal", "guidance"]);
        Assert.True((int)kept.StatusCode is 200 or 409, $"{(int)kept.StatusCode}");
        kept.Dispose();
        doc = await LoadAsync(doc.Id);
        Assert.Equal("書きかけの目標", (string)doc["goal"]["text"]!);
        Assert.Null((string?)(await DraftFieldAsync(doc, "goal"))["copied_from_version_id"]);
        doc = await CopyAsync(w.Doctor, doc, source, ["goal", "guidance"], "goal", "guidance");
        Assert.Equal(("架空の目標甲", "架空の指導甲"), ((string)doc["goal"]["text"]!, (string)doc["guidance"]["text"]!));

        // 写す先の様式に、合う欄がない
        var template = await CreateTemplateOkAsync(w.Admin, "care_plan", "架空の短い療養計画書", F("identity", "patient_identity", "患者"), F("goal", "text", "目標", "goal"));
        var narrow = await NewDocAsync(w.Doctor, await SecondEncounterAsync(w.Q, w.P1), w.P1, template);
        using var response = await CopyRawAsync(w.Doctor, narrow, source, ["goal", "guidance"]);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, raw);
        Assert.Contains("\"guidance\"", raw, StringComparison.Ordinal); // 写せなかった欄の符号
        Assert.DoesNotContain("架空の目標甲", raw, StringComparison.Ordinal); // 写した文は応答に入れない
    }

    // ---------- DOC-35：病名・処方の文と、候補の切れ ----------

    private async Task<string> SourceTextAsync(Doc doc, Src source) =>
        (string)(await ScalarAdminAsync("SELECT to_jsonb(s)::text FROM documents.draft_source s WHERE s.document_id = @d AND s.source_id = @s AND s.removed_revision IS NULL", ("d", Guid.Parse(doc.Id)), ("s", Guid.Parse(source.Id))))!;

    [Fact]
    [Trait("Req", "REQ-330")]
    [Trait("Hazard", "HZ-598")]
    public async Task DOC35_HZ598_a_suspected_disease_is_written_as_suspected_with_its_start_and_outcome()
    {
        var w = await WorldAsync();
        var (_, plain) = await DiseaseAsync(w, w.E1, w.P1, "架空の病名甲");
        var (_, suspected) = await DiseaseAsync(w, w.E1, w.P1, "架空の病名乙", suspected: true);
        var (id, first) = await DiseaseAsync(w, w.E1, w.P1, "架空の病名丙");
        var ended = await ChangeDiseaseAsync(w, w.E1, w.P1, id, first.Id, "outcome", DiseaseOf("架空の病名丙", outcome: "cured", on: w.Today));
        var doc = await SaveDocAsync(w.Doctor, (await LetterAsync(w)).List("diseases", plain, suspected, ended));

        Assert.DoesNotContain("疑い", await SourceTextAsync(doc, plain), StringComparison.Ordinal);
        Assert.Contains("架空の病名乙の疑い", await SourceTextAsync(doc, suspected), StringComparison.Ordinal);
        foreach (var source in new[] { plain, suspected, ended }) Assert.Matches(@"2025.{1,3}0?4.{1,3}0?1", await SourceTextAsync(doc, source)); // 開始日
        Assert.Contains("治癒", await SourceTextAsync(doc, ended), StringComparison.Ordinal);
    }

    /// <summary>
    /// 処方の行の、量の名前・数字・単位・基準が組で文に出て、同じ処方の処方箋の行（量の名前・分量・用法）と同じ書き方であること。
    /// 期待値は処方箋の規則（prescription-slips.md 6.1・6.2）の文字そのもので書き、実際の処方箋の刷る前の見本（8.1 の preview）とも照らす。
    /// 量の名前と分量、用法の各部分の間の区切り（空白・「：」・改行）だけは問わない。基準の語は、設計メモ 4節の「処方箋と同じ1つの関数を通す」により、原薬量は「【原薬量】」。
    /// 処方箋なら刷れない行（1回量が求まらない・投与総量がない）は、見本にないことと、文から落ちずに、医師が入れた量の数字と「計算できない」「記載なし」が出ることを確かめる。
    /// </summary>
    [Theory]
    [Trait("Req", "REQ-330")]
    [Trait("Hazard", "HZ-598")]
    [Trait("Hazard", "HZ-563")]
    [InlineData("1回量・製剤量", "1日分量", "4.5錠（製剤量）", "1回1.5錠（製剤量）", true)]
    [InlineData("1日量・製剤量", "1日分量", "4.5錠（製剤量）", "1回1.5錠（製剤量）", true)]
    [InlineData("1回量・成分量", "1日分量", "750mg【原薬量】", "1回250mg【原薬量】", true)]
    [InlineData("時点ごと", "1日分量", "時点ごとに異なる", "1回 朝6単位・昼4単位・夕5単位（製剤量）", true)]
    [InlineData("頓用", "1回分量", "1錠（製剤量）", "1回1錠（製剤量）", true)]
    [InlineData("投与総量", "投与総量", "3キット（製剤量）", "1回 朝6単位・昼4単位・夕5単位（製剤量）", true)]
    [InlineData("1回量が求まらない", "1日分量", "1錠（製剤量）", "1回量：計算できない", false)]
    [InlineData("投与総量がない", "投与総量", "記載なし", "1回 朝6単位・昼4単位・夕5単位（製剤量）", false)]
    public async Task DOC35_HZ598_HZ563_every_amount_is_written_with_its_name_number_unit_and_basis_as_on_the_prescription_slip_and_no_line_is_dropped(
        string form, string label, string quantity, string once, bool printable)
    {
        var w = await WorldAsync();
        var timed = PerTiming("unit", "product", ("morning", "6"), ("noon", "4"), ("evening", "5"));
        var line = form switch
        {
            "1回量・製剤量" => Line(w.Drugs, 2, DrugA, Uniform("1.5")),
            "1日量・製剤量" => Line(w.Drugs, 2, DrugA, Uniform("4.5", per: "daily")),
            "1回量・成分量" => Line(w.Drugs, 2, DrugA, Uniform("250", "mg", substance: "ingredient")),
            "時点ごと" or "投与総量" or "投与総量がない" => Line(w.Drugs, 2, DrugInsulin, timed),
            "頓用" => Line(w.Drugs, 2, DrugA, Uniform("1"), Prn, "10", "times"),
            _ => Line(w.Drugs, 2, DrugA, Uniform("1", per: "daily"), Tid), // 1日1錠を3回に分けられない
        };
        if (form.StartsWith("投与総量", StringComparison.Ordinal))
        {
            // 試験のマスタのインスリンは内服なので、注射にして投与総量の単位（キット）を付ける
            await ExecAdminAsync("""
                SET session_replication_role = replica;
                UPDATE orders.drug SET route = 'injection' WHERE release_id = @r AND code = @c;
                INSERT INTO orders.drug_total_unit (tenant_id, release_id, drug_code, unit_code, unit_label, decimals) VALUES (@t, @r, @c, 'kit', 'キット', 0);
                """, ("t", w.Tenant), ("r", w.Drugs.DrugRelease), ("c", DrugInsulin));
            line["total"] = new JsonObject { ["amount"] = "3", ["unit"] = "kit" };
        }

        var (rx, revision) = await CreateRxOkAsync(w.Doctor, w.E1, w.P1);
        revision = await SaveRxOkAsync(w.Doctor, rx, w.P1, w.E1, revision, Line(w.Drugs, 1, DrugZ, Uniform("2"), Qd, "28"), line);
        var source = new Src(RxSource, await FinalizeRxOkAsync(w.Doctor, rx, w.P1, w.E1, revision));
        if (form == "投与総量がない")
        {
            // 投与総量を求める前に確定した行の形（今は確定で止まるので、後から消す。Issue541SlipContentTests の PS16 と同じ道）
            await ExecAdminAsync("""
                SET session_replication_role = replica;
                UPDATE orders.prescription_line SET total_amount = NULL, total_unit = NULL, total_unit_decimals = NULL WHERE tenant_id = @t AND line_no = 2;
                """, ("t", w.Tenant));
        }

        var doc = await SaveDocAsync(w.Doctor, (await LetterAsync(w)).List("drugs", source));

        var text = Packed(await SourceTextAsync(doc, source));
        var (first, second) = (Packed("降圧薬Z錠"), Packed(form is "時点ごと" or "投与総量" or "投与総量がない" ? "架空インスリン注" : DrugAName));
        var (at1, at2) = (text.IndexOf(first, StringComparison.Ordinal), text.IndexOf(second, StringComparison.Ordinal));
        Assert.True(at1 >= 0 && at2 > at1, $"{form}：処方の行が落ちたか、順が違う：{text}"); // 刷れない行も落ちない
        AssertAmounts(text[at1..at2], "1日分量", "2錠（製剤量）", "1回2錠（製剤量）"); // 別の行の量を拾わないよう、薬の名前で区切って見る
        AssertAmounts(text[at2..], label, quantity, once);

        // 同じ処方の処方箋（刷る前の見本）の行と、量の名前・分量・用法・日数か回数まで同じ
        var slips = await ReadAsync(await w.Clerk.GetAsync($"{Enc}/{w.E1}/prescription-slips"));
        var entry = slips["prescriptions"]!.AsArray().Single(x => (string?)x!["prescriptionId"] == rx)!;
        var lines = entry["preview"]!["pages"]!.AsArray().SelectMany(p => p!["lines"]!.AsArray()).ToDictionary(l => (int)l!["lineNo"]!, l => l!);
        Assert.Equal(printable ? [1, 2] : [1], lines.Keys.Order());
        foreach (var (no, slip) in lines)
        {
            var part = no == 1 ? text[at1..at2] : text[at2..];
            var (slipLabel, slipQuantity) = ((string)slip["quantityLabel"]!, (string)slip["quantityText"]!);
            if (no == 2) Assert.Equal((label, true), (slipLabel, slipQuantity.StartsWith(quantity, StringComparison.Ordinal))); // 試験の期待値が処方箋と同じ
            // 「（用法及び用量の欄）」は処方箋の欄を指す言葉なので、文書の文にあってもなくてもよい
            AssertAmounts(part, slipLabel, slipQuantity.Replace("（用法及び用量の欄）", "", StringComparison.Ordinal), ((string)slip["directionsText"]!).Split('　'));
        }
    }

    /// <summary>空白と改行を除く（区切りの違いだけを許す）。DB の行は JSON の文字なので、改行は「\n」と書かれている。</summary>
    private static string Packed(string text) => System.Text.RegularExpressions.Regex.Replace(text.Replace("\\n", "", StringComparison.Ordinal), @"\s", "");

    /// <summary>量の名前のすぐ後にその数字・単位・基準が続き、用法の側の各部分も文字のとおりに出る。</summary>
    private static void AssertAmounts(string part, string label, string quantity, params string[] directions)
    {
        var pair = $"{System.Text.RegularExpressions.Regex.Escape(Packed(label))}[：:]?{System.Text.RegularExpressions.Regex.Escape(Packed(quantity))}";
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(part, pair), $"「{label}」と「{quantity}」が組で出ていない：{part}");
        foreach (var words in directions) Assert.True(part.Contains(Packed(words), StringComparison.Ordinal), $"「{words}」がない：{part}");
    }

    [Fact]
    [Trait("Req", "REQ-331")]
    [Trait("Hazard", "HZ-598")]
    public async Task DOC35_HZ598_when_the_candidates_are_cut_it_is_told_and_the_rest_can_be_read()
    {
        var w = await WorldAsync();
        // 上限の数は設計メモに書かれていない（引用の候補は既定 200・最大 500）。1日に1件、600日分の予診があれば、必ず切れる
        var dayOf = await ManyPreinterviewsAsync(await PreinterviewAsync(w.Q, w.P1, w.E1, (Weight, "72.5")), 600);
        var doc = await PlanAsync(w);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var (before, truncated, pages) = ("", true, 0);

        while (truncated)
        {
            var page = CandidateField(await ReadAsync(await w.Doctor.GetAsync(At(doc, "/source-candidates") + before)), "weight");
            var rows = Objects(page).Where(o => o.ContainsKey("insertable")).Select(o => (string)o["sourceId"]!).ToArray();
            Assert.True(rows.Length > 0 && rows.All(seen.Add), "続きの読みが進まない、または同じ行が2回出た");
            Assert.Equal(rows.OrderByDescending(id => dayOf[id], StringComparer.Ordinal), rows); // 日付の新しい順
            truncated = (bool)page["truncated"]!;
            if (++pages == 1) Assert.True(truncated, "601件を1回で返した（上限がない）か、切れたことを言わない");
            before = $"&before={rows.Min(id => dayOf[id])}"; // その日より前
        }

        var all = dayOf.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.True(all.SetEquals(seen), $"切れたと言わないのに、候補が足りない（{seen.Count}／{all.Count}）");
    }
}
