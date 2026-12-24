using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;
using static Zero.Api.Tests.CareSupport.EnrollmentSteps;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 台帳の登録と、登録の前の患者の確かめの API（#557、docs/specs/care-enrollment.md 6・7・8.3・10.1節）の受入試験。連携元は本体（zero）。
/// 名前の頭の EN-n は設計メモ 10.1 の受入条件の番号。ここにないもの：EN-1 の「カナから鍵を作れない患者」・EN-9 の null・EN-12・EN-21・EN-22 は
/// Issue557FixtureAcceptanceTests、EN-13 は Issue557CountSearchAcceptanceTests、EN-15 は Issue557DatabaseTests、EN-17 は Issue557EnrollmentExportTests、EN-19 は画面の試験。
/// </summary>
[Trait("Issue", "557")]
[Trait("Status", "Pending")]
public sealed class Issue557EnrollmentAcceptanceTests : Issue557ZeroTestBase
{
    private const string Kana = "カクウ　タロウ";
    private const string Birth = "1980-04-02";

    private static Task<Registered> TaroAsync(Clinic c) => RegisterPersonAsync(c.Clerk, "架空　太郎", Kana, Birth);

    private static Task<Registered> HanakoAsync(Clinic c) => RegisterPersonAsync(c.Clerk, "試験　花子", "シケン　ハナコ", "1971-11-23", "female");

    // ======================= EN-1 確かめ =======================

    [Fact]
    [Trait("Req", "EN-1")]
    public async Task EN1_lookup_returns_a_lookup_id_the_five_items_age_counts_and_expiry_and_changes_nothing_in_the_ledger()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        await RegisterPersonAsync(c.Clerk, "架空　次郎", Kana, "1990-01-15");

        var lookup = await UsableLookupAsync(c.Nurse, KeyOf(p));

        var patient = lookup["patient"]!;
        Assert.Equal("架空　太郎", (string?)patient["name"]);
        Assert.Equal(Kana, (string?)patient["kana"]);
        Assert.Equal(Birth, (string?)patient["birthDate"]);
        Assert.Equal("male", (string?)patient["gender"]);
        Assert.Equal(p.Number, (string?)patient["patientNumber"]);
        Assert.Equal(AgeOn(DateOnly.Parse(Birth, CultureInfo.InvariantCulture), ServerClockTokyoToday()), (int?)patient["age"]);
        Assert.Equal(p.Number, (string?)lookup["patientKey"]!["value"]);
        Assert.Equal(PatientNumberSystem, (string?)lookup["patientKey"]!["system"]);
        AssertSimilar(lookup, 1, 0, 0);

