using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using Zero.Api.Tests.Auth;

using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Orders;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計連携 BL-4b：病名を中途データに入れる（#467、リスクA）の受入試験の共通部分。実装より先に、実装者とは別に qa が書いた。
/// 設計メモ：docs/specs/billing-medical-data.md（3節の1・2、4.1・4.3 の <c>submission_disease_item</c>、5節・5.2、6.1 の手順8、9節の BL-4b、11節の1）、
/// docs/specs/diseases.md（4.3 の公開の読み <c>IEncounterDiseasesForBilling.ListAsync</c>、4.4、12節の BL-4b・未決3・未決7）、
/// docs/specs/billing-link-m3.md 12.3・12.4・12.8（病名の写しと「送った後に変わった」の比べ）、ADR-0035。
/// 受入条件（#467）：1 病名の明細の表と送信の内容、2 確定した版だけ（下書き・代行入力の未確定は送らない。REQ-501 の1）、
/// 3 処方と病名を1回の送信にまとめ、同じ日の2回目を作らない、4 模擬の相手と台本を病名に広げる。
/// PM の申し送り（チケットのコメント）：(i) 送った病名の版の集まり＝送った時点の ListAsync の集まり、(ii) 病名を 12.3 の比べに加える、
/// (iii) 削除を止める条件を「送り直す中身（処方・病名）がない」に直す。
/// <para>
/// 設計メモが決めていなくて推測した点（実装で食い違えば、名前の合わせ込みはこのファイルだけで済むようにしてある。PR 本文にも挙げた）：
/// (P1) <c>submission_disease_item</c> の列名は 4.3 のとおり（disease_id・disease_version_id・disease_claim_code・disease_name・modifier_codes・started_on・
///      suspected・outcome・outcome_on）。主病の列は「primary」が SQL の予約語なので、<c>primary</c> か <c>is_primary</c> のどちらでも読む（<see cref="DiseaseItemRowsAsync"/> は
///      行を JSON にして読むので、列の並びに頼らない）。
/// (P2) 下見の応答は、処方の <c>drugs</c> と並べて病名の明細を <c>diseases</c> に持ち、各要素に versionId・claimCode・name・coded を持つ（diseases.md 7.2：未コード化の病名を下見で知らせる）。
/// (P3) 模擬の相手の故障 (d)「病名だけ残る」（設計メモ 5.2、ORCA の 20）の名前は <c>MedicalDataPartialDiseasesOnly</c>（BL-4 の MedicalDataPartialDrugsOnly と対の名前）。
/// (P4) 送信の 500（ListAsync の版の患者が受付の患者と違う。diseases.md 4.3）の problem の符号は問わない。500 であること、何も書かないこと、部品を呼ばないことを見る。
/// </para>
/// 架空の値：病名のマスタは DiseasesTestBase と同じ架空の符号（ZD9001 2型糖尿病 9000001 など、修飾語 ZM9001 急性 9101 など）。未コード化の病名は「架空の未コード化病名」。
/// </summary>
public abstract class Issue467Base : Issue431Base
{
    protected const string T2dm = "ZD9001";
    protected const string Htn = "ZD9002";
    protected const string Uri = "ZD9004";
    protected const string ModAcute = "ZM9001";
    protected const string ModPostOp = "ZM9003";
    protected const string T2dmName = "2型糖尿病";
    protected const string HtnName = "本態性高血圧症";
    protected const string T2dmClaim = "9000001";
    protected const string HtnClaim = "9000002";
    protected const string UriClaim = "9000004";
    protected const string UncodedClaim = "0000999";
    protected const string UncodedName = "架空の未コード化病名";

    // ---------- 架空の病名のマスタ（DiseasesTestBase.SeedDiseaseMasterAsync と同じ値） ----------

    protected sealed record DiseaseMaster(Guid Release);

