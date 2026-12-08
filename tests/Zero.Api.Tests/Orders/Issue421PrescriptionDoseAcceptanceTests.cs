using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方の入力と確定（#421、リスクA）の受入試験のうち、量と単位（REQ-402。オーナー判断 #57）と補足の量の確認（REQ-402 の3、REQ-404 の5）。
/// 実装より先に qa が書いた。実装前なので Status=Pending。
/// 受入条件：「量は数値・単位・量の基準を一つの型で持ち、基準・単位のない量はアプリの型と DB の制約の両方で保存できない（DB は Issue421PrescriptionDatabaseTests）」
/// 「単位は選んだ薬に使える単位だけ」「日数・回数は正の整数、量は正の数、桁を超える値は丸めずに拒み理由を返す、全角は半角に直して受け付け、『,』は拒む」
/// 「1日量・成分量の変換の規則は一か所にあり規則ごとの試験がある。変換できないときは値を出さず『変換できない』」「時点ごとの量を構造化して保存・表示」
/// 「補足の自由記述に数字と量の単位があると確定前の確認で示し、医師が確かめた記録がないと確定を拒む」「判定（上限・相互作用・禁忌・重複）を持たない」。
/// 規則は、設計メモ 4.4・4.5 の結果を API（保存の 400 の errors、一覧の review・noteHasQuantity）の形で確かめる。規則の単体の試験（DoseRules・DoseAmount.Parse・
/// NoteQuantityDetector を直接呼ぶもの）は実装者が P-1 で書く（11.1）。ここでは、その型が設計メモの名前で Orders にあり、基準のない量の値を作る口がないことまで見る。
/// 危険事象：実装の PR で hazards.md に足す「量の基準・単位の取り違え」の事象と結び付ける。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue421PrescriptionDoseAcceptanceTests : OrdersTestBase
{
    private async Task<(Setup S, MasterIds M, string PatientId, string EncounterId, string Rx, int Revision)> EmptyDraftAsync()
    {
        var (s, m, patientId, encounterId) = await OneEncounterAsync();
        var (rx, revision) = await CreateRxOkAsync(s.Physician, encounterId, patientId);
        return (s, m, patientId, encounterId, rx, revision);
    }

    // ---------- REQ-402 の4・12：数の読み取り（4.4） ----------

    [Theory]
    [Trait("Req", "REQ-402-4")]
    [Trait("Req", "REQ-402-12")]
    [InlineData("1.25", "too-many-decimals")] // 錠は小数1桁。丸めない
    [InlineData("1,5", "comma-not-allowed")]
    [InlineData("1，5", "comma-not-allowed")]
    [InlineData("1,000", "comma-not-allowed")]
    [InlineData("0", "not-positive")]
    [InlineData("0.0", "not-positive")]
    [InlineData("-1", "not-a-number")]
    [InlineData("+1", "not-a-number")]
    [InlineData("1e2", "not-a-number")]
    [InlineData(".5", "not-a-number")]
    [InlineData("", "not-a-number")]
    [InlineData("1.5錠", "not-a-number")]
    public async Task REQ402_4_12_an_invalid_amount_is_400_with_the_reason_code_and_nothing_is_rounded_or_saved(string amount, string code)
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        var before = await CountRxContentsAsync(s.Tenant);

        var response = await SaveRxAsync(s.Physician, rx, RxSaveBody(patientId, encounterId, revision, StandardLine(m, 1, amount)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var errors = await ErrorsOf(response);
        var error = Assert.Single(errors, e => e.Code == code);
        Assert.Equal(1, error.LineNo);
        Assert.Equal("dose.amount", error.Field);
        if (code == "too-many-decimals") Assert.Equal(1, error.AllowedDecimals); // 許す桁を返す
        Assert.Equal(before, await CountRxContentsAsync(s.Tenant)); // 中身は足されない
        Assert.Equal(revision, (int)(await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]![0]!["revision"]!);
    }

    [Theory]
    [Trait("Req", "REQ-402-4")]
    [InlineData("0", "not-a-positive-integer")]
    [InlineData("０", "not-a-positive-integer")]
    [InlineData("1.0", "not-a-positive-integer")]
    [InlineData("1000", "not-a-positive-integer")]
    [InlineData("-7", "not-a-positive-integer")]
    [InlineData("7,0", "comma-not-allowed")]
    [InlineData("", "not-a-positive-integer")]
    public async Task REQ402_4_a_duration_that_is_not_a_positive_integer_up_to_999_is_400(string days, string code)
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();

        var response = await SaveRxAsync(s.Physician, rx, RxSaveBody(patientId, encounterId, revision, Line(m, 1, DrugA, Uniform("1"), Tid, days)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = Assert.Single(await ErrorsOf(response), e => e.Field == "duration.value");
        Assert.Equal(code, error.Code);
        Assert.Equal(0, await CountRxContentsAsync(s.Tenant) - 1); // 作成の空の中身だけ
    }

    [Fact]
    [Trait("Req", "REQ-402-12")]
    public async Task REQ402_12_full_width_digits_are_normalized_to_half_width_saved_and_returned_to_the_screen()
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();

        var response = await SaveRxAsync(s.Physician, rx, RxSaveBody(patientId, encounterId, revision, Line(m, 1, DrugA, Uniform("　１．５ "), Tid, "２８")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.Contains("1.5", raw, StringComparison.Ordinal); // normalized：直した文字列を返す（7.2）
        Assert.Contains("28", raw, StringComparison.Ordinal);
        Assert.NotNull((await JsonOf(response))!["normalized"]);
        var line = (await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]![0]!["lines"]![0]!;
        Assert.Equal(1.5m, Dec(line["dose"]!["amount"]));
        Assert.Equal(28m, Dec(line["duration"]!["value"]));
        Assert.Equal(1.5m, (decimal)(await ScalarAdminAsync("SELECT dose_amount FROM orders.prescription_line l JOIN orders.prescription_draft d ON d.tenant_id = l.tenant_id AND d.content_id = l.content_id WHERE d.prescription_id = @r", ("r", Guid.Parse(rx))))!);
    }

    [Fact]
    [Trait("Req", "REQ-402-12")]
    public async Task REQ402_12_trailing_zeros_within_the_allowed_decimals_are_accepted_and_the_limit_depends_on_the_unit()
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        // 錠は小数1桁：1.50 は末尾の0を除くと1桁なので受け付ける。mg（成分量）は小数0桁：250.5 は拒む
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision, StandardLine(m, 1, "1.50"));
        var mg = await SaveRxAsync(s.Physician, rx, RxSaveBody(patientId, encounterId, revision, Line(m, 1, DrugA, Uniform("250.5", "mg", "once", "ingredient"), Tid, "28")));
        Assert.Equal(HttpStatusCode.BadRequest, mg.StatusCode);
        var error = Assert.Single(await ErrorsOf(mg), e => e.Code == "too-many-decimals");
        Assert.Equal(0, error.AllowedDecimals);
        Assert.Equal(1.5m, Dec((await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]![0]!["lines"]![0]!["dose"]!["amount"]));
    }

    // ---------- REQ-402 の2・10：単位と基準 ----------

    [Theory]
    [Trait("Req", "REQ-402-2")]
    [Trait("Req", "REQ-402-10")]
    [InlineData("unit", "product", "unit-not-allowed")]      // 架空薬A錠に「単位」は使えない
    [InlineData("mL", "product", "unit-not-allowed")]
    [InlineData("tablet", "ingredient", "dose-basis-mismatch")] // 錠は製剤量の単位。成分量として送られたら黙って直さない
    [InlineData("mg", "product", "dose-basis-mismatch")]
    public async Task REQ402_2_10_a_unit_not_allowed_for_the_drug_or_a_basis_that_does_not_match_the_unit_is_400_and_not_saved(string unit, string substance, string code)
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();

        var response = await SaveRxAsync(s.Physician, rx, RxSaveBody(patientId, encounterId, revision, Line(m, 1, DrugA, Uniform("1", unit, "once", substance), Tid, "28")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(await ErrorsOf(response), e => e.Code == code && e.LineNo == 1);
        Assert.Equal(1, await CountRxContentsAsync(s.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-402-2")]
    [Trait("Req", "REQ-402-10")]
    [InlineData("amount")]
    [InlineData("unit")]
    [InlineData("per")]
    [InlineData("substance")]
    [InlineData("mode")]
    public async Task REQ402_2_10_an_amount_without_its_unit_or_basis_is_400_dose_incomplete_even_in_a_draft(string missing)
    {
        // 量の値・単位・基準の一部だけの行は、下書きの保存でも受け付けない（6.7）。基準・単位のない量の値は保存できない
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        var dose = Uniform("1");
        dose.Remove(missing);

        var response = await SaveRxAsync(s.Physician, rx, RxSaveBody(patientId, encounterId, revision, Line(m, 1, DrugA, dose, Tid, "28")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(1, await CountRxContentsAsync(s.Tenant));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.prescription_line WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "REQ-402-1")]
    [Trait("Req", "REQ-402-10")]
    public async Task REQ402_1_10_a_line_with_only_the_drug_selected_is_saved_as_incomplete_and_cannot_be_finalized()
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision, Line(m, 1, DrugA, null, null, null));

        var draft = (await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]![0]!;
        Assert.False(draft["complete"]!.GetValue<bool>());
        Assert.Contains("incomplete", ReviewLine(draft, 1)["blocking"]!.AsArray().Select(b => (string)b!));
        var finalize = await FinalizeRxAsync(s.Physician, rx, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.BadRequest, finalize.StatusCode);
        Assert.Equal(ProblemOf("prescription-incomplete"), await ProblemTypeAsync(finalize));
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-402-1")]
    [InlineData("ZX9999")]   // マスタにない薬
    [InlineData("架空薬")]     // 符号の形でない
    public async Task REQ402_1_a_drug_that_is_not_in_the_master_is_refused(string drugCode)
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        var response = await SaveRxAsync(s.Physician, rx, RxSaveBody(patientId, encounterId, revision, Line(m, 1, drugCode, Uniform("1"), Tid, "28")));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.prescription_line WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "REQ-402-9")]
    public async Task REQ402_9_a_save_naming_a_master_release_that_is_no_longer_current_is_409_master_release_changed()
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        await SeedMastersAsync(s.Tenant, "2026.12.2"); // 画面がマスタを読んだ後に、版が変わった

        var response = await SaveRxAsync(s.Physician, rx, RxSaveBody(patientId, encounterId, revision, StandardLine(m)));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ProblemOf("master-release-changed"), await ProblemTypeAsync(response));
        Assert.Equal(1, await CountRxContentsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-402-9")]
    public async Task REQ402_9_each_line_shows_the_master_source_and_version_of_its_drug_and_usage()
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision, StandardLine(m));
        await FinalizeRxOkAsync(s.Physician, rx, patientId, encounterId, revision);
        await SeedMastersAsync(s.Tenant, "2026.12.2"); // 確定の後に版が変わっても、確定した行は確定のときの版を示す

        var line = (await ListRxOkAsync(s.Physician, encounterId))["finalized"]![0]!["lines"]![0]!;
        Assert.Equal(MasterSource, (string)line["drugSource"]!);
        Assert.Equal("2026.12.1", (string)line["drugVersion"]!);
        Assert.Equal(MasterSource, (string)line["usageSource"]!);
        Assert.Equal("2026.12.1", (string)line["usageVersion"]!);
        Assert.Equal(DrugAName, (string)line["drugName"]!);
        Assert.Equal("錠", (string)line["unitLabel"]!);
        Assert.Equal("1日3回 毎食後", (string)line["usageName"]!);

        // マスタの検索も出典と版を返す（7.1）
        var drugs = await s.Physician.GetAsync($"{Masters}/drugs?q=ZXT");
        Assert.Equal(HttpStatusCode.OK, drugs.StatusCode);
        var drugsRaw = await drugs.Content.ReadAsStringAsync(Ct);
        Assert.Contains("2026.12.2", drugsRaw, StringComparison.Ordinal);
        Assert.Contains(MasterSource, drugsRaw, StringComparison.Ordinal);
    }

    // ---------- REQ-402 の11・14：変換の規則（4.4）を確定前の確認（review）で ----------

    [Fact]
    [Trait("Req", "REQ-402-11")]
    [Trait("Req", "REQ-402-14")]
    [Trait("Req", "REQ-404-5")]
    public async Task REQ402_11_14_review_shows_once_and_daily_and_ingredient_amounts_computed_by_the_rules_and_not_convertible_reasons()
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision,
            StandardLine(m, 1, "1.5"),                                                   // 1回 1.5錠 × 3回 → 1日 4.5錠、成分量 375mg
            Line(m, 2, DrugA, Uniform("2", "tablet", "once"), Prn, "5", "times"),         // 頓用：1日量は出せない
            Line(m, 3, DrugA, Uniform("3", "tablet", "daily"), Tid, "28"),               // 1日量 3錠 ÷ 3回 → 1回 1錠
            Line(m, 4, DrugA, Uniform("1", "tablet", "daily"), Tid, "28"),               // 1日量 1錠 ÷ 3回 は割り切れない
            Line(m, 5, DrugNoStrength, Uniform("2"), Qd, "28"),                          // 含量なし：成分量は出せない
            Line(m, 6, DrugA, Uniform("500", "mg", "once", "ingredient"), Qd, "28"),     // 成分量 500mg ÷ 250mg → 製剤量 2錠
            Line(m, 7, DrugA, Uniform("300", "mg", "once", "ingredient"), Qd, "28"));    // 300mg ÷ 250mg は割り切れない

        var draft = (await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]![0]!;

        var l1 = ReviewLine(draft, 1);
        Assert.Equal(1.5m, Dec(l1["once"]!["amount"]));
        Assert.Equal(4.5m, Dec(l1["daily"]!["amount"]));
        Assert.Equal("錠", (string)l1["daily"]!["unitLabel"]!);
        Assert.Equal(375m, Dec(l1["ingredient"]!["amount"]));

        Assert.Equal("usage-has-no-daily-count", (string)ReviewLine(draft, 2)["daily"]!["notConvertible"]!);
        Assert.Null(ReviewLine(draft, 2)["daily"]!["amount"]); // 変換できないときは値を出さない

        Assert.Equal(1m, Dec(ReviewLine(draft, 3)["once"]!["amount"]));
        Assert.Equal(3m, Dec(ReviewLine(draft, 3)["daily"]!["amount"]));

        Assert.Equal("not-exactly-divisible", (string)ReviewLine(draft, 4)["once"]!["notConvertible"]!);
        Assert.Null(ReviewLine(draft, 4)["once"]!["amount"]);
        Assert.Equal(1m, Dec(ReviewLine(draft, 4)["daily"]!["amount"])); // 入れた1日量はそのまま

        Assert.Equal("no-strength", (string)ReviewLine(draft, 5)["ingredient"]!["notConvertible"]!);
        Assert.Null(ReviewLine(draft, 5)["ingredient"]!["amount"]);

        Assert.Equal(2m, Dec(ReviewLine(draft, 6)["ingredient"]!["amount"])); // 成分量で入れた行の ingredient は製剤量（7.3）
        Assert.Equal("not-exactly-divisible", (string)ReviewLine(draft, 7)["ingredient"]!["notConvertible"]!);
    }

    // ---------- REQ-402 の13：時点ごとの量 ----------

    [Fact]
    [Trait("Req", "REQ-402-13")]
    [Trait("Req", "REQ-402-14")]
    public async Task REQ402_13_14_per_timing_doses_are_saved_structured_read_back_finalized_and_the_daily_amount_is_not_convertible_when_they_vary()
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision,
            Line(m, 1, DrugInsulin, PerTiming("unit", "product", ("morning", "6"), ("noon", "4"), ("evening", "8")), Tid, "28"),
            Line(m, 2, DrugInsulin, PerTiming("unit", "product", ("morning", "6"), ("noon", "6"), ("evening", "6")), Tid, "28"));

        var draft = (await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]![0]!;
        var dose = draft["lines"]![0]!["dose"]!;
        Assert.Equal("per_timing", (string)dose["mode"]!);
        var doses = dose["doses"]!.AsArray().ToDictionary(d => (string)d!["timing"]!, d => Dec(d!["amount"]));
        Assert.Equal(new Dictionary<string, decimal> { ["morning"] = 6m, ["noon"] = 4m, ["evening"] = 8m }, doses);
        Assert.Equal("varies-by-timing", (string)ReviewLine(draft, 1)["daily"]!["notConvertible"]!);
        Assert.Null(ReviewLine(draft, 1)["daily"]!["amount"]);
        Assert.Equal(3, ReviewLine(draft, 1)["once"]!["timed"]!.AsArray().Count);
        Assert.Equal(18m, Dec(ReviewLine(draft, 2)["daily"]!["amount"])); // 全部同じなら量×時点の数

        Assert.Equal(3, await CountAsync("SELECT count(*) FROM orders.prescription_line_timing_dose t JOIN orders.prescription_draft d ON d.tenant_id = t.tenant_id AND d.content_id = t.content_id WHERE d.prescription_id = @r AND t.line_no = 1", ("r", Guid.Parse(rx))));

        var versionId = await FinalizeRxOkAsync(s.Physician, rx, patientId, encounterId, revision);
        var finalized = (await ListRxOkAsync(s.Physician, encounterId))["finalized"]![0]!;
        Assert.Equal(versionId, (string)finalized["versionId"]!);
        Assert.Equal(8m, Dec(finalized["lines"]![0]!["dose"]!["doses"]!.AsArray().Single(d => (string)d!["timing"]! == "evening")!["amount"]));
    }

    [Theory]
    [Trait("Req", "REQ-402-13")]
    [InlineData("bedtime")] // 毎食後の用法に「寝る前」はない
    public async Task REQ402_13_a_timing_that_is_not_in_the_usage_is_400_timing_not_in_usage(string timing)
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        var response = await SaveRxAsync(s.Physician, rx, RxSaveBody(patientId, encounterId, revision,
            Line(m, 1, DrugInsulin, PerTiming("unit", "product", ("morning", "6"), (timing, "4")), Tid, "28")));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(await ErrorsOf(response), e => e.Code == "timing-not-in-usage");
    }

    [Fact]
    [Trait("Req", "REQ-402-13")]
    public async Task REQ402_13_per_timing_doses_missing_a_timing_of_the_usage_make_the_content_incomplete()
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision,
            Line(m, 1, DrugInsulin, PerTiming("unit", "product", ("morning", "6"), ("evening", "8")), Tid, "28")); // 昼がない
        Assert.False((await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]![0]!["complete"]!.GetValue<bool>());
        var finalize = await FinalizeRxAsync(s.Physician, rx, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.BadRequest, finalize.StatusCode);
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
    }

    // ---------- REQ-402 の3・REQ-404 の5：補足の量 ----------

    [Theory]
    [Trait("Req", "REQ-402-3")]
    [Trait("Req", "REQ-404-5")]
    [InlineData("1日2錠まで")]
    [InlineData("２ｍｇ")]
    [InlineData("6単位")]
    [InlineData("5㎎に減量")]
    [InlineData("10㎖")]
    [InlineData("2㏄")]
    [InlineData("5MG")]
    [InlineData("5 Mg")]
    [InlineData("50µg")]
    [InlineData("1ｶﾌﾟｾﾙ")]
    public async Task REQ402_3_a_note_with_a_number_and_a_dose_unit_is_flagged_and_finalize_is_409_until_the_physician_acknowledges_the_line(string note)
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision, StandardLine(m, 1), StandardLine(m, 2, "1", note));

        var draft = (await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]![0]!;
        Assert.False(ReviewLine(draft, 1)["noteHasQuantity"]!.GetValue<bool>());
        Assert.True(ReviewLine(draft, 2)["noteHasQuantity"]!.GetValue<bool>());

        var refused = await FinalizeRxAsync(s.Physician, rx, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(ProblemOf("note-quantity-unacknowledged"), await ProblemTypeAsync(refused));
        var wrongLine = await FinalizeRxAsync(s.Physician, rx, patientId, encounterId, revision, null, 1); // 当たっていない行だけを確かめた
        Assert.True(wrongLine.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest);
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));

        var versionId = await FinalizeRxOkAsync(s.Physician, rx, patientId, encounterId, revision, 2);
        var ack = (short[])(await ScalarAdminAsync("SELECT acknowledged_note_lines FROM orders.prescription_version WHERE id = @v", ("v", Guid.Parse(versionId))))!;
        Assert.Equal(new short[] { 2 }, ack); // 医師が確かめた行が版に残る
        Assert.Equal(note, (string)(await ListRxOkAsync(s.Physician, encounterId))["finalized"]![0]!["lines"]![1]!["note"]!); // 補足の文字は変えずに残す
    }

    [Theory]
    [Trait("Req", "REQ-402-3")]
    [InlineData("2週後に")]
    [InlineData("腹痛時")]
    [InlineData("")]
    public async Task REQ402_3_a_note_without_a_dose_quantity_is_not_flagged_and_finalizes_without_acknowledgement(string note)
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision, StandardLine(m, 1, "1", note));
        Assert.False(ReviewLine((await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]![0]!, 1)["noteHasQuantity"]!.GetValue<bool>());
        await FinalizeRxOkAsync(s.Physician, rx, patientId, encounterId, revision);
    }

    [Theory]
    [Trait("Req", "REQ-402-3")]
    [InlineData(new[] { 2, 2 })]   // 重複
    [InlineData(new[] { 1, 2 })]   // 当たっていない行の番号を混ぜる
    [InlineData(new[] { 2, 51 })]  // 範囲の外
    public async Task REQ402_3_acknowledged_note_lines_other_than_the_flagged_lines_are_400_and_not_recorded_as_checked(int[] lines)
    {
        // 確かめていない行の番号が、変えられない版に「医師が確かめた行」として残らない（設計メモ 13節の22）
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision, StandardLine(m, 1), StandardLine(m, 2, "1", "1日2錠まで"));
        var response = await FinalizeRxAsync(s.Physician, rx, patientId, encounterId, revision, null, lines);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
    }

    // ---------- REQ-402 の7：判定を持たない ----------

    [Fact]
    [Trait("Req", "REQ-402-7")]
    public async Task REQ402_7_no_dose_limit_interaction_contraindication_or_duplicate_check_is_applied_a_large_or_duplicated_dose_is_accepted_without_warnings()
    {
        var (s, m, patientId, encounterId, rx, revision) = await EmptyDraftAsync();
        revision = await SaveRxOkAsync(s.Physician, rx, patientId, encounterId, revision,
            StandardLine(m, 1, "99"),
            StandardLine(m, 2, "99")); // 同じ薬を2行（重複の判定もしない）

        var listRaw = await (await ListRxAsync(s.Physician, encounterId)).Content.ReadAsStringAsync(Ct);
        foreach (var word in new[] { "maxDose", "interaction", "contraindication", "duplicate", "warning", "上限", "禁忌", "相互作用", "重複" })
            Assert.DoesNotContain(word, listRaw, StringComparison.OrdinalIgnoreCase);
        var draft = (await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]![0]!;
        Assert.DoesNotContain("master-entry-unavailable", ReviewLine(draft, 1)["blocking"]!.AsArray().Select(b => (string)b!));
        Assert.Empty(ReviewLine(draft, 1)["blocking"]!.AsArray());
        await FinalizeRxOkAsync(s.Physician, rx, patientId, encounterId, revision);

        var drugsRaw = await (await s.Physician.GetAsync($"{Masters}/drugs?q=ZX")).Content.ReadAsStringAsync(Ct);
        foreach (var word in new[] { "maxDose", "maxDaily", "contraindication", "interaction" })
            Assert.DoesNotContain(word, drugsRaw, StringComparison.OrdinalIgnoreCase); // マスタにも判定の項目を置かない（4.6）
    }

    // ---------- 量の型（4.3）：基準・単位のない量の値を作る口がない ----------

    [Fact]
    [Trait("Req", "REQ-402-10")]
    [Trait("Req", "REQ-402-11")]
    public async Task REQ402_10_11_the_dose_types_and_the_single_rules_class_exist_and_a_dose_quantity_cannot_be_built_without_unit_per_and_substance()
    {
        await Task.CompletedTask;
        // まだない型を名前で引く（試験の部品全体のコンパイルを止めないため。#308 の FhirReadReflection と同じ考え）。アセンブリ名は設計メモ 3.1 の Zero.Modules.Orders
        var assembly = Assembly.Load("Zero.Modules.Orders");
        Type Find(string name) => assembly.GetTypes().SingleOrDefault(t => t.Name == name && t.IsPublic)
            ?? throw new Xunit.Sdk.XunitException($"公開の型 {name} が Zero.Modules.Orders にない（設計メモ 4.2・4.3）");

        var quantity = Find("DoseQuantity");
        var amount = Find("DoseAmount");
        var unit = Find("DoseUnitCode");
        var per = Find("DosePer");
        var substance = Find("DoseSubstance");
        Find("TimedDose");
        Find("DoseRules");
        Find("DoseConversion");
        Assert.True(quantity.IsValueType && amount.IsValueType && unit.IsValueType);
        Assert.True(per.IsEnum && substance.IsEnum);

        // 量の型の公開の生成の口は、どれも量・単位・1回量か1日量か・製剤量か成分量か、の4つすべてを引数に取る
        var ctors = quantity.GetConstructors(BindingFlags.Instance | BindingFlags.Public).Where(c => c.GetParameters().Length > 0).ToList();
        Assert.NotEmpty(ctors);
        foreach (var ctor in ctors)
        {
            var types = ctor.GetParameters().Select(p => p.ParameterType).ToList();
            Assert.Contains(amount, types);
            Assert.Contains(unit, types);
            Assert.Contains(per, types);
            Assert.Contains(substance, types);
        }

        // 量の値（DoseAmount）を素の decimal から桁を確かめずに作る公開のコンストラクタがない（生成は Parse か桁を確かめる関数だけ。4.3）
        Assert.DoesNotContain(amount.GetConstructors(BindingFlags.Instance | BindingFlags.Public), c => c.GetParameters().Length == 1 && c.GetParameters()[0].ParameterType == typeof(decimal));
        Assert.Contains(amount.GetMethods(BindingFlags.Static | BindingFlags.Public), mm => mm.Name == "Parse" && mm.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { typeof(string), typeof(int) }));

        // 1日量・成分量の変換は DoseRules の1か所（4.4 の規則の名前）
        var rules = Find("DoseRules");
        foreach (var name in new[] { "DailyFromOnce", "DailyFromTimed", "OnceFromDaily", "IngredientFromProduct", "ProductFromIngredient" })
            Assert.Contains(rules.GetMethods(BindingFlags.Static | BindingFlags.Public), mm => mm.Name == name);
    }
}
