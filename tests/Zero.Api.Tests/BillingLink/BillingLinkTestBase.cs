using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Records;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 模擬の会計連携（#246、リスクA）の受入試験の共通部分。実装より先に qa が書いた。
/// 設計メモ：docs/specs/billing-link.md（細部）と docs/specs/visit-flow.md の 5.3・6.5・6.6・7.3〜7.5・8・9・11.1。
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、設計メモか試験のどちらかを直す）：
/// - 送信・照会・送り直しの 200 の本文は、連携の今の状態（7.3 の state）の項目を最上位に持つ（status・previousAttemptNotDelivered・rejectionCategory・needsInquiry・
///   sameDayVisitSubmittedElsewhere・submissionId・lastAttempt・externalVisitRef・serverNow）。409 の本文の「今の状態」も同じ形で、最上位か <c>state</c> の下のどちらでもよい（<see cref="StateOf"/> が両方読む）。
///   GET …/billing-submissions は <c>state</c> と <c>attempts</c> を持つ。
/// - lastAttempt と attempts の各行の項目名：mode（send・inquire）・startedAt・finishedAt・outcome・errorCode・unknownCause。attempts の行は attemptNumber も持つ。
/// - 受付一覧の行の連携は <c>billing</c>（既存）。印の項目は billing.sameDayVisitSubmittedElsewhere。
/// - 対応づけの GET の応答の患者番号の項目名は externalPatientNumber。
/// - 部品の上限の設定 <c>BillingLink:AdapterTimeout</c> の値は TimeSpan の文字列（"00:00:02"）。上限の範囲は 1 秒以上を含む（B-22 が 1 秒を使う）。
/// - 台帳の表の列名は visit-flow.md 5.3 と billing-link.md 5.2 のとおり。結果の書き込みの失敗は、所有者がつけた BEFORE INSERT のトリガーで作る（B-13）。
///   コミットの結果が分からない場合は、COMMIT の後に接続が切れた例外を出す差し替え（Kernel の TransactionCommitter。AuditTestSupport と同じ口）で作る（B-12）。
/// - 試験が使う架空の患者番号（レセコン側）：普通の値は ZQ7731X のような英数字、故障の値は 99001〜99029（10.2 の表）。
/// 試験の準備は、試験ごとに新しい医療機関を作る（模擬の相手の「1回目」の数と記憶が医療機関ごとなので、並行の試験が互いに影響しない。10.1）。
/// </summary>
public abstract class BillingLinkTestBase : RecordsTestBase
{
    protected const string Billing = "/api/billing-submissions";
    protected const string Today = "2026-12-04";

    /// <summary>
    /// 部品の上限。99001 などの「応答しない」故障を短い時間で確かめるため、設計メモの既定（30 秒）より短くする。
    /// 上限は試行の行を足す文の直前から測る（billing-link.md 3.4）ので、試行の行・監査・コミットの DB の時間も上限に入る。
    /// 以前は 2 秒で、CI が混んだとき（load average 50 前後）に、応答する普通の送信・照会まで unknown（timeout）になって落ちた
    /// （#640：#615 の Issue246 B11、#633 の Issue427 HZ106）。応答しない故障の試験は 1 件ごとにこの時間だけ待つ。
    /// </summary>
    protected virtual string AdapterTimeout => "00:00:10";

    /// <summary>
    /// 時間切れの「不明」の後、照会を待たせる時間（#1636 の A。orca-adapter.md 5節）。既にある試験は「不明」の直後に照会するので 0 にする（0 を許すのは模擬の相手だけ）。
    /// 待たせることを確かめる試験（Issue1636InquiryHoldTests）だけが既定の60秒にする。
    /// </summary>
    protected virtual string InquiryHold => "00:00:00";

    /// <summary>B-12 の、コミットの後に接続が切れる差し替えを入れる試験が true にする。</summary>
    protected virtual bool UsesCommitFault => false;

    protected CommitFault Fault { get; } = new();

    /// <summary>部品を、試験の振る舞いで包む（B-25：取り消しの合図に従わない部品、B-15(b)：null・default の戻り値）。null なら模擬の相手のまま。</summary>
    protected virtual Func<MethodInfo, object?[], object?, object?>? AdapterBehavior => null;

    /// <summary>AdapterBehavior で包んだとき、包まれた本物の模擬の相手。</summary>
    protected object? InnerAdapter { get; private set; }

