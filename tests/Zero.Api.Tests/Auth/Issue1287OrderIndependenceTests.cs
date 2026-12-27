using System.Net;
using Microsoft.AspNetCore.Hosting;
using Npgsql;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.Records;
using static Zero.Api.Tests.Auth.ScreenUserMatch;
using Model = Zero.Api.Tests.Auth.Issue1287Model;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// SU-11（#1287、docs/specs/session-user-match.md 8.1、design-and-verification.md の3.5、リスクA）：操作の順番を入れ替えても成り立つか。実装より先に qa が、実装者とは独立に書いた。
/// Cookie を共有する3つのタブで、3人（同じ医療機関の2人と、その1人と同じ利用者ID の別の医療機関の人）のログイン・ログアウト・ロック・読み・書き込みを、種を固定した乱数で並べ、操作のたびに
/// (1) 答えが <see cref="Issue1287Model"/> の期待と同じ、(2) 書けた行・閲覧の記録・監査の「誰が」は、いつもそのタブが表示している利用者、(3) 断られた操作では DB の何も変わらない、を確かめる。
/// 落ちたら、種と操作の列（氏名・ID の値は出さない）を文に出す。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "1287")]
[Trait("Req", "NFR-012-3")]
[Trait("Req", "NFR-007")]
[Trait("Req", "REQ-704-1")]
public sealed class Issue1287OrderIndependenceTests : RecordsTestBase
{
    private const int Steps = 180;

