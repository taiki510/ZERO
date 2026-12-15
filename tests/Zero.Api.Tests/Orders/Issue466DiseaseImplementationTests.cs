using System.Net;
using Zero.Kernel.Identifiers;
using Zero.Modules.Orders;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 病名の確定（#466、リスクA）の実装の PR で足した試験。受入テスト（PR #475）のレビューで「関連する次の変更で（実装のPR）」とされた推奨と、
/// 実装の細部（読み込み、拒否の記録の符号）を確かめる。受入テストの中身は変えずに、別のクラスに置いた。
/// </summary>
public sealed class Issue466DiseaseImplementationTests : DiseasesTestBase
{
    // ---------- 受付が診察中（in_examination）でも付ける・変えるが通る（臨床安全の推奨1。設計メモ 3.4） ----------

    [Fact]
    [Trait("Req", "REQ-401")]
    [Trait("Hazard", "HZ-127")]
    public async Task DZ13_AC2_adding_and_changing_on_an_in_examination_encounter_succeed_and_the_status_stays_in_examination()
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, encounterId, patientId)).StatusCode);
        Assert.Equal("in_examination", await StatusOfAsync(s.Clerk, encounterId));

        var (diseaseId, v1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm)));
        var v2 = await ChangeDiseaseOkAsync(s.Physician, diseaseId, patientId, encounterId, v1, "updated", Disease(Coded(m, T2dm), primary: true));

        Assert.Equal("in_examination", await StatusOfAsync(s.Clerk, encounterId)); // 病名は受付の状態を進めない（4.4）
        var listed = Assert.Single(await ListForBillingAsync(s.Tenant, encounterId));
        Assert.Equal(Guid.Parse(v2), listed.VersionId);
    }

    // ---------- 別の医療機関の版の ID を expectedVersionId に入れる（コード・セキュリティの推奨。9節） ----------

    [Fact]
    [Trait("Req", "NFR-012")]
    [Trait("Hazard", "HZ-125")]
    public async Task DZ22_AC6_another_clinics_version_id_as_expected_version_is_answered_like_a_nonexistent_version_and_writes_nothing()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var ma = await SeedDiseaseMasterAsync(a.Tenant);
        var patientA = await RegisterOkAsync(a.Clerk, Person(1));
        var encounterA = await CreateOkAsync(a.Clerk, CreateBody(patientA.Id, a));
        var (_, versionA) = await AddDiseaseOkAsync(a.Physician, encounterA, patientA.Id, Disease(Coded(ma, Htn)));
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var mb = await SeedDiseaseMasterAsync(b.Tenant);
        var patientB = await RegisterOkAsync(b.Clerk, Person(1));
        var encounterB = await CreateOkAsync(b.Clerk, CreateBody(patientB.Id, b));
        var (diseaseB, versionB) = await AddDiseaseOkAsync(b.Physician, encounterB, patientB.Id, Disease(Coded(mb, T2dm)));
        var missing = Guid.NewGuid().ToString();
        var fpB = await DiseaseVersionFingerprintAsync(versionB);

        var foreign = await ChangeDiseaseAsync(b.Physician, diseaseB, ChangeBody(patientB.Id, encounterB, versionA, "updated", Disease(Coded(mb, T2dm), primary: true)));
        var nonexistent = await ChangeDiseaseAsync(b.Physician, diseaseB, ChangeBody(patientB.Id, encounterB, missing, "updated", Disease(Coded(mb, T2dm), primary: true)));

        Assert.Equal(HttpStatusCode.Conflict, foreign.StatusCode);
        Assert.Equal(nonexistent.StatusCode, foreign.StatusCode);
        Assert.Equal(ProblemOf("disease-version-conflict"), await ProblemTypeAsync(foreign));
        var foreignText = await foreign.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(versionA, foreignText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(HtnName, foreignText, StringComparison.Ordinal);
        Assert.True(TenantIsolation.ApiIsolationAssertions.BodiesEqualIgnoringTraceId(await nonexistent.Content.ReadAsStringAsync(Ct), foreignText));
        Assert.Equal(1, await CountDiseaseVersionsAsync(b.Tenant));
        Assert.Equal(1, await CountDiseaseVersionsAsync(a.Tenant));
        Assert.Equal(fpB, await DiseaseVersionFingerprintAsync(versionB));
    }

    // ---------- 訂正で別の病名に直すときの重複の確かめ（コードの推奨2。6.3 の6） ----------

    [Fact]
    [Trait("Req", "REQ-401-4")]
    public async Task DZ12_correcting_a_disease_into_another_open_disease_of_the_patient_is_409_disease_duplicate_until_acknowledged()
    {
        var (s, m, patientId, encounterId) = await OneDiseaseEncounterAsync();
        var (t2dm, _) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, T2dm)));
        var (wrong, wrongV1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, Htn)));
        var before = await DiseaseRowsOfPatientAsync(patientId);

        var body = ChangeBody(patientId, encounterId, wrongV1, "corrected", Disease(Coded(m, T2dm)), "架空の訂正理由：病名の選び違い");
        var dup = await ChangeDiseaseAsync(s.Physician, wrong, body);

        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        Assert.Equal(ProblemOf("disease-duplicate"), await ProblemTypeAsync(dup));
        var text = await dup.Content.ReadAsStringAsync(Ct);
        Assert.Contains(t2dm, text, StringComparison.Ordinal);
        Assert.DoesNotContain(T2dmName, text, StringComparison.Ordinal);
        Assert.Equal(before, await DiseaseRowsOfPatientAsync(patientId));

        body["requestId"] = Guid.NewGuid().ToString();
        body["acknowledgedDuplicateOf"] = new System.Text.Json.Nodes.JsonArray(t2dm);
        Assert.Equal(HttpStatusCode.Created, (await ChangeDiseaseAsync(s.Physician, wrong, body)).StatusCode);

        // 病名を変えない訂正（開始日だけ）は、同じ病名の自分自身を重複に数えない
        var (single, singleV1) = await AddDiseaseOkAsync(s.Physician, encounterId, patientId, Disease(Coded(m, Dyslipidemia)));
        await ChangeDiseaseOkAsync(s.Physician, single, patientId, encounterId, singleV1, "corrected", Disease(Coded(m, Dyslipidemia), startedOn: "2025-03-01"), "架空の訂正理由");
    }

    // ---------- 拒否の記録は試行の数だけ、符号は病名の取り違え（セキュリティの推奨。8節） ----------

    [Fact]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-125")]
    public async Task DZ20_each_mismatched_add_change_or_history_read_leaves_exactly_one_denial_with_the_disease_context_mismatch_code()
    {
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var (d1, v1) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, T2dm)));
        var (d2, _) = await AddDiseaseOkAsync(s.Physician, e2, p2, Disease(Coded(m, Htn)));

        // 要求を送る前に数える。要求を先に送ると、拒否の記録のコミットが数えるより早いときに before へ混ざる（#789）
        async Task ExpectOneDenial(Func<Task<HttpResponseMessage>> call, string label)
        {
            var before = await CountAsync("SELECT count(*) FROM access.authorization_denial WHERE operation = 'order.disease_context_mismatch'");
            var response = await call();
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal(ProblemOf("disease-context-mismatch"), await ProblemTypeAsync(response));
            Assert.True(before + 1 == await CountAsync("SELECT count(*) FROM access.authorization_denial WHERE operation = 'order.disease_context_mismatch'"), label);
        }

        await ExpectOneDenial(() => AddDiseaseAsync(s.Physician, e1, p2, Disease(Coded(m, Dyslipidemia))), "付ける");
        await ExpectOneDenial(() => ChangeDiseaseAsync(s.Physician, d1, ChangeBody(p2, e1, v1, "updated", Disease(Coded(m, T2dm), primary: true))), "変える（病名の患者）");
        await ExpectOneDenial(() => ChangeDiseaseAsync(s.Physician, d1, ChangeBody(p1, e2, v1, "updated", Disease(Coded(m, T2dm), primary: true))), "変える（受付の患者）");
        await ExpectOneDenial(() => HistoryAsync(s.Physician, d2, e1), "版の履歴");
        // 成功の監査（disease.added・disease.version_finalized）の数に、未遂は混ざらない
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "disease.added", p1));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "disease.version_finalized", p1));
        // 未遂の監査の患者は受付・病名の行の値（本文の値ではない）。4つとも P1 の受付か P1 の病名なので P1 に付く
        Assert.Equal(4, await CountAuditAsync(s.Tenant, "disease.context_mismatch", p1, "denied"));
        Assert.Equal(0, await CountAuditAsync(s.Tenant, "disease.context_mismatch", p2, "denied"));
    }

    // ---------- マスタの検索に別の医療機関の版が出ない（セキュリティの推奨） ----------

    [Fact]
    [Trait("Req", "NFR-012")]
    public async Task DZ22_master_search_returns_only_the_current_release_of_the_own_clinic()
    {
        var a = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        var ma = await SeedDiseaseMasterAsync(a.Tenant);
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var mb = await SeedDiseaseMasterAsync(b.Tenant);

        var diseases = await SearchDiseaseMasterAsync(b.Physician, "糖尿");
        var modifiers = await SearchModifierMasterAsync(b.Physician, "急性");

        Assert.Equal(HttpStatusCode.OK, diseases.StatusCode);
        var diseaseText = await diseases.Content.ReadAsStringAsync(Ct);
        Assert.Contains(mb.Release.ToString(), diseaseText, StringComparison.Ordinal);
        Assert.Contains(T2dmName, diseaseText, StringComparison.Ordinal);
        Assert.DoesNotContain(ma.Release.ToString(), diseaseText, StringComparison.Ordinal);
        var modifierText = await modifiers.Content.ReadAsStringAsync(Ct);
        Assert.Contains(mb.Release.ToString(), modifierText, StringComparison.Ordinal);
        Assert.DoesNotContain(ma.Release.ToString(), modifierText, StringComparison.Ordinal);

        // q は100文字まで
        Assert.Equal(HttpStatusCode.BadRequest, (await SearchDiseaseMasterAsync(b.Physician, new string('病', 101))).StatusCode);
    }

    // ---------- 架空のマスタの読み込み（DZ-08 の「同じ版の中身を変えたファイルの読み込みが止まる」、5.2節） ----------

    [Fact]
    [Trait("Req", "REQ-401")]
    public async Task DZ08_the_fictional_disease_master_loads_once_and_a_file_with_the_same_version_but_changed_content_is_refused()
    {
        var tenant = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var id = new TenantId(tenant.Id);
        var owner = Root.Database.OwnerConnectionString;

        Assert.Equal(4, await OrdersModule.SeedDevelopmentMastersAsync(owner, id, Ct)); // 医薬品・用法・病名・検査（#532）の4つの版
        Assert.Equal(0, await OrdersModule.SeedDevelopmentMastersAsync(owner, id, Ct)); // 同じ中身の読み込み直しは何もしない
        Assert.True(await CountAsync("SELECT count(*) FROM orders.disease_master WHERE tenant_id = @t", ("t", tenant.Id)) > 0);
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.disease_master WHERE tenant_id = @t AND (claim_code = '0000999' OR claim_code !~ '^9')", ("t", tenant.Id)));

        await using var stream = typeof(OrdersModule).Assembly.GetManifestResourceStream(OrdersModule.DevelopmentDiseaseMasterResource)!;
        using var reader = new StreamReader(stream);
        var changed = (await reader.ReadToEndAsync(Ct)).Replace("\"9000101\"", "\"9000199\"", StringComparison.Ordinal);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => OrdersModule.LoadMasterAsync(owner, id, changed, Ct));
        Assert.StartsWith("master-version-content-changed", error.Message, StringComparison.Ordinal);

        var uncodedClaim = (await new StreamReader(typeof(OrdersModule).Assembly.GetManifestResourceStream(OrdersModule.DevelopmentDiseaseMasterResource)!).ReadToEndAsync(Ct))
            .Replace("\"2026.12.1\"", "\"2099.1.1\"", StringComparison.Ordinal).Replace("\"9000101\"", "\"0000999\"", StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => OrdersModule.LoadMasterAsync(owner, id, uncodedClaim, Ct)); // 未コード化の符号と重なる傷病名コード
    }

    // ---------- DZ-01：病名の状態の生成の関数（コードの推奨4。4.2節） ----------

    [Fact]
    [Trait("Req", "REQ-401-3")]
    public void DZ01_AC4_the_outcome_pair_and_the_disease_state_are_only_made_by_their_factories_which_refuse_inconsistent_values()
    {
        var start = new DateOnly(2025, 4, 1);
        Assert.True(DiseaseOutcomeOn.TryCreate(DiseaseOutcome.None, null, out var none));
        Assert.Equal(DiseaseOutcomeOn.None, none);
        Assert.False(DiseaseOutcomeOn.TryCreate(DiseaseOutcome.None, start, out _));     // None で日付あり
        Assert.False(DiseaseOutcomeOn.TryCreate(DiseaseOutcome.Cured, null, out _));     // 転帰ありで日付なし
        Assert.False(DiseaseOutcomeOn.TryCreate((DiseaseOutcome)99, start, out _));      // 知らない転帰
        Assert.True(DiseaseOutcomeOn.TryCreate(DiseaseOutcome.Cured, start, out var cured));

        var name = new UncodedDiseaseName("架空の病名");
        Assert.Equal(DiseaseClaimCode.Uncoded, name.ClaimCodeOrUncoded);
        Assert.True(DiseaseOutcomeOn.TryCreate(DiseaseOutcome.Cured, start.AddDays(-1), out var early));
        Assert.False(DiseaseState.TryCreate(name, [], start, false, false, early, out _, out var error));
        Assert.Equal("outcome-before-start", error);
        Assert.True(DiseaseState.TryCreate(name, [], start, false, false, cured, out var state, out _)); // 転帰日 = 開始日は通る
        Assert.Equal(start, state.StartedOn);

        Assert.True(DiseaseModifierCode.TryParse("ZM0001", out var code));
        Assert.True(DiseaseModifierClaimCode.TryParse("9101", out var claim));
        var modifier = new DiseaseModifier(MasterReleaseId.New(), code, "急性", claim, ModifierPosition.Prefix);
        Assert.False(DiseaseState.TryCreate(name, [modifier, modifier], start, false, false, none, out _, out error));
        Assert.Equal("duplicate-modifier", error);
        Assert.False(DiseaseState.TryCreate(name, Enumerable.Range(0, 21).Select(_ => modifier with { Release = MasterReleaseId.New() }).ToList(), start, false, false, none, out _, out error));
        Assert.Equal("too-many-modifiers", error);
    }
}