    private static readonly (string Code, string Name, string Kana, string Claim)[] TestDiseases =
    [
        (T2dm, T2dmName, "ニガタトウニョウビョウ", T2dmClaim),
        (Htn, HtnName, "ホンタイセイコウケツアツショウ", HtnClaim),
        ("ZD9003", "脂質異常症", "シシツイジョウショウ", "9000003"),
        (Uri, "急性上気道炎", "キュウセイジョウキドウエン", UriClaim),
    ];

    private static readonly (string Code, string Name, string Kana, string Position, string Claim)[] TestModifiers =
    [
        (ModAcute, "急性", "キュウセイ", "prefix", "9101"),
        ("ZM9002", "右", "ミギ", "prefix", "9102"),
        (ModPostOp, "術後", "ジュツゴ", "suffix", "9103"),
    ];

    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, DiseaseMaster> _diseaseMasters = new();

    /// <summary>医療機関に試験の病名のマスタの版を入れ、今の版にする（所有者の接続。同じ医療機関では1回だけ入れる）。</summary>
    protected async Task<DiseaseMaster> SeedDiseaseMasterAsync(TestTenant tenant)
    {
        if (_diseaseMasters.TryGetValue(tenant.Id, out var seeded)) return seeded;
        var release = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task Exec(string sql, params (string Name, object? Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await Exec("SELECT set_config('zero.tenant_id', @t, true)", ("t", tenant.Id.ToString()));
        await Exec("""
            INSERT INTO orders.master_release (id, tenant_id, kind, source, version, published_on, content_sha256)
            VALUES (@id, @t, 'disease', 'ZERO試験マスタ', '2026.12.1', DATE '2026-12-01', @sha)
            """, ("id", release), ("t", tenant.Id), ("sha", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(release.ToByteArray()))));
        foreach (var d in TestDiseases)
        {
            await Exec("""
                INSERT INTO orders.disease_master (tenant_id, release_id, release_kind, code, name, name_kana, claim_code, available)
                VALUES (@t, @r, 'disease', @c, @n, @k, @cc, true)
                """, ("t", tenant.Id), ("r", release), ("c", d.Code), ("n", d.Name), ("k", d.Kana), ("cc", d.Claim));
        }

        foreach (var mo in TestModifiers)
        {
            await Exec("""
                INSERT INTO orders.disease_modifier_master (tenant_id, release_id, release_kind, code, name, name_kana, position, claim_code, available)
                VALUES (@t, @r, 'disease', @c, @n, @k, @p, @cc, true)
                """, ("t", tenant.Id), ("r", release), ("c", mo.Code), ("n", mo.Name), ("k", mo.Kana), ("p", mo.Position), ("cc", mo.Claim));
        }

        await Exec("""
            INSERT INTO orders.master_current (tenant_id, kind, release_id) VALUES (@t, 'disease', @r)
            ON CONFLICT (tenant_id, kind) DO UPDATE SET release_id = EXCLUDED.release_id
            """, ("t", tenant.Id), ("r", release));
        await tx.CommitAsync(Ct);
        var master = new DiseaseMaster(release);
        _diseaseMasters[tenant.Id] = master;
        return master;
    }

    // ---------- 病名の本文と口（diseases.md 7.2。DiseasesTestBase と同じ形） ----------

    protected static JsonObject Coded(DiseaseMaster m, string code) => new() { ["coded"] = true, ["releaseId"] = m.Release.ToString(), ["code"] = code };

    protected static JsonObject Uncoded(string text = UncodedName) => new() { ["coded"] = false, ["text"] = text };

    protected static JsonObject Mod(DiseaseMaster m, string code) => new() { ["releaseId"] = m.Release.ToString(), ["code"] = code };

    protected static JsonObject DiseaseBody(JsonObject name, JsonObject[]? modifiers = null, string startedOn = "2025-04-01", bool suspected = false, bool primary = false,
        string outcome = "none", string? outcomeOn = null)
    {
        var o = new JsonObject { ["kind"] = outcome };
        if (outcomeOn is not null) o["on"] = outcomeOn;
        return new JsonObject
        {
            ["name"] = name,
            ["modifiers"] = new JsonArray((modifiers ?? []).Select(x => (JsonNode?)x.DeepClone()).ToArray()),
            ["startedOn"] = startedOn,
            ["suspected"] = suspected,
            ["primary"] = primary,
            ["outcome"] = o,
        };
    }

    /// <summary>病名を付けて確定し、(病名ID, 版ID) を返す（diseases.md 6.2。送ることが確定）。</summary>
    protected static async Task<(string DiseaseId, string VersionId)> AddDiseaseOkAsync(Setup s, string encounterId, string patientId, JsonObject disease)
    {
        var response = await s.Physician.PostAsync($"{Enc}/{encounterId}/diseases", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["disease"] = disease.DeepClone(),
        });
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"病名を付けるのが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        var json = (await JsonOf(response))!;
        return ((string)json["diseaseId"]!, (string)json["versionId"]!);
    }

