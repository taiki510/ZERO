using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;
using Zero.Modules.Access;
using N = Zero.Api.Tests.Orders.Issue1629OrderNumbers;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1629（リスクA）の受入試験：番号で指示を探す口（SC-3。設計メモ 4.1）、検査の紙の中身（SC-12。5.2）、5つの口の権限と開く理由（SC-13。4節の初め・5節）。実装より先に qa が書いた。
/// 推測した点 S5：紙の応答の項目の名前は設計メモにないので、値だけを本文の葉（文字）から探す。氏名・カナなどを1つずつ持つ形であればよい。
/// </summary>
[Trait("Issue", "1629")]
[Trait("Status", "Pending")]
public sealed class Issue1629FindAndPrintAcceptanceTests : Issue1629SpecimenTestBase
{
    private const HttpStatusCode Conflict = HttpStatusCode.Conflict;

    // ======================= SC-3：番号で探す =======================

    [Fact]
    [Trait("Req", "REQ-411-3")]
    public async Task SC3_the_number_finds_the_patient_and_order_of_the_open_visit_even_when_todays_list_does_not_show_it()
    {
        var x = await ScSetupAsync();
        var viewed = await CountAuditAsync(x.S.Tenant, "patient.viewed", x.P1, "succeeded");
        foreach (var reader in new[] { x.Nurse, x.Doctor })
        {
            var body = await OkJsonAsync(await FindAsync(reader, x.E1, x.O1.Number));
            Assert.Equal((x.E1, x.P1), ((string)body["encounterId"]!, (string)body["patientId"]!));
            var patient = body["patient"]!;
            Assert.Equal((x.C.N1, "架空　太郎", "カクウ　タロウ", "1980-04-02", "male", true, false),
                ((string)patient["patientNumber"]!, (string)patient["name"]!, (string)patient["nameKana"]!, (string)patient["birthDate"]!, (string)patient["sex"]!, (bool)patient["hasSameKana"]!, (bool)patient["hasActiveIdentityLink"]!));
            Assert.True((int)patient["age"]! > 0);
            Assert.Equal((x.O1.Id, x.O1.Number, Ordered), ((string)body["order"]!["labOrderId"]!, (string)body["order"]!["orderNumber"]!, (string)body["order"]!["progress"]!));
            Assert.Equal([Blood, UrineSpecimen], SpecimenNames(body["order"]!));
        }

        Assert.Equal(viewed + 2, await CountAuditAsync(x.S.Tenant, "patient.viewed", x.P1, "succeeded"));

        // 「次回の受診時」の指示は今日の「本日の検査」に出ないが、同じ患者のものなので番号で見つかる（HZ-502）。打ち方の違い（小文字・空白・全角）も直して読む
        var later = await OrderAsync(x, x.P1, x.E1, [Hba1c], "next_visit");
        Assert.Null(await DueOrderAsync(x.Nurse, x.E1, later.Id));
        var typed = " ｋ" + later.Number[1..4] + " " + later.Number[4..];
        Assert.Equal(later.Id, (string)(await OkJsonAsync(await FindAsync(x.Nurse, x.E1, typed)))["order"]!["labOrderId"]!);
        // 同じ患者の別の受付からも見つかる
        Assert.Equal(x.O1.Id, (string)(await OkJsonAsync(await FindAsync(x.Nurse, await SecondVisitAsync(x, x.P1), x.O1.Number)))["order"]!["labOrderId"]!);
        Assert.Equal(0, await DeniedCountAsync(x.S.Tenant));
        AssertLogsDoNotContain(x.O1.Number, later.Number, "架空　太郎", "HbA1c"); // 番号はURLにもログにも残らない（4.1）
    }

