using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Documents;

/// <summary>
/// 文書の下書きの保存・前回の写し・確定が、画面で見ている下書き（版・試み・revision）にだけ届くこと（#1306、リスクA、HZ-104。docs/specs/documents.md 6.4・6.5。記録の #1183 と同じ考え）の受入試験。
/// 実装より先に qa が書いた。決めた形：
/// (1) 3つの口の本文に versionNumber（1以上の整数）と attemptNumber（1〜32767 の整数）を必ず入れる。ない・形が違えば 400 で何も書かない。
/// (2) サーバーは、生きている下書きが本文で名指しされたものと違えば（確定済み・破棄済み・ない・別の版か試みが始まっている）、書き手を見る前に 409 no-open-draft で断る（破棄の口と同じ符号・同じ順）。
///     名指しされた下書きが生きていれば、書き手（403 not-draft-author）、revision（409 draft-revision-conflict）の順に見る。どれも何も書かない。
/// (3) 同じ requestId の確定の送り直しは、版・試み・revision が1回目と同じときだけ1回目の結果を返し、違えば 409 request-id-reused。
/// 患者・受付の照合、権限、別の医療機関は変えない（Issue550PatientMatchTests・Issue550RoleAuditTests・TenantIsolation が、番号を入れた本文で確かめる）。
/// </summary>
[Trait("Issue", "1306")]
[Trait("Status", "Pending")]
public sealed class Issue1306DraftNumbersTests : Issue550Base
{
    private const string TextOfA = "タブAの窓に出ている目標";
    private const string WrittenByA = "タブAが第1版のつもりで書き足した目標";
    private const string TextOfB = "タブBの訂正の書きかけ";
    private const string ReasonOfB = "架空の理由：別のタブで直した";
    private const string CopiedGoal = "架空の前回の目標";

    private static readonly string[] Ops = ["save", "copies", "finalize"];

    public static TheoryData<string> AllOps() => [.. Ops];

    public static TheoryData<string, string> OpsAndOtherDrafts()
    {
        var data = new TheoryData<string, string>();
        foreach (var op in Ops)
            foreach (var other in new[] { "第1版の確定の後の訂正", "やめた訂正の次の試み", "第2版の確定の後の訂正", "第1版の確定の後の、別の医師の訂正" }) data.Add(op, other);
        return data;
    }

    /// <summary>タブA が見ていた下書き（SeenByA）と、タブB が始めた、revision だけが同じ別の下書き（OnB。書いた医師は Author）。</summary>
    private sealed record TwoTabs(Doc SeenByA, Doc OnB, Browser Author, string Source);

    private async Task<Doc> CorrectionAsync(Browser doctor, Doc doc, string baseVersion, string goal)
    {
        var draft = (await CorrectAsync(doctor, doc, baseVersion)).Text("goal", goal);
        draft.CorrectionReason = ReasonOfB;
        return await SaveDocAsync(doctor, draft);
    }

    private async Task<TwoTabs> TwoTabsAsync(World w, string other)
    {
        var (_, source) = await FinalPlanAsync(w, goal: CopiedGoal);
        var seen = await PlanAsync(w, goal: TextOfA);
        var author = other == "第1版の確定の後の、別の医師の訂正" ? w.DoctorB : w.Doctor;
        var latest = await FinalizeDocAsync(w.Doctor, seen);
        if (other is "やめた訂正の次の試み" or "第2版の確定の後の訂正")
        {
            seen = await CorrectionAsync(w.Doctor, seen, latest, TextOfA);
            if (other == "やめた訂正の次の試み") await DiscardDocAsync(w.Doctor, seen);
            else latest = await FinalizeDocAsync(w.Doctor, seen);
        }

        var onB = await CorrectionAsync(author, seen, latest, TextOfB);
        Assert.Equal(seen.Revision, onB.Revision); // 別の下書きなのに revision が同じ
        Assert.NotEqual((seen.Version, seen.Attempt), (onB.Version, onB.Attempt));
        return new TwoTabs(seen, onB, author, source);
    }