    /// <summary>病名の新しい版を確定し（転帰・変更・訂正）、版ID を返す（diseases.md 6.3）。</summary>
    protected static async Task<string> ChangeDiseaseOkAsync(Setup s, string diseaseId, string patientId, string encounterId, string expectedVersionId, string changeKind,
        JsonObject disease)
    {
        var body = new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedVersionId"] = expectedVersionId,
            ["changeKind"] = changeKind,
            ["disease"] = disease.DeepClone(),
        };
        if (changeKind == "corrected") body["correctionReason"] = "架空の訂正理由";
        var response = await s.Physician.PostAsync($"/api/diseases/{diseaseId}/versions", body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"病名を変えるのが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (string)(await JsonOf(response))!["versionId"]!;
    }

    /// <summary>2型糖尿病（急性・術後、主病、開始 2025-04-01）。</summary>
    protected static JsonObject T2dmPrimary(DiseaseMaster m) => DiseaseBody(Coded(m, T2dm), [Mod(m, ModAcute), Mod(m, ModPostOp)], primary: true);

    /// <summary>本態性高血圧症（疑い、開始 2025-05-10）。</summary>
    protected static JsonObject HtnSuspected(DiseaseMaster m) => DiseaseBody(Coded(m, Htn), startedOn: "2025-05-10", suspected: true);

    /// <summary>未コード化の病名（転帰 治ゆ、開始 2025-06-01・転帰日 2025-06-20）。</summary>
    protected static JsonObject UncodedCured() => DiseaseBody(Uncoded(), startedOn: "2025-06-01", outcome: "cured", outcomeOn: "2025-06-20");

    // ---------- 準備 ----------

    /// <summary>BL-5 の準備（<see cref="Issue431Base.Ready431"/>）に、病名のマスタと、その受付で確定した病名（付けた順）を足したもの。</summary>
    protected sealed record Ready467(Ready431 R4, DiseaseMaster DM, IReadOnlyList<(string DiseaseId, string VersionId)> Diseases)
    {
        public Ready R => R4.R;

        public Setup S => R4.S;

        public string PatientId => R4.PatientId;

        public string EncounterId => R4.EncounterId;
    }

