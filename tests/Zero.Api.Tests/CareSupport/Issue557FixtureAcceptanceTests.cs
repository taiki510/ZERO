using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using static Zero.Api.Tests.CareSupport.EnrollmentSteps;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 台帳の登録と確かめ（#557、リスクA）の受入試験のうち、本体では作れない連携元の状態（生年月日がない・カナが読みの鍵にならない・記録の形が崩れている、など）を
/// 架空の連携元（fixture）で作って確かめるもの。設計メモ docs/specs/care-enrollment.md 6・7・10.1節。番号は 10.1 の受入条件。
/// 推測した点：台帳の検索の endNote・endNoteWithheld・currentSourceState は items[] の項目（6.3・11.8 の A2・A3）。
/// </summary>
[Trait("Issue", "557")]
[Trait("Status", "Pending")]
public sealed class Issue557FixtureAcceptanceTests : CareTestBase
{
    private const string Number = "P-0002";
    private const string Name = "架空　患者S02";
    private const string Birth = "1975-06-15";
    private readonly Issue557Hooks _hooks = new();

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        _hooks.Install(builder);
    }

    private static JsonObject WithKana(JsonObject patient, string kana)
    {
        patient["name"]!.AsArray().Add((JsonNode)new JsonObject
        {
            ["extension"] = new JsonArray(new JsonObject { ["url"] = "http://hl7.org/fhir/StructureDefinition/iso21090-EN-representation", ["valueCode"] = "SYL" }),
            ["text"] = kana,
        });
        return patient;
    }

    private static JsonObject WithBirth(JsonObject patient, string? birth)
    {
        if (birth is null) patient.Remove("birthDate");
        else patient["birthDate"] = birth;
        return patient;
    }

    private Task<long> EnrollmentsAsync(Ctx c) => Count("SELECT count(*) FROM care.enrollment WHERE tenant_id=@t", ("t", c.Tenant.Id));

    private async Task<Guid> EnrollKeyAsync(Ctx c, string number) => await ConfirmAndEnrollAsync(await As(c.NurseA), Key(number));

    private async Task<JsonArray> SearchItemsAsync(Ctx c, string number, TestStaff? by = null)
    {
        var response = await (await As(by ?? c.NurseA)).PostAsync(SearchPath, new JsonObject { ["patientKey"] = Key(number) });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))![ItemsField]!.AsArray();
    }

    private async Task<JsonNode> OneItemAsync(Ctx c, string number = Number) => Assert.Single(await SearchItemsAsync(c, number))!;

    private async Task AvailableAsync(Ctx c, bool available) =>
        Assert.True((await (await As(c.NurseA)).SendAsync(HttpMethod.Put, DevSourceAvailability, new JsonObject { ["available"] = available })).IsSuccessStatusCode);

    // ======================= EN-1・EN-9・EN-10 数えられないもの =======================

    [Theory]
    [InlineData(null)] // カナがない
    [InlineData("ｶｸｳ ｶﾝｼﾞｬ")] // 読みの鍵を作れない
    [InlineData("かくう　かんじゃ")]
    [Trait("Req", "EN-1")]
    [Trait("Req", "EN-9")]
    [Trait("Hazard", "HZ-215")]
    public async Task EN1_EN9_patient_whose_kana_gives_no_reading_key_has_null_kana_counts_and_needs_the_acknowledgement(string? kana)
    {
        var c = await SetUpCareAsync();
        var patient = PatientResource("pt-2", Number);
        await PutSourceAsync(c, kana is null ? patient : WithKana(patient, kana), PatientResource("pt-3", "P-0003", name: "別人　誕生日"));
        var nurse = await As(c.NurseA);

        var lookup = await UsableLookupAsync(nurse, Key(Number));

        AssertSimilar(lookup, null, 1, null);
        Assert.Equal(1, await Count("SELECT count(*) FROM care.source_patient_lookup WHERE id=@i AND same_kana_count IS NULL AND same_birth_date_count=1 AND same_kana_and_birth_date_count IS NULL", ("i", IdOf(lookup))));
        await RefusedAsync(await SendEnrollAsync(nurse, BodyOf(lookup, acknowledged: false)), HttpStatusCode.UnprocessableEntity, "similar-not-acknowledged");
        Assert.Equal(0, await EnrollmentsAsync(c));
        await CreatedIdAsync(await SendEnrollAsync(nurse, BodyOf(lookup))); // 氏名のカナが null でも、確かめたと示せば登録できる
    }

    /// <summary>ほかに似た患者がいなくても、数えられない項目が残る患者には確かめの印が要る（null を0と扱わない）。</summary>
    [Fact]
    [Trait("Req", "EN-9")]
    [Trait("Req", "EN-10")]
    [Trait("Hazard", "HZ-215")]
    public async Task EN10_when_every_count_fails_the_patient_is_shown_the_counts_are_null_and_the_acknowledgement_is_required()
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, WithKana(PatientResource("pt-2", Number), "カクウ　カンジャ"));
        var nurse = await As(c.NurseA);
        AssertSimilar(await UsableLookupAsync(nurse, Key(Number)), 0, 0, 0); // 対照：止めなければ数えられる
        _hooks.FailCounting();

        var lookup = await UsableLookupAsync(nurse, Key(Number));

        AssertSimilar(lookup, null, null, null);
        Assert.Equal(Name, (string?)lookup["patient"]!["name"]);
        Assert.Equal("readable", (string?)lookup["state"]);
        await RefusedAsync(await SendEnrollAsync(nurse, BodyOf(lookup, acknowledged: false)), HttpStatusCode.UnprocessableEntity, "similar-not-acknowledged");
        Assert.Equal(0, await EnrollmentsAsync(c));
        await CreatedIdAsync(await SendEnrollAsync(nurse, BodyOf(lookup)));
    }

    /// <summary>使われていない・死亡の記録も、取り違えの相手になるので数える（5節の数え方は、状態で絞らない）。</summary>
    [Fact]
    [Trait("Req", "EN-7")]
    [Trait("Hazard", "HZ-215")]
    public async Task EN7_similar_patients_whose_record_is_inactive_or_deceased_are_counted_too()
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, WithKana(PatientResource("pt-2", Number), "カクウ　カンジャ"),
            WithKana(PatientResource("pt-3", "P-0003", name: "別人　不使用", active: false), "カクウ　カンジャ"),
            WithKana(PatientResource("pt-4", "P-0004", name: "別人　死亡", birth: "1950-01-01", deceased: true), "カクウ　カンジャ"));

        AssertSimilar(await UsableLookupAsync(await As(c.NurseA), Key(Number)), 2, 1, 1);
    }

    // ======================= EN-12 先頭の0 =======================

    [Fact]
    [Trait("Req", "EN-12")]
    [Trait("Hazard", "HZ-001")]
    public async Task EN12_in_a_source_that_is_not_the_core_leading_zeros_belong_to_the_number_and_point_to_different_patients()
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-a", "0000101", name: "架空　零付"), PatientResource("pt-b", "101", name: "架空　零無", birth: "1960-01-01"));
        var nurse = await As(c.NurseA);

        var lookup = await UsableLookupAsync(nurse, Key("0000101"));
        Assert.Equal("架空　零付", (string?)lookup["patient"]!["name"]);
        Assert.Equal("0000101", (string?)lookup["patientKey"]!["value"]);
        var id = await CreatedIdAsync(await SendEnrollAsync(nurse, BodyOf(lookup)));

        Assert.Equal("0000101", await Db("SELECT patient_key_value FROM care.enrollment WHERE id=@i", ("i", id)));
        Assert.Empty(await SearchItemsAsync(c, "101")); // 別の患者の台帳に見えない
        await EnrollKeyAsync(c, "101"); // 別の患者として登録できる
        Assert.Equal(2, await EnrollmentsAsync(c));
    }

    // ======================= EN-21 生年月日の記録がない患者 =======================

    [Theory]
    [InlineData(null)]
    [InlineData("1975")]
    [InlineData("1975-06")]
    [Trait("Req", "EN-21")]
    [Trait("Hazard", "HZ-213")]
    public async Task EN21_patient_without_a_full_birth_date_gets_no_lookup_id_and_cannot_be_enrolled(string? birth)
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, WithBirth(WithKana(PatientResource("pt-2", Number), "カクウ　カンジャ"), birth), PatientResource("pt-3", "P-0003"));
        var nurse = await As(c.NurseA);

        var lookup = await LookupOkAsync(nurse, Key(Number));
        Assert.Equal("readable", (string?)lookup["state"]);
        Assert.Equal(Name, (string?)lookup["patient"]!["name"]);
        AssertPresentNull(lookup["patient"]!, "birthDate");
        AssertPresentNull(lookup, "lookupId");
        AssertPresentNull(lookup, "similar");
        Assert.Equal(1, await Count("SELECT count(*) FROM care.source_patient_lookup WHERE tenant_id=@t AND patient_key_value=@n AND result='readable' AND same_birth_date_count IS NULL",
            ("t", c.Tenant.Id), ("n", Number)));

        // 応答に出ない確かめの行の ID を使っても登録できない：null は 400、値を入れても 409
        var id = (Guid)(await Db("SELECT id FROM care.source_patient_lookup WHERE tenant_id=@t AND patient_key_value=@n", ("t", c.Tenant.Id), ("n", Number)))!;
        var body = BodyOf(lookup);
        body["lookupId"] = id.ToString();
        Assert.Equal(HttpStatusCode.BadRequest, (await SendEnrollAsync(nurse, body)).StatusCode);
        body["confirmedBirthDate"] = Birth;
        await RefusedAsync(await SendEnrollAsync(nurse, body), HttpStatusCode.Conflict, "patient-confirmation-mismatch");
        Assert.Equal(0, await EnrollmentsAsync(c));
    }

    /// <summary>確かめた後に、連携元の生年月日が消えた・一部だけになった場合も、登録の時点で止まる。</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("1975-06")]
    [Trait("Req", "EN-21")]
    [Trait("Req", "EN-4")]
    public async Task EN21_enrollment_is_refused_when_the_birth_date_disappeared_after_the_lookup(string? birth)
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", Number));
        var nurse = await As(c.NurseA);
        var lookup = await UsableLookupAsync(nurse, Key(Number));
        await PutSourceAsync(c, WithBirth(PatientResource("pt-2", Number), birth));

        await RefusedAsync(await SendEnrollAsync(nurse, BodyOf(lookup)), HttpStatusCode.Conflict, "patient-confirmation-mismatch");
        Assert.Equal(0, await EnrollmentsAsync(c));
    }

    // ======================= 登録してはいけない患者の状態（6.2 の8） =======================

    [Theory]
    [InlineData("inactive")]
    [InlineData("deceased")]
    [InlineData("ambiguous")]
    [InlineData("not_found")]
    [InlineData("replaced")]
    [Trait("Req", "EN-4")]
    [Trait("Hazard", "HZ-001")]
    public async Task EN4_enrollment_is_refused_and_recorded_when_the_patient_became_unusable_after_the_lookup(string change)
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", Number));
        var nurse = await As(c.NurseA);
        var lookup = await UsableLookupAsync(nurse, Key(Number));
        await PutSourceAsync(c, change switch
        {
            "inactive" => PatientResource("pt-2", Number, active: false),
            "deceased" => PatientResource("pt-2", Number, deceased: true),
            "ambiguous" => PatientResource("pt-9", Number),
            "not_found" => PatientResource("pt-2", "P-9999"),
            _ => PatientResource("pt-2", Number, name: "別人　入替"), // 同じ番号・同じ生年月日の別の人
        });

        var text = await RefusedAsync(await SendEnrollAsync(nurse, BodyOf(lookup)), HttpStatusCode.Conflict, "patient-confirmation-mismatch");

        Assert.DoesNotContain(Strings(JsonNode.Parse(text)), s => s.Contains("別人", StringComparison.Ordinal));
        Assert.Equal(0, await EnrollmentsAsync(c));
        Assert.Equal(1, await Count("""
            SELECT count(*) FROM audit.audit_entry WHERE tenant_id=@t AND action='care.patient_mismatch_rejected' AND outcome='denied'
              AND target_type='care_source_patient_lookup' AND target_id=@i
            """, ("t", c.Tenant.Id), ("i", IdOf(lookup))));
    }

    [Theory]
    [InlineData("inactive", true)]
    [InlineData("deceased", true)]
    [InlineData("ambiguous", false)]
    [Trait("Req", "EN-1")]
    public async Task EN1_lookup_of_a_patient_that_cannot_be_enrolled_gives_no_lookup_id(string state, bool shown)
    {
        var c = await SetUpCareAsync();
        if (state == "ambiguous") await PutSourceAsync(c, PatientResource("pt-2", Number), PatientResource("pt-9", Number));
        else await PutSourceAsync(c, PatientResource("pt-2", Number, active: state != "inactive", deceased: state == "deceased"));

        var lookup = await LookupOkAsync(await As(c.NurseA), Key(Number));

        Assert.Equal(state, (string?)lookup["state"]);
        Assert.Equal(shown, lookup["patient"] is not null);
        AssertPresentNull(lookup, "lookupId");
        AssertPresentNull(lookup, "similar");
    }

    // ======================= EN-22 台帳の検索の、本人の照らし =======================

    private static void AssertNoIdentity(JsonNode node, params string[] fragments)
    {
        var raw = RawText(node);
        foreach (var fragment in new[] { Birth, Name, "1982-11-30", "別人" }.Concat(fragments))
            Assert.False(raw.Contains(fragment, StringComparison.Ordinal), $"台帳の検索に {fragment} が出た：{raw}");
        Assert.DoesNotContain("birthDate", raw, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>抽出を一度も流さずに、照らしの結果が分かれる。</summary>
    [Theory]
    [InlineData("same", "readable")]
    [InlineData("corrected", "identity_mismatch")]
    [InlineData("partial-birth", "identity_mismatch")]
    [InlineData("legacy", "identity_unconfirmed")]
    [InlineData("gone", "not_found")]
    [InlineData("twice", "ambiguous")]
    [InlineData("inactive", "inactive")]
    [InlineData("deceased", "deceased")]
    [Trait("Req", "EN-22")]
    [Trait("Hazard", "HZ-213")]
    [Trait("Hazard", "HZ-313")]
    public async Task EN22_search_reports_the_current_identity_state_before_any_extraction_without_birth_dates_or_names(string change, string expected)
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", Number));
        await EnrollKeyAsync(c, Number);
        Assert.Equal("readable", (string?)(await OneItemAsync(c))["currentSourceState"]);

        switch (change)
        {
            case "corrected": await PutSourceAsync(c, PatientResource("pt-2", Number, birth: "1982-11-30")); break;
            case "partial-birth": await PutSourceAsync(c, WithBirth(PatientResource("pt-2", Number), "1975-06")); break;
            case "gone": await PutSourceAsync(c, PatientResource("pt-2", "P-9999")); break;
            case "twice": await PutSourceAsync(c, PatientResource("pt-9", Number, name: "別人　同番号")); break;
            case "inactive": await PutSourceAsync(c, PatientResource("pt-2", Number, active: false)); break;
            case "deceased": await PutSourceAsync(c, PatientResource("pt-2", Number, deceased: true)); break;
            case "legacy":
                await Db("""
                    BEGIN;
                    SET LOCAL session_replication_role = replica;
                    UPDATE care.enrollment SET identity_birth_date = NULL WHERE tenant_id=@t;
                    COMMIT;
                    """, ("t", c.Tenant.Id));
                break;
        }

        var item = await OneItemAsync(c);

        Assert.Equal(expected, (string?)item["currentSourceState"]);
        AssertPresentNull(item, "lastSourceState"); // まだ抽出していない
        if (expected != "readable") Assert.False(string.IsNullOrWhiteSpace((string?)item["currentSourceStateText"]));
        AssertNoIdentity(item);
    }

    [Fact]
    [Trait("Req", "EN-22")]
    [Trait("Hazard", "HZ-213")]
    public async Task EN22_when_the_source_cannot_be_read_the_ledger_is_still_returned_with_a_null_state()
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", Number));
        var id = await EnrollKeyAsync(c, Number);
        await AvailableAsync(c, false);

        var item = await OneItemAsync(c);

        Assert.Equal(id.ToString(), (string?)item["enrollmentId"]);
        Assert.Equal("active", (string?)item["status"]);
        AssertPresentNull(item, "currentSourceState");
        AssertNoIdentity(item);
    }

    [Fact]
    [Trait("Req", "EN-22")]
    public async Task EN22_search_without_enrollments_does_not_read_the_source()
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", Number));
        var reads = 0;
        _hooks.BeforeSourceCall = _ =>
        {
            Interlocked.Increment(ref reads);
            return Task.CompletedTask;
        };

        Assert.Empty(await SearchItemsAsync(c, Number));
        Assert.Equal(0, reads);
        await EnrollKeyAsync(c, Number);
        reads = 0;
        await OneItemAsync(c);
        Assert.Equal(1, reads); // 登録があれば、患者を1回だけ読む（数えも、予約・受診・検査も読まない）
    }

    /// <summary>終えたときのメモは、照らしが合った登録でだけ返す（別の人に付いたメモを見せない）。</summary>
    [Fact]
    [Trait("Req", "EN-22")]
    [Trait("Hazard", "HZ-313")]
    public async Task EN22_end_note_is_withheld_unless_the_identity_check_passes()
    {
        const string Note = "架空のメモ：間違えて登録した";
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", Number));
        var id = await EnrollKeyAsync(c, Number);
        Assert.Equal(HttpStatusCode.OK, (await (await As(c.NurseA)).PostAsync($"{Care}/enrollments/{id:D}/end", new JsonObject
        {
            ["patientKey"] = Key(Number), ["expectedVersion"] = 1, ["reason"] = "other", ["note"] = Note,
        })).StatusCode);

        async Task ExpectAsync(bool withheld)
        {
            var item = await OneItemAsync(c);
            Assert.Equal("ended", (string?)item["status"]);
            Assert.Equal(withheld, (bool?)item["endNoteWithheld"]);
            if (withheld) Assert.DoesNotContain("架空のメモ", RawText(item), StringComparison.Ordinal);
            else Assert.Equal(Note, (string?)item["endNote"]);
        }

        await ExpectAsync(false);
        await PutSourceAsync(c, PatientResource("pt-2", Number, active: false));
        await ExpectAsync(false); // 使われていない記録・死亡でも、本人の照らしは合っている
        await PutSourceAsync(c, PatientResource("pt-2", Number, deceased: true));
        await ExpectAsync(false);
        await PutSourceAsync(c, PatientResource("pt-2", Number, birth: "1982-11-30"));
        await ExpectAsync(true);
        await PutSourceAsync(c, PatientResource("pt-2", Number));
        await AvailableAsync(c, false);
        await ExpectAsync(true);
    }

    /// <summary>
    /// 患者は読めるが、予約・受診・検査の記録のどれかの形が崩れている登録。抽出は判定しない（受診の途切れも、検査の抜けも拾わない）ので、
    /// 患者だけの照らしが readable でも、最後の抽出の malformed を返す（6.3・11.3。臨床安全 S3・R8）。
    /// </summary>
    [Theory]
    [InlineData("appointment")]
    [InlineData("encounter")]
    [InlineData("lab")]
    [Trait("Req", "EN-22")]
    [Trait("Hazard", "HZ-213")]
    public async Task EN22_malformed_appointment_encounter_or_lab_record_is_reported_from_the_last_extraction_while_the_patient_is_readable(string record)
    {
        var c = await SetUpCareAsync();
        var today = Today();
        await PutSourceAsync(c, Issue562Resources.Patient(2));
        await EnrollKeyAsync(c, Issue562Resources.Number(2));
        await UseC2Async(c);
        await SetDaysAsync(c, Issue562Resources.DaysKey, 14); // 検査の抜けの条件も使う（使わなければ検査を読まない）
        var encounter = EncounterResource("enc-x", "pt-2", "finished", today.AddDays(-5));
        encounter["identifier"]![0]!["value"] = "ENC/2026/1"; // 参照の形に合わない
        var order = Issue562Resources.Order("ord-x", 2, today.AddDays(-20), today.AddDays(-20));
        order.Remove("authoredOn"); // いつ確定した指示か分からない
        await PutSourceAsync(c, record switch
        {
            "appointment" => AppointmentResource("ap-x", "pt-2", "noshow", today.AddDays(-5), identifier: "APPT/2026/1"),
            "encounter" => encounter,
            _ => order,
        });
        AssertPresentNull(await OneItemAsync(c, Issue562Resources.Number(2)), "lastSourceState"); // 次の抽出までは分からない（9節の残る危険）

        await ExtractOkAsync(c);

        var item = await OneItemAsync(c, Issue562Resources.Number(2));
        Assert.Equal("readable", (string?)item["currentSourceState"]);
        Assert.Equal("malformed", (string?)item["lastSourceState"]);
        Assert.Equal("連携元の患者の記録の形が正しくない", (string?)item["lastSourceStateText"]);
        Assert.Equal(D(today), (string?)item["sourceStateSince"]);
        Assert.Equal(0, await TaskCountAsync(c, Issue562Resources.Number(2)));
    }

    // ======================= 11.8 札と終える窓に要る項目 =======================

    [Fact]
    [Trait("Req", "EN-22")]
    public async Task S11_8_search_items_carry_who_enrolled_and_ended_the_primary_staff_state_and_open_tasks()
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", Number), EncounterResource("enc-2", "pt-2", "finished", Today().AddDays(-50)));
        await UseC2Async(c);
        var nurse = await As(c.NurseA);
        var id = await ConfirmAndEnrollAsync(nurse, Key(Number), c.NurseB.StaffId);
        await ExtractOkAsync(c);

        var item = await OneItemAsync(c);

        Assert.Equal(id.ToString(), (string?)item["enrollmentId"]);
        Assert.Contains("試験 看護師A", Strings(item["startedBy"]));
        Assert.Contains("試験 看護師B", Strings(item["primaryStaff"]));
        Assert.Equal("missed_visit_follow_up", (string?)Assert.Single(item["openTasks"]!.AsArray())!["kind"]);
        Assert.Equal("readable", (string?)item["currentSourceState"]);
        Assert.Equal("readable", (string?)item["lastSourceState"]);

        Assert.Equal(HttpStatusCode.OK, (await (await As(c.NurseB)).PostAsync($"{Care}/enrollments/{id:D}/end", new JsonObject
        {
            ["patientKey"] = Key(Number), ["expectedVersion"] = 1, ["reason"] = "transferred", ["note"] = null,
        })).StatusCode);
        var ended = await OneItemAsync(c);
        Assert.Contains("試験 看護師B", Strings(ended["endedBy"]));
        Assert.Equal("transferred", (string?)ended["endReason"]);
    }

    [Fact]
    [Trait("Req", "EN-19")]
    public async Task S6_3_conditions_tell_the_patient_identifier_system_and_null_when_no_source_is_configured()
    {
        var c = await SetUpCareAsync();
        var none = await SetUpCareAsync(UnconfiguredTenantCode, "架空第三クリニック", "c");

        async Task<JsonNode> ConditionsAsync(TestStaff by)
        {
            var response = await (await As(by)).GetAsync($"{Care}/conditions");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await JsonOf(response))!;
        }

        Assert.Equal(PatientSystem, (string?)(await ConditionsAsync(c.Dietitian))["patientIdentifierSystem"]);
        AssertPresentNull(await ConditionsAsync(none.NurseA), "patientIdentifierSystem");
    }
}