    /// <summary>レベルつきのログ（LogSink は水準を持たないので、警告の件数はこちらで数える）。</summary>
    protected LevelLogProvider LevelLog { get; } = new();

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("BillingLink:Adapter", "mock");
        builder.UseSetting("BillingLink:AdapterTimeout", AdapterTimeout);
        builder.UseSetting("BillingLink:InquiryHold", InquiryHold);
        builder.ConfigureServices(services => services.AddLogging(logging => logging.AddProvider(LevelLog)));
        if (AdapterBehavior is { } behavior)
        {
            builder.ConfigureServices(services =>
            {
                var adapterType = BillingReflection.Find("IReceiptSystemAdapter");
                var original = services.Last(d => d.ServiceType == adapterType);
                services.Remove(original);
                services.AddSingleton(adapterType, sp =>
                {
                    InnerAdapter = original.ImplementationInstance ?? original.ImplementationFactory?.Invoke(sp)
                        ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!);
                    var proxy = (FakeAdapterProxy)System.Reflection.DispatchProxy.Create(adapterType, typeof(FakeAdapterProxy));
                    proxy.Inner = InnerAdapter;
                    proxy.Behavior = behavior;
                    return proxy;
                });
            });
        }

        if (UsesCommitFault)
        {
            builder.ConfigureServices(services => services.AddSingleton<Zero.Kernel.Data.TransactionCommitter>(_ => new FailAfterAttemptCommitter(Fault)));
        }
    }

    // ---------- 医師・診療科の対応表（#427） ----------

    /// <summary>
    /// 準備（SetUpReceptionAsync）で、医師（D0001）と内科・糖尿病内科（符号は ZERO と同じ 01・03）の対応を入れるか。#427 の後、来院の送信は対応がないと 409 になるので、
    /// #246・#289 の試験（対応表のない時期に書いた）は既定で入れる。#427 の受入試験（<see cref="Issue427Base"/>）は対応表そのものを確かめるので入れない。
    /// </summary>
    protected virtual bool LinksPhysicianAndDepartmentsOnSetUp => this is not Issue427Base;

    /// <summary>
    /// 準備で模擬の相手に入れる、その医療機関で模擬が知る医師コード・診療科コード（#428：模擬は知らない符号の送信を 03・13・14 で拒む）。
    /// 準備の対応（D0001、01・03）と、#427 の試験が API で対応づける符号（D0002・D0003・D0009、07・08）。
    /// </summary>
    protected static readonly string[] MockKnownPhysicians = ["D0001", "D0002", "D0003", "D0009"];

    protected static readonly string[] MockKnownDepartments = ["01", "03", "07", "08"];

    /// <summary>その医療機関で模擬の相手が知る符号を入れる（試験の工場。模擬の相手の試験用の手段 MockReceiptSystemControl を通す。HTTP の口ではない）。</summary>
    protected void KnowReceiptCodes(Guid tenant, IReadOnlyCollection<string>? physicians = null, IReadOnlyCollection<string>? departments = null)
    {
        var adapterType = BillingReflection.Find("IReceiptSystemAdapter");
        var resolved = Services.GetService(adapterType) ?? throw new Xunit.Sdk.XunitException("IReceiptSystemAdapter が登録されていない。");
        new ReceiptSystemContract.MockTestMeans(InnerAdapter ?? resolved).Know(tenant, physicians ?? MockKnownPhysicians, departments ?? MockKnownDepartments);
    }

    protected override async Task OnReceptionSetUpAsync(Setup setup)
    {
        ArgumentNullException.ThrowIfNull(setup);
        KnowReceiptCodes(setup.Tenant.Id);
        if (!LinksPhysicianAndDepartmentsOnSetUp) return;
        await LinkReceiptCodesForBillingAsync(setup);
    }

    // ---------- 試験の中の、模擬の相手（同じプロセスの中のシングルトン） ----------

    /// <summary>アプリが使っている部品（IReceiptSystemAdapter）。模擬の相手であること（MockReceiptSystem）を確かめる。</summary>
    protected MockHandle Mock()
    {
        if (InnerAdapter is not null) return new MockHandle(InnerAdapter);
        var adapterType = BillingReflection.Find("IReceiptSystemAdapter");
        var adapter = Services.GetService(adapterType) ?? throw new Xunit.Sdk.XunitException("IReceiptSystemAdapter が登録されていない（設計メモ 7.4。登録がなければ起動を止める）。");
        Assert.Equal("MockReceiptSystem", adapter.GetType().Name);
        return new MockHandle(adapter);
    }

    // ---------- 受付・患者・記録の準備 ----------

    protected sealed record Visit(Setup S, string PatientId, string ZeroNumber, string EncounterId, string External, string RecordId, int Revision);

    private const string Kana = "アイウエオカキクケコサシスセソタチツテトナニヌネノ";

    /// <summary>i 番目の、カナが他と重ならない架空の患者（同一人物の疑いの確認を挟まず、何人でも作れる）。</summary>
    protected static JsonObject Distinct(int i)
    {
        var body = Person(i);
        body["nameKana"] = $"シケン　{Kana[i % Kana.Length]}{Kana[i / Kana.Length % Kana.Length]}{Kana[i / (Kana.Length * Kana.Length)]}";
        body["name"] = $"試験　{i}番";
        return body;
    }

    protected static Task<HttpResponseMessage> LinkReceiptAsync(Browser browser, string patientId, string external, string confirmedZeroNumber) =>
        browser.PostAsync($"/api/patients/{patientId}/receipt-system-link", new JsonObject
        {
            ["externalPatientNumber"] = external,
            ["confirmedPatientNumber"] = confirmedZeroNumber,
        });

    protected static async Task LinkReceiptOkAsync(Browser browser, string patientId, string external, string confirmedZeroNumber)
    {
        var response = await LinkReceiptAsync(browser, patientId, external, confirmedZeroNumber);
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"対応づけが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>
    /// 患者を作り、（link が true なら）レセコンの患者番号を対応づけ、受付を作り、医師が記録を確定するところまで進める。
    /// 受付は「診察終了」になっている（送れる状態）。
    /// </summary>
    protected static async Task<Visit> FinalizedVisitAsync(Setup s, int person, string external, Guid? department = null, string visitKind = "first",
        bool link = true, bool finalize = true, string? sameDayReason = null, string? existingPatientId = null, string? existingZeroNumber = null,
        Guid? attendingPhysician = null, Browser? physicianBrowser = null)
    {
        string patientId, zeroNumber;
        if (existingPatientId is null)
        {
            var patient = await RegisterOkAsync(s.Clerk, Distinct(person));
            (patientId, zeroNumber) = (patient.Id, patient.Number);
        }
        else
        {
            (patientId, zeroNumber) = (existingPatientId, existingZeroNumber!);
        }

        if (link && existingPatientId is null) await LinkReceiptOkAsync(s.Clerk, patientId, external, zeroNumber);
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patientId, s, department, visitKind, sameDayReason, physician: attendingPhysician));
        var doctor = physicianBrowser ?? s.Physician; // 担当医を変えるときは、その医師の画面で記録を確定する
        var (recordId, revision) = await CreateDraftOkAsync(doctor, encounterId, patientId);
        revision = await SaveOkAsync(doctor, recordId, patientId, encounterId, revision, "咳が続く", "胸部に雑音なし", "架空の評価", "架空の計画");
        if (finalize) Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(doctor, recordId, patientId, encounterId, revision)).StatusCode);
        return new Visit(s, patientId, zeroNumber, encounterId, external, recordId, revision);
    }

    // ---------- API ----------

    protected static Task<HttpResponseMessage> SubmitAsync(Browser browser, string encounterId, string patientId, Guid? key = null) =>
        browser.PostAsync($"{Enc}/{encounterId}/billing-submissions", new JsonObject
        {
            ["idempotencyKey"] = (key ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
        });

    protected static Task<HttpResponseMessage> InquireAsync(Browser browser, string submissionId, string patientId, string encounterId, Guid? attemptKey = null) =>
        browser.PostAsync($"{Billing}/{submissionId}/inquiries", new JsonObject
        {
            ["attemptKey"] = (attemptKey ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
        });

    protected static Task<HttpResponseMessage> ResendAsync(Browser browser, string submissionId, string patientId, string encounterId, Guid? attemptKey = null) =>
        browser.PostAsync($"{Billing}/{submissionId}/resends", new JsonObject
        {
            ["attemptKey"] = (attemptKey ?? Guid.NewGuid()).ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
        });

    protected static Task<HttpResponseMessage> GetBillingAsync(Browser browser, string encounterId) => browser.GetAsync($"{Enc}/{encounterId}/billing-submissions");

    /// <summary>
    /// 途中で切れる POST（B-16）。Browser は取り消しの合図を渡す口を持たないので、中の HttpClient を反射で取り出し、同じ Cookie・偽造リクエスト対策・画面の利用者のヘッダーで送る。
    /// 既存の試験の道具（Auth/AuthTestSupport.cs）は変えない。
    /// </summary>
    protected static async Task<HttpResponseMessage> PostAbortableAsync(Browser browser, string path, JsonObject body, CancellationToken abort)
    {
        var client = (HttpClient)typeof(Browser).GetField("_client", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(browser)!;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = System.Net.Http.Json.JsonContent.Create(body) };
        request.Headers.Add("Cookie", string.Join("; ", browser.Cookies.Select(kv => $"{kv.Key}={kv.Value}")));
        if (browser.Cookies.TryGetValue(AuthApi.AntiforgeryCookie, out var token)) request.Headers.Add(AuthApi.AntiforgeryHeader, token);
        if (browser.ScreenUser is { } screenUser) request.Headers.Add(AuthApi.ScreenUserHeader, screenUser);
        return await client.SendAsync(request, abort);
    }

    protected static string Problem(string code) => $"urn:zero:problem:{code}";

    /// <summary>連携の今の状態。最上位か state の下（設計メモは 409 の「今の状態」の置き場所まで決めていない）。</summary>
    protected static JsonNode StateOf(JsonNode body) => body["state"] ?? body;

    protected static async Task<JsonNode> StateAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"期待 {(int)expected}、実際 {(int)response.StatusCode}：{text}");
        return StateOf(JsonNode.Parse(text)!);
    }

    protected static async Task<JsonNode> SubmitOkAsync(Browser browser, Visit v, Guid? key = null) =>
        await StateAsync(await SubmitAsync(browser, v.EncounterId, v.PatientId, key), HttpStatusCode.OK);

    protected static async Task<JsonNode> InquireOkAsync(Browser browser, Visit v, string submissionId, Guid? key = null) =>
        await StateAsync(await InquireAsync(browser, submissionId, v.PatientId, v.EncounterId, key), HttpStatusCode.OK);

    protected static async Task<JsonNode> ResendOkAsync(Browser browser, Visit v, string submissionId, Guid? key = null) =>
        await StateAsync(await ResendAsync(browser, submissionId, v.PatientId, v.EncounterId, key), HttpStatusCode.OK);

    /// <summary>GET …/billing-submissions の応答（state と attempts）。</summary>
    protected static async Task<JsonNode> GetBillingOkAsync(Browser browser, string encounterId)
    {
        var response = await GetBillingAsync(browser, encounterId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    protected static string Status(JsonNode state) => (string)state["status"]!;

    /// <summary>受付一覧の行の連携（billing）と、GET の state が、同じ値であることを確かめて、state を返す（REQ-502。7.3 の最後の項目）。</summary>
    protected static async Task<JsonNode> AssertListAndStateAgreeAsync(Browser browser, string encounterId)
    {
        var state = (await GetBillingOkAsync(browser, encounterId))["state"]!;
        var row = RowOf(await ListAsync(browser), encounterId)!["billing"]!;
        foreach (var name in new[] { "status", "previousAttemptNotDelivered", "rejectionCategory", "needsInquiry" })
        {
            Assert.True(JsonNode.DeepEquals(state[name], row[name]), $"受付一覧の {name} と state の {name} が違う：{row[name]?.ToJsonString()} / {state[name]?.ToJsonString()}");
        }

        // BillingLinkStatusView の組み合わせの決まり（visit-flow.md 4.2）
        Assert.Equal(Status(state) == "rejected", state["rejectionCategory"] is not null);
        Assert.Equal(Status(state) == "unknown", (bool)state["needsInquiry"]!);
        Assert.True(!(bool)state["previousAttemptNotDelivered"]! || Status(state) == "not_submitted");
        return state;
    }

    protected static string SubmissionIdOf(JsonNode state) => (string)state["submissionId"]!;

    // ---------- 台帳（管理用の接続。行単位のセキュリティを越える） ----------

    protected async Task<long> CountAsync(string table, TestTenant tenant) =>
        Convert.ToInt64(await ScalarAdminAsync($"SELECT count(*) FROM billing_link.{table} WHERE tenant_id = @t", ("t", tenant.Id)), System.Globalization.CultureInfo.InvariantCulture);

    protected Task<long> SubmissionsAsync(TestTenant t) => CountAsync("submission", t);

    protected Task<long> AttemptsAsync(TestTenant t) => CountAsync("submission_attempt", t);

    protected Task<long> ResultsAsync(TestTenant t) => CountAsync("submission_attempt_result", t);

    /// <summary>試行を、期限（部品の上限 + 30 秒）を過ぎた過去に動かす。「期限の後」を、30 秒待たずに作る（所有者の接続での試験の準備）。</summary>
    protected async Task MakeAttemptsOldAsync(TestTenant tenant, string submissionId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "UPDATE billing_link.submission_attempt SET started_at = started_at - interval '1 hour' WHERE tenant_id = @t AND submission_id = @s", connection);
        command.Parameters.AddWithValue("t", tenant.Id);
        command.Parameters.AddWithValue("s", Guid.Parse(submissionId));
        Assert.True(await command.ExecuteNonQueryAsync(Ct) >= 1);
    }

    /// <summary>
    /// 結果の表への INSERT を失敗させるトリガーを、所有者の接続で付ける・外す（トランザクション2の失敗。B-13）。
    /// 試行の行（トランザクション1）は通り、結果の行（トランザクション2）だけが失敗する。
    /// </summary>
    protected async Task BlockResultInsertsAsync(bool on)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        var sql = on
            ? """
              CREATE OR REPLACE FUNCTION public.qa246_block_result() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'qa246: result insert blocked'; END $$;
              CREATE TRIGGER qa246_block_result BEFORE INSERT ON billing_link.submission_attempt_result FOR EACH ROW EXECUTE FUNCTION public.qa246_block_result();
              """
            : "DROP TRIGGER IF EXISTS qa246_block_result ON billing_link.submission_attempt_result";
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    protected async Task<IReadOnlyList<(int Number, string Mode, string? Outcome, string? Cause, string? Code, string? Ref)>> LedgerAsync(string submissionId)
    {
        const string Sql = """
            SELECT a.attempt_number, a.mode, r.outcome, r.unknown_cause, r.error_code, r.external_visit_ref
            FROM billing_link.submission_attempt a
            LEFT JOIN billing_link.submission_attempt_result r ON r.attempt_id = a.id AND r.tenant_id = a.tenant_id
            WHERE a.submission_id = @s ORDER BY a.attempt_number
            """;
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(Sql, connection);
        command.Parameters.AddWithValue("s", Guid.Parse(submissionId));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<(int, string, string?, string?, string?, string?)>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add((reader.GetInt32(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5)));
        }

        return rows;
    }

    /// <summary>条件が成り立つまで待つ（上限つき。来なければ試験を落とす）。固定の待ちで合否を決めない（lessons #204）。</summary>
    protected static async Task WaitUntilAsync(Func<bool> condition, string what, int seconds = 15)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > until) Assert.Fail($"{seconds} 秒待っても次にならなかった：{what}");
            await Task.Delay(20, Ct);
        }
    }

    /// <summary>設計メモ 6.0 のログの規則：集めたログの全行に、これらの値が出ない。値は、GUID を取り除いてから単語の境で照らす（乱数の ID の一部と偶然一致しても落ちない。#673）。</summary>
    protected void AssertNoWordInLogs(params string[] words)
    {
        foreach (var line in Logs.Lines)
        {
            foreach (var word in words)
            {
                Assert.False(IdentifierNoise.ContainsWordOutsideIds(line, word),
                    $"ログに {word} が出ている：{line}");
            }
        }
    }

    // ---------- 試験だけの差し込み ----------

    /// <summary>試行の行を足したトランザクションのコミットの後で、1回だけ、接続が切れた例外を出す。</summary>
    protected sealed class CommitFault
    {
        private int _armed;

        public bool Armed
        {
            get => Volatile.Read(ref _armed) == 1;
            set => Volatile.Write(ref _armed, value ? 1 : 0);
        }
    }

    private sealed class FailAfterAttemptCommitter(CommitFault fault) : Zero.Kernel.Data.TransactionCommitter
    {
        public override async Task CommitAsync(NpgsqlTransaction transaction, CancellationToken cancellationToken)
        {
            var carriesAttempt = false;
            if (fault.Armed)
            {
                await using var probe = new NpgsqlCommand(
                    "SELECT EXISTS (SELECT 1 FROM billing_link.submission_attempt WHERE xmin::text::bigint = (txid_current() % 4294967296))", transaction.Connection, transaction);
                carriesAttempt = (bool)(await probe.ExecuteScalarAsync(CancellationToken.None))!;
            }

            await base.CommitAsync(transaction, cancellationToken);
            if (carriesAttempt)
            {
                fault.Armed = false;
                throw new NpgsqlException("試験：COMMIT の後に接続が切れた", new IOException("接続が切れた（試験）"));
            }
        }
    }
}