    /// <summary>
    /// <see cref="Issue431Base.Ready431Async"/> と同じ流れ（記録の下書き → 処方を確定 → 病名を確定 → 記録を確定 → zero なら来院を送って受理、receipt_system なら結び付け）。
    /// 病名は記録の確定の前に付ける（diseases.md 4.4：診察終了の後は 409）。<paramref name="diseases"/> の既定は 2型糖尿病（主病・修飾語2つ）と本態性高血圧症（疑い）。
    /// <paramref name="onEncounter"/> は、病名を付けた後・記録の確定の前に、受付の上で行う追加の操作（変える・未確定の行を置くなど）。
    /// <paramref name="sameDayReason"/> は、同じ患者の同じ日の2つ目の受付にするとき（<paramref name="patient"/> で既存の患者を渡す）。
    /// <paramref name="department"/> は受付の診療科（既定は内科）。同じ患者の同じ日の2つ目の受付も来院を送るときは、別の診療科（糖尿病内科）にする
    /// （同じ日・同じ診療科の2つ目は来院を送れない。HZ-107。#470 の試験が使う）。
    /// </summary>
    protected async Task<Ready467> Ready467Async(string owner = ZeroOwner, Func<Masters, JsonObject[][]>? prescriptions = null,
        Func<DiseaseMaster, JsonObject[]>? diseases = null, Setup? setup = null, int person = 1, string? number = null, bool link = true,
        Func<Setup, DiseaseMaster, string, string, IReadOnlyList<(string DiseaseId, string VersionId)>, Task>? onEncounter = null,
        (string PatientId, string Number)? patient = null, string? sameDayReason = null, Guid? department = null)
    {
        var s = setup ?? await SetUpReceptionAsync();
        var m = await RxMastersAsync(s);
        var dm = await SeedDiseaseMasterAsync(s.Tenant);
        if (setup is null && owner == ReceiptSystemOwner) await SetOwnerAsync(s, ReceiptSystemOwner);
        string patientId;
        string kana = "";
        DateOnly birth = default;
        string zeroNumber = "";
        if (patient is { } existing)
        {
            patientId = existing.PatientId;
            number = existing.Number;
        }
        else
        {
            number ??= NewNumber();
            var p = await PatientAsync(s, person, number);
            patientId = p.PatientId;
            kana = p.NameKana;
            birth = p.BirthDate;
            zeroNumber = p.ZeroNumber;
        }

        var today = await DbTodayAsync();
        var e = await CreateOkAsync(s.Clerk, CreateBody(patientId, s, department: department, sameDayReason: sameDayReason));
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, patientId);
        revision = await SaveOkAsync(s.Physician, recordId, patientId, e, revision, "口渇が続く", "架空の所見", "架空の評価", "架空の計画");
        var rxs = new List<Rx430>();
        foreach (var lines in (prescriptions ?? (mm => [[OnceLine(mm)]]))(m))
            rxs.Add(await FinalizedRxAsync(s, e, patientId, lines));
        var added = new List<(string, string)>();
        foreach (var d in (diseases ?? (x => [T2dmPrimary(x), HtnSuspected(x)]))(dm))
            added.Add(await AddDiseaseOkAsync(s, e, patientId, d));
        if (onEncounter is not null) await onEncounter(s, dm, patientId, e, added);
        var finalized = await FinalizeAsync(s.Physician, recordId, patientId, e, revision);
        Assert.True(finalized.StatusCode == HttpStatusCode.OK, $"記録の確定が {(int)finalized.StatusCode}: {await finalized.Content.ReadAsStringAsync(Ct)}");
        var versionId = (string)(await JsonOf(finalized))!["versionId"]!;