    [Fact]
    [Trait("Req", "REQ-411-3")]
    [Trait("Hazard", "HZ-001")]
    public async Task SC3_another_patients_number_says_nothing_about_the_owner_and_leaves_a_denial_on_the_owners_record()
    {
        var x = await ScSetupAsync();
        var raw = await AssertNothingWrittenAsync(x, () => FindAsync(x.Nurse, x.E1, x.O2.Number), Conflict, "lab-order-number-other-patient", denied: true);
        foreach (var secret in new[] { x.P2, x.C.N2, x.O2.Id, x.E2, x.O2.Number, "HbA1c", "1980-04-03" }) Assert.DoesNotContain(secret, raw, StringComparison.OrdinalIgnoreCase);
        AssertNoPatientData(raw);

        // 拒否の記録は、番号が指した指示とその患者を持つ（持ち主の側からたどるため。6節）
        Assert.Equal(1, await CountAuditAsync(x.S.Tenant, "lab_order.number_checked", x.P2, "denied"));
        Assert.Equal(0, await CountAuditAsync(x.S.Tenant, "lab_order.number_checked", x.P1));
        Assert.True(await AuditRowsContainAsync(x.S.Tenant, x.O2.Id));
        Assert.False(await AuditRowsContainAsync(x.S.Tenant, x.O2.Number));

        // 別の患者の取消した指示でも、取消したことは返さない
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(x.Doctor, x.O2.Id, x.P2, x.E2, x.O2.Version)).StatusCode);
        await AssertNothingWrittenAsync(x, () => FindAsync(x.Nurse, x.E1, x.O2.Number), Conflict, "lab-order-number-other-patient", denied: true);

        // 自分の取消した指示：取消したことを返すので、閲覧の記録を残す（R6）
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(x.Doctor, x.O1.Id, x.P1, x.E1, x.O1.Version)).StatusCode);
        var viewed = await CountAuditAsync(x.S.Tenant, "patient.viewed", x.P1, "succeeded");
        await AssertNothingWrittenAsync(x, () => FindAsync(x.Nurse, x.E1, x.O1.Number), Conflict, "lab-order-not-current");
        Assert.Equal(viewed + 1, await CountAuditAsync(x.S.Tenant, "patient.viewed", x.P1, "succeeded"));
    }

    [Fact]
    [Trait("Req", "REQ-411-3")]
    [Trait("Hazard", "HZ-011")]
    public async Task SC3_numbers_and_visits_of_another_clinic_look_the_same_as_missing_ones()
    {
        var x = await ScSetupAsync();
        var other = await ScSetupAsync("kakuu-02", "架空第二クリニック");
        // 同じ番号が両方の医療機関にある（番号は医療機関ごとに1から）。見えるのは自分の医療機関の指示だけ
        Assert.Equal(x.O1.Number, other.O1.Number);
        Assert.Equal(x.O1.Id, (string)(await OkJsonAsync(await FindAsync(x.Nurse, x.E1, x.O1.Number)))["order"]!["labOrderId"]!);

        // 相手の医療機関だけにある番号は、どこにもない番号と同じ
        var theirs = await OrderAsync(other, other.P1, other.E1);
        using var foreign = await FindAsync(x.Nurse, x.E1, theirs.Number);
        using var missing = await FindAsync(x.Nurse, x.E1, N.TextOfBody(9999));
        await AssertSameNotFoundAsync(foreign, missing, "lab-order-number-not-found");
        using var foreignVisit = await FindAsync(x.Nurse, other.E1, x.O1.Number);
        using var missingVisit = await FindAsync(x.Nurse, Guid.NewGuid().ToString(), x.O1.Number);
        await AssertSameNotFoundAsync(foreignVisit, missingVisit, null);
        Assert.Equal(0, await CountAuditAsync(other.S.Tenant, "lab_order.number_checked", null));
    }

    private static async Task AssertSameNotFoundAsync(HttpResponseMessage a, HttpResponseMessage b, string? code)
    {
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (a.StatusCode, b.StatusCode));
        var raw = await a.Content.ReadAsStringAsync(Ct);
        Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(raw, await b.Content.ReadAsStringAsync(Ct)), "別の医療機関と存在しないものの本文が違う");
        if (code is not null) Assert.Equal(ProblemOf(code), (string)JsonNode.Parse(raw)!["type"]!);
    }

    [Fact]
    [Trait("Req", "REQ-411-3")]
    public async Task SC3_every_single_digit_error_and_adjacent_swap_and_odd_text_is_400_and_never_500()
    {
        var x = await ScSetupAsync();
        var good = x.O1.Number;
        var wrong = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 1; i < good.Length; i++)
        {
            for (var d = '0'; d <= '9'; d++) if (d != good[i]) wrong.Add(good[..i] + d + good[(i + 1)..]);
            if (i + 1 < good.Length && good[i] != good[i + 1]) wrong.Add(good[..i] + good[i + 1] + good[i] + good[(i + 2)..]);
        }

        Assert.True(wrong.Count >= 63, $"試した誤りが {wrong.Count} 通りしかない");
        // 患者番号、K の抜け、桁の過不足、U+FFFE（正規化が例外を投げる文字）、別の記号
        foreach (var odd in new[] { x.C.N1, good[1..], good[..^1], "K0" + good[1..], "P" + good[1..], "", " ", "K", "\uFFFE" + good, good + "\uFFFE", good + "\0", new string('K', 5000), x.O1.Id }) wrong.Add(odd);
        foreach (var number in wrong)
        {
            using var response = await FindAsync(x.Nurse, x.E1, number);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{number.Length} 文字の誤った番号（{(number.Length > 20 ? "長い文字" : Uri.EscapeDataString(number))}）が {(int)response.StatusCode}");
            Assert.Equal(ProblemOf("lab-order-number-invalid"), await ProblemTypeAsync(response));
        }

        // 対でないサロゲートは、試験の部品では送れない（置き換わる）ので、JSON の書き方（\uD800）で送る
        foreach (var lone in new[] { "\\uD800", "\\uDC00" })
        {
            using var content = new StringContent("{\"orderNumber\":\"" + good + lone + "\",\"accessReason\":null}", System.Text.Encoding.UTF8, "application/json");
            using var response = await x.Nurse.SendAsync(HttpMethod.Post, $"{Enc}/{x.E1}/lab-orders/find-by-number", content);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        var unknown = await x.Nurse.PostAsync($"{Enc}/{x.E1}/lab-orders/find-by-number", new JsonObject { ["orderNumber"] = good, ["accessReason"] = null, ["patientId"] = x.P1 });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal(0, await DeniedCountAsync(x.S.Tenant));
        await OkJsonAsync(await FindAsync(x.Nurse, x.E1, good)); // 対照
    }

    // ======================= SC-12：紙の中身 =======================

    private static IEnumerable<string> Leaves(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(kv => Leaves(kv.Value)),
        JsonArray a => a.SelectMany(Leaves),
        JsonValue v when v.GetValueKind() == JsonValueKind.String => [(string)v!],
        _ => [],
    };

    [Fact]
    [Trait("Req", "REQ-411-2")]
    [Trait("Hazard", "HZ-001")]
    public async Task SC12_the_paper_has_the_six_items_of_the_current_patient_version_no_reason_text_and_leaves_an_audit()
    {
        var x = await ScSetupAsync();
        var rows = await ScRowsAsync(x);
        var paper = Leaves(await OkJsonAsync(await PrintAsync(x.Nurse, x.O1.Id, PrintBody(x.O1)))).ToArray();
        // 患者番号・氏名・カナ・生年月日・採取日（まだ採っていないので今日）・依頼番号と、検査の名前・指示した医師
        foreach (var item in new[] { x.C.N1, "架空　太郎", "カクウ　タロウ", "1980-04-02", x.O1.Number, "HbA1c", "尿一般", "架空 医師一" }) Assert.Contains(item, paper);
        Assert.Contains(paper, p => p.StartsWith(x.C.Today, StringComparison.Ordinal));
        foreach (var other in new[] { x.C.N2, x.O2.Number, "1980-04-03" }) Assert.DoesNotContain(other, paper);
        Assert.Equal(rows, await ScRowsAsync(x)); // 刷っても採取の記録にはならない
        Assert.Equal(1, await CountAuditAsync(x.S.Tenant, "lab_order.label_printed", x.P1, "succeeded"));

        // 理由の文・前の氏名は紙に載らない。氏名を訂正した後は、今の版が出る
        var collection = await CollectOneAsync(x.Nurse, x.O1);
        await VoidOkAsync(x.Nurse, x.O1, collection);
        await MixupOkAsync(x.Nurse, x.O1, Blood, collection);
        var opened = await OpenAsync(x.Clerk, x.P1);
        AssertSuccess(await CorrectAsync(x.Clerk, x.P1, opened, name: "架空　訂正郎", nameKana: "カクウ　テイセイロウ", birthDate: "1981-05-06", reason: "架空の理由：聞き取りの誤り"));
        paper = Leaves(await OkJsonAsync(await PrintAsync(x.Doctor, x.O1.Id, PrintBody(x.O1)))).ToArray();
        foreach (var item in new[] { "架空　訂正郎", "カクウ　テイセイロウ", "1981-05-06", x.C.N1, x.O1.Number }) Assert.Contains(item, paper);
        foreach (var old in new[] { "架空　太郎", "カクウ　タロウ", "1980-04-02", SecretReason, "架空の理由：聞き取りの誤り" }) Assert.DoesNotContain(paper, p => p.Contains(old, StringComparison.Ordinal));
        Assert.Equal(2, await AuditCountAsync(x.S.Tenant, "lab_order.label_printed"));
        AssertLogsDoNotContain(x.O1.Number, "架空　訂正郎");
    }

    /// <summary>採取日：生きている採取があればその日、なければ今日。別の日の採取があるのは、別の受付で採った指示を今日の受付で刷り直すとき。</summary>
    [Fact]
    [Trait("Req", "REQ-411-2")]
    public async Task SC12_the_collection_day_on_the_paper_is_the_recorded_day_or_today_for_specimens_not_collected_yet()
    {
        var x = await ScSetupAsync();
        var collection = await CollectOneAsync(x.Nurse, x.O1);
        await ExecAdminAsync("UPDATE orders.lab_specimen_collection SET collected_at = collected_at - interval '3 days' WHERE id = @c", ("c", Guid.Parse(collection)));
        var earlier = DateOnly.ParseExact(x.C.Today, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var body = await OkJsonAsync(await PrintAsync(x.Nurse, x.O1.Id, PrintBody(x.O1)));
        // 検体の種類ごとの行（検査の名前を持つ、いちばん内側の物）に、その検体の採取日がある
        string[] RowOfTest(string test) => Objects(body).Where(o => Leaves(o).Contains(test)).MinBy(o => Leaves(o).Count(), Comparer<int>.Default) is { } o ? Ancestors(o).Select(a => Leaves(a).ToArray()).First(l => l.Any(IsDay)) : [];
        Assert.Contains(RowOfTest("HbA1c"), d => d.StartsWith(earlier, StringComparison.Ordinal));
        Assert.DoesNotContain(RowOfTest("尿一般"), d => d.StartsWith(earlier, StringComparison.Ordinal));
        Assert.Contains(RowOfTest("尿一般"), d => d.StartsWith(x.C.Today, StringComparison.Ordinal));
    }

    private static bool IsDay(string text) => text.Length >= 10 && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static IEnumerable<JsonObject> Objects(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(kv => Objects(kv.Value)).Prepend(o),
        JsonArray a => a.SelectMany(Objects),
        _ => [],
    };

    private static IEnumerable<JsonNode> Ancestors(JsonNode node)
    {
        for (JsonNode? n = node; n is not null; n = n.Parent) yield return n;
    }

    [Fact]
    [Trait("Req", "REQ-411-2")]
    [Trait("Hazard", "HZ-001")]
    public async Task SC2_printing_with_another_patient_or_visit_is_refused_and_returns_nothing_of_either_patient()
    {
        var x = await ScSetupAsync();
        foreach (var body in new[] { With(PrintBody(x.O1), "patientId", x.P2), PrintBody(x.O1, x.E2), With(PrintBody(x.O1, x.E2), "patientId", x.P2) })
        {
            var raw = await AssertNothingWrittenAsync(x, () => PrintAsync(x.Nurse, x.O1.Id, body), Conflict, "lab-order-context-mismatch", denied: true);
            AssertNoPatientData(raw);
            Assert.DoesNotContain(x.O1.Number, raw, StringComparison.Ordinal);
        }

        var extra = PrintBody(x.O1);
        extra["orderNumber"] = x.O1.Number;
        Assert.Equal(HttpStatusCode.BadRequest, (await PrintAsync(x.Nurse, x.O1.Id, extra)).StatusCode);
    }

    // ======================= SC-13：権限・未認証・開く理由 =======================

    /// <summary>5つの口。どれも正しい中身で、医師・看護師が並びの順に送れば通る（認可が抜ければ、書き込みまで進む）。</summary>
    private async Task<(string Name, string Path, JsonObject Body)[]> CallsAsync(ScCtx x)
    {
        var (o, collection) = (await OrderAsync(x, x.P1, x.E1), "");
        collection = await CollectOneAsync(x.Nurse, o);
        return
        [
            ("探す", $"{Enc}/{x.E1}/lab-orders/find-by-number", new JsonObject { ["orderNumber"] = o.Number, ["accessReason"] = null }),
            ("印刷", $"{Lab}/{o.Id}/label-prints", PrintBody(o)),
            ("記録", $"{Lab}/{o.Id}/collections", CollectBody(o, o.E, UrineSpecimen)),
            ("無効", $"/api/lab-specimen-collections/{collection}/void", VoidBody(o, "unusable")),
            ("取り違え", $"{Lab}/{o.Id}/specimen-mixups", MixupBody(o, Blood, collection)),
        ];
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    public async Task SC13_only_physicians_and_nurses_can_use_the_five_endpoints()
    {
        var x = await ScSetupAsync();
        Role[][] refused = [[Role.Clerk], [Role.Dietitian], [Role.Admin], [Role.Clerk, Role.Dietitian, Role.Admin]];
        var calls = await CallsAsync(x);
        for (var i = 0; i < refused.Length; i++)
        {
            var (browser, _) = await LoginStaffAsync(x.S.Tenant, $"test-user-{70 + i}", $"架空 職員{70 + i}", refused[i]);
            foreach (var (name, path, body) in calls)
            {
                var (rows, audits) = (await ScRowsAsync(x), await ScAuditsAsync(x));
                using var response = await browser.PostAsync(path, body.DeepClone());
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{name}：{string.Join("+", refused[i])} が {(int)response.StatusCode}");
                Assert.Equal((rows, audits), (await ScRowsAsync(x), await ScAuditsAsync(x)));
                AssertNoPatientData(await response.Content.ReadAsStringAsync(Ct));
            }
        }

        Assert.Equal(refused.Length * calls.Length, await CountAsync("SELECT count(*) FROM access.authorization_denial"));

        // 未認証は 401、偽造リクエスト対策の印がなければ 400
        foreach (var (name, path, body) in calls)
        {
            var visitor = NewBrowser();
            await visitor.VisitAsync(); // 偽造リクエスト対策の印は持っている
            using var anonymous = await visitor.PostAsync(path, body.DeepClone());
            Assert.True(anonymous.StatusCode == HttpStatusCode.Unauthorized, $"{name}：未認証が {(int)anonymous.StatusCode}");
            using var forged = await x.Nurse.SendAsync(HttpMethod.Post, path, body.DeepClone(), withAntiforgery: false);
            Assert.True(forged.StatusCode == HttpStatusCode.BadRequest, $"{name}：偽造リクエスト対策の印なしが {(int)forged.StatusCode}");
        }

        Assert.Equal(new ScRows(1, 0, 0), await ScRowsAsync(x));

        // 対照：医師と看護師は5つとも通る
        foreach (var (browser, set) in new[] { (x.Nurse, calls), (x.Doctor, await CallsAsync(x)) })
            foreach (var (name, path, body) in set)
            {
                using var response = await browser.PostAsync(path, body.DeepClone());
                // 「無効」の後の「取り違え」は、無効にした採取を指すので通る
                Assert.True(response.IsSuccessStatusCode, $"{name}：{(int)response.StatusCode}");
            }
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task SC13_when_a_reason_to_open_the_patient_is_needed_nothing_is_written_or_told_without_it()
    {
        var x = await ScSetupAsync();
        var collection = await CollectOneAsync(x.Nurse, x.O1);
        var cancelled = await OrderAsync(x, x.P1, x.E1);
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(x.Doctor, cancelled.Id, x.P1, x.E1, cancelled.Version)).StatusCode);
        await AgeSpecimensAsync(x, 1); // 今日の受付がない患者になる
        await EnableAccessReasonRequiredAsync(x.S.Tenant);

        const string Reason = "result_followup";
        var calls = new (string Name, Func<JsonObject> Body, Func<JsonObject, Task<HttpResponseMessage>> Send, HttpStatusCode WithReason)[]
        {
            ("無効", () => VoidBody(x.O1, "unusable"), b => VoidAsync(x.Nurse, collection, b), HttpStatusCode.OK),
            ("取り違え", () => MixupBody(x.O1, UrineSpecimen, null), b => MixupAsync(x.Nurse, x.O1.Id, b), HttpStatusCode.Created),
            ("記録", () => CollectBody(x.O1, x.E1, UrineSpecimen), b => CollectAsync(x.Nurse, x.O1.Id, b), Conflict), // 理由があっても、昨日の受付には記録できない
            ("印刷", () => PrintBody(x.O1), b => PrintAsync(x.Nurse, x.O1.Id, b), Conflict),
        };
        foreach (var (name, body, send, _) in calls)
        {
            var raw = await AssertNothingWrittenAsync(x, () => send(body()), HttpStatusCode.Forbidden, "access-reason-required");
            Assert.False(raw.Contains(x.O1.Number, StringComparison.Ordinal), name);
            AssertNoPatientData(raw);
        }

        // 番号で探す：理由なしなら、ある番号も、取消した指示の番号も、別の患者の番号も、どこにもない番号も同じ 403（取消したかどうかも患者の情報。4節の初め）
        foreach (var number in new[] { x.O1.Number, cancelled.Number, N.TextOfBody(9999), x.O2.Number })
            await AssertProblemAsync(await FindAsync(x.Nurse, x.E1, number), HttpStatusCode.Forbidden, "access-reason-required");
        Assert.Equal(0, await CountAuditAsync(x.S.Tenant, "lab_order.number_checked", null));

        Assert.Equal(x.O1.Id, (string)(await OkJsonAsync(await FindAsync(x.Nurse, x.E1, x.O1.Number, Reason)))["order"]!["labOrderId"]!);
        await AssertProblemAsync(await FindAsync(x.Nurse, x.E1, cancelled.Number, Reason), Conflict, "lab-order-not-current");
        foreach (var (name, body, send, withReason) in calls)
        {
            using var response = await send(With(body(), "accessReason", Reason));
            Assert.True(response.StatusCode == withReason, $"{name}：理由つきが {(int)response.StatusCode}");
        }

        Assert.Equal(new ScRows(1, 1, 1), await ScRowsAsync(x));
    }

    /// <summary>監査に残せないときは、書き込みも番号の答えも返さない（閲覧・操作の記録のない読み書きを作らない）。</summary>
    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task SC13_nothing_is_written_or_returned_when_the_audit_cannot_be_recorded()
    {
        var x = await ScSetupAsync();
        var calls = await CallsAsync(x);
        var rows = await ScRowsAsync(x);
        await using (await HoldAuditLockAsync(x.S.Tenant))
            foreach (var (name, path, body) in calls)
            {
                using var response = await x.Nurse.PostAsync(path, body.DeepClone());
                Assert.True((int)response.StatusCode == 503, $"{name}：{(int)response.StatusCode}");
                AssertNoPatientData(await response.Content.ReadAsStringAsync(Ct));
            }

        Assert.Equal(rows, await ScRowsAsync(x));
    }
}