/// <summary>模擬の相手（MockReceiptSystem）の、試験のコードからだけ使える口（設計メモ 10.1）を、反射で呼ぶ包み。</summary>
public sealed class MockHandle(object mock)
{
    public AdapterHandle Adapter { get; } = new(mock);

    private object Call(string name, Guid tenant)
    {
        var method = mock.GetType().GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null, [typeof(TenantId)], null)
            ?? throw new Xunit.Sdk.XunitException($"MockReceiptSystem に {name}(TenantId) がない（設計メモ 10.1）。");
        return method.Invoke(mock, [new TenantId(tenant)])!;
    }

    /// <summary>その医療機関で受け付けた来院の写し。1件ずつ、項目の値（値の型の中身まで開いたもの）の一覧にする。</summary>
    public IReadOnlyList<IReadOnlyList<string>> Received(Guid tenant) =>
        ((System.Collections.IEnumerable)Call("Received", tenant)).Cast<object>().Select(BillingReflection.FlatValues).ToList();

    public int ReceivedCount(Guid tenant) => Received(tenant).Count;

    public int PendingCalls(Guid tenant) => Convert.ToInt32(Call("PendingCalls", tenant), System.Globalization.CultureInfo.InvariantCulture);

    public void Reset(Guid tenant) => Call("Reset", tenant);

    /// <summary>全体を空にする Reset() を作らない（設計メモ 10.1。並行の試験の記憶と数を消すため）。</summary>
    public bool HasGlobalReset => mock.GetType().GetMethod("Reset", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null) is not null;
}