        string? visitSubmission = null;
        if (link && owner == ZeroOwner)
        {
            var state = await StateAsync(await SubmitAsync(s.Clerk, e, patientId), HttpStatusCode.OK);
            Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"来院の送信が受理にならない：{state.ToJsonString()}");
            visitSubmission = SubmissionIdOf(state);
        }
        else if (link)
        {
            Assert.True(patient is null, "receipt_system の2つ目の受付の結び付けは、この準備では扱わない");
            var visitRef = ReceiptSide(s.Tenant.Id, number, today, kana, birth, "01");
            await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e, patientId, today, visitRef), HttpStatusCode.OK);
        }

        var ready = new Ready(s, m, patientId, zeroNumber, number, today, e, rxs, owner, visitSubmission);
        return new Ready467(new Ready431(ready, recordId, versionId, null), dm, added);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Masters> _rxMasters = new();

    private async Task<Masters> RxMastersAsync(Setup s)
    {
        if (_rxMasters.TryGetValue(s.Tenant.Id, out var m)) return m;
        m = await SeedMastersAsync(s.Tenant);
        _rxMasters[s.Tenant.Id] = m;
        return m;
    }

    /// <summary>病名の送信を受理まで送り、送信の ID を返す。</summary>
    protected static Task<string> SendMdIdAsync(Ready467 r, params string[] expected) => SendMdIdAsync(r.R4, expected);

    // ---------- 公開の読み（diseases.md 4.3） ----------

    /// <summary>医療機関の作業の単位の中で ListAsync(受付) を呼び、版の ID を返す（読みだけ。取り消す）。</summary>
    protected async Task<IReadOnlyList<FinalizedDiseaseForBilling>> ListForBillingAsync(TestTenant tenant, string encounterId)
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenant.Id), Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(Ct);
        try
        {
            return await scope.ServiceProvider.GetRequiredService<IEncounterDiseasesForBilling>().ListAsync(Zero.Modules.Reception.EncounterId.From(Guid.Parse(encounterId)), Ct);
        }
        finally
        {
            await unitOfWork.RollbackAsync(Ct);
        }
    }

    protected async Task<Guid[]> ListedVersionIdsAsync(TestTenant tenant, string encounterId) =>
        (await ListForBillingAsync(tenant, encounterId)).Select(x => x.VersionId.Value).Order().ToArray();

    // ---------- 台帳（管理用の接続） ----------

    /// <summary>送った病名の1行（設計メモ 4.3。推測 (P1)）。</summary>
    protected sealed record DiseaseItemRow(int ItemNo, Guid DiseaseId, Guid VersionId, string ClaimCode, string? Name, string[] ModifierCodes, DateOnly StartedOn,
        bool Suspected, bool Primary, string Outcome, DateOnly? OutcomeOn, int Generation);

    /// <summary>その受付の中途データの送信の病名の明細（世代・番号の順）。</summary>
    protected async Task<IReadOnlyList<DiseaseItemRow>> DiseaseItemRowsAsync(string encounterId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT row_to_json(i)::text, s.generation
            FROM billing_link.submission_disease_item i JOIN billing_link.submission s ON s.tenant_id = i.tenant_id AND s.id = i.submission_id
            WHERE s.encounter_id = @e AND s.kind = 'medical_data' ORDER BY s.generation, i.item_no
            """, connection);
        command.Parameters.AddWithValue("e", Guid.Parse(encounterId));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<DiseaseItemRow>();
        while (await reader.ReadAsync(Ct))
        {
            var j = JsonNode.Parse(reader.GetString(0))!;
            var primary = j["primary"] ?? j["is_primary"] ?? throw new Xunit.Sdk.XunitException("submission_disease_item に主病の列（primary か is_primary）がない（推測 (P1)）");
            static DateOnly Day(JsonNode? n) => DateOnly.Parse((string)n!, CultureInfo.InvariantCulture);
            rows.Add(new DiseaseItemRow((int)j["item_no"]!, Guid.Parse((string)j["disease_id"]!), Guid.Parse((string)j["disease_version_id"]!), (string)j["disease_claim_code"]!,
                (string?)j["disease_name"], (j["modifier_codes"]?.AsArray() ?? []).Select(x => (string)x!).ToArray(), Day(j["started_on"]), (bool)j["suspected"]!, (bool)primary,
                (string)j["outcome"]!, j["outcome_on"] is null ? null : Day(j["outcome_on"]), reader.GetInt32(1)));
        }

        return rows;
    }

    protected Task<long> DiseaseItemsAsync(TestTenant tenant) =>
        AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>その受付の中途データの送信の (薬の件数, 病名の件数)（世代1）。</summary>
    protected async Task<(int Drugs, int Diseases)> ItemCountsAsync(string encounterId)
    {
        var text = (string?)await ScalarAdminAsync("""
            SELECT drug_item_count || '/' || disease_item_count FROM billing_link.submission WHERE encounter_id = @e AND kind = 'medical_data' AND generation = 1
            """, ("e", Guid.Parse(encounterId))) ?? throw new Xunit.Sdk.XunitException("中途データの送信がない");
        var parts = text.Split('/');
        return (int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
    }

    // ---------- 版を外から足す（billing-link-m3.md 12.8 の「戻しの後に増えた版」の形。管理用の接続） ----------

    /// <summary>
    /// 病名 diseaseId の今の版の次の版（変更、同じ受付 encounterId）を、管理用の接続で足す（受付の状態の手での戻し（visit-flow.md 10.1）の後に版が増えた形。
    /// 病名の API は診察終了の後の受付を 409 にするので、処方の AddPrescriptionVersionAsync と同じく DB に直接足す）。中身は今の版の中身を写す（修飾語のない病名に使う）。新しい版の ID を返す。
    /// </summary>
    protected async Task<string> AddDiseaseVersionByAdminAsync(string diseaseId, string encounterId)
    {
        var version = Guid.NewGuid();
        var content = Guid.NewGuid();
        await using var admin = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            CREATE TEMP TABLE qa467_v ON COMMIT DROP AS
              SELECT v.* FROM orders.disease_version v WHERE v.disease_id = @d
                AND NOT EXISTS (SELECT 1 FROM orders.disease_version n WHERE n.tenant_id = v.tenant_id AND n.supersedes_version_id = v.id);
            CREATE TEMP TABLE qa467_c ON COMMIT DROP AS SELECT c.* FROM orders.disease_content c JOIN qa467_v v ON v.tenant_id = c.tenant_id AND v.content_id = c.id;
            UPDATE qa467_c SET id = @c, suspected = NOT suspected;
            INSERT INTO orders.disease_content SELECT * FROM qa467_c;
            UPDATE qa467_v SET supersedes_version_id = id, supersedes_version_number = version_number, version_number = version_number + 1, id = @n,
              change_kind = 'updated', correction_reason = NULL, content_id = @c, encounter_id = @e, finalized_at = now(), finalize_request_id = gen_random_uuid();
            INSERT INTO orders.disease_version SELECT * FROM qa467_v;
            """, admin);
        command.Parameters.AddWithValue("d", Guid.Parse(diseaseId));
        command.Parameters.AddWithValue("c", content);
        command.Parameters.AddWithValue("n", version);
        command.Parameters.AddWithValue("e", Guid.Parse(encounterId));
        await using var tx = await admin.BeginTransactionAsync(Ct);
        command.Transaction = tx;
        await command.ExecuteNonQueryAsync(Ct);
        await tx.CommitAsync(Ct);
        return version.ToString();
    }

    /// <summary>
    /// 確定していない病名の中身（病名の行と中身の行だけで、版がない）を管理用の接続で置く。代行入力の未確定（diseases.md 12節：<c>disease_draft</c> は版の表と別に中身を指す）は
    /// まだ作れないので、「版のない中身」をその代わりに置く。名前は <paramref name="name"/>（送られていないことを名前で見る）。
    /// </summary>
    protected async Task PlaceUnfinalizedDiseaseAsync(Setup s, string patientId, string encounterId, string name)
    {
        var disease = Guid.NewGuid();
        await using var admin = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var tx = await admin.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand("""
            INSERT INTO orders.disease (id, tenant_id, patient_id, created_encounter_id, created_by, created_at, create_request_id)
            VALUES (@d, @t, @p, @e, @by, now(), gen_random_uuid());
            INSERT INTO orders.disease_content (id, tenant_id, disease_id, patient_id, disease_release_id, disease_release_kind, disease_code, disease_name,
              started_on, suspected, is_primary, outcome, outcome_on, modifier_count, created_at, created_by)
            VALUES (gen_random_uuid(), @t, @d, @p, NULL, 'disease', NULL, @n, DATE '2025-07-01', false, false, 'none', NULL, 0, now(), @by);
            """, admin, tx);
        command.Parameters.AddWithValue("d", disease);
        command.Parameters.AddWithValue("t", s.Tenant.Id);
        command.Parameters.AddWithValue("p", Guid.Parse(patientId));
        command.Parameters.AddWithValue("e", Guid.Parse(encounterId));
        command.Parameters.AddWithValue("by", s.PhysicianStaff.StaffId);
        command.Parameters.AddWithValue("n", name);
        await command.ExecuteNonQueryAsync(Ct);
        await tx.CommitAsync(Ct);
    }
}
