using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Modules.Access;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の記録の口の、職種の総当たり（#929、NG-4 の「権限の設定をどう変えても」。設計メモ docs/specs/nutrition-records.md 7・8節・11.1、REQ-701）。
/// 操作（Operation）と職種の組は、探り口を使う REQ-701 の総当たり（<see cref="Req701Table"/>）が確かめている。ここでは本物の口を、中身の正しい本文と実在する記録・依頼の ID で呼び、
/// 職種の組み合わせ（管理栄養士を含まない16通りのすべて）と権限の設定の状態を総当たりする。口の一覧はアプリの登録と照らすので、口を足して一覧に足さなければ落ちる。
/// </summary>
[Trait("Issue", "929")]
public sealed partial class Issue929NutritionPermissionMatrixTests : Issue538NutritionRecordTestBase
{
    private const string Write = "record.nutrition.write";
    private const string View = "record.nutrition.write.view";

    /// <summary>口（方法と道）と、その口が求める操作。設計メモ 7.1〜7.3・7.6 と、依頼メモ 7.6（一覧・依頼を開く・受け付け）。</summary>
    private static readonly IReadOnlyDictionary<string, string> Routes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["POST api/encounters/{}/nutrition-records"] = Write,
        ["GET api/encounters/{}/nutrition-records"] = View,
        ["PUT api/nutrition-records/{}/draft"] = Write,
        ["POST api/nutrition-records/{}/finalize"] = Write,
        ["POST api/nutrition-records/{}/corrections"] = Write,
        ["POST api/nutrition-records/{}/void"] = Write,
        ["POST api/nutrition-records/{}/discard"] = Write,
        ["GET api/nutrition-records/unread"] = View,
        ["GET api/nutrition-records/unread/count"] = View,
        ["POST api/nutrition-records/{}/reads"] = View,
        ["POST api/nutrition-records/{}/void-acknowledgements"] = View,
        ["GET api/patients/{}/nutrition-requests/linkable"] = Write,
        ["POST api/nutrition-requests/{}/cancellation-acknowledgements"] = Write,
        ["GET api/nutrition-worklist"] = View,
        ["GET api/nutrition-requests/{}"] = View,
        ["POST api/nutrition-requests/{}/accept"] = Write,
    };

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex Placeholder();

    /// <summary>
    /// 栄養指導の記録の操作だけを求める口と、道の名前が栄養指導の記録の口であるものを、アプリの登録から集めて <see cref="Routes"/> と照らす。
    /// 口を足した・求める操作を変えた・認可を付け忘れたときに落ちる（下の総当たりの対象が黙って減らない）。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-518")]
    public void NG4_HZ518_the_routes_that_ask_for_the_nutrition_record_operations_are_exactly_the_ones_in_the_matrix()
    {
        var actual = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var endpoint in Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var path = Placeholder().Replace((endpoint.RoutePattern.RawText ?? "").Trim('/'), "{}");
            if (path.StartsWith("api/test-probe/", StringComparison.Ordinal)) continue; // 権限の試験の部品が足す探り口（製品にない）
            var operations = endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>()
                .SelectMany(p => p.Requirements).OfType<OperationRequirement>().Where(r => r.Operations.Count == 1).Select(r => r.Operation.Id).ToList();
            var named = path.Contains("nutrition-records", StringComparison.Ordinal) || path.Contains("nutrition-requests/linkable", StringComparison.Ordinal)
                || path.Contains("cancellation-acknowledgements", StringComparison.Ordinal);
            if (!named && !operations.Any(o => o is Write or View)) continue;
            foreach (var method in endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["*"])
                actual.Add($"{method} {path} {string.Join("+", operations)}");
        }

        Assert.Equal(Routes.Select(r => $"{r.Key} {r.Value}").Order(StringComparer.Ordinal), actual);
    }

    /// <summary>権限の設定の定義（どれも値を変えられる）が、栄養指導の記録の操作に触れない。総当たりで試していない設定の値でも、この2つの操作は広がらないことの根拠。</summary>
    [Fact]
    [Trait("Req", "REQ-701")]
    public void NG4_no_permission_setting_can_widen_the_nutrition_record_operations()
    {
        Assert.NotEmpty(PermissionSettings.All);
        Assert.DoesNotContain(PermissionSettings.All, d => d.Operation.Id is Write or View);
    }

    /// <summary>管理栄養士を含まない職種の組み合わせのすべて（職種なしを含む16通り）。</summary>
    private static List<Role[]> WithoutDietitian()
    {
        Role[] others = [Role.Physician, Role.Nurse, Role.Clerk, Role.Admin];
        return Enumerable.Range(0, 1 << others.Length).Select(bits => others.Where((_, i) => (bits & (1 << i)) != 0).ToArray()).ToList();
    }

    private static bool MayView(Role[] roles) => roles.Contains(Role.Physician) || roles.Contains(Role.Nurse) || roles.Contains(Role.Dietitian);

    private static string NameOf(Role[] roles) => roles.Length == 0 ? "職種なし" : string.Join("+", roles.Select(RoleNames.Of));

    /// <summary>口ごとの呼び出し。本文と ID はすべて実在し、管理栄養士（c.Dietitian）が並びの順に送ればどれも通る（認可が抜ければ、書き込みまで進む）。</summary>
    private async Task<IReadOnlyList<(string Route, Func<Browser, Task<HttpResponseMessage>> Send)>> CallsAsync(NgCtx c)
    {
        var (q, _) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1);
        var (cancelled, cancelledVersion) = await AcceptedNrAsync(c.S.Physician, c.Dietitian, c.P1, c.E1, "架空の目的：受け付けた後に取消");
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(c.S.Physician, cancelled, c.P1, c.E1, cancelledVersion)).StatusCode);
        var (waiting, waitingVersion) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1, "架空の目的：まだ受け付けていない");

        var (toCorrect, toCorrectVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, q);
        var (toVoid, toVoidVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, q);
        var (voided, voidedVersion) = await FinalizedNgAsync(c.Dietitian, c.E1, c.P1, q);
        Assert.Equal(HttpStatusCode.OK, (await MarkReadAsync(c.S.Physician, voided, c.P1, voidedVersion)).StatusCode);
        await VoidNgOkAsync(c.Dietitian, voided, c.P1, c.E1, voidedVersion);
        var (draft, revision) = await CreateNgOkAsync(c.Dietitian, c.E1, c.P1, q);
        var second = await SameDayEncounterAsync(c.S, c.P1);
        var (toDiscard, toDiscardRevision) = await CreateNgOkAsync(c.Dietitian, second, c.P1, null);
        var third = await SameDayEncounterAsync(c.S, c.P1); // 誰の下書きもない受付
        var clinicalAt = await EncounterAcceptedAtAsync(c.E1);

        return
        [
            ("GET api/encounters/{}/nutrition-records", b => ListNgAsync(b, c.E1)),
            ("GET api/nutrition-records/unread", UnreadAsync),
            ("GET api/nutrition-records/unread/count", b => b.GetAsync($"{NRec}/unread/count")),
            ("GET api/nutrition-worklist", b => WorklistAsync(b)),
            ("GET api/nutrition-requests/{}", b => OpenNrAsync(b, q)),
            ("GET api/patients/{}/nutrition-requests/linkable", b => LinkableAsync(b, c.P1)),
            ("POST api/nutrition-records/{}/reads", b => MarkReadAsync(b, toCorrect, c.P1, toCorrectVersion)),
            ("POST api/nutrition-records/{}/void-acknowledgements", b => AckVoidAsync(b, voided, c.P1)),
            ("POST api/encounters/{}/nutrition-records", b => CreateNgAsync(b, third, c.P1, q)),
            ("PUT api/nutrition-records/{}/draft", b => SaveNgAsync(b, draft, NgSaveBody(c.P1, c.E1, revision, clinicalAt))),
            ("POST api/nutrition-records/{}/finalize", b => FinalizeNgAsync(b, draft, c.P1, c.E1, revision + 1)), // 上の保存の後の revision
            ("POST api/nutrition-records/{}/corrections", b => StartNgCorrectionAsync(b, toCorrect, c.P1, c.E1, toCorrectVersion)),
            ("POST api/nutrition-records/{}/void", b => VoidNgAsync(b, toVoid, c.P1, c.E1, toVoidVersion)),
            ("POST api/nutrition-records/{}/discard", b => DiscardNgAsync(b, toDiscard, c.P1, second, 1, 1, toDiscardRevision)),
            ("POST api/nutrition-requests/{}/cancellation-acknowledgements", b => AckCancellationAsync(b, cancelled, c.P1)),
            ("POST api/nutrition-requests/{}/accept", b => AcceptNrAsync(b, waiting, c.P1, waitingVersion)),
        ];
    }

    /// <summary>
    /// 職種の組と口の総当たり。操作を持たない組は、入口の認可で 403（記録の側の 403 not-requesting-physician でない）。見る操作を持つ組（医師・看護師を含む）は入口を通る。
    /// 何も書かれず、断った回数だけ拒否の記録が増える。<paramref name="settings"/> は権限の設定の状態：既定、API で候補の職種をすべて許す、DB に候補の外の値を直接書く。
    /// </summary>
    [Theory]
    [InlineData("default")]
    [InlineData("widened")]
    [InlineData("written_directly")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-518")]
    public async Task NG4_HZ518_no_combination_of_roles_without_the_operation_reaches_a_nutrition_record_route_under_any_state_of_the_permission_settings(string settings)
    {
        var c = await NgSetUpAsync();
        var calls = await CallsAsync(c);
        Assert.Equal(Routes.Keys.Order(StringComparer.Ordinal), calls.Select(x => x.Route).Order(StringComparer.Ordinal)); // 一覧の口をすべて呼ぶ
        await ApplySettingsAsync(c, settings);

        var before = await NgTablesFingerprintAsync(c.S.Tenant);
        var denials = await DenialsOfAsync(c.S.Tenant);
        var refused = 0;
        var n = 100;
        foreach (var roles in WithoutDietitian())
        {
            var (browser, _) = await LoginStaffAsync(c.S.Tenant, $"test-user-{++n}", $"試験 職員{n}", roles);
            foreach (var (route, send) in calls)
            {
                using var response = await send(browser);
                var body = await response.Content.ReadAsStringAsync(Ct);
                var because = $"{settings}：{NameOf(roles)} が {route} → {(int)response.StatusCode} {body}";
                var gate = response.StatusCode == HttpStatusCode.Forbidden && !body.Contains("not-requesting-physician", StringComparison.Ordinal);
                if (Routes[route] == View && MayView(roles))
                {
                    // 見る操作の入口は通る。読みは 200。既読・取消の確かめは、依頼した医師でないので記録の側が 403 not-requesting-physician で断る
                    Assert.False(gate, because);
                    if (route.StartsWith("GET", StringComparison.Ordinal)) Assert.True(response.StatusCode == HttpStatusCode.OK, because);
                }
                else
                {
                    Assert.True(gate, because);
                    refused++;
                }
            }
        }

        Assert.Equal(before, await NgTablesFingerprintAsync(c.S.Tenant));
        Assert.True(await DenialsOfAsync(c.S.Tenant) - denials >= refused, "断った回数だけ拒否の記録が残っていない");

        // 対照：同じ本文を、管理栄養士と（既読・取消の確かめは）依頼した医師が送ると、どの口も通る。上の 403 は本文や ID の誤りによるものではない
        foreach (var (route, send) in calls)
        {
            var allowed = route.EndsWith("/reads", StringComparison.Ordinal) || route.EndsWith("/void-acknowledgements", StringComparison.Ordinal) ? c.S.Physician : c.Dietitian;
            using var response = await send(allowed);
            Assert.True(response.IsSuccessStatusCode, $"対照：{route} が {(int)response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        }
    }

    private async Task ApplySettingsAsync(NgCtx c, string settings)
    {
        switch (settings)
        {
            case "widened":
                var (admin, _) = await StaffOfAsync(c.S.Tenant, Role.Admin, 90);
                var (approver, _) = await StaffOfAsync(c.S.Tenant, Role.Admin, 91);
                foreach (var definition in PermissionSettings.All)
                {
                    // 候補の職種をすべて許す（API が受け付ける最も広い値）
                    var names = new JsonArray(definition.CandidateRoles.Select(r => (JsonNode?)JsonValue.Create(r == StaffRole.Nurse ? "nurse" : r == StaffRole.Clerk ? "clerk" : throw new InvalidOperationException("候補の職種が増えた"))).ToArray());
                    await ChangePermissionSettingAsync(admin, approver, definition.Key, names);
                }

                break;
            case "written_directly":
                // API の検証を通らない値（候補の外の職種、別の操作の名前、設定のないキー）
                foreach (var definition in PermissionSettings.All)
                    await WritePermissionSettingDirectAsync(c.S.Tenant, definition.Key, """["physician","nurse","dietitian","clerk","admin"]""");
                await WritePermissionSettingDirectAsync(c.S.Tenant, "staff.nutrition_record_roles", """["physician","nurse","clerk","admin"]""");
                await WritePermissionSettingDirectAsync(c.S.Tenant, "record.nutrition.write", """["physician","nurse","clerk","admin"]""");
                await WritePermissionSettingDirectAsync(c.S.Tenant, "record.nutrition.write.view", """["clerk","admin"]""");
                break;
            default:
                Assert.Equal("default", settings);
                break;
        }
    }
}
