using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #543（リスクA）の受入試験 MD-V7 の API の側：送る窓で見た内容と、送る内容が同じであること（billing-link-m3-ui.md 14.5・14.10 の1、UI-5-2）。
/// 下見の <c>contentsVersion</c> を送信の本文の <c>expectedContentsVersion</c> で受け、受付のロックの後に比べ、違えば何も書かずに 409 <c>contents-changed</c>。
/// 番号（1〜8）は設計担当の答えの「足す試験」。8（自動の送信は印なしで通る）は、既にある BL8-06（Issue434AutoSendOnFinalizeTests）が背景の処理の本物の手順で確かめているので
/// 書き直さず、ここでは「本文の値で自動を名乗っても守りを外せない」（セキュリティの R2）だけを確かめる。
/// 危険事象：HZ-111（主）、HZ-106。
/// </summary>
public sealed class Issue543ContentsVersionTests : Issue543ScreenBase
{
    private static readonly string[] ProblemKeys = ["type", "title", "status", "traceId"];

    private const string RxCorrection = "処方の訂正の確定（量だけの変更）";

    private sealed record Full(Ready543 R, Ng543 Ng, Disease543 Disease);

    /// <summary>処方2件・病名1件・当日の検査の指示2件・確定した栄養指導の記録1件の受付（来院は受理済み。中途データは未送信）。</summary>
    private async Task<Full> FullAsync(Setup? setup = null, Person429? patient = null)
    {
        Disease543? disease = null;
        var r = await Ready543Async(prescriptions: m => [[OnceLine(m)], [PrnLine(m)]], labs: [Lab(SameDay, Hba1c), Lab(SameDay, Fpg)], setup: setup, patient: patient,
            beforeRecordFinalized: async (s, p, e) => disease = await AddDiseaseAsync(s, p, e));
        return new Full(r, await FinalizedNgAsync(r), disease!);
    }

    /// <summary>見た後に起きる変更を1つ行い、変更の後に送られるはずの版の集まりを返す。</summary>
    private async Task<Guid[]> ChangeAsync(Full full, string change)
    {
        var (r, ng, disease) = full;
        var rx = r.R.Prescriptions.Select(x => x.VersionId).ToList();
        var labs = r.Labs.Select(l => l.VersionId!).ToList();
        var nutrition = ng.VersionId;
        var diseases = new List<string> { disease.VersionId };
        switch (change)
        {
            case "処方の取消":
                await CancelRxAsync(r, r.R.Prescriptions[0]);
                rx.RemoveAt(0);
                break;
            case RxCorrection: // 処方の ID も行の数も同じで、版と量だけが変わる（HZ-111。印の材料が処方の ID だけだと、ここで落ちる）
                rx[0] = (await CorrectRxAsync(r, r.R.Prescriptions[0], Line(r.R.M, 1, DrugA, Uniform("3")))).VersionId; // OnceLine の1回量 1.5錠を3錠に
                break;
            case "病名の取消": // 設計担当の答えの試験1は「病名の追加」だが、送れる受付（記録の確定の後）には病名を付けられない（409 encounter-examination-finished）ので、確定の後に起きうる変更（取消）で確かめる
                await CancelDiseaseAsync(r, disease);
                diseases.Clear();
                break;
            case "当日の検査の取消":
                await CancelLabOkAsync(r, r.LabOf(Fpg));
                labs.Remove(r.LabOf(Fpg).VersionId!);
                break;
            case "栄養指導の記録の訂正の確定":
                nutrition = (await CorrectNgAsync(r, ng)).VersionId;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, null);
        }

