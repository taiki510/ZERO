using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

/// <summary>患者番号の門（docs/specs/db-backup-restore.md 6.3、#1643 の architect の確かめの 5・6）。別の患者に同じ番号が付くことを防ぐ。</summary>
public sealed class Issue1643PatientNumberDoorTests : RecoveryTestBase
{
    private const string StatusPath = "/api/patients/registration-status";

    /// <summary>1人目の番号の本体に足す余り（6.3）。</summary>
    private const long Margin = 1000;

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Status", "Pending")]
    public async Task BR11_numbers_given_after_T_are_never_given_to_another_patient_even_when_the_same_or_an_older_generation_is_restored_again()
    {
        var original = await InitialSiteAsync();
        var busy = await original.CreateClinicAsync();
        var quiet = await original.CreateClinicAsync("kakuu-44", "架空四四医院"); // T の時点で、患者が0人の医療機関
        var given = new Dictionary<string, List<string>> { [busy.Tenant.Code] = [], [quiet.Tenant.Code] = [] };
        var clerk = await original.LoginOkAsync(busy.Clerk.User);
        given[busy.Tenant.Code].Add(await RecoveryDoors.RegisterOkAsync(clerk, 1));
        var older = await DumpAsync(original);
        given[busy.Tenant.Code].Add(await RecoveryDoors.RegisterOkAsync(clerk, 2));
        var generation = await DumpAsync(original);
        // T の後に渡した番号（写しには残らない）
        given[busy.Tenant.Code].Add(await RecoveryDoors.RegisterOkAsync(clerk, 3));
        given[quiet.Tenant.Code].Add(await RecoveryDoors.RegisterOkAsync(await original.LoginOkAsync(quiet.Clerk.User), 1));

        var person = 10;
        foreach (var (from, what) in new[] { (generation, "1回目の復旧"), (generation, "同じ世代から戻し直した"), (older, "1つ前の世代から戻し直した") })
        {
            var site = await RestoredSiteAsync(from);
            var t = RecoveryOperator.SomeT();
            await RecoveryOperator.BeginOkAsync(site, t);
            foreach (var clinic in new[] { busy, quiet })
            {
                var numbers = given[clinic.Tenant.Code];
                await RecoveryOperator.RecoverAdminOkAsync(site, clinic.Admin);
                await RecoveryOperator.OpenOkAsync(site, clinic.Tenant, t);
                var browser = await site.LoginOkAsync(clinic.Clerk.User);
                await AssertRefusedAsync(site, clinic.Tenant, browser, person, what);

                // 診察券の控えは最初の環境のもの、前に戻した環境の番号は、その環境で最後に渡したもの
                var firstEnvironment = clinic == busy ? numbers[2] : numbers[0];
                var previous = numbers[^1] == firstEnvironment ? RecoveryOperator.None : numbers[^1];
                await RecoveryOperator.ConfirmOkAsync(site, clinic.Tenant, firstEnvironment, previous: previous);

                var number = await RecoveryDoors.RegisterOkAsync(browser, person++);
                Assert.DoesNotContain(number, numbers);
                Assert.True(RecoveryOperator.BodyOf(number) > numbers.Max(RecoveryOperator.BodyOf), $"{what}（{clinic.Tenant.Code}）：前に渡した番号より大きくない");
                numbers.Add(number);
                numbers.Add(await RecoveryDoors.RegisterOkAsync(browser, person++));
                Assert.Equal(numbers.Count, numbers.Distinct().Count());
            }
        }
    }

