using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 記録の版の印刷の操作 record.version.print（#550 の残り、リスクA：認可の定義を変える）の、本物の口での受入試験。実装より先に qa が、実装者とは独立に書いた。
/// 根拠：docs/specs/documents.md 7.4・7.4.1 の順1・8節・24節の2、REQ-701 の1・2・3・5 と表の「確定した記録の版の印刷・出力」の行、docs/specs/tenant-settings.md 6節。
/// 確かめるのは、誰が刷れるか、どの設定でも広げられないこと、断ったときの記録に残る操作の名前。操作の定義と権限の表は <see cref="Issue550RecordVersionPrintPolicyTests"/>。
/// 印刷のほかの約束（患者の照合・引用・紙・印刷の行・別の医療機関の版の 404）は、既にある <c>Issue550RecordPrint…Tests</c> が確かめていて、この変更で変わらない。
///
/// 「断ったときの監査に残る操作の名前」の置き場所：監査ログの行（authorization.denied）は操作の列を持たず、操作の名前は、同じトランザクションで書く拒否の記録
/// （access.authorization_denial の operation）に残る（OperationDenialRecorder）。そこで、断るたびに両方が1件ずつ増え、拒否の記録の操作の名前が決めたとおりかを見る。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550RecordPrintOperationTests : Issue550RecordPrintBase
{
    private const string PrintId = Issue550RecordVersionPrintPolicyTests.PrintId;
    private const string WriteId = "record.physician.write";
    private const string HistoryViewId = "record.history.read.view";

    /// <summary>「△」を広げる設定の全部（tenant-settings.md 7.1）。</summary>
    private static readonly string[] SettingKeys =
    [
        "staff.patient_registration_roles", "staff.delegated_entry.record", "staff.delegated_entry.prescription", "staff.delegated_entry.lab_order", "staff.delegated_entry.procedure",
        "staff.prescription_print_roles",
    ];

    /// <summary>1つの版の読みのうち、版を刷れる職員にだけ返す項目（documents.md 7.4.2・24節の3）。</summary>
    private static readonly string[] PrintWindowItems = ["sameSpecimenUnlinkExists", "patientDemographicsChanged"];

    private sealed record Someone(string Label, Browser Browser, TestStaff Staff)
    {
        public string LoginId => Staff.User.UserId;
    }

    private async Task<Someone> SomeoneAsync(World w, string userId, params Role[] roles)
    {
        var (browser, staff) = await LoggedInAsync(w.Q.S.Tenant, userId, roles);
        return new Someone(string.Join('+', roles.Select(RoleNames.Of)), browser, staff);
    }

    private async Task<string[]> DenialsAsync(World w) => [.. (await ReadDeniedRecordsAsync(w.Q.S.Tenant)).Select(d => $"{d.Operation} {d.Actor}")];

    /// <summary>断ったことの監査。患者・対象・目的は、要求の値なので入れない（入っていれば数えない）。</summary>
    private Task<long> DeniedAuditsAsync(World w, string loginId) => CountAsync("""
        SELECT count(*) FROM audit.audit_entry a JOIN access.user_account u ON u.id = a.actor_user_id
        WHERE a.tenant_id = @t AND a.action = 'authorization.denied' AND a.outcome = 'denied' AND u.login_id = @l AND a.patient_id IS NULL AND a.target_id IS NULL AND a.purpose IS NULL
        """, ("t", w.Tenant), ("l", loginId));

    private Task<long> PrintCountAsync(World w) => CountAsync($"SELECT count(*) FROM {PrintTable} WHERE tenant_id = @t", ("t", w.Tenant));

    /// <summary>
    /// 断られることの確かめの形：403 で、応答に記録の中身がない。拒否の記録がちょうど1件（操作の名前と、断られた職員）、監査がちょうど1件増える。印刷の行・「刷った」監査は増えない。
    /// </summary>
    private async Task RefusedAsync(World w, Someone who, Func<Task<HttpResponseMessage>> send, string operation = PrintId)
    {
        var (denials, audits, rows, done) = (await DenialsAsync(w), await DeniedAuditsAsync(w, who.LoginId), await RecordPrintsAsync(w), await DoneAsync(w, "output.printed"));
        using var response = await send();
        var raw = Regex.Unescape(await response.Content.ReadAsStringAsync(Ct));
        Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{who.Label}：403 のはずが {(int)response.StatusCode}");
        foreach (var word in new[] { "目印", "架空の", "太郎", "\"paper\"" }) Assert.False(raw.Contains(word, StringComparison.Ordinal), $"{who.Label} を断った応答に {word} がある");
        string[] expected = [.. denials, $"{operation} {who.LoginId}"];
        Assert.Equal(expected, await DenialsAsync(w));
        Assert.Equal(audits + 1, await DeniedAuditsAsync(w, who.LoginId));
        Assert.True(rows == await RecordPrintsAsync(w), $"{who.Label} を断ったのに、印刷の行が変わった");
        Assert.Equal(done, await DoneAsync(w, "output.printed"));
    }

    private static async Task<string[]> PermissionsAsync(Browser browser)
    {
        using var response = await browser.GetAsync(AuthApi.Session);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await JsonOf(response))!["permissions"]!.AsArray().Select(p => (string)p!)];
    }

    /// <summary>1つの版の読みは 200 で、印刷の窓の項目は、刷れる職員にだけ両方あり、ほかの職員には項目ごとない。</summary>
    private static async Task ReadsVersionAsync(Someone who, Rv version, bool canPrint)
    {
        using var response = await who.Browser.GetAsync($"{version.Api}/{version.RecordId}/versions/{version.VersionId}");
        var raw = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK && raw.Contains(version.VersionId, StringComparison.OrdinalIgnoreCase), $"{who.Label} の版の読みが {(int)response.StatusCode}");
        foreach (var item in PrintWindowItems)
            Assert.True(canPrint == raw.Contains(item, StringComparison.OrdinalIgnoreCase), $"{who.Label} の版の読みに {item} が{(canPrint ? "ない" : "ある")}");
    }

    private Task SetRolesAsync(Someone who, IEnumerable<Role> roles) =>
        ExecAdminAsync("UPDATE access.staff SET roles = @r, roles_revision = roles_revision + 1 WHERE id = @s", ("r", roles.Select(RoleNames.Of).ToArray()), ("s", who.Staff.StaffId));

    private async Task WriteSettingsAsync(World w, string json)
    {
        foreach (var key in SettingKeys) await WritePermissionSettingDirectAsync(w.Q.S.Tenant, key, json);
    }

    /// <summary>検査結果の引用のある版（引用がないと、sameSpecimenUnlinkExists が医師の応答にも出ず、照らしが空振りになる）。</summary>
    private async Task<Rv> VersionAsync(World w) => await QuotedAsync(w, w.Doctor, await ValueAsync(await LabAsync(w.Q, "OP-A")));

    // ---------- 断ったときの記録に残る操作の名前（REQ-701 の5） ----------

    /// <summary>
    /// 医師でない4つの職種を、3種類の記録で断る。操作の名前は、足りない権限が1つ（看護師・管理栄養士）でも2つ（医事職員・管理者は記録の閲覧もできない）でも record.version.print。
    /// 見つからない版・別の患者を指した要求でも、二重に送っても、同じ形で1件ずつ残り、要求の値（患者・受付・記録・版の ID）は残らない。医師が刷れたときと、ログインしていないときは増えない。
    /// </summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701-1")]
    [Trait("Req", "REQ-701-5")]
    public async Task REQ701_5_every_refused_print_is_recorded_under_the_name_of_the_print_operation_whatever_the_role_the_record_or_the_ids()
    {
        var w = await WorldAsync();
        var original = await WrittenAsync(w.Doctor, w.P1, w.E1, "目印の訴え");
        Rv[] versions = [original, await AddendumAsync(w.Doctor, original, "目印の追記"), await NutritionAsync(w, s: "目印の聞き取り")];
        Someone[] others =
        [
            await SomeoneAsync(w, "test-op-nurse", Role.Nurse), await SomeoneAsync(w, "test-op-dietitian", Role.Dietitian), await SomeoneAsync(w, "test-op-clerk", Role.Clerk), await SomeoneAsync(w, "test-op-admin", Role.Admin),
        ];
        foreach (var who in others)
        {
            foreach (var version in versions) await RefusedAsync(w, who, () => RecordPrintRawAsync(who.Browser, version));
            await RefusedAsync(w, who, () => RecordPrintRawAsync(who.Browser, original)); // 二重に送った
            await RefusedAsync(w, who, () => RecordPrintRawAsync(who.Browser, original with { VersionId = Guid.NewGuid().ToString() }));
            await RefusedAsync(w, who, () => who.Browser.PostAsync(PrintUrl(original), With(PrintBodyOf(original), ("patientId", w.P2), ("encounterId", w.E2))));
        }

        var (denials, audits) = (await ReadDeniedRecordsAsync(w.Q.S.Tenant), await CountAuditAsync(w.Q.S.Tenant, "authorization.denied", null));
        foreach (var id in versions.SelectMany(v => new[] { v.RecordId, v.VersionId }).Concat([w.P1, w.P2, w.E1, w.E2]))
            Assert.DoesNotContain(denials, d => d.Body.Contains(id, StringComparison.OrdinalIgnoreCase));

        using (var anonymous = await RecordPrintRawAsync(NewBrowser(), original)) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        foreach (var version in versions) await RecordPrintOkAsync(w.DoctorB, version); // 対照：書いた医師でない医師も刷れる
        Assert.Equal((denials.Count, audits), ((await DenialsAsync(w)).Length, await CountAuditAsync(w.Q.S.Tenant, "authorization.denied", null)));
    }

    /// <summary>医師の記録を書く操作の名前は変わらない（印刷の名前を足す代わりに、今の操作の名前を付け替えていないこと）。</summary>
    [Fact]
    [Trait("Req", "REQ-701-5")]
    public async Task REQ701_5_a_refused_writing_of_a_record_keeps_the_name_of_the_writing_operation()
    {
        var w = await WorldAsync();
        var nurse = await SomeoneAsync(w, "test-op-nurse", Role.Nurse);
        var body = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = w.P1 };
        await RefusedAsync(w, nurse, () => nurse.Browser.PostAsync($"{Enc}/{w.E1}/records", body), WriteId);
    }

    /// <summary>拒否の記録を書けないとき（途中で止まる）も、断ることは変わらず、刷らない。書けるようになれば、また残る。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701-5")]
    public async Task REQ701_5_when_the_refusal_cannot_be_recorded_the_print_is_still_refused()
    {
        var w = await WorldAsync();
        var version = await WrittenAsync(w.Doctor, w.P1, w.E1, "目印の訴え");
        var nurse = await SomeoneAsync(w, "test-op-nurse", Role.Nurse);
        var (denials, audits, rows, done) = (await DenialsAsync(w), await DeniedAuditsAsync(w, nurse.LoginId), await RecordPrintsAsync(w), await DoneAsync(w, "output.printed"));
        await ExecAdminAsync("""
            CREATE FUNCTION public.qa550_op_block() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'qa550: insert blocked'; END $$;
            CREATE TRIGGER qa550_op_block BEFORE INSERT ON access.authorization_denial FOR EACH ROW EXECUTE FUNCTION public.qa550_op_block();
            """);
        using (var response = await RecordPrintRawAsync(nurse.Browser, version))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain("目印", Regex.Unescape(await response.Content.ReadAsStringAsync(Ct)), StringComparison.Ordinal);
        }

        Assert.Equal(denials, await DenialsAsync(w));
        Assert.Equal((audits, rows, done), (await DeniedAuditsAsync(w, nurse.LoginId), await RecordPrintsAsync(w), await DoneAsync(w, "output.printed")));
        await ExecAdminAsync("DROP TRIGGER qa550_op_block ON access.authorization_denial; DROP FUNCTION public.qa550_op_block()");
        await RefusedAsync(w, nurse, () => RecordPrintRawAsync(nurse.Browser, version));
    }

    /// <summary>別の医療機関の記録の版を指して断られたことは、断られた職員の医療機関にだけ残る。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701-5")]
    [Trait("Req", "REQ-703")]
    public async Task REQ701_5_REQ703_a_refused_print_of_another_clinics_version_is_recorded_only_in_the_clinic_of_the_staff()
    {
        var a = await WorldAsync();
        var b = await WorldAsync("kakuu-02", "架空第二クリニック", 50);
        var theirs = await WrittenAsync(a.Doctor, a.P1, a.E1, "目印の訴え");
        var nurse = await SomeoneAsync(b, "test-op-nurse", Role.Nurse);
        async Task<(int, long, string)> OfA() => ((await DenialsAsync(a)).Length, await CountAuditAsync(a.Q.S.Tenant, "authorization.denied", null), await RecordPrintsAsync(a));
        var before = await OfA();
        await RefusedAsync(b, nurse, () => RecordPrintRawAsync(nurse.Browser, theirs));
        Assert.Equal(before, await OfA());
    }

    // ---------- どの設定でも広げられない（REQ-701 の2） ----------

    /// <summary>
    /// 権限の設定を、(1) 受け付ける値の最大まで広げる、(2) 範囲の外の値と、この操作を名乗る知らないキーを DB に直接書く、(3) 広げた後で読めなくする。どれでも、医師を含まない職種の組み合わせは断られ、
    /// 印刷の窓の項目も、セッションの権限の名前も受け取らない。医師は、ほかの職種を兼ねていても、設定を読めなくても刷れる。
    /// </summary>
    [Theory]
    [InlineData("最大まで広げた")]
    [InlineData("範囲の外の値を直接書いた")]
    [InlineData("広げた後で読めない")]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701-2")]
    [Trait("Req", "REQ-701-4")]
    [Trait("Req", "REQ-701-5")]
    public async Task REQ701_2_no_state_of_the_permission_settings_lets_a_combination_without_the_physician_print(string settings)
    {
        var w = await WorldAsync();
        var version = await VersionAsync(w);
        var nurse = await SomeoneAsync(w, "test-op-nurse", Role.Nurse);
        switch (settings)
        {
            case "最大まで広げた":
                await WriteSettingsAsync(w, """["nurse","clerk"]""");
                break;
            case "範囲の外の値を直接書いた":
                await WriteSettingsAsync(w, """["physician","nurse","dietitian","clerk","admin"]""");
                await WritePermissionSettingDirectAsync(w.Q.S.Tenant, "staff.delegated_entry.record", $$"""{"{{PrintId}}":["nurse"]}""");
                await WritePermissionSettingDirectAsync(w.Q.S.Tenant, "staff.record_version_print_roles", """["nurse","dietitian","clerk","admin"]""");
                await WritePermissionSettingDirectAsync(w.Q.S.Tenant, PrintId, """["nurse","dietitian","clerk","admin"]""");
                break;
            default:
                await WriteSettingsAsync(w, """["nurse","clerk"]""");
                break;
        }

        // 場面の確かめ：設定で広がる操作（処方箋の印刷）で、設定が効いている・効いていないことを見る
        using (var widened = await CallAsync(nurse.Browser, "prescription.print")) Assert.Equal(settings == "範囲の外の値を直接書いた" ? HttpStatusCode.Forbidden : HttpStatusCode.OK, widened.StatusCode);
        if (settings == "広げた後で読めない")
        {
            await MakeSettingsUnreadableAsync();
            using var unreadable = await CallAsync(nurse.Browser, "prescription.print");
            Assert.Equal(HttpStatusCode.Forbidden, unreadable.StatusCode);
        }

        var n = 0;
        foreach (var roles in Req701Table.NonPhysicianCombinations)
        {
            var who = await SomeoneAsync(w, $"test-op-{++n:D2}", roles);
            await RefusedAsync(w, who, () => RecordPrintRawAsync(who.Browser, version));
            if (roles.Contains(Role.Nurse) || roles.Contains(Role.Dietitian)) await ReadsVersionAsync(who, version, canPrint: false);
            Assert.DoesNotContain(await PermissionsAsync(who.Browser), p => p.StartsWith(PrintId, StringComparison.Ordinal));
        }

        foreach (var roles in new[] { new[] { Role.Physician }, [Role.Physician, Role.Admin], [Role.Physician, Role.Nurse, Role.Dietitian, Role.Clerk, Role.Admin] })
        {
            var who = await SomeoneAsync(w, $"test-op-{++n:D2}", roles);
            await RecordPrintOkAsync(who.Browser, version);
            await ReadsVersionAsync(who, version, canPrint: true);
            Assert.Contains(PrintId, await PermissionsAsync(who.Browser));
        }
    }

    /// <summary>設定の API にも、この操作を広げる設定がない（管理者が足そうとすると 404 で、設定も申請もできない）。</summary>
    [Theory]
    [InlineData("staff.record_version_print_roles")]
    [InlineData("staff.record_print_roles")]
    [InlineData(PrintId)]
    [Trait("Req", "REQ-701-2")]
    public async Task REQ701_2_the_settings_api_has_no_setting_for_printing_a_version_of_a_record(string key)
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAsync(tenant, "test-admin-01", Role.Admin);
        using var response = await PutSettingAsync(admin, key, NurseNames);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await CountAsync("SELECT (SELECT count(*) FROM access.permission_setting WHERE tenant_id = @t) + (SELECT count(*) FROM access.staff_change_request WHERE tenant_id = @t)", ("t", tenant.Id)));
    }

    // ---------- 職種の変更（REQ-701 の3）と、順番を入れ替えた確かめ ----------

    /// <summary>医師の職種を外すと、ログインし直さなくても次の操作から断られ、戻すと次の操作から刷れる。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701-3")]
    [Trait("Req", "REQ-701-5")]
    public async Task REQ701_3_removing_the_physician_role_stops_the_next_print_and_giving_it_back_allows_the_next_one()
    {
        var w = await WorldAsync();
        var version = await VersionAsync(w);
        var who = await SomeoneAsync(w, "test-op-01", Role.Physician, Role.Nurse);
        await RecordPrintOkAsync(who.Browser, version);
        await ReadsVersionAsync(who, version, canPrint: true);

        await SetRolesAsync(who, [Role.Nurse]);
        await RefusedAsync(w, who, () => RecordPrintRawAsync(who.Browser, version));
        await ReadsVersionAsync(who, version, canPrint: false);

        await SetRolesAsync(who, [Role.Physician]);
        await RecordPrintOkAsync(who.Browser, version);
        await ReadsVersionAsync(who, version, canPrint: true);
    }

    private sealed record Step(string Kind, Role[] Roles)
    {
        public override string ToString() => Kind == "職種の変更" ? $"{Kind}({string.Join('+', Roles.Select(RoleNames.Of))})" : Kind;
    }

    /// <summary>種から決まる操作の列。Roles は、職種の変更では新しい職種、ほかでは使わない。</summary>
    private static List<Step> PlanOf(int seed)
    {
        var random = new Random(seed);
        var all = Enum.GetValues<Role>();
        return [.. Enumerable.Range(0, 90).Select(_ => random.Next(15) switch
        {
            0 or 1 or 2 => new Step("職種の変更", [.. PickRoles(random.Next(1, 1 << all.Length), all)]),
            3 => new Step("設定を広げる", []),
            4 => new Step("設定を戻す", []),
            5 or 6 => new Step("版の読み", []),
            7 or 8 or 9 => new Step("記録を書く操作", []),
            _ => new Step("印刷", []),
        })];
    }

    private static IEnumerable<Role> PickRoles(int bits, Role[] all) => all.Where((_, i) => (bits & (1 << i)) != 0);

    /// <summary>
    /// 1人の職員の職種の変更（医師を付ける・外す）、設定を広げる・戻す、印刷、版の読み、記録を書く操作を、種を固定した乱数で並べる。どの順番でも、
    /// 刷れるのはその時点で医師の職種を持つときだけで、印刷の行は刷れた数と同じ、断った数だけ record.version.print の拒否の記録が残り、ほかの操作の名前と入れ替わらない。
    /// </summary>
    [Theory]
    [InlineData(55024)]
    [InlineData(2026)]
    [InlineData(3)]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701-2")]
    [Trait("Req", "REQ-701-3")]
    [Trait("Req", "REQ-701-5")]
    public async Task REQ701_in_any_order_of_role_changes_and_settings_only_the_current_physician_prints_and_every_refusal_has_its_own_name(int seed)
    {
        var w = await WorldAsync();
        var version = await VersionAsync(w);
        var who = await SomeoneAsync(w, "test-op-01", Role.Physician);
        var (roles, widened, lastPrintByPhysician, printed) = (new HashSet<Role> { Role.Physician }, false, true, 0L);
        var (seen, history) = (new HashSet<string>(StringComparer.Ordinal), new List<string>());
        foreach (var step in PlanOf(seed))
        {
            history.Add(step.ToString());
            try
            {
                var physician = roles.Contains(Role.Physician);
                switch (step.Kind)
                {
                    case "職種の変更":
                        await SetRolesAsync(who, step.Roles);
                        roles = [.. step.Roles];
                        continue;
                    case "設定を広げる" or "設定を戻す":
                        widened = step.Kind == "設定を広げる";
                        await WriteSettingsAsync(w, widened ? """["nurse","clerk"]""" : "[]");
                        continue;
                    case "印刷" when physician:
                        var before = await DenialsAsync(w);
                        await RecordPrintOkAsync(who.Browser, version);
                        printed++;
                        Assert.Equal(before, await DenialsAsync(w));
                        break;
                    case "印刷":
                        await RefusedAsync(w, who, () => RecordPrintRawAsync(who.Browser, version));
                        break;
                    case "版の読み" when physician || roles.Contains(Role.Nurse) || roles.Contains(Role.Dietitian):
                        await ReadsVersionAsync(who, version, physician);
                        break;
                    case "版の読み":
                        await RefusedAsync(w, who, () => who.Browser.GetAsync($"{Rec}/{version.RecordId}/versions/{version.VersionId}"), HistoryViewId);
                        break;
                    case "記録を書く操作" when physician:
                        using (var allowed = await CallAsync(who.Browser, WriteId)) Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
                        break;
                    default:
                        await RefusedAsync(w, who, () => CallAsync(who.Browser, WriteId), WriteId);
                        break;
                }

                Assert.Equal(printed, await PrintCountAsync(w));
                seen.Add($"{step.Kind}：{(physician ? "医師" : "医師でない")}");
                if (step.Kind == "印刷" && widened && (roles.Contains(Role.Nurse) || roles.Contains(Role.Clerk))) seen.Add($"広げた設定での印刷：{(physician ? "医師" : "医師でない")}");
                if (step.Kind == "印刷" && lastPrintByPhysician != physician) seen.Add($"医師を{(physician ? "付けた" : "外した")}後の最初の印刷");
                if (step.Kind == "印刷") lastPrintByPhysician = physician;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new Xunit.Sdk.XunitException($"種 {seed} の {history.Count} 番目で落ちた：{ex.Message}\n操作の列：{string.Join(" → ", history)}");
            }
        }

        // 場面が起きていなければ、上は何も確かめずに通りうる
        string[] required = ["印刷：医師", "印刷：医師でない", "版の読み：医師", "版の読み：医師でない", "記録を書く操作：医師", "記録を書く操作：医師でない", "広げた設定での印刷：医師でない", "医師を付けた後の最初の印刷", "医師を外した後の最初の印刷"];
        Assert.Empty(required.Except(seen, StringComparer.Ordinal));
    }
}
