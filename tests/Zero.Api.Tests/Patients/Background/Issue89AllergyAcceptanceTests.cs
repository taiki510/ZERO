using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Patients.Background;

/// <summary>
/// アレルギーの記録（#89、REQ-205、リスクA）の受入試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト。
/// 設計メモ docs/specs/patient-background.md の2・5・6・7・10節）。名前の REQ205_N は REQ-205 の受入条件の番号、HZ は危険事象、ISO は REQ-703 の分離。
/// 実装前なので Status=Pending（CI の対象から外すかどうかは PM の指示に従う。実装の PR で外す）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue89AllergyAcceptanceTests : BackgroundTestBase
{
    // ---------- 1：未確認と「なし」を区別する ----------

    [Fact]
    [Trait("Req", "REQ-205-1")]
    public async Task REQ205_1_patient_without_records_shows_all_three_categories_unconfirmed_not_none()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);

        var json = await ReadAllergiesAsync(s.Doctor, pid);
        Assert.Equal("unconfirmed", (string)json["summary"]!["overall"]!);
        Assert.Equal(3, json["categories"]!.AsArray().Count);
        foreach (var c in json["categories"]!.AsArray())
        {
            Assert.Equal("unconfirmed", (string)c!["status"]!);
            Assert.Empty(c["entries"]!.AsArray());
            Assert.Null(c["noneConfirmation"]);
        }
        Assert.Equal(["drug", "food", "other"], json["summary"]!["unconfirmedCategories"]!.AsArray().Select(x => (string)x!).ToArray());
        Assert.Equal(0, (await BackgroundCountsAsync(tenant)).Sum()); // 読んだだけでは何も書かれない
    }

    [Fact]
    [Trait("Req", "REQ-205-1")]
    public async Task REQ205_1_none_in_one_category_does_not_make_the_others_none()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await NoneOkAsync(s.Doctor, pid, K.Drug);

        Assert.Equal("none_confirmed", await StatusAsync(s.Doctor, pid, K.Drug));
        Assert.Equal("unconfirmed", await StatusAsync(s.Doctor, pid, K.Food));
        Assert.Equal("unconfirmed", await StatusAsync(s.Doctor, pid, K.Other));
        Assert.Equal("unconfirmed", (string)(await ReadAllergiesAsync(s.Doctor, pid))["summary"]!["overall"]!);
    }

    // ---------- 2：「なし（確認済み）」 ----------

    [Fact]
    [Trait("Req", "REQ-205-2")]
    public async Task REQ205_2_none_confirmation_keeps_source_staff_and_time()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var r = await NoneAsync(s.Nurse, pid, K.Drug, null, "family_report");
        Assert.True(r.IsSuccessStatusCode);

        var none = (await SectionOfAsync(s.Doctor, pid, K.Drug))["noneConfirmation"]!;
        Assert.Equal("family_report", (string)none["source"]!);
        Assert.NotNull(none["confirmedBy"]!["staffId"]);
        Assert.Equal("架空 看護一", (string)none["confirmedBy"]!["displayName"]!);
        Assert.NotNull(none["confirmedAt"]);
        Assert.NotNull(none["confirmedOn"]);
    }

    [Theory]
    [Trait("Req", "REQ-205-2")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not_a_source")]
    public async Task REQ205_2_none_confirmation_without_valid_source_is_400_and_writes_nothing(string? source)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var r = await NoneAsync(s.Doctor, pid, K.Drug, null, source);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(0, await CountRowsAsync("patients.background_section_event", tenant));
    }

    [Fact]
    [Trait("Req", "REQ-205-2")]
    public async Task REQ205_2_none_confirmation_with_an_active_entry_is_409_entries_exist_and_writes_nothing()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var entry = await CreateOkAsync(s.Nurse, pid, K.Drug);
        var before = await BackgroundCountsAsync(tenant);

        // 版は今のまま（entry.StateEventId）。有効な件があるので、版が合っていても拒む
        var r = await NoneAsync(s.Doctor, pid, K.Drug, entry.StateEventId);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(Urn("background-entries-exist"), ProblemType(await JsonOf(r)));
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
        Assert.Equal("present", await StatusAsync(s.Doctor, pid, K.Drug));
    }

    [Fact]
    [Trait("Req", "REQ-205-2")]
    public async Task REQ205_2_none_confirmation_can_be_recorded_again_and_the_newer_one_is_in_force()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var first = await NoneOkAsync(s.Doctor, pid, K.Food);
        var second = await NoneAsync(s.Doctor, pid, K.Food, first, "referral_letter");
        Assert.True(second.IsSuccessStatusCode);
        Assert.Equal(2, await CountRowsAsync("patients.background_section_event", tenant));
        Assert.Equal("referral_letter", (string)(await SectionOfAsync(s.Doctor, pid, K.Food))["noneConfirmation"]!["source"]!);
    }

    // ---------- 3：件の記録 ----------

    [Theory]
    [Trait("Req", "REQ-205-3")]
    [InlineData("", "全身の発疹")]
    [InlineData("   ", null)]
    [InlineData("‮架空薬", null)]
    [InlineData("架空​薬", null)]
    [InlineData("架空\t薬", null)]
    public async Task REQ205_3_empty_or_unusable_cause_is_400_and_writes_nothing(string cause, string? symptom)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var body = Content(K.Drug, cause, pid);
        body["symptom"] = symptom;
        body["requestId"] = Guid.NewGuid().ToString();
        var r = await s.Doctor.PostAsync(CreatePath(pid, K.Drug), body);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(0, await CountRowsAsync("patients.background_entry", tenant));
    }

    [Theory]
    [Trait("Req", "REQ-205-3")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("air")]
    public async Task REQ205_3_missing_or_unknown_category_is_400_and_writes_nothing(string? category)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var body = Content(K.Drug, Marker, pid);
        body["category"] = category;
        body["requestId"] = Guid.NewGuid().ToString();
        var r = await s.Doctor.PostAsync(CreatePath(pid, K.Drug), body);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(0, await CountRowsAsync("patients.background_entry", tenant));
    }

    [Fact]
    [Trait("Req", "REQ-205-3")]
    public async Task REQ205_3_symptom_is_optional_and_a_code_field_is_rejected_as_unknown()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var body = Content(K.Drug, Marker, pid);
        body.Remove("symptom");
        body["requestId"] = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.Created, (await s.Doctor.PostAsync(CreatePath(pid, K.Drug), body)).StatusCode);

        var withCode = Content(K.Drug, "架空薬B", pid);
        withCode["causeCode"] = "X123"; // 6.1節：コードの欄は M3 まで受け取らない（知らない項目で 400）
        withCode["requestId"] = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Doctor.PostAsync(CreatePath(pid, K.Drug), withCode)).StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-205-3")]
    public async Task REQ205_3_adding_an_entry_after_none_makes_status_present_and_keeps_the_earlier_none_in_history()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await NoneOkAsync(s.Doctor, pid, K.Drug);
        await CreateOkAsync(s.Nurse, pid, K.Drug);

        Assert.Equal("present", await StatusAsync(s.Doctor, pid, K.Drug));
        Assert.Null((await SectionOfAsync(s.Doctor, pid, K.Drug))["noneConfirmation"]); // 前の「なし」は効力を失った
        var history = (await ReadAllergiesAsync(s.Doctor, pid, "history"))["history"]!.AsArray();
        Assert.Contains(history, h => (string)h!["kind"]! == "state_event" && (string?)h["eventKind"] == "none_confirmed");
    }

    // ---------- 4：追記だけ（訂正・取り消し） ----------

    [Fact]
    [Trait("Req", "REQ-205-4")]
    [Trait("Hazard", "HZ-404")]
    public async Task REQ205_4_correction_adds_a_version_and_history_keeps_the_previous_content()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Nurse, pid, K.Drug, "架空薬A");

        var r = await CorrectEntryAsync(s.Doctor, pid, K.Drug, e.EntryId, e.VersionId, "架空薬A訂正後");
        Assert.True(r.IsSuccessStatusCode);
        Assert.Equal(2, await CountRowsAsync("patients.allergy_entry_version", tenant));

        var now = ActiveEntries(await SectionOfAsync(s.Doctor, pid, K.Drug), K.Drug).Single()!;
        Assert.Equal("架空薬A訂正後", (string)now["cause"]!);
        Assert.Equal(2, (int)now["version"]!);
        var history = (await ReadAllergiesAsync(s.Doctor, pid, "history"))["history"]!.ToJsonString();
        Assert.Contains("架空薬A\"", history); // 前の内容が残る
        Assert.Contains("架空薬A訂正後", history);
    }

    [Theory]
    [Trait("Req", "REQ-205-4")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task REQ205_4_retraction_without_reason_is_400_and_writes_nothing(string? reason)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Drug);
        var before = await BackgroundCountsAsync(tenant);

        var r = await RetractAsync(s.Doctor, pid, K.Drug, e.EntryId, e.VersionId, reason);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
        Assert.Equal("present", await StatusAsync(s.Doctor, pid, K.Drug));
    }

    [Fact]
    [Trait("Req", "REQ-205-4")]
    [Trait("Hazard", "HZ-401")]
    public async Task REQ205_4_retracting_the_last_entry_returns_to_unconfirmed_never_to_none_confirmed()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Drug);

        var r = await RetractAsync(s.Doctor, pid, K.Drug, e.EntryId, e.VersionId, "誤って記録した");
        Assert.True(r.IsSuccessStatusCode);
        Assert.Equal("unconfirmed", await StatusAsync(s.Doctor, pid, K.Drug));
        Assert.Equal("unconfirmed", (string)(await ReadAllergiesAsync(s.Doctor, pid))["summary"]!["overall"]!);
        // 取り消した理由が履歴に残る
        Assert.Contains("誤って記録した", (await ReadAllergiesAsync(s.Doctor, pid, "history"))["history"]!.ToJsonString());
    }

    [Fact]
    [Trait("Req", "REQ-205-4")]
    [Trait("Hazard", "HZ-407")]
    public async Task REQ205_4_correction_changing_category_is_rejected_and_writes_nothing()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Drug);
        var before = await BackgroundCountsAsync(tenant);

        var r = await CorrectEntryAsync(s.Doctor, pid, K.Drug, e.EntryId, e.VersionId, "架空薬A", asKind: K.Food);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(Urn("background-section-immutable"), ProblemType(await JsonOf(r)));
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
        Assert.Equal("unconfirmed", await StatusAsync(s.Doctor, pid, K.Food));
    }

    [Fact]
    [Trait("Req", "REQ-205-4")]
    public async Task REQ205_4_retracted_entry_cannot_be_corrected_or_retracted_again_by_another_staff()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Drug);
        var retract = await RetractAsync(s.Doctor, pid, K.Drug, e.EntryId, e.VersionId, "誤り");
        var retractedVersion = (string)(await JsonOf(retract))!["versionId"]!;
        var before = await BackgroundCountsAsync(tenant);

        var correct = await CorrectEntryAsync(s.Doctor, pid, K.Drug, e.EntryId, retractedVersion, "架空薬A訂正後");
        Assert.Equal(HttpStatusCode.Conflict, correct.StatusCode);
        Assert.Equal(Urn("background-entry-retracted"), ProblemType(await JsonOf(correct)));
        var again = await RetractAsync(s.Nurse, pid, K.Drug, e.EntryId, retractedVersion, "別の職員が重ねて取り消す");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
    }

    // ---------- 5・9：まとめ（27通り。期待は規則の表を試験の側に別に書く） ----------

    public static TheoryData<string, string, string> SummaryCombinations()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var d in new[] { "present", "none", "unconfirmed" })
            foreach (var f in new[] { "present", "none", "unconfirmed" })
                foreach (var o in new[] { "present", "none", "unconfirmed" })
                    data.Add(d, f, o);
        return data;
    }

    private static string ExpectedOverall(params string[] states) =>
        states.Contains("present") ? "present" : states.Contains("unconfirmed") ? "unconfirmed" : "none_confirmed";

    [Theory]
    [Trait("Req", "REQ-205-9")]
    [Trait("Hazard", "HZ-401")]
    [MemberData(nameof(SummaryCombinations))]
    public async Task REQ205_9_summary_follows_rule(string drug, string food, string other)
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var states = new (K Kind, string State)[] { (K.Drug, drug), (K.Food, food), (K.Other, other) };
        foreach (var (kind, state) in states)
        {
            if (state == "present") await CreateOkAsync(s.Doctor, pid, kind);
            else if (state == "none") await NoneOkAsync(s.Doctor, pid, kind);
        }

        var summary = (await ReadAllergiesAsync(s.Doctor, pid))["summary"]!;
        var overall = ExpectedOverall(drug, food, other);
        Assert.Equal(overall, (string)summary["overall"]!);
        string[] Names(string wanted) => states.Where(x => x.State == wanted).Select(x => Category(x.Kind)).ToArray();
        if (overall == "present")
            Assert.Equal(Names("present"), summary["presentCategories"]!.AsArray().Select(x => (string)x!).ToArray());
        if (overall is "present" or "unconfirmed")
            Assert.Equal(Names("unconfirmed"), summary["unconfirmedCategories"]!.AsArray().Select(x => (string)x!).ToArray());
        if (overall == "none_confirmed")
            Assert.NotNull(summary["oldestConfirmedOn"]);
        else
            Assert.Null(summary["oldestConfirmedOn"]);
    }

    // ---------- 13：職種ごとの見える範囲 ----------

    [Fact]
    [Trait("Req", "REQ-205-13")]
    [Trait("Hazard", "HZ-401")]
    public async Task REQ205_13_dietitian_sees_food_only_and_never_a_whole_none()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await NoneOkAsync(s.Doctor, pid, K.Food);
        await NoneOkAsync(s.Doctor, pid, K.Drug);
        await NoneOkAsync(s.Doctor, pid, K.Other);

        var json = await ReadAllergiesAsync(s.Dietitian, pid);
        Assert.Equal(["food"], json["visibleCategories"]!.AsArray().Select(x => (string)x!).ToArray());
        Assert.Equal(["drug", "other"], json["hiddenCategories"]!.AsArray().Select(x => (string)x!).ToArray());
        Assert.Equal("none_confirmed_in_visible_scope", (string)json["summary"]!["overall"]!);
        Assert.Single(json["categories"]!.AsArray());
        Assert.Equal("food", (string)json["categories"]![0]!["category"]!);
    }

    [Fact]
    [Trait("Req", "REQ-205-13")]
    [Trait("Hazard", "HZ-401")]
    public async Task REQ205_13_clerk_sees_drug_and_other_only_and_never_a_whole_none()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await NoneOkAsync(s.Doctor, pid, K.Drug);
        await NoneOkAsync(s.Doctor, pid, K.Other);

        var json = await ReadAllergiesAsync(s.Clerk, pid);
        Assert.Equal(["food"], json["hiddenCategories"]!.AsArray().Select(x => (string)x!).ToArray());
        Assert.Equal("none_confirmed_in_visible_scope", (string)json["summary"]!["overall"]!);
        Assert.DoesNotContain(json["categories"]!.AsArray(), c => (string)c!["category"]! == "food");
    }

    public static TheoryData<string> ThreeStates() => new() { "present", "none", "unconfirmed" };

    private static async Task SetStateAsync(Browser b, string pid, K k, string state)
    {
        if (state == "present") await CreateOkAsync(b, pid, k);
        else if (state == "none") await NoneOkAsync(b, pid, k);
    }

    public static TheoryData<string, string> DrugAndOtherStates()
    {
        var d = new TheoryData<string, string>();
        foreach (var a in new[] { "present", "none", "unconfirmed" })
            foreach (var b in new[] { "present", "none", "unconfirmed" }) d.Add(a, b);
        return d;
    }

    [Theory]
    [Trait("Req", "REQ-205-13")]
    [MemberData(nameof(DrugAndOtherStates))]
    public async Task REQ205_13_dietitian_response_is_unchanged_by_drug_and_other(string drug, string other)
    {
        var (_, s) = await SetUpStaffAsync();
        var baseline = await NewPatientAsync(s.Clerk, 1);
        var changed = await NewPatientAsync(s.Clerk, 2);
        await SetStateAsync(s.Doctor, changed, K.Drug, drug);
        await SetStateAsync(s.Doctor, changed, K.Other, other);

        // 食物の状態は同じ（未確認）。範囲の外が変わっても、応答は患者IDと「読んだ時刻」のほかは1バイトも変わらない
        var a = Stable(await ReadAllergiesAsync(s.Dietitian, baseline)).Replace(baseline, "PID");
        var b = Stable(await ReadAllergiesAsync(s.Dietitian, changed)).Replace(changed, "PID");
        Assert.Equal(a, b);
    }

    [Theory]
    [Trait("Req", "REQ-205-13")]
    [MemberData(nameof(ThreeStates))]
    public async Task REQ205_13_clerk_response_is_unchanged_by_food(string food)
    {
        var (_, s) = await SetUpStaffAsync();
        var baseline = await NewPatientAsync(s.Clerk, 1);
        var changed = await NewPatientAsync(s.Clerk, 2);
        await SetStateAsync(s.Doctor, changed, K.Food, food);

        var a = Stable(await ReadAllergiesAsync(s.Clerk, baseline)).Replace(baseline, "PID");
        var b = Stable(await ReadAllergiesAsync(s.Clerk, changed)).Replace(changed, "PID");
        Assert.Equal(a, b);
    }

    [Theory]
    [Trait("Req", "REQ-205-13")]
    [InlineData("history")]
    [InlineData("refresh-without-token")]
    public async Task REQ205_13_out_of_scope_categories_do_not_appear_in_other_reads_for_the_dietitian(string read)
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await CreateOkAsync(s.Doctor, pid, K.Drug, "架空薬A秘");
        await CreateOkAsync(s.Doctor, pid, K.Other, "架空その他秘");

        var response = read == "history"
            ? await s.Dietitian.GetAsync($"{Api}/{pid}/allergies?include=history")
            : await s.Dietitian.GetAsync($"{Api}/{pid}/allergies/refresh"); // 印なしは拒まれ、どの道でも内容は出ない
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("架空薬A秘", text);
        Assert.DoesNotContain("架空その他秘", text);
    }

    [Fact]
    [Trait("Req", "REQ-205-13")]
    public async Task REQ205_13_reading_an_out_of_scope_entry_is_404_identical_to_a_nonexistent_one()
    {
        var (_, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var drug = await CreateOkAsync(s.Doctor, pid, K.Drug);

        var outOfScope = await s.Dietitian.GetAsync($"{Api}/{pid}/allergies/entries/{drug.EntryId}");
        var nonexistent = await s.Dietitian.GetAsync($"{Api}/{pid}/allergies/entries/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, outOfScope.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, nonexistent.StatusCode);
        Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
            await nonexistent.Content.ReadAsStringAsync(Ct), await outOfScope.Content.ReadAsStringAsync(Ct)));
    }

    // ---------- 6：職種ごとの書く範囲（職種4 × 操作4 × 分類3） ----------

    public static TheoryData<string, string, string> ScopeMatrix()
    {
        var d = new TheoryData<string, string, string>();
        foreach (var role in new[] { "physician", "nurse", "dietitian", "clerk" })
            foreach (var op in new[] { "create", "correct", "retract", "none" })
                foreach (var cat in new[] { "drug", "food", "other" })
                    d.Add(role, op, cat);
        return d;
    }

    [Theory]
    [Trait("Req", "REQ-205-6")]
    [Trait("Hazard", "HZ-407")]
    [MemberData(nameof(ScopeMatrix))]
    public async Task REQ205_6_staff_kind_scope_is_enforced(string role, string operation, string category)
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var kind = category switch { "drug" => K.Drug, "food" => K.Food, _ => K.Other };
        var actor = role switch { "physician" => s.Doctor, "nurse" => s.Nurse, "dietitian" => s.Dietitian, _ => s.Clerk };
        Entry? target = operation is "correct" or "retract" ? await CreateOkAsync(s.Doctor, pid, kind) : null;
        var before = await BackgroundCountsAsync(tenant);

        var response = operation switch
        {
            "create" => await CreateAsync(actor, pid, kind, "架空薬C"),
            "none" => await NoneAsync(actor, pid, kind, null),
            "correct" => await CorrectEntryAsync(actor, pid, kind, target!.EntryId, target.VersionId, "架空薬C"),
            _ => await RetractAsync(actor, pid, kind, target!.EntryId, target.VersionId, "試験の取り消し"),
        };

        var inScope = role is "physician" or "nurse" || (role == "dietitian" && kind == K.Food);
        if (inScope)
        {
            Assert.True(response.IsSuccessStatusCode, $"{role} {operation} {category}: {(int)response.StatusCode}");
        }
        else
        {
            // 医事職員は書く口すべてで 403。管理栄養士の範囲の外：作成・なしは 403、件を指す操作は 404（5.4節）
            var expected = role == "clerk" || operation is "create" or "none" ? HttpStatusCode.Forbidden : HttpStatusCode.NotFound;
            Assert.Equal(expected, response.StatusCode);
            Assert.Equal(before, await BackgroundCountsAsync(tenant));
        }
    }

    // ---------- 7：同一人物の疑いの印の相手のアレルギー ----------

    private static async Task<(string A, string B)> LinkedPairAsync(Staff s)
    {
        var a = await NewPatientAsync(s.Clerk, 1);
        var b = await NewPatientAsync(s.Clerk, 2);
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(s.Clerk, a, b, "試験用の印")).StatusCode);
        return (a, b);
    }

    private static JsonNode LinkOf(JsonNode allergies, string partnerId) =>
        allergies["linkedPatients"]!.AsArray().Single(l => (string)l!["patientId"]! == partnerId)!;

    [Fact]
    [Trait("Req", "REQ-205-7")]
    [Trait("Req2", "REQ-209-4")]
    public async Task REQ205_7_partner_with_a_drug_entry_shows_present_and_partner_unconfirmed_or_none_shows_not_present()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var (a, b) = await LinkedPairAsync(s);

        Assert.Equal("not_present", (string)LinkOf(await ReadAllergiesAsync(s.Doctor, a), b)["allergyInVisibleScope"]!); // 未確認
        await NoneOkAsync(s.Doctor, b, K.Drug);
        Assert.Equal("not_present", (string)LinkOf(await ReadAllergiesAsync(s.Doctor, a), b)["allergyInVisibleScope"]!); // なし。未確認と区別しない
        await CreateOkAsync(s.Doctor, b, K.Other);
        var json = await ReadAllergiesAsync(s.Doctor, a);
        Assert.Equal("present", (string)LinkOf(json, b)["allergyInVisibleScope"]!);
        // 相手の中身・件数・状態の文字は返さない
        var text = LinkOf(json, b).ToJsonString();
        Assert.DoesNotContain(Marker, text);
        Assert.True(await CountAuditAsync(tenant, "patient.linked_allergy_checked", b) >= 1); // 相手の患者IDで記録
    }

    [Fact]
    [Trait("Req", "REQ-205-7")]
    public async Task REQ205_7_dietitian_sees_partner_allergy_only_within_the_food_scope()
    {
        var (_, s) = await SetUpStaffAsync();
        var (a, b) = await LinkedPairAsync(s);
        await CreateOkAsync(s.Doctor, b, K.Drug);
        Assert.Equal("not_present", (string)LinkOf(await ReadAllergiesAsync(s.Dietitian, a), b)["allergyInVisibleScope"]!);
        await CreateOkAsync(s.Doctor, b, K.Food, "架空食物A");
        Assert.Equal("present", (string)LinkOf(await ReadAllergiesAsync(s.Dietitian, a), b)["allergyInVisibleScope"]!);
    }

    [Fact]
    [Trait("Req", "REQ-205-7")]
    [Trait("Req2", "REQ-205-10")]
    public async Task REQ205_7_linked_patient_inconsistency_marks_only_that_partner_unreadable()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var (a, b) = await LinkedPairAsync(s);
        var c = await NewPatientAsync(s.Clerk, 3);
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(s.Clerk, a, c, "試験用の印2")).StatusCode);
        await CreateOkAsync(s.Doctor, a, K.Drug, "架空薬自分");
        await CreateOkAsync(s.Doctor, b, K.Drug);
        await CreateOkAsync(s.Doctor, c, K.Drug, "架空薬C相手");
        await BreakAllergyCountAsync(tenant, b); // 相手 b の台帳の件数と件の数を食い違わせる

        var r = await s.Doctor.GetAsync($"{Api}/{a}/allergies");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var json = (await JsonOf(r))!;
        Assert.Equal("unreadable", (string)LinkOf(json, b)["allergyInVisibleScope"]!);
        Assert.Equal("present", (string)LinkOf(json, c)["allergyInVisibleScope"]!);
        Assert.Equal("present", (string)json["summary"]!["overall"]!);
    }

    // ---------- 10：読めないとき空や「未確認」を返さない ----------

    [Fact]
    [Trait("Req", "REQ-205-10")]
    [Trait("Hazard", "HZ-401")]
    public async Task REQ205_10_when_the_ledger_and_entries_disagree_reading_is_500_not_unconfirmed()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        await CreateOkAsync(s.Doctor, pid, K.Drug);
        await BreakAllergyCountAsync(tenant, pid);

        var r = await s.Doctor.GetAsync($"{Api}/{pid}/allergies");
        Assert.Equal(HttpStatusCode.InternalServerError, r.StatusCode);
        var text = await r.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("unconfirmed", text);
        Assert.DoesNotContain(Marker, text);
    }

    [Fact]
    [Trait("Req", "REQ-205-10")]
    [Trait("Req2", "REQ-205-11")]
    public async Task REQ205_10_when_the_audit_cannot_be_written_reads_and_writes_give_503_with_no_content_and_leave_no_rows()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Drug);
        var before = await BackgroundCountsAsync(tenant);

        await using (await HoldAuditLockAsync(tenant))
        {
            var read = await s.Doctor.GetAsync($"{Api}/{pid}/allergies");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, read.StatusCode);
            await AssertBodyHasNoContentAsync(read, Marker, "unconfirmed", "present");

            var create = await CreateAsync(s.Doctor, pid, K.Food, "架空食物A");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, create.StatusCode);
            await AssertBodyHasNoContentAsync(create, "架空食物A");
            var retract = await RetractAsync(s.Doctor, pid, K.Drug, e.EntryId, e.VersionId, "監査が書けない間の取り消し");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, retract.StatusCode);
        }

        Assert.Equal(before, await BackgroundCountsAsync(tenant)); // 書き込みも残らない
        Assert.Equal("present", await StatusAsync(s.Doctor, pid, K.Drug));
    }

    // ---------- 11：監査 ----------

    [Fact]
    [Trait("Req", "REQ-205-11")]
    [Trait("Req2", "REQ-704-2")]
    public async Task REQ205_11_writes_and_reads_are_audited_with_the_written_patient_and_without_content()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var other = await NewPatientAsync(s.Clerk, 2);
        var e = await CreateOkAsync(s.Nurse, pid, K.Drug, "架空薬A");
        Assert.True((await CorrectEntryAsync(s.Doctor, pid, K.Drug, e.EntryId, e.VersionId, "架空薬A訂正後")).IsSuccessStatusCode);
        await NoneOkAsync(s.Doctor, pid, K.Food);
        var viewsBefore = await CountAuditAsync(tenant, "patient.viewed", pid);
        await ReadAllergiesAsync(s.Doctor, pid);

        Assert.Equal(1, await CountAuditAsync(tenant, "patient.background_entry_created", pid));
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.background_entry_corrected", pid));
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.background_none_confirmed", pid));
        Assert.Equal(0, await CountAuditAsync(tenant, "patient.background_entry_created", other));
        Assert.Equal(viewsBefore + 1, await CountAuditAsync(tenant, "patient.viewed", pid)); // 1回の閲覧は1件
        Assert.False(await AuditRowsContainAsync(tenant, "架空薬A"));
        AssertLogsDoNotContain("架空薬A", "全身の発疹");
    }

    [Fact]
    [Trait("Req", "REQ-205-11")]
    public async Task REQ205_11_rejected_requests_and_conflicts_are_not_recorded_as_writes()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var e = await CreateOkAsync(s.Doctor, pid, K.Drug);
        await RetractAsync(s.Doctor, pid, K.Drug, e.EntryId, e.VersionId, null); // 400
        await NoneAsync(s.Doctor, pid, K.Drug, e.StateEventId); // 409
        Assert.Equal(0, await CountAuditAsync(tenant, "patient.background_entry_retracted", pid));
        Assert.Equal(0, await CountAuditAsync(tenant, "patient.background_none_confirmed", pid));
    }

    // ---------- 8：二重送信・取り違え（HZ-402・HZ-403 のうちアレルギーの入口） ----------

    [Fact]
    [Trait("Req", "REQ-205-8")]
    [Trait("Hazard", "HZ-403")]
    public async Task REQ205_8_duplicate_create_with_same_request_id_creates_one_entry_and_a_changed_body_is_409()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var requestId = Guid.NewGuid();
        var first = await CreateAsync(s.Doctor, pid, K.Drug, Marker, requestId);
        var second = await CreateAsync(s.Doctor, pid, K.Drug, Marker, requestId);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(1, await CountRowsAsync("patients.background_entry", tenant));
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.background_entry_created", pid)); // 監査も足さない

        var changed = await CreateAsync(s.Doctor, pid, K.Drug, "架空薬B", requestId);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.Equal(Urn("request-id-reused"), ProblemType(await JsonOf(changed)));
        Assert.Equal(1, await CountRowsAsync("patients.background_entry", tenant));
    }

    [Fact]
    [Trait("Req", "REQ-205-8")]
    [Trait("Hazard", "HZ-403")]
    public async Task REQ205_8_concurrent_duplicate_create_with_same_request_id_leaves_one_entry()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var requestId = Guid.NewGuid();
        var rs = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => CreateAsync(s.Doctor, pid, K.Drug, Marker, requestId)));
        Assert.All(rs, r => Assert.True(r.IsSuccessStatusCode));
        Assert.Equal(1, await CountRowsAsync("patients.background_entry", tenant));
    }

    [Fact]
    [Trait("Req", "REQ-205-8")]
    [Trait("Hazard", "HZ-403")]
    public async Task REQ205_8_duplicate_create_after_another_staff_corrected_returns_the_existing_entry()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var requestId = Guid.NewGuid();
        var e = await CreateOkAsync(s.Nurse, pid, K.Drug, Marker, requestId);
        Assert.True((await CorrectEntryAsync(s.Doctor, pid, K.Drug, e.EntryId, e.VersionId, "架空薬A訂正後")).IsSuccessStatusCode);

        var resend = await CreateAsync(s.Nurse, pid, K.Drug, Marker, requestId); // 版1と比べる。今の版とは比べない
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        Assert.Equal(1, await CountRowsAsync("patients.background_entry", tenant));
    }

    [Fact]
    [Trait("Req", "REQ-205-8")]
    [Trait("Hazard", "HZ-403")]
    public async Task REQ205_8_none_from_a_stale_screen_after_another_staff_added_an_entry_is_409_and_writes_nothing()
    {
        var (tenant, s) = await SetUpStaffAsync();
        var pid = await NewPatientAsync(s.Clerk, 1);
        var seenByDoctor = await StateEventIdAsync(s.Doctor, pid, K.Drug); // 医師の画面は「未確認」を見ている（null）
        await CreateOkAsync(s.Nurse, pid, K.Drug);
        var before = await BackgroundCountsAsync(tenant);

        var r = await NoneAsync(s.Doctor, pid, K.Drug, seenByDoctor);
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal(Urn("version-conflict"), ProblemType(await JsonOf(r)));
        Assert.Equal(before, await BackgroundCountsAsync(tenant));
        Assert.Equal("present", await StatusAsync(s.Doctor, pid, K.Drug));
    }

    [Fact]
    [Trait("Req", "REQ-205-8")]
    [Trait("Hazard", "HZ-402")]
    public async Task REQ205_8_concurrent_none_and_create_in_same_category_let_only_a_consistent_result_remain()
    {
        // 同じ台帳の先頭を読んだ「なし」と件の作成を同時に送る。20回くり返し、「件があるのに『なし』が最後」にならないこと
        var (tenant, s) = await SetUpStaffAsync();
        for (var i = 0; i < 20; i++)
        {
            var pid = await NewPatientAsync(s.Clerk, 10 + i);
            var seen = await StateEventIdAsync(s.Doctor, pid, K.Drug);
            var none = NoneAsync(s.Doctor, pid, K.Drug, seen);
            var create = CreateAsync(s.Nurse, pid, K.Drug, Marker);
            var rs = await Task.WhenAll(none, create);
            Assert.Contains(rs, r => r.IsSuccessStatusCode);
            var status = await StatusAsync(s.Doctor, pid, K.Drug);
            if (rs[1].IsSuccessStatusCode) Assert.Equal("present", status); // 件が作られたなら、最後の状態は「あり」
            else Assert.Equal("none_confirmed", status);
            Assert.Equal(rs[0].IsSuccessStatusCode && rs[1].IsSuccessStatusCode ? 2 : 1, await CountLedgerRowsAsync(tenant, pid));
        }
    }

    private async Task<long> CountLedgerRowsAsync(TestTenant tenant, string pid)
    {
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("SELECT count(*) FROM patients.background_section_event WHERE tenant_id = @t AND patient_id = @p", connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        command.Parameters.AddWithValue("p", Guid.Parse(pid));
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}