    [Theory]
    [InlineData(50, 40, 30)] // 診察券が最も大きい
    [InlineData(40, 50, 30)] // T の後に刷った紙が最も大きい
    [InlineData(30, 40, 50)] // 前に戻した環境が最も大きい
    [InlineData(1, 2, 3)] // どの答えも、戻した DB の本体より小さい
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task The_new_start_is_the_largest_of_the_restored_counter_and_the_three_answers_plus_the_margin_and_is_recorded(long card, long paper, long previous)
    {
        var (site, clinic, clerk) = await OpenStaffOnlyAsync(patients: 5);
        var last = await site.LastBodyAsync(clinic.Tenant);
        long[] answers = [.. new[] { card, paper, previous }.Select(a => card == 1 ? a : last + a)];
        var expected = Math.Max(last, answers.Max()) + Margin;
        var audit = await site.SystemAuditRowsAsync(clinic.Tenant);

        var output = await RecoveryOperator.ConfirmOkAsync(
            site, clinic.Tenant, RecoveryOperator.NumberOf(answers[0]), RecoveryOperator.NumberOf(answers[1]), RecoveryOperator.NumberOf(answers[2]));

        Assert.Equal(expected, await site.LastBodyAsync(clinic.Tenant));
        Assert.Contains(expected.ToString(CultureInfo.InvariantCulture), output, StringComparison.Ordinal); // 控えるよう促す
        Assert.Equal(expected + 1, RecoveryOperator.BodyOf(await RecoveryDoors.RegisterOkAsync(clerk, 20)));
        Assert.Equal(audit + 1, await site.SystemAuditRowsAsync(clinic.Tenant));

        // 番号が飛んだ理由：前の本体・3つの答え・新しい本体・確かめた人
        var row = JsonNode.Parse((string)(await site.ScalarAsync("SELECT to_jsonb(r)::text FROM patients.patient_number_recovery r WHERE tenant_id = @t", ("t", clinic.Tenant.Id)))!)!.AsObject();
        var values = row.Select(c => c.Value?.ToString() ?? "").ToList();
        foreach (var value in new[] { last, expected }.Select(v => v.ToString(CultureInfo.InvariantCulture))) Assert.Contains(value, values);
        foreach (var answer in answers) Assert.True(values.Contains(answer.ToString(CultureInfo.InvariantCulture)) || values.Contains(RecoveryOperator.NumberOf(answer)), $"答え {answer} が行にない");
        Assert.Contains(RecoveryOperator.By, values);
    }