        // 確かめの行に数が残り、監査がその行を指す
        var id = IdOf(lookup);
        Assert.Equal("readable", await LookupColumnAsync(id, "result"));
        Assert.Equal(c.NurseStaff.StaffId.ToString(), await LookupColumnAsync(id, "looked_up_by"));
        Assert.Equal(p.Number, await LookupColumnAsync(id, "patient_key_value"));
        Assert.Equal("1", await LookupColumnAsync(id, "same_kana_count"));
        Assert.Equal("0", await LookupColumnAsync(id, "same_birth_date_count"));
        Assert.Equal("0", await LookupColumnAsync(id, "same_kana_and_birth_date_count"));
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'care.source_patient_looked_up' AND outcome = 'succeeded'
              AND target_type = 'care_source_patient_lookup' AND target_id = @i
            """, ("t", c.Tenant.Id), ("i", id)));

        // 期限は、確かめの行の時刻（DB の時計）から30分
        var expires = DateTimeOffset.Parse((string)lookup["lookupExpiresAt"]!, CultureInfo.InvariantCulture).ToUniversalTime();
        var seconds = Convert.ToDouble(await ScalarAdminAsync("SELECT extract(epoch FROM (@e::timestamptz - looked_up_at))::float8 FROM care.source_patient_lookup WHERE id = @i",
            ("e", expires), ("i", id)), CultureInfo.InvariantCulture);
        Assert.InRange(seconds, 1799, 1801);

        Assert.Equal(0, await EnrollmentsAsync(c));
    }

    [Fact]
    [Trait("Req", "EN-1")]
    public async Task EN1_lookup_of_an_unknown_patient_gives_no_lookup_id_and_no_counts()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var wrong = p.Number[..^1] + ((p.Number[^1] - '0' + 1) % 10).ToString(CultureInfo.InvariantCulture); // 検査用の数字が合わない番号

        var lookup = await LookupOkAsync(c.Nurse, SourceKey(PatientNumberSystem, wrong));

        Assert.Equal("not_found", (string?)lookup["state"]);
        AssertPresentNull(lookup, "lookupId");
        AssertPresentNull(lookup, "similar");
        Assert.Equal(1, await CountAsync("""
            SELECT count(*) FROM care.source_patient_lookup WHERE tenant_id = @t AND result = 'not_found'
              AND same_kana_count IS NULL AND same_birth_date_count IS NULL AND same_kana_and_birth_date_count IS NULL
            """, ("t", c.Tenant.Id)));
    }

    // ======================= 正しい登録 =======================

    [Fact]
    [Trait("Req", "EN-2")]
    [Trait("Req", "EN-16")]
    public async Task EN2_EN16_enrollment_with_a_valid_lookup_points_to_it_and_leaves_a_version_1_primary_staff_row_even_without_a_primary_staff()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var lookup = await UsableLookupAsync(c.Nurse, KeyOf(p));
        AssertSimilar(lookup, 0, 0, 0);

        var id = await CreatedIdAsync(await SendEnrollAsync(c.Nurse, BodyOf(lookup, acknowledged: false))); // EN-9：すべて0なら確かめの印は要らない

        Assert.Equal(p.Number, await EnrollmentColumnAsync(id, "patient_key_value"));
        Assert.Equal(IdOf(lookup).ToString(), await EnrollmentColumnAsync(id, "confirmed_lookup_id"));
        Assert.Equal(Birth, await EnrollmentColumnAsync(id, "identity_birth_date"));
        Assert.Equal(c.NurseStaff.StaffId.ToString(), await EnrollmentColumnAsync(id, "started_by"));
        Assert.Equal([$"1|-|-|{c.NurseStaff.StaffId}"], await PrimaryHistoryAsync(id));
        Assert.Equal(0, await RejectionsAsync(c));
    }

    // ======================= EN-2 確かめのない登録 =======================

    [Fact]
    [Trait("Req", "EN-2")]
    [Trait("Hazard", "HZ-214")]
    public async Task EN2_enrollment_without_or_with_a_malformed_lookup_id_is_400_and_writes_nothing()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var body = BodyOf(await UsableLookupAsync(c.Nurse, KeyOf(p)));

        foreach (var value in new JsonNode?[] { null, "", "not-a-uuid", Guid.Empty.ToString() })
        {
            var changed = body.DeepClone().AsObject();
            changed["lookupId"] = value;
            Assert.Equal(HttpStatusCode.BadRequest, (await SendEnrollAsync(c.Nurse, changed)).StatusCode);
        }

        // 見た項目のキーは、null でも省けない（省いたら 400）。生年月日は null も 400
        foreach (var key in new[] { "lookupId", "confirmedName", "confirmedKana", "confirmedBirthDate", "confirmedGender" })
        {
            var changed = body.DeepClone().AsObject();
            changed.Remove(key);
            var response = await SendEnrollAsync(c.Nurse, changed);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{key} を省いた登録が {(int)response.StatusCode}");
        }

        var noBirth = body.DeepClone().AsObject();
        noBirth["confirmedBirthDate"] = null;
        Assert.Equal(HttpStatusCode.BadRequest, (await SendEnrollAsync(c.Nurse, noBirth)).StatusCode);

        Assert.Equal(0, await EnrollmentsAsync(c));
        await CreatedIdAsync(await SendEnrollAsync(c.Nurse, body)); // 対照：元の本文なら登録できる
    }

    [Fact]
    [Trait("Req", "EN-2")]
    [Trait("Hazard", "HZ-214")]
    public async Task EN2_unknown_other_staffs_and_other_tenants_lookups_are_refused_with_the_same_answer_and_write_nothing()
    {
        var a = await ClinicAsync();
        var b = await ClinicAsync(TenantB, "架空第二クリニック", "b");
        var p = await TaroAsync(a);
        var q = await TaroAsync(b);
        Assert.Equal(p.Number, q.Number); // 別の医療機関の同じ番号の患者（鍵だけでは見分けられない）
        var mine = await UsableLookupAsync(a.Nurse, KeyOf(p));
        var physicians = await UsableLookupAsync(a.Physician, KeyOf(p));
        var otherTenants = await UsableLookupAsync(b.Nurse, KeyOf(q));

        var bodies = new List<string>();
        foreach (var lookupId in new[] { Guid.NewGuid(), IdOf(physicians), IdOf(otherTenants) })
        {
            var body = BodyOf(mine);
            body["lookupId"] = lookupId.ToString();
            bodies.Add(await RefusedAsync(await SendEnrollAsync(a.Nurse, body), HttpStatusCode.Conflict, "confirmation-required"));
        }

        Assert.All(bodies, text => Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(bodies[0], text), "あることを知らせる違いがある"));
        Assert.Equal(0, await EnrollmentsAsync(a));
        Assert.Equal(0, await EnrollmentsAsync(b));
        // 使われなかった確かめは、本人（医師）がそのまま使える
        await CreatedIdAsync(await SendEnrollAsync(a.Physician, BodyOf(physicians)));
    }

    [Fact]
    [Trait("Req", "EN-2")]
    public async Task EN2_lookup_that_did_not_read_the_patient_cannot_be_used()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var body = BodyOf(await UsableLookupAsync(c.Nurse, KeyOf(p)));
        var wrong = p.Number[..^1] + ((p.Number[^1] - '0' + 1) % 10).ToString(CultureInfo.InvariantCulture);
        await LookupOkAsync(c.Nurse, SourceKey(PatientNumberSystem, wrong));
        body["lookupId"] = (string?)await ScalarAdminAsync("SELECT id::text FROM care.source_patient_lookup WHERE tenant_id = @t AND result = 'not_found'", ("t", c.Tenant.Id));
        body["patientKey"] = SourceKey(PatientNumberSystem, wrong);

        await RefusedAsync(await SendEnrollAsync(c.Nurse, body), HttpStatusCode.Conflict, "confirmation-required");

        Assert.Equal(0, await EnrollmentsAsync(c));
    }

    // ======================= EN-3 別の患者 =======================

    [Fact]
    [Trait("Req", "EN-3")]
    [Trait("Hazard", "HZ-001")]
    [Trait("Hazard", "HZ-002")]
    public async Task EN3_lookup_of_patient_a_cannot_enroll_patient_b_and_the_refusal_is_recorded_on_the_lookup()
    {
        var c = await ClinicAsync();
        var a = await TaroAsync(c);
        var b = await HanakoAsync(c);
        var lookupA = await UsableLookupAsync(c.Nurse, KeyOf(a));
        var lookupB = await UsableLookupAsync(c.Nurse, KeyOf(b));

        // 確かめの行だけが A、ほかは全部 B の正しい値（5項目の照らしでは止まらない組）
        var body = BodyOf(lookupB);
        body["lookupId"] = lookupA["lookupId"]!.DeepClone();
        await RefusedAsync(await SendEnrollAsync(c.Nurse, body), HttpStatusCode.Conflict, "patient-mismatch");

        Assert.Equal(0, await EnrollmentsAsync(c));
        Assert.Equal(1, await RejectionsAsync(c));
        Assert.Equal(1, await RejectionsAsync(c, IdOf(lookupA)));
    }

    // ======================= EN-4 確かめの後の訂正 =======================

    [Theory]
    [InlineData("name", "架空　太良")]
    [InlineData("nameKana", "カクウ　タラ")]
    [InlineData("birthDate", "1980-04-12")]
    [InlineData("sex", "female")]
    [Trait("Req", "EN-4")]
    [Trait("Hazard", "HZ-001")]
    public async Task EN4_correction_of_any_item_after_the_lookup_refuses_the_enrollment_without_showing_the_new_value(string field, string value)
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var lookup = await UsableLookupAsync(c.Nurse, KeyOf(p));
        await CorrectFieldAsync(c.Clerk, p, field, value);

        var text = await RefusedAsync(await SendEnrollAsync(c.Nurse, BodyOf(lookup)), HttpStatusCode.Conflict, "patient-confirmation-mismatch");

        // 今の値も、前の値も、応答に載せない
        foreach (var fragment in new[] { value, "架空　太郎", "架空　太良", "カクウ", "1980-04", "\"male\"", "\"female\"" })
            Assert.False(Strings(JsonNode.Parse(text)).Any(s => s.Contains(fragment.Trim('"'), StringComparison.Ordinal)), $"応答に {fragment} がある：{text}");
        Assert.Equal(0, await EnrollmentsAsync(c));
        Assert.Equal(1, await RejectionsAsync(c, IdOf(lookup)));

        // 確かめ直せば、新しい値で登録できる
        var again = await UsableLookupAsync(c.Nurse, KeyOf(p));
        await CreatedIdAsync(await SendEnrollAsync(c.Nurse, BodyOf(again)));
    }

    /// <summary>画面が別の患者の表示の値を送ってきたとき（鍵と確かめの行は A）も、項目ごとに止まる。</summary>
    [Theory]
    [InlineData("confirmedName", "試験　花子")]
    [InlineData("confirmedKana", "シケン　ハナコ")]
    [InlineData("confirmedBirthDate", "1971-11-23")]
    [InlineData("confirmedGender", "female")]
    [InlineData("confirmedName", null)]
    [InlineData("confirmedKana", null)]
    [InlineData("confirmedGender", null)]
    [Trait("Req", "EN-4")]
    [Trait("Hazard", "HZ-002")]
    public async Task EN4_a_shown_value_that_differs_from_the_source_refuses_the_enrollment(string item, string? value)
    {
        var c = await ClinicAsync();
        var lookup = await UsableLookupAsync(c.Nurse, KeyOf(await TaroAsync(c)));
        var body = BodyOf(lookup);
        body[item] = value;

        await RefusedAsync(await SendEnrollAsync(c.Nurse, body), HttpStatusCode.Conflict, "patient-confirmation-mismatch");

        Assert.Equal(0, await EnrollmentsAsync(c));
        Assert.Equal(1, await RejectionsAsync(c, IdOf(lookup)));
    }

    // ======================= EN-5 期限 =======================

    [Fact]
    [Trait("Req", "EN-5")]
    public async Task EN5_lookup_older_than_30_minutes_is_expired_and_a_younger_one_is_accepted()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var old = await UsableLookupAsync(c.Nurse, KeyOf(p));
        await AgeLookupAsync(IdOf(old), TimeSpan.FromMinutes(31));

        await RefusedAsync(await SendEnrollAsync(c.Nurse, BodyOf(old)), HttpStatusCode.Conflict, "confirmation-expired");
        Assert.Equal(0, await EnrollmentsAsync(c));

        var young = await UsableLookupAsync(c.Nurse, KeyOf(p));
        await AgeLookupAsync(IdOf(young), TimeSpan.FromMinutes(25));
        await CreatedIdAsync(await SendEnrollAsync(c.Nurse, BodyOf(young)));
    }

    // ======================= EN-6 送り直し・同時 =======================

    [Fact]
    [Trait("Req", "EN-6")]
    public async Task EN6_the_same_request_sent_five_times_at_once_creates_one_enrollment_and_the_others_answer_200()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var body = BodyOf(await UsableLookupAsync(c.Nurse, KeyOf(p)), primaryStaff: c.NurseStaff.StaffId);

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SendEnrollAsync(c.Nurse.CopyCookies(), body)));

        var texts = new List<string>();
        foreach (var r in responses) texts.Add($"{(int)r.StatusCode} {await r.Content.ReadAsStringAsync(Ct)}");
        Assert.True(responses.Count(r => r.StatusCode == HttpStatusCode.Created) == 1 && responses.Count(r => r.StatusCode == HttpStatusCode.OK) == 4, string.Join('\n', texts));
        Assert.Single(texts.Select(t => (string?)JsonNode.Parse(t[4..])!["enrollmentId"]).Distinct());
        Assert.Equal(1, await EnrollmentsAsync(c));
        Assert.Equal(1, await CountAuditAsync(c.Tenant, "care.enrollment_created", null, "succeeded"));
        Assert.Equal(0, await RejectionsAsync(c));
    }

    [Theory]
    [InlineData(false)] // 2つ目は、一意の索引で止まる
    [InlineData(true)] // その間に患者の情報が訂正され、2つ目は5項目の照らしで止まる
    [Trait("Req", "EN-6")]
    public async Task EN6_a_resend_that_passed_the_first_check_before_the_original_finished_still_answers_200(bool correctedMeanwhile)
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var lookup = await UsableLookupAsync(c.Nurse, KeyOf(p));
        var body = BodyOf(lookup);
        var (reached, release) = Hooks.HoldNextPatientRead();

        var second = SendEnrollAsync(c.Nurse.CopyCookies(), body); // 手順3を通り、連携元の読みで止まる
        Guid id;
        try
        {
            await reached;
            id = await CreatedIdAsync(await SendEnrollAsync(c.Nurse, body));
            if (correctedMeanwhile) await CorrectFieldAsync(c.Clerk, p, "name", "架空　太良");
        }
        finally
        {
            release();
        }

        Assert.Equal(id, await CreatedIdAsync(await second, HttpStatusCode.OK));
        Assert.Equal(1, await EnrollmentsAsync(c));
        Assert.Equal(0, await RejectionsAsync(c)); // 済んでいた要求の送り直しは、拒んだと残さない
    }

    [Fact]
    [Trait("Req", "EN-6")]
    public async Task EN6_a_resend_answers_200_without_patient_information_even_after_expiry()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var lookup = await UsableLookupAsync(c.Nurse, KeyOf(p));
        var id = await CreatedIdAsync(await SendEnrollAsync(c.Nurse, BodyOf(lookup)));
        await AgeLookupAsync(IdOf(lookup), TimeSpan.FromHours(2));

        var response = await SendEnrollAsync(c.Nurse, BodyOf(lookup));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = (await JsonOf(response))!.AsObject();
        Assert.Equal(["enrollmentId", "status", "version"], json.Select(x => x.Key).Order(StringComparer.Ordinal));
        Assert.Equal(id.ToString(), (string?)json["enrollmentId"]);
        Assert.Equal("active", (string?)json["status"]);
        Assert.Equal(1, await EnrollmentsAsync(c));
    }

    [Fact]
    [Trait("Req", "EN-6")]
    [Trait("Req", "EN-23")]
    [Trait("Hazard", "HZ-001")]
    public async Task EN6_a_used_lookup_with_different_content_is_409_and_another_patient_is_also_recorded_as_refused()
    {
        var c = await ClinicAsync();
        var a = await TaroAsync(c);
        var b = await HanakoAsync(c);
        var lookup = await UsableLookupAsync(c.Nurse, KeyOf(a));
        await CreatedIdAsync(await SendEnrollAsync(c.Nurse, BodyOf(lookup)));

        await RefusedAsync(await SendEnrollAsync(c.Nurse, BodyOf(lookup, primaryStaff: c.PhysicianStaff.StaffId)), HttpStatusCode.Conflict, "confirmation-already-used");
        Assert.Equal(0, await RejectionsAsync(c)); // 主担当だけの違いは、患者の取り違えではない

        var other = BodyOf(await UsableLookupAsync(c.Nurse, KeyOf(b)));
        other["lookupId"] = lookup["lookupId"]!.DeepClone();
        await RefusedAsync(await SendEnrollAsync(c.Nurse, other), HttpStatusCode.Conflict, "confirmation-already-used");

        Assert.Equal(1, await RejectionsAsync(c, IdOf(lookup)));
        Assert.Equal(1, await EnrollmentsAsync(c));
        Assert.Equal(0, await EnrollmentsAsync(c, b.Number));
    }

    [Fact]
    [Trait("Req", "EN-6")]
    public async Task EN6_resend_compares_the_primary_staff_at_enrollment_even_after_it_was_changed()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var body = BodyOf(await UsableLookupAsync(c.Nurse, KeyOf(p)), primaryStaff: c.NurseStaff.StaffId);
        var id = await CreatedIdAsync(await SendEnrollAsync(c.Nurse, body));
        Assert.Equal(HttpStatusCode.OK, (await ChangePrimaryAsync(c, p, id, 1, c.PhysicianStaff.StaffId)).StatusCode);

        Assert.Equal(id, await CreatedIdAsync(await SendEnrollAsync(c.Nurse, body), HttpStatusCode.OK));

        Assert.Equal(c.PhysicianStaff.StaffId.ToString(), await EnrollmentColumnAsync(id, "primary_staff_id")); // 送り直しで元に戻さない
        Assert.Equal(1, await EnrollmentsAsync(c));
    }

    [Fact]
    [Trait("Req", "EN-6")]
    [Trait("Hazard", "HZ-220")]
    public async Task EN6_a_late_resend_after_the_enrollment_ended_does_not_revive_it()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var body = BodyOf(await UsableLookupAsync(c.Nurse, KeyOf(p)));
        var id = await CreatedIdAsync(await SendEnrollAsync(c.Nurse, body));
        await EndOkAsync(c, p, id);

        var response = await SendEnrollAsync(c.Nurse, body);

        Assert.Equal(id, await CreatedIdAsync(response, HttpStatusCode.OK));
        Assert.Equal("ended", (string?)(await JsonOf(response))!["status"]);
        Assert.Equal(0, await EnrollmentsAsync(c, status: "active"));
        Assert.Equal(1, await EnrollmentsAsync(c));

        // 新しく確かめれば、登録し直せる
        await ConfirmAndEnrollAsync(c.Nurse, KeyOf(p));
        Assert.Equal(1, await EnrollmentsAsync(c, status: "active"));
    }

    [Fact]
    [Trait("Req", "EN-6")]
    public async Task EN6_when_another_staff_enrolled_first_the_answer_is_already_enrolled()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var body = BodyOf(await UsableLookupAsync(c.Nurse, KeyOf(p)));
        await ConfirmAndEnrollAsync(c.Physician, KeyOf(p));

        await RefusedAsync(await SendEnrollAsync(c.Nurse, body), HttpStatusCode.Conflict, "already-enrolled");

        Assert.Equal(1, await EnrollmentsAsync(c));
        Assert.True((bool?)(await LookupOkAsync(c.Nurse, KeyOf(p)))["alreadyEnrolled"]);
    }

    // ======================= EN-7・EN-8 似た患者の数 =======================

    [Fact]
    [Trait("Req", "EN-7")]
    [Trait("Hazard", "HZ-215")]
    public async Task EN7_counts_same_kana_same_birth_date_and_both_without_the_patient_himself_and_never_shows_who_they_are()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        Registered[] others =
        [
            await RegisterPersonAsync(c.Clerk, "別人　読み一", Kana, "1990-01-15"),
            await RegisterPersonAsync(c.Clerk, "別人　読み二", "カクウタロウ", "1991-02-16"), // 空白がないだけの同じ読み
            await RegisterPersonAsync(c.Clerk, "別人　誕生日", "ベツジン　イチ", Birth),
            await RegisterPersonAsync(c.Clerk, "別人　両方", Kana, Birth),
        ];
        await RegisterPersonAsync(c.Clerk, "別人　無関係", "カクウ　タロ", "1980-04-03"); // 1文字・1日違いは数えない

        var lookup = await UsableLookupAsync(c.Nurse, KeyOf(p));

        AssertSimilar(lookup, 3, 2, 1);
        var strings = Strings(lookup).ToList();
        Assert.DoesNotContain(strings, s => s.Contains("別人", StringComparison.Ordinal));
        foreach (var other in others)
        {
            Assert.DoesNotContain(other.Id, strings);
            Assert.DoesNotContain(other.Number, strings);
        }

        Assert.Equal("3", await LookupColumnAsync(IdOf(lookup), "same_kana_count"));
        Assert.Equal("2", await LookupColumnAsync(IdOf(lookup), "same_birth_date_count"));
        Assert.Equal("1", await LookupColumnAsync(IdOf(lookup), "same_kana_and_birth_date_count"));
    }

    [Fact]
    [Trait("Req", "EN-7")]
    public async Task EN7_counts_use_only_the_current_version_of_other_patients()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var other = await RegisterPersonAsync(c.Clerk, "別人　両方", Kana, Birth);
        AssertSimilar(await UsableLookupAsync(c.Nurse, KeyOf(p)), 1, 1, 1);

        await CorrectFieldAsync(c.Clerk, other, "nameKana", "ベツジン　リョウホウ");

        AssertSimilar(await UsableLookupAsync(c.Nurse, KeyOf(p)), 0, 1, 0);
    }

    [Fact]
    [Trait("Req", "EN-8")]
    [Trait("Hazard", "HZ-215")]
    public async Task EN8_similar_patients_of_another_tenant_are_not_counted()
    {
        var a = await ClinicAsync();
        var b = await ClinicAsync(TenantB, "架空第二クリニック", "b");
        var p = await TaroAsync(a);
        var q = await TaroAsync(b);
        await RegisterPersonAsync(b.Clerk, "別人　両方", Kana, Birth);

        AssertSimilar(await UsableLookupAsync(a.Nurse, KeyOf(p)), 0, 0, 0);
        AssertSimilar(await UsableLookupAsync(b.Nurse, KeyOf(q)), 1, 1, 1); // 対照：自分の医療機関なら数える
    }

    // ======================= EN-9・EN-10 確かめの印と、数えられないとき =======================

    [Theory]
    [InlineData("読みだけ")]
    [InlineData("生年月日だけ")]
    [Trait("Req", "EN-9")]
    [Trait("Hazard", "HZ-215")]
    public async Task EN9_a_similar_patient_requires_the_acknowledgement_on_the_server(string kind)
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        await RegisterPersonAsync(c.Clerk, "別人　一", kind == "読みだけ" ? Kana : "ベツジン　イチ", kind == "読みだけ" ? "1990-01-15" : Birth);
        var lookup = await UsableLookupAsync(c.Nurse, KeyOf(p));

        await RefusedAsync(await SendEnrollAsync(c.Nurse, BodyOf(lookup, acknowledged: false)), HttpStatusCode.UnprocessableEntity, "similar-not-acknowledged");
        var without = BodyOf(lookup);
        without.Remove("similarAcknowledged");
        var missing = await SendEnrollAsync(c.Nurse, without);
        Assert.True(missing.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest, $"印のない登録が {(int)missing.StatusCode}");
        Assert.Equal(0, await EnrollmentsAsync(c));

        await CreatedIdAsync(await SendEnrollAsync(c.Nurse, BodyOf(lookup, acknowledged: true))); // 拒まれた後も、同じ確かめで登録できる
    }

    [Fact]
    [Trait("Req", "EN-9")]
    [Trait("Req", "EN-10")]
    [Trait("Hazard", "HZ-215")]
    public async Task EN10_when_only_the_birth_date_count_fails_it_is_null_not_zero_and_needs_the_acknowledgement()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        await RegisterPersonAsync(c.Clerk, "別人　誕生日", "ベツジン　イチ", Birth);
        Hooks.FailPort = r => r.ResourceType == "Patient" && r.Parameters.Any(x => x.Key == "birthdate") && r.Parameters.All(x => x.Key != "phonetic");

        var lookup = await UsableLookupAsync(c.Nurse, KeyOf(p));

        AssertSimilar(lookup, 0, null, 0);
        Assert.Equal("架空　太郎", (string?)lookup["patient"]!["name"]);
        Assert.Equal("(null)", await LookupColumnAsync(IdOf(lookup), "same_birth_date_count"));
        Assert.Equal("0", await LookupColumnAsync(IdOf(lookup), "same_kana_count"));
        await RefusedAsync(await SendEnrollAsync(c.Nurse, BodyOf(lookup, acknowledged: false)), HttpStatusCode.UnprocessableEntity, "similar-not-acknowledged");
        Assert.Equal(0, await EnrollmentsAsync(c));
        await CreatedIdAsync(await SendEnrollAsync(c.Nurse, BodyOf(lookup)));
    }

    // ======================= EN-11 0で埋めた番号 =======================

    [Fact]
    [Trait("Req", "EN-11")]
    public async Task EN11_zero_padded_numbers_are_stored_searched_and_returned_without_the_zeros_and_cannot_enroll_twice()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var padded = SourceKey(PatientNumberSystem, Padded(p));

        var lookup = await UsableLookupAsync(c.Nurse, padded);
        Assert.Equal(p.Number, (string?)lookup["patientKey"]!["value"]);
        Assert.Equal(p.Number, await LookupColumnAsync(IdOf(lookup), "patient_key_value"));

        var body = BodyOf(lookup);
        body["patientKey"] = padded.DeepClone();
        var id = await CreatedIdAsync(await SendEnrollAsync(c.Nurse, body));
        Assert.Equal(p.Number, await EnrollmentColumnAsync(id, "patient_key_value"));

        // 台帳の検索も、0で埋めた番号で同じ登録を見つける
        var search = await c.Nurse.PostAsync(SearchPath, new JsonObject { ["patientKey"] = padded.DeepClone() });
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
        Assert.Equal(id.ToString(), (string?)Assert.Single((await JsonOf(search))!["items"]!.AsArray())!["enrollmentId"]);

        // 0で埋めて登録し直しても、同じ患者が2つの鍵で台帳に載らない
        var again = BodyOf(await UsableLookupAsync(c.Nurse, padded));
        again["patientKey"] = padded.DeepClone();
        await RefusedAsync(await SendEnrollAsync(c.Nurse, again), HttpStatusCode.Conflict, "already-enrolled");
        Assert.Equal(1, await EnrollmentsAsync(c));
    }

    [Theory]
    [InlineData("ABC")]
    [InlineData("12-3")]
    [InlineData("１２３")]
    [InlineData("0000000")]
    [InlineData("0")]
    [InlineData("1234567890123456789")] // 19桁
    [Trait("Req", "EN-11")]
    public async Task EN11_a_number_that_is_not_the_core_form_is_400_at_the_three_entrances_and_not_a_source_failure(string value)
    {
        var c = await ClinicAsync();
        var body = BodyOf(await UsableLookupAsync(c.Nurse, KeyOf(await TaroAsync(c))));
        body["patientKey"] = SourceKey(PatientNumberSystem, value);

        foreach (var (path, content) in new[]
        {
            (LookupPath, new JsonObject { ["patientKey"] = SourceKey(PatientNumberSystem, value) }),
            (SearchPath, new JsonObject { ["patientKey"] = SourceKey(PatientNumberSystem, value) }),
            (EnrollPath, body),
        })
        {
            var response = await c.Nurse.PostAsync(path, content);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{path} が {(int)response.StatusCode}");
            Assert.DoesNotContain(Strings(await JsonOf(response)), s => s.Length > 1 && value.Length > 1 && s.Contains(value, StringComparison.Ordinal));
        }

        Assert.Equal(0, await EnrollmentsAsync(c));
    }

    // ======================= EN-14 職種 =======================

    [Theory]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Admin)]
    [Trait("Req", "EN-14")]
    public async Task EN14_roles_without_enrollment_manage_can_neither_look_up_nor_enroll_and_the_refusal_is_recorded(Role role)
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var body = BodyOf(await UsableLookupAsync(c.Nurse, KeyOf(p)));
        var (other, _) = await LoginStaffAsync(c.Tenant, "test-a-other", "試験 ほかの職種", role);
        var lookups = await CountAsync("SELECT count(*) FROM care.source_patient_lookup WHERE tenant_id = @t", ("t", c.Tenant.Id));
        var denials = await CountDenialRowsAsync(c.Tenant);

        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsync(LookupPath, new JsonObject { ["patientKey"] = KeyOf(p) })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendEnrollAsync(other, body)).StatusCode);

        Assert.Equal(lookups, await CountAsync("SELECT count(*) FROM care.source_patient_lookup WHERE tenant_id = @t", ("t", c.Tenant.Id)));
        Assert.Equal(denials + 2, await CountDenialRowsAsync(c.Tenant));
        Assert.Equal(0, await EnrollmentsAsync(c));
    }

    [Fact]
    [Trait("Req", "EN-14")]
    public async Task EN14_without_a_session_or_an_antiforgery_token_nothing_is_looked_up_or_enrolled()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var body = BodyOf(await UsableLookupAsync(c.Nurse, KeyOf(p)));
        var lookups = await CountAsync("SELECT count(*) FROM care.source_patient_lookup WHERE tenant_id = @t", ("t", c.Tenant.Id));
        var visitor = NewBrowser();
        await visitor.VisitAsync();

        foreach (var (path, content) in new[] { (LookupPath, new JsonObject { ["patientKey"] = KeyOf(p) }), (EnrollPath, body) })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsync(path, content)).StatusCode);
            var forged = await c.Nurse.SendAsync(HttpMethod.Post, path, content, withAntiforgery: false);
            Assert.True(forged.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden, $"対策の印のない {path} が {(int)forged.StatusCode}");
        }

        Assert.Equal(lookups, await CountAsync("SELECT count(*) FROM care.source_patient_lookup WHERE tenant_id = @t", ("t", c.Tenant.Id)));
        Assert.Equal(0, await EnrollmentsAsync(c));
    }

    // ======================= EN-16 主担当の変更の履歴（API の分。応答と画面は順2） =======================

    private static async Task<HttpResponseMessage> ChangePrimaryAsync(Clinic c, Registered p, Guid enrollment, int version, Guid? to, Browser? by = null) =>
        await (by ?? c.Nurse).PostAsync($"/api/care/enrollments/{enrollment:D}/primary-staff", new JsonObject
        {
            ["patientKey"] = KeyOf(p), ["expectedVersion"] = version, ["staffId"] = to?.ToString(),
        });

    [Fact]
    [Trait("Req", "EN-16")]
    public async Task EN16_setting_changing_and_clearing_the_primary_staff_each_leave_who_before_after_and_by_whom()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var (n, d) = (c.NurseStaff.StaffId, c.PhysicianStaff.StaffId);
        var id = await ConfirmAndEnrollAsync(c.Nurse, KeyOf(p));

        Assert.Equal(HttpStatusCode.OK, (await ChangePrimaryAsync(c, p, id, 1, n)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ChangePrimaryAsync(c, p, id, 2, d, c.Physician)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ChangePrimaryAsync(c, p, id, 3, null)).StatusCode);
        string[] expected = [$"1|-|-|{n}", $"2|-|{n}|{n}", $"3|{n}|{d}|{d}", $"4|{d}|-|{n}"];
        Assert.Equal(expected, await PrimaryHistoryAsync(id));

        // 同じ職員への変更は、版も行も増やさずに 200
        var same = await ChangePrimaryAsync(c, p, id, 4, null);
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.Equal(4, (int?)(await JsonOf(same))!["version"]);
        Assert.Equal("4", await EnrollmentColumnAsync(id, "version"));
        Assert.Equal(expected, await PrimaryHistoryAsync(id));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM care.enrollment_primary_staff_change WHERE tenant_id = @t AND changed_at IS NULL", ("t", c.Tenant.Id)));
    }

    [Fact]
    [Trait("Req", "EN-16")]
    public async Task EN16_two_changes_from_the_same_version_let_only_one_through_and_the_history_matches_the_current_value()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var id = await ConfirmAndEnrollAsync(c.Nurse, KeyOf(p));

        var responses = await Task.WhenAll(
            ChangePrimaryAsync(c, p, id, 1, c.NurseStaff.StaffId, c.Nurse.CopyCookies()),
            ChangePrimaryAsync(c, p, id, 1, c.PhysicianStaff.StaffId, c.Physician.CopyCookies()));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        await RefusedAsync(Assert.Single(responses, r => r.StatusCode != HttpStatusCode.OK), HttpStatusCode.Conflict, "version-conflict");
        var history = await PrimaryHistoryAsync(id);
        Assert.Equal(2, history.Count);
        Assert.Equal(await EnrollmentColumnAsync(id, "primary_staff_id"), history[1].Split('|')[2]);
    }

    // ======================= EN-18 漏れ =======================

    [Fact]
    [Trait("Req", "EN-18")]
    public async Task EN18_logs_audit_and_refusals_never_contain_the_number_name_kana_or_birth_date()
    {
        var c = await ClinicAsync();
        var p = await RegisterWithLongNumberAsync(new Setup(c.Tenant, c.Clerk, c.Physician, c.PhysicianStaff, Guid.Empty, Guid.Empty, Guid.Empty),
            PersonOf("架空　漏洩子", "カクウ　ロウエイコ", "1957-08-29", "female"));
        await RegisterPersonAsync(c.Clerk, "別人　両方", "カクウ　ロウエイコ", "1957-08-29", "female");
        var logsBefore = Logs.Lines.Count;
        var refused = new List<string>();

        var lookup = await UsableLookupAsync(c.Nurse, KeyOf(p));
        refused.Add(await RefusedAsync(await SendEnrollAsync(c.Nurse, BodyOf(lookup, acknowledged: false)), HttpStatusCode.UnprocessableEntity, "similar-not-acknowledged"));
        var wrongName = BodyOf(lookup);
        wrongName["confirmedName"] = "架空　漏洩太";
        refused.Add(await RefusedAsync(await SendEnrollAsync(c.Nurse, wrongName), HttpStatusCode.Conflict, "patient-confirmation-mismatch"));
        var stale = BodyOf(lookup);
        stale["lookupId"] = Guid.NewGuid().ToString();
        refused.Add(await RefusedAsync(await SendEnrollAsync(c.Nurse, stale), HttpStatusCode.Conflict, "confirmation-required"));
        await CreatedIdAsync(await SendEnrollAsync(c.Nurse, BodyOf(lookup)));
        Assert.Equal(HttpStatusCode.OK, (await c.Nurse.PostAsync(SearchPath, new JsonObject { ["patientKey"] = KeyOf(p) })).StatusCode);
        refused.Add(await RefusedAsync(await SendEnrollAsync(c.Nurse, BodyOf(await UsableLookupAsync(c.Nurse, KeyOf(p)))), HttpStatusCode.Conflict, "already-enrolled"));
        Hooks.FailPort = _ => true;
        refused.Add(await RefusedAsync(await c.Nurse.PostAsync(LookupPath, new JsonObject { ["patientKey"] = KeyOf(p) }), HttpStatusCode.ServiceUnavailable, "care-source-unavailable"));

        Assert.True(Logs.Lines.Count >= logsBefore);
        AssertLogsDoNotContainStandalone(p.Number);
        AssertLogsDoNotContain("漏洩", "ロウエイコ", "1957-08-29");
        Assert.False(await AuditRowsContainStandaloneAsync(c.Tenant, p.Number));
        foreach (var fragment in new[] { "漏洩", "ロウエイコ", "1957-08-29" })
        {
            Assert.False(await AuditRowsContainAsync(c.Tenant, fragment), $"監査に {fragment}");
            Assert.All(refused, text => Assert.DoesNotContain(Strings(JsonNode.Parse(text)), s => s.Contains(fragment, StringComparison.Ordinal)));
        }

        Assert.All(refused, text => Assert.DoesNotContain(p.Number, text, StringComparison.Ordinal));
    }

    // ======================= EN-20 台帳の検索の監査 =======================

    [Fact]
    [Trait("Req", "EN-20")]
    public async Task EN20_ledger_search_audits_each_returned_enrollment_and_an_empty_result_once_without_a_target()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var none = await HanakoAsync(c);
        var first = await ConfirmAndEnrollAsync(c.Nurse, KeyOf(p));
        Assert.Equal(HttpStatusCode.OK, (await EndAsync(c, p, first, "other", "秘匿理由の終えるメモ")).StatusCode);
        var second = await ConfirmAndEnrollAsync(c.Nurse, KeyOf(p));

        var found = await c.Clerk.PostAsync(SearchPath, new JsonObject { ["patientKey"] = KeyOf(p) });
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        Assert.Equal(2, (await JsonOf(found))!["items"]!.AsArray().Count);

        Assert.Equal(2, await CountAuditAsync(c.Tenant, "care.enrollments_searched", null, "succeeded"));
        // 監査 → 台帳 → 患者の鍵
        Assert.Equal(2, await CountAsync("""
            SELECT count(DISTINCT e.id) FROM audit.audit_entry a JOIN care.enrollment e ON e.tenant_id = a.tenant_id AND e.id = a.target_id
            WHERE a.tenant_id = @t AND a.action = 'care.enrollments_searched' AND a.target_type = 'care_enrollment' AND e.id IN (@a, @b) AND e.patient_key_value = @n
            """, ("t", c.Tenant.Id), ("a", first), ("b", second), ("n", p.Number)));
        Assert.False(await AuditRowsContainAsync(c.Tenant, "秘匿理由"));
        Assert.False(await AuditRowsContainAsync(c.Tenant, Birth));

        Assert.Equal(HttpStatusCode.OK, (await c.Clerk.PostAsync(SearchPath, new JsonObject { ["patientKey"] = KeyOf(none) })).StatusCode);
        Assert.Equal(3, await CountAuditAsync(c.Tenant, "care.enrollments_searched", null, "succeeded"));
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'care.enrollments_searched' AND target_id IS NULL", ("t", c.Tenant.Id)));
    }

    // ======================= EN-23 接続を切っても残る記録 =======================

    [Theory]
    [InlineData("used-lookup-other-patient")] // 手順3
    [InlineData("other-patient")] // 手順4
    [InlineData("corrected")] // 手順8
    [Trait("Req", "EN-23")]
    [Trait("Hazard", "HZ-001")]
    public async Task EN23_the_refusal_is_recorded_even_when_the_connection_is_cut_while_refusing(string step)
    {
        var c = await ClinicAsync();
        var a = await TaroAsync(c);
        var b = await HanakoAsync(c);
        var lookup = await UsableLookupAsync(c.Nurse, KeyOf(a));
        var body = BodyOf(lookup);
        if (step == "used-lookup-other-patient") await CreatedIdAsync(await SendEnrollAsync(c.Nurse, body));
        if (step == "corrected")
        {
            await CorrectFieldAsync(c.Clerk, a, "name", "架空　太良");
        }
        else
        {
            body = BodyOf(await UsableLookupAsync(c.Nurse, KeyOf(b)));
            body["lookupId"] = lookup["lookupId"]!.DeepClone();
        }

        var enrolled = await EnrollmentsAsync(c);
        Hooks.AbortWhenRejecting = true;
        try
        {
            using var response = await SendEnrollAsync(c.Nurse, body);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            // 切った要求への応答が返らなくてもよい。確かめたいのは記録が残ったことだけ
        }

        Assert.Equal(1, Hooks.Aborted);
        Assert.Equal(1, await RejectionsAsync(c, IdOf(lookup)));
        Assert.Equal(enrolled, await EnrollmentsAsync(c));
    }

    // ======================= 連携元が読めない（9節） =======================

    [Fact]
    [Trait("Req", "EN-10")]
    public async Task S9_when_the_source_cannot_be_read_at_enrollment_nothing_is_written_and_the_same_lookup_works_later()
    {
        var c = await ClinicAsync();
        var p = await TaroAsync(c);
        var body = BodyOf(await UsableLookupAsync(c.Nurse, KeyOf(p)));
        Hooks.FailPort = _ => true;

        await RefusedAsync(await SendEnrollAsync(c.Nurse, body), HttpStatusCode.ServiceUnavailable, "care-source-unavailable");
        Assert.Equal(0, await EnrollmentsAsync(c));

        Hooks.FailPort = null;
        await CreatedIdAsync(await SendEnrollAsync(c.Nurse, body));
    }

    // ======================= 操作の順番を変えても成り立つか（design-and-verification.md 3.5） =======================

    /// <summary>
    /// 確かめ・登録（正しい組と、別の患者・別の職員・別の医療機関の確かめを混ぜた組）・基本情報の訂正・終える・送り直しを、種を固定した乱数で並べる。
    /// 毎手の後に：有効な登録は患者ごとに1つまで、どの登録も同じ鍵・同じ職員・同じ医療機関の確かめを指す、別の医療機関の台帳が変わらない、5xx を返さない。
    /// 失敗の文には、種と操作の列（操作の種類と患者の番号 0〜2）だけを出す。
    /// </summary>
    [Theory]
    [InlineData(557_001)]
    [InlineData(557_002)]
    [InlineData(557_003)]
    [Trait("Req", "EN-3")]
    [Trait("Req", "EN-6")]
    [Trait("Hazard", "HZ-001")]
    public async Task ORDER_any_order_of_lookup_enroll_correct_end_and_resend_keeps_every_enrollment_tied_to_its_own_lookup(int seed)
    {
        var random = new Random(seed);
        var a = await ClinicAsync();
        var b = await ClinicAsync(TenantB, "架空第二クリニック", "b");
        var patients = new[] { await TaroAsync(a), await HanakoAsync(a), await RegisterPersonAsync(a.Clerk, "架空　三郎", Kana, "1988-08-08") };
        var foreign = await TaroAsync(b);
        await ConfirmAndEnrollAsync(b.Nurse, KeyOf(foreign));
        var foreignLookup = await UsableLookupAsync(b.Nurse, KeyOf(foreign));
        const string Ledger = "SELECT coalesce(string_agg(to_jsonb(e)::text, ' ' ORDER BY e.id), '') FROM care.enrollment e WHERE tenant_id = @t";
        var foreignBefore = await ScalarAdminAsync(Ledger, ("t", b.Tenant.Id));

        var lookups = new List<(int Patient, bool ByNurse, JsonNode Lookup)>();
        var sent = new List<(bool ByNurse, JsonObject Body)>();
        var steps = new List<string>();
        var (created, refused) = (0, 0);
        string Because() => $"種 {seed}、操作の列：{string.Join(' ', steps)}";

        for (var step = 0; step < 45; step++)
        {
            var i = random.Next(3);
            var byNurse = random.Next(2) == 0;
            var actor = byNurse ? a.Nurse : a.Physician;
            HttpResponseMessage? response = null;
            var mustRefuse = false;
            switch (random.Next(8))
            {
                case 0 or 1:
                    steps.Add($"lookup{i}{(byNurse ? 'n' : 'p')}");
                    lookups.Add((i, byNurse, await UsableLookupAsync(actor, KeyOf(patients[i]))));
                    break;
                case 2 or 3 when lookups.Count > 0:
                    var own = lookups[random.Next(lookups.Count)];
                    steps.Add($"enroll{own.Patient}");
                    var body = BodyOf(own.Lookup);
                    sent.Add((own.ByNurse, body));
                    response = await SendEnrollAsync(own.ByNurse ? a.Nurse : a.Physician, body);
                    break;
                case 4 when lookups.Count > 0:
                    // 別の患者・別の職員・別の医療機関の確かめを混ぜる
                    var source = lookups[random.Next(lookups.Count)];
                    var mixed = BodyOf(source.Lookup);
                    var kind = random.Next(3);
                    steps.Add($"mixed{kind}");
                    var sender = source.ByNurse ? a.Nurse : a.Physician;
                    if (kind == 0)
                    {
                        var other = patients[(source.Patient + 1) % 3];
                        mixed["patientKey"] = KeyOf(other);
                    }
                    else if (kind == 1)
                    {
                        sender = source.ByNurse ? a.Physician : a.Nurse;
                    }
                    else
                    {
                        mixed["lookupId"] = foreignLookup["lookupId"]!.DeepClone();
                    }

                    response = await SendEnrollAsync(sender, mixed);
                    mustRefuse = true;
                    break;
                case 5:
                    steps.Add($"correct{i}");
                    await CorrectFieldAsync(a.Clerk, patients[i], "name", $"架空　訂正{step}");
                    break;
                case 6:
                    var active = await ScalarAdminAsync("SELECT id FROM care.enrollment WHERE tenant_id = @t AND patient_key_value = @n AND status = 'active'",
                        ("t", a.Tenant.Id), ("n", patients[i].Number));
                    if (active is Guid enrollment)
                    {
                        steps.Add($"end{i}");
                        response = await EndAsync(a, patients[i], enrollment);
                    }

                    break;
                case 7 when sent.Count > 0:
                    steps.Add("resend");
                    var (nurse, again) = sent[random.Next(sent.Count)];
                    var before = await EnrollmentsAsync(a);
                    var known = await CountAsync("SELECT count(*) FROM care.enrollment WHERE confirmed_lookup_id = @i", ("i", Guid.Parse((string)again["lookupId"]!)));
                    response = await SendEnrollAsync(nurse ? a.Nurse : a.Physician, again);
                    if (known == 1)
                    {
                        Assert.True(response.StatusCode == HttpStatusCode.OK, $"登録済みの送り直しが {(int)response.StatusCode}。{Because()}");
                        Assert.True(before == await EnrollmentsAsync(a), $"送り直しで登録が増えた。{Because()}");
                    }

                    break;
            }

            if (response is not null)
            {
                Assert.True((int)response.StatusCode < 500, $"{(int)response.StatusCode}。{Because()}");
                if (mustRefuse) Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"混ぜた確かめの登録が {(int)response.StatusCode}。{Because()}");
                created += response.StatusCode == HttpStatusCode.Created ? 1 : 0;
                refused += response.StatusCode == HttpStatusCode.Conflict ? 1 : 0;
            }

            Assert.True(await CountAsync("""
                SELECT count(*) FROM (SELECT 1 FROM care.enrollment WHERE status = 'active' GROUP BY tenant_id, patient_key_system, patient_key_value, program HAVING count(*) > 1) x
                """) == 0, $"有効な登録が2つある。{Because()}");
            Assert.True(await CountAsync("""
                SELECT count(*) FROM care.enrollment e LEFT JOIN care.source_patient_lookup l ON l.id = e.confirmed_lookup_id AND l.tenant_id = e.tenant_id
                  AND l.patient_key_system = e.patient_key_system AND l.patient_key_value = e.patient_key_value AND l.looked_up_by = e.started_by AND l.result = 'readable'
                WHERE l.id IS NULL
                """) == 0, $"自分の確かめを指さない登録がある。{Because()}");
            Assert.True(Equals(foreignBefore, await ScalarAdminAsync(Ledger, ("t", b.Tenant.Id))), $"別の医療機関の台帳が変わった。{Because()}");
        }

        Assert.True(created > 0 && refused > 0, $"登録か拒みが一度もない（空振り）。{Because()}");
    }
}
