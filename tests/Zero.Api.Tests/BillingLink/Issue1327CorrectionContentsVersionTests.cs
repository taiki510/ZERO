using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1327（リスクA）の受入試験の API の側：［レセコンで直した］の記録が、職員の見ていない後の訂正まで「直した」にしないこと（HZ-111）。
/// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト。実装がないと落ちる試験に Status=Pending を付けた。実装の PR で外す）。
/// 設計：#1327 のコメント「【画面の設計】［レセコンで直した］を、職員が見た内容と照らす」の1節・5節と、設計担当の「【相談】への答え」の1〜6節。
/// 台帳の応答（<c>GET …/billing-submissions</c>）の一番外側の <c>correctionContentsVersion</c> を、記録の本文の <c>expectedCorrectionContentsVersion</c> で受け、
/// 受付のロックの後に比べ、違えば何も書かずに 409 <c>contents-changed</c>。印の中身と長さは約束でないので、試験は読んだ値をそのまま送る。
/// 照らしを名乗る試験は、補助（<see cref="Issue431Base.ResolveAsync"/>）を使わず、印を自分で渡す。架空の値だけを使う。
/// </summary>
public sealed class Issue1327CorrectionContentsVersionTests : Issue543ScreenBase
{
    private const string RecordChange = "診察の記録の訂正";
    private const string RxChange = "処方の訂正（量だけ）";
    private const string DiseaseChange = "病名の取消";
    private const string LabChange = "当日の検査の指示の取消";
    private const string NutritionChange = "栄養指導の記録の訂正";

    private static readonly string[] ProblemKeys = ["type", "title", "status", "traceId"];

    /// <summary>受付の「直した」の行が写すもの（診察の記録の変更の数と、処方・病名・検査・栄養指導の版の集まり）。</summary>
    private sealed record Copies(int Records, Guid[] Rx, Guid[] Diseases, Guid[] Labs, Guid[] Nutrition)
    {
        public bool Same(Copies other) => Records == other.Records && Rx.SequenceEqual(other.Rx) && Diseases.SequenceEqual(other.Diseases) && Labs.SequenceEqual(other.Labs)
            && Nutrition.SequenceEqual(other.Nutrition);

        public string Show() => $"記録 {Records}、処方 {Rx.Length}、病名 {Diseases.Length}、検査 {Labs.Length}、栄養指導 {Nutrition.Length}";
    }

    /// <summary>
    /// 処方2件・病名1件・当日の検査の指示2件・確定した栄養指導の記録1件の受付（来院は受理済み）と、試験の中で変えていく今の版。
    /// </summary>
    private sealed class Scene(Ready543 r, Ng543 ng, Disease543 disease)
    {
        public Ready543 R { get; } = r;

        public string RecordVersion { get; set; } = r.X.RecordVersionId;

        /// <summary>診察の記録の変更の数（最初の確定も1つに数える。IEncounterRecordFacts の ChangeCount）。</summary>
        public int RecordChanges { get; set; } = 1;

        public List<Rx430> Rx { get; } = [.. r.R.Prescriptions];

        public List<Disease543> Diseases { get; } = [disease];

        public List<Lab543> Labs { get; } = [.. r.Labs];

        public List<Ng543> Nutrition { get; } = [ng];

        public string Md { get; set; } = "";
    }

    private async Task<Scene> SceneAsync(bool send = true, Setup? setup = null, Person429? patient = null)
    {
        Disease543? disease = null;
        var r = await Ready543Async(prescriptions: m => [[OnceLine(m)], [PrnLine(m)]], labs: [Lab(SameDay, Hba1c), Lab(SameDay, Fpg)], setup: setup, patient: patient,
            beforeRecordFinalized: async (s, p, e) => disease = await AddDiseaseAsync(s, p, e));
        var scene = new Scene(r, await FinalizedNgAsync(r), disease!);
        if (send) scene.Md = await SendMdIdAsync(r.X);
        return scene;
    }