        return rx.Concat(labs).Concat(diseases).Append(nutrition).Select(Guid.Parse).Order().ToArray();
    }

    // ======================= 1：見た後の変更で止まる =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "543")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    [InlineData("処方の取消")]
    [InlineData(RxCorrection)]
    [InlineData("病名の取消")]
    [InlineData("当日の検査の取消")]
    [InlineData("栄養指導の記録の訂正の確定")]
    public async Task MDV7_1_a_send_after_the_seen_contents_changed_is_409_contents_changed_writes_and_sends_nothing_and_passes_after_looking_again(string change)
    {
        var full = await FullAsync();
        var r = full.R;
        var seen = await LookAsync(r.S.Clerk, r.EncounterId);
        var expected = await ChangeAsync(full, change);
        var before = await Written543Async(r.S.Tenant);

        var text = await AssertRefusedAsync(await PostMdAsync(r, seen), "contents-changed", r, before, submits: 0);

        // 本文は種類・題・状態だけ。新しい印も中身も返さない（返すと、見直さずに送り直す作りができる。栄養指導の記録の中身は REQ-701）
        Assert.All(JsonNode.Parse(text)!.AsObject().Select(x => x.Key), key => Assert.Contains(key, ProblemKeys));
        Assert.Empty(ReceivedRaw(r.S.Tenant.Id));
        var again = await LookAsync(r.S.Clerk, r.EncounterId);
        Assert.NotEqual(seen, again);
        Assert.DoesNotContain(again, text, StringComparison.Ordinal);

        // 見直した内容の印なら送れ、送った明細は見直した内容
        var state = await StateAsync(await PostMdAsync(r, again), HttpStatusCode.OK);
        Assert.Equal("accepted", Status(state));
        Assert.Equal(expected, await SentVersionsAsync(SubmissionIdOf(state)));
        Assert.Single(ReceivedRaw(r.S.Tenant.Id));
        if (change == RxCorrection)
        {
            // 訂正した処方の1行は、新しい版と訂正した後の量（1回3錠・1日3回＝1日量 9錠）で送られ、訂正の前の量（4.5錠）は残らない。行の数は変わらない
            var rows = await DrugItemRowsAsync(r.EncounterId);
            Assert.Equal(2, rows.Count);
            var corrected = Assert.Single(rows, x => x.PrescriptionId == Guid.Parse(r.R.Prescriptions[0].PrescriptionId));
            Assert.Equal(9m, corrected.Amount);
            Assert.NotEqual(Guid.Parse(r.R.Prescriptions[0].VersionId), corrected.VersionId);
        }

        // 印の値はログに出さない
        foreach (var line in Logs.Lines)
            Assert.False(line.Contains(seen, StringComparison.Ordinal) || line.Contains(again, StringComparison.Ordinal), $"ログに内容の印が出ている：{line}");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "543")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task MDV7_1_when_the_visit_link_changed_after_looking_the_send_is_409_contents_changed()
    {
        // どのレセコンの受付へ送るかも、窓で確かめた内容（HZ-106）。付け替えの操作は今はないので、管理用の接続で結び付けの行の ID を替える（別の結び付けになった形）
        var (r, _, _) = await FullAsync();
        var seen = await LookAsync(r.S.Clerk, r.EncounterId);
        await ExecAdminAsync("SET session_replication_role = replica; UPDATE billing_link.visit_link SET id = gen_random_uuid() WHERE encounter_id = @e", ("e", Guid.Parse(r.EncounterId)));
        Assert.NotEqual(seen, await LookAsync(r.S.Clerk, r.EncounterId));
        var before = await Written543Async(r.S.Tenant);

        await AssertRefusedAsync(await PostMdAsync(r, seen), "contents-changed", r, before, submits: 0);
    }

    // ======================= 2：レセコンの一覧を読んでいる間の変更 =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "543")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task MDV7_2_a_change_while_the_receipt_side_list_is_being_read_is_caught_by_the_second_comparison()
    {
        // 1回目の比べは通る。送る前の確かめ（6.1 の手順7a）でトランザクションを抜けて一覧を読んでいる間に、医師が処方を取消す（入り直しの比べを外すと落ちる）
        var (r, _, _) = await FullAsync();
        var seen = await LookAsync(r.S.Clerk, r.EncounterId);
        var held = Hold("FindMedicalDataAsync");
        var request = PostMdAsync(r, seen);
        string before;
        try
        {
            await held.EnteredAsync(request);
            await CancelRxAsync(r, r.R.Prescriptions[0]);
            before = await Written543Async(r.S.Tenant);
        }
        finally
        {
            held.Release();
        }

        await AssertRefusedAsync(await request, "contents-changed", r, before, submits: 0);
        Assert.Empty(ReceivedRaw(r.S.Tenant.Id));
    }

    // ======================= 3：同じ鍵の確かめ直し =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "543")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task MDV7_3_the_same_key_and_body_after_the_contents_changed_still_returns_the_current_state_200_and_sends_once()
    {
        // 結果が分からない後の確かめ直し（14.5）。届いた後に内容が変わっていても、409 にすると「送れたか」が分からなくなる
        var (r, ng, _) = await FullAsync();
        var seen = await LookAsync(r.S.Clerk, r.EncounterId);
        var key = Guid.NewGuid();
        var first = await StateAsync(await PostMdAsync(r, seen, key), HttpStatusCode.OK);
        await CorrectNgAsync(r, ng);
        await CancelLabOkAsync(r, r.LabOf(Hba1c));
        var before = await Written543Async(r.S.Tenant);

        var again = await StateAsync(await PostMdAsync(r, seen, key), HttpStatusCode.OK);

        Assert.Equal(SubmissionIdOf(first), SubmissionIdOf(again));
        Assert.Equal("accepted", Status(again));
        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Single(ReceivedRaw(r.S.Tenant.Id));
        Assert.Equal(1, CallsOf("SubmitMedicalDataAsync"));
    }

    // ======================= 4：止まる理由が先 =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "543")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-170")]
    [InlineData("open-prescription-correction")]
    [InlineData("open-nutrition-record-drafts")]
    public async Task MDV7_4_when_a_reason_to_stop_appears_after_looking_the_409_names_that_reason_and_the_preview_has_no_contents_version(string code)
    {
        // 内容も変わった（検査の取消）うえで止まる理由ができた：contents-changed でなく、片付ける相手が分かる理由を返す
        var (r, ng, _) = await FullAsync();
        var seen = await LookAsync(r.S.Clerk, r.EncounterId);
        await CancelLabOkAsync(r, r.LabOf(Fpg));
        if (code == "open-prescription-correction") await StartRxCorrectionAsync(r, r.R.Prescriptions[0]);
        else await NgCorrectionDraftAsync(r.S, r.EncounterId, r.PatientId, ng, 45);
        var before = await Written543Async(r.S.Tenant);

        await AssertRefusedAsync(await PostMdAsync(r, seen), code, r, before, submits: 0);

        var preview = await PreviewOkAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal([code], BlockersOf(preview));
        Assert.True(preview.AsObject().ContainsKey("contentsVersion") && preview["contentsVersion"] is null, "止まる理由がある下見の contentsVersion は null（送れる印を渡さない）");
    }

    // ======================= 5：印がない・形が違う・別の受付の印 =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "543")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    [InlineData("（項目なし）")]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("\"AAAA\"")]
    [InlineData("\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"")] // 44文字
    [InlineData("\"AAAAAAAAAAAAAAAAAAAAA+AAAAAAAAAAAAAAAAAAAAA\"")] // Base64url にない文字
    [InlineData("1")]
    [InlineData("[\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"]")]
    public async Task MDV7_5_a_send_without_a_wellformed_contents_version_is_400_and_nothing_is_written_or_asked(string value)
    {
        var (r, _, _) = await FullAsync();
        var before = await Written543Async(r.S.Tenant);
        var finds = CallsOf("FindMedicalDataAsync");
        foreach (var replaces in new[] { null, Guid.NewGuid().ToString() }) // 最初の送信と新しい世代のどちらの本文でも（14.5）
        {
            var body = new JsonObject { ["patientId"] = r.PatientId, ["idempotencyKey"] = Guid.NewGuid().ToString() };
            if (replaces is not null) body["replacesSubmissionId"] = replaces;
            if (value != "（項目なし）") body["expectedContentsVersion"] = JsonNode.Parse(value);

            var response = await r.S.Clerk.PostAsync(MdPath(r.EncounterId), body);

            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"印 {value}（新しい世代：{replaces is not null}）が {(int)response.StatusCode}");
            Assert.Contains("expectedContentsVersion", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal); // どの項目の誤りかを示す
        }

        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
        Assert.Equal(finds, CallsOf("FindMedicalDataAsync"));
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "543")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    [InlineData("automatic", "true")]
    [InlineData("sendTrigger", "\"on_physician_finalize\"")]
    [InlineData("requestedByKind", "\"auto_on_finalize\"")]
    [InlineData("actorKind", "\"system\"")]
    public async Task MDV7_8_a_staff_send_that_claims_to_be_automatic_in_its_body_still_needs_the_contents_version_and_is_400(string name, string value)
    {
        // 自動の送信を対象外にする見分けは、サーバーの中の引数だけで決める（セキュリティの R2）
        var (r, _, _) = await FullAsync();
        var before = await Written543Async(r.S.Tenant);

        var response = await r.S.Clerk.PostAsync(MdPath(r.EncounterId), new JsonObject
        {
            ["patientId"] = r.PatientId, ["idempotencyKey"] = Guid.NewGuid().ToString(), [name] = JsonNode.Parse(value),
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "543")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task MDV7_5_the_contents_version_seen_for_another_patients_encounter_is_409_contents_changed()
    {
        // 同じ読み・同じ生年月日の別の患者の、同じ形の内容の受付。別の画面で見た印を、この受付の送信に使えない
        var (p1, _, _) = await FullAsync();
        var twin = await TwinPatientAsync(p1.S, 2, new Person429(p1.PatientId, p1.R.ZeroNumber, (string)Distinct(1)["nameKana"]!,
            DateOnly.ParseExact((string)Distinct(1)["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)), NewNumber());
        var (p2, _, _) = await FullAsync(p1.S, twin);
        var seenP1 = await LookAsync(p1.S.Clerk, p1.EncounterId);
        var seenP2 = await LookAsync(p1.S.Clerk, p2.EncounterId);
        Assert.NotEqual(seenP1, seenP2);
        var before = await Written543Async(p1.S.Tenant);

        await AssertRefusedAsync(await PostMdAsync(p1, seenP2), "contents-changed", p1, before, submits: 0);
    }

    [Fact]
    [Trait("Issue", "543")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-106")]
    public async Task MDV7_5_another_clinics_encounter_is_404_before_the_contents_version_is_looked_at_and_equals_an_unknown_encounter()
    {
        // 印の 400 が先に返ると、受付があるかどうかを推し量れる（404 が先。設計担当の答えの表の1行目）。今の口でも成り立つ回帰の守り
        var (other, _, _) = await FullAsync();
        var mine = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        foreach (var seen in new[] { null, "AAAA", ShapeOnlyContentsVersion })
        {
            var foreign = await PostMdAsync(mine.Clerk, other.EncounterId, other.PatientId, seen);
            var unknown = await PostMdAsync(mine.Clerk, Guid.NewGuid().ToString(), other.PatientId, seen);
            Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (foreign.StatusCode, unknown.StatusCode));
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await foreign.Content.ReadAsStringAsync(Ct), await unknown.Content.ReadAsStringAsync(Ct)));
        }

        Assert.Equal(0, await MdSubmissionsAsync(other.S.Tenant));
    }

    // ======================= 6：新しい世代 =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "543")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    public async Task MDV7_6_the_new_generation_after_a_deletion_is_also_stopped_when_the_seen_contents_changed()
    {
        var (r, ng, disease) = await FullAsync();
        var md = await SendMdIdAsync(r.X);
        ng = await CorrectNgAsync(r, ng);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.X, md)).StatusCode);
        var seen = await LookAsync(r.S.Clerk, r.EncounterId);
        await CancelRxAsync(r, r.R.Prescriptions[0]); // 窓を開いた後に、医師が処方を取消した
        var before = await Written543Async(r.S.Tenant);
        var submits = CallsOf("SubmitMedicalDataAsync");

        await AssertRefusedAsync(await PostMdAsync(r, seen, replaces: md), "contents-changed", r, before, submits);
        Assert.Single(await MdGenerationsAsync(r.EncounterId));

        var again = await LookAsync(r.S.Clerk, r.EncounterId);
        var state = await StateAsync(await PostMdAsync(r, again, replaces: md), HttpStatusCode.OK);
        Assert.Equal("accepted", Status(state));
        Assert.Equal(new[] { r.R.Prescriptions[1].VersionId, r.LabOf(Hba1c).VersionId!, r.LabOf(Fpg).VersionId!, disease.VersionId, ng.VersionId }.Select(Guid.Parse).Order(),
            await SentVersionsAsync(SubmissionIdOf(state)));
    }

    // ======================= 7：送る内容でないものだけの変更 =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "543")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    [InlineData("医師の記録の訂正")]
    [InlineData("送らない検査の取消")]
    public async Task MDV7_7_a_change_outside_the_sent_contents_does_not_change_the_contents_version_and_the_send_passes(string change)
    {
        var (r, _, _) = await FullAsync();
        var (earlier, ldl) = await EarlierEncounterWithLabAsync(r.S, r.PatientId, 28, Lab(NextVisit, Ldl)); // 送らない検査（前の受付の指示）
        Assert.Contains(LabNames[Ldl], Plain((await PreviewOkAsync(r.S.Clerk, r.EncounterId))["labsNotSent"]), StringComparison.Ordinal);
        var seen = await LookAsync(r.S.Clerk, r.EncounterId);
        if (change == "医師の記録の訂正") await CorrectRecordAsync(r.X, r.X.RecordVersionId);
        else await CancelLabOkAsync(r.S, r.PatientId, earlier, ldl);

        Assert.Equal(seen, await LookAsync(r.S.Clerk, r.EncounterId));
        Assert.Equal("accepted", Status(await StateAsync(await PostMdAsync(r, seen), HttpStatusCode.OK)));
    }

    // ======================= 順番の試験（design-and-verification.md 3.5） =======================

    /// <summary>
    /// 見る・変える・止まる理由を作る／片付ける・送る・削除を、種を固定した乱数で並べて流し、送信ごとに次を確かめる。
    /// (1) 送信が通る ⇔ 止まる理由がなく、最後に見た内容と今の内容が同じ。(2) 通った送信の明細 ＝ 最後に見た内容。(3) 断られた送信は何も書かず、レセコンへ送らない。
    /// 落ちたら、種と操作の列（操作の種類と順番だけ）を失敗の文に出す。
    /// </summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Issue", "543")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    [InlineData(1020)]
    [InlineData(10201)]
    [InlineData(10202)]
    public async Task MDV7_in_any_order_of_looks_changes_drafts_deletions_and_sends_only_the_last_seen_contents_are_ever_sent(int seed)
    {
        var random = new Random(seed);
        var r = await Ready543Async(prescriptions: m => [[OnceLine(m)], [PrnLine(m)]], labs: [Lab(SameDay, Hba1c), Lab(SameDay, Fpg), Lab(SameDay, Hdl)]);
        var labs = r.Labs.ToList();
        var nutrition = new List<Ng543>();
        RxDraft? draft = null;
        (string Version, Guid[] Contents)? look = null;
        string? md = null; // 最大の世代
        var deleted = false;
        var sentContents = Array.Empty<Guid>();
        int passed = 0, changed = 0;
        var ops = new List<string>();
        string Fail(string what) => $"種 {seed}、操作の列 [{string.Join(", ", ops)}]：{what}";
        Guid[] Now() => r.R.Prescriptions.Select(x => x.VersionId).Concat(labs.Select(l => l.VersionId!)).Concat(nutrition.Select(n => n.VersionId)).Select(Guid.Parse).Order().ToArray();

        async Task RunAsync(string op)
        {
            ops.Add(op);
            switch (op)
            {
                case "look":
                    var preview = await PreviewOkAsync(r.S.Clerk, r.EncounterId);
                    var version = (string?)preview["contentsVersion"];
                    Assert.True(draft is null == version is not null, Fail($"止まる理由の有無と印の有無が合わない（印 {(version is null ? "なし" : "あり")}）"));
                    if (version is not null) look = (version, Now());
                    break;
                case "cancel_lab":
                    var lab = labs[random.Next(labs.Count)];
                    await CancelLabOkAsync(r, lab);
                    labs.Remove(lab);
                    break;
                case "finalize_nutrition":
                    nutrition.Add(await FinalizedNgAsync(r));
                    break;
                case "correct_nutrition":
                    var i = random.Next(nutrition.Count);
                    nutrition[i] = await CorrectNgAsync(r, nutrition[i], 31 + ops.Count);
                    break;
                case "void_nutrition":
                    var j = random.Next(nutrition.Count);
                    await VoidNgAsync(r, nutrition[j]);
                    nutrition.RemoveAt(j);
                    break;
                case "open_correction":
                    draft = await StartRxCorrectionAsync(r, r.R.Prescriptions[0]);
                    break;
                case "discard_correction":
                    await DiscardRxCorrectionAsync(r, draft!);
                    draft = null;
                    break;
                case "delete":
                    var removal = await DeleteMdAsync(r.X, md!);
                    Assert.True(removal.StatusCode == HttpStatusCode.OK, Fail($"削除が {(int)removal.StatusCode}"));
                    deleted = true;
                    break;
                case "send":
                    var before = await Written543Async(r.S.Tenant);
                    var submits = CallsOf("SubmitMedicalDataAsync");
                    var response = await PostMdAsync(r, look!.Value.Version, replaces: md);
                    var text = await response.Content.ReadAsStringAsync(Ct);
                    var code = draft is not null ? "open-prescription-correction" : look.Value.Contents.SequenceEqual(Now()) ? null : "contents-changed";
                    if (code is not null)
                    {
                        Assert.True(response.StatusCode == HttpStatusCode.Conflict && (string?)JsonNode.Parse(text)!["type"] == Problem(code), Fail($"409 {code} のはずが {(int)response.StatusCode}: {text}"));
                        Assert.True(before == await Written543Async(r.S.Tenant), Fail("断られた送信が台帳か監査を変えた"));
                        Assert.True(submits == CallsOf("SubmitMedicalDataAsync"), Fail("断られた送信がレセコンへ送られた"));
                        if (code == "contents-changed") changed++;
                        break;
                    }

                    Assert.True(response.StatusCode == HttpStatusCode.OK, Fail($"見た内容のままの送信が {(int)response.StatusCode}: {text}"));
                    md = await LatestMdAsync(r.EncounterId);
                    deleted = false;
                    sentContents = look.Value.Contents;
                    var sent = await SentVersionsAsync(md!);
                    Assert.True(sentContents.SequenceEqual(sent), Fail("送った明細が、最後に見た内容と違う"));
                    passed++;
                    break;
            }
        }

        for (var step = 0; step < 16; step++)
        {
            var canSend = look is not null && (md is null || deleted);
            var candidates = new List<string> { "look", "look", "finalize_nutrition", draft is null ? "open_correction" : "discard_correction" };
            if (labs.Count > 0) candidates.Add("cancel_lab");
            if (nutrition.Count > 0) candidates.AddRange(["correct_nutrition", "void_nutrition"]);
            if (canSend) candidates.AddRange(["send", "send", "send"]);
            if (md is not null && !deleted && draft is null && !sentContents.SequenceEqual(Now())) candidates.AddRange(["delete", "delete"]);
            await RunAsync(candidates[random.Next(candidates.Count)]);
        }

        // どの種でも、「見た後に変わった」の断りと、見直した後の送信が1回ずつは入る
        if (draft is not null) await RunAsync("discard_correction");
        if (md is not null && !deleted)
        {
            await RunAsync("finalize_nutrition");
            await RunAsync("delete");
        }

        await RunAsync("look");
        await RunAsync("finalize_nutrition");
        await RunAsync("send");
        await RunAsync("look");
        await RunAsync("send");
        Assert.True(changed >= 1 && passed >= 1, Fail($"断り {changed}回・送信 {passed}回"));
    }
}