    public static TheoryData<int> Seeds => [1287, 309, 112, 2026];

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.UseSetting("Zero:LoginProtection:PerSourcePermitLimit", "1000"); // ログインの回数の制限は、この試験の対象でない
        builder.UseSetting("Zero:LoginProtection:PerLoginIdPermitLimit", "1000");
    }

    /// <summary>どの種でも、読みと書き込みの種類ごとに「通った」と「利用者の入れ替わりで断られた」が1回以上起きる。DB を使わないので、実装の前から流れる。</summary>
    [Theory]
    [MemberData(nameof(Seeds))]
    public void SU11_each_seed_reaches_a_success_and_a_refusal_of_every_kind_of_read_and_write(int seed)
    {
        var (model, random) = (new Model(), new Random(seed));
        for (var i = 0; i < Steps; i++) model.Apply(model.Next(random));
        AssertEveryKindSeen(model);
    }

    private static void AssertEveryKindSeen(Model model)
    {
        var missing = Model.ReadsAndWrites.SelectMany(kind => new[] { (kind, Model.Passed), (kind, Model.Changed) }).Where(x => !model.Seen.ContainsKey(x)).ToArray();
        Assert.True(missing.Length == 0, $"起きなかった場面：{string.Join('、', missing)}");
    }

    private sealed record Clinic(Setup S, string PatientId, string EncounterId);

    private sealed record OpenDraft(string RecordId, string PatientId, string EncounterId, int Revision);

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task SU11_in_any_order_what_is_written_or_viewed_carries_the_user_shown_on_the_tab(int seed)
    {
        var clinics = new Dictionary<string, Clinic>(StringComparer.Ordinal);
        var people = new Dictionary<string, TestUser>(StringComparer.Ordinal);
        foreach (var (code, name, users) in new[]
                 {
                     ("kakuu-01", "架空第一クリニック", new[] { (Model.Hanako, "test-user-21"), (Model.Jiro, "test-user-22") }),
                     ("kakuu-02", "架空第二クリニック", [(Model.Saburo, "test-user-21")]),
                 })
        {
            var s = await SetUpReceptionAsync(code, name);
            await SetTenantSettingAsync(s.Tenant, "auth.idle_lock_after", "60"); // 失効は SU-5・9 で確かめる
            var patient = await RegisterOkAsync(s.Clerk, Person(1));
            var clinic = new Clinic(s, patient.Id, await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s)));
            foreach (var (who, id) in users)
            {
                people[who] = (await CreateStaffAsync(s.Tenant, id, "試験 " + who, Role.Physician, Role.Clerk)).User;
                clinics[who] = clinic;
            }
        }

        var root = NewBrowser();
        var run = new Run(clinics, people, [root, root.OpenTab(), root.OpenTab()]);
        var (model, random, history) = (new Model(), new Random(seed), new List<string>());
        for (var i = 0; i < Steps; i++)
        {
            var step = model.Next(random);
            history.Add(step.ToString());
            try
            {
                await StepAsync(run, model, step);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new Xunit.Sdk.XunitException($"種 {seed} の {i + 1} 番目で落ちた：{ex.Message}\n操作の列：{string.Join(" → ", history)}");
            }

            model.Apply(step);
        }

        AssertEveryKindSeen(model);
    }

    private sealed record Run(Dictionary<string, Clinic> Clinics, Dictionary<string, TestUser> People, Browser[] Tabs)
    {
        public Dictionary<string, Queue<OpenDraft>> Drafts { get; } = new(StringComparer.Ordinal);
        public int NextPerson { get; set; } = 1;
    }

    private async Task StepAsync(Run run, Model model, Model.Step step)
    {
        var tab = run.Tabs[step.Tab];
        if (step.Kind == Model.Login)
        {
            await LogInAsync(tab, run.People[step.User!], Clock);
            return;
        }

        var expected = model.Predict(step);
        var shown = model.Shown[step.Tab];
        var clinic = run.Clinics[shown ?? Model.Hanako];
        var (send, draft) = await PrepareAsync(run, step.Kind, tab, clinic, shown);
        var before = await OperatorsAsync(run);
        var state = expected is Model.Changed or Model.Unclaimed ? await DatabaseStateAsync(Root.Database) : null;
        using var response = await send();
        var added = Added(before, await OperatorsAsync(run));

        if (expected == Model.Passed)
        {
            Assert.True(response.IsSuccessStatusCode, $"通るはずが {await AnswerAsync(response)}");
            if (step.Kind is Model.Logout or Model.Lock) return;
            Assert.True(added.All(a => a.Who == shown), $"「誰が」がタブの利用者（{shown}）でない行：{string.Join('、', added)}");
            if (Model.LeavesRow.Contains(step.Kind)) Assert.Single(added, a => a.Kind == step.Kind);
            if (step.Kind == Model.CreateRecord) await KeepDraftAsync(run, tab, shown!, clinic, draft!, (await JsonOf(response))!);
            if (step.Kind == Model.FinalizeRecord) run.Drafts[shown!].Dequeue();
            return;
        }

        Assert.True(added.Count == 0, $"{expected}のはずの操作（応答 {await AnswerAsync(response)}）で行が増えた：{string.Join('、', added)}");
        var answer = expected switch { Model.Changed => MismatchAnswer, Model.Unclaimed => RequiredAnswer, Model.NoSession => "401", Model.WhileLocked => "403", _ => throw new ArgumentException(expected) };
        Assert.True(await AnswerAsync(response) == answer, $"{answer} のはずが {await AnswerAsync(response)}");
        if (state is not null)
        {
            Assert.Empty(ChangedTables(state, await DatabaseStateAsync(Root.Database)));
            AssertSessionCookieUntouched(response, step.Kind);
        }
    }

    /// <summary>操作の対象（患者・受付・下書き）を用意する。準備は、別のブラウザの医事職員が行う。</summary>
    private static async Task<(Func<Task<HttpResponseMessage>> Send, OpenDraft? Draft)> PrepareAsync(Run run, string kind, Browser tab, Clinic clinic, string? shown)
    {
        async Task<string> NewPatientAsync() => (await RegisterOkAsync(clinic.S.Clerk, Person(++run.NextPerson))).Id;
        switch (kind)
        {
            case Model.Logout: return (() => tab.PostAsync(AuthApi.Logout), null);
            case Model.Lock: return (() => tab.PostAsync(AuthApi.Lock), null);
            case Model.Activity: return (() => tab.PostAsync(AuthApi.Activity), null);
            case Model.OpenPatient: return (() => tab.GetAsync($"{Api}/{clinic.PatientId}"), null);
            case Model.ReadRecords: return (() => ListRecordsAsync(tab, clinic.EncounterId), null);
            case Model.RegisterPatient:
                var person = Person(++run.NextPerson);
                return (() => RegisterAsync(tab, person), null);
            case Model.CreateEncounter:
                var body = CreateBody(await NewPatientAsync(), clinic.S);
                return (() => CreateAsync(tab, body), null);
            case Model.CreateRecord:
                var patient = await NewPatientAsync();
                var encounter = await CreateOkAsync(clinic.S.Clerk, CreateBody(patient, clinic.S));
                return (() => CreateRecordAsync(tab, encounter, patient), new OpenDraft("", patient, encounter, 0));
            case Model.FinalizeRecord:
                var draft = run.Drafts[shown!].Peek();
                return (() => FinalizeAsync(tab, draft.RecordId, draft.PatientId, draft.EncounterId, draft.Revision), draft);
            default: throw new ArgumentException(kind);
        }
    }

    /// <summary>作った下書きに中身を書き、後の「記録の確定」で使えるように、その人の分として覚える。</summary>
    private static async Task KeepDraftAsync(Run run, Browser tab, string shown, Clinic clinic, OpenDraft draft, System.Text.Json.Nodes.JsonNode created)
    {
        var record = (string)created["recordId"]!;
        var accepted = (await GetEncounterAsync(clinic.S.Clerk, draft.EncounterId))["acceptedAt"]!.GetValue<DateTimeOffset>();
        var revision = await SaveOkAsync(tab, record, draft.PatientId, draft.EncounterId, (int)created["revision"]!, "架空の訴え", "架空の所見", "架空の評価", "架空の計画", accepted);
        if (!run.Drafts.TryGetValue(shown, out var mine)) run.Drafts[shown] = mine = new Queue<OpenDraft>();
        mine.Enqueue(draft with { RecordId = record, Revision = revision });
    }

    /// <summary>
    /// 書いた行・閲覧の記録・監査の「誰が」を、種類ごとに数える（職員ID と利用者の内部ID のどちらで持つ列でも、人に直す）。準備の職員など、3人のほかの人は「ほか」。
    /// </summary>
    private async Task<Dictionary<(string Kind, string Who), long>> OperatorsAsync(Run run)
    {
        const string sql = $"""
            SELECT x.kind, x.tenant_id, coalesce(u.login_id, ''), count(*)
            FROM (
              SELECT '{Model.RegisterPatient}' AS kind, tenant_id, registered_by AS who FROM patients.patient
              UNION ALL SELECT '{Model.CreateEncounter}', tenant_id, accepted_by FROM reception.encounter
              UNION ALL SELECT '{Model.CreateRecord}', tenant_id, author FROM records.record_draft
              UNION ALL SELECT '{Model.FinalizeRecord}', tenant_id, finalized_by FROM records.record_version
              UNION ALL SELECT '{Model.OpenPatient}', tenant_id, actor_user_id FROM audit.audit_entry WHERE chain_kind = 'audit' AND action LIKE 'patient.viewed%'
              UNION ALL SELECT '監査', tenant_id, actor_user_id FROM audit.audit_entry
            ) x
            LEFT JOIN access.staff s ON s.tenant_id = x.tenant_id AND s.id = x.who
            LEFT JOIN access.user_account u ON u.tenant_id = x.tenant_id AND u.id = coalesce(s.user_id, x.who)
            GROUP BY 1, 2, 3
            """;
        var names = run.People.ToDictionary(p => (p.Value.Tenant.Id, p.Value.UserId), p => p.Key);
        var counts = new Dictionary<(string, string), long>();
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            var key = (reader.GetString(0), names.GetValueOrDefault((reader.GetGuid(1), reader.GetString(2)), "ほか"));
            counts[key] = counts.GetValueOrDefault(key) + reader.GetInt64(3);
        }

        return counts;
    }

    private static List<(string Kind, string Who)> Added(Dictionary<(string Kind, string Who), long> before, Dictionary<(string Kind, string Who), long> after) =>
        [.. after.SelectMany(a => Enumerable.Repeat(a.Key, (int)Math.Max(0, a.Value - before.GetValueOrDefault(a.Key))))];
}

