using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方の入力と確定（#421、リスクA）の受入試験のうち、患者と受付の照合（H2）と写す操作（REQ-403）。実装より先に qa が書いた。実装前なので Status=Pending。
/// 受入条件：「本文の患者・受付が開いている受付と違えば 409 で何も書かれない」「写す元の候補は開いている患者の処方だけ、別の患者の処方の ID を指定して
/// 写すとサーバーが拒み何も書かれない（REQ-403 の4、CASE-01-S1 の写す向き）」「写した処方に写した元への参照が残り、写した元は変わらない（REQ-403 の1・5、R6）」
/// 「写す元の薬がマスタで使えなくなっていると、その行に印が付き、そのままでは確定できない（REQ-403 の3）」。
/// 設計：docs/specs/prescriptions.md の 3.4・6.1・6.4・7.3・7.4・9節・11.1 の H2。記録の NFR027_… の試験（Issue245RecordsAcceptanceTests）と同じ形にそろえる。
/// 危険事象：HZ-101・HZ-008（別のタブ・別の患者の画面から書き込む）、HZ-001（同じ読みの別の患者。P1 と P1' は Person(1)・Person(2) で同じ読み）、HZ-011（別の医療機関）。
/// 実装の PR で hazards.md に足す「別の患者・別の受付の画面で処方を入れる・確定する（写す元の取り違えを含む）」の事象は、このクラスの試験と結び付ける。
/// </summary>
public sealed class Issue421PrescriptionMixupAcceptanceTests : OrdersTestBase
{
    // ---------- 本文の患者・受付と、開いている受付（URL）の照合（6.1） ----------