/// <summary>部品の口を試験の振る舞いで包む（DispatchProxy）。振る舞いは、呼ばれた口・引数・包まれた本物を受けて、口の戻り値（Task）を返す。</summary>
public class FakeAdapterProxy : System.Reflection.DispatchProxy
{
    public object? Inner { get; set; }

    public Func<MethodInfo, object?[], object?, object?>? Behavior { get; set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        Behavior!(targetMethod!, args ?? [], Inner);

    /// <summary>口の戻り値の型（Task&lt;T&gt;）の T で、値が null の完了済みの Task を作る（検証を経ない戻り値の試験用）。</summary>
    public static object CompletedNull(MethodInfo method) =>
        typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(null, [null])!;

    /// <summary>取り消しの合図を無視し、delay だけ待ってから本物を呼ぶ（合図に従わない部品。遅れて相手に届く）。</summary>
    public static object IgnoringCancellation(MethodInfo method, object?[] args, object? inner, TimeSpan delay) =>
        typeof(FakeAdapterProxy).GetMethod(nameof(IgnoringCancellationAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(null, [method, args, inner, delay])!;

    private static async Task<T> IgnoringCancellationAsync<T>(MethodInfo method, object?[] args, object? inner, TimeSpan delay)
    {
        await Task.Delay(delay);
        var plain = args.Select(a => a is CancellationToken ? CancellationToken.None : a).ToArray();
        return await (Task<T>)method.Invoke(inner, plain)!;
    }
}

/// <summary>水準つきでログを集める。</summary>
public sealed class LevelLogProvider : Microsoft.Extensions.Logging.ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(Microsoft.Extensions.Logging.LogLevel Level, string Category, string Text)> _lines = new();

    public IReadOnlyList<(Microsoft.Extensions.Logging.LogLevel Level, string Category, string Text)> Lines => _lines.ToArray();

    public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => new Sink(categoryName, _lines);

    public void Dispose()
    {
    }

    private sealed class Sink(string category, System.Collections.Concurrent.ConcurrentQueue<(Microsoft.Extensions.Logging.LogLevel, string, string)> lines) : Microsoft.Extensions.Logging.ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue((logLevel, category, $"{formatter(state, exception)} {exception}"));
    }
}
