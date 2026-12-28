using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Access;

// 職員・権限の一覧と CSV、本人とほかの管理者への知らせ（#84 の実装E。docs/specs/staff-administration.md 6.5・9・10節、19節の SA-9・SA-50〜53、21節の E の行）の受入テストの共通部分。
// 実装より先に、実装者とは別に書いている（qa）。HTTP の API・DB の表・運用者のコマンドだけを通して確かめ、まだない型は使わない。
// 設計メモに名前がなくてここで置いた応答の形は、設計メモ 21.6節に書いた（違っていたら、試験とその節を一緒に直す）。
// 架空のデータだけを使う。

/// <summary>一覧・権限の一覧・知らせの API。</summary>
public static class StaffDirectoryApi
{
    public const string List = "/api/admin/staff";
    public const string Export = "/api/admin/staff/export";
    public const string Privileges = "/api/admin/privileges";
    public const string PrivilegesExport = "/api/admin/privileges/export";
    public const string Notices = "/api/auth/notices";
    public const string Ack = "/api/auth/notices/ack";
    public const string Count = "/api/auth/notices/count";

    /// <summary>管理者だけが読める4つの口（staff.read）。</summary>
    public static readonly string[] AdminPaths = [List, Export, Privileges, PrivilegesExport];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<string> TextAsync(Browser browser, string path)
    {
        using var response = await browser.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path} が {(int)response.StatusCode}：{text}");
        return text;
    }

    public static async Task<JsonObject> JsonAsync(Browser browser, string path) => JsonNode.Parse(await TextAsync(browser, path))!.AsObject();

    public static Task<JsonObject> ListAsync(Browser admin) => JsonAsync(admin, List);

    public static JsonObject Row(JsonObject list, string userId) => Assert.Single(list["staff"]!.AsArray(), s => (string?)s!["userId"] == userId)!.AsObject();

    public static JsonObject Row(JsonObject list, TestStaff staff) => Row(list, staff.User.UserId);

    public static async Task<JsonObject> RowAsync(Browser admin, TestStaff staff) => Row(await ListAsync(admin), staff);

    public static async Task<IReadOnlyList<Notice>> NoticesAsync(Browser browser) =>
        [.. (await JsonAsync(browser, Notices))["items"]!.AsArray().Select(i => new Notice(i!.AsObject()))];

    public static Task<HttpResponseMessage> AckAsync(Browser browser, params (string Kind, string Id)[] items) =>
        browser.PostAsync(Ack, new { items = items.Select(i => new { kind = i.Kind, id = i.Id }).ToArray() });

    public static async Task AckOkAsync(Browser browser, params (string Kind, string Id)[] items)
    {
        using var response = await AckAsync(browser, items);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"確かめた記録が {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>件数の口。<c>pendingApprovals</c> は、返っていなければ null。</summary>
    public static async Task<(int Unacknowledged, int? PendingApprovals)> CountAsync(Browser browser)
    {
        var json = await JsonAsync(browser, Count);
        return ((int)json["unacknowledged"]!, (int?)json["pendingApprovals"]);
    }

    public static string[] Names(JsonNode? array) => [.. array!.AsArray().Select(n => (string)n!).Order(StringComparer.Ordinal)];

    /// <summary>人の項目が、この人（利用者IDと氏名の両方）か。null の人は null と比べる。</summary>
    public static void AssertPerson(TestStaff? expected, JsonNode? actual, string what)
    {
        if (expected is null)
        {
            Assert.True(actual is null, $"{what}：いないはずの人が出ている");
            return;
        }

        Assert.True(actual is not null, $"{what}：人がない");
        Assert.Equal((expected.User.UserId, expected.User.DisplayName), ((string?)actual["userId"], (string?)actual["displayName"]));
    }
}

/// <summary>知らせの1件（設計メモ 21.6節の形）。</summary>
public sealed class Notice(JsonObject json)
{
    public const string Reset = "password_reset";
    public const string Factor = "second_factor_change";
    public const string Roles = "staff_role_change";
    public const string Usage = "user_usage_change";
    public const string Operator = "operator_account_action";
    public const string Permission = "permission_setting_change";
    public const string Policy = "approval_policy_change";