    /// <summary>画面で見ている下書きについての、正しい本文（番号つき）。</summary>
    private static (HttpMethod Method, string Url, JsonObject Body) RequestOf(string op, Doc seen, string source, Guid? requestId = null)
    {
        var (method, tail, body) = op switch
        {
            "save" => (HttpMethod.Put, "draft", SaveBodyOf(seen.As(seen.PatientId, seen.EncounterId).Text("goal", WrittenByA))),
            "copies" => (HttpMethod.Post, "draft/copies", CopyBody(seen, source, ["goal"], "goal")),
            "finalize" => (HttpMethod.Post, "finalize", FinalizeBody(seen, requestId: requestId)),
            _ => throw new ArgumentException(op),
        };
        return (method, $"{Docs}/{seen.Id}/{tail}", WithDraftNumbers(body, seen));
    }

    private static Task<HttpResponseMessage> SendAsync(Browser browser, string op, Doc seen, string source, Action<JsonObject>? edit = null, Guid? requestId = null)
    {
        var (method, url, body) = RequestOf(op, seen, source, requestId);
        edit?.Invoke(body);
        return browser.SendAsync(method, url, body);
    }

    private static void WithoutNumbers(JsonObject body)
    {
        body.Remove("versionNumber");
        body.Remove("attemptNumber");
    }

    private static async Task<string> FinalizeSeenAsync(Browser browser, Doc seen, Guid? requestId = null) =>
        (string)(await ReadAsync(await SendAsync(browser, "finalize", seen, "", requestId: requestId)))["versionId"]!;

    /// <summary>生きている下書きは書いた医師の見たままで、その番号でなら確定でき、確定するのはその文と理由。</summary>
    private async Task AssertOnlyTheSeenDraftIsFinalizedAsync(Browser author, Doc live, string goal, string? reason)
    {
        var version = await FinalizeSeenAsync(author, live);
        Assert.Equal(goal, (string)(await VersionFieldAsync(version, "goal"))["text"]!);
        Assert.Equal(1, await CountAsync("SELECT count(*) FROM documents.document_version WHERE id = @v AND version_number = @n AND draft_attempt_number = @a AND correction_reason IS NOT DISTINCT FROM @r",
            ("v", Guid.Parse(version)), ("n", live.Version), ("a", (short)live.Attempt), ("r", (object?)reason ?? DBNull.Value)));
    }

    // ---------- 再現（番号のない本文。直す前は落ちる） ----------