/// <summary>SU-11 の期待。1つのブラウザ（Cookie は1つ）と3つのタブの状態だけを持ち、次の操作と、その答えを決める。</summary>
internal sealed class Issue1287Model
{
    public const string Hanako = "花子", Jiro = "次郎", Saburo = "三郎（別の医療機関。花子と同じ利用者ID）";

    public const string Login = "ログイン", Logout = "ログアウト", Lock = "ロック", Activity = "操作の知らせ";
    public const string OpenPatient = "患者を開く", ReadRecords = "記録の一覧";
    public const string RegisterPatient = "患者の登録", CreateEncounter = "受付の作成", CreateRecord = "記録の下書き", FinalizeRecord = "記録の確定";

    public const string Passed = "通る", Changed = "入れ替わり", Unclaimed = "申告なし", NoSession = "セッションなし", WhileLocked = "ロック中";

    public static readonly string[] ReadsAndWrites = [OpenPatient, ReadRecords, RegisterPatient, CreateEncounter, CreateRecord, FinalizeRecord, Activity];

    /// <summary>通ったら、その種類の行（閲覧の記録を含む）がちょうど1つ増える操作。</summary>
    public static readonly string[] LeavesRow = [OpenPatient, RegisterPatient, CreateEncounter, CreateRecord, FinalizeRecord];