    /// <summary>認証の出来事のうち、運用者が取り込みの後に管理者を戻したもの（<see cref="Reissued"/>）だけが知らせに出る。</summary>
    public const string AuthEvent = "auth_event";
    public const string Reissued = "imported_admin.reissued";
    public const string Self = "self";
    public const string Admins = "admins";

    public JsonObject Json { get; } = json;

    public string Kind => (string)Json["kind"]!;

    public string Id => (string)Json["id"]!;

    public (string Kind, string Id) Key => (Kind, Id);

    public string? Action => (string?)Json["action"];

    public string Audience => (string)Json["audience"]!;

    public string ActorKind => (string)Json["actorKind"]!;

    public bool Acknowledged => (bool)Json["acknowledged"]!;

    public string? Reason => (string?)Json["reason"];

    public DateTimeOffset OccurredAt => Json["occurredAt"]!.GetValue<DateTimeOffset>();

    /// <summary>種類と、分かれるものは中身（利用状態の後の値、2つ目の要素の種類など）。並びを1度に照らすため。</summary>
    public string Label => Kind + (Action ?? (string?)Json["after"]?["usageStatus"]) switch { null => "", var detail => ":" + detail };
}

/// <summary>CSV の「できる操作」「できること」の値「言葉（符号）」。例：<c>職員を見る・CSVで保存する（staff.read）</c>。言葉そのものは画面設計担当が見直すので、形と符号だけを決める。</summary>
public static partial class OperationWords
{
    /// <summary>セッションの <c>permissions</c> に混ざる、画面の出し分けだけの印。操作ではない（<c>PermissionTable</c> にも <c>Operation.All</c> にもない）。</summary>
    public const string NotAnOperation = "access.admin";

    public static (string Words, string Code) Parse(string value)
    {
        var match = Shape().Match(value);
        Assert.True(match.Success, $"「言葉（符号）」の形でない：{value}");
        return (match.Groups["words"].Value, match.Groups["code"].Value);
    }

    /// <summary>「できる操作」の1つの値。<c>／</c> でつなぐ（言葉に <c>／</c> があると、分けた片方に符号がなくなって落ちる）。</summary>
    public static IReadOnlyList<(string Words, string Code)> ParseAll(string cell) => cell.Length == 0 ? [] : [.. cell.Split('／').Select(Parse)];

    /// <summary>言葉には、かなか漢字が要る（符号をそのまま言葉の所に置いたものは通さない）。</summary>
    [GeneratedRegex(@"^(?<words>(?=.*[\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}])\S(?:.*\S)?)（(?<code>[a-z][a-z0-9_]*(?:\.[a-z][a-z0-9_]*)+)）$")]
    private static partial Regex Shape();
}

/// <summary>CSV を、設計メモ 10.2 の形（BOM・すべての値が引用符の中・引用符は2つ重ねる）だけを受けて読む。外れていれば落とす。</summary>
public sealed class StrictCsv
{
    private StrictCsv(IReadOnlyList<IReadOnlyList<string>> records) => Records = records;

    public IReadOnlyList<IReadOnlyList<string>> Records { get; }

    /// <summary>「利用者ID」がある行が見出し。</summary>
    private int HeaderIndex => Records.Select((r, i) => (r, i)).First(x => x.r.Contains("利用者ID", StringComparer.Ordinal)).i;

    public IReadOnlyList<string> Header => Records[HeaderIndex];

    /// <summary>見出しの前の行（医療機関・出力した日時・出力した人）の値。</summary>
    public IReadOnlyList<string> Preamble => [.. Records.Take(HeaderIndex).SelectMany(r => r)];