    /// <summary>
    /// チケットの操作：タブA で第1版の確定の窓を開いたまま、タブB で第1版を確定し、訂正を始めて理由と文を書く。タブA で［確定する］を押す・書き足した分を保存する・前回の計画から写す。
    /// 直す前は 200 で、見ていない第2版の書きかけが確定する・上書きされて訂正の理由が消える。直した後は 400 で何も変わらない。
    /// </summary>
    [Theory]
    [MemberData(nameof(AllOps))]
    [Trait("Req", "REQ-320")]
    [Trait("Req", "REQ-321")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_a_request_without_draft_numbers_never_reaches_a_correction_the_open_window_did_not_show(string op)
    {
        var w = await WorldAsync();
        var tabs = await TwoTabsAsync(w, "第1版の確定の後の訂正");
        var (before, versions) = (await DocumentsFingerprintAsync(w.Tenant), await DocVersionsAsync(w));

        using var response = await SendAsync(w.Doctor, op, tabs.SeenByA, tabs.Source, WithoutNumbers);

        Assert.True(versions == await DocVersionsAsync(w), $"タブA の窓に出ていない第2版の書きかけが確定した（応答は {(int)response.StatusCode}）");
        var now = await LoadAsync(tabs.SeenByA.Id);
        Assert.True((TextOfB, ReasonOfB) == ((string?)now["goal"]["text"], now.CorrectionReason),
            $"タブB の訂正の書きかけが変わった（応答は {(int)response.StatusCode}。理由は{(now.CorrectionReason is null ? "消えた" : "残った")}）");
        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---------- 名指しした下書きにだけ届く ----------

    [Theory]
    [MemberData(nameof(OpsAndOtherDrafts))]
    [Trait("Req", "REQ-320")]
    [Trait("Req", "REQ-321")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_a_window_left_open_on_another_draft_with_the_same_revision_is_409_and_changes_nothing(string op, string other)
    {
        var w = await WorldAsync();
        var tabs = await TwoTabsAsync(w, other);

        var (raw, _) = await RefusedAsync(w, tabs.SeenByA, 0, HttpStatusCode.Conflict, "no-open-draft", () => SendAsync(w.Doctor, op, tabs.SeenByA, tabs.Source));

        foreach (var secret in new[] { TextOfA, WrittenByA, TextOfB, ReasonOfB, CopiedGoal }) Assert.DoesNotContain(secret, raw, StringComparison.Ordinal);
        await AssertOnlyTheSeenDraftIsFinalizedAsync(tabs.Author, tabs.OnB, TextOfB, ReasonOfB);
    }

    [Theory]
    [MemberData(nameof(AllOps))]
    [Trait("Req", "REQ-320")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_numbers_of_a_draft_that_does_not_exist_are_409_and_an_older_revision_of_the_same_draft_is_still_a_revision_conflict(string op)
    {
        var w = await WorldAsync();
        var (_, source) = await FinalPlanAsync(w, goal: CopiedGoal);
        var older = await PlanAsync(w, goal: "先に書いた目標");
        var live = await SaveDocAsync(w.Doctor, older.As(older.PatientId, older.EncounterId).Text("goal", TextOfA));

        foreach (var (name, wrong) in new[] { ("versionNumber", 2), ("attemptNumber", 2) })
            await RefusedAsync(w, live, 0, HttpStatusCode.Conflict, "no-open-draft", () => SendAsync(w.Doctor, op, live, source, body => body[name] = wrong));
        await RefusedAsync(w, live, 0, HttpStatusCode.Conflict, "draft-revision-conflict", () => SendAsync(w.Doctor, op, older, source));
        await RefusedAsync(w, live, 0, HttpStatusCode.Forbidden, "not-draft-author", () => SendAsync(w.DoctorB, op, live, source)); // 番号が正しくても、書き手だけ

        await AssertOnlyTheSeenDraftIsFinalizedAsync(w.Doctor, live, TextOfA, null);
    }

    [Theory]
    [MemberData(nameof(AllOps))]
    [Trait("Req", "REQ-320")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_missing_or_malformed_numbers_are_400_and_write_nothing(string op)
    {
        var w = await WorldAsync();
        var (_, source) = await FinalPlanAsync(w, goal: CopiedGoal);
        var live = await PlanAsync(w, goal: TextOfA);
        var before = await DocumentsFingerprintAsync(w.Tenant);

        foreach (var name in new[] { "versionNumber", "attemptNumber" })
        {
            string[] bads = ["（なし）", "null", "0", "-1", "1.5", "\"1\"", "2147483648"];
            if (name == "attemptNumber") bads = [.. bads, "32768", "65537"]; // 列は smallint：桁落ちさせると 65537 が試み1に化ける
            foreach (var bad in bads)
            {
                using var response = await SendAsync(w.Doctor, op, live, source, body =>
                {
                    body.Remove(name);
                    if (bad != "（なし）") body[name] = JsonNode.Parse(bad);
                });
                var raw = await response.Content.ReadAsStringAsync(Ct);
                Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{op} の {name} = {bad} が {(int)response.StatusCode}：{raw}");
                Assert.Equal([name], JsonNode.Parse(raw)!["errors"]?.AsObject().Select(e => e.Key)); // ほかの項目の誤りの 400 ではない
            }
        }

        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
        using var accepted = await SendAsync(w.Doctor, op, live, source); // 対照：正しい番号は通る
        Assert.True(accepted.StatusCode == HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync(Ct));
    }

    // ---------- 送り直し ----------

    /// <summary>確定の応答だけが届かず、その間に別のタブで訂正が始まった（やめて始め直した場合も）。画面は同じ requestId・同じ本文で確かめ直す。</summary>
    [Theory]
    [InlineData("第1版の確定の後の訂正")]
    [InlineData("第2版の確定の後の訂正")]
    [Trait("Req", "REQ-320")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_resending_the_same_finalize_after_a_correction_was_started_returns_the_first_result_and_never_finalizes_the_correction(string other)
    {
        var w = await WorldAsync();
        var seen = await PlanAsync(w, goal: TextOfA);
        if (other == "第2版の確定の後の訂正") seen = await CorrectionAsync(w.Doctor, seen, await FinalizeDocAsync(w.Doctor, seen), TextOfA);
        var requestId = Guid.NewGuid();
        var version = await FinalizeSeenAsync(w.Doctor, seen, requestId);
        var onB = await CorrectionAsync(w.Doctor, seen, version, TextOfB);
        Assert.Equal(seen.Revision, onB.Revision);
        var before = await DocumentsFingerprintAsync(w.Tenant);

        var again = await ReadAsync(await SendAsync(w.Doctor, "finalize", seen, "", requestId: requestId));
        Assert.Equal((version, seen.Version), ((string)again["versionId"]!, (int)again["versionNumber"]!));
        Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));

        // 同じ requestId で別の下書き（版が違う・試みだけが違う）を名指ししても、1回目の結果を「その下書きが確定した」と返さない
        await RefusedAsync(w, seen, 0, HttpStatusCode.Conflict, "request-id-reused", () => SendAsync(w.Doctor, "finalize", onB, "", requestId: requestId));
        await RefusedAsync(w, seen, 0, HttpStatusCode.Conflict, "request-id-reused", () => SendAsync(w.Doctor, "finalize", seen, "", body => body["attemptNumber"] = seen.Attempt + 1, requestId));
        await AssertOnlyTheSeenDraftIsFinalizedAsync(w.Doctor, onB, TextOfB, ReasonOfB);
    }

    // ---------- 順番の入れ替え（design-and-verification.md 3.5。種は固定） ----------

    private enum Op
    {
        Reread,
        Correct,
        Save,
        Copy,
        Finalize,
        Discard,
        FinalizeOther,
    }

    private static (int Version, int Attempt, int Revision)? KeyOf(Doc? doc) => doc is null ? null : (doc.Version, doc.Attempt, doc.Revision);

    /// <summary>
    /// 同じ読みの患者2人の文書を1つずつ置き、タブA・タブB が「最後に見た下書き」を覚えたまま、読み直し・訂正・保存・写し・確定・破棄・相手の患者を名指しした確定を乱数の順に行う。
    /// 書き込みが通るのは、見ている下書き（版・試み・revision）が今の生きている下書きと同じときだけで、違えば 409 で何も変わらない。確定した版の文は、確定したタブが見ていた文。
    /// </summary>
    [Theory]
    [InlineData(1306)]
    [InlineData(13060)]
    [Trait("Req", "REQ-320")]
    [Trait("Req", "REQ-321")]
    [Trait("Hazard", "HZ-104")]
    public async Task HZ104_two_tabs_never_save_copy_into_or_finalize_a_draft_they_have_not_seen_in_any_order(int seed)
    {
        var w = await WorldAsync();
        var who = new[] { (Patient: w.P1, Encounter: w.E1), (Patient: w.P2, Encounter: w.E2) };
        var (sources, ids, live, latest, tabs) = (new string[2], new string[2], new Doc?[2], new string?[2], new Doc?[2, 2]);
        for (var side = 0; side < 2; side++)
        {
            (_, sources[side]) = await FinalPlanAsync(w, who[side].Encounter, who[side].Patient, $"写す元{side}の目標");
            live[side] = tabs[0, side] = tabs[1, side] = await PlanAsync(w, null, who[side].Encounter, who[side].Patient, $"患者{side}の目標");
            ids[side] = live[side]!.Id;
        }

        var random = new Random(seed);
        var log = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"種 {seed}："));
        var done = new HashSet<Op>();
        var sameRevision = 0;
        try
        {
            for (var step = 0; step < 60; step++)
            {
                var (tab, side) = (random.Next(2), random.Next(2));
                var (seen, now) = (tabs[tab, side], live[side]);
                var ops = new List<Op> { Op.Reread };
                if (now is null) ops.AddRange([Op.Correct, Op.Correct, Op.Correct]);
                else ops.Add(Op.FinalizeOther);
                if (now is { Version: > 1 }) ops.Add(Op.Discard);
                if (seen is not null) ops.AddRange([Op.Save, Op.Save, Op.Copy]);
                if (seen is { Version: 1 } or { CorrectionReason: not null }) ops.AddRange([Op.Finalize, Op.Finalize]); // 理由のない訂正の確定は、番号と関係なく 400
                var op = ops[random.Next(ops.Count)];
                log.Append(CultureInfo.InvariantCulture, $" {step}:{op}:タブ{tab}:文書{side}");
                var before = await DocumentsFingerprintAsync(w.Tenant);
                switch (op)
                {
                    case Op.Reread:
                        var draft = (await GetDocAsync(w.Doctor, seen ?? await LoadAsync(ids[side])))["draft"];
                        Assert.Equal(KeyOf(now), draft is null ? null : ((int)draft["versionNumber"]!, (int)draft["attemptNumber"]!, (int)draft["revision"]!)); // 画面が番号を知る口
                        tabs[tab, side] = now;
                        break;
                    case Op.Correct:
                        live[side] = tabs[tab, side] = await CorrectAsync(w.Doctor, await LoadAsync(ids[side]), latest[side]!);
                        break;
                    case Op.Discard:
                        await DiscardDocAsync(w.Doctor, now!);
                        live[side] = tabs[tab, side] = null;
                        break;
                    case Op.FinalizeOther:
                        await RefusedAsync(w, now!, 1, HttpStatusCode.Conflict, "document-context-mismatch", () => SendAsync(w.Doctor, "finalize", now!.As(who[1 - side].Patient, who[1 - side].Encounter), ""));
                        break;
                    default:
                        var name = op switch { Op.Save => "save", Op.Copy => "copies", _ => "finalize" };
                        using (var response = await SendAsync(w.Doctor, name, seen!, sources[side], body => { if (op == Op.Save && seen!.Version > 1) body["correctionReason"] = ReasonOfB; }))
                        {
                            if (KeyOf(seen) != KeyOf(now))
                            {
                                Assert.Equal(before, await DocumentsFingerprintAsync(w.Tenant));
                                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                                if (now?.Revision == seen!.Revision) sameRevision++;
                                continue;
                            }

                            var raw = await response.Content.ReadAsStringAsync(Ct);
                            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}：{raw}");
                            if (op != Op.Finalize)
                            {
                                live[side] = tabs[tab, side] = await LoadAsync(ids[side]);
                                Assert.Equal(op == Op.Save ? WrittenByA : $"写す元{side}の目標", (string)live[side]!["goal"]["text"]!);
                                break;
                            }

                            latest[side] = (string)JsonNode.Parse(raw)!["versionId"]!;
                            Assert.Equal((string)seen!["goal"]["text"]!, (string)(await VersionFieldAsync(latest[side]!, "goal"))["text"]!);
                            live[side] = tabs[tab, side] = null;
                        }

                        break;
                }

                done.Add(op);
            }

            // 種の選び方の確かめ：どの操作も1回は通り、revision だけが同じ別の下書きに送って断られた場合（この穴）も通っている
            Assert.Equal(Enum.GetValues<Op>(), done.Order());
            Assert.True(sameRevision > 0, "revision だけが同じ別の下書きに送る場面を通っていない");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{log}\n{ex}");
        }
    }
}