    /// <summary>選ばれやすさ。ログインを多めにして、入れ替わりと「また自分に戻る」を起こす。</summary>
    private static readonly string[] Weighted = [Login, Login, Login, Login, Login, Login, Login, Logout, Lock, .. ReadsAndWrites, .. ReadsAndWrites, CreateRecord, FinalizeRecord, FinalizeRecord];

    private readonly Dictionary<string, int> _drafts = new(StringComparer.Ordinal);

    public sealed record Step(string Kind, int Tab, string? User)
    {
        public override string ToString() => $"タブ{Tab + 1}：{Kind}{(User is null ? "" : $"（{User}）")}";
    }

    /// <summary>Cookie の持ち主。いなければ null。</summary>
    public string? Owner { get; private set; }
    public bool Locked { get; private set; }

    /// <summary>タブごとの、表示している利用者。そのタブで誰もログインしていなければ null。ログアウトしても変わらない（消えた画面の処理の続きが送るのと同じ）。</summary>
    public string?[] Shown { get; } = new string?[3];

    public Dictionary<(string Kind, string Outcome), int> Seen { get; } = [];

    public Step Next(Random random)
    {
        while (true)
        {
            var (kind, tab) = (Weighted[random.Next(Weighted.Length)], random.Next(Shown.Length));
            if (kind == Login) return new Step(kind, tab, new[] { Hanako, Jiro, Saburo }[random.Next(3)]);
            // 確定は、そのタブの利用者の下書きがあるときだけ（作成者の違いで断られるのと混ぜない）
            if (kind == FinalizeRecord && (Shown[tab] is not { } shown || _drafts.GetValueOrDefault(shown) == 0)) continue;
            return new Step(kind, tab, null);
        }
    }

    public string Predict(Step step)
    {
        if (step.Kind == Login) return Passed;
        if (Owner is null) return step.Kind == Logout ? Passed : NoSession;
        if (Shown[step.Tab] is not { } shown) return step.Kind == Logout ? Passed : Unclaimed;
        if (shown != Owner) return Changed;
        return Locked && step.Kind is not (Logout or Lock) ? WhileLocked : Passed;
    }

    public void Apply(Step step)
    {
        var outcome = Predict(step);
        Seen[(step.Kind, outcome)] = Seen.GetValueOrDefault((step.Kind, outcome)) + 1;
        if (outcome != Passed) return;
        switch (step.Kind)
        {
            case Login:
                (Owner, Locked, Shown[step.Tab]) = (step.User, false, step.User);
                break;
            case Logout:
                (Owner, Locked) = (null, false);
                break;
            case Lock:
                Locked = true;
                break;
            case CreateRecord:
                _drafts[Shown[step.Tab]!] = _drafts.GetValueOrDefault(Shown[step.Tab]!) + 1;
                break;
            case FinalizeRecord:
                _drafts[Shown[step.Tab]!]--;
                break;
        }
    }
}
