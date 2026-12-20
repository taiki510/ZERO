using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 注射・外用の投与総量を処方に入れ、確定で揃っていることを求める（#911、M3-12b、リスクA）の受入試験のうち、API で確かめるもの。
/// 実装より先に qa が、実装者とは独立に書いた。
/// 受入条件（設計メモ docs/specs/prescription-slips.md）：
/// PS-43（投与総量の単位でない単位・桁を超える値・片方だけの投与総量の行が API で 400。内服に入れると拒む。注射・外用の行は投与総量がないと揃わず確定が 400。写すと投与総量も写る）、
/// PS-16 の処方の側（注射・外用の薬の行に投与総量がない処方は確定で止まる。行の版によらない。止まった古い版の処方は、訂正で今の版の薬を選び直して投与総量を入れると確定できる）、
/// 3.4 の R9（2026.12.4 の単位の一覧が読み込まれていない環境では、注射の処方は確定で止まり、その応答で「マスタの更新が要る」と見分けられる）、
/// 3.5（頓用の行の 400）、7.6（review の行の total、写す・訂正で写す）、5.2（写すときの「今の版に同じ内容」に投与総量の単位の集まりを足す）。
/// DB の守りは Issue911TotalQuantityDatabaseTests、マスタの読み込みは Issue911TotalUnitMasterTests、書き出しは TenantExport/Issue911TotalQuantityExportTests、
/// 順番を入れ替えても成り立つことは Issue911TotalQuantityOrderIndependenceTests。推測した点は <see cref="Issue911TotalQuantityTestBase"/> の T1〜T6。
/// </summary>
[Trait("Issue", "911")]
public sealed class Issue911TotalQuantityAcceptanceTests : Issue911TotalQuantityTestBase
{
    private static readonly int[] OnlyLine1 = [1];
    private static readonly int[] Lines2And4 = [2, 4];
    private static readonly int[] Lines1And2 = [1, 2];

