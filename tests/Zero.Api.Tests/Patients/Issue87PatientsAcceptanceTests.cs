using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Patients;

/// <summary>
/// 患者の登録・検索・重複の疑い・基本情報の訂正・同一人物の疑いの印（#87、リスクA）の受入試験。
/// 実装より先に、実装者とは別に qa が書いた（設計メモ docs/specs/patients.md の5節（API）・9.2節、patients-ui.md、ADR-0022、
/// #87 本文末尾の「受入条件の範囲の整理」）。患者のモジュールはまだないので HTTP の API だけを使い、モジュールの型は参照しない
/// （ビルドは通り、実装がないので実行すると失敗する。実装の PR で Status=Pending を外す）。
/// 名前の REQ2xx_N は要求の受入条件の番号、NFR014_N・NFR027_3 は設計メモ 2節の表の番号、ISO は REQ-703・NFR-015 の1（医療機関の分離）。
///
/// 範囲の外（#87 の範囲の整理で別のチケットへ）：最終来院日（REQ-202 の1・M3）、記録が確定時の版を持つこと（REQ-208 の3・M3）、保険（REQ-208 の5・#90）、
/// 受付での印の表示（REQ-209 の5・M3）、相手のアレルギーの印（REQ-209 の4・#89）。
/// この PR にない試験（実装の PR で足す）：DB の試験（9.3節。権限の一覧・追記だけの表・uuid の並び・複合の外部キー）、単体の試験（9.1節。Damm・カナの正規化・年齢・
/// 文字の検査・公開の型に string/Guid がないこと）、閲覧の記録の理由（403 access-reason-required。設定の置き場所が設計メモにない）、
/// 監査に書けないときの 503、IPatientDirectory など公開メソッド（NFR-014 の1。型が決まってから）、REQ-701 の表の行 patient.basic.read（Req701Table の写し）。
/// 設計メモが決めていなくて推測した点：職員の作成とログインは AuthzTestBase の CreateStaffAsync と Browser.LoginAsync を使う。
/// 確かめ待ちの一覧の応答の項目名（5.7節は各行の項目だけ書き、配列の名前がない）は、本文に患者IDが現れることだけを見る。
/// 受付なし・理由を選ばせない既定の医療機関で動かす。架空のデータだけ（「架空 太郎」、カナ「カクウ タロウ」など）。乱数は使わない。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue87PatientsAcceptanceTests : PatientsTestBase
{
    // ---------- REQ-201 登録 ----------

    [Fact]
    public async Task REQ201_1_registration_gives_a_patient_number_and_twenty_concurrent_registrations_get_distinct_gapless_numbers()
    {
        var (tenant, clerk) = await SetUpAsync();
        var first = await RegisterOkAsync(clerk, Person(0));
        Assert.Matches("^[1-9][0-9]*$", first.Number);

        var responses = await Task.WhenAll(Enumerable.Range(1, 20).Select(i => RegisterAsync(clerk, Person(i))));
        var numbers = new List<long> { long.Parse(first.Number, System.Globalization.CultureInfo.InvariantCulture) };
        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            numbers.Add(long.Parse((string)(await JsonOf(response))!["patientNumber"]!, System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.Equal(21, numbers.Distinct().Count());
        // 患者番号は「連番の本体 + 検査用の数字1桁」（ADR-0022）。本体に穴がない
        Assert.Equal(21, numbers.Max() / 10 - numbers.Min() / 10 + 1);
        Assert.Equal(21, await CountRowsAsync("patients.patient", tenant));
    }

    [Fact]
    public async Task REQ201_2_patient_id_and_number_do_not_change_after_corrections()
    {
        var (_, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var opened = await OpenAsync(clerk, p.Id);
        var response = await CorrectAsync(clerk, p.Id, opened, name: "架空 次郎", nameKana: "カクウ ジロウ", reason: "登録時の誤り");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var after = await OpenAsync(clerk, p.Id);
        Assert.Equal(p.Id, (string)after["patientId"]!);
        Assert.Equal(p.Number, (string)after["patientNumber"]!);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("nameKana")]
    [InlineData("birthDate")]
    [InlineData("sex")]
    public async Task REQ201_3_each_required_field_missing_gives_400_with_that_field_as_error(string field)
    {
        var (tenant, clerk) = await SetUpAsync();
        var body = Person(1);
        body[field] = null;
        var response = await RegisterAsync(clerk, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull((await JsonOf(response))!["errors"]![field]);
        Assert.Equal(0, await CountRowsAsync("patients.patient", tenant));
    }

    [Theory]
    [InlineData("かくう たろう")]
    [InlineData("Kakuu Taro")]
    [InlineData("架空 太郎")]
    [InlineData("12345")]
    public async Task REQ201_3_kana_other_than_katakana_gives_400(string kana)
    {
        var (_, clerk) = await SetUpAsync();
        var body = Person(1);
        body["nameKana"] = kana;
        var response = await RegisterAsync(clerk, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull((await JsonOf(response))!["errors"]!["nameKana"]);
    }

    [Theory]
    [InlineData("2999-01-01")]
    [InlineData("1980-02-30")]
    [InlineData("1980-13-01")]
    public async Task REQ201_4_future_or_nonexistent_birth_date_gives_400(string birthDate)
    {
        var (tenant, clerk) = await SetUpAsync();
        var body = Person(1);
        body["birthDate"] = birthDate;
        var response = await RegisterAsync(clerk, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountRowsAsync("patients.patient", tenant));
    }

    [Fact]
    public async Task REQ201_5_alphabetic_name_can_be_registered()
    {
        var (_, clerk) = await SetUpAsync();
        var body = Person(1);
        body["name"] = "Kakuu Taro";
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(clerk, body)).StatusCode);
    }

    [Fact]
    public async Task REQ201_6_registering_staff_and_time_are_kept_and_registration_is_audited_with_the_patient()
    {
        var (tenant, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var detail = await OpenAsync(clerk, p.Id);
        Assert.Equal("架空 事務一", (string)detail["registeredBy"]!["displayName"]!);
        Assert.NotNull(detail["registeredAt"]);
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.registered", p.Id));
    }

    [Fact]
    public async Task REQ201_6_input_errors_leave_no_audit_and_no_patient_data_in_the_log()
    {
        var (tenant, clerk) = await SetUpAsync();
        var body = Person(1);
        body["birthDate"] = "2999-01-01";
        await RegisterAsync(clerk, body);
        Assert.Equal(0, await CountAuditAsync(tenant, "patient.registered", null));
        AssertLogsDoNotContain("カクウ", "架空 太郎", "000-0000-0001");
    }

    // ---------- REQ-202 重複の疑い ----------

    [Fact]
    public async Task REQ202_1_same_kana_and_birth_date_gives_409_with_candidates_and_registers_nothing()
    {
        var (tenant, clerk) = await SetUpAsync();
        var existing = await RegisterOkAsync(clerk, Person(1));
        var response = await RegisterAsync(clerk, SamePerson(1));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = (await JsonOf(response))!;
        Assert.Equal("urn:zero:problem:duplicate-candidates", (string)body["type"]!);
        var candidate = body["candidates"]!.AsArray().Single()!;
        Assert.Equal(existing.Id, (string)candidate["patientId"]!);
        Assert.Equal(existing.Number, (string)candidate["patientNumber"]!);
        foreach (var field in new[] { "name", "nameKana", "birthDate", "age", "sex" }) Assert.NotNull(candidate[field]);
        Assert.False((bool)body["visitInfoAvailable"]!); // #87 の範囲：来院の情報はまだない
        Assert.Null(candidate["lastVisitDate"]);
        Assert.Equal(1, await CountRowsAsync("patients.patient", tenant));
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.searched", null));
    }

    [Fact]
    public async Task REQ202_1_candidate_rows_do_not_contain_address_or_phone()
    {
        var (_, clerk) = await SetUpAsync();
        await RegisterOkAsync(clerk, Person(1));
        var text = await (await RegisterAsync(clerk, SamePerson(1))).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("架空県架空市", text);
        Assert.DoesNotContain("000-0000-0001", text);
    }

    [Fact]
    public async Task REQ202_2_register_as_distinct_registers_only_when_all_candidates_were_shown_and_keeps_what_was_shown()
    {
        var (tenant, clerk) = await SetUpAsync();
        var a = await RegisterOkAsync(clerk, Person(1));

        var noDecision = SamePerson(1);
        noDecision["duplicateDecision"] = Decision(); // 何も見せていない
        Assert.Equal(HttpStatusCode.Conflict, (await RegisterAsync(clerk, noDecision)).StatusCode);
        Assert.Equal(1, await CountRowsAsync("patients.patient", tenant));

        var withAll = SamePerson(1);
        withAll["duplicateDecision"] = Decision(a.Id);
        var created = await RegisterAsync(clerk, withAll);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(2, await CountRowsAsync("patients.patient", tenant));
        Assert.Equal(1, await CountRowsAsync("patients.registration_dismissed_candidate", tenant));

        var newId = (string)(await JsonOf(created))!["patientId"]!;
        var detail = await OpenAsync(clerk, newId, "versions");
        var check = detail["versions"]!.AsArray().Single(v => (int)v!["version"]! == 1)!["duplicateCheck"]!;
        Assert.Equal("registered_as_distinct", (string)check["result"]!);
        Assert.Equal(a.Number, (string)check["dismissedCandidates"]![0]!["patientNumber"]!);
    }

    [Fact]
    public async Task REQ202_2_register_as_distinct_with_only_some_of_the_candidates_gives_409()
    {
        var (tenant, clerk) = await SetUpAsync();
        var first = await RegisterOkAsync(clerk, Person(1));
        await RegisterOkAsync(clerk, SamePerson(1), Decision(first.Id));
        Assert.Equal(2, await CountRowsAsync("patients.patient", tenant));
        var body = SamePerson(1);
        body["duplicateDecision"] = Decision(first.Id); // 候補は2人いるのに1人だけ見せた
        Assert.Equal(HttpStatusCode.Conflict, (await RegisterAsync(clerk, body)).StatusCode);
        Assert.Equal(2, await CountRowsAsync("patients.patient", tenant));
    }

    [Fact]
    public async Task REQ202_3_half_width_kana_and_different_spacing_still_match_as_candidates()
    {
        var (_, clerk) = await SetUpAsync();
        await RegisterOkAsync(clerk, Person(1));
        var body = SamePerson(1);
        body["nameKana"] = "ｶｸｳ　　ﾀﾛｳ"; // 半角カナ、全角空白2つ
        var response = await RegisterAsync(clerk, body);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("urn:zero:problem:duplicate-candidates", (string)(await JsonOf(response))!["type"]!);
    }

    [Fact]
    public async Task REQ202_4_different_birth_date_or_kana_is_not_a_candidate_and_a_409_leaves_nothing_behind()
    {
        var (tenant, clerk) = await SetUpAsync();
        await RegisterOkAsync(clerk, Person(1));
        var otherBirth = SamePerson(1);
        otherBirth["birthDate"] = "1990-04-01";
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(clerk, otherBirth)).StatusCode);
        var otherKana = SamePerson(1);
        otherKana["nameKana"] = "カクウ ジロウ";
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(clerk, otherKana)).StatusCode);
        var before = await CountRowsAsync("patients.patient", tenant);
        await RegisterAsync(clerk, SamePerson(1)); // 409。この後は何も送らない（画面を閉じた）
        Assert.Equal(before, await CountRowsAsync("patients.patient", tenant));
        Assert.Equal(0, await CountRowsAsync("patients.registration_dismissed_candidate", tenant));
    }

    [Fact]
    public async Task REQ202_4_two_staff_registering_the_same_person_at_once_register_only_one_and_the_other_gets_the_candidate()
    {
        var (tenant, clerk) = await SetUpAsync();
        var clerk2 = await LoginAsync(tenant, "test-user-02", "架空 事務二", Role.Clerk);
        var responses = await Task.WhenAll(RegisterAsync(clerk, Person(1)), RegisterAsync(clerk2, SamePerson(1)));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        var conflict = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Equal("urn:zero:problem:duplicate-candidates", (string)(await JsonOf(conflict))!["type"]!);
        Assert.Equal(1, await CountRowsAsync("patients.patient", tenant));
    }

    [Fact]
    public async Task REQ202_2_same_request_id_sent_twice_at_once_gives_the_same_patient_and_never_500_or_a_duplicate_candidate()
    {
        var (tenant, clerk) = await SetUpAsync();
        var requestId = Guid.NewGuid();
        var responses = await Task.WhenAll(RegisterAsync(clerk, Person(1), requestId), RegisterAsync(clerk, Person(1), requestId));
        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"{r.StatusCode}"));
        var ids = new List<string>();
        foreach (var r in responses) ids.Add((string)(await JsonOf(r))!["patientId"]!);
        Assert.Single(ids.Distinct());
        Assert.Equal(1, await CountRowsAsync("patients.patient", tenant));
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.registered", null));
    }

    [Fact]
    public async Task REQ202_2_resending_the_same_registration_returns_200_with_the_same_patient_and_no_basic_information()
    {
        var (tenant, clerk) = await SetUpAsync();
        var requestId = Guid.NewGuid();
        var first = await RegisterAsync(clerk, Person(1), requestId);
        var again = await RegisterAsync(clerk, Person(1), requestId);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var firstText = await first.Content.ReadAsStringAsync(Ct);
        var againText = await again.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("架空 太郎", firstText);
        Assert.DoesNotContain("架空 太郎", againText);
        Assert.Equal((string)JsonNode.Parse(firstText)!["patientId"]!, (string)JsonNode.Parse(againText)!["patientId"]!);
        Assert.Equal(1, await CountRowsAsync("patients.patient", tenant));
    }

    [Fact]
    public async Task REQ202_2_same_request_id_with_different_content_gives_409_request_id_reused_and_no_new_patient()
    {
        var (tenant, clerk) = await SetUpAsync();
        var clerk2 = await LoginAsync(tenant, "test-user-02", "架空 事務二", Role.Clerk);
        var requestId = Guid.NewGuid();
        var first = await RegisterOkAsync(clerk, Person(1), requestId: requestId);
        var changed = Person(1);
        changed["birthDate"] = "1990-01-01";
        var response = await RegisterAsync(clerk, changed, requestId);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = (await JsonOf(response))!;
        Assert.Equal("urn:zero:problem:request-id-reused", (string)body["type"]!);
        Assert.Equal(first.Id, (string)body["registeredPatient"]!["patientId"]!);
        Assert.DoesNotContain("架空 太郎", body.ToJsonString());
        Assert.Equal(1, await CountRowsAsync("patients.patient", tenant));

        var byOther = await RegisterAsync(clerk2, changed, requestId); // 別の職員には、先の患者の番号も返さない
        Assert.Equal(HttpStatusCode.Conflict, byOther.StatusCode);
        Assert.Null((await JsonOf(byOther))!["registeredPatient"]);
    }

    // ---------- REQ-203 検索 ----------

    [Fact]
    public async Task REQ203_1_search_by_patient_number_finds_exactly_one_with_all_display_fields()
    {
        var (_, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        await RegisterOkAsync(clerk, Person(2));
        var results = await SearchOkAsync(clerk, new JsonObject { ["patientNumber"] = p.Number });
        var row = results["results"]!.AsArray().Single()!;
        Assert.Equal(p.Id, (string)row["patientId"]!);
        foreach (var field in new[] { "patientNumber", "name", "nameKana", "birthDate", "age", "sex", "hasSameKana", "hasActiveIdentityLink" })
            Assert.NotNull(row[field]);
        Assert.False((bool)results["truncated"]!);
    }

    [Fact]
    public async Task REQ203_1_patient_number_with_a_wrong_check_digit_gives_400()
    {
        var (_, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var wrong = p.Number[..^1] + (((p.Number[^1] - '0') + 1) % 10);
        var response = await SearchAsync(clerk, new JsonObject { ["patientNumber"] = wrong });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotNull((await JsonOf(response))!["errors"]!["patientNumber"]);
    }

    [Fact]
    public async Task REQ203_2_search_by_kana_prefix_birth_date_and_phone_combines_conditions_with_and()
    {
        var (_, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var other = Person(2);
        other["nameKana"] = "サンプル ハナコ";
        await RegisterOkAsync(clerk, other);

        var byKana = await SearchOkAsync(clerk, new JsonObject { ["nameKanaPrefix"] = "カクウ" });
        Assert.Equal(p.Id, (string)byKana["results"]!.AsArray().Single()!["patientId"]!);
        var byBirth = await SearchOkAsync(clerk, new JsonObject { ["birthDate"] = "1980-04-02" });
        Assert.Equal(p.Id, (string)byBirth["results"]!.AsArray().Single()!["patientId"]!);
        var byPhone = await SearchOkAsync(clerk, new JsonObject { ["phone"] = "00000000001" });
        Assert.Equal(p.Id, (string)byPhone["results"]!.AsArray().Single()!["patientId"]!);
        var both = await SearchOkAsync(clerk, new JsonObject { ["nameKanaPrefix"] = "カクウ", ["birthDate"] = "1999-01-01" });
        Assert.Empty(both["results"]!.AsArray());
    }

    [Fact]
    public async Task REQ203_2_kana_exact_matches_only_the_whole_reading_and_cannot_be_combined_with_prefix()
    {
        var (_, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var longer = Person(1);
        longer["nameKana"] = "カクウ タロウスケ";
        await RegisterOkAsync(clerk, longer);
        var exact = await SearchOkAsync(clerk, new JsonObject { ["nameKanaExact"] = "カクウタロウ" });
        Assert.Equal(p.Id, (string)exact["results"]!.AsArray().Single()!["patientId"]!);
        var both = await SearchAsync(clerk, new JsonObject { ["nameKanaExact"] = "カクウ", ["nameKanaPrefix"] = "カ" });
        Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);
    }

    [Fact]
    public async Task REQ203_2_no_condition_or_hiragana_kana_gives_400()
    {
        var (_, clerk) = await SetUpAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await SearchAsync(clerk, new JsonObject())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SearchAsync(clerk, new JsonObject { ["nameKanaPrefix"] = "かくう" })).StatusCode);
    }

    [Fact]
    public async Task REQ203_3_search_marks_other_patients_with_the_same_kana_without_counting_itself()
    {
        var (_, clerk) = await SetUpAsync();
        var alone = Person(1);
        alone["nameKana"] = "ヒトリ ダケ";
        await RegisterOkAsync(clerk, alone);
        var single = await SearchOkAsync(clerk, new JsonObject { ["nameKanaPrefix"] = "ヒトリ" });
        Assert.False((bool)single["results"]!.AsArray().Single()!["hasSameKana"]!);

        await RegisterOkAsync(clerk, Person(2));
        await RegisterOkAsync(clerk, Person(3));
        var pair = await SearchOkAsync(clerk, new JsonObject { ["nameKanaPrefix"] = "カクウ" });
        Assert.Equal(2, pair["results"]!.AsArray().Count);
        Assert.All(pair["results"]!.AsArray(), r => Assert.True((bool)r!["hasSameKana"]!));
    }

    [Fact]
    public async Task REQ203_3_results_are_capped_at_fifty_with_truncated_and_carry_no_address_or_phone()
    {
        var (_, clerk) = await SetUpAsync();
        for (var i = 0; i < 51; i++)
        {
            var body = Person(i);
            body["birthDate"] = new DateOnly(1950, 1, 1).AddDays(i).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            await RegisterOkAsync(clerk, body);
        }

        var text = await (await SearchAsync(clerk, new JsonObject { ["nameKanaPrefix"] = "カクウ" })).Content.ReadAsStringAsync(Ct);
        var json = JsonNode.Parse(text)!;
        Assert.Equal(50, json["results"]!.AsArray().Count);
        Assert.True((bool)json["truncated"]!);
        Assert.DoesNotContain("架空県架空市", text);
        Assert.DoesNotContain("000-0000-", text);
    }

    [Fact]
    public async Task REQ203_5_search_is_audited_as_searched_and_neither_the_log_nor_the_audit_holds_the_conditions()
    {
        var (tenant, clerk) = await SetUpAsync();
        await RegisterOkAsync(clerk, Person(1));
        var before = await CountAuditAsync(tenant, "patient.searched", null);
        await SearchOkAsync(clerk, new JsonObject { ["nameKanaPrefix"] = "カクウ", ["phone"] = "00000000001" });
        Assert.Equal(before + 1, await CountAuditAsync(tenant, "patient.searched", null));
        AssertLogsDoNotContain("カクウ", "00000000001", "架空 太郎");
        Assert.False(await AuditRowsContainAsync(tenant, "カクウ"));
        Assert.False(await AuditRowsContainAsync(tenant, "00000000001"));
    }

    [Fact]
    public async Task REQ203_5_search_and_registration_posts_need_the_anti_forgery_token()
    {
        var (_, clerk) = await SetUpAsync();
        var search = await clerk.SendAsync(HttpMethod.Post, $"{Api}/search", new JsonObject { ["nameKanaPrefix"] = "カクウ" }, withAntiforgery: false);
        Assert.True((int)search.StatusCode is 400 or 401 or 403, $"{search.StatusCode}");
        var register = await clerk.SendAsync(HttpMethod.Post, Api, Person(1), withAntiforgery: false);
        Assert.True((int)register.StatusCode is 400 or 401 or 403, $"{register.StatusCode}");
    }

    // ---------- 権限（REQ-701 の表。設計メモ 5節） ----------

    [Fact]
    public async Task REQ201_authorization_dietitian_admin_and_by_default_nurse_cannot_register()
    {
        var (tenant, _) = await SetUpAsync();
        foreach (var (id, role) in new[] { ("test-user-11", Role.Dietitian), ("test-user-12", Role.Admin), ("test-user-13", Role.Nurse) })
        {
            var browser = await LoginAsync(tenant, id, "架空 職員", role);
            Assert.Equal(HttpStatusCode.Forbidden, (await RegisterAsync(browser, Person(1))).StatusCode);
        }

        Assert.Equal(0, await CountRowsAsync("patients.patient", tenant));
    }

    [Fact]
    public async Task REQ203_authorization_physician_nurse_dietitian_and_clerk_can_search_but_admin_cannot()
    {
        var (tenant, clerk) = await SetUpAsync();
        await RegisterOkAsync(clerk, Person(1));
        var condition = new JsonObject { ["nameKanaPrefix"] = "カクウ" };
        foreach (var (id, role) in new[] { ("test-user-11", Role.Physician), ("test-user-12", Role.Nurse), ("test-user-13", Role.Dietitian) })
            Assert.Equal(HttpStatusCode.OK, (await SearchAsync(await LoginAsync(tenant, id, "架空 職員", role), condition)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SearchAsync(await LoginAsync(tenant, "test-user-14", "架空 管理", Role.Admin), condition)).StatusCode);
    }

    [Fact]
    public async Task REQ203_authorization_unauthenticated_requests_get_401()
    {
        await SetUpAsync();
        var anonymous = NewBrowser();
        await anonymous.VisitAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync($"{Api}/search", new JsonObject { ["nameKanaPrefix"] = "カクウ" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Api}/{Guid.NewGuid()}")).StatusCode);
    }

    // ---------- 詳細（患者を開く）と閲覧の記録 ----------

    [Fact]
    public async Task REQ203_opening_a_patient_returns_the_basic_information_and_exactly_one_view_audit_even_with_includes()
    {
        var (tenant, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var detail = await OpenAsync(clerk, p.Id, "versions,identityLinkHistory");
        Assert.Equal("架空 太郎", (string)detail["name"]!);
        Assert.Equal("架空県架空市1-2-3", (string)detail["address"]!);
        Assert.NotNull(detail["versions"]);
        Assert.NotNull(detail["identityLinkHistory"]);
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.viewed_without_appointment", p.Id));
    }

    [Fact]
    public async Task NFR014_1_patient_paths_with_a_malformed_or_empty_id_give_400_and_unknown_ids_give_404()
    {
        var (_, clerk) = await SetUpAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await clerk.GetAsync($"{Api}/not-a-guid")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await clerk.GetAsync($"{Api}/{Guid.Empty}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clerk.GetAsync($"{Api}/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task NFR014_2_unknown_body_fields_and_unknown_include_values_give_400()
    {
        var (_, clerk) = await SetUpAsync();
        var body = Person(1);
        body["patientId"] = Guid.NewGuid().ToString(); // サーバーが作るもの。要求では受けない
        Assert.Equal(HttpStatusCode.BadRequest, (await RegisterAsync(clerk, body)).StatusCode);
        var p = await RegisterOkAsync(clerk, Person(2));
        Assert.Equal(HttpStatusCode.BadRequest, (await clerk.GetAsync($"{Api}/{p.Id}?include=everything")).StatusCode);
    }

    // ---------- REQ-208 基本情報の訂正 ----------

    [Fact]
    public async Task REQ208_1_contact_only_correction_needs_no_reason_and_identity_correction_needs_one()
    {
        var (tenant, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var opened = await OpenAsync(clerk, p.Id);
        var contact = await CorrectAsync(clerk, p.Id, opened, address: "架空県架空市9-9-9");
        Assert.Equal(HttpStatusCode.Created, contact.StatusCode);
        Assert.Equal("contact_update", (string)(await JsonOf(contact))!["demographicsVersion"]!["changeKind"]!);

        opened = await OpenAsync(clerk, p.Id);
        var noReason = await CorrectAsync(clerk, p.Id, opened, birthDate: "1980-04-05");
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.NotNull((await JsonOf(noReason))!["errors"]!["reason"]);
        Assert.Equal(2, await CountRowsAsync("patients.demographics_version", tenant));

        var withReason = await CorrectAsync(clerk, p.Id, opened, birthDate: "1980-04-05", reason: "保険証で確認した");
        Assert.Equal(HttpStatusCode.Created, withReason.StatusCode);
        Assert.Equal("identity_correction", (string)(await JsonOf(withReason))!["demographicsVersion"]!["changeKind"]!);
    }

    [Fact]
    public async Task REQ208_2_corrections_keep_the_previous_versions_and_the_versions_list_shows_changed_fields()
    {
        var (_, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var opened = await OpenAsync(clerk, p.Id);
        await CorrectAsync(clerk, p.Id, opened, address: "架空県架空市9-9-9");
        var after = await OpenAsync(clerk, p.Id, "versions");
        var versions = after["versions"]!.AsArray();
        Assert.Equal(2, versions.Count);
        Assert.Equal(2, (int)versions[0]!["version"]!); // 新しい順
        Assert.Equal("架空県架空市1-2-3", (string)versions[1]!["address"]!);
        Assert.Contains("address", versions[0]!["changedFields"]!.AsArray().Select(f => (string)f!));
        Assert.Empty(versions[1]!["changedFields"]!.AsArray());
    }

    [Fact]
    public async Task REQ208_4_a_correction_from_a_stale_version_gives_409_without_basic_information_and_resending_the_same_content_gives_200()
    {
        var (tenant, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var opened = await OpenAsync(clerk, p.Id);
        Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(clerk, p.Id, opened, address: "架空県架空市9-9-9")).StatusCode);

        var resend = await CorrectAsync(clerk, p.Id, opened, address: "架空県架空市9-9-9");
        Assert.Equal(HttpStatusCode.OK, resend.StatusCode);
        Assert.Equal(2, await CountRowsAsync("patients.demographics_version", tenant));

        var conflict = await CorrectAsync(clerk, p.Id, opened, address: "架空県別市5-5-5");
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var text = await conflict.Content.ReadAsStringAsync(Ct);
        Assert.Equal("urn:zero:problem:version-conflict", (string)JsonNode.Parse(text)!["type"]!);
        Assert.NotNull(JsonNode.Parse(text)!["recordedBy"]!["staffId"]);
        Assert.DoesNotContain("架空県", text);
        Assert.DoesNotContain("000-0000", text);
        Assert.Equal(2, await CountRowsAsync("patients.demographics_version", tenant));
    }

    [Fact]
    public async Task REQ208_4_a_correction_that_changes_nothing_adds_no_version()
    {
        var (tenant, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var opened = await OpenAsync(clerk, p.Id);
        Assert.Equal(HttpStatusCode.OK, (await CorrectAsync(clerk, p.Id, opened)).StatusCode);
        Assert.Equal(1, await CountRowsAsync("patients.demographics_version", tenant));
    }

    [Fact]
    public async Task REQ208_2_two_staff_correcting_at_once_leave_one_new_version_and_one_409()
    {
        var (tenant, clerk) = await SetUpAsync();
        var clerk2 = await LoginAsync(tenant, "test-user-02", "架空 事務二", Role.Clerk);
        var p = await RegisterOkAsync(clerk, Person(1));
        var opened = await OpenAsync(clerk, p.Id);
        var opened2 = await OpenAsync(clerk2, p.Id);
        var responses = await Task.WhenAll(
            CorrectAsync(clerk, p.Id, opened, address: "架空県架空市7-7-7"),
            CorrectAsync(clerk2, p.Id, opened2, phone: "000-0000-7777"));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(2, await CountRowsAsync("patients.demographics_version", tenant));
    }

    [Fact]
    public async Task REQ208_5_identity_correction_waits_for_review_until_acknowledged_and_contact_only_does_not()
    {
        var (tenant, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var opened = await OpenAsync(clerk, p.Id);
        await CorrectAsync(clerk, p.Id, opened, address: "架空県架空市9-9-9");
        Assert.Equal(0, await ReviewCountAsync(clerk));

        opened = await OpenAsync(clerk, p.Id);
        var identity = await CorrectAsync(clerk, p.Id, opened, nameKana: "カクウ タロ", reason: "聞き間違い");
        var versionId = (string)(await JsonOf(identity))!["demographicsVersion"]!["versionId"]!;
        Assert.Equal(1, await ReviewCountAsync(clerk));
        var list = await clerk.GetAsync($"{Api}/correction-reviews");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Contains(p.Id, await list.Content.ReadAsStringAsync(Ct));

        var url = $"{Api}/{p.Id}/demographics-versions/{versionId}/review-acknowledgement";
        Assert.Equal(HttpStatusCode.Created, (await clerk.PostAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await clerk.PostAsync(url)).StatusCode); // 二重送信
        Assert.Equal(1, await CountRowsAsync("patients.correction_review_acknowledgement", tenant));
        Assert.Equal(0, await ReviewCountAsync(clerk));
    }

    [Fact]
    public async Task REQ208_5_review_count_does_not_add_to_the_audit_log_but_the_list_does()
    {
        var (tenant, clerk) = await SetUpAsync();
        var before = await CountAuditAsync(tenant, "patient.searched", null);
        await ReviewCountAsync(clerk);
        Assert.Equal(before, await CountAuditAsync(tenant, "patient.searched", null));
        await clerk.GetAsync($"{Api}/correction-reviews");
        Assert.Equal(before + 1, await CountAuditAsync(tenant, "patient.searched", null));
    }

    [Fact]
    public async Task REQ208_5_acknowledging_a_contact_only_version_gives_409_review_not_required()
    {
        var (_, clerk) = await SetUpAsync();
        var p = await RegisterOkAsync(clerk, Person(1));
        var opened = await OpenAsync(clerk, p.Id);
        var contact = await CorrectAsync(clerk, p.Id, opened, address: "架空県架空市9-9-9");
        var versionId = (string)(await JsonOf(contact))!["demographicsVersion"]!["versionId"]!;
        var response = await clerk.PostAsync($"{Api}/{p.Id}/demographics-versions/{versionId}/review-acknowledgement");
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("urn:zero:problem:review-not-required", (string)(await JsonOf(response))!["type"]!);
    }

    [Fact]
    public async Task REQ208_2_identity_correction_to_the_same_kana_and_birth_date_as_another_patient_reports_the_count_without_blocking()
    {
        var (_, clerk) = await SetUpAsync();
        await RegisterOkAsync(clerk, Person(1));
        var other = Person(2);
        other["nameKana"] = "カクウ ジロウ";
        var b = await RegisterOkAsync(clerk, other);
        var opened = await OpenAsync(clerk, b.Id);
        var response = await CorrectAsync(clerk, b.Id, opened, nameKana: "カクウ タロウ", birthDate: "1980-04-02", reason: "登録の誤り");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.True((int)(await JsonOf(response))!["sameKanaAndBirthDatePatientCount"]! >= 1);
    }

    [Fact]
    public async Task REQ208_audit_a_correction_is_audited_with_the_patient_who_was_changed_and_not_the_other()
    {
        var (tenant, clerk) = await SetUpAsync();
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk, Person(2));
        var opened = await OpenAsync(clerk, b.Id);
        await CorrectAsync(clerk, b.Id, opened, nameKana: "カクウ ハナ", reason: "誤り");
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.demographics_corrected", b.Id));
        Assert.Equal(0, await CountAuditAsync(tenant, "patient.demographics_corrected", a.Id));
    }

    [Fact]
    public async Task NFR027_3_a_correction_pointing_at_another_patients_version_gives_404_and_changes_neither_patient()
    {
        var (tenant, clerk) = await SetUpAsync();
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk, Person(2));
        var openedA = await OpenAsync(clerk, a.Id); // どちらも版1
        var response = await CorrectAsync(clerk, b.Id, openedA, address: "架空県架空市6-6-6");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(2, await CountRowsAsync("patients.demographics_version", tenant));
        Assert.Equal("架空県架空市1-2-3", (string)(await OpenAsync(clerk, b.Id))["address"]!);
        Assert.Equal("架空県架空市1-2-3", (string)(await OpenAsync(clerk, a.Id))["address"]!);
    }

    [Fact]
    public async Task NFR027_3_an_acknowledgement_for_another_patients_version_gives_404_and_the_review_stays()
    {
        var (tenant, clerk) = await SetUpAsync();
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk, Person(2));
        var openedA = await OpenAsync(clerk, a.Id);
        var fixA = await CorrectAsync(clerk, a.Id, openedA, nameKana: "カクウ タロ", reason: "誤り");
        var versionA = (string)(await JsonOf(fixA))!["demographicsVersion"]!["versionId"]!;
        var response = await clerk.PostAsync($"{Api}/{b.Id}/demographics-versions/{versionA}/review-acknowledgement");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(1, await ReviewCountAsync(clerk));
        Assert.Equal(0, await CountRowsAsync("patients.correction_review_acknowledgement", tenant));
    }

    [Fact]
    public async Task NFR027_3_the_404_for_a_mismatched_version_equals_the_404_for_a_nonexistent_version_byte_for_byte()
    {
        var (_, clerk) = await SetUpAsync();
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk, Person(2));
        var openedA = await OpenAsync(clerk, a.Id);
        var mismatched = await CorrectAsync(clerk, b.Id, openedA, address: "架空県架空市6-6-6");
        var missing = await CorrectAsync(clerk, b.Id, openedA, expectedVersionId: Guid.NewGuid().ToString(), address: "架空県架空市6-6-6");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(await missing.Content.ReadAsStringAsync(Ct), await mismatched.Content.ReadAsStringAsync(Ct));
    }

    // ---------- REQ-209 同一人物の疑いの印 ----------

    [Fact]
    public async Task REQ209_1_a_link_is_visible_from_both_patients_and_changes_neither_patient_nor_their_versions()
    {
        var (tenant, clerk) = await SetUpAsync();
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk, Person(2));
        var versionsBefore = await CountRowsAsync("patients.demographics_version", tenant);
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(clerk, a.Id, b.Id, "同じ保険証の番号で別の番号に受付がある")).StatusCode);
        Assert.Equal(versionsBefore, await CountRowsAsync("patients.demographics_version", tenant));
        Assert.Equal(2, await CountRowsAsync("patients.patient", tenant));

        var detailA = await OpenAsync(clerk, a.Id);
        var detailB = await OpenAsync(clerk, b.Id);
        Assert.Equal(b.Id, (string)detailA["identityLinks"]!.AsArray().Single()!["otherPatient"]!["patientId"]!);
        Assert.Equal(a.Id, (string)detailB["identityLinks"]!.AsArray().Single()!["otherPatient"]!["patientId"]!);
        var search = await SearchOkAsync(clerk, new JsonObject { ["patientNumber"] = a.Number });
        Assert.True((bool)search["results"]!.AsArray().Single()!["hasActiveIdentityLink"]!);
    }

    [Fact]
    public async Task REQ209_1_a_link_needs_a_reason_and_cannot_point_at_the_same_patient()
    {
        var (tenant, clerk) = await SetUpAsync();
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk, Person(2));
        var noReason = await LinkAsync(clerk, a.Id, b.Id, "");
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        Assert.NotNull((await JsonOf(noReason))!["errors"]!["reason"]);
        var self = await LinkAsync(clerk, a.Id, a.Id, "同じ");
        Assert.Equal(HttpStatusCode.BadRequest, self.StatusCode);
        Assert.NotNull((await JsonOf(self))!["errors"]!["otherPatientId"]);
        Assert.Equal(0, await CountRowsAsync("patients.identity_link", tenant));
    }

    [Fact]
    public async Task REQ209_1_linking_twice_gives_409_already_linked_without_the_other_patients_name_or_reason()
    {
        var (tenant, clerk) = await SetUpAsync();
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk, Person(2));
        await LinkAsync(clerk, a.Id, b.Id, "理由はひみつ");
        var again = await LinkAsync(clerk, b.Id, a.Id, "もう一度");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        var text = await again.Content.ReadAsStringAsync(Ct);
        Assert.Equal("urn:zero:problem:already-linked", (string)JsonNode.Parse(text)!["type"]!);
        Assert.DoesNotContain("理由はひみつ", text);
        Assert.DoesNotContain("架空 太郎", text);
        Assert.Equal(1, await CountRowsAsync("patients.identity_link", tenant));
    }

    [Fact]
    public async Task REQ209_2_removing_a_link_needs_a_reason_keeps_the_history_and_allows_linking_again()
    {
        var (tenant, clerk) = await SetUpAsync();
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk, Person(2));
        var link = (await JsonOf(await LinkAsync(clerk, a.Id, b.Id, "疑い")))!;
        var url = $"{Api}/{a.Id}/identity-links/{(string)link["linkId"]!}/removal";
        Assert.Equal(HttpStatusCode.BadRequest, (await clerk.PostAsync(url, new JsonObject { ["reason"] = "" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await clerk.PostAsync(url, new JsonObject { ["reason"] = "別人と確認（生年月日の聞き取り）" })).StatusCode);
        var twice = await clerk.PostAsync(url, new JsonObject { ["reason"] = "もう一度" });
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);
        var twiceText = await twice.Content.ReadAsStringAsync(Ct);
        Assert.Equal("urn:zero:problem:already-removed", (string)JsonNode.Parse(twiceText)!["type"]!);
        Assert.DoesNotContain("別人と確認", twiceText);
        Assert.Equal(1, await CountRowsAsync("patients.identity_link_removal", tenant));

        var detail = await OpenAsync(clerk, a.Id, "identityLinkHistory");
        Assert.Empty(detail["identityLinks"]!.AsArray());
        Assert.NotNull(detail["identityLinkHistory"]!.AsArray().Single()!["removal"]);
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(clerk, b.Id, a.Id, "やはり疑い")).StatusCode);
    }

    [Fact]
    public async Task REQ209_1_link_and_removal_are_audited_once_for_each_of_the_two_patients_and_not_for_a_third()
    {
        var (tenant, clerk) = await SetUpAsync();
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk, Person(2));
        var c = await RegisterOkAsync(clerk, Person(3));
        var link = (await JsonOf(await LinkAsync(clerk, a.Id, b.Id, "疑い")))!;
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.identity_link_added", a.Id));
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.identity_link_added", b.Id));
        Assert.Equal(0, await CountAuditAsync(tenant, "patient.identity_link_added", c.Id));
        await clerk.PostAsync($"{Api}/{b.Id}/identity-links/{(string)link["linkId"]!}/removal", new JsonObject { ["reason"] = "別人" });
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.identity_link_removed", a.Id));
        Assert.Equal(1, await CountAuditAsync(tenant, "patient.identity_link_removed", b.Id));
    }

    [Fact]
    public async Task NFR027_3_removing_a_link_through_a_patient_who_is_not_part_of_it_gives_404_and_keeps_the_link()
    {
        var (tenant, clerk) = await SetUpAsync();
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk, Person(2));
        var c = await RegisterOkAsync(clerk, Person(3));
        var link = (await JsonOf(await LinkAsync(clerk, a.Id, b.Id, "疑い")))!;
        var response = await clerk.PostAsync($"{Api}/{c.Id}/identity-links/{(string)link["linkId"]!}/removal", new JsonObject { ["reason"] = "別人" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await CountRowsAsync("patients.identity_link_removal", tenant));
    }

    [Fact]
    public async Task REQ209_authorization_dietitian_and_admin_cannot_link_and_the_active_links_list_is_audited_as_a_search_without_reasons()
    {
        var (tenant, clerk) = await SetUpAsync();
        var a = await RegisterOkAsync(clerk, Person(1));
        var b = await RegisterOkAsync(clerk, Person(2));
        foreach (var (id, role) in new[] { ("test-user-11", Role.Dietitian), ("test-user-12", Role.Admin) })
            Assert.Equal(HttpStatusCode.Forbidden, (await LinkAsync(await LoginAsync(tenant, id, "架空 職員", role), a.Id, b.Id, "疑い")).StatusCode);
        Assert.Equal(0, await CountRowsAsync("patients.identity_link", tenant));

        await LinkAsync(clerk, a.Id, b.Id, "疑いの理由");
        var before = await CountAuditAsync(tenant, "patient.searched", null);
        var list = await clerk.GetAsync($"{Api}/identity-links?offset=0&limit=100");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var text = await list.Content.ReadAsStringAsync(Ct);
        Assert.Equal(1, (int)JsonNode.Parse(text)!["total"]!);
        Assert.DoesNotContain("疑いの理由", text);
        Assert.Equal(before + 1, await CountAuditAsync(tenant, "patient.searched", null));
    }

    // ---------- 医療機関の分離（REQ-703、NFR-015 の1） ----------

    [Fact]
    public async Task ISO_other_tenants_patients_are_invisible_to_open_search_registration_candidates_correction_and_link()
    {
        var (tenantA, clerkA) = await SetUpAsync();
        var tenantB = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var clerkB = await LoginAsync(tenantB, "test-user-21", "架空 事務三", Role.Clerk);
        var b1 = await RegisterOkAsync(clerkB, new JsonObject
        {
            ["name"] = "架空 ビー", ["nameKana"] = "カクウビーイチロウ", ["birthDate"] = "1975-05-05", ["sex"] = "male", ["phone"] = "000-0000-5555",
        });
        await RegisterOkAsync(clerkB, Person(9));
        var a1 = await RegisterOkAsync(clerkA, Person(1));

        // 開く：存在しないIDと1バイトも違わない
        var cross = await clerkA.GetAsync($"{Api}/{b1.Id}");
        var missing = await clerkA.GetAsync($"{Api}/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, cross.StatusCode);
        Assert.Equal(await missing.Content.ReadAsStringAsync(Ct), await cross.Content.ReadAsStringAsync(Ct));

        // 検索：番号・カナ・生年月日・電話番号のどれでも、Bの患者が出ない
        foreach (var condition in new[]
        {
            new JsonObject { ["patientNumber"] = b1.Number },
            new JsonObject { ["nameKanaPrefix"] = "カクウビー" },
            new JsonObject { ["birthDate"] = "1975-05-05" },
            new JsonObject { ["phone"] = "00000005555" },
        })
        {
            var text = await (await SearchAsync(clerkA, condition)).Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain("カクウビー", text);
            Assert.DoesNotContain(b1.Id, text);
        }

        // 登録の候補：Bの患者（Person(9)）と同じカナ・生年月日でも、Aでは候補にならず登録できる
        Assert.Equal(HttpStatusCode.Created, (await RegisterAsync(clerkA, Person(9))).StatusCode);

        // 訂正：Bの患者はAから404で、Bの版は増えない
        var opened = await OpenAsync(clerkA, a1.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await CorrectAsync(clerkA, b1.Id, opened, address: "架空県越境市1-1")).StatusCode);
        Assert.Equal(2, await CountRowsAsync("patients.demographics_version", tenantB));

        // 印：相手がBの患者なら、存在しないIDと同じ400
        var crossLink = await LinkAsync(clerkA, a1.Id, b1.Id, "越境");
        var missingLink = await LinkAsync(clerkA, a1.Id, Guid.NewGuid().ToString(), "越境");
        Assert.Equal(HttpStatusCode.BadRequest, crossLink.StatusCode);
        Assert.Equal(await missingLink.Content.ReadAsStringAsync(Ct), await crossLink.Content.ReadAsStringAsync(Ct));
        Assert.Equal(0, await CountRowsAsync("patients.identity_link", tenantA));
        Assert.Equal(0, await CountRowsAsync("patients.identity_link", tenantB));
    }

    [Fact]
    public async Task ISO_patient_numbers_are_counted_per_tenant()
    {
        var (_, clerkA) = await SetUpAsync();
        var tenantB = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var clerkB = await LoginAsync(tenantB, "test-user-21", "架空 事務三", Role.Clerk);
        var a = await RegisterOkAsync(clerkA, Person(1));
        var b = await RegisterOkAsync(clerkB, Person(1));
        Assert.Equal(a.Number, b.Number); // 医療機関ごとの連番。同じ番号でも別の患者
        Assert.NotEqual(a.Id, b.Id);
    }
}

/// <summary>患者の統合の操作がない（#61 の仮の方針、#87 の受入条件）。実装がなくても今から通る守り（Pending にしない）。</summary>
public sealed class Issue87NoMergeOperationTests : AuthTestBase
{
    [Fact]
    public async Task NFR014_no_endpoint_merges_patients()
    {
        await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var routes = Services.GetServices<EndpointDataSource>()
            .SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "").ToArray();
        Assert.DoesNotContain(routes, r => r.Contains("merge", StringComparison.OrdinalIgnoreCase));
    }
}
