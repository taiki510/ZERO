using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// RL-25（受付に残るもの。HZ-158）のうち、Orders が持つ検査の指示・病名・栄養指導の依頼と、同じ患者の別の受付を数えないことの受入試験（#545、リスクA）。
/// 実装より先に、実装者とは別に qa が書いた。PR #906 の臨床安全の実装前の確かめ（足りない 1）を受けて足した。
/// 設計メモ docs/specs/reception-list-remaining.md の 4.4、5.2（<c>IEncounterOpenWork</c>。Orders の実装は「処方・検査の指示・病名・栄養指導の依頼。下書きを持つ種類は下書きと、
/// 確定して取消していないもの」）、7.1（1件の受付の <c>openWork</c>）、7.2（戻しの応答の <c>openWork</c>）、12.1 の RL-25。
/// <para>
/// 種類の符号は設計メモ 5.2 の例と 14.7 の表の <c>lab_order</c>・<c>disease</c>・<c>nutrition_request</c>（<see cref="Issue545Base"/> の推測した点 (6)）。
/// 病名には下書きの表がない（今の Orders の表は <c>orders.disease</c>・<c>disease_version</c>・<c>disease_cancellation</c> だけ。代行入力の未確定 <c>disease_draft</c> はまだない。
/// 2026-12-17 に移行のファイルを grep して確かめた）ので、病名は確定（と取消）だけを置く。検査の指示と栄養指導の依頼の下書きは記録の確定を止める（409 <c>open-order-drafts</c>。
/// lab-orders-and-nutrition-requests.md 6.5）ので、「診察終了」の受付には確定したものだけが残る。
/// </para>
/// 指示・依頼・病名は本物の API で作る（検査・病名のマスタは管理用の接続で入れる。Issue532LabTestBase・Issue467Base と同じ値の一部）。架空の値だけを使う。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue545OpenWorkOrdersTests : Issue545Base
{
    private const string HbA1c = "ZL9001";
    /// <summary>病名のマスタの架空の符号（同じ患者に転帰していない同じ病名を2つ付けると 409 disease-duplicate なので、付けるたびに次の符号を使う）。</summary>
    private static readonly string[] DiseaseCodes = ["ZD9101", "ZD9102", "ZD9103", "ZD9104", "ZD9105", "ZD9106", "ZD9107", "ZD9108"];

    private int _nextDisease;

    private sealed record OrderMasters(Guid Lab, Guid Disease);

    // ======================= 種類・状態・件数 =======================

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-158")]
    public async Task RL25_lab_orders_diseases_and_nutrition_requests_are_counted_by_kind_and_state_on_the_encounter_and_on_the_revert_and_discarded_or_cancelled_ones_are_not()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedOrderMastersAsync(s.Tenant);
        var (e, p) = await AcceptedAsync(s, 1);
        await StartOkAsync(s.Physician, e, p);

        // 数えるもの：検査の指示の下書き1・確定1、病名の確定1、栄養指導の依頼の下書き1・確定1
        await CreateLabDraftAsync(s, e, p);
        await FinalizedLabAsync(s, m, e, p);
        await FinalizedDiseaseAsync(s, m, e, p);
        await CreateNrDraftAsync(s, e, p);
        await FinalizedNrAsync(s, e, p);
        // 数えないもの：破棄した下書き（検査・依頼）、取消した確定（検査・病名・依頼）
        await DiscardLabDraftAsync(s, e, p);
        await CancelLabAsync(s, e, p, await FinalizedLabAsync(s, m, e, p));
        await CancelDiseaseAsync(s, e, p, await FinalizedDiseaseAsync(s, m, e, p));
        await DiscardNrDraftAsync(s, e, p);
        await CancelNrAsync(s, e, p, await FinalizedNrAsync(s, e, p));

        const string expected = "disease/finalized=1,lab_order/draft=1,lab_order/finalized=1,nutrition_request/draft=1,nutrition_request/finalized=1";
        var one = await GetEncounterAsync(s.Physician, e);
        Assert.Equal("accepted", RevertToOf(one));
        Assert.Equal(expected, OpenWorkOf(one));
        AssertOnlyKindStateCount(one);
        var before = await LeftWorkRowsAsync(s.Tenant);

        var reverted = await RevertOkAsync(s.Physician, e, p, "accepted");

        Assert.Equal(expected, OpenWorkOf(reverted));
        AssertOnlyKindStateCount(reverted);
        Assert.Equal(before, await LeftWorkRowsAsync(s.Tenant)); // 戻しは何も破棄・取消しない（4.4）
        Assert.Equal("accepted", await StatusAsync(e));
    }

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-158")]
    public async Task RL25_a_finished_encounter_counts_its_finalized_lab_order_disease_and_nutrition_request_with_the_record_before_and_after_the_revert()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedOrderMastersAsync(s.Tenant);
        var (e, p) = await AcceptedAsync(s, 1);
        await StartOkAsync(s.Physician, e, p);
        await FinalizedLabAsync(s, m, e, p);
        await FinalizedDiseaseAsync(s, m, e, p);
        await FinalizedNrAsync(s, e, p);
        await CancelLabAsync(s, e, p, await FinalizedLabAsync(s, m, e, p)); // 取消したものは数えない
        await FinishAsync(s.Physician, e, p);
        Assert.Equal("examination_finished", await StatusAsync(e));

        const string expected = "clinical_record/finalized=1,disease/finalized=1,lab_order/finalized=1,nutrition_request/finalized=1";
        var one = await GetEncounterAsync(s.Physician, e);
        Assert.Equal("in_examination", RevertToOf(one));
        Assert.Equal(expected, OpenWorkOf(one));
        var before = await LeftWorkRowsAsync(s.Tenant);

        var reverted = await RevertOkAsync(s.Physician, e, p, "in_examination");

        Assert.Equal(expected, OpenWorkOf(reverted));
        Assert.Equal(before, await LeftWorkRowsAsync(s.Tenant));
    }

    // ======================= 同じ患者の別の受付 =======================

    [Fact]
    [Trait("Req", "REQ-105-2")]
    [Trait("Hazard", "HZ-158")]
    public async Task RL25_the_same_patients_previous_day_and_second_same_day_encounters_are_not_counted_on_this_encounter()
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedOrderMastersAsync(s.Tenant);
        var nurse = await NurseOfAsync(s);

        // 前の日の受付（同じ患者）：予診・記録の下書き・検査・病名・依頼を置いてから、診療日を前の日にする
        var (previous, p) = await AcceptedAsync(s, 1);
        await PutEveryKindAsync(s, m, nurse, previous, p);
        await MoveToPastAsync(previous);

        // 今日の1件目（同じ患者）：何も置かない「診察中」
        var today = await CreateOkAsync(s.Clerk, CreateBody(p, s));
        await StartOkAsync(s.Physician, today, p);

        // 今日の2件目（同じ患者・別の診療科）：すべての種類を置く
        var second = await CreateOkAsync(s.Clerk, CreateBody(p, s, s.Diabetes, sameDayReason: "架空の理由：同じ日の別の科"));
        await PutEveryKindAsync(s, m, nurse, second, p);

        // 比べが空振りしていない：2件目には、2件目に置いたものがそのまま数えられる（受付ごとに数える）
        const string everyKind = "clinical_record/draft=1,disease/finalized=1,lab_order/draft=1,lab_order/finalized=1,nutrition_request/draft=1,nutrition_request/finalized=1,preinterview/finalized=1";
        Assert.Equal(everyKind, OpenWorkOf(await GetEncounterAsync(s.Physician, second)));

        var one = await GetEncounterAsync(s.Physician, today);
        Assert.Equal("accepted", RevertToOf(one));
        Assert.Equal("", OpenWorkOf(one)); // 患者で数えると、前の日と2件目のものが混ざる

        var reverted = await RevertOkAsync(s.Physician, today, p, "accepted");
        Assert.Equal("", OpenWorkOf(reverted));
        Assert.Equal(everyKind, OpenWorkOf(await GetEncounterAsync(s.Physician, second))); // 1件目の戻しで2件目のものは変わらない
    }

    /// <summary>
    /// 受付に、予診の確定・医師の記録の下書き・検査の指示の下書きと確定・病名の確定・栄養指導の依頼の下書きと確定を1件ずつ置く（受付は「診察中」になる）。
    /// </summary>
    private async Task PutEveryKindAsync(Setup s, OrderMasters m, Browser nurse, string e, string p)
    {
        await PreExamineAsync(nurse, e, p);
        await StartOkAsync(s.Physician, e, p);
        await CreateDraftOkAsync(s.Physician, e, p);
        await CreateLabDraftAsync(s, e, p);
        await FinalizedLabAsync(s, m, e, p);
        await FinalizedDiseaseAsync(s, m, e, p);
        await CreateNrDraftAsync(s, e, p);
        await FinalizedNrAsync(s, e, p);
    }

    private static void AssertOnlyKindStateCount(JsonNode holder)
    {
        foreach (var item in holder["openWork"]!.AsArray())
            Assert.Equal(["count", "kind", "state"], item!.AsObject().Select(kv => kv.Key).Order(StringComparer.Ordinal).ToArray()); // 中身・患者の値・書き手を返さない
    }

    // ======================= 指示・依頼・病名の口（lab-orders-and-nutrition-requests.md 7節、diseases.md 7.2・15.5） =======================

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response, HttpStatusCode expected, string what)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{what} が {(int)response.StatusCode}（{(int)expected} のはず）：{text}");
        return JsonNode.Parse(text.Length == 0 ? "{}" : text)!;
    }

    private static async Task<(string Id, int Revision)> CreateLabDraftAsync(Setup s, string e, string p)
    {
        var json = await OkAsync(await s.Physician.PostAsync($"{Enc}/{e}/lab-orders", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p }),
            HttpStatusCode.Created, "検査の指示の作成");
        return ((string)json["labOrderId"]!, (int)json["revision"]!);
    }

    /// <summary>HbA1c・次回の受診時・外注の検査の指示を確定し、(指示ID, 版ID) を返す。</summary>
    private static async Task<(string Id, string VersionId)> FinalizedLabAsync(Setup s, OrderMasters m, string e, string p)
    {
        var (id, revision) = await CreateLabDraftAsync(s, e, p);
        var saved = await OkAsync(await s.Physician.SendAsync(HttpMethod.Put, $"/api/lab-orders/{id}/draft", new JsonObject
        {
            ["patientId"] = p,
            ["encounterId"] = e,
            ["expectedRevision"] = revision,
            ["timing"] = "next_visit",
            ["destination"] = "outside",
            ["items"] = new JsonArray(new JsonObject { ["itemNo"] = 1, ["testReleaseId"] = m.Lab.ToString(), ["testCode"] = HbA1c }),
        }), HttpStatusCode.OK, "検査の指示の保存");
        var finalized = await OkAsync(await s.Physician.PostAsync($"/api/lab-orders/{id}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p, ["encounterId"] = e, ["expectedRevision"] = (int)saved["revision"]!,
        }), HttpStatusCode.OK, "検査の指示の確定");
        return (id, (string)finalized["versionId"]!);
    }

    private static async Task DiscardLabDraftAsync(Setup s, string e, string p)
    {
        var (id, revision) = await CreateLabDraftAsync(s, e, p);
        await OkAsync(await s.Physician.PostAsync($"/api/lab-orders/{id}/discard", new JsonObject { ["patientId"] = p, ["encounterId"] = e, ["expectedRevision"] = revision }),
            HttpStatusCode.OK, "検査の指示の下書きの破棄");
    }

    private static async Task CancelLabAsync(Setup s, string e, string p, (string Id, string VersionId) lab) =>
        await OkAsync(await s.Physician.PostAsync($"/api/lab-orders/{lab.Id}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p, ["encounterId"] = e, ["expectedVersionId"] = lab.VersionId, ["cause"] = "mixup", ["reason"] = "架空の理由：別の患者の指示だった",
        }), HttpStatusCode.OK, "検査の指示の取消");

    private async Task<(string Id, string VersionId)> FinalizedDiseaseAsync(Setup s, OrderMasters m, string e, string p)
    {
        var code = DiseaseCodes[_nextDisease++];
        var json = await OkAsync(await s.Physician.PostAsync($"{Enc}/{e}/diseases", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = p,
            ["disease"] = new JsonObject
            {
                ["name"] = new JsonObject { ["coded"] = true, ["releaseId"] = m.Disease.ToString(), ["code"] = code },
                ["modifiers"] = new JsonArray(),
                ["startedOn"] = "2025-04-01",
                ["suspected"] = false,
                ["primary"] = false,
                ["outcome"] = new JsonObject { ["kind"] = "none" },
            },
        }), HttpStatusCode.Created, "病名の確定");
        return ((string)json["diseaseId"]!, (string)json["versionId"]!);
    }

    private static async Task CancelDiseaseAsync(Setup s, string e, string p, (string Id, string VersionId) disease) =>
        await OkAsync(await s.Physician.PostAsync($"/api/diseases/{disease.Id}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p, ["encounterId"] = e, ["versionId"] = disease.VersionId, ["cause"] = "mixup", ["reason"] = "架空の理由：別の患者の病名だった",
        }), HttpStatusCode.OK, "病名の取消");

    private static async Task<(string Id, int Revision)> CreateNrDraftAsync(Setup s, string e, string p)
    {
        var json = await OkAsync(await s.Physician.PostAsync($"{Enc}/{e}/nutrition-requests", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p }),
            HttpStatusCode.Created, "栄養指導の依頼の作成");
        return ((string)json["nutritionRequestId"]!, (int)json["revision"]!);
    }

    private static async Task<(string Id, string VersionId)> FinalizedNrAsync(Setup s, string e, string p)
    {
        var (id, revision) = await CreateNrDraftAsync(s, e, p);
        var saved = await OkAsync(await s.Physician.SendAsync(HttpMethod.Put, $"/api/nutrition-requests/{id}/draft", new JsonObject
        {
            ["patientId"] = p, ["encounterId"] = e, ["expectedRevision"] = revision, ["purpose"] = "架空の試験：食事の量の見直し", ["requestedGuidance"] = "", ["cautions"] = "",
        }), HttpStatusCode.OK, "栄養指導の依頼の保存");
        var finalized = await OkAsync(await s.Physician.PostAsync($"/api/nutrition-requests/{id}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p, ["encounterId"] = e, ["expectedRevision"] = (int)saved["revision"]!,
        }), HttpStatusCode.OK, "栄養指導の依頼の確定");
        return (id, (string)finalized["versionId"]!);
    }

    private static async Task DiscardNrDraftAsync(Setup s, string e, string p)
    {
        var (id, revision) = await CreateNrDraftAsync(s, e, p);
        await OkAsync(await s.Physician.PostAsync($"/api/nutrition-requests/{id}/discard", new JsonObject { ["patientId"] = p, ["encounterId"] = e, ["expectedRevision"] = revision }),
            HttpStatusCode.OK, "栄養指導の依頼の下書きの破棄");
    }

    private static async Task CancelNrAsync(Setup s, string e, string p, (string Id, string VersionId) nr) =>
        await OkAsync(await s.Physician.PostAsync($"/api/nutrition-requests/{nr.Id}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p, ["encounterId"] = e, ["expectedVersionId"] = nr.VersionId, ["cause"] = "mixup", ["reason"] = "架空の理由：別の患者の依頼だった",
        }), HttpStatusCode.OK, "栄養指導の依頼の取消");

    // ======================= マスタ（架空の版。Issue532LabTestBase・Issue467Base と同じ値の一部） =======================

    private async Task<OrderMasters> SeedOrderMastersAsync(TestTenant tenant)
    {
        var lab = Guid.NewGuid();
        var disease = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task Exec(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
        }

        string Sha(Guid id) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(id.ToByteArray()));
        await Exec("SELECT set_config('zero.tenant_id', @t, true)", ("t", tenant.Id.ToString()));
        await Exec("""
            INSERT INTO orders.master_release (id, tenant_id, kind, source, version, published_on, content_sha256)
            VALUES (@lab, @t, 'lab', 'ZERO試験マスタ', '2026.12.1', DATE '2026-12-01', @shaLab),
                   (@dz, @t, 'disease', 'ZERO試験マスタ', '2026.12.1', DATE '2026-12-01', @shaDz)
            """, ("lab", lab), ("dz", disease), ("t", tenant.Id), ("shaLab", Sha(lab)), ("shaDz", Sha(disease)));
        await Exec("""
            INSERT INTO orders.lab_test (tenant_id, release_id, release_kind, code, name, name_kana, specimen, available)
            VALUES (@t, @r, 'lab', @c, 'HbA1c', 'エイチビーエーワンシー', 'blood', true)
            """, ("t", tenant.Id), ("r", lab), ("c", HbA1c));
        for (var i = 0; i < DiseaseCodes.Length; i++)
        {
            await Exec("""
                INSERT INTO orders.disease_master (tenant_id, release_id, release_kind, code, name, name_kana, claim_code, available)
                VALUES (@t, @r, 'disease', @c, @n, @k, @cc, true)
                """, ("t", tenant.Id), ("r", disease), ("c", DiseaseCodes[i]), ("n", $"架空の病名{i + 1}"), ("k", $"カクウノビョウメイ{i + 1}"), ("cc", $"90001{i + 1:D2}"));
        }
        await Exec("""
            INSERT INTO orders.master_current (tenant_id, kind, release_id) VALUES (@t, 'lab', @lab), (@t, 'disease', @dz)
            ON CONFLICT (tenant_id, kind) DO UPDATE SET release_id = EXCLUDED.release_id
            """, ("t", tenant.Id), ("lab", lab), ("dz", disease));
        await tx.CommitAsync(Ct);
        return new OrderMasters(lab, disease);
    }
}