    [Fact]
    [Trait("Req", "REQ-402")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-008")]
    public async Task H2_create_save_finalize_or_discard_with_a_body_that_names_another_patient_or_encounter_is_409_prescription_context_mismatch_and_nothing_is_written()
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var (rx1, rev1) = await CreateRxOkAsync(s.Physician, e1, p1);
        rev1 = await SaveRxOkAsync(s.Physician, rx1, p1, e1, rev1, StandardLine(m, 1, "1.5"));
        var p1Before = await RowsOfPatientAsync(p1);
        var p2Before = await RowsOfPatientAsync(p2);

        // 作成：受付 e1（P1）の URL に、P1' の患者 ID を付ける
        var create = await CreateRxAsync(s.Physician, e1, p2);
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        Assert.Equal(ProblemOf("prescription-context-mismatch"), await ProblemTypeAsync(create));
        var createText = await create.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(p1, createText, StringComparison.Ordinal); // 実際の患者の ID・氏名を応答に入れない
        Assert.DoesNotContain("架空", createText, StringComparison.Ordinal);

        // 保存・確定・破棄：処方 rx1（P1・e1）に、P1'・e2 の組み合わせの本文
        foreach (var (patientId, encounterId) in new[] { (p2, e1), (p1, e2), (p2, e2) })
        {
            var save = await SaveRxAsync(s.Physician, rx1, RxSaveBody(patientId, encounterId, rev1, StandardLine(m, 1, "3")));
            Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
            Assert.Equal(ProblemOf("prescription-context-mismatch"), await ProblemTypeAsync(save));
            var text = await save.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(p1, text, StringComparison.Ordinal);
            Assert.DoesNotContain(e1, text, StringComparison.Ordinal);
            Assert.DoesNotContain(DrugAName, text, StringComparison.Ordinal); // 書き込みの 409 は処方の中身を返さない（7節）

            var finalize = await FinalizeRxAsync(s.Physician, rx1, patientId, encounterId, rev1);
            Assert.Equal(HttpStatusCode.Conflict, finalize.StatusCode);
            Assert.Equal(ProblemOf("prescription-context-mismatch"), await ProblemTypeAsync(finalize));

            var discard = await DiscardRxAsync(s.Physician, rx1, patientId, encounterId, rev1);
            Assert.Equal(HttpStatusCode.Conflict, discard.StatusCode);
            Assert.Equal(ProblemOf("prescription-context-mismatch"), await ProblemTypeAsync(discard));
        }

        // 何も書かれていない：P1 の行は増えず、P1' には処方の行が1つもできない。下書きは元のまま（量 1.5、revision も同じ、破棄も確定もされない）
        Assert.Equal(p1Before, await RowsOfPatientAsync(p1));
        Assert.Equal(p2Before, await RowsOfPatientAsync(p2));
        Assert.Equal((0L, 0L, 0L, 0L), p2Before);
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
        var draft = Assert.Single((await ListRxOkAsync(s.Physician, e1))["myDrafts"]!.AsArray())!;
        Assert.Equal(rev1, (int)draft["revision"]!);
        Assert.Equal(1.5m, Dec(draft["lines"]![0]!["dose"]!["amount"]));
        Assert.Null(await ScalarAdminAsync("SELECT discarded_at FROM orders.prescription_draft WHERE prescription_id = @r", ("r", Guid.Parse(rx1))));
        Assert.Empty((await ListRxOkAsync(s.Physician, e2))["myDrafts"]!.AsArray());
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, e1));
        Assert.Equal("accepted", await StatusOfAsync(s.Clerk, e2));

        // 取り違えの未遂は拒否の記録に残る（8節。記録の record-context-mismatch とそろえる）
        Assert.True(await CountAuditAsync(s.Tenant, "prescription.finalized", null, "denied") >= 1
                    || await CountAsync("SELECT count(*) FROM access.authorization_denial") >= 1,
            "照合の誤りの拒否の記録がない");
    }

    [Fact]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-101")]
    public async Task H2_a_body_that_names_another_encounter_of_the_same_patient_is_409_and_only_the_opened_encounter_gets_the_prescription()
    {
        // 同じ患者の同じ日の2つの受付（内科と糖尿病内科）。本文の患者だけを照らす作りはここで落ちる
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var eInternal = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal));
        var eDiabetes = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Diabetes));
        var (rx, revision) = await CreateRxOkAsync(s.Physician, eInternal, patient.Id);
        revision = await SaveRxOkAsync(s.Physician, rx, patient.Id, eInternal, revision, StandardLine(m));

        var save = await SaveRxAsync(s.Physician, rx, RxSaveBody(patient.Id, eDiabetes, revision, StandardLine(m, 1, "2")));
        Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
        Assert.Equal(ProblemOf("prescription-context-mismatch"), await ProblemTypeAsync(save));
        var finalize = await FinalizeRxAsync(s.Physician, rx, patient.Id, eDiabetes, revision);
        Assert.Equal(HttpStatusCode.Conflict, finalize.StatusCode);
        Assert.Equal(ProblemOf("prescription-context-mismatch"), await ProblemTypeAsync(finalize));

        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
        Assert.Equal((0L, 0L), await RowsOfEncounterAsync(eDiabetes));
        Assert.Equal(Guid.Parse(eInternal), (Guid)(await ScalarAdminAsync("SELECT encounter_id FROM orders.prescription WHERE id = @r", ("r", Guid.Parse(rx))))!);

        // 正しい受付の本文なら確定でき、版は開いた受付（内科）の処方にだけできる
        await FinalizeRxOkAsync(s.Physician, rx, patient.Id, eInternal, revision);
        Assert.Equal((1L, 1L), await RowsOfEncounterAsync(eInternal));
        Assert.Equal((0L, 0L), await RowsOfEncounterAsync(eDiabetes));
    }

    [Fact]
    [Trait("Req", "NFR-027")]
    public async Task H2_a_save_finalize_or_discard_without_the_patient_or_encounter_in_the_body_is_400_and_writes_nothing()
    {
        var (s, m, patientId, encounterId, rx, revision) = await OneRxDraftAsync();
        foreach (var missing in new[] { "patientId", "encounterId" })
        {
            var save = RxSaveBody(patientId, encounterId, revision, StandardLine(m, 1, "3"));
            save.Remove(missing);
            Assert.Equal(HttpStatusCode.BadRequest, (await SaveRxAsync(s.Physician, rx, save)).StatusCode);

            var finalize = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = revision, ["acknowledgedNoteLines"] = new JsonArray() };
            finalize.Remove(missing);
            Assert.Equal(HttpStatusCode.BadRequest, (await s.Physician.PostAsync($"{Rx}/{rx}/finalize", finalize)).StatusCode);

            var discard = new JsonObject { ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = revision, ["versionNumber"] = 1, ["attemptNumber"] = 1 };
            discard.Remove(missing);
            Assert.Equal(HttpStatusCode.BadRequest, (await s.Physician.PostAsync($"{Rx}/{rx}/discard", discard)).StatusCode);
        }

        var create = new JsonObject { ["requestId"] = Guid.NewGuid().ToString() }; // 作成の本文に patientId がない
        Assert.Equal(HttpStatusCode.BadRequest, (await s.Physician.PostAsync($"{Enc}/{encounterId}/prescriptions", create)).StatusCode);

        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
        Assert.Equal(1, await CountPrescriptionsAsync(s.Tenant));
        var draft = Assert.Single((await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]!.AsArray())!;
        Assert.Equal(revision, (int)draft["revision"]!);
        Assert.Equal(1.5m, Dec(draft["lines"]![0]!["dose"]!["amount"]));
    }

    [Fact]
    [Trait("Req", "NFR-012-3")]
    [Trait("Hazard", "HZ-102")]
    public async Task H2_a_second_physician_cannot_save_finalize_or_discard_the_first_physicians_draft_403_not_draft_author()
    {
        var (s, m, patientId, encounterId, rx, revision) = await OneRxDraftAsync();
        var (second, _) = await LoginStaffAsync(s.Tenant, "test-user-21", "架空 医師二", Role.Physician);

        var save = await SaveRxAsync(second, rx, RxSaveBody(patientId, encounterId, revision, StandardLine(m, 1, "3")));
        Assert.Equal(HttpStatusCode.Forbidden, save.StatusCode);
        Assert.Equal(ProblemOf("not-draft-author"), await ProblemTypeAsync(save));
        var finalize = await FinalizeRxAsync(second, rx, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.Forbidden, finalize.StatusCode);
        Assert.Equal(ProblemOf("not-draft-author"), await ProblemTypeAsync(finalize));
        var discard = await DiscardRxAsync(second, rx, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.Forbidden, discard.StatusCode);
        Assert.Equal(ProblemOf("not-draft-author"), await ProblemTypeAsync(discard));
        Assert.DoesNotContain(DrugAName, await finalize.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
        Assert.Equal(revision, (int)(await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]![0]!["revision"]!);
        // 他の医師の一覧には、中身を出さず作成者だけを出す（7.3 の otherDrafts）
        var other = await ListRxAsync(second, encounterId);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        var otherText = await other.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(DrugAName, otherText, StringComparison.Ordinal);
        Assert.Single((await JsonOf(other))!["otherDrafts"]!.AsArray());
    }

    // ---------- 写す（6.4、REQ-403） ----------

    [Fact]
    [Trait("Req", "REQ-403-1")]
    [Trait("Req", "REQ-403-4")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-001")]
    public async Task REQ403_1_4_the_copy_sources_are_only_the_opened_patients_finalized_prescriptions_even_for_a_patient_with_the_same_reading()
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var (_, v1) = await FinalizedRxAsync(s, m, p1, e1, "1");
        var (_, v2) = await FinalizedRxAsync(s, m, p2, e2, "2");
        var (draftOnly, draftRev) = await CreateRxOkAsync(s.Physician, e1, p1); // 下書き（確定していない）は候補に出ない
        await SaveRxOkAsync(s.Physician, draftOnly, p1, e1, draftRev, StandardLine(m, 1, "0.5"));

        var sources1 = SourceItems(await SourcesOkAsync(s.Physician, e1));
        var only = Assert.Single(sources1)!;
        Assert.Equal(v1, (string)only["versionId"]!);
        Assert.Equal(1m, Dec(only["lines"]![0]!["dose"]!["amount"]));
        var raw1 = await (await SourcesAsync(s.Physician, e1)).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(v2, raw1, StringComparison.Ordinal); // P1' の版は ID も出ない

        var sources2 = SourceItems(await SourcesOkAsync(s.Physician, e2));
        Assert.Equal(v2, (string)Assert.Single(sources2)!["versionId"]!);

        // 候補の口は受付から患者を決める。患者 ID を問い合わせに足しても、P1 の受付から P1' の候補は出ない（6.4 の最後：画面が別の患者の ID を渡す経路を作らない）
        var withPatient = await s.Physician.GetAsync($"{Enc}/{e1}/prescription-sources?patientId={p2}");
        if (withPatient.StatusCode == HttpStatusCode.OK)
            Assert.DoesNotContain(v2, await withPatient.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        else
            Assert.Equal(HttpStatusCode.BadRequest, withPatient.StatusCode);
    }

    [Fact]
    [Trait("Req", "REQ-403-4")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-001")]
    public async Task REQ403_4_copying_another_patients_finalized_prescription_by_id_is_409_copy_source_mismatch_and_creates_nothing()
    {
        // CASE-01-S1 の写す向き：P1 の受付で、同じ読みの P1' の処方を写そうとする
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var (_, v2) = await FinalizedRxAsync(s, m, p2, e2, "2");
        var p1Before = await RowsOfPatientAsync(p1);
        var fingerprint = await VersionFingerprintAsync(v2);

        var copy = await CreateRxAsync(s.Physician, e1, p1, copyFromVersionId: v2);
        Assert.Equal(HttpStatusCode.Conflict, copy.StatusCode);
        Assert.Equal(ProblemOf("copy-source-mismatch"), await ProblemTypeAsync(copy));
        var text = await copy.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(DrugAName, text, StringComparison.Ordinal); // 元の中身を返さない（6.4 の1）
        Assert.DoesNotContain(p2, text, StringComparison.Ordinal);

        // 本文の患者を P1' にしても（受付は P1 のまま）、照合で止まる
        var copyAsP2 = await CreateRxAsync(s.Physician, e1, p2, copyFromVersionId: v2);
        Assert.Equal(HttpStatusCode.Conflict, copyAsP2.StatusCode);

        Assert.Equal(p1Before, await RowsOfPatientAsync(p1));
        Assert.Equal((0L, 0L), await RowsOfEncounterAsync(e1));
        Assert.Equal(fingerprint, await VersionFingerprintAsync(v2)); // 元は変わらない
        Assert.True(await CountAsync("SELECT count(*) FROM access.authorization_denial") >= 1
                    || await CountAuditAsync(s.Tenant, "prescription.draft_created", p1, "denied") >= 1,
            "写す元の取り違えの未遂が拒否の記録にない（8節）");
    }

    [Fact]
    [Trait("Req", "REQ-403-4")]
    public async Task REQ403_4_copying_a_nonexistent_version_is_404_copy_source_not_found_and_creates_nothing()
    {
        var (s, _, patientId, encounterId) = await OneEncounterAsync();
        var copy = await CreateRxAsync(s.Physician, encounterId, patientId, copyFromVersionId: Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NotFound, copy.StatusCode);
        Assert.Equal(ProblemOf("copy-source-not-found"), await ProblemTypeAsync(copy));
        Assert.Equal(0, await CountPrescriptionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-403-1")]
    [Trait("Req", "REQ-403-5")]
    [Trait("Hazard", "HZ-103")]
    public async Task REQ403_1_5_the_copy_keeps_a_reference_to_the_source_version_and_changing_and_finalizing_the_copy_leaves_the_source_unchanged()
    {
        // CASE-01 の場面6・7 と R6：前回（別の受付）の P1 自身の処方を写し、1つの量を変えて確定する。
        // 写す元には、基準を取り違えると値が変わる行を入れる（臨床安全のレビューの必須1）：
        //   行1 降圧薬Z 1回量 1錠（製剤量）     … 写した後に 2錠 へ変える行
        //   行2 架空薬A 1日量 4.5錠（製剤量）    … per を once に落とすと「1回 4.5錠 × 3回 ＝ 1日 13.5錠」になる
        //   行3 架空薬A 1回量 500mg（成分量）    … substance を product に落とすと 500錠 になる
        //   行4 架空インスリン 時点ごと 朝6・昼4・夕8 単位 … 時点ごとの量を落とす・入れ替えると別の量になる
        var s = await SetUpReceptionAsync();
        var m = await SeedMastersAsync(s.Tenant);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var previous = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Internal));
        var (sourceRx, rev) = await CreateRxOkAsync(s.Physician, previous, patient.Id);
        rev = await SaveRxOkAsync(s.Physician, sourceRx, patient.Id, previous, rev,
            Line(m, 1, DrugZ, Uniform("1"), Qd, "28"),
            Line(m, 2, DrugA, Uniform("4.5", per: "daily"), Tid, "28"),
            Line(m, 3, DrugA, Uniform("500", unit: "mg", substance: "ingredient"), Tid, "14", note: "食後すぐに"),
            Line(m, 4, DrugInsulin, PerTiming("unit", "product", ("morning", "6"), ("noon", "4"), ("evening", "8")), Tid, "28"));
        var sourceVersion = await FinalizeRxOkAsync(s.Physician, sourceRx, patient.Id, previous, rev);
        var sourceFingerprint = await VersionFingerprintAsync(sourceVersion);
        var sourceContent = (Guid)(await ScalarAdminAsync("SELECT content_id FROM orders.prescription_version WHERE id = @v", ("v", Guid.Parse(sourceVersion))))!;
        var sourceLines = await ContentLinesFingerprintAsync(sourceContent);
        Assert.Contains("evening=8", sourceLines); // 指紋に時点ごとの量が入っている（入っていなければ下の比べが空振りする）
        var today = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s, s.Diabetes));

        var (copyRx, _) = await CreateRxOkAsync(s.Physician, today, patient.Id, copyFromVersionId: sourceVersion);
        Assert.Equal(sourceVersion, (string?)(await ScalarAdminAsync("SELECT copied_from_version_id::text FROM orders.prescription WHERE id = @r", ("r", Guid.Parse(copyRx)))));

        // DB：写した下書きの中身の行は、元の版の行と、すべての列（量の基準・単位・桁・時点ごとの量・用法・日数・補足）で同じ
        Assert.Equal(sourceLines, await ContentLinesFingerprintAsync(await DraftContentIdAsync(copyRx)));

        // API：写した下書きの各行を、元の確定した行と1項目ずつ比べ、さらに期待する値そのものとも比べる（読みが両方とも誤っていても気づけるように）
        var copied = Assert.Single((await ListRxOkAsync(s.Physician, today))["myDrafts"]!.AsArray())!;
        Assert.Equal(sourceVersion, (string)copied["copiedFrom"]!["versionId"]!); // 7.3（#442 の問い3）
        var sourceRead = Assert.Single((await ListRxOkAsync(s.Physician, previous))["finalized"]!.AsArray())!;
        var copiedLines = copied["lines"]!.AsArray();
        var sourceReadLines = sourceRead["lines"]!.AsArray();
        Assert.Equal(4, copiedLines.Count);
        Assert.Equal(4, sourceReadLines.Count);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(LineFacts(sourceReadLines[i]!), LineFacts(copiedLines[i]!));
        }

        Assert.Equal("1|ZXZ001|uniform|1|tablet|once|product||ZU0101|days|28|", LineFacts(copiedLines[0]!));
        Assert.Equal("2|ZXT001|uniform|4.5|tablet|daily|product||ZU0103|days|28|", LineFacts(copiedLines[1]!));
        Assert.Equal("3|ZXT001|uniform|500|mg|once|ingredient||ZU0103|days|14|食後すぐに", LineFacts(copiedLines[2]!));
        Assert.Equal("4|ZXI001|per_timing|-|unit|once|product|evening=8;morning=6;noon=4|ZU0103|days|28|", LineFacts(copiedLines[3]!));
        // 確定前の確認（review）でも、写した行の基準が保たれている：1日量 4.5錠 の行の1回量は 1.5錠、時点ごとの行の1日量は変換できない
        Assert.Equal(1.5m, Dec(ReviewLine(copied, 2)["once"]!["amount"]));
        Assert.Equal(4.5m, Dec(ReviewLine(copied, 2)["daily"]!["amount"]));
        Assert.Equal("varies-by-timing", (string)ReviewLine(copied, 4)["daily"]!["notConvertible"]!);
        Assert.True(copied["complete"]!.GetValue<bool>()); // 写した行がすべて揃っていれば揃った中身（6.4 の4）
        Assert.All(copiedLines, l => Assert.Equal("ok", (string)l!["availability"]!));

        // 1つの量を変えて（降圧薬Z 1錠 → 2錠）確定する。ほかの行は写したまま送る
        var copyRev = await SaveRxOkAsync(s.Physician, copyRx, patient.Id, today, (int)copied["revision"]!,
            Line(m, 1, DrugZ, Uniform("2"), Qd, "28"),
            Line(m, 2, DrugA, Uniform("4.5", per: "daily"), Tid, "28"),
            Line(m, 3, DrugA, Uniform("500", unit: "mg", substance: "ingredient"), Tid, "14", note: "食後すぐに"),
            Line(m, 4, DrugInsulin, PerTiming("unit", "product", ("morning", "6"), ("noon", "4"), ("evening", "8")), Tid, "28"));
        var copyVersion = await FinalizeRxOkAsync(s.Physician, copyRx, patient.Id, today, copyRev);

        Assert.Equal(sourceFingerprint, await VersionFingerprintAsync(sourceVersion)); // 写した元の版・中身（時点ごとの量を含む）は変わらない
        sourceRead = Assert.Single((await ListRxOkAsync(s.Physician, previous))["finalized"]!.AsArray())!;
        Assert.Equal(1m, Dec(sourceRead["lines"]![0]!["dose"]!["amount"]));
        var todayList = await ListRxOkAsync(s.Physician, today);
        var copyRead = Assert.Single(todayList["finalized"]!.AsArray())!;
        Assert.Equal(copyVersion, (string)copyRead["versionId"]!);
        Assert.Equal(sourceVersion, (string)copyRead["copiedFrom"]!["versionId"]!);
        Assert.Equal(2m, Dec(copyRead["lines"]![0]!["dose"]!["amount"]));
        for (var i = 1; i < 4; i++)
        {
            Assert.Equal(LineFacts(sourceRead["lines"]![i]!), LineFacts(copyRead["lines"]![i]!)); // 変えていない行は、確定した後も元と同じ
        }

        Assert.Equal(Guid.Parse(previous), (Guid)(await ScalarAdminAsync("SELECT encounter_id FROM orders.prescription WHERE id = @r", ("r", Guid.Parse(sourceRx))))!);
        Assert.Equal(Guid.Parse(today), (Guid)(await ScalarAdminAsync("SELECT encounter_id FROM orders.prescription WHERE id = @r", ("r", Guid.Parse(copyRx))))!);
        Assert.True(await CountAuditAsync(s.Tenant, "prescription.draft_created", patient.Id) >= 2);
    }

    /// <summary>
    /// 読み（7.3 の lines の1件）から、量の取り違えに関わる項目を1つの文字列に並べる：
    /// 行の番号|薬|量の形|量|単位|基準（per）|製剤量か成分量か|時点ごとの量（時点の名前の順）|用法|日数の種類|日数|補足。
    /// 量は10進で読んで正規の表記にする（G4）。時点ごとの行は per を本文で受けない（7.2）ので、返らなければ DB と同じ once とみなす（5.3 の CHECK）。
    /// </summary>
    private static string LineFacts(JsonNode line)
    {
        var dose = line["dose"];
        static string Amount(JsonNode? n) => n is null ? "-" : Dec(n).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        var doses = dose?["doses"] is JsonArray arr
            ? string.Join(";", arr.Select(d => $"{(string)d!["timing"]!}={Amount(d["amount"])}").Order(StringComparer.Ordinal))
            : "";
        return string.Join("|",
            (int)line["lineNo"]!,
            (string)line["drugCode"]!,
            (string?)dose?["mode"] ?? "-",
            Amount(dose?["amount"]),
            (string?)dose?["unit"] ?? "-",
            (string?)dose?["per"] ?? ((string?)dose?["mode"] == "per_timing" ? "once" : "-"),
            (string?)dose?["substance"] ?? "-",
            doses,
            (string?)line["usageCode"] ?? "-",
            (string?)line["duration"]?["kind"] ?? "-",
            line["duration"]?["value"] is JsonNode v ? Amount(v) : "-",
            (string?)line["note"] ?? "");
    }

    [Fact]
    [Trait("Req", "REQ-403-6")]
    [Trait("Req", "REQ-403-7")]
    public async Task REQ403_6_copying_a_version_that_has_been_superseded_is_409_copy_source_not_current_and_it_is_not_a_copy_source()
    {
        // 訂正（REQ-405）はまだないので、設計メモ 11.1 のとおり DB に直接、次の版を足して作る
        var (s, m, patientId, encounterId) = await OneEncounterAsync();
        var (_, v1) = await FinalizedRxAsync(s, m, patientId, encounterId);
        await using (var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await admin.OpenAsync(Ct);
            await using var insert = new Npgsql.NpgsqlCommand("""
                INSERT INTO orders.prescription_version (id, tenant_id, prescription_id, patient_id, version_number, supersedes_version_id, supersedes_version_number,
                    correction_reason, content_id, content_complete, author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id,
                    patient_demographics_version, acknowledged_note_lines)
                SELECT gen_random_uuid(), tenant_id, prescription_id, patient_id, 2, id, version_number, '試験の訂正', content_id, content_complete, author, finalized_by, now(),
                    finalized_from_revision, gen_random_uuid(), patient_demographics_version, acknowledged_note_lines
                FROM orders.prescription_version WHERE id = @v
                """, admin);
            insert.Parameters.AddWithValue("v", Guid.Parse(v1));
            Assert.Equal(1, await insert.ExecuteNonQueryAsync(Ct));
        }

        var before = await CountPrescriptionsAsync(s.Tenant);
        var copy = await CreateRxAsync(s.Physician, encounterId, patientId, copyFromVersionId: v1);
        Assert.Equal(HttpStatusCode.Conflict, copy.StatusCode);
        Assert.Equal(ProblemOf("copy-source-not-current"), await ProblemTypeAsync(copy));
        Assert.Equal(before, await CountPrescriptionsAsync(s.Tenant));
        Assert.DoesNotContain(v1, await (await SourcesAsync(s.Physician, encounterId)).Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-403-3")]
    public async Task REQ403_3_a_copied_line_whose_drug_became_unavailable_is_marked_and_cannot_be_finalized_until_the_physician_reselects_it()
    {
        var (s, m, patientId, encounterId) = await OneEncounterAsync();
        var (sourceRx, rev) = await CreateRxOkAsync(s.Physician, encounterId, patientId);
        rev = await SaveRxOkAsync(s.Physician, sourceRx, patientId, encounterId, rev,
            Line(m, 1, DrugZ, Uniform("1"), Qd, "28"),
            StandardLine(m, 2, "1.5"));
        var source = await FinalizeRxOkAsync(s.Physician, sourceRx, patientId, encounterId, rev);

        // マスタの新しい版で、降圧薬Z が使えなくなる（販売中止など）
        var m2 = await SeedMastersAsync(s.Tenant, "2026.12.2", DrugZ);

        // 写す前の候補にも印が付く（7.4）
        var candidate = Assert.Single(SourceItems(await SourcesOkAsync(s.Physician, encounterId)))!;
        Assert.Equal("drug-unavailable", (string)candidate["lines"]![0]!["availability"]!);

        var (copyRx, _) = await CreateRxOkAsync(s.Physician, encounterId, patientId, copyFromVersionId: source);
        var draft = Assert.Single((await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]!.AsArray())!;
        Assert.Equal("drug-unavailable", (string)draft["lines"]![0]!["availability"]!);
        Assert.Equal("ok", (string)draft["lines"]![1]!["availability"]!); // 同じ内容で今の版にある行は今の版を指して写す（6.4 の3）
        Assert.Equal(m2.DrugRelease.ToString(), (string)draft["lines"]![1]!["drugReleaseId"]!);
        var blocking = ReviewLine(draft, 1)["blocking"]!.AsArray().Select(b => (string)b!).ToList();
        Assert.Contains("master-entry-unavailable", blocking);

        // そのまま確定すると 409。版はできない
        var revision = (int)draft["revision"]!;
        var finalize = await FinalizeRxAsync(s.Physician, copyRx, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.Conflict, finalize.StatusCode);
        Assert.Equal(ProblemOf("master-entry-unavailable"), await ProblemTypeAsync(finalize));
        Assert.Equal(1, await CountRxVersionsAsync(s.Tenant));

        // 医師が使える薬に選び直す（今の版）と確定できる
        revision = await SaveRxOkAsync(s.Physician, copyRx, patientId, encounterId, revision,
            Line(m2, 1, DrugNoStrength, Uniform("1"), Qd, "28"),
            StandardLine(m2, 2, "1.5"));
        await FinalizeRxOkAsync(s.Physician, copyRx, patientId, encounterId, revision);
        Assert.Equal(2, await CountRxVersionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-403-3")]
    public async Task REQ403_3_a_copied_line_from_an_old_master_release_is_marked_release_outdated_when_the_entry_changed_and_blocks_finalize()
    {
        var (s, m, patientId, encounterId) = await OneEncounterAsync();
        var (_, source) = await FinalizedRxAsync(s, m, patientId, encounterId);
        // 新しい版で、架空薬A錠の行が消える（今の版にない）
        await using (var owner = new Npgsql.NpgsqlConnection(Root.Database.OwnerConnectionString))
        {
            await owner.OpenAsync(Ct);
            await using var tx = await owner.BeginTransactionAsync(Ct);
            await using (var set = new Npgsql.NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", owner, tx))
            {
                set.Parameters.AddWithValue("t", s.Tenant.Id.ToString());
                await set.ExecuteScalarAsync(Ct);
            }

            var release = Guid.NewGuid();
            await using (var insert = new Npgsql.NpgsqlCommand("""
                INSERT INTO orders.master_release (id, tenant_id, kind, source, version, published_on, content_sha256)
                VALUES (@id, @t, 'drug', @s, '2026.12.9', DATE '2026-12-09', repeat('a', 64));
                INSERT INTO orders.drug (tenant_id, release_id, release_kind, code, name, name_kana, product_unit, strength_amount, strength_unit, route, available)
                VALUES (@t, @id, 'drug', 'ZXN001', '架空薬N錠', 'カクウヤクエヌジョウ', 'tablet', NULL, NULL, 'oral', true);
                INSERT INTO orders.drug_unit (tenant_id, release_id, drug_code, unit_code, unit_label, substance, decimals) VALUES (@t, @id, 'ZXN001', 'tablet', '錠', 'product', 1);
                UPDATE orders.master_current SET release_id = @id WHERE tenant_id = @t AND kind = 'drug';
                """, owner, tx))
            {
                insert.Parameters.AddWithValue("id", release);
                insert.Parameters.AddWithValue("t", s.Tenant.Id);
                insert.Parameters.AddWithValue("s", MasterSource);
                await insert.ExecuteNonQueryAsync(Ct);
            }

            await tx.CommitAsync(Ct);
        }

        var (copyRx, _) = await CreateRxOkAsync(s.Physician, encounterId, patientId, copyFromVersionId: source);
        var draft = Assert.Single((await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]!.AsArray())!;
        Assert.NotEqual("ok", (string)draft["lines"]![0]!["availability"]!);
        Assert.Equal(m.DrugRelease.ToString(), (string)draft["lines"]![0]!["drugReleaseId"]!); // 元の版を指したまま写す（6.4 の3）
        var finalize = await FinalizeRxAsync(s.Physician, copyRx, patientId, encounterId, (int)draft["revision"]!);
        Assert.Equal(HttpStatusCode.Conflict, finalize.StatusCode);
        Assert.Equal(ProblemOf("master-entry-unavailable"), await ProblemTypeAsync(finalize));
        Assert.Equal(1, await CountRxVersionsAsync(s.Tenant));
    }

    // ---------- 別の医療機関（REQ-703） ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task ISO_another_clinics_physician_cannot_read_create_copy_save_finalize_or_discard_and_the_answer_equals_that_of_a_nonexistent_id()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var ma = await SeedMastersAsync(a.Tenant);
        var patientA = await RegisterOkAsync(a.Clerk, Person(1));
        var encounterA = await CreateOkAsync(a.Clerk, CreateBody(patientA.Id, a));
        var (_, versionA) = await FinalizedRxAsync(a, ma, patientA.Id, encounterA);
        var (rxA, revA) = await CreateRxOkAsync(a.Physician, encounterA, patientA.Id);
        revA = await SaveRxOkAsync(a.Physician, rxA, patientA.Id, encounterA, revA, StandardLine(ma, 1, "2"));
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var mb = await SeedMastersAsync(b.Tenant);
        var patientB = await RegisterOkAsync(b.Clerk, Person(1));
        var encounterB = await CreateOkAsync(b.Clerk, CreateBody(patientB.Id, b));
        var missingEncounter = Guid.NewGuid().ToString();
        var missingRx = Guid.NewGuid().ToString();

        static async Task<(HttpStatusCode, string)> Shape(Task<HttpResponseMessage> call)
        {
            var response = await call;
            return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
        }

        static async Task SameAsMissing(Task<HttpResponseMessage> real, Task<HttpResponseMessage> missing, string realId, string missingId)
        {
            var (status, body) = await Shape(real);
            var (missingStatus, missingBody) = await Shape(missing);
            Assert.Equal(HttpStatusCode.NotFound, status);
            Assert.Equal(missingStatus, status);
            Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(
                missingBody.Replace(missingId, "X", StringComparison.Ordinal), body.Replace(realId, "X", StringComparison.Ordinal)));
        }

        await SameAsMissing(ListRxAsync(b.Physician, encounterA), ListRxAsync(b.Physician, missingEncounter), encounterA, missingEncounter);
        await SameAsMissing(SourcesAsync(b.Physician, encounterA), SourcesAsync(b.Physician, missingEncounter), encounterA, missingEncounter);
        await SameAsMissing(CreateRxAsync(b.Physician, encounterA, patientA.Id), CreateRxAsync(b.Physician, missingEncounter, patientA.Id), encounterA, missingEncounter);
        await SameAsMissing(SaveRxAsync(b.Physician, rxA, RxSaveBody(patientA.Id, encounterA, revA, StandardLine(mb))),
            SaveRxAsync(b.Physician, missingRx, RxSaveBody(patientA.Id, encounterA, revA, StandardLine(mb))), rxA, missingRx);
        await SameAsMissing(FinalizeRxAsync(b.Physician, rxA, patientA.Id, encounterA, revA), FinalizeRxAsync(b.Physician, missingRx, patientA.Id, encounterA, revA), rxA, missingRx);
        await SameAsMissing(DiscardRxAsync(b.Physician, rxA, patientA.Id, encounterA, revA), DiscardRxAsync(b.Physician, missingRx, patientA.Id, encounterA, revA), rxA, missingRx);

        // B の自分の受付に、A の版を写そうとしても、存在しない版と同じ答え
        var copy = await CreateRxAsync(b.Physician, encounterB, patientB.Id, copyFromVersionId: versionA);
        var copyMissing = await CreateRxAsync(b.Physician, encounterB, patientB.Id, copyFromVersionId: Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NotFound, copy.StatusCode);
        Assert.Equal(copyMissing.StatusCode, copy.StatusCode);
        Assert.Equal(await ProblemTypeAsync(copyMissing), await ProblemTypeAsync(copy));

        Assert.Equal(0, await CountPrescriptionsAsync(b.Tenant));
        Assert.Equal(1, await CountRxVersionsAsync(a.Tenant));
        Assert.Equal(2m, Dec((await ListRxOkAsync(a.Physician, encounterA))["myDrafts"]![0]!["lines"]![0]!["dose"]!["amount"]));
    }
}