    [Theory]
    [InlineData("wrong-check-digit-card")]
    [InlineData("wrong-check-digit-paper")]
    [InlineData("wrong-check-digit-previous")]
    [InlineData("not-a-number")]
    [InlineData("blank")]
    [InlineData("missing")]
    [InlineData("all-none-with-patients")]
    [InlineData("far-without-retype")]
    [InlineData("far-with-another-retype")]
    [InlineData("another-clinic-code")]
    [Trait("Issue", "1643")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Status", "Pending")]
    public async Task BR11_an_answer_that_cannot_be_right_is_refused_and_neither_the_counter_nor_the_door_moves(string mistake)
    {
        var (site, clinic, clerk) = await OpenStaffOnlyAsync(patients: 2);
        var last = await site.LastBodyAsync(clinic.Tenant);
        var right = RecoveryOperator.NumberOf(last + 5);
        var wrong = RecoveryOperator.WithWrongCheckDigit(right);
        var far = RecoveryOperator.NumberOf(last + 100_001);
        var before = await site.SnapshotAsync(clinic.Tenant);

        var (exit, _) = mistake switch
        {
            "wrong-check-digit-card" => await RecoveryOperator.ConfirmAsync(site, clinic.Tenant, wrong, right, right),
            "wrong-check-digit-paper" => await RecoveryOperator.ConfirmAsync(site, clinic.Tenant, right, wrong, right),
            "wrong-check-digit-previous" => await RecoveryOperator.ConfirmAsync(site, clinic.Tenant, right, right, wrong),
            "not-a-number" => await RecoveryOperator.ConfirmAsync(site, clinic.Tenant, "たぶん50番くらい"),
            "blank" => await RecoveryOperator.ConfirmAsync(site, clinic.Tenant, right, paper: ""),
            "missing" => await site.RunAsync(right + "\n", RecoveryOperator.ConfirmNumber, clinic.Tenant.Code, "--by", RecoveryOperator.By),
            "all-none-with-patients" => await RecoveryOperator.ConfirmAsync(site, clinic.Tenant, RecoveryOperator.None),
            "far-without-retype" => await RecoveryOperator.ConfirmAsync(site, clinic.Tenant, far),
            "far-with-another-retype" => await RecoveryOperator.ConfirmAsync(site, clinic.Tenant, far + "\n" + RecoveryOperator.NumberOf(last + 100_002)),
            "another-clinic-code" => await RecoveryOperator.ConfirmAsync(site, clinic.Tenant with { Code = "kakuu-99" }, right),
            _ => throw new ArgumentOutOfRangeException(nameof(mistake), mistake, null),
        };

        Assert.NotEqual(0, exit);
        Assert.Equal(before, await site.SnapshotAsync(clinic.Tenant));
        await AssertRefusedAsync(site, clinic.Tenant, clerk, 30, mistake);
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task An_answer_far_above_the_counter_is_accepted_when_the_same_number_is_typed_again()
    {
        var (site, clinic, _) = await OpenStaffOnlyAsync(patients: 1);
        var far = await site.LastBodyAsync(clinic.Tenant) + 100_001;

        await RecoveryOperator.ConfirmOkAsync(site, clinic.Tenant, RecoveryOperator.NumberOf(far) + "\n" + RecoveryOperator.NumberOf(far));

        Assert.Equal(far + Margin, await site.LastBodyAsync(clinic.Tenant));
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task Three_times_none_is_accepted_only_when_the_restored_database_has_no_patient_and_then_numbers_start_above_the_margin()
    {
        var (site, clinic, clerk) = await OpenStaffOnlyAsync(patients: 0);
        await AssertRefusedAsync(site, clinic.Tenant, clerk, 1, "患者が0人でも、確かめの前は登録できない");

        await RecoveryOperator.ConfirmOkAsync(site, clinic.Tenant, RecoveryOperator.None);

        Assert.True(RecoveryOperator.BodyOf(await RecoveryDoors.RegisterOkAsync(clerk, 1)) > Margin);
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task While_closed_a_registration_already_done_answers_200_bad_input_400_and_everything_else_409_without_candidates()
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var done = Guid.NewGuid();
        var number = await RecoveryDoors.RegisterOkAsync(await site.LoginOkAsync(clinic.Clerk.User), 1, done);
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        await RecoveryOperator.RecoverAdminOkAsync(site, clinic.Admin);
        await RecoveryOperator.OpenOkAsync(site, clinic.Tenant, t);
        var clerk = await site.LoginOkAsync(clinic.Clerk.User);
        var before = (await site.PatientsAsync(clinic.Tenant), await site.LastBodyAsync(clinic.Tenant));

        // もう登録済みの要求の送り直しは、門より先に、前の結果を返す
        var (again, body) = await RecoveryDoors.RegisterAsync(clerk, 1, done);
        Assert.Equal(HttpStatusCode.OK, again);
        Assert.Equal(number, (string?)JsonNode.Parse(body)!["patientNumber"]);

        // 同じカナ・生年月日の患者がいる新しい登録は、候補を返さずに断る。「別人」として登録する求めも同じ
        foreach (var decision in new JsonObject?[] { null, new() { ["kind"] = "register_as_distinct", ["candidatePatientIds"] = new JsonArray((string)JsonNode.Parse(body)!["patientId"]!) } })
        {
            var (status, text) = await RecoveryDoors.RegisterAsync(clerk, 1, decision: decision);
            AssertNotConfirmed(status, text, "候補がいる登録");
            Assert.DoesNotContain("太郎", text, StringComparison.Ordinal);
            Assert.DoesNotContain("candidates", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(number, text, StringComparison.Ordinal);
        }

        // 入力の誤りは、今までどおり 400
        using (var bad = await clerk.PostAsync("/api/patients", new { requestId = Guid.NewGuid().ToString(), name = "", nameKana = "", birthDate = "x", sex = "male" })) Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        // 2回続けて送っても、どちらも断られ、連番は進まない
        var twice = Guid.NewGuid();
        for (var i = 0; i < 2; i++)
        {
            var (status, text) = await RecoveryDoors.RegisterAsync(clerk, 2, twice);
            AssertNotConfirmed(status, text, "同じ要求を2回");
        }

        Assert.Equal(before, (await site.PatientsAsync(clinic.Tenant), await site.LastBodyAsync(clinic.Tenant)));

        // 門が開けば、断られた要求をそのまま送り直して登録できる（画面の E-8）
        await RecoveryOperator.ConfirmOkAsync(site, clinic.Tenant, number);
        var (created, _) = await RecoveryDoors.RegisterAsync(clerk, 2, twice);
        Assert.Equal(HttpStatusCode.Created, created);
    }

    [Fact]
    [Trait("Issue", "1643")]
    [Trait("Status", "Pending")]
    public async Task Registration_status_tells_whether_this_clinic_accepts_new_patients_to_people_who_may_register_and_leaves_no_audit_row()
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        var other = await site.CreateClinicAsync("kakuu-44", "架空四四医院");
        var dietitian = await site.CreateStaffAsync(clinic.Tenant, "test-diet-01", "試験 栄養一", Role.Dietitian);
        Assert.True(await AcceptingAsync(await site.LoginOkAsync(clinic.Clerk.User)));
        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        foreach (var c in new[] { clinic, other })
        {
            await RecoveryOperator.RecoverAdminOkAsync(site, c.Admin);
            await RecoveryOperator.OpenOkAsync(site, c.Tenant, t);
        }

        var (clerk, theirs) = (await site.LoginOkAsync(clinic.Clerk.User), await site.LoginOkAsync(other.Clerk.User));
        var doctor = await site.LoginOkAsync(clinic.Physician.User);
        var audit = await site.CountAsync("SELECT count(*) FROM audit.audit_entry");
        foreach (var browser in new[] { clerk, theirs, doctor }) Assert.False(await AcceptingAsync(browser));
        Assert.Equal(audit, await site.CountAsync("SELECT count(*) FROM audit.audit_entry"));

        using (var forbidden = await (await site.LoginOkAsync(dietitian.User)).GetAsync(StatusPath)) Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode); // patient.register がない
        using (var nobody = await site.NewBrowser().GetAsync(StatusPath)) Assert.Equal(HttpStatusCode.Unauthorized, nobody.StatusCode);

        await RecoveryOperator.ConfirmOkAsync(site, clinic.Tenant, RecoveryOperator.None);
        Assert.True(await AcceptingAsync(clerk));
        Assert.False(await AcceptingAsync(theirs)); // 隣の医療機関の確かめでは開かない
        await AssertRefusedAsync(site, other.Tenant, theirs, 1, "隣の医療機関の確かめの後");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1643)]
    [Trait("Issue", "1643")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Status", "Pending")]
    public async Task Whatever_the_order_of_registering_restoring_and_confirming_no_number_is_given_to_two_patients(int seed)
    {
        // 主な防御なので、操作の順番を乱数（種を固定）で入れ替える（design-and-verification.md 3.5）。
        // 紙の控え（これまでに渡した番号のすべて）は、DB の外に残る。医療機関は2つで、番号は医療機関ごとに数える。
        var random = new Random(seed);
        var site = await InitialSiteAsync();
        Clinic[] clinics = [await site.CreateClinicAsync(), await site.CreateClinicAsync("kakuu-44", "架空四四医院")];
        var given = clinics.ToDictionary(c => c.Tenant.Code, _ => new List<string>());
        var open = clinics.ToDictionary(c => c.Tenant.Code, _ => true);
        var browsers = new Dictionary<string, Browser>();
        foreach (var c in clinics) browsers[c.Tenant.Code] = await site.LoginOkAsync(c.Clerk.User);
        List<Generation> generations = [await DumpAsync(site)];
        var done = new Dictionary<string, int>();
        var steps = new List<string>();
        var person = 1;

        // 決まった最初の並び（戻す → 断られる → 確かめる → 登録 → 同じ世代から戻し直す → 確かめる → 登録）の後に、乱数の並びを続ける。
        var script = new Queue<string>(["register", "restore", "register", "confirm", "register", "restore", "confirm", "register"]);
        for (var i = 0; i < 22; i++)
        {
            var step = script.Count > 0 ? script.Dequeue() : random.Next(10) switch { < 5 => "register", < 7 => "confirm", < 8 => "dump", _ => "restore" };
            foreach (var clinic in step is "register" or "confirm" ? (script.Count > 0 || i < 8 ? clinics : [clinics[random.Next(2)]]) : [clinics[0]])
            {
                var code = clinic.Tenant.Code;
                steps.Add($"{step}:{code}");
                var trace = $"種 {seed}、操作の列 {string.Join(" → ", steps)}";
                switch (step)
                {
                    case "register":
                        var (status, body) = await RecoveryDoors.RegisterAsync(browsers[code], person++);
                        if (!open[code])
                        {
                            Assert.True(status == HttpStatusCode.Conflict, $"確かめの前に登録できた（{(int)status}）。{trace}");
                            Count("refused");
                            break;
                        }

                        Assert.True(status == HttpStatusCode.Created, $"登録できない（{(int)status}）。{trace}");
                        var number = (string)JsonNode.Parse(body)!["patientNumber"]!;
                        Assert.False(given[code].Contains(number), $"前に渡した番号を、別の患者に付けた。{trace}");
                        given[code].Add(number);
                        Count("registered");
                        break;
                    case "confirm":
                        if (open[code]) break;
                        var highest = given[code].Count == 0 ? RecoveryOperator.None : given[code].MaxBy(RecoveryOperator.BodyOf)!;
                        var (exit, output) = await RecoveryOperator.ConfirmAsync(site, clinic.Tenant, highest);
                        Assert.True(exit == 0, $"確かめが {exit} で終わった：{output}。{trace}");
                        open[code] = true;
                        Count("confirmed");
                        break;
                    case "dump":
                        generations.Add(await DumpAsync(site));
                        Count("dumped");
                        break;
                    case "restore":
                        site = await RestoredSiteAsync(generations[random.Next(generations.Count)]);
                        var t = RecoveryOperator.SomeT();
                        await RecoveryOperator.BeginOkAsync(site, t);
                        foreach (var c in clinics)
                        {
                            await RecoveryOperator.RecoverAdminOkAsync(site, c.Admin);
                            await RecoveryOperator.OpenOkAsync(site, c.Tenant, t);
                            browsers[c.Tenant.Code] = await site.LoginOkAsync(c.Clerk.User);
                            open[c.Tenant.Code] = false;
                        }

                        Count("restored");
                        break;
                    default:
                        throw new InvalidOperationException(step);
                }
            }
        }

        foreach (var what in new[] { "registered", "refused", "confirmed", "restored" }) Assert.True(done.GetValueOrDefault(what) >= 2, $"{what} が2回以上起きていない（種 {seed}）");

        void Count(string what) => done[what] = done.GetValueOrDefault(what) + 1;
    }

    /// <summary>職員の門だけを開けた、戻した環境。</summary>
    private async Task<(RecoverySite Site, Clinic Clinic, Browser Clerk)> OpenStaffOnlyAsync(int patients)
    {
        var site = await InitialSiteAsync();
        var clinic = await site.CreateClinicAsync();
        if (patients > 0)
        {
            var before = await site.LoginOkAsync(clinic.Clerk.User);
            for (var i = 1; i <= patients; i++) await RecoveryDoors.RegisterOkAsync(before, i);
        }

        var t = RecoveryOperator.SomeT();
        await RecoveryOperator.BeginOkAsync(site, t);
        await RecoveryOperator.RecoverAdminOkAsync(site, clinic.Admin);
        await RecoveryOperator.OpenOkAsync(site, clinic.Tenant, t);
        return (site, clinic, await site.LoginOkAsync(clinic.Clerk.User));
    }

    private static async Task AssertRefusedAsync(RecoverySite site, TestTenant tenant, Browser browser, int person, string because)
    {
        var before = (await site.PatientsAsync(tenant), await site.LastBodyAsync(tenant));
        var (status, body) = await RecoveryDoors.RegisterAsync(browser, person);
        AssertNotConfirmed(status, body, because);
        Assert.Equal(before, (await site.PatientsAsync(tenant), await site.LastBodyAsync(tenant)));
    }

    private static void AssertNotConfirmed(HttpStatusCode status, string body, string because) =>
        Assert.True(status == HttpStatusCode.Conflict && RecoveryDoors.TypeOf(body).EndsWith(":" + RecoveryOperator.NumberNotConfirmed, StringComparison.Ordinal),
            $"{because}：409 {RecoveryOperator.NumberNotConfirmed} のはずが {(int)status}：{body}");

    private static async Task<bool> AcceptingAsync(Browser browser)
    {
        using var response = await browser.GetAsync(StatusPath);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{StatusPath} が {(int)response.StatusCode}：{text}");
        return (bool)JsonNode.Parse(text)!["accepting"]!;
    }
}
