using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 状態の表示名の設定と読む口（REQ-105 の4。HZ-164）、一覧の版と自動の読み直しの口（REQ-105 の5。HZ-165）、状態の履歴（7.3）の受入試験（#545、リスクA）。
/// 実装より先に、実装者とは別に qa が書いた。設計メモ docs/specs/reception-list-remaining.md の 6.3・7.1・7.3〜7.5・8節、12.1 の RL-15・RL-16・RL-18・RL-29。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue545LabelsRefreshHistoryTests : Issue545Base
{
    private static JsonObject Labels(params (string Code, string Name)[] pairs)
    {
        var o = new JsonObject();
        foreach (var (code, name) in pairs) o[code] = name;
        return o;
    }

    private static void AssertSevenLabels(JsonNode? labels, IReadOnlyDictionary<string, string> expected, string where)
    {
        Assert.NotNull(labels);
        var actual = labels!.AsObject().ToDictionary(kv => kv.Key, kv => (string?)kv.Value);
        Assert.True(actual.Count == 7, $"{where}：statusLabels が7つでない：{string.Join(",", actual.Keys)}");
        foreach (var (code, name) in expected) Assert.True(actual.TryGetValue(code, out var got) && got == name, $"{where}：{code} の名前が {got}（期待 {name}）");
    }

    private static Dictionary<string, string> With(params (string Code, string Name)[] overrides)
    {
        var d = new Dictionary<string, string>(DefaultLabels);
        foreach (var (code, name) in overrides) d[code] = name;
        return d;
    }

    // ======================= RL-15：表示名の設定 =======================

    [Fact]
    [Trait("Req", "REQ-105-4")]
    [Trait("Hazard", "HZ-164")]
    public async Task RL15_an_override_shows_in_the_list_history_and_labels_endpoint_while_the_status_codes_stay_the_same()
    {
        var s = await SetUpReceptionAsync();
        var nurse = await NurseOfAsync(s);
        var (e, p) = await AcceptedAsync(s, 1);
        await PreExamineAsync(nurse, e, p);

        await SetLabelsAsync(s, Labels(("pre_examined", "測定済み")));

        var expected = With(("pre_examined", "測定済み"));
        var list = await ListAsync(s.Clerk);
        AssertSevenLabels(list["statusLabels"], expected, "一覧");
        Assert.Equal("stored", (string?)list["statusLabelsSource"]);
        Assert.Equal("pre_examined", (string?)RowOf(list, e)!["status"]); // 符号は変わらない
        var history = await OkJsonAsync(await HistoryAsync(s.Clerk, e), "履歴");
        AssertSevenLabels(history["statusLabels"], expected, "履歴");
        Assert.Contains(HistoryRowsOf(history), r => (string?)r!["toStatus"] == "pre_examined"); // 履歴の符号も変わらない
        var labels = await OkJsonAsync(await s.Clerk.GetAsync(StatusLabelsPath), "表示名の口");
        AssertSevenLabels(labels["statusLabels"], expected, "表示名の口");
        Assert.Equal("pre_examined", await StatusAsync(e));
    }

    [Fact]
    [Trait("Req", "REQ-105-4")]
    [Trait("Hazard", "HZ-164")]
    public async Task RL15_seven_ten_character_names_are_accepted_and_using_default_returns_to_the_default_names()
    {
        var s = await SetUpReceptionAsync();
        string[] ordinals = ["一", "二", "三", "四", "五", "六", "七"];
        var codes = DefaultLabels.Keys.ToArray();
        var value = new JsonObject();
        for (var i = 0; i < 7; i++) value[codes[i]] = $"架空状態第{ordinals[i]}号の名前"; // ちょうど10文字（V-RL-03 の押し出しのデータ）
        Assert.All(value, kv => Assert.Equal(10, ((string)kv.Value!).Length));

        await SetLabelsAsync(s, value);
        Assert.Equal("架空状態第七号の名前", (string?)(await ListAsync(s.Clerk))["statusLabels"]!["cancelled"]);

        await SetLabelsAsync(s, null); // 既定に戻す
        var list = await ListAsync(s.Clerk);
        AssertSevenLabels(list["statusLabels"], DefaultLabels, "既定に戻した後");
    }

    [Fact]
    [Trait("Req", "REQ-105-4")]
    public async Task RL15_names_are_trimmed_and_normalized_to_nfc_before_saving()
    {
        var s = await SetUpReceptionAsync();

        await SetLabelsAsync(s, Labels(("pre_examined", "　測定が済 "))); // 前後の空白と、濁点を合成していない「か」

        Assert.Equal("測定が済", (string?)(await ListAsync(s.Clerk))["statusLabels"]!["pre_examined"]);
    }

    public static TheoryData<string> BadLabelValues() =>
    [
        "unknown_code", "empty", "spaces", "eleven", "newline", "control", "format_char", "duplicate_effective", "other_default_name",
        "contains_other_default", "contained_in_other_default", "contains_other_effective", "group_yoshin_machi", "group_shinsatsu_machi",
        "number_value", "nested_value", "not_an_object",
    ];

    [Theory]
    [Trait("Req", "REQ-105-4")]
    [Trait("Hazard", "HZ-164")]
    [MemberData(nameof(BadLabelValues))]
    public async Task RL15_names_against_the_rules_are_400_and_the_value_does_not_change(string bad)
    {
        var s = await SetUpReceptionAsync();
        await SetLabelsAsync(s, Labels(("pre_examined", "測定済み")));
        var revision = await LabelsRevisionAsync(s.Tenant);
        JsonNode value = bad switch
        {
            "unknown_code" => Labels(("waiting", "待合")),
            "empty" => Labels(("accepted", "")),
            "spaces" => Labels(("accepted", "　 ")),
            "eleven" => Labels(("accepted", "架空架空架空架空架空架")),
            "newline" => Labels(("accepted", "受付\n済")),
            "control" => Labels(("accepted", "受付\u0007済")),
            "format_char" => Labels(("accepted", "受付​済")), // ゼロ幅の空白（Unicode の Cf）
            "duplicate_effective" => Labels(("accepted", "来院"), ("in_examination", "来院")),
            "other_default_name" => Labels(("accepted", "診察中")),
            "contains_other_default" => Labels(("accepted", "診察中の前")),
            "contained_in_other_default" => Labels(("settled", "会計")), // 「会計待ち」に含まれる
            "contains_other_effective" => Labels(("pre_examined", "測定済み"), ("accepted", "測定済み前")),
            "group_yoshin_machi" => Labels(("accepted", "予診待ち")),
            "group_shinsatsu_machi" => Labels(("pre_examined", "診察待ち")),
            "number_value" => new JsonObject { ["accepted"] = 1 },
            "nested_value" => new JsonObject { ["accepted"] = new JsonObject { ["name"] = "受付" } },
            _ => JsonValue.Create("受付済み")!,
        };

        var response = await PutLabelsAsync(s, value);

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{bad} が {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(revision, await LabelsRevisionAsync(s.Tenant));
        AssertSevenLabels((await ListAsync(s.Clerk))["statusLabels"], With(("pre_examined", "測定済み")), "拒んだ後");
    }

    [Theory]
    [Trait("Req", "REQ-105-4")]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    public async Task RL15_only_an_administrator_can_change_the_names(Role role)
    {
        var s = await SetUpReceptionAsync();
        var (browser, _) = await LoginStaffAsync(s.Tenant, "test-user-52", "架空 職員五", role);

        var response = await PutLabelsAsync(s, Labels(("pre_examined", "測定済み")), browser);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0L, await LabelsRevisionAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-105-4")]
    public async Task RL15_a_stale_expected_revision_is_409_and_keeps_the_first_save()
    {
        var s = await SetUpReceptionAsync();
        await SetLabelsAsync(s, Labels(("pre_examined", "測定済み")));

        var stale = await PutLabelsAsync(s, Labels(("pre_examined", "計測済み")), expectedRevision: 0);

        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(1L, await LabelsRevisionAsync(s.Tenant));
        Assert.Equal("測定済み", (string?)(await ListAsync(s.Clerk))["statusLabels"]!["pre_examined"]);
    }

    [Fact]
    [Trait("Req", "REQ-105-4")]
    [Trait("Hazard", "HZ-164")]
    public async Task RL15_an_unreadable_stored_value_falls_back_to_the_default_names_with_fail_safe()
    {
        var s = await SetUpReceptionAsync();
        await SetLabelsAsync(s, Labels(("pre_examined", "測定済み")));
        // 規則に外れた値を DB に直接入れる（規則が狭まった・直接書き換えた場面。6.3 の「読めないときの値」）
        var admin = (await AdminOfAsync(s)).Staff;
        await ExecAdminAsync("""
            INSERT INTO reception.setting_change (id, tenant_id, key, revision, old_value, value, reason, changed_by, changed_at)
            VALUES (gen_random_uuid(), @t, @k, 2, '{"pre_examined":"測定済み"}'::jsonb, '{"accepted":"診察中"}'::jsonb, '架空の理由：壊れた値', @by, now())
            """, ("t", s.Tenant.Id), ("k", LabelsKey), ("by", admin.StaffId));

        var list = await ListAsync(s.Clerk);
        AssertSevenLabels(list["statusLabels"], DefaultLabels, "壊れた値");
        Assert.Equal("failSafe", (string?)list["statusLabelsSource"]);
        var labels = await OkJsonAsync(await s.Clerk.GetAsync(StatusLabelsPath), "表示名の口");
        AssertSevenLabels(labels["statusLabels"], DefaultLabels, "表示名の口・壊れた値");
        Assert.Equal("failSafe", (string?)labels["statusLabelsSource"]);
    }

    [Fact]
    [Trait("Req", "REQ-105-4")]
    [Trait("Req", "REQ-704")]
    public async Task RL15_a_settings_change_leaves_no_row_when_the_audit_cannot_be_written()
    {
        var s = await SetUpReceptionAsync();
        var admin = (await AdminOfAsync(s)).Browser;
        await ExecAdminAsync("REVOKE INSERT ON audit.audit_entry FROM zero_app");
        HttpResponseMessage response;
        try
        {
            response = await PutLabelsAsync(s, Labels(("pre_examined", "測定済み")), admin);
        }
        finally
        {
            await ExecAdminAsync("GRANT INSERT ON audit.audit_entry TO zero_app");
        }

        Assert.True((int)response.StatusCode >= 500, $"監査が書けないのに {(int)response.StatusCode}"); // RL-26 の後半
        Assert.Equal(0L, await LabelsRevisionAsync(s.Tenant));
        Assert.Equal(0L, await CountAuditAsync(s.Tenant, "settings.changed", null)); // 監査も積まれていない
        await SetLabelsAsync(s, Labels(("pre_examined", "測定済み")));
        Assert.Equal(1L, await CountAuditAsync(s.Tenant, "settings.changed", null));
    }

    // ======================= RL-29：表示名を読む口 =======================

    [Fact]
    [Trait("Req", "REQ-105-4")]
    public async Task RL29_reading_the_labels_needs_authentication_and_a_locked_session_is_refused()
    {
        var s = await SetUpReceptionAsync();
        var anonymous = NewBrowser();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(StatusLabelsPath)).StatusCode);

        var (locked, _) = await LoginStaffAsync(s.Tenant, "test-user-53", "架空 職員六", Role.Nurse);
        Assert.True((await locked.PostAsync(AuthApi.Lock)).IsSuccessStatusCode);
        var response = await locked.GetAsync(StatusLabelsPath);
        Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Locked, $"ロック中なのに {(int)response.StatusCode}");
    }

    [Theory]
    [Trait("Req", "REQ-105-4")]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Clerk)]
    [InlineData(Role.Admin)]
    public async Task RL29_every_role_reads_the_same_seven_names_as_the_list_without_audit_or_patient_data(Role role)
    {
        var s = await SetUpReceptionAsync();
        await SetLabelsAsync(s, Labels(("examination_finished", "診察完了")));
        var (browser, _) = role == Role.Admin ? await AdminOfAsync(s) : await LoginStaffAsync(s.Tenant, "test-user-54", "架空 職員七", role);
        var p = Distinct(3);
        await AcceptedAsync(s, 3);
        var audits = await CountRowsAsync("audit.audit_entry", s.Tenant);

        var response = await browser.GetAsync(StatusLabelsPath);

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{role} が {(int)response.StatusCode}：{text}");
        var body = JsonNode.Parse(text)!;
        AssertSevenLabels(body["statusLabels"], With(("examination_finished", "診察完了")), $"{role}");
        Assert.Equal("stored", (string?)body["statusLabelsSource"]);
        Assert.Equal(audits, await CountRowsAsync("audit.audit_entry", s.Tenant)); // 患者情報を返さないので監査を積まない
        Assert.DoesNotContain((string)p["name"]!, text, StringComparison.Ordinal);
        Assert.DoesNotContain((string)p["nameKana"]!, text, StringComparison.Ordinal);
        var list = await ListAsync(s.Clerk);
        Assert.True(JsonNode.DeepEquals(list["statusLabels"], body["statusLabels"]), "一覧の statusLabels と違う");
        Assert.Equal((string?)list["statusLabelsSource"], (string?)body["statusLabelsSource"]);
    }

    [Fact]
    [Trait("Req", "REQ-105-4")]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task RL29_another_clinics_names_never_appear_in_this_clinics_labels_or_list()
    {
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await SetLabelsAsync(a, Labels(("pre_examined", "測定済み")));
        await SetLabelsAsync(b, Labels(("pre_examined", "計測完了"), ("examination_finished", "診察完了")));

        var labelsA = await OkJsonAsync(await a.Clerk.GetAsync(StatusLabelsPath), "A の表示名");
        var labelsB = await OkJsonAsync(await b.Clerk.GetAsync(StatusLabelsPath), "B の表示名");
        var listA = await ListAsync(a.Clerk);

        AssertSevenLabels(labelsA["statusLabels"], With(("pre_examined", "測定済み")), "A");
        AssertSevenLabels(labelsB["statusLabels"], With(("pre_examined", "計測完了"), ("examination_finished", "診察完了")), "B");
        AssertSevenLabels(listA["statusLabels"], With(("pre_examined", "測定済み")), "A の一覧");
        // 医療機関を引数で選べない（セッションから決める）。B の ID を付けても A の名前だけ
        var withQuery = await OkJsonAsync(await a.Clerk.GetAsync($"{StatusLabelsPath}?tenantId={b.Tenant.Id}"), "引数つき");
        AssertSevenLabels(withQuery["statusLabels"], With(("pre_examined", "測定済み")), "A（引数つき）");
    }

    // ======================= RL-16：一覧の版と読み直しの口 =======================

    [Fact]
    [Trait("Req", "REQ-105-5")]
    [Trait("Hazard", "HZ-165")]
    public async Task RL16_an_unchanged_list_answers_changed_false_without_patient_data_or_audit()
    {
        var s = await SetUpReceptionAsync();
        var body = Distinct(1);
        var patient = await RegisterOkAsync(s.Clerk, body);
        await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var today = await DbTodayAsync();
        var list = await ListAsync(s.Clerk);
        var version = (string)list["listVersion"]!;
        Assert.Equal(s.ClerkStaffId.ToString(), (string?)list["viewerStaffId"]);
        var refreshed = await CountAuditAsync(s.Tenant, "reception.list_refreshed", null);
        var viewed = await CountAuditAsync(s.Tenant, "reception.list_viewed", null);

        var response = await RefreshAsync(s.Clerk, today, version);

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"読み直しが {(int)response.StatusCode}：{text}");
        var json = JsonNode.Parse(text)!;
        Assert.False((bool)json["changed"]!);
        Assert.Equal(version, (string?)json["listVersion"]);
        Assert.NotNull(json["serverNow"]);
        Assert.Null(json["items"]);
        Assert.DoesNotContain((string)body["name"]!, text, StringComparison.Ordinal);
        Assert.DoesNotContain((string)body["nameKana"]!, text, StringComparison.Ordinal);
        Assert.Equal(refreshed, await CountAuditAsync(s.Tenant, "reception.list_refreshed", null));
        Assert.Equal(viewed, await CountAuditAsync(s.Tenant, "reception.list_viewed", null));
    }

    [Fact]
    [Trait("Req", "REQ-105-5")]
    [Trait("Hazard", "HZ-165")]
    public async Task RL16_without_a_known_version_the_refresh_returns_the_same_contents_as_the_list_and_records_list_refreshed()
    {
        var s = await SetUpReceptionAsync();
        await AcceptedAsync(s, 1);
        var today = await DbTodayAsync();
        var list = await ListAsync(s.Clerk);
        var refreshed = await CountAuditAsync(s.Tenant, "reception.list_refreshed", null);

        var json = await OkJsonAsync(await RefreshAsync(s.Clerk, today, null), "版なしの読み直し");

        Assert.True((bool)json["changed"]!);
        Assert.Equal((string?)list["listVersion"], (string?)json["listVersion"]);
        Assert.True(JsonNode.DeepEquals(list["items"], json["items"]), "読み直しの中身が一覧と違う");
        Assert.True(JsonNode.DeepEquals(list["statusLabels"], json["statusLabels"]));
        Assert.Equal(refreshed + 1, await CountAuditAsync(s.Tenant, "reception.list_refreshed", null));
    }

    public static TheoryData<string> Changes() =>
        ["status_started", "manual_revert", "record_voided", "billing_sent", "patient_name_corrected", "labels_changed", "new_encounter"];

    [Theory]
    [Trait("Req", "REQ-105-5")]
    [Trait("Hazard", "HZ-165")]
    [MemberData(nameof(Changes))]
    public async Task RL16_each_kind_of_change_changes_the_list_version_and_the_refresh_returns_the_new_list(string change)
    {
        var s = await SetUpReceptionAsync();
        var r = await Ready431Async(setup: s, person: 1, link: false); // 「診察終了」（送っていない）
        var (e2, p2) = await AcceptedAsync(s, 2);
        var today = await DbTodayAsync();
        var version = (string)(await ListAsync(s.Clerk))["listVersion"]!;
        var refreshed = await CountAuditAsync(s.Tenant, "reception.list_refreshed", null);

        switch (change)
        {
            case "status_started": await StartOkAsync(s.Physician, e2, p2); break;
            case "manual_revert": await RevertOkAsync(s.Physician, r.EncounterId, r.PatientId, "in_examination"); break;
            case "record_voided":
                var voided = await s.Physician.PostAsync($"/api/records/{r.RecordId}/void", new JsonObject
                {
                    ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["versionId"] = r.RecordVersionId,
                    ["reason"] = "架空の理由：別の患者の受付に書いた",
                });
                Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
                break;
            case "billing_sent": await StateAsync(await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId), HttpStatusCode.OK); break;
            case "patient_name_corrected":
                var opened = await OpenAsync(s.Clerk, p2);
                Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(s.Clerk, p2, opened, name: "試験　訂正後", reason: "試験：氏名の誤り")).StatusCode);
                break;
            case "labels_changed": await SetLabelsAsync(s, Labels(("pre_examined", "測定済み"))); break;
            default: await AcceptedAsync(s, 3); break;
        }

        var json = await OkJsonAsync(await RefreshAsync(s.Clerk, today, version), "変わった後の読み直し");

        Assert.True((bool)json["changed"]!, $"{change} の後に版が変わらない");
        Assert.NotEqual(version, (string?)json["listVersion"]);
        Assert.Equal((string?)(await ListAsync(s.Clerk))["listVersion"], (string?)json["listVersion"]); // 一覧と同じ組み立て
        Assert.Equal(refreshed + 1, await CountAuditAsync(s.Tenant, "reception.list_refreshed", null));
        if (change == "manual_revert") Assert.Equal(1, (int)RowOf(json, r.EncounterId)!["manualRevertCount"]!);
        if (change == "record_voided") Assert.True((bool)RowOf(json, r.EncounterId)!["recordsAllVoided"]!);
    }

    [Fact]
    [Trait("Req", "REQ-105-5")]
    [Trait("Req", "NFR-012-2")]
    [Trait("Hazard", "HZ-165")]
    public async Task RL16_the_refresh_does_not_extend_the_idle_limit_and_a_locked_session_is_refused()
    {
        var s = await SetUpReceptionAsync();
        await SetTenantSettingAsync(s.Tenant, "auth.idle_lock_after", "10");
        var (clerk, _) = await LoginStaffAsync(s.Tenant, "test-user-55", "架空 事務三", Role.Clerk);
        var today = await DbTodayAsync();

        Clock.Advance(TimeSpan.FromMinutes(9));
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(clerk, today, null)).StatusCode);
        Clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1)); // ログインから期限を過ぎる（読み直しの分だけ延びていれば通る）

        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(clerk, today, null)).StatusCode);

        var (locked, _) = await LoginStaffAsync(s.Tenant, "test-user-56", "架空 事務四", Role.Clerk);
        Assert.True((await locked.PostAsync(AuthApi.Lock)).IsSuccessStatusCode);
        var response = await RefreshAsync(locked, today, null);
        Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Locked, $"ロック中なのに {(int)response.StatusCode}");
    }

    [Theory]
    [Trait("Req", "REQ-105-5")]
    [InlineData(-1)]
    [InlineData(1)]
    public async Task RL16_a_service_date_other_than_today_is_400(int days)
    {
        var s = await SetUpReceptionAsync();
        var today = await DbTodayAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await RefreshAsync(s.Clerk, today.AddDays(days), null)).StatusCode);
    }

    [Theory]
    [Trait("Req", "REQ-105-5")]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Admin)]
    public async Task RL16_roles_without_appointment_manage_view_cannot_refresh(Role role)
    {
        var s = await SetUpReceptionAsync();
        var (browser, _) = role == Role.Admin ? await AdminOfAsync(s) : await LoginStaffAsync(s.Tenant, "test-user-57", "架空 職員八", role);

        Assert.Equal(HttpStatusCode.Forbidden, (await RefreshAsync(browser, await DbTodayAsync(), null)).StatusCode);
    }

    // ======================= RL-18：状態の履歴 =======================

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-160")]
    public async Task RL18_the_history_lists_transitions_in_order_with_reasons_only_for_revert_and_cancel_and_records_an_audit_with_the_patient()
    {
        var s = await SetUpReceptionAsync();
        var body = Distinct(1);
        var patient = await RegisterOkAsync(s.Clerk, body);
        var e = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        await StartOkAsync(s.Physician, e, patient.Id);
        await RevertOkAsync(s.Clerk, e, patient.Id, "accepted", "架空の理由：戻しの理由");
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, e, patient.Id, "架空の理由：取消の理由")).StatusCode);
        var audits = await CountAuditAsync(s.Tenant, "reception.status_history_viewed", patient.Id);

        var response = await HistoryAsync(s.Physician, e);

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"履歴が {(int)response.StatusCode}：{text}");
        var json = JsonNode.Parse(text)!;
        Assert.Equal(patient.Id, (string?)json["patientId"]);
        var rows = HistoryRowsOf(json);
        Assert.Equal(
            ["accepted:accepted","examination_started:in_examination", "manual_revert:accepted", "cancelled:cancelled"],
            rows.Select(r => $"{(string)r!["cause"]!}:{(string)r["toStatus"]!}").ToArray());
        Assert.Equal(rows.Select(r => (long)r!["sequence"]!).Order().ToArray(), rows.Select(r => (long)r!["sequence"]!).ToArray());
        Assert.Null((string?)rows[0]!["reason"]);
        Assert.Null((string?)rows[1]!["reason"]);
        Assert.Equal("架空の理由：戻しの理由", (string?)rows[2]!["reason"]);
        Assert.Equal("架空の理由：取消の理由", (string?)rows[3]!["reason"]);
        Assert.Equal(s.ClerkStaffId.ToString(), (string?)rows[2]!["changedBy"]?["staffId"]);
        Assert.Equal("in_examination", (string?)rows[2]!["fromStatus"]);
        AssertSevenLabels(json["statusLabels"], DefaultLabels, "履歴");
        Assert.Equal(audits + 1, await CountAuditAsync(s.Tenant, "reception.status_history_viewed", patient.Id));
        Assert.DoesNotContain((string)body["name"]!, text, StringComparison.Ordinal); // 患者の識別情報は返さない
        Assert.DoesNotContain((string)body["nameKana"]!, text, StringComparison.Ordinal);
        Assert.DoesNotContain((string)body["birthDate"]!, text, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "REQ-105-2")]
    [Trait("Req", "REQ-701")]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Admin)]
    public async Task RL18_roles_without_appointment_manage_view_cannot_read_the_history(Role role)
    {
        var s = await SetUpReceptionAsync();
        var (e, p) = await AcceptedAsync(s, 1);
        var (browser, _) = role == Role.Admin ? await AdminOfAsync(s) : await LoginStaffAsync(s.Tenant, "test-user-58", "架空 職員九", role);

        Assert.Equal(HttpStatusCode.Forbidden, (await HistoryAsync(browser, e)).StatusCode);
        Assert.Equal(0L, await CountAuditAsync(s.Tenant, "reception.status_history_viewed", p));
    }
}