    // ======================= 入れて、揃って、確定できる（PS-43 の正の側、7.6 の review） =======================

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Req", "REQ-402-10")]
    [Trait("Hazard", "HZ-114")]
    public async Task PS43_an_insulin_line_with_a_total_in_kits_is_saved_complete_shown_next_to_the_review_and_kept_in_the_finalized_version()
    {
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (rx, revision) = await EmptyRxAsync(s, p, e);

        var saved = await SaveRxAsync(s.Physician, rx, RxSaveBody(p, e, revision, InsulinLine(m, 1, "3", "kit"), StandardLine(m, 2)));

        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
        var savedJson = (await JsonOf(saved))!;
        // 保存の応答の review：投与総量の行には total（amount・unitLabel）、内服の行にはない（7.6）
        var (reviewAmount, _, reviewLabel) = TotalValues(ReviewLine(savedJson, 1));
        Assert.Equal(3m, reviewAmount);
        Assert.Equal("キット", reviewLabel);
        Assert.Null(TotalOf(ReviewLine(savedJson, 2)));

        // 一覧：揃っている、行の total（amount・unit・unitLabel）、review の total
        var draft = (await ListRxOkAsync(s.Physician, e))["myDrafts"]![0]!;
        Assert.True(draft["complete"]!.GetValue<bool>());
        var line1 = draft["lines"]!.AsArray().Single(l => (int)l!["lineNo"]! == 1)!;
        Assert.Equal((3m, "kit", "キット"), TotalValues(line1));
        Assert.Null(TotalOf(draft["lines"]!.AsArray().Single(l => (int)l!["lineNo"]! == 2)!));
        Assert.Equal(3m, TotalValues(ReviewLine(draft, 1)).Amount);
        Assert.Equal("キット", TotalValues(ReviewLine(draft, 1)).Label);
        Assert.Empty(ReviewLine(draft, 1)["blocking"]!.AsArray());

        // DB：投与総量の3つの列（5.3）。内服の行は3つとも NULL
        var draftContent = await DraftContentIdAsync(rx);
        Assert.Equal("3.0000|kit|0", await TotalColumnsAsync(draftContent, 1));
        Assert.Equal("-|-|-", await TotalColumnsAsync(draftContent, 2));

        // 確定でき、版の行に同じ投与総量が残る。一覧の確定した処方の行にも出る
        var finalize = await FinalizeRxAsync(s.Physician, rx, p, e, (int)savedJson["revision"]!);
        Assert.True(finalize.StatusCode == HttpStatusCode.OK, await finalize.Content.ReadAsStringAsync(Ct));
        var versionId = (string)(await JsonOf(finalize))!["versionId"]!;
        Assert.Equal("3.0000|kit|0", await TotalColumnsAsync(await VersionContentIdAsync(versionId), 1));
        var finalizedLine = (await ListRxOkAsync(s.Physician, e))["finalized"]![0]!["lines"]!.AsArray().Single(l => (int)l!["lineNo"]! == 1)!;
        Assert.Equal((3m, "kit", "キット"), TotalValues(finalizedLine));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-114")]
    public async Task PS43_external_lines_ointment_in_grams_with_one_decimal_and_patch_in_sheets_with_totals_are_complete_and_finalize()
    {
        var (s, m, p, e) = await OneTotalEncounterAsync();

        var (_, versionId) = await FinalizedWithAsync(s, p, e, OintmentLine(m, 1, "12.5", "g"), PatchLine(m, 2, "14", "sheet"), StandardLine(m, 3));

        var content = await VersionContentIdAsync(versionId);
        Assert.Equal("12.5000|g|1", await TotalColumnsAsync(content, 1));
        Assert.Equal("14.0000|sheet|0", await TotalColumnsAsync(content, 2));
        Assert.Equal("-|-|-", await TotalColumnsAsync(content, 3));
    }

    [Fact]
    [Trait("Req", "REQ-402-12")]
    public async Task PS43_full_width_digits_in_the_total_are_normalized_like_the_dose_and_saved_as_half_width()
    {
        // 投与総量も量と同じく文字列で受け、DoseAmount.Parse(text, decimals) で読む（5.3。prescriptions.md 4.4 の2：全角の数字は半角に直す）
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (rx, revision) = await EmptyRxAsync(s, p, e);

        var saved = await SaveRxAsync(s.Physician, rx, RxSaveBody(p, e, revision, InsulinLine(m, 1, "　３ ", "kit")));

        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Ct));
        Assert.Equal("3.0000|kit|0", await TotalColumnsAsync(await DraftContentIdAsync(rx), 1));
    }

    // ======================= 入力の誤り・取り違えを狙う入力（PS-43。HZ-114） =======================

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Req", "REQ-402-4")]
    [Trait("Hazard", "HZ-114")]
    [InlineData(Insulin, "1.5", "kit", "too-many-decimals", 0)]   // キットは0桁。丸めない
    [InlineData(Ointment, "12.55", "g", "too-many-decimals", 1)]  // 軟膏の g は1桁
    [InlineData(Insulin, "0", "kit", "not-positive", null)]
    [InlineData(Insulin, "-1", "kit", "not-a-number", null)]
    [InlineData(Insulin, "1,5", "kit", "comma-not-allowed", null)]
    [InlineData(Insulin, "1e2", "kit", "not-a-number", null)]
    [InlineData(Insulin, "", "kit", "not-a-number", null)]
    [InlineData(Insulin, "3キット", "kit", "not-a-number", null)]
    public async Task PS43_a_total_amount_that_breaks_the_reading_rules_is_400_with_the_reason_and_nothing_is_saved(string drug, string amount, string unit, string code, int? allowedDecimals)
    {
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (rx, revision) = await EmptyRxAsync(s, p, e);
        var contentsBefore = await CountRxContentsAsync(s.Tenant);
        var line = drug == Insulin ? InsulinLine(m, 1, amount, unit) : OintmentLine(m, 1, amount, unit);

        var response = await SaveRxAsync(s.Physician, rx, RxSaveBody(p, e, revision, line));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = Assert.Single(await TotalErrorsOf(response), x => x.Code == code);
        Assert.Equal(1, error.LineNo);
        if (allowedDecimals is not null) Assert.Equal(allowedDecimals, error.AllowedDecimals);
        Assert.Equal(contentsBefore, await CountRxContentsAsync(s.Tenant));
        Assert.Equal(revision, (int)(await ListRxOkAsync(s.Physician, e))["myDrafts"]![0]!["revision"]!);
    }

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Req", "REQ-402-2")]
    [Trait("Hazard", "HZ-114")]
    [InlineData(Insulin, "unit")]     // インスリンの量の単位（1回量の単位）を投与総量の単位として送る
    [InlineData(Insulin, "g")]        // 別の薬（軟膏）の投与総量の単位
    [InlineData(Insulin, "sheet")]
    [InlineData(Insulin, "tablet")]
    [InlineData(Insulin, "KIT")]      // 大文字・小文字を直さない
    [InlineData(Insulin, "キット")]    // 表示名を符号の代わりに送る
    [InlineData(Ointment, "kit")]
    [InlineData(Patch, "g")]
    [InlineData(DrugA, "kit")]        // 内服（投与総量の単位を持たない薬）に投与総量を入れる
    [InlineData(DrugA, "tablet")]
    public async Task PS43_a_total_unit_that_is_not_a_total_unit_of_the_selected_drug_is_400_total_unit_not_allowed_and_nothing_is_saved(string drug, string unit)
    {
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (rx, revision) = await EmptyRxAsync(s, p, e);
        var line = drug switch
        {
            Insulin => InsulinLine(m, 1, "1", unit),
            Ointment => OintmentLine(m, 1, "1", unit),
            Patch => PatchLine(m, 1, "1", unit),
            _ => WithTotal(StandardLine(m, 1), "1", unit),
        };

        var response = await SaveRxAsync(s.Physician, rx, RxSaveBody(p, e, revision, line));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(await TotalErrorsOf(response), x => x.Code == "total-unit-not-allowed" && x.LineNo == 1);
        Assert.Equal(0, await CountLinesAsync(s.Tenant));
    }

    public static TheoryData<string, string> PartialTotals => new()
    {
        { "amount-only", """{ "amount": "3" }""" },
        { "unit-only", """{ "unit": "kit" }""" },
        { "unit-null", """{ "amount": "3", "unit": null }""" },
        { "amount-null", """{ "amount": null, "unit": "kit" }""" },
        { "empty", "{}" },
        { "number", """{ "amount": 3, "unit": "kit" }""" },                       // 量は文字列で受ける（数値は浮動小数点として読まれうる）
        { "substance", """{ "amount": "3", "unit": "kit", "substance": "ingredient" }""" }, // 投与総量の基準は常に製剤量（3.4）。基準を送らせない（T6）
        { "per", """{ "amount": "3", "unit": "kit", "per": "daily" }""" },
        { "not-object", "\"3 kit\"" },
    };

    [Theory]
    [MemberData(nameof(PartialTotals))]
    [Trait("Req", "REQ-511-2")]
    [Trait("Req", "REQ-402-10")]
    [Trait("Hazard", "HZ-114")]
    public async Task PS43_a_total_with_only_one_half_an_unknown_field_or_a_wrong_shape_is_400_and_nothing_is_saved(string why, string totalJson)
    {
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (rx, revision) = await EmptyRxAsync(s, p, e);
        var line = InsulinLine(m, 1, null);
        line["total"] = JsonNode.Parse(totalJson);

        var response = await SaveRxAsync(s.Physician, rx, RxSaveBody(p, e, revision, line));

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{why}：{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(0, await CountLinesAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-402-2")]
    [Trait("Hazard", "HZ-114")]
    public async Task PS43_a_total_unit_sent_as_the_dose_unit_is_400_unit_not_allowed_so_kits_never_become_a_once_or_daily_dose()
    {
        // 投与総量は1回量・1日量とは別の型・別の列（3.4 の C を採らない）。キットを1回量の単位として送っても量の型に入らない
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (rx, revision) = await EmptyRxAsync(s, p, e);
        foreach (var per in new[] { "once", "daily" })
        {
            var line = WithTotal(Line(m, 1, Insulin, Uniform("3", "kit", per), BeforeMeals, "28"), "3", "kit");
            var response = await SaveRxAsync(s.Physician, rx, RxSaveBody(p, e, revision, line));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains(await ErrorsOf(response), x => x.Code == "unit-not-allowed" && x.LineNo == 1);
        }

        Assert.Equal(0, await CountLinesAsync(s.Tenant));
    }

    // ======================= 揃わない行は確定で止まる（PS-43・PS-16 の処方の側） =======================

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-114")]
    [Trait("Hazard", "HZ-563")]
    [InlineData(Insulin)]
    [InlineData(Ointment)]
    [InlineData(Patch)]
    public async Task PS16_PS43_an_injection_or_external_line_without_a_total_is_saved_incomplete_and_finalize_is_400_total_quantity_missing_with_its_line(string drug)
    {
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (rx, revision) = await EmptyRxAsync(s, p, e);
        var line = drug switch { Insulin => InsulinLine(m, 1, null), Ointment => OintmentLine(m, 1, null), _ => PatchLine(m, 1, null) };

        revision = await SaveRxOkAsync(s.Physician, rx, p, e, revision, line); // 投与総量がまだない行は保存できる（下書き）

        var draft = (await ListRxOkAsync(s.Physician, e))["myDrafts"]![0]!;
        Assert.False(draft["complete"]!.GetValue<bool>()); // 7.6：complete は「投与総量が要る薬の行に投与総量がある」を足して決める
        Assert.NotEmpty(ReviewLine(draft, 1)["blocking"]!.AsArray());
        var finalize = await FinalizeRxAsync(s.Physician, rx, p, e, revision);
        Assert.Equal(HttpStatusCode.BadRequest, finalize.StatusCode);
        Assert.Equal(ProblemOf("prescription-incomplete"), await ProblemTypeAsync(finalize));
        Assert.Equal(OnlyLine1, LinesFlagged(await JsonOf(finalize), "total-quantity-missing"));
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS16_PS43_finalize_names_every_line_that_lacks_a_total_and_only_those_lines()
    {
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (rx, revision) = await EmptyRxAsync(s, p, e);
        revision = await SaveRxOkAsync(s.Physician, rx, p, e, revision,
            StandardLine(m, 1), InsulinLine(m, 2, null), PatchLine(m, 3, "14"), OintmentLine(m, 4, null), InsulinLine(m, 5, "2"));

        var finalize = await FinalizeRxAsync(s.Physician, rx, p, e, revision);

        Assert.Equal(HttpStatusCode.BadRequest, finalize.StatusCode);
        Assert.Equal(Lines2And4, LinesFlagged(await JsonOf(finalize), "total-quantity-missing"));
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));

        // 足りない行に入れると確定できる
        revision = await SaveRxOkAsync(s.Physician, rx, p, e, revision,
            StandardLine(m, 1), InsulinLine(m, 2, "1"), PatchLine(m, 3, "14"), OintmentLine(m, 4, "30"), InsulinLine(m, 5, "2"));
        Assert.Equal(HttpStatusCode.OK, (await FinalizeRxAsync(s.Physician, rx, p, e, revision)).StatusCode);
    }

    // ======================= 単位の一覧が読み込まれていないとき（3.4 の R9。PS-16 の処方の側、古い版） =======================

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS16_R9_without_the_total_unit_list_an_injection_line_cannot_take_a_total_and_finalize_stops_with_total_quantity_missing()
    {
        // 2026.12.4 を読み込む前の環境（今の版に、どの薬にも投与総量の単位がない＝2026.12.3 と同じ形）。注射の薬は投与経路で「要る」と判定される（行の版によらない。3.4 の S3）
        var (s, m, p, e) = await OneTotalEncounterAsync(withTotalUnits: false);
        var (rx, revision) = await EmptyRxAsync(s, p, e);

        var withTotal = await SaveRxAsync(s.Physician, rx, RxSaveBody(p, e, revision, InsulinLine(m, 1, "3", "kit")));
        Assert.Equal(HttpStatusCode.BadRequest, withTotal.StatusCode);
        Assert.Contains(await TotalErrorsOf(withTotal), x => x.Code == "total-unit-not-allowed" && x.LineNo == 1);

        revision = await SaveRxOkAsync(s.Physician, rx, p, e, revision, InsulinLine(m, 1, null), OintmentLine(m, 2, null), StandardLine(m, 3));
        Assert.False((await ListRxOkAsync(s.Physician, e))["myDrafts"]![0]!["complete"]!.GetValue<bool>());
        var finalize = await FinalizeRxAsync(s.Physician, rx, p, e, revision);
        Assert.Equal(HttpStatusCode.BadRequest, finalize.StatusCode);
        Assert.Equal(Lines1And2, LinesFlagged(await JsonOf(finalize), "total-quantity-missing"));
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS16_R9_the_finalize_400_tells_apart_a_missing_master_unit_list_from_a_total_the_physician_has_not_entered()
    {
        // 3.4 の R9：読み込まれていないときの total-quantity-missing の応答で「マスタの更新が要る」と分かる（医師が原因を取り違えて訂正を繰り返さない）。
        // 見分け方の項目名は受入テストを書いた時点の設計メモになかったので、行1について返すオブジェクト（行の番号を持つもの）の中身が、2つの場合で違うことを見る（ID は除いて比べる）。
        // 最後に、実装のPRで決まった理由の符号（totalQuantityCause）も照らす。
        var (s, mOld, p, e) = await OneTotalEncounterAsync(withTotalUnits: false);
        var (rxOld, revOld) = await EmptyRxAsync(s, p, e);
        revOld = await SaveRxOkAsync(s.Physician, rxOld, p, e, revOld, InsulinLine(mOld, 1, null));
        var unloaded = await FinalizeRxAsync(s.Physician, rxOld, p, e, revOld);
        Assert.Equal(HttpStatusCode.BadRequest, unloaded.StatusCode);
        var unloadedJson = await JsonOf(unloaded);
        Assert.Equal(OnlyLine1, LinesFlagged(unloadedJson, "total-quantity-missing"));

        // 2026.12.4 にあたる版を読み込んだ後：単位の一覧はあるが、医師が入れていない
        var mNew = await SeedTotalMastersAsync(s.Tenant, "2026.12.5");
        var (rxNew, revNew) = await EmptyRxAsync(s, p, e);
        revNew = await SaveRxOkAsync(s.Physician, rxNew, p, e, revNew, InsulinLine(mNew, 1, null));
        var notEntered = await FinalizeRxAsync(s.Physician, rxNew, p, e, revNew);
        Assert.Equal(HttpStatusCode.BadRequest, notEntered.StatusCode);
        var notEnteredJson = await JsonOf(notEntered);
        Assert.Equal(OnlyLine1, LinesFlagged(notEnteredJson, "total-quantity-missing"));

        Assert.NotEqual(LineEntries(notEnteredJson, 1), LineEntries(unloadedJson, 1));

        // 実装のPR（#945）で設計メモ（prescriptions.md 7.2）に項目名が入ったので、理由の符号そのもので見分ける（#943 の臨床安全の申し送り）。
        // 版の番号や薬の名前の違いだけでは通らない。
        Assert.Equal("master-update-required", (string?)Line1Problem(unloadedJson)["totalQuantityCause"]);
        Assert.Equal("not-entered", (string?)Line1Problem(notEnteredJson)["totalQuantityCause"]);
    }

    /// <summary>確定の 400 の <c>lineProblems</c> から行1のものを取る（prescriptions.md 7.2）。</summary>
    private static JsonObject Line1Problem(JsonNode? body)
    {
        var problems = body?["lineProblems"] as JsonArray;
        Assert.NotNull(problems);
        return Assert.IsType<JsonObject>(Assert.Single(problems, x => (int?)x?["lineNo"] == 1));
    }

    /// <summary>行の番号（名前に line を含む整数の項目）が lineNo のオブジェクトを、ID・traceId を伏せた JSON の文字列にして集める。</summary>
    private static SortedSet<string> LineEntries(JsonNode? body, int lineNo)
    {
        var result = new SortedSet<string>(StringComparer.Ordinal);
        void Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o:
                    if (o.Any(p => p.Key.Contains("line", StringComparison.OrdinalIgnoreCase) && p.Value is JsonValue v && v.TryGetValue<int>(out var n) && n == lineNo))
                    {
                        result.Add(Regex.Replace(o.ToJsonString(), "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", "<id>"));
                    }

                    foreach (var (key, child) in o)
                        if (key != "traceId") Walk(child);
                    break;
                case JsonArray a:
                    foreach (var child in a) Walk(child);
                    break;
            }
        }

        Walk(body);
        return result;
    }

    [Fact]
    [Trait("Req", "REQ-511-2")]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS16_a_finalized_version_whose_insulin_line_points_to_the_old_release_without_a_total_is_corrected_by_reselecting_the_current_drug_with_a_total()
    {
        // 前提：古い版のマスタ（2026.12.3 にあたる。投与総量の単位がない）のインスリンを指し、投与総量のない確定版（移行の前から残る処方）。
        // 新しい実装では API で作れないので、所有者の接続で版1を入れる（Issue540MigrationTests と同じ道）。
        var s = await SetUpReceptionAsync();
        var mOld = await SeedTotalMastersAsync(s.Tenant, "2026.12.3", withTotalUnits: false);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var p = patient.Id;
        var e = await CreateOkAsync(s.Clerk, CreateBody(p, s));
        var (rx, v1) = await InsertLegacyInsulinVersionAsync(s, mOld, p, e);
        var mNew = await SeedTotalMastersAsync(s.Tenant, "2026.12.4"); // 今の版にする
        var v1Fingerprint = await VersionFingerprintAsync(v1.ToString());

        // 訂正の下書き：古い版の薬の行は、今の版のインスリン（投与総量の単位がある）と同じ内容でないので、元の版を指したまま写り、印が付く（5.2・6.4 の3）
        var start = await StartCorrectionAsync(s.Physician, rx.ToString(), p, e, v1.ToString());
        Assert.True(start.StatusCode == HttpStatusCode.Created, await start.Content.ReadAsStringAsync(Ct));
        var correctionRevision = (int)(await JsonOf(start))!["revision"]!;
        var copied = (await ListRxOkAsync(s.Physician, e))["myDrafts"]![0]!["lines"]!.AsArray().Single()!;
        Assert.Equal(mOld.DrugRelease.ToString(), (string)copied["drugReleaseId"]!);
        Assert.Equal("release-outdated", (string?)copied["availability"]);
        Assert.Null(TotalOf(copied));

        // 古い版を指したままでは揃わない：そのまま理由をつけて保存して確定しても止まる。古い版の薬に投与総量を足すこともできない
        correctionRevision = await SaveCorrectionOkAsync(s, rx.ToString(), p, e, correctionRevision, ReadBackLine(copied));
        var stuck = await FinalizeRxAsync(s.Physician, rx.ToString(), p, e, correctionRevision);
        Assert.True((int)stuck.StatusCode is 400 or 409, await stuck.Content.ReadAsStringAsync(Ct));
        var oldWithTotal = await SaveRxAsync(s.Physician, rx.ToString(), CorrectionBody(p, e, correctionRevision, WithTotal(ReadBackLine(copied), "3", "kit")));
        Assert.True((int)oldWithTotal.StatusCode is 400 or 409, await oldWithTotal.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, await CountRxVersionsAsync(s.Tenant));

        // 今の版の薬を選び直して投与総量を入れると確定でき、版2の行は今の版を指し投与総量を持つ。版1は変わらない
        correctionRevision = await SaveCorrectionOkAsync(s, rx.ToString(), p, e, correctionRevision, InsulinLine(mNew, 1, "3", "kit"));
        var fixedUp = await FinalizeRxAsync(s.Physician, rx.ToString(), p, e, correctionRevision);
        Assert.True(fixedUp.StatusCode == HttpStatusCode.OK, await fixedUp.Content.ReadAsStringAsync(Ct));
        var v2 = (string)(await JsonOf(fixedUp))!["versionId"]!;
        Assert.Equal("3.0000|kit|0", await TotalColumnsAsync(await VersionContentIdAsync(v2), 1));
        Assert.Equal(mNew.DrugRelease, (Guid)(await ScalarAdminAsync("SELECT drug_release_id FROM orders.prescription_line WHERE content_id = @c", ("c", await VersionContentIdAsync(v2))))!);
        Assert.Equal(v1Fingerprint, await VersionFingerprintAsync(v1.ToString()));
    }

    // ======================= 写す・訂正で写す（PS-43「写すと投与総量も写る」、5.2、7.6） =======================

    [Fact]
    [Trait("Req", "REQ-403-1")]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-114")]
    public async Task PS43_copying_a_version_copies_each_lines_total_and_the_copy_is_complete_and_finalizes_with_the_same_totals()
    {
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (_, source) = await FinalizedWithAsync(s, p, e, InsulinLine(m, 1, "3", "kit"), OintmentLine(m, 2, "12.5", "g"), StandardLine(m, 3));

        // 写す元の候補の行にも total がある（5.3）
        var sourceItem = SourceItems(await SourcesOkAsync(s.Physician, e)).Single(i => (string?)i!["versionId"] == source)!;
        Assert.Equal((3m, "kit", "キット"), TotalValues(sourceItem["lines"]!.AsArray().Single(l => (int)l!["lineNo"]! == 1)!));

        var (copy, revision) = await CreateRxOkAsync(s.Physician, e, p, copyFromVersionId: source);

        var draft = (await ListRxOkAsync(s.Physician, e))["myDrafts"]!.AsArray().Single(d => (string?)d!["prescriptionId"] == copy)!;
        Assert.True(draft["complete"]!.GetValue<bool>());
        var lines = draft["lines"]!.AsArray();
        Assert.Equal((3m, "kit", "キット"), TotalValues(lines.Single(l => (int)l!["lineNo"]! == 1)!));
        Assert.Equal((12.5m, "g", "g"), TotalValues(lines.Single(l => (int)l!["lineNo"]! == 2)!));
        Assert.Null(TotalOf(lines.Single(l => (int)l!["lineNo"]! == 3)!));
        var copiedContent = await DraftContentIdAsync(copy);
        Assert.Equal("3.0000|kit|0", await TotalColumnsAsync(copiedContent, 1));
        Assert.Equal("12.5000|g|1", await TotalColumnsAsync(copiedContent, 2));
        Assert.Equal("-|-|-", await TotalColumnsAsync(copiedContent, 3));
        Assert.Equal(HttpStatusCode.OK, (await FinalizeRxAsync(s.Physician, copy, p, e, revision)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-403-3")]
    [Trait("Req", "REQ-511-2")]
    public async Task PS43_copying_after_the_master_changed_moves_a_line_to_the_current_release_only_when_its_total_unit_set_is_the_same()
    {
        // 5.2：写す・訂正で写すときの「今の版に同じ内容であるか」に、投与総量の単位の集まりが同じことを足す
        var (s, m1, p, e) = await OneTotalEncounterAsync();
        var (_, source) = await FinalizedWithAsync(s, p, e, InsulinLine(m1, 1, "3", "kit"), OintmentLine(m1, 2, "12.5", "g"));

        // (a) 投与総量の単位も含めて同じ内容の新しい版：どちらの行も今の版を指して写り、投与総量も写る
        var m2 = await SeedTotalMastersAsync(s.Tenant, "2026.12.5");
        var (copyA, revA) = await CreateRxOkAsync(s.Physician, e, p, copyFromVersionId: source);
        var linesA = (await ListRxOkAsync(s.Physician, e))["myDrafts"]!.AsArray().Single(d => (string?)d!["prescriptionId"] == copyA)!["lines"]!.AsArray();
        foreach (var l in linesA)
        {
            Assert.Equal(m2.DrugRelease.ToString(), (string)l!["drugReleaseId"]!);
            Assert.Equal("ok", (string?)l["availability"]);
        }

        Assert.Equal((3m, "kit", "キット"), TotalValues(linesA.Single(l => (int)l!["lineNo"]! == 1)!));
        Assert.Equal(HttpStatusCode.OK, (await FinalizeRxAsync(s.Physician, copyA, p, e, revA)).StatusCode);

        // (b) インスリンの投与総量の単位の集まりだけが違う新しい版（ペンを足した）：インスリンの行は元の版を指したまま写り印が付き、確定は止まる。軟膏の行は今の版へ
        var m3 = await SeedTotalMastersAsync(s.Tenant, "2026.12.6", extraInsulinTotal: ("pen", "ペン"));
        var (copyB, revB) = await CreateRxOkAsync(s.Physician, e, p, copyFromVersionId: source);
        var linesB = (await ListRxOkAsync(s.Physician, e))["myDrafts"]!.AsArray().Single(d => (string?)d!["prescriptionId"] == copyB)!["lines"]!.AsArray();
        var insulinB = linesB.Single(l => (int)l!["lineNo"]! == 1)!;
        Assert.Equal(m1.DrugRelease.ToString(), (string)insulinB["drugReleaseId"]!);
        Assert.Equal("release-outdated", (string?)insulinB["availability"]);
        Assert.Equal((3m, "kit", "キット"), TotalValues(insulinB)); // 元の版の単位のまま写る
        Assert.Equal(m3.DrugRelease.ToString(), (string)linesB.Single(l => (int)l!["lineNo"]! == 2)!["drugReleaseId"]!);
        var finalizeB = await FinalizeRxAsync(s.Physician, copyB, p, e, revB);
        Assert.Equal(HttpStatusCode.Conflict, finalizeB.StatusCode);
        Assert.Equal(ProblemOf("master-entry-unavailable"), await ProblemTypeAsync(finalizeB));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Req", "REQ-511-2")]
    [Trait("Hazard", "HZ-114")]
    public async Task PS43_a_correction_draft_copies_the_total_and_a_corrected_total_goes_into_the_new_version_while_the_old_version_keeps_its_own()
    {
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (rx, v1) = await FinalizedWithAsync(s, p, e, InsulinLine(m, 1, "3", "kit"));
        var v1Fingerprint = await VersionFingerprintAsync(v1);

        var start = await StartCorrectionAsync(s.Physician, rx, p, e, v1);
        Assert.True(start.StatusCode == HttpStatusCode.Created, await start.Content.ReadAsStringAsync(Ct));
        var revision = (int)(await JsonOf(start))!["revision"]!;
        var copied = (await ListRxOkAsync(s.Physician, e))["myDrafts"]![0]!["lines"]![0]!;
        Assert.Equal((3m, "kit", "キット"), TotalValues(copied));

        revision = await SaveCorrectionOkAsync(s, rx, p, e, revision, InsulinLine(m, 1, "4", "kit"));
        var finalize = await FinalizeRxAsync(s.Physician, rx, p, e, revision);
        Assert.True(finalize.StatusCode == HttpStatusCode.OK, await finalize.Content.ReadAsStringAsync(Ct));
        var v2 = (string)(await JsonOf(finalize))!["versionId"]!;

        Assert.Equal("4.0000|kit|0", await TotalColumnsAsync(await VersionContentIdAsync(v2), 1));
        Assert.Equal("3.0000|kit|0", await TotalColumnsAsync(await VersionContentIdAsync(v1), 1));
        Assert.Equal(v1Fingerprint, await VersionFingerprintAsync(v1));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Req", "REQ-511-2")]
    public async Task PS43_a_correction_that_removes_the_total_from_an_insulin_line_cannot_be_finalized()
    {
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (rx, v1) = await FinalizedWithAsync(s, p, e, InsulinLine(m, 1, "3", "kit"));
        var start = await StartCorrectionAsync(s.Physician, rx, p, e, v1);
        var revision = (int)(await JsonOf(start))!["revision"]!;

        revision = await SaveCorrectionOkAsync(s, rx, p, e, revision, InsulinLine(m, 1, null));
        var finalize = await FinalizeRxAsync(s.Physician, rx, p, e, revision);

        Assert.Equal(HttpStatusCode.BadRequest, finalize.StatusCode);
        Assert.Equal(OnlyLine1, LinesFlagged(await JsonOf(finalize), "total-quantity-missing"));
        Assert.Equal(1, await CountRxVersionsAsync(s.Tenant));
    }

    // ======================= 頓用の形（3.5。prescriptions.md 6.7 に足す） =======================

    [Fact]
    [Trait("Req", "REQ-402-11")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS3_5_an_as_needed_usage_with_a_daily_dose_is_400_as_needed_requires_once_and_nothing_is_saved()
    {
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (rx, revision) = await EmptyRxAsync(s, p, e);

        var response = await SaveRxAsync(s.Physician, rx, RxSaveBody(p, e, revision, Line(m, 1, DrugA, Uniform("1", "tablet", "daily"), Prn, "10", "times")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(await ErrorsOf(response), x => x.Code == "as-needed-requires-once" && x.LineNo == 1);
        Assert.Equal(0, await CountLinesAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-402-11")]
    [Trait("Hazard", "HZ-563")]
    public async Task PS3_5_an_as_needed_usage_given_in_days_is_400_as_needed_requires_times_and_nothing_is_saved()
    {
        // 今の架空のマスタの頓用は回数で出すので、これは新しいマスタの誤り（頓用なのに日数で出す用法）を拾う守り（3.5）
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (rx, revision) = await EmptyRxAsync(s, p, e);

        var response = await SaveRxAsync(s.Physician, rx, RxSaveBody(p, e, revision, Line(m, 1, DrugA, Uniform("1"), PrnByDays, "5", "days")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(await ErrorsOf(response), x => x.Code == "as-needed-requires-times" && x.LineNo == 1);
        Assert.Equal(0, await CountLinesAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-402-11")]
    public async Task PS3_5_an_as_needed_usage_with_a_once_dose_and_a_count_of_times_is_saved_and_finalizes()
    {
        var (s, m, p, e) = await OneTotalEncounterAsync();
        var (_, versionId) = await FinalizedWithAsync(s, p, e, Line(m, 1, DrugA, Uniform("1"), Prn, "10", "times"));
        Assert.Equal("-|-|-", await TotalColumnsAsync(await VersionContentIdAsync(versionId), 1));
    }

    // ======================= 部品 =======================

    private static Task<HttpResponseMessage> StartCorrectionAsync(Browser browser, string rx, string patientId, string encounterId, string baseVersionId) =>
        browser.PostAsync($"{Rx}/{rx}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["baseVersionId"] = baseVersionId,
        });

    private static JsonObject CorrectionBody(string patientId, string encounterId, int revision, params JsonObject[] lines)
    {
        var body = RxSaveBody(patientId, encounterId, revision, lines);
        body["correctionReason"] = "架空の理由：投与総量の入れ直し";
        return body;
    }

    private static async Task<int> SaveCorrectionOkAsync(Setup s, string rx, string patientId, string encounterId, int revision, params JsonObject[] lines)
    {
        var response = await SaveRxAsync(s.Physician, rx, CorrectionBody(patientId, encounterId, revision, lines));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"訂正の保存が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (int)(await JsonOf(response))!["revision"]!;
    }

    /// <summary>一覧で読んだ行を、書く形（prescriptions.md 7.2）に戻す（版の ID は読んだまま）。</summary>
    private static JsonObject ReadBackLine(JsonNode read)
    {
        var line = new JsonObject();
        foreach (var key in new[] { "lineNo", "drugReleaseId", "drugCode", "dose", "usageReleaseId", "usageCode", "duration", "note", "total" })
        {
            if (read[key] is { } value) line[key] = value.DeepClone();
        }

        return line;
    }

    /// <summary>
    /// 古い版のインスリンを指し、投与総量のない確定版（版1）を、所有者の接続で入れる（新しい実装の API では作れない、移行の前から残る処方）。
    /// 時点ごとの量（朝6・昼4・夕8単位）、毎食直前、28日。書き手・確定者は準備の医師。
    /// </summary>
    private async Task<(Guid Rx, Guid Version)> InsertLegacyInsulinVersionAsync(Setup s, MasterIds old, string patientId, string encounterId)
    {
        var (rx, content, version) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using var connection = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", s.Tenant.Id.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        await using var insert = new NpgsqlCommand("""
            INSERT INTO orders.prescription (id, tenant_id, patient_id, encounter_id, author, create_request_id)
            VALUES (@rx, @t, @p, @e, @a, gen_random_uuid());
            INSERT INTO orders.prescription_content (id, tenant_id, prescription_id, patient_id, dispensing, complete, created_by)
            VALUES (@c, @t, @rx, @p, 'outside', true, @a);
            INSERT INTO orders.prescription_line (tenant_id, content_id, content_complete, line_no, drug_release_id, drug_code, drug_name,
                dose_mode, dose_amount, dose_unit, dose_substance, dose_unit_decimals, dose_per, usage_release_id, usage_code, duration_kind, duration_value, note)
            VALUES (@t, @c, true, 1, @dr, @drug, @name, 'per_timing', NULL, 'unit', 'product', 0, 'once', @ur, @usage, 'days', 28, '');
            INSERT INTO orders.prescription_line_timing_dose (tenant_id, content_id, line_no, line_dose_mode, unit_decimals, timing, amount)
            VALUES (@t, @c, 1, 'per_timing', 0, 'morning', 6), (@t, @c, 1, 'per_timing', 0, 'noon', 4), (@t, @c, 1, 'per_timing', 0, 'evening', 8);
            INSERT INTO orders.prescription_version (id, tenant_id, prescription_id, patient_id, version_number, supersedes_version_id, correction_reason, content_id,
                content_complete, author, finalized_by, finalized_from_revision, finalize_request_id, patient_demographics_version)
            VALUES (@v, @t, @rx, @p, 1, NULL, NULL, @c, true, @a, @a, 1, gen_random_uuid(), 1);
            INSERT INTO orders.prescription_draft (tenant_id, prescription_id, version_number, patient_id, author, content_id, revision, last_drafted_at, finalized_version_id)
            VALUES (@t, @rx, 1, @p, @a, @c, 1, now(), @v);
            """, connection, tx);
        foreach (var (name, value) in new (string, object)[]
                 {
                     ("rx", rx), ("t", s.Tenant.Id), ("p", Guid.Parse(patientId)), ("e", Guid.Parse(encounterId)), ("a", s.PhysicianStaff.StaffId),
                     ("c", content), ("v", version), ("dr", old.DrugRelease), ("drug", Insulin), ("name", InsulinName), ("ur", old.UsageRelease), ("usage", BeforeMeals),
                 })
        {
            insert.Parameters.AddWithValue(name, value);
        }

        await insert.ExecuteNonQueryAsync(Ct);
        await tx.CommitAsync(Ct);
        return (rx, version);
    }
}