    private async Task ChangeAsync(Scene x, string change)
    {
        var r = x.R;
        switch (change)
        {
            case RecordChange:
                x.RecordVersion = await CorrectRecordAsync(r.X, x.RecordVersion);
                x.RecordChanges++;
                break;
            case RxChange: // 処方の ID も行の数も同じで、版と量だけが変わる
                x.Rx[0] = await CorrectRxAsync(r, x.Rx[0], Line(r.R.M, 1, DrugA, Uniform("3")));
                break;
            case DiseaseChange:
                await CancelDiseaseAsync(r, x.Diseases[0]);
                x.Diseases.RemoveAt(0);
                break;
            case LabChange:
                await CancelLabOkAsync(r, x.Labs[0]);
                x.Labs.RemoveAt(0);
                break;
            case NutritionChange:
                x.Nutrition[0] = await CorrectNgAsync(r, x.Nutrition[0], x.Nutrition[0].Minutes + 15);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, null);
        }
    }

    private static string PartOf(string change) => change switch
    {
        RecordChange => "records",
        RxChange => "prescriptions",
        DiseaseChange => "diseases",
        LabChange => LabPart,
        NutritionChange => NutritionPart,
        _ => throw new ArgumentOutOfRangeException(nameof(change), change, null),
    };

    /// <summary>今の版の集まり（試験の側の数え）。</summary>
    private static Copies Now(Scene x)
    {
        static Guid[] Sorted(IEnumerable<string> ids) => ids.Select(Guid.Parse).Order().ToArray();
        return new Copies(x.RecordChanges, Sorted(x.Rx.Select(v => v.VersionId)), Sorted(x.Diseases.Select(d => d.VersionId)), Sorted(x.Labs.Select(l => l.VersionId!)),
            Sorted(x.Nutrition.Select(n => n.VersionId)));
    }

    // ---------- 口 ----------

    /// <summary>台帳を読み、職員が見た内容の印を返す。応答の一番外側に、空でない文字列がなければ落ちる。</summary>
    private static async Task<string> SeeAsync(Browser browser, string encounterId)
    {
        var ledger = await GetBillingOkAsync(browser, encounterId);
        Assert.True(ledger.AsObject().ContainsKey(CorrectionVersion), $"台帳の応答の一番外側に {CorrectionVersion} がない（設計担当の答えの2節）");
        var version = ledger[CorrectionVersion] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
        Assert.False(string.IsNullOrEmpty(version), $"記録の基準の送信がある受付の {CorrectionVersion} が空");
        return version!;
    }

    private static Task<string> SeeAsync(Ready543 r) => SeeAsync(r.S.Clerk, r.EncounterId);

    /// <summary>「直した」の本文。<paramref name="seen"/> が null なら印の項目を付けない。</summary>
    private static JsonObject FixedBody(string patientId, string submissionId, string? seen, Guid? key = null)
    {
        var body = new JsonObject
        {
            ["patientId"] = patientId, ["kind"] = "fixed_at_receipt", ["submissionId"] = submissionId, ["idempotencyKey"] = (key ?? Guid.NewGuid()).ToString(),
        };
        if (seen is not null) body[ExpectedCorrectionVersion] = seen;
        return body;
    }

    private static string FixedPath(string encounterId) => $"{Enc}/{encounterId}/billing-manual-resolutions";

    private static Task<HttpResponseMessage> FixAsync(Ready543 r, string submissionId, string? seen, Guid? key = null) =>
        r.S.Clerk.PostAsync(FixedPath(r.EncounterId), FixedBody(r.PatientId, submissionId, seen, key));

    private static async Task FixOkAsync(Ready543 r, string submissionId, string seen, Guid? key = null)
    {
        var response = await FixAsync(r, submissionId, seen, key);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"見た内容のままの記録が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>409 <paramref name="code"/> で断られ、台帳・監査・受付の状態も、レセコンへの呼び出しも変わらないこと。応答の本文を返す。</summary>
    private async Task<string> RefusedAsync(HttpResponseMessage response, string code, Ready543 r, string before)
    {
        var text = await AssertRefusedAsync(response, code, r, before, CallsOf("SubmitMedicalDataAsync"));
        // 本文は種類・題・状態だけ。新しい印も中身も返さない（返すと、見直さずに記録し直す作りができる）
        Assert.All(JsonNode.Parse(text)!.AsObject().Select(p => p.Key), name => Assert.Contains(name, ProblemKeys));
        return text;
    }

    /// <summary>受付の最後の「直した」の行の写し。</summary>
    private async Task<Copies> LastCopiesAsync(string encounterId)
    {
        var row = (await RowsAdminAsync("""
            SELECT record_change_count, prescription_versions, disease_versions, lab_order_versions, nutrition_record_versions
            FROM billing_link.manual_resolution WHERE encounter_id = @e AND kind = 'fixed_at_receipt' ORDER BY seq DESC LIMIT 1
            """, ("e", Guid.Parse(encounterId)))).Single();
        Guid[] Ids(string name) => ((Guid[])row[name]!).Order().ToArray();
        return new Copies(Convert.ToInt32(row["record_change_count"], CultureInfo.InvariantCulture), Ids("prescription_versions"), Ids("disease_versions"), Ids("lab_order_versions"),
            Ids("nutrition_record_versions"));
    }

    // ======================= 受入条件1・2：見た後に変わったら記録せず、印が残る =======================

    [Theory]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Status", "Pending")]
    [InlineData(RecordChange)]
    [InlineData(RxChange)]
    [InlineData(DiseaseChange)]
    [InlineData(LabChange)]
    [InlineData(NutritionChange)]
    public async Task CV1_a_change_after_the_staff_looked_is_409_contents_changed_nothing_is_recorded_the_mark_stays_and_looking_again_passes(string change)
    {
        var x = await SceneAsync();
        var r = x.R;
        await ChangeAsync(x, RecordChange); // 職員がレセコンを直した分の訂正
        var seen = await SeeAsync(r);
        await ChangeAsync(x, change); // 見た後の変更
        var parts = new[] { "records", PartOf(change) }.Distinct().ToArray();
        AssertParts(await ChangedPartsAsync(r.X), "見た後の変更の後", parts);
        var before = await Written543Async(r.S.Tenant);

        var text = await RefusedAsync(await FixAsync(r, x.Md, seen), "contents-changed", r, before);

        Assert.Equal(0, await ManualResolutionsAsync(r.S.Tenant));
        AssertParts(await ChangedPartsAsync(r.X), "断られた記録の後（印は残る）", parts);
        var again = await SeeAsync(r);
        Assert.NotEqual(seen, again);
        Assert.DoesNotContain(again, text, StringComparison.Ordinal);

        // 見直した内容の印なら記録でき、写しは見直した内容、印は消える
        await FixOkAsync(r, x.Md, again);
        Assert.Equal(1, await ManualResolutionsAsync(r.S.Tenant));
        var copies = await LastCopiesAsync(r.EncounterId);
        Assert.True(Now(x).Same(copies), $"「直した」の写しが見た内容と違う。期待 {Now(x).Show()}、実際 {copies.Show()}");
        AssertParts(await ChangedPartsAsync(r.X), "見直した後の記録の後");

        // 印の値はログ・監査に出さない（同1節）
        foreach (var line in Logs.Lines)
            Assert.False(line.Contains(seen, StringComparison.Ordinal) || line.Contains(again, StringComparison.Ordinal), $"ログに内容の印が出ている：{line}");
        foreach (var version in new[] { seen, again }) Assert.False(await AuditRowsContainAsync(r.S.Tenant, version), "監査に内容の印が出ている");
    }

    [Theory]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Status", "Pending")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CV2_when_the_contents_went_back_to_what_was_sent_the_answer_is_contents_changed_not_nothing_to_resolve(bool deletionRejected)
    {
        // 栄養指導の確定 → 職員が見てレセコンに足す → その記録の取消。版の集まりが送ったときと同じに戻り、「送った後に変わった」の印も消えるが、レセコンには余分な内容が残っている（3節）
        var r = await Ready543Async();
        var md = await SendMdIdAsync(r.X);
        if (deletionRejected)
        {
            Respond("DeleteMedicalDataAsync", "Rejected", "90");
            Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.X, md)).StatusCode);
        }

        var ng = await FinalizedNgAsync(r);
        AssertParts(await ChangedPartsAsync(r.X), "栄養指導の確定の後", NutritionPart);
        var seen = await SeeAsync(r);
        await VoidNgAsync(r, ng);
        AssertParts(await ChangedPartsAsync(r.X), "栄養指導の記録の取消の後");
        var before = await Written543Async(r.S.Tenant);

        await RefusedAsync(await FixAsync(r, md, seen), "contents-changed", r, before);

        Assert.Equal(0, await ManualResolutionsAsync(r.S.Tenant));
    }

    // ======================= 受入条件3：同じ鍵の確かめ直し・二重に送る =======================

    [Fact]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Status", "Pending")]
    public async Task CV3_the_same_key_after_the_first_was_recorded_and_the_contents_changed_returns_200_records_once_and_the_mark_of_the_later_change_stays()
    {
        var x = await SceneAsync();
        var r = x.R;
        await ChangeAsync(x, RecordChange);
        var seen = await SeeAsync(r);
        var key = Guid.NewGuid();
        var first = await FixAsync(r, x.Md, seen, key);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstBody = await first.Content.ReadAsStringAsync(Ct);
        var copies = await LastCopiesAsync(r.EncounterId);
        await ChangeAsync(x, RecordChange); // 応答が届かなかった間に、医師がもう一度訂正した
        await ChangeAsync(x, LabChange);
        var before = await Written543Async(r.S.Tenant);

        // 同じ印のままでも、読み直した印でも、同じ鍵なら印を比べずに今の状態を返す（3節の4）
        foreach (var version in new[] { seen, await SeeAsync(r) })
        {
            var again = await FixAsync(r, x.Md, version, key);
            var text = await again.Content.ReadAsStringAsync(Ct);
            Assert.True(again.StatusCode == HttpStatusCode.OK, $"済んだ記録の確かめ直しが {(int)again.StatusCode}: {text}");
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(firstBody), JsonNode.Parse(text)), $"確かめ直しの応答が最初と違う：{firstBody} / {text}");
        }

        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(1, await ManualResolutionsAsync(r.S.Tenant));
        Assert.True(copies.Same(await LastCopiesAsync(r.EncounterId)), "確かめ直しが写しを後の内容に替えた");
        AssertParts(await ChangedPartsAsync(r.X), "確かめ直しの後（後の変更の印は残る）", "records", LabPart);
    }

    [Fact]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Status", "Pending")]
    public async Task CV3_the_same_key_when_the_first_never_arrived_and_the_contents_changed_is_409_every_time_and_records_nothing()
    {
        // 最初の要求は届いていない（サーバーに鍵の記録がない）。その間に訂正が確定し、［記録されたか確かめる］が同じ鍵・同じ印で届く
        var x = await SceneAsync();
        var r = x.R;
        await ChangeAsync(x, RecordChange);
        var seen = await SeeAsync(r);
        var key = Guid.NewGuid();
        await ChangeAsync(x, RecordChange);
        var before = await Written543Async(r.S.Tenant);

        await RefusedAsync(await FixAsync(r, x.Md, seen, key), "contents-changed", r, before);
        await RefusedAsync(await FixAsync(r, x.Md, seen, key), "contents-changed", r, before);

        Assert.Equal(0, await ManualResolutionsAsync(r.S.Tenant));
        AssertParts(await ChangedPartsAsync(r.X), "断られた確かめ直しの後", "records");
    }

    [Fact]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Status", "Pending")]
    public async Task CV3_two_requests_with_the_same_key_at_the_same_time_record_once_and_two_keys_with_the_same_seen_contents_record_once()
    {
        var x = await SceneAsync();
        var r = x.R;
        await ChangeAsync(x, RecordChange);
        var seen = await SeeAsync(r);
        var key = Guid.NewGuid();

        var both = await Task.WhenAll(FixAsync(r, x.Md, seen, key), FixAsync(r, x.Md, seen, key));

        Assert.All(both, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(1, await ManualResolutionsAsync(r.S.Tenant));

        // 別のタブの同じ操作（別の鍵・同じ印）：内容は見たときと同じで、直すものはもうない（今ある 409 のまま）
        var before = await Written543Async(r.S.Tenant);
        await RefusedAsync(await FixAsync(r, x.Md, seen), "nothing-to-resolve", r, before);
        Assert.Equal(1, await ManualResolutionsAsync(r.S.Tenant));
    }

    // ======================= 内容が変わっていなければ、どの受付の状態でも記録できる =======================

    [Fact]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Status", "Pending")]
    public async Task CV4_an_encounter_with_a_reason_not_to_send_still_has_a_version_and_can_be_recorded()
    {
        // 下見の印は、止まる理由があると null になる。使い回すと、この受付で記録できなくなる（画面の設計の1節）
        var x = await SceneAsync();
        var r = x.R;
        await ChangeAsync(x, RecordChange);
        await StartRxCorrectionAsync(r, x.Rx[0]);
        var preview = await PreviewOkAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal(["open-prescription-correction"], BlockersOf(preview));
        Assert.Null(preview["contentsVersion"]);

        await FixOkAsync(r, x.Md, await SeeAsync(r));

        Assert.Equal(1, await ManualResolutionsAsync(r.S.Tenant));
        AssertParts(await ChangedPartsAsync(r.X), "記録の後");
    }

    [Theory]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Status", "Pending")]
    [InlineData("削除が拒まれた")]
    [InlineData("削除済みで送り直すものがない")]
    public async Task CV4_an_encounter_without_a_mark_but_needing_a_fix_at_the_receipt_has_a_version_refuses_a_later_change_and_can_be_recorded(string state)
    {
        var r = await Ready543Async();
        var md = await SendMdIdAsync(r.X);
        if (state == "削除が拒まれた") Respond("DeleteMedicalDataAsync", "Rejected", "90");
        else await CancelRxAsync(r, r.R.Prescriptions[0]);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.X, md)).StatusCode);
        Assert.Equal(state == "削除が拒まれた" ? "rejected" : "deleted", await DeletionStatusAsync(r.X));
        AssertParts(await ChangedPartsAsync(r.X), "変わった印はない");
        var seen = await SeeAsync(r); // 印（送った後に変わった）がなくても、基準の送信があれば必ず値が入る（2節）

        await CorrectRecordAsync(r.X, r.X.RecordVersionId);
        var before = await Written543Async(r.S.Tenant);
        await RefusedAsync(await FixAsync(r, md, seen), "contents-changed", r, before);

        await FixOkAsync(r, md, await SeeAsync(r));
        Assert.Equal(1, await ManualResolutionsAsync(r.S.Tenant));
        AssertParts(await ChangedPartsAsync(r.X), "記録の後");
    }

    // ======================= 「変わった」が比べない部分も、印には入る（1節） =======================

    [Theory]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Status", "Pending")]
    [InlineData(null)]
    [InlineData(RxChange)]
    [InlineData(DiseaseChange)]
    [InlineData(LabChange)]
    [InlineData(NutritionChange)]
    public async Task CV5_a_visit_only_encounter_with_a_disease_and_all_the_other_contents_can_be_recorded_with_the_seen_version_and_refuses_a_later_change(string? change)
    {
        // 来院だけを送った受付では「送った後に変わった」は記録しか比べないが、「直した」の行は全部の部分を写す。台帳の読みが病名を読まないまま印を作ると、いつまでも 409 になる
        var x = await SceneAsync(send: false);
        var r = x.R;
        await ChangeAsync(x, RecordChange);
        AssertParts(await ChangedPartsAsync(r.X), "来院だけの受付で記録を訂正", "records");
        var seen = await SeeAsync(r);
        if (change is not null)
        {
            await ChangeAsync(x, change);
            AssertParts(await ChangedPartsAsync(r.X), "来院だけの受付では、記録のほかの変更に印は付かない", "records");
            var before = await Written543Async(r.S.Tenant);
            await RefusedAsync(await FixAsync(r, r.R.VisitSubmissionId!, seen), "contents-changed", r, before);
            AssertParts(await ChangedPartsAsync(r.X), "断られた記録の後", "records");
            seen = await SeeAsync(r);
        }

        await FixOkAsync(r, r.R.VisitSubmissionId!, seen);

        var copies = await LastCopiesAsync(r.EncounterId);
        Assert.True(Now(x).Same(copies), $"「直した」の写しが見た内容と違う。期待 {Now(x).Show()}、実際 {copies.Show()}");
        AssertParts(await ChangedPartsAsync(r.X), "記録の後");
    }

    [Theory]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Status", "Pending")]
    [InlineData(LabChange)]
    [InlineData(NutritionChange)]
    public async Task CV5_an_old_submission_without_lab_and_nutrition_counts_also_refuses_a_later_change_of_those_parts(string change)
    {
        var x = await SceneAsync();
        var r = x.R;
        await MakeLegacyAsync(x.Md); // 検査・栄養指導の件数が NULL の古い送信（「変わった」はこの2つを比べない）
        await ChangeAsync(x, RecordChange);
        var seen = await SeeAsync(r);
        await ChangeAsync(x, change);
        AssertParts(await ChangedPartsAsync(r.X), "古い送信では、検査・栄養指導の変更に印は付かない", "records");
        var before = await Written543Async(r.S.Tenant);

        await RefusedAsync(await FixAsync(r, x.Md, seen), "contents-changed", r, before);

        await FixOkAsync(r, x.Md, await SeeAsync(r));
        AssertParts(await ChangedPartsAsync(r.X), "記録の後");
    }

    // ======================= 確かめの順（3節）：今ある 409 は先のまま =======================

    [Fact]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Status", "Pending")]
    public async Task CV6_unchanged_contents_without_a_mark_and_without_a_rejected_deletion_is_still_409_nothing_to_resolve()
    {
        var x = await SceneAsync();
        var before = await Written543Async(x.R.S.Tenant);
        await RefusedAsync(await FixAsync(x.R, x.Md, await SeeAsync(x.R)), "nothing-to-resolve", x.R, before);
    }

    [Fact]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Status", "Pending")]
    public async Task CV6_with_an_old_version_a_wrong_patient_a_deleted_generation_and_a_previous_generation_keep_their_own_409()
    {
        var x = await SceneAsync();
        var r = x.R;
        var seen = await SeeAsync(r);
        await ChangeAsync(x, RecordChange);

        // 患者が違う
        var other = await PatientAsync(r.S, 2, NewNumber());
        var before = await Written543Async(r.S.Tenant);
        await RefusedAsync(await r.S.Clerk.PostAsync(FixedPath(r.EncounterId), FixedBody(other.PatientId, x.Md, seen)), "record-context-mismatch", r, before);

        // 基準でない送信（来院）
        await RefusedAsync(await FixAsync(r, r.R.VisitSubmissionId!, seen), "not-latest-submission", r, before);

        // 削除済みで、送り直しが要る
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.X, x.Md)).StatusCode);
        before = await Written543Async(r.S.Tenant);
        await RefusedAsync(await FixAsync(r, x.Md, seen), "resend-required", r, before);

        // 前の世代の送信と、前の世代のときに見た印
        Assert.Equal(HttpStatusCode.OK, (await ReplaceMdAsync(r.X, x.Md)).StatusCode);
        await ChangeAsync(x, RecordChange);
        before = await Written543Async(r.S.Tenant);
        await RefusedAsync(await FixAsync(r, x.Md, seen), "not-latest-submission", r, before);
        Assert.Equal(0, await ManualResolutionsAsync(r.S.Tenant));
    }

    [Fact]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Status", "Pending")]
    public async Task CV6_the_version_seen_before_a_new_generation_is_409_contents_changed_for_the_new_generation_even_if_the_contents_are_the_same()
    {
        // 印には、どの送信（世代）を見たかも入る（1節）。別の画面で送り直された後に、前の世代を見た印で今の世代へ「直した」を記録させない
        var x = await SceneAsync();
        var r = x.R;
        await ChangeAsync(x, RecordChange);
        var seen = await SeeAsync(r);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.X, x.Md)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ReplaceMdAsync(r.X, x.Md)).StatusCode);
        var current = (await LatestMdAsync(r.EncounterId))!;
        Assert.NotEqual(x.Md, current);
        Assert.NotEqual(seen, await SeeAsync(r));
        var before = await Written543Async(r.S.Tenant);

        await RefusedAsync(await FixAsync(r, current, seen), "contents-changed", r, before);
    }

    // ======================= 別の受付・別の患者・別の印 =======================

    [Theory]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Status", "Pending")]
    [InlineData("下見の contentsVersion")]
    [InlineData("同じ患者の本日の別の受付")]
    [InlineData("同じ読み・同じ生年月日の別の患者の受付")]
    public async Task CV7_a_version_that_was_not_seen_on_this_encounter_is_409_contents_changed(string from)
    {
        var x = await SceneAsync();
        var r = x.R;
        await ChangeAsync(x, RecordChange);
        var mine = await SeeAsync(r);
        string foreign;
        if (from == "下見の contentsVersion")
        {
            foreign = await LookAsync(r.S.Clerk, r.EncounterId);
        }
        else if (from == "同じ患者の本日の別の受付")
        {
            var second = await FinalizedVisitAsync(r.S, 1, r.R.Number, r.S.Diabetes, "return", existingPatientId: r.PatientId, existingZeroNumber: r.R.ZeroNumber,
                sameDayReason: "架空の理由：別の科も受診");
            Assert.Equal("accepted", Status(await StateAsync(await SubmitAsync(r.S.Clerk, second.EncounterId, second.PatientId), HttpStatusCode.OK)));
            foreign = await SeeAsync(r.S.Clerk, second.EncounterId);
        }
        else
        {
            var twin = await TwinPatientAsync(r.S, 2, new Person429(r.PatientId, r.R.ZeroNumber, (string)Distinct(1)["nameKana"]!,
                DateOnly.ParseExact((string)Distinct(1)["birthDate"]!, "yyyy-MM-dd", CultureInfo.InvariantCulture)), NewNumber());
            var y = await SceneAsync(setup: r.S, patient: twin);
            await ChangeAsync(y, RecordChange);
            foreign = await SeeAsync(y.R);
        }

        Assert.NotEqual(mine, foreign);
        var before = await Written543Async(r.S.Tenant);
        await RefusedAsync(await FixAsync(r, x.Md, foreign), "contents-changed", r, before);
        AssertParts(await ChangedPartsAsync(r.X), "断られた記録の後", "records");

        await FixOkAsync(r, x.Md, mine); // 対照：この受付で見た印なら通る
    }

    [Fact]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-106")]
    public async Task CV7_another_clinics_encounter_is_404_before_the_version_is_looked_at_and_equals_an_unknown_encounter()
    {
        // 印の 400 が先に返ると、受付があるかどうかを推し量れる（3節の1が2より先）。今の口でも成り立つ回帰の守り
        var r = await Ready543Async();
        var md = await SendMdIdAsync(r.X);
        await CorrectRecordAsync(r.X, r.X.RecordVersionId);
        var mine = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var before = await Written543Async(r.S.Tenant);
        foreach (var seen in new[] { null, "AAAA", ShapeOnlyContentsVersion })
        {
            var foreign = await mine.Clerk.PostAsync(FixedPath(r.EncounterId), FixedBody(r.PatientId, md, seen));
            var unknown = await mine.Clerk.PostAsync(FixedPath(Guid.NewGuid().ToString()), FixedBody(r.PatientId, md, seen));
            Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (foreign.StatusCode, unknown.StatusCode));
            Assert.True(ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await foreign.Content.ReadAsStringAsync(Ct), await unknown.Content.ReadAsStringAsync(Ct)));
        }

        Assert.Equal(before, await Written543Async(r.S.Tenant));
        Assert.Equal(0, await ManualResolutionsAsync(mine.Tenant));
    }

    // ======================= 印がない・形が違う（2節の表） =======================

    [Theory]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Status", "Pending")]
    [InlineData("（項目なし）")]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("1")]
    [InlineData("true")]
    [InlineData("（正しい印の配列）")]
    [InlineData("（正しい印の後に空白）")]
    [InlineData("\"AAAA\"")]
    [InlineData("\"架空の印\"")]
    public async Task CV8_fixed_at_receipt_without_a_wellformed_version_is_400_names_the_field_and_records_nothing(string value)
    {
        var x = await SceneAsync();
        var r = x.R;
        await ChangeAsync(x, RecordChange);
        var seen = await SeeAsync(r);
        var before = await Written543Async(r.S.Tenant);
        var body = FixedBody(r.PatientId, x.Md, null);
        if (value == "（正しい印の配列）") body[ExpectedCorrectionVersion] = new JsonArray(seen);
        else if (value == "（正しい印の後に空白）") body[ExpectedCorrectionVersion] = seen + " ";
        else if (value != "（項目なし）") body[ExpectedCorrectionVersion] = JsonNode.Parse(value);

        var response = await r.S.Clerk.PostAsync(FixedPath(r.EncounterId), body);

        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"印 {value} が {(int)response.StatusCode}: {text}");
        Assert.Contains(ExpectedCorrectionVersion, text, StringComparison.Ordinal); // どの項目の誤りかを示す
        Assert.Equal(before, await Written543Async(r.S.Tenant));
        AssertParts(await ChangedPartsAsync(r.X), "拒まれた記録の後", "records");

        await FixOkAsync(r, x.Md, seen); // 対照：同じ場面で、正しい印なら通る
    }

    [Fact]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task CV8_the_record_of_a_visit_cancelled_at_the_receipt_does_not_take_a_version_and_works_without_it()
    {
        // 受付の取消を記録する種類には印を求めない。付いていれば 400（種類の取り違え。submissionId を付けたときと同じ）。今の口でも成り立つ回帰の守り
        var r = await Ready431Async(ReceiptSystemOwner, prescriptions: _ => []);
        await VoidRecordAsync(r, r.RecordVersionId);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(r.S.Clerk, r.EncounterId, r.PatientId, "架空の理由：別の患者で受け付けた")).StatusCode);
        var body = new JsonObject
        {
            ["patientId"] = r.PatientId, ["kind"] = "receipt_visit_cancelled_at_receipt", ["idempotencyKey"] = Guid.NewGuid().ToString(), [ExpectedCorrectionVersion] = ShapeOnlyContentsVersion,
        };
        var before = await Written431Async(r.S.Tenant);

        var refused = await r.S.Clerk.PostAsync(FixedPath(r.EncounterId), body);

        Assert.True(refused.StatusCode == HttpStatusCode.BadRequest, $"受付の取消の記録に印を付けたら {(int)refused.StatusCode}: {await refused.Content.ReadAsStringAsync(Ct)}");
        Assert.Contains(ExpectedCorrectionVersion, await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(before, await Written431Async(r.S.Tenant));

        var recorded = body.DeepClone().AsObject();
        recorded.Remove(ExpectedCorrectionVersion);
        Assert.Equal(HttpStatusCode.OK, (await r.S.Clerk.PostAsync(FixedPath(r.EncounterId), recorded)).StatusCode);
        Assert.Equal(1, await ManualResolutionsAsync(r.S.Tenant));
    }

    // ======================= 印の置き場（2節） =======================

    [Fact]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Status", "Pending")]
    public async Task CV9_the_version_is_only_at_the_top_of_the_ledger_answer_is_null_without_a_submission_and_is_stable_until_something_changes()
    {
        // 送信がない受付：項目はあり、値は null
        var none = await Ready431Async(link: false);
        var empty = (await GetBillingOkAsync(none.S.Clerk, none.EncounterId)).AsObject();
        Assert.True(empty.ContainsKey(CorrectionVersion), $"台帳の応答の一番外側に {CorrectionVersion} がない");
        Assert.Null(empty[CorrectionVersion]);

        var x = await SceneAsync(setup: none.S, patient: await PatientAsync(none.S, 2, NewNumber()));
        var r = x.R;
        var seen = await SeeAsync(r); // 「変わった」の印がなくても値が入る
        Assert.Equal(seen, await SeeAsync(r));

        // 一番外側にだけある。state・medicalData の中、受付一覧、POST の応答には、項目も値もない（画面は POST の応答で state だけを差し替えるので、印だけが表より新しくなりうる）
        var ledger = (await GetBillingOkAsync(r.S.Clerk, r.EncounterId)).AsObject();
        ledger.Remove(CorrectionVersion);
        var list = await (await r.S.Clerk.GetAsync(Enc)).Content.ReadAsStringAsync(Ct);
        await ChangeAsync(x, RecordChange);
        var changed = await SeeAsync(r);
        Assert.NotEqual(seen, changed);
        var recorded = await FixAsync(r, x.Md, changed);
        Assert.Equal(HttpStatusCode.OK, recorded.StatusCode);
        foreach (var (where, text) in new[] { ("台帳の内側", ledger.ToString()), ("受付一覧", list), ("記録の応答", await recorded.Content.ReadAsStringAsync(Ct)) })
        {
            Assert.False(text.Contains(CorrectionVersion, StringComparison.OrdinalIgnoreCase), $"{where}に {CorrectionVersion} がある");
            Assert.False(text.Contains(seen, StringComparison.Ordinal) || text.Contains(changed, StringComparison.Ordinal), $"{where}に印の値がある");
        }

        // 「直した」の記録そのものは印を変えない（材料に入れない。1節）
        Assert.Equal(changed, await SeeAsync(r));
    }

    // ======================= 順番の試験（design-and-verification.md 3.5） =======================

    /// <summary>
    /// 見る・5つの部分を変える・「直した」を記録する・前の記録を確かめ直す、を種を固定した乱数で並べ、次を確かめる。
    /// (1) 記録が通る ⇔ 最後に見た内容と今の内容が同じで、前の基準（送信か最後の「直した」）と違う。(2) 通った記録の写し ＝ 最後に見た内容。
    /// (3) 断られた記録・確かめ直しは何も書かない。(4) 「送った後に変わった」の印は、今の内容が前の基準と違う間、消えない。
    /// 落ちたら、種と操作の列（種類と順番だけ）を失敗の文に出す。
    /// </summary>
    [Theory]
    [Trait("Issue", "1327")]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Status", "Pending")]
    [InlineData(1327)]
    [InlineData(13271)]
    [InlineData(13272)]
    public async Task CV10_in_any_order_of_looks_changes_records_and_rechecks_only_the_seen_contents_are_ever_recorded_as_fixed(int seed)
    {
        var random = new Random(seed);
        var x = await SceneAsync();
        var r = x.R;
        var basis = Now(x);
        var ops = new List<string>();
        var passed = 0;
        var refused = 0;
        var rechecked = 0;
        (string Version, Copies Contents)? look = null;
        (Guid Key, string Version)? last = null;
        string Fail(string what) => $"種 {seed}、操作の列 [{string.Join(", ", ops)}]：{what}";

        async Task RunAsync(string op)
        {
            ops.Add(op);
            var before = await Written543Async(r.S.Tenant);
            switch (op)
            {
                case "look":
                    look = (await SeeAsync(r), Now(x));
                    break;
                case "record":
                    var key = Guid.NewGuid();
                    var response = await FixAsync(r, x.Md, look!.Value.Version, key);
                    var text = await response.Content.ReadAsStringAsync(Ct);
                    var code = !look.Value.Contents.Same(Now(x)) ? "contents-changed" : Now(x).Same(basis) ? "nothing-to-resolve" : null;
                    if (code is not null)
                    {
                        Assert.True(response.StatusCode == HttpStatusCode.Conflict && (string?)JsonNode.Parse(text)!["type"] == Problem(code), Fail($"409 {code} のはずが {(int)response.StatusCode}: {text}"));
                        Assert.True(before == await Written543Async(r.S.Tenant), Fail("断られた記録が何かを書いた"));
                        if (code == "contents-changed") refused++;
                        break;
                    }

                    Assert.True(response.StatusCode == HttpStatusCode.OK, Fail($"見た内容のままの記録が {(int)response.StatusCode}: {text}"));
                    Assert.True(look.Value.Contents.Same(await LastCopiesAsync(r.EncounterId)), Fail("記録の写しが、最後に見た内容と違う"));
                    basis = look.Value.Contents;
                    last = (key, look.Value.Version);
                    passed++;
                    break;
                case "recheck":
                    Assert.True((await FixAsync(r, x.Md, last!.Value.Version, last.Value.Key)).StatusCode == HttpStatusCode.OK, Fail("済んだ記録の確かめ直しが 200 でない"));
                    Assert.True(before == await Written543Async(r.S.Tenant), Fail("確かめ直しが何かを書いた"));
                    rechecked++;
                    break;
                default:
                    await ChangeAsync(x, op);
                    break;
            }

            var mark = await ChangedPartsAsync(r.X);
            Assert.True(mark is null == Now(x).Same(basis), Fail($"今の内容は基準と{(Now(x).Same(basis) ? "同じ" : "違う")}のに、印が {Show(mark)}"));
            Assert.True(passed == await ManualResolutionsAsync(r.S.Tenant), Fail("記録の数が、通った記録の数と違う"));
        }

        for (var step = 0; step < 14; step++)
        {
            var candidates = new List<string> { "look", "look", RecordChange, RxChange, NutritionChange };
            if (x.Labs.Count > 0) candidates.Add(LabChange);
            if (x.Diseases.Count > 0) candidates.Add(DiseaseChange);
            if (look is not null) candidates.AddRange(["record", "record", "record"]);
            if (last is not null) candidates.Add("recheck");
            await RunAsync(candidates[random.Next(candidates.Count)]);
        }

        // どの種でも、「見た後の変更で断られる → 見直して通る → 後の変更 → 済んだ記録の確かめ直し」が1回は入る
        foreach (var op in new[] { "look", RecordChange, "record", "look", "record", RecordChange, "recheck" }) await RunAsync(op);
        Assert.True(passed >= 1 && refused >= 1 && rechecked >= 1, Fail($"通った {passed}回・断られた {refused}回・確かめ直し {rechecked}回"));
    }
}
