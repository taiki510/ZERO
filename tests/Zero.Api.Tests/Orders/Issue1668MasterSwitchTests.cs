using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using static Zero.Api.Tests.Orders.MasterFiles;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 今の版の切り替え --use-master と、違いの一覧 --diff-master（#1668 の実装A、リスクA）の受入テスト。実装前の受入テスト（qa が実装より先に書いた）。
/// 設計メモ docs/specs/order-master-loading.md 6.2・6.3節、13.2節の MF-5・MF-7・MF-8 と、#1668 のコメントの申し送り（臨床安全 R1：名前の側の誤りも切らずに出す、
/// R3：含量の違いを最初に、符号だけの付け替えはまとめる、R5：セットにない検査の検体の違い）。推測した点は Issue1668MasterCommands.cs の L1〜L4。
/// </summary>
[Trait("Issue", "1668")]
[Trait("Status", "Pending")]
public sealed class Issue1668MasterSwitchTests : Issue1668TestBase
{
    private const string Old = "2027.1.5";
    private const string New = "2027.2.5";

    private async Task<TestTenant> ClinicAsync(JsonObject before, JsonObject? after = null)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        await LoadJsonOkAsync(tenant, before);
        if (after is not null) await LoadJsonOkAsync(tenant, after);
        return tenant;
    }

    private static JsonObject Versioned(JsonObject file, string version)
    {
        var copy = file.DeepClone().AsObject();
        copy["version"] = version;
        return copy;
    }

    private static string Count(int n) => $@"(?<!\d){n}\s*件";

    /// <summary>その文字の正規表現に合う行の、最初の位置。</summary>
    private static int LineMatching(MasterRun run, string pattern, string what)
    {
        var index = Array.FindIndex(run.Lines, l => Regex.IsMatch(l, pattern));
        Assert.True(index >= 0, $"{what}（{pattern}）の行がない：\n{run.Text}");
        return index;
    }

    // ======================= 切り替えの前と後で、診療がどうなるか =======================

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-116")]
    [Trait("Hazard", "HZ-126")]
    public async Task MF5_after_a_switch_finalized_orders_read_as_before_drafts_must_be_reselected_and_going_back_counts_the_orders_that_point_to_the_left_release()
    {
        var s = await SetUpReceptionAsync();
        await LoadSamplesAsync(s.Tenant);
        var patient = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var encounter = await CreateOkAsync(s.Clerk, CreateBody(patient, s));
        await PrescribeAsync(s, patient, encounter);
        await PrescribeAsync(s, patient, encounter, drugCode: "KX0003");
        await AddDiseaseOkAsync(s, patient, encounter);
        await OrderLabAsync(s, patient, encounter);

        // 書きかけの処方と検査の指示
        var old = new MasterIds(await ReleaseIdAsync(s.Tenant, "drug", FirstVersion), await ReleaseIdAsync(s.Tenant, "usage", FirstVersion));
        var (draft, draftRevision) = await CreateRxOkAsync(s.Physician, encounter, patient);
        draftRevision = await SaveRxOkAsync(s.Physician, draft, patient, encounter, draftRevision, Line(old, 1, "KX0002", Uniform("1"), "KU0101", "28"));
        var oldLab = new LabMaster(await ReleaseIdAsync(s.Tenant, "lab", FirstVersion));
        var (labDraft, labRevision) = await CreateLabOkAsync(s.Physician, encounter, patient);

        await LoadOkAsync(s.Tenant, PathOf(DrugsSecond), SecondVersion);
        await LoadJsonOkAsync(s.Tenant, Versioned(Json(Diseases), SecondVersion));
        await LoadJsonOkAsync(s.Tenant, Versioned(Json(LabTests), SecondVersion));
        var finalized = await FinalizedWithMasterRowsAsync(s.Tenant);
        Assert.Equal(4, finalized.Count);

        foreach (var kind in Kinds) await UseOkAsync(s.Tenant, kind, SecondVersion);

        Assert.Equal(Kinds.ToDictionary(k => k, _ => $"{Source}|{SecondVersion}"), await CurrentAsync(s.Tenant));
        Assert.Equal(finalized, await FinalizedWithMasterRowsAsync(s.Tenant)); // 確定した処方・病名・検査は、自分の版の行を指したまま

        // 書きかけ：写し済みの行には印が付き、確定は止まる。古い版の行は足せない
        var mine = (await ListRxOkAsync(s.Physician, encounter))["myDrafts"]!.AsArray().Single(d => (string)d!["prescriptionId"]! == draft)!;
        Assert.Contains("\"availability\":\"release-outdated\"", mine.ToJsonString(), StringComparison.Ordinal);
        var stopped = await FinalizeRxAsync(s.Physician, draft, patient, encounter, draftRevision);
        Assert.Equal(HttpStatusCode.Conflict, stopped.StatusCode);
        var (another, anotherRevision) = await CreateRxOkAsync(s.Physician, encounter, patient);
        var rx = await SaveRxAsync(s.Physician, another, RxSaveBody(patient, encounter, anotherRevision, Line(old, 1, "KX0002", Uniform("1"), "KU0101", "28")));
        Assert.Equal((HttpStatusCode.Conflict, ProblemOf("master-release-changed")), (rx.StatusCode, await ProblemTypeAsync(rx)));
        var lab = await SaveLabAsync(s.Physician, labDraft, LabSaveBody(patient, encounter, labRevision, "next_visit", "outside", null, LabItem(oldLab, 1, "ZL5001")));
        Assert.Equal((HttpStatusCode.Conflict, ProblemOf("master-release-changed")), (lab.StatusCode, await ProblemTypeAsync(lab)));
        var disease = await AddDiseaseAsync(s, patient, encounter, FirstVersion, "KD0002");
        Assert.Equal((HttpStatusCode.Conflict, ProblemOf("master-entry-unavailable")), (disease.StatusCode, await ProblemTypeAsync(disease)));

        // 新しい版から選び直せば、確定できる。3件のうち1件は取り消す（戻すときの件数に入れない）
        await PrescribeAsync(s, patient, encounter, SecondVersion, SecondVersion);
        await PrescribeAsync(s, patient, encounter, SecondVersion, SecondVersion);
        var cancelled = await PrescribeAsync(s, patient, encounter, SecondVersion, SecondVersion);
        await CancelAsync(s, $"{Rx}/{cancelled.Id}/cancel", "versionId", cancelled.VersionId, patient, encounter);
        await OrderLabAsync(s, patient, encounter, SecondVersion);
        var cancelledLab = await OrderLabAsync(s, patient, encounter, SecondVersion, "ZL5002");
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(s.Physician, cancelledLab.Id, patient, encounter, cancelledLab.VersionId)).StatusCode);
        await AddDiseaseOkAsync(s, patient, encounter, SecondVersion, "KD0002");
        finalized = await FinalizedWithMasterRowsAsync(s.Tenant);

        // 前の版へ戻す。離れる版（2027.2.1）を指す、確定済みの件数が出る
        var backDrug = await UseOkAsync(s.Tenant, "drug", FirstVersion);
        LineMatching(backDrug, $"処方.*{Count(2)}", "離れる版を指す確定済みの処方");
        LineMatching(await UseOkAsync(s.Tenant, "usage", FirstVersion), $"処方.*{Count(2)}", "離れる用法の版を指す確定済みの処方");
        LineMatching(await UseOkAsync(s.Tenant, "lab", FirstVersion), $"検査.*{Count(1)}", "離れる版を指す確定済みの検査");
        LineMatching(await UseOkAsync(s.Tenant, "disease", FirstVersion), $"病名.*{Count(1)}", "離れる版を指す確定済みの病名");
        Assert.DoesNotContain(patient, backDrug.Text, StringComparison.Ordinal); // 患者の情報は出さない
        Assert.DoesNotContain("カクウ　タロウ", backDrug.Text, StringComparison.Ordinal);
        Assert.Equal(finalized, await FinalizedWithMasterRowsAsync(s.Tenant));
        Assert.Equal(Kinds.ToDictionary(k => k, _ => $"{Source}|{FirstVersion}"), await CurrentAsync(s.Tenant));
        await AssertRowsMatchTheFileAsync(s.Tenant, Text(Drugs));
        await AssertRowsMatchTheFileAsync(s.Tenant, Text(DrugsSecond));
    }

    private static async Task CancelAsync(Setup s, string path, string versionField, string version, string patient, string encounter)
    {
        var response = await s.Physician.PostAsync(path, new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient, ["encounterId"] = encounter, [versionField] = version, ["cause"] = "other", ["reason"] = "架空の理由：重複して確定した",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"取消：{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
    }

    // ======================= 何も変えない場合 =======================

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF5_a_wrong_answer_or_a_release_that_is_not_loaded_changes_nothing()
    {
        var tenant = await ClinicAsync(SmallDrugs(Old), SmallDrugs(New));
        var before = await EverythingAsync();

        foreach (var typed in new[] { "", Old, "2027.2.50", "はい", "kakuu-01" })
        {
            var run = (await UseAsync(tenant, "drug", New, new TypedLines(typed))).AssertExit(1, $"打ち直し「{typed}」");
            Assert.Equal(1, run.Asked);
        }

        (await UseAsync(tenant, "drug", New, new TypedLines())).AssertExit(1, "入力が終わった");
        foreach (var args in new[]
                 {
                     [MasterCommand.Use, tenant.Code, "drug", Source, "2027.9.9"], [MasterCommand.Use, tenant.Code, "drug", "架空の別のマスタ", New], [MasterCommand.Use, tenant.Code, "lab", Source, New],
                     [MasterCommand.Use, tenant.Code, "drugs", Source, New], [MasterCommand.Use, tenant.Code, "drug", Source], new[] { MasterCommand.Use, tenant.Code, "drug", Source, New, "--yes" },
                 })
        {
            var run = (await RunAsync(new TypedLines(args[^1], "0"), args)).AssertExit(1, string.Join(' ', args));
            Assert.Equal(0, run.Asked);
        }

        // 今の版への切り替えは、何もしない（監査も書かない。6.3節）。終了コードは決まっていない
        await UseAsync(tenant, "drug", Old, new TypedLines(Old));
        await AssertUnchangedSinceAsync(before, "切り替えない操作");
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    public async Task MF5_the_switch_stops_when_the_current_release_changed_while_the_version_was_typed()
    {
        var third = Versioned(SmallDrugs(), "2027.3.5");
        var tenant = await ClinicAsync(SmallDrugs(Old), SmallDrugs(New));
        await LoadJsonOkAsync(tenant, third);
        SortedDictionary<string, List<string>>? after = null;

        var run = await UseAsync(tenant, "drug", New, new TypedLines((New, async () =>
        {
            await UseOkAsync(tenant, "drug", "2027.3.5"); // 見せた違いは、2027.1.5 との比べだった
            after = await EverythingAsync();
        })));

        run.AssertExit(1);
        Assert.NotNull(after);
        await AssertUnchangedSinceAsync(after, "今の版が変わった後の切り替え");
        Assert.Equal($"{Source}|2027.3.5", (await CurrentAsync(tenant))["drug"]);
    }

    [Theory]
    [InlineData("orders.master_current")]
    [InlineData("audit.audit_entry")]
    [Trait("Req", "NFR-043")]
    public async Task MF8_a_failure_while_switching_leaves_the_old_release_current_and_no_audit(string table)
    {
        var tenant = await ClinicAsync(SmallDrugs(Old), SmallDrugs(New));
        var before = await EverythingAsync();
        await BreakAsync(table);

        var run = (await UseAsync(tenant, "drug", New, new TypedLines(New))).AssertExit(1, table);
        AssertNoExceptionText(run);
        await AssertUnchangedSinceAsync(before, $"{table} で失敗した切り替え");
        await RepairAsync();
        await UseOkAsync(tenant, "drug", New);
    }

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task MF8_a_switch_audits_the_new_and_the_left_release_once_each_and_prints_both_with_the_numbers()
    {
        var tenant = await ClinicAsync(SmallDrugs(Old), SmallDrugs(New));
        var already = (await MasterAuditAsync(tenant)).Count;

        var run = await UseOkAsync(tenant, "drug", New);

        var (old, replaced) = (await ReleaseIdAsync(tenant, "drug", New), await ReleaseIdAsync(tenant, "drug", Old));
        Assert.Equal(new[] { Audited("master_switch", old), Audited("master_replaced", replaced) }.Order(StringComparer.Ordinal),
            (await MasterAuditAsync(tenant)).Skip(already).Order(StringComparer.Ordinal));
        await Access.StaffOperator.AssertAuditedAsync(Root, tenant, "master_replaced", replaced, run.Output);
        foreach (var file in new[] { SmallDrugs(Old), SmallDrugs(New) }) Assert.Contains(Digests(file.ToJsonString())["drug"], run.Output, StringComparison.Ordinal); // 前と後の版の要約値
        Assert.Contains(Old, run.Output, StringComparison.Ordinal);
    }

    // ======================= 医療機関の分離 =======================

    [Fact]
    [Trait("Req", "NFR-015")]
    public async Task MF7_a_clinic_cannot_switch_to_or_compare_with_a_release_only_another_clinic_has_and_its_own_switch_leaves_the_other_clinic_alone()
    {
        var a = await ClinicAsync(SmallLabTests(Old));
        var c = await CreateTenantAsync("kakuu-03", "架空第三クリニック");
        await LoadJsonOkAsync(c, SmallLabTests(Old));
        await LoadJsonOkAsync(c, LabsChanged("名前"));
        await CreateSetAsync(c, "架空第三のセット", true, "ZL6001");
        var before = await EverythingAsync();

        (await UseAsync(a, "lab", New, new TypedLines(New, "1"))).AssertExit(1, "C だけにある版への切り替え");
        (await DiffAsync(a, "lab", New)).AssertExit(1, "C だけにある版との比べ");
        await AssertUnchangedSinceAsync(before, "ほかの医療機関だけにある版");

        // A が同じ出典・版を読み込んで切り替えても、C のセットは数えず、名前も出さず、C の今の版も変わらない
        await LoadJsonOkAsync(a, LabsChanged("名前"));
        var run = await UseOkAsync(a, "lab", New);
        Assert.Equal(1, run.Asked);
        Assert.DoesNotContain("架空第三", run.Text, StringComparison.Ordinal);
        Zero.Api.Tests.TenantExport.Issue1634ImportRetryTestBase.AssertNothingChanged(Of(before, c.Id), Of(await EverythingAsync(), c.Id), "A の切り替え");
    }

    // ======================= 量に効く違いを、切らずに先に出す =======================

    /// <summary>名前だけが変わる薬51件（名前の数と含量の食い違いは作らない）。符号は KR で始まる。</summary>
    private static IEnumerable<JsonObject> Renamed(bool after) =>
        Enumerable.Range(1, 51).Select(i => Tablet($"KR{i:D4}", $"架空改名薬{(char)('あ' + i)}錠{(after ? "新" : "旧")}", "10"));

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF5_a_tenfold_strength_change_with_the_same_name_is_shown_with_both_values_before_fifty_one_renamed_drugs()
    {
        static JsonObject File(string version, string amount, bool after) => File_(version, ("drugs", [.. Renamed(after), Tablet("KY9001", "架空経口薬L錠", amount)]));
        var tenant = await ClinicAsync(File(Old, "250", false), File(New, "25", true));

        foreach (var run in new[] { await DiffAsync(tenant, "drug", New), await UseOkAsync(tenant, "drug", New) })
        {
            run.AssertExit(0);
            var dose = run.LineOf("KY9001", "架空経口薬L錠", "250 mg → 25 mg");
            var names = LineMatching(run, @"KR\d{4}.*→", "名前の違い");
            Assert.True(dose < names, $"含量の違い（{dose}行目）が、名前の違い（{names}行目）の後に出る：\n{run.Text}");
            LineMatching(run, $"含量.*{Count(1)}", "含量が違う件数");
            LineMatching(run, $"名前.*{Count(51)}", "名前が違う件数");
        }
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    public async Task MF5_use_master_cuts_the_name_changes_at_fifty_and_points_to_diff_master_which_shows_all_and_changes_nothing()
    {
        var tenant = await ClinicAsync(File_(Old, ("drugs", [.. Renamed(false)])), File_(New, ("drugs", [.. Renamed(true)])));
        var before = await EverythingAsync();

        var all = (await DiffAsync(tenant, "drug", New)).AssertExit(0);
        for (var i = 1; i <= 51; i++) all.LineOf($"KR{i:D4}", "→");
        Assert.Equal(0, all.Asked);
        await AssertUnchangedSinceAsync(before, "--diff-master"); // 監査も書かない

        var run = await UseOkAsync(tenant, "drug", New);
        Assert.Equal(50, Enumerable.Range(1, 51).Count(i => run.Text.Contains($"KR{i:D4}", StringComparison.Ordinal)));
        Assert.Contains(MasterCommand.Diff, run.Text, StringComparison.Ordinal);
    }

    /// <summary>用法の1日の回数が 3 から 4 になる違いの行（「3 → 4」「1日3回 → 1日4回」のどちらの書き方でもよい）。</summary>
    private const string ThreeToFour = @"(?<!\d)3(?!\d).*→.*(?<!\d)4(?!\d)";

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF5_the_clinic_name_both_releases_and_the_strength_and_usage_changes_are_shown_before_the_version_is_typed()
    {
        // 6.2節の1・2：運用者は、見てから打つ。切り替えた後に出しても、誤った含量の版や、別の医療機関の切り替えを止められない
        static JsonObject File(string version, string amount, int times) =>
            File_(version, ("drugs", [Tablet("KY9001", "架空経口薬L錠", amount)]), ("usages", [Usage("KW0001", "架空用法あ", times)]));
        var first = await ClinicAsync(File(Old, "250", 3), File(New, "25", 4));
        var third = await CreateTenantAsync("kakuu-03", "架空第三クリニック");
        await LoadJsonOkAsync(third, File(Old, "250", 3));
        await LoadJsonOkAsync(third, File(New, "25", 4));

        foreach (var (tenant, name, other) in new[] { (first, "架空第一クリニック", "架空第三クリニック"), (third, "架空第三クリニック", "架空第一クリニック") })
        {
            foreach (var kind in new[] { "drug", "usage" })
            {
                string? current = null;
                var run = (await UseAsync(tenant, kind, New, new TypedLines((New, async () => current = (await CurrentAsync(tenant))[kind])))).AssertExit(0, $"{name} {kind}");

                Assert.Equal($"{Source}|{Old}", current); // 打つまでは、前の版のまま
                var shown = run.AsShownWhenAsked(0);
                shown.LineOf(name);
                Assert.DoesNotContain(other, shown.Text, StringComparison.Ordinal); // 指定した医療機関の名前だけが出る（コードの打ち間違いに気づける）
                shown.LineOf(Source);
                shown.LineOf(Old);
                shown.LineOf(New);
                if (kind is "drug") shown.LineOf("KY9001", "架空経口薬L錠", "250 mg → 25 mg");
                else Assert.Matches(ThreeToFour, shown.Lines[shown.LineOf("KW0001", "架空用法あ", "→")].Replace("KW0001", "", StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF5_sixty_strength_changes_sixty_decimals_changes_and_sixty_usage_changes_are_all_shown_before_the_version_is_typed()
    {
        // 6.2節の表：量に効く違いは件数で切らない（50件で切るのは、名前の違いと増える薬だけ）。含量の違う薬の半分は、名前も変わる（名前の違いの側に回して切らない）
        const int Many = 60;
        static string Letter(int i) => ((char)('あ' + i)).ToString();
        static JsonObject File(string version, bool after) => File_(version,
            ("drugs",
            [
                .. Enumerable.Range(1, Many).Select(i => Tablet($"KM{i:D4}", $"架空多数薬{Letter(i)}錠{(after && i % 2 == 0 ? "新" : "")}", $"{(100 + i) * (after ? 1 : 10)}")),
                .. Enumerable.Range(1, Many).Select(i => Tablet($"KP{i:D4}", $"架空桁違い薬{Letter(i)}錠", "10", decimals: after ? 2 : 1)),
            ]),
            ("usages", [.. Enumerable.Range(1, Many).Select(i => Usage($"KW{i:D4}", $"架空多数用法{Letter(i)}", after ? 4 : 3))]));
        var tenant = await ClinicAsync(File(Old, false), File(New, true));

        var (drugDiff, usageDiff) = ((await DiffAsync(tenant, "drug", New)).AssertExit(0, "--diff-master drug"), (await DiffAsync(tenant, "usage", New)).AssertExit(0, "--diff-master usage"));
        var drugs = (await UseOkAsync(tenant, "drug", New)).AsShownWhenAsked(0);
        var usages = (await UseOkAsync(tenant, "usage", New)).AsShownWhenAsked(0);

        for (var i = 1; i <= Many; i++)
        {
            foreach (var run in new[] { drugs, drugDiff })
            {
                run.LineOf($"KM{i:D4}", $"架空多数薬{Letter(i)}錠", $"{(100 + i) * 10} mg → {100 + i} mg"); // その薬の前と後の値
                run.LineOf($"KP{i:D4}", $"架空桁違い薬{Letter(i)}錠", "→");
            }

            foreach (var run in new[] { usages, usageDiff })
            {
                var code = $"KW{i:D4}";
                Assert.Matches(ThreeToFour, run.Lines[run.LineOf(code, "→")].Replace(code, "", StringComparison.Ordinal));
            }
        }

        LineMatching(drugs, $"含量.*{Count(Many)}", "含量が違う件数");
    }

    /// <summary>量に効く違いの1つずつ。名前・カナは変えない。（変えるもの、前、後）</summary>
    private static (string What, JsonObject Before, JsonObject After)[] DoseDifferences()
    {
        static JsonObject With(JsonObject item, Action<JsonObject> change)
        {
            change(item);
            return item;
        }

        static JsonObject T(string code) => Tablet(code, $"架空比べ薬{(char)('あ' + code[^1] - '0')}錠","10", "kakuu_a", "架空A", 1);
        var tablet = new Dictionary<string, Action<JsonObject>>
        {
            ["含量の単位"] = d => { d["strength"]!["unit"] = "mg"; d["units"]![1] = Unit("mg", "mg", "ingredient", 1); },
            ["含量をなくす"] = d => { d["strength"] = null; d["units"]!.AsArray().RemoveAt(1); },
            ["製剤の単位"] = d => { d["productUnit"] = "capsule"; d["units"]![0] = Unit("capsule", "カプセル", "product", 1); },
            ["成分量の単位の桁"] = d => d["units"]![1]!["decimals"] = 2,
            ["製剤の単位の桁"] = d => d["units"]![0]!["decimals"] = 0,
            ["単位を足す"] = d => d["units"]!.AsArray().Add(Unit("kakuu_pack", "架空包", "product", 0)),
            ["投与経路"] = d => { d["route"] = "external"; d["totalUnits"] = new JsonArray(TotalUnit("tablet", "錠", 0)); },
        };
        var result = tablet.Select((t, i) => (t.Key, T($"KC{i:D4}"), With(T($"KC{i:D4}"), t.Value))).ToList();
        // 単位の表示名（1つのファイルの中では符号と1対1なので、この薬だけが使う単位で試す）、投与総量の単位の桁
        static JsonObject Label(string label) => Tablet("KC0100", "架空比べ薬ラベル錠", "10", "kakuu_b", label, 1);
        result.Add(("単位の表示名", Label("架空B"), Label("架空C")));
        result.Add(("投与総量の単位の桁", Injection("KC0101", "架空比べ注"), With(Injection("KC0101", "架空比べ注"), d => d["totalUnits"]![0]!["decimals"] = 1)));
        result.Add(("投与総量の単位", Injection("KC0102", "架空比べ注2"), With(Injection("KC0102", "架空比べ注2"), d => d["totalUnits"]!.AsArray().Add(TotalUnit("tablet", "錠", 0)))));
        return [.. result];
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF5_every_difference_that_changes_how_a_dose_is_written_or_read_is_listed_with_its_drug_and_usage()
    {
        var drugs = DoseDifferences();
        var usages = new (string What, JsonObject Before, JsonObject After)[]
        {
            ("1日の回数", Usage("KW0001", "架空用法1", 3), Usage("KW0001", "架空用法1", 4)),
            ("時点", Usage("KW0002", "架空用法2", 2, "days", "morning", "noon"), Usage("KW0002", "架空用法2", 2, "days", "morning", "evening")),
            ("日数か回数か", Usage("KW0003", "架空用法3", null, "days"), Usage("KW0003", "架空用法3", null, "times")),
        };
        var tenant = await ClinicAsync(
            File_(Old, ("drugs", [.. drugs.Select(d => d.Before), Tablet("KC9999", "架空変わらない薬錠", "10", "kakuu_a", "架空A", 1)]), ("usages", [.. usages.Select(u => u.Before), Usage("KW9999", "架空変わらない用法", 1)])),
            File_(New, ("drugs", [.. drugs.Select(d => d.After), Tablet("KC9999", "架空変わらない薬錠", "10", "kakuu_a", "架空A", 1)]), ("usages", [.. usages.Select(u => u.After), Usage("KW9999", "架空変わらない用法", 1)])));

        var runs = new Dictionary<string, MasterRun> { ["drug"] = await UseOkAsync(tenant, "drug", New), ["usage"] = await UseOkAsync(tenant, "usage", New) };

        Assert.All(drugs, d => runs["drug"].LineOf((string)d.Before["code"]!, "→"));
        Assert.All(usages, u => runs["usage"].LineOf((string)u.Before["code"]!, "→"));
        runs["drug"].LineOf("KC0100", "架空B", "架空C");
        Assert.Matches(@"(?<!\d)10 架空A → 10 mg", runs["drug"].Lines[runs["drug"].LineOf("KC0000", "→")]);
        Assert.Matches(@"(?<!\d)3\D*→\D*4(?!\d)", runs["usage"].Lines[runs["usage"].LineOf("KW0001", "→")]);
        Assert.DoesNotContain("KC9999", runs["drug"].Text, StringComparison.Ordinal); // 変わらないものは出さない
        Assert.DoesNotContain("KW9999", runs["usage"].Text, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF5_renaming_only_the_symbol_of_a_unit_is_one_line_with_a_count_and_does_not_bury_a_strength_change()
    {
        // 申し送り R3：単位の符号を kakuu_ml から kakuu_mL に付け替えただけの版。表示名・基準・桁は同じ
        static JsonObject Liquid(int i, string symbol)
        {
            var drug = Tablet($"KL{i:D4}", $"架空液剤{(char)('あ' + i)}");
            drug["productUnit"] = symbol;
            drug["units"] = new JsonArray(Unit(symbol, "架空ミリ", "product", 1));
            return drug;
        }

        static JsonObject File(string version, string symbol, string amount) => File_(version, ("drugs", [.. Enumerable.Range(1, 60).Select(i => Liquid(i, symbol)), Tablet("KY9001", "架空経口薬L錠", amount)]));
        var tenant = await ClinicAsync(File(Old, "kakuu_ml", "250"), File(New, "kakuu_mL", "25"));

        var run = await UseOkAsync(tenant, "drug", New);

        var dose = run.LineOf("KY9001", "250 mg → 25 mg");
        var renamed = LineMatching(run, $@"kakuu_ml\W*→\W*kakuu_mL.*{Count(60)}", "符号の付け替えのまとめ");
        Assert.True(dose < renamed, "含量の違いが、符号の付け替えの後に出る");
        Assert.DoesNotMatch(@"KL\d{4}", run.Text); // 1件ずつは出さない
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    public async Task MF5_a_renamed_drug_whose_new_name_no_longer_matches_its_strength_is_never_cut_off()
    {
        // 申し送り R1：含量は 5 mg のまま、名前だけが 5mg から 50mg に誤った薬と、数は同じで単位だけが違う薬。名前の違い50件の外にある
        static JsonObject File(string version, bool after) => File_(version, ("drugs",
        [
            .. Renamed(after), Tablet("KS9001", after ? "架空誤記薬M錠 50mg" : "架空誤記薬M錠 5mg", "5"),
            Tablet("KS9002", after ? "架空誤記薬N錠 250mg" : "架空誤記薬N錠 250架空μg", "250", "kakuu_ug", "架空μg"),
        ]));
        var tenant = await ClinicAsync(File(Old, false), File(New, true));

        var run = await UseOkAsync(tenant, "drug", New);

        Assert.Matches(@"(?<!\d)5\s*mg", run.Lines[run.LineOf("KS9001", "架空誤記薬M錠 50mg")].Replace("50mg", "", StringComparison.Ordinal)); // 名前と、合わない含量が並ぶ
        Assert.Contains("架空μg", run.Lines[run.LineOf("KS9002", "架空誤記薬N錠 250mg")], StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Hazard", "HZ-114")]
    [Trait("Hazard", "HZ-171")]
    public async Task MF5_added_removed_and_stopped_drugs_and_the_ones_without_a_claim_code_are_counted_and_added_drugs_show_their_strength()
    {
        var tenant = await ClinicAsync(
            File_(Old, ("drugs", [Tablet("KY0001", "架空残る薬錠", "10"), Tablet("KY0002", "架空消える薬A錠"), Tablet("KY0003", "架空消える薬B錠"), Tablet("KY0004", "架空止まる薬錠", "20")])),
            File_(New, ("drugs",
            [
                Tablet("KY0001", "架空残る薬錠", "10"), Tablet("KY0004", "架空止まる薬錠", "20", available: false), Tablet("KY0101", "架空新薬A錠", "12.5", decimals: 1),
                Tablet("KY0102", "架空新薬B錠 5", "50", claimCode: null), Tablet("KY0103", "架空新薬C錠", claimCode: null), Tablet("KY0104", "架空新薬D錠", claimCode: null),
                Tablet("KY0105", "架空新薬E錠", claimCode: null, available: false), // 使えない薬は、請求用コードの件数に入れない
            ])));

        var run = await UseOkAsync(tenant, "drug", New);

        LineMatching(run, $"増え.*{Count(5)}", "増える薬の件数");
        LineMatching(run, $"なくなる.*{Count(2)}", "なくなる薬の件数");
        LineMatching(run, $"使えなくなる.*{Count(1)}", "使えなくなる薬の件数");
        LineMatching(run, $"請求用コード.*{Count(3)}", "請求用コードのない、使える薬の件数");
        Assert.Matches(@"12\.5\s*mg", run.Lines[run.LineOf("KY0101", "架空新薬A錠")]);
        Assert.Matches(@"(?<!\d)50\s*mg", run.Lines[run.LineOf("KY0102", "架空新薬B錠 5")]); // 名前の数と合わない、増える薬
    }

    // ======================= 検査のセット =======================

    private async Task<string> CreateSetAsync(TestTenant tenant, string name, bool active, params string[] codes)
    {
        var (admin, _) = await StaffOfAsync(tenant, Role.Admin, _admins++);
        return await SaveSetAsync(admin, HttpMethod.Post, "/api/admin/lab-sets", name, active, codes);
    }

    private int _admins = 60;

    private static async Task<string> SaveSetAsync(Browser admin, HttpMethod method, string path, string name, bool active, params string[] codes)
    {
        var response = await admin.SendAsync(method, path, new JsonObject
        {
            ["name"] = name, ["displayOrder"] = 1, ["active"] = active, ["items"] = new JsonArray([.. codes.Select(c => (JsonNode?)JsonValue.Create(c))]),
        });
        Assert.True(response.IsSuccessStatusCode, $"セット：{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        return method == HttpMethod.Post ? (string)(await JsonOf(response))!["setId"]! : "";
    }

    /// <summary>セットが使う ZL6001 だけを変えた、次の版。</summary>
    private static JsonObject LabsChanged(string change)
    {
        var file = SmallLabTests(New);
        var test = file["labTests"]![0]!;
        switch (change)
        {
            case "名前": test["name"] = "架空の別の検査Z"; break;
            case "検体": test["specimen"] = "urine"; break;
            case "使えない": test["available"] = false; break;
            case "なくなる": file["labTests"]!.AsArray().RemoveAt(0); break;
            default: break;
        }

        return file;
    }

    [Theory]
    [InlineData("名前")]
    [InlineData("検体")]
    [InlineData("使えない")]
    [InlineData("なくなる")]
    [Trait("Req", "REQ-410-1")]
    [Trait("Hazard", "HZ-505")]
    public async Task MF5_when_a_test_used_by_an_active_set_changes_the_sets_are_named_before_their_number_must_be_typed(string change)
    {
        var tenant = await ClinicAsync(SmallLabTests(Old), LabsChanged(change));
        await CreateSetAsync(tenant, "架空の定期セット", true, "ZL6001", "ZL6002");
        await CreateSetAsync(tenant, "架空の初診セット", true, "ZL6001");
        await CreateSetAsync(tenant, "架空の影響なしセット", true, "ZL6002");
        await CreateSetAsync(tenant, "架空の外したセット", false, "ZL6001");
        var before = await EverythingAsync();

        foreach (var number in new[] { "", "0", "1", "3", "4", New })
        {
            var refused = (await UseAsync(tenant, "lab", New, new TypedLines(New, number))).AssertExit(1, $"セットの数「{number}」");
            Assert.Equal(2, refused.Asked);
            var shown = refused.AsShownWhenAsked(1); // 数を求められた時点の出力（打った後に名前を出しても、どのセットかを確かめられない）
            shown.LineOf("架空の定期セット");
            shown.LineOf("架空の初診セット");
            shown.LineOf("架空検査A");
            Assert.DoesNotContain("架空の影響なしセット", refused.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("架空の外したセット", refused.Text, StringComparison.Ordinal);
            if (change == "名前") shown.LineOf("架空検査A → 架空の別の検査Z");
        }

        (await UseAsync(tenant, "lab", New, new TypedLines(New))).AssertExit(1, "数を打たずに入力が終わった");
        await AssertUnchangedSinceAsync(before, "セットの数が違う");

        await UseOkAsync(tenant, "lab", New, "2");
        Assert.Equal($"{Source}|{New}", (await CurrentAsync(tenant))["lab"]);
    }

    [Fact]
    [Trait("Req", "REQ-410-1")]
    [Trait("Hazard", "HZ-505")]
    public async Task MF5_the_number_of_sets_is_not_asked_when_no_active_set_uses_a_changed_test()
    {
        var tenant = await ClinicAsync(SmallLabTests(Old), LabsChanged("検体"));
        await CreateSetAsync(tenant, "架空の影響なしセット", true, "ZL6002");
        await CreateSetAsync(tenant, "架空の外したセット", false, "ZL6001");

        var run = await UseOkAsync(tenant, "lab", New);

        Assert.Equal(1, run.Asked);
        // 申し送り R5：セットに入っていない検査の検体の違いも、前と後の値つきで出る（採取の種類を決めるため）
        Assert.Matches("(血液|blood).*→.*(尿|urine)", run.Lines[run.LineOf("ZL6001", "→")]);
    }

    [Fact]
    [Trait("Req", "REQ-410-1")]
    [Trait("Hazard", "HZ-505")]
    public async Task MF5_the_switch_stops_when_the_affected_sets_changed_while_the_answer_was_awaited_even_if_their_number_is_the_same()
    {
        var tenant = await ClinicAsync(SmallLabTests(Old), LabsChanged("名前"));
        var (admin, _) = await StaffOfAsync(tenant, Role.Admin, 41);
        var first = await SaveSetAsync(admin, HttpMethod.Post, "/api/admin/lab-sets", "架空の定期セット", true, "ZL6001");
        var second = await SaveSetAsync(admin, HttpMethod.Post, "/api/admin/lab-sets", "架空の初診セット", true, "ZL6002");
        SortedDictionary<string, List<string>>? after = null;

        // 見せたのは「定期セット」1件。数を打つまでの間に、影響を受けるセットが「初診セット」に入れ替わる（数は1のまま）
        var run = await UseAsync(tenant, "lab", New, new TypedLines((New, null), ("1", async () =>
        {
            await SaveSetAsync(admin, HttpMethod.Put, $"/api/admin/lab-sets/{first}", "架空の定期セット", true, "ZL6002");
            await SaveSetAsync(admin, HttpMethod.Put, $"/api/admin/lab-sets/{second}", "架空の初診セット", true, "ZL6001");
            after = await EverythingAsync();
        })));

        run.AssertExit(1);
        Assert.NotNull(after);
        await AssertUnchangedSinceAsync(after, "影響するセットが変わった後の切り替え");
        Assert.Equal($"{Source}|{Old}", (await CurrentAsync(tenant))["lab"]);
    }
}
