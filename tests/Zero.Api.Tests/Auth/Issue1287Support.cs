using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// 画面の利用者とセッションの利用者の照合（#1287、docs/specs/session-user-match.md 3節、ADR-0067）の受入試験が共有する部品。実装より先に qa が、実装者とは独立に書いた。
/// 応答は HTTP の形（状態と type）だけ、書き込みは DB の全部の表の中身で見る（どの表に書くかを試験が知らなくても、増えた・変わったを見つける）。
/// </summary>
internal static class ScreenUserMatch
{
    public const string Mismatch = "urn:zero:problem:session-user-mismatch";
    public const string Required = "urn:zero:problem:screen-user-required";

    /// <summary>画面の申告の値（3.1）。</summary>
    public static string ClaimOf(TestUser user) => $"{user.Tenant.Code}/{user.UserId}";

    /// <summary>応答の状態と type を「401 urn:…」の形で。type がなければ状態だけ。</summary>
    public static async Task<string> AnswerAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        string? type = null;
        try
        {
            type = (JsonNode.Parse(text) as JsonObject)?["type"]?.GetValue<string>();
        }
        catch (JsonException)
        {
            // 本文が JSON でない（空の本文、画像など）：type はない
        }

        // 標準の問題の種類（RFC の URL）は「type なし」と同じに扱う。画面が見分けるのは urn:zero: で始まるものだけ（3.2 の表）。
        return type?.StartsWith("urn:zero:", StringComparison.Ordinal) == true ? $"{(int)response.StatusCode} {type}" : $"{(int)response.StatusCode}";
    }

    public static readonly string MismatchAnswer = $"401 {Mismatch}";
    public static readonly string RequiredAnswer = $"400 {Required}";

    /// <summary>照合で断られたこと。セッションの Cookie を消す・替える指示が付いていないことも見る（3.2：後の利用者のセッションは正しいもの）。</summary>
    public static async Task AssertMismatchAsync(HttpResponseMessage response, string what)
    {
        Assert.True(await AnswerAsync(response) == MismatchAnswer, $"{what}：{MismatchAnswer} のはずが {await AnswerAsync(response)}");
        AssertSessionCookieUntouched(response, what);
    }

    public static void AssertSessionCookieUntouched(HttpResponseMessage response, string what)
    {
        var cookies = response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];
        Assert.True(!cookies.Any(c => c.StartsWith(AuthApi.SessionCookie + "=", StringComparison.Ordinal)), $"{what}：断った応答が、セッションの Cookie を消した・替えた");
    }

    /// <summary>
    /// DB の全部の表の、行の数と中身の要約値。業務の行・監査ログ・拒否の記録・認証の出来事・セッション（無操作の時刻を含む）のどれが変わっても値が変わる。
    /// 管理用の接続で読む（行単位のセキュリティを越える）。背後で動く処理は試験のアプリでは止めてある（ZeroApiFactory）。
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string>> DatabaseStateAsync(TestDatabase database)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(database.AdminConnectionString);
        await connection.OpenAsync(ct);
        var tables = new List<string>();
        await using (var list = new NpgsqlCommand("SELECT format('%I.%I', schemaname, tablename) FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema') ORDER BY 1", connection))
        await using (var reader = await list.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct)) tables.Add(reader.GetString(0));
        }

        Assert.Contains("audit.audit_entry", tables); // 表の一覧が空振りしていない
        Assert.Contains("access.authorization_denial", tables);
        var state = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var batch = new NpgsqlBatch(connection);
        foreach (var table in tables) // 表の名前は上の目録の値だけ
            batch.BatchCommands.Add(new NpgsqlBatchCommand($"SELECT count(*)::text || ' ' || coalesce(md5(string_agg(md5(t::text), '' ORDER BY md5(t::text))), '') FROM {table} t"));
        await using var results = await batch.ExecuteReaderAsync(ct);
        foreach (var table in tables)
        {
            Assert.True(await results.ReadAsync(ct));
            state[table] = results.GetString(0);
            await results.NextResultAsync(ct);
        }

        return state;
    }

    /// <summary>変わった表の名前（中身は出さない）。</summary>
    public static IReadOnlyList<string> ChangedTables(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after) =>
        [.. after.Where(t => before[t.Key] != t.Value).Select(t => t.Key)];

    /// <summary>前の利用者のタブから送り、断られて、DB の何も変わらないこと。操作は関数で受け取る（始まった要求を渡すと、前の状態と競合するため）。</summary>
    public static async Task RefusedWithoutTraceAsync(TestDatabase database, string what, Func<Task<HttpResponseMessage>> send)
    {
        var before = await DatabaseStateAsync(database);
        using var response = await send();
        // 先に DB を見る：照合がないと書けてしまうので、落ちたときに「何が増えたか」が分かる。
        var changed = ChangedTables(before, await DatabaseStateAsync(database));
        Assert.True(changed.Count == 0, $"{what}（応答 {await AnswerAsync(response)}）で、DB の行が変わった：{string.Join('、', changed)}");
        await AssertMismatchAsync(response, what);
    }

    /// <summary>ログインして 200 を確かめる。同じワンタイムコードを使い回さないよう、時計を先に進める。</summary>
    public static async Task LogInAsync(Browser tab, TestUser user, FakeClock clock)
    {
        clock.Advance(TimeSpan.FromSeconds(31));
        using var login = await tab.LoginAsync(user, clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(ClaimOf(user), tab.ScreenUser); // このタブは、この人を表示している
    }

    /// <summary>
    /// 1つのブラウザで、いまのタブを前の利用者のまま残し、別のタブで次の人がログインする。戻り値の Old が「前のタブ」（表示は前の利用者、Cookie は次の人）。
    /// </summary>
    public static async Task<Browser> SwitchInAnotherTabAsync(Browser tab, TestUser next, FakeClock clock)
    {
        var old = tab.OpenTab();
        var shown = old.ScreenUser;
        await LogInAsync(tab, next, clock);
        Assert.Equal(shown, old.ScreenUser);
        Assert.NotEqual(tab.ScreenUser, old.ScreenUser);
        Assert.Equal(tab.Cookies[AuthApi.SessionCookie], old.Cookies[AuthApi.SessionCookie]);
        return old;
    }
}