    public IReadOnlyList<IReadOnlyDictionary<string, string>> Rows =>
    [
        .. Records.Skip(HeaderIndex + 1).Select(r =>
        {
            Assert.Equal(Header.Count, r.Count);
            return Header.Zip(r).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal);
        }),
    ];

    public IReadOnlyDictionary<string, string> RowOf(string userId) => Assert.Single(Rows, r => r["利用者ID"] == userId);

    public static async Task<StrictCsv> ReadAsync(Browser browser, string path)
    {
        using var response = await browser.GetAsync(path);
        var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path} が {(int)response.StatusCode}");
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.True(bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]), "BOM がない");
        return new StrictCsv(Parse(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, 3, bytes.Length - 3)));
    }

    private static List<IReadOnlyList<string>> Parse(string text)
    {
        var (records, record, i) = (new List<IReadOnlyList<string>>(), new List<string>(), 0);
        while (i < text.Length)
        {
            Assert.True(text[i] == '"', $"{records.Count + 1}行目の{record.Count + 1}つ目の値が、引用符で始まっていない");
            var value = new StringBuilder();
            for (i++; ; i++)
            {
                Assert.True(i < text.Length, "閉じていない引用符がある");
                if (text[i] != '"') value.Append(text[i]);
                else if (i + 1 < text.Length && text[i + 1] == '"') value.Append(text[i++]);
                else break;
            }

            record.Add(value.ToString());
            i++;
            if (i < text.Length && text[i] == ',')
            {
                i++;
                continue;
            }

            if (i < text.Length && text[i] == '\r') i++;
            Assert.True(i >= text.Length || text[i] == '\n', "引用符の外に値がある");
            i++;
            records.Add(record);
            record = [];
        }

        Assert.Empty(record);
        return records;
    }
}

/// <summary>一覧と知らせの試験の土台。</summary>
public abstract class Issue84DirectoryTestBase : Issue84RegistrationTestBase
{
    protected const string ListedAction = "staff.listed";
    protected const string ExportedAction = "staff.exported";

    /// <summary>管理者A・Bに、見るだけの管理者C と、対象になる医師・看護師がいる医療機関。</summary>
    protected sealed record Clinic(TestTenant Tenant, Browser A, TestStaff AStaff, Browser B, TestStaff BStaff, Browser C, TestStaff CStaff, TestStaff Doctor, TestStaff Nurse);

    protected async Task<Clinic> ClinicAsync(string code = "kakuu-84", string name = "架空八四医院")
    {
        var w = await TwoAdminsAsync(code, name);
        var (c, cStaff) = await LoggedInAsync(w.Tenant, "test-admin-03", Role.Admin);
        var doctor = await CreateStaffAsync(w.Tenant, "test-doctor-01", "架空 医師一", Role.Physician);
        return new Clinic(w.Tenant, w.A, w.AStaff, w.B, w.BStaff, c, cStaff, doctor, await NurseAsync(w.Tenant));
    }

    protected static Task<JsonObject> ListAsync(Browser admin) => StaffDirectoryApi.ListAsync(admin);

    /// <summary>仮のパスワードの人が、自分のパスワードに変えて入る。</summary>
    protected async Task<Browser> LoginAfterResetAsync(TestUser user) => (await FirstLoginOkAsync(user)).Browser;

    /// <summary>自分で承認できる職種の変更（兼務の医療機関）を行い、200 で変わったことを確かめる。</summary>
    protected async Task ChangeRolesAloneAsync(Browser admin, TestStaff target, params Role[] roles)
    {
        using var response = await PutRolesNowAsync(admin, target, roles);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"自分で承認できるはずの変更が {(int)response.StatusCode}");
    }

    /// <summary>パスワードの誤りを続けて、ロックさせる（既定は5回で30分）。</summary>
    protected async Task LockByFailuresAsync(TestUser user)
    {
        for (var i = 0; i < 5; i++)
        {
            Clock.Advance(TimeSpan.FromSeconds(1));
            using var wrong = await NewBrowser().LoginAsync(user, Clock.GetUtcNow(), password: Wrong);
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await TryLoginAsync(user)).Status);
    }

    protected async Task<long> NoticeAcksAsync(TestTenant tenant) =>
        (long)(await StaffUsage.ScalarAsync(Root, "SELECT count(*) FROM access.user_notice_ack WHERE tenant_id = @t", ("t", tenant.Id)))!;
}
