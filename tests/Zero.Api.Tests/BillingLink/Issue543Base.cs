using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 検査と栄養指導を会計連携の中途データに入れる（#543、M3-14、リスクA）の受入試験の共通部分。
/// 実装より先に、実装者とは別に qa が書いた（実装前なので Status=Pending の試験は落ちる。実装の PR で外す）。
/// 設計メモ：docs/specs/billing-medical-data.md 12節（試験の番号 LN-01〜LN-16 は 12.13.1 の表）、ADR-0058。
/// 土台：BL-4（billing-medical-data.md 3〜7節）、BL-5（billing-link-m3.md 12節）、BL-8（billing-automation.md）、
/// 検査の指示（lab-orders-and-nutrition-requests.md）、栄養指導の記録（nutrition-records.md）。
/// 危険事象：HZ-111（主）、HZ-106、HZ-519、HZ-531。要求：REQ-501 の1、REQ-505。CASE-01-R9。
/// <para>
/// 実装の型はまだないので、HTTP の形・DB の表（設計メモ 12.4 の名前）・模擬の相手（反射）だけを使う（実装前でも全体がコンパイルできるように）。
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、名前の合わせ込みはこのファイルだけで済むようにしてある。PR 本文にも挙げた）：
/// (1) 架空の検査マスタの新しい版は、埋め込みの資源 <see cref="LabMasterResource2"/>（出典は 2026.12.1 と同じ「ZERO架空マスタ」、版 2026.12.2）で、
///     2026.12.1 と同じ符号・名前の12件のすべてに架空の請求用コード（9桁）を持つ（12.4。どの検査に持たせるかは決まっていない。試験は使う検査の値を DB から読み、9桁であることを先に確かめる）。
/// (2) 下見の応答は、送る検査を <c>labs</c>、送る栄養指導を <c>nutrition</c>、送らない前の受付の検査を <c>labsNotSent</c>（配列）、記録のない依頼の数を
///     <c>nutritionRequestsAwaitingRecord</c>（整数）で、止まる理由を今の <c>blockers</c>（符号の配列か、code を持つ物の配列）で返す（12.6）。
///     各行の項目名は決まっていないので、値が下見の本文（<see cref="Issue429Base.Plain"/>）に出るかで見る。
/// (3) 409 <c>lab-claim-code-missing</c>・<c>open-nutrition-record-drafts</c> の本文の項目名は決まっていない。当たった指示の ID・検査の名前、件数（数の値のどれか）・
///     書き手の staffId・表示名が本文に出るかで見る。
/// (4) 印の部分の値は <c>lab_orders</c>・<c>nutrition</c>（12.7 の4）。今の <see cref="Issue431Base.ChangedPartsAsync(Browser, string)"/> で読む。
/// (5) 模擬の相手が受け付けた中途データ（ReceivedMedicalData）の件は、送った送信の型（ReceiptMedicalDataSubmission）の <c>Labs</c>・<c>Nutrition</c> を持つ（12.9）。
///     明細の型の名前は <c>MedicalDataLabItem</c>・<c>MedicalDataNutritionItem</c>（12.4）。栄養指導の形は列挙（<c>GuidanceForm</c>）で、葉の値はその名前。
/// (6) 書き出しの項目名は表の列の lowerCamelCase（12.10）：<c>labItemCount</c>・<c>nutritionItemCount</c>・<c>labOrderVersions</c>・<c>nutritionRecordVersions</c> と、
///     明細の <c>labOrderId</c>・<c>labOrderVersionId</c>・<c>orderItemNo</c>・<c>testCode</c>・<c>testClaimCode</c>・<c>testName</c>・<c>destination</c>・
///     <c>recordId</c>・<c>recordVersionId</c>・<c>recordVersionNumber</c>・<c>guidedAt</c>・<c>guidanceMinutes</c>・<c>guidanceForm</c>・<c>nutritionRequestId</c>・<c>recordedBy</c>。
/// (7) <c>IEncounterLabOrdersForBilling</c> は名前空間 <c>Zero.Modules.Orders</c> に置かれ、<c>ListAsync(EncounterId, CancellationToken)</c> が
///     <c>DueFromEarlier</c> の各行に <c>PatientId</c>（init できる）を持つ（12.5。差し替えの試験 LN-15 が反射で使う。口の名前を変えたら <see cref="DueFromEarlierPort"/> を直す）。
/// </para>
/// 架空の値：患者は「試験　n番」、レセコンの患者番号は R で始まる英数字、医師コード D0001、診療科 01。管理栄養士は「架空 栄養士一」。理由は「架空の理由：…」。
/// 栄養指導の記録の4欄には、漏れを探すための目印の語（<see cref="NgS"/> など）を入れる。
/// </summary>
public abstract class Issue543Base : Issue434Base
{
    protected const string LabMasterResource1 = "Zero.Modules.Orders.Masters.zero-fictional-lab-master-2026.12.1.json";
    protected const string LabMasterResource2 = "Zero.Modules.Orders.Masters.zero-fictional-lab-master-2026.12.2.json";
    protected const string LabVersion1 = "2026.12.1";
    protected const string LabVersion2 = "2026.12.2";

    // 検査（埋め込みの架空の検査マスタの符号）。漏れを探す照らしで重ならないよう、場面ごとに別の検査を使う
    protected const string Hba1c = "ZL0001";          // 当日（P1）
    protected const string Fpg = "ZL0002";            // 当日（P1）
    protected const string RandomGlucose = "ZL0003";  // 当日で取消する（P1）
    protected const string Ldl = "ZL0006";            // 次回の受診時（P1）
    protected const string Tg = "ZL0008";             // 日付（P1）
    protected const string Creatinine = "ZL0009";     // 破棄した下書き（P1）
    protected const string Hdl = "ZL0007";            // 当日・院内（P1）
    protected const string UricAcid = "ZL0010";       // 当日（P2）
    protected const string UrineAlbumin = "ZL0012";   // 次回の受診時（P2）

    protected static readonly IReadOnlyDictionary<string, string> LabNames = new Dictionary<string, string>
    {
        [Hba1c] = "HbA1c", [Fpg] = "空腹時血糖", [RandomGlucose] = "随時血糖", [Ldl] = "LDLコレステロール", [Tg] = "中性脂肪",
        [Creatinine] = "血清クレアチニン（eGFR）", [UricAcid] = "尿酸", [UrineAlbumin] = "尿中アルブミン", [Hdl] = "HDLコレステロール",
    };

    // 栄養指導の記録の4欄の目印（明細・下見・模擬の相手・ログに出ないことを見る。架空の文）
    protected const string NgS = "架空の聞き取り：間食に目印甲";
    protected const string NgO = "架空の所見：体重に目印乙";
    protected const string NgA = "架空の評価：炭水化物に目印丙";
    protected const string NgP = "架空の計画：間食を目印丁";
    protected static readonly string[] NgSoap = [NgS, NgO, NgA, NgP];

    protected const string SameDay = "same_day";
    protected const string NextVisit = "next_visit";
    protected const string OnDate = "date";

    protected const string LabPart = "lab_orders";
    protected const string NutritionPart = "nutrition";

    // ---------- 検査のマスタ（12.4。推測 (1)） ----------

    private readonly Dictionary<(Guid Tenant, string Version), Guid> _labReleases = [];

    /// <summary>
    /// 埋め込みの架空の検査マスタ（版 <paramref name="version"/>）を所有者の接続で読み込み、今の版にして版の ID を返す（同じ医療機関で2回目は読み込まない）。
    /// 2026.12.2 はこのチケットの実装で足す資源で、まだなければその旨で落ちる。
    /// </summary>
    protected async Task<Guid> LoadLabMasterAsync(TestTenant tenant, string version = LabVersion2)
    {
        if (_labReleases.TryGetValue((tenant.Id, version), out var cached)) return cached;
        var resource = version == LabVersion1 ? LabMasterResource1 : LabMasterResource2;
        await using var stream = typeof(Zero.Modules.Orders.OrdersModule).Assembly.GetManifestResourceStream(resource)
            ?? throw new Xunit.Sdk.XunitException($"埋め込みの検査マスタ {resource} がない（設計メモ 12.4：請求用コードを持つ新しい版を実装の PR で足す。推測 (1)）");
        using var reader = new StreamReader(stream);
        await Zero.Modules.Orders.OrdersModule.LoadMasterAsync(Root.Database.OwnerConnectionString, new TenantId(tenant.Id), await reader.ReadToEndAsync(Ct), Ct);
        var id = (Guid)(await ScalarAdminAsync("SELECT id FROM orders.master_release WHERE tenant_id = @t AND kind = 'lab' AND version = @v", ("t", tenant.Id), ("v", version)))!;
        _labReleases[(tenant.Id, version)] = id;
        return id;
    }

    /// <summary>その版の検査の請求用コード（NULL なら null）。列がなければ（実装の前）落ちる。</summary>
    protected async Task<string?> ClaimCodeOfAsync(Guid release, string code) =>
        (string?)await ScalarAdminAsync("SELECT claim_code FROM orders.lab_test WHERE release_id = @r AND code = @c", ("r", release), ("c", code));

    // ---------- 検査の指示（lab-orders-and-nutrition-requests.md 6.2〜6.4、7節の口） ----------

    /// <summary>
    /// 指示1件の準備。<paramref name="Timing"/>：same_day・next_visit・date。<paramref name="OldRelease"/> なら、請求用コードのない版 2026.12.1 を今の版にしている間に確定する
    /// （その後に 2026.12.2 を今の版にする。LN-03）。<paramref name="Cancel"/> なら確定の後に取消す。<paramref name="Discard"/> なら確定せずに下書きを破棄する。
    /// </summary>
    protected sealed record LabSpec(string Timing, string[] Codes, string Destination = "outside", bool OldRelease = false, bool Cancel = false, bool Discard = false,
        int ScheduledInDays = 7);

    protected static LabSpec Lab(string timing, params string[] codes) => new(timing, codes);

    /// <summary>作った指示。破棄したものは VersionId が null。</summary>
    protected sealed record Lab543(string LabOrderId, string? VersionId, LabSpec Spec, Guid Release)
    {
        public string Timing => Spec.Timing;

        public bool Cancelled { get; init; }
    }

    protected static Task<HttpResponseMessage> CreateLabAsync(Browser browser, string encounterId, string patientId) =>
        browser.PostAsync($"{Enc}/{encounterId}/lab-orders", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId });

    /// <summary>指示を作り、保存して（discard でなければ）確定する。日付（date）の指示は受付の診療日の7日後。</summary>
    protected async Task<Lab543> CreateLabOrderAsync(Setup s, string encounterId, string patientId, LabSpec spec, Guid release)
    {
        var created = await CreateLabAsync(s.Physician, encounterId, patientId);
        var createdText = await created.Content.ReadAsStringAsync(Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, $"検査の指示の作成が {(int)created.StatusCode}: {createdText}");
        var json = JsonNode.Parse(createdText)!;
        var id = (string)json["labOrderId"]!;
        var body = new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedRevision"] = (int)json["revision"]!,
            ["timing"] = spec.Timing,
            ["destination"] = spec.Destination,
            ["items"] = new JsonArray(spec.Codes.Select((c, i) => (JsonNode?)new JsonObject { ["itemNo"] = i + 1, ["testReleaseId"] = release.ToString(), ["testCode"] = c }).ToArray()),
        };
        if (spec.Timing == OnDate)
        {
            var serviceDate = await ScalarAdminAsync("SELECT service_date FROM reception.encounter WHERE id = @e", ("e", Guid.Parse(encounterId))) switch
            {
                DateOnly d => d,
                DateTime t => DateOnly.FromDateTime(t),
                var other => throw new Xunit.Sdk.XunitException($"診療日が読めない：{other}"),
            };
            body["scheduledOn"] = serviceDate.AddDays(spec.ScheduledInDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        var saved = await s.Physician.SendAsync(HttpMethod.Put, $"/api/lab-orders/{id}/draft", body);
        var savedText = await saved.Content.ReadAsStringAsync(Ct);
        Assert.True(saved.StatusCode == HttpStatusCode.OK, $"検査の指示の保存が {(int)saved.StatusCode}: {savedText}");
        var revision = (int)JsonNode.Parse(savedText)!["revision"]!;
        if (spec.Discard)
        {
            var discarded = await s.Physician.PostAsync($"/api/lab-orders/{id}/discard", new JsonObject
            {
                ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = revision,
            });
            Assert.True(discarded.StatusCode == HttpStatusCode.OK, $"検査の指示の破棄が {(int)discarded.StatusCode}: {await discarded.Content.ReadAsStringAsync(Ct)}");
            return new Lab543(id, null, spec, release);
        }

        var finalized = await s.Physician.PostAsync($"/api/lab-orders/{id}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = revision,
        });
        var finalizedText = await finalized.Content.ReadAsStringAsync(Ct);
        Assert.True(finalized.StatusCode == HttpStatusCode.OK, $"検査の指示の確定が {(int)finalized.StatusCode}: {finalizedText}");
        var lab = new Lab543(id, (string)JsonNode.Parse(finalizedText)!["versionId"]!, spec, release);
        if (spec.Cancel)
        {
            await CancelLabOkAsync(s, patientId, encounterId, lab);
            lab = lab with { Cancelled = true };
        }

        return lab;
    }

    protected static Task<HttpResponseMessage> CancelLabAsync(Setup s, string patientId, string encounterId, Lab543 lab) =>
        s.Physician.PostAsync($"/api/lab-orders/{lab.LabOrderId}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedVersionId"] = lab.VersionId,
            ["cause"] = "other",
            ["reason"] = "架空の理由：採らずに帰った",
        });

    protected static async Task CancelLabOkAsync(Setup s, string patientId, string encounterId, Lab543 lab)
    {
        var response = await CancelLabAsync(s, patientId, encounterId, lab);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"検査の指示の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    protected static Task CancelLabOkAsync(Ready543 r, Lab543 lab) => CancelLabOkAsync(r.S, r.PatientId, r.EncounterId, lab);

    // ---------- 栄養指導の依頼と記録（lab-orders-and-nutrition-requests.md 6.7・6.9、nutrition-records.md 6節） ----------

    private readonly Dictionary<Guid, (Browser Browser, TestStaff Staff)> _dietitians = [];

    /// <summary>その医療機関の管理栄養士（同じ利用者を使い回す）。</summary>
    protected async Task<(Browser Browser, TestStaff Staff)> DietitianOfAsync(Setup s)
    {
        if (!_dietitians.TryGetValue(s.Tenant.Id, out var d))
            _dietitians[s.Tenant.Id] = d = await LoginStaffAsync(s.Tenant, "test-user-60", "架空 栄養士一", Role.Dietitian);
        return d;
    }

    /// <summary>医師が栄養指導の依頼を作って確定し、（<paramref name="accept"/> なら）管理栄養士が受け付ける。(依頼の ID, 版の ID) を返す。</summary>
    protected async Task<(string Id, string VersionId)> AcceptedRequestAsync(Setup s, string encounterId, string patientId, bool accept = true)
    {
        var created = await s.Physician.PostAsync($"{Enc}/{encounterId}/nutrition-requests", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId });
        var createdText = await created.Content.ReadAsStringAsync(Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, $"依頼の作成が {(int)created.StatusCode}: {createdText}");
        var json = JsonNode.Parse(createdText)!;
        var id = (string)json["nutritionRequestId"]!;
        var saved = await s.Physician.SendAsync(HttpMethod.Put, $"/api/nutrition-requests/{id}/draft", new JsonObject
        {
            ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = (int)json["revision"]!,
            ["purpose"] = "架空の試験：食事の量の見直しをお願いします", ["requestedGuidance"] = "", ["cautions"] = "",
        });
        var savedText = await saved.Content.ReadAsStringAsync(Ct);
        Assert.True(saved.StatusCode == HttpStatusCode.OK, $"依頼の保存が {(int)saved.StatusCode}: {savedText}");
        var finalized = await s.Physician.PostAsync($"/api/nutrition-requests/{id}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = (int)JsonNode.Parse(savedText)!["revision"]!,
        });
        var finalizedText = await finalized.Content.ReadAsStringAsync(Ct);
        Assert.True(finalized.StatusCode == HttpStatusCode.OK, $"依頼の確定が {(int)finalized.StatusCode}: {finalizedText}");
        var versionId = (string)JsonNode.Parse(finalizedText)!["versionId"]!;
        if (accept) await AcceptRequestAsync(s, patientId, id, versionId);
        return (id, versionId);
    }

    /// <summary>管理栄養士が依頼を受け付ける。</summary>
    protected async Task AcceptRequestAsync(Setup s, string patientId, string requestId, string versionId)
    {
        var (dietitian, _) = await DietitianOfAsync(s);
        var accepted = await dietitian.PostAsync($"/api/nutrition-requests/{requestId}/accept", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["expectedVersionId"] = versionId,
        });
        Assert.True(accepted.StatusCode == HttpStatusCode.OK, $"依頼の受け付けが {(int)accepted.StatusCode}: {await accepted.Content.ReadAsStringAsync(Ct)}");
    }

    protected sealed record Ng543(string RecordId, string VersionId, int VersionNumber, string? RequestId, int Minutes, string Form)
    {
        /// <summary>確定した版の指導の日時（訂正の補助は、時間だけを変え、この日時のまま保存し直す）。</summary>
        public DateTimeOffset GuidedAt { get; init; }
    }

    /// <summary>
    /// 既定の指導の日時：受付の受付時刻を、受付の診療日（東京）へ日の単位でずらしたもの（確定は診療日の外の日時を 400 clinical-at-outside-service-date で拒む。
    /// 診療日をずらしていない受付では受付時刻そのもの）。受付ごとに値が違うので、書き出しの細工で別の記録を指すときは、日時も相手の版の値にそろえる。
    /// </summary>
    protected async Task<DateTimeOffset> GuidedAtAsync(string encounterId) =>
        (DateTimeOffset)(DateTime)(await ScalarAdminAsync("""
            SELECT accepted_at + (service_date - (accepted_at AT TIME ZONE 'Asia/Tokyo')::date) * interval '1 day' FROM reception.encounter WHERE id = @i
            """, ("i", Guid.Parse(encounterId))))!;

    private static JsonObject NgBody(string patientId, string encounterId, int revision, DateTimeOffset clinicalAt, int minutes, string form, string? correctionReason = null,
        int versionNumber = 1, int attemptNumber = 1)
    {
        var body = new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["versionNumber"] = versionNumber,
            ["attemptNumber"] = attemptNumber,
            ["expectedRevision"] = revision,
            ["clinicalAt"] = clinicalAt.ToString("O", CultureInfo.InvariantCulture),
            ["guidanceMinutes"] = minutes,
            ["guidanceForm"] = form,
            ["subjective"] = NgS,
            ["objective"] = NgO,
            ["assessment"] = NgA,
            ["plan"] = NgP,
        };
        if (correctionReason is not null) body["correctionReason"] = correctionReason;
        return body;
    }

    /// <summary>管理栄養士が記録を作って保存する（確定しない）。(記録の ID, revision, 版の番号, 試みの番号) を返す。</summary>
    protected async Task<(string RecordId, int Revision, int VersionNumber, int AttemptNumber)> NgDraftAsync(Setup s, string encounterId, string patientId, string? requestId,
        int minutes = 30, string form = "individual", DateTimeOffset? guidedAt = null)
    {
        var (dietitian, _) = await DietitianOfAsync(s);
        var created = await dietitian.PostAsync($"{Enc}/{encounterId}/nutrition-records", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["nutritionRequestId"] = requestId,
        });
        var createdText = await created.Content.ReadAsStringAsync(Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, $"栄養指導の記録の作成が {(int)created.StatusCode}: {createdText}");
        var json = JsonNode.Parse(createdText)!;
        var recordId = (string)json["recordId"]!;
        var saved = await dietitian.SendAsync(HttpMethod.Put, $"/api/nutrition-records/{recordId}/draft",
            NgBody(patientId, encounterId, (int)json["revision"]!, guidedAt ?? await GuidedAtAsync(encounterId), minutes, form));
        var savedText = await saved.Content.ReadAsStringAsync(Ct);
        Assert.True(saved.StatusCode == HttpStatusCode.OK, $"栄養指導の記録の保存が {(int)saved.StatusCode}: {savedText}");
        return (recordId, (int)JsonNode.Parse(savedText)!["revision"]!, (int?)json["versionNumber"] ?? 1, (int?)json["attemptNumber"] ?? 1);
    }

    /// <summary>管理栄養士が記録を作り、時間・形・4欄を保存して確定する。</summary>
    protected async Task<Ng543> FinalizedNgAsync(Setup s, string encounterId, string patientId, string? requestId, int minutes = 30, string form = "individual",
        DateTimeOffset? guidedAt = null)
    {
        var at = guidedAt ?? await GuidedAtAsync(encounterId);
        var (recordId, revision, _, _) = await NgDraftAsync(s, encounterId, patientId, requestId, minutes, form, at);
        var versionId = await FinalizeNgOkAsync(s, recordId, patientId, encounterId, revision);
        return new Ng543(recordId, versionId, 1, requestId, minutes, form) { GuidedAt = at };
    }

    protected Task<Ng543> FinalizedNgAsync(Ready543 r, bool withRequest = false, int minutes = 30, string form = "individual") =>
        FinalizedNgAsync(r.S, r.EncounterId, r.PatientId, withRequest ? r.RequestId ?? throw new Xunit.Sdk.XunitException("場面に依頼がない") : null, minutes, form);

    private async Task<string> FinalizeNgOkAsync(Setup s, string recordId, string patientId, string encounterId, int revision, int versionNumber = 1, int attemptNumber = 1)
    {
        var (dietitian, _) = await DietitianOfAsync(s);
        var finalized = await dietitian.PostAsync($"/api/nutrition-records/{recordId}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId,
            ["versionNumber"] = versionNumber, ["attemptNumber"] = attemptNumber, ["expectedRevision"] = revision,
        });
        var text = await finalized.Content.ReadAsStringAsync(Ct);
        Assert.True(finalized.StatusCode == HttpStatusCode.OK, $"栄養指導の記録の確定が {(int)finalized.StatusCode}: {text}");
        return (string)JsonNode.Parse(text)!["versionId"]!;
    }

    /// <summary>訂正の下書きを作る（確定しない。時間だけを変え、指導の日時は元の版のまま）。(revision, 版の番号, 試みの番号) を返す。</summary>
    protected async Task<(int Revision, int VersionNumber, int AttemptNumber)> NgCorrectionDraftAsync(Setup s, string encounterId, string patientId, Ng543 ng, int minutes)
    {
        var (dietitian, _) = await DietitianOfAsync(s);
        var started = await dietitian.PostAsync($"/api/nutrition-records/{ng.RecordId}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["baseVersionId"] = ng.VersionId,
        });
        var startedText = await started.Content.ReadAsStringAsync(Ct);
        Assert.True(started.StatusCode == HttpStatusCode.Created, $"栄養指導の記録の訂正の作成が {(int)started.StatusCode}: {startedText}");
        var json = JsonNode.Parse(startedText)!;
        var saved = await dietitian.SendAsync(HttpMethod.Put, $"/api/nutrition-records/{ng.RecordId}/draft",
            NgBody(patientId, encounterId, (int)json["revision"]!, ng.GuidedAt, minutes, ng.Form, "架空の理由：時間の誤記", (int)json["versionNumber"]!));
        var savedText = await saved.Content.ReadAsStringAsync(Ct);
        Assert.True(saved.StatusCode == HttpStatusCode.OK, $"栄養指導の記録の訂正の保存が {(int)saved.StatusCode}: {savedText}");
        return ((int)JsonNode.Parse(savedText)!["revision"]!, (int?)json["versionNumber"] ?? ng.VersionNumber + 1, (int?)json["attemptNumber"] ?? 1);
    }

    /// <summary>記録を訂正して確定する（時間を変える）。新しい版を返す。</summary>
    protected async Task<Ng543> CorrectNgAsync(Setup s, string encounterId, string patientId, Ng543 ng, int minutes = 45)
    {
        var (revision, number, attempt) = await NgCorrectionDraftAsync(s, encounterId, patientId, ng, minutes);
        var versionId = await FinalizeNgOkAsync(s, ng.RecordId, patientId, encounterId, revision, number, attempt);
        return ng with { VersionId = versionId, VersionNumber = number, Minutes = minutes };
    }

    protected Task<Ng543> CorrectNgAsync(Ready543 r, Ng543 ng, int minutes = 45) => CorrectNgAsync(r.S, r.EncounterId, r.PatientId, ng, minutes);

    /// <summary>記録の版を取消す。</summary>
    protected async Task VoidNgAsync(Setup s, string encounterId, string patientId, Ng543 ng)
    {
        var (dietitian, _) = await DietitianOfAsync(s);
        var response = await dietitian.PostAsync($"/api/nutrition-records/{ng.RecordId}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["versionId"] = ng.VersionId,
            ["reason"] = "架空の理由：別の患者の受付に書いた",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"栄養指導の記録の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    protected Task VoidNgAsync(Ready543 r, Ng543 ng) => VoidNgAsync(r.S, r.EncounterId, r.PatientId, ng);

    /// <summary>下書き（版1・訂正の下書き）を破棄する。</summary>
    protected async Task DiscardNgAsync(Setup s, string encounterId, string patientId, string recordId, int versionNumber, int attemptNumber, int revision)
    {
        var (dietitian, _) = await DietitianOfAsync(s);
        var response = await dietitian.PostAsync($"/api/nutrition-records/{recordId}/discard", new JsonObject
        {
            ["patientId"] = patientId, ["encounterId"] = encounterId, ["versionNumber"] = versionNumber, ["attemptNumber"] = attemptNumber,
            ["expectedRevision"] = revision, ["reason"] = "架空の理由：書きかけを捨てる",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"栄養指導の記録の破棄が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    // ---------- 受付の準備 ----------

    /// <summary>
    /// #543 の場面：BL-5 の Ready431 に、医師の記録の確定の前に作った検査の指示と、（あれば）受け付けた栄養指導の依頼を足したもの。
    /// 栄養指導の記録は、受付ができた後に試験の中で作る（記録は受付の状態を問わず作れる。nutrition-records.md 6.1）。
    /// </summary>
    protected sealed record Ready543(Ready431 X, IReadOnlyList<Lab543> Labs, string? RequestId, string? RequestVersionId)
    {
        public Ready R => X.R;

        public Setup S => X.S;

        public string PatientId => X.PatientId;

        public string EncounterId => X.EncounterId;

        public Lab543 LabOf(string code) => Labs.Single(l => l.Spec.Codes.Contains(code));
    }

    private readonly Dictionary<Guid, Masters> _drugMasters = [];

    /// <summary>
    /// 受付を用意する（Ready431Async と同じ流れ）：受付 → 医師の記録の下書き → 処方の確定 → 検査の指示（<paramref name="labs"/>）と依頼（<paramref name="request"/>）→ 記録の確定
    /// → zero なら来院を送って受理、receipt_system ならレセコンの受付を結び付ける。
    /// 検査の指示・依頼は「診察終了」の後には作れない（指示メモ 6.2 の3）ので、記録の確定の前に作る。
    /// <paramref name="patient"/> を渡すと、その患者で受付を作る（同じ患者の2つ目の受付は同じ日の理由をつける）。
    /// <paramref name="finalizeRecord"/> が false なら、医師の記録を書かない（栄養指導だけの受付。LN-14）。
    /// <paramref name="beforeRecordFinalized"/> は、記録の確定の直前に呼ぶ（引数は準備・患者の ID・受付の ID）。病名のように、記録の確定の後には付けられないものを足すため。
    /// </summary>
    protected async Task<Ready543> Ready543Async(string owner = ZeroOwner, Func<Masters, JsonObject[][]>? prescriptions = null, LabSpec[]? labs = null,
        bool request = false, Setup? setup = null, int person = 1, Person429? patient = null, string? number = null, bool link = true, bool finalizeRecord = true,
        string? sameDayReason = null, bool acceptRequest = true, Func<Setup, string, string, Task>? beforeRecordFinalized = null)
    {
        var s = setup ?? await SetUpReceptionAsync();
        if (!_drugMasters.TryGetValue(s.Tenant.Id, out var m)) _drugMasters[s.Tenant.Id] = m = await SeedMastersAsync(s.Tenant);
        if (setup is null && owner == ReceiptSystemOwner) await SetOwnerAsync(s, ReceiptSystemOwner);
        if (patient is null)
        {
            number ??= NewNumber();
            patient = await PatientAsync(s, person, number);
        }
        else
        {
            number ??= (string?)await ScalarAdminAsync("SELECT external_patient_number FROM billing_link.patient_link_current WHERE patient_id = @p", ("p", Guid.Parse(patient.PatientId)))
                ?? throw new Xunit.Sdk.XunitException("渡した患者にレセコンの患者番号の対応がない");
        }

        var today = await DbTodayAsync();
        var e = await CreateOkAsync(s.Clerk, CreateBody(patient.PatientId, s, sameDayReason: sameDayReason));
        string? recordId = null;
        var revision = 0;
        if (finalizeRecord)
        {
            (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, patient.PatientId);
            revision = await SaveOkAsync(s.Physician, recordId, patient.PatientId, e, revision, "咳が続く", "胸部に雑音なし", "架空の評価", "架空の計画");
        }

        var rxs = new List<Rx430>();
        foreach (var lines in (prescriptions ?? (mm => [[OnceLine(mm)]]))(m))
            rxs.Add(await FinalizedRxAsync(s, e, patient.PatientId, lines));

        var made = new List<Lab543>();
        var specs = labs ?? [];
        if (specs.Any(x => x.OldRelease))
        {
            Assert.False(_labReleases.ContainsKey((s.Tenant.Id, LabVersion2)), "試験の作り方の誤り：古い版の指示は、新しい版を読み込む前に作る");
            var old = await LoadLabMasterAsync(s.Tenant, LabVersion1);
            foreach (var spec in specs.Where(x => x.OldRelease)) made.Add(await CreateLabOrderAsync(s, e, patient.PatientId, spec, old));
        }

        var current = await LoadLabMasterAsync(s.Tenant, LabVersion2);
        foreach (var spec in specs.Where(x => !x.OldRelease)) made.Add(await CreateLabOrderAsync(s, e, patient.PatientId, spec, current));

        string? requestId = null, requestVersionId = null;
        if (request) (requestId, requestVersionId) = await AcceptedRequestAsync(s, e, patient.PatientId, acceptRequest);

        if (beforeRecordFinalized is not null) await beforeRecordFinalized(s, patient.PatientId, e);
        var versionId = "";
        if (finalizeRecord)
        {
            var finalized = await FinalizeAsync(s.Physician, recordId!, patient.PatientId, e, revision);
            var text = await finalized.Content.ReadAsStringAsync(Ct);
            Assert.True(finalized.StatusCode == HttpStatusCode.OK, $"記録の確定が {(int)finalized.StatusCode}: {text}");
            versionId = (string)JsonNode.Parse(text)!["versionId"]!;
        }

        string? visitSubmission = null;
        if (link && owner == ZeroOwner)
        {
            var state = await StateAsync(await SubmitAsync(s.Clerk, e, patient.PatientId), HttpStatusCode.OK);
            Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"来院の送信が受理にならない：{state.ToJsonString()}");
            visitSubmission = SubmissionIdOf(state);
        }
        else if (link)
        {
            var visitRef = ReceiptSide(s.Tenant.Id, number, today, patient.NameKana, patient.BirthDate, "01",
                time: sameDayReason is null ? null : new TimeOnly(14, 0)); // 同じ日の2つ目の受付は別のレセコンの受付にする
            await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e, patient.PatientId, today, visitRef), HttpStatusCode.OK);
        }

        var ready = new Ready(s, m, patient.PatientId, patient.ZeroNumber, number, today, e, rxs, owner, visitSubmission);
        return new Ready543(new Ready431(ready, recordId ?? "", versionId, null), made, requestId, requestVersionId);
    }

    /// <summary>
    /// 患者 <paramref name="of"/> と同じ読み・同じ生年月日の別の患者（別人として登録する。患者番号・電話番号は違う）を登録し、レセコンの患者番号を対応づける。
    /// 名前も同じにする（取り違えやすい組。LN-15）。
    /// </summary>
    protected static async Task<Person429> TwinPatientAsync(Setup s, int person, Person429 of, string number)
    {
        var body = Distinct(person);
        body["phone"] = "000-0000-9" + person.ToString("D3", CultureInfo.InvariantCulture);
        body["duplicateDecision"] = new JsonObject
        {
            ["kind"] = "register_as_distinct",
            ["candidatePatientIds"] = new JsonArray(JsonValue.Create(of.PatientId)),
        };
        body["requestId"] = Guid.NewGuid().ToString();
        var response = await s.Clerk.PostAsync("/api/patients", body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"同じ読み・同じ生年月日の別人の登録が {(int)response.StatusCode}: {text}");
        var json = JsonNode.Parse(text)!;
        var id = (string)json["patientId"]!;
        var zeroNumber = (string)json["patientNumber"]!;
        await LinkReceiptOkAsync(s.Clerk, id, number, zeroNumber);
        return new Person429(id, zeroNumber, of.NameKana, of.BirthDate);
    }

    /// <summary>
    /// 患者 <paramref name="patient"/> の、<paramref name="daysAgo"/> 日前の受付（取消でない）を作り、そこで検査の指示 <paramref name="spec"/> を確定する（LN-02 の「前の受付の指示」）。
    /// 受付は今日作ってから診療日をずらす（指示を作る前にずらす。指示は作成のときの診療日を写す。Issue532LabTestBase と同じ作り方）。
    /// </summary>
    protected async Task<(string EncounterId, Lab543 Lab)> EarlierEncounterWithLabAsync(Setup s, string patientId, int daysAgo, LabSpec spec)
    {
        var e = await CreateOkAsync(s.Clerk, CreateBody(patientId, s, sameDayReason: "架空の理由：前の受診の受付を作る"));
        Assert.Equal(1, await ExecAdminAsync("UPDATE reception.encounter SET service_date = service_date - @d WHERE id = @e", ("d", daysAgo), ("e", Guid.Parse(e))));
        var lab = await CreateLabOrderAsync(s, e, patientId, spec, await LoadLabMasterAsync(s.Tenant));
        return (e, lab);
    }

    // ---------- 口 ----------

    protected static async Task<JsonNode> PreviewOkAsync(Browser browser, string encounterId) =>
        (await AssertStatusAsync(await PreviewAsync(browser, encounterId), HttpStatusCode.OK))!;

    /// <summary>下見の止まる理由の符号（推測 (2)）。</summary>
    protected static string[] BlockersOf(JsonNode preview) =>
        preview["blockers"]?.AsArray().Select(x => (string?)(x is JsonObject o ? o["code"] : x) ?? "").ToArray() ?? [];

    /// <summary>本文の中の数の値（入れ子をたどる）。件数の項目名が決まっていないので、値で見る（推測 (3)）。</summary>
    protected static IReadOnlyList<long> NumbersIn(JsonNode? node)
    {
        var output = new List<long>();
        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o: foreach (var kv in o) Walk(kv.Value); break;
                case JsonArray a: foreach (var x in a) Walk(x); break;
                case JsonValue v when v.TryGetValue<long>(out var l): output.Add(l); break;
                case JsonValue v when v.TryGetValue<int>(out var i): output.Add(i); break;
            }
        }

        Walk(node);
        return output;
    }

    // ---------- 台帳（管理用の接続） ----------

    protected sealed record LabItemRow(int ItemNo, Guid LabOrderId, Guid VersionId, int OrderItemNo, string SendTrigger, string TestCode, string ClaimCode, string TestName, string Destination);

    protected sealed record NutritionItemRow(int ItemNo, Guid RecordId, Guid VersionId, int VersionNumber, DateTimeOffset GuidedAt, int Minutes, string Form, Guid? RequestId, Guid RecordedBy);

    /// <summary>送信の検査の明細の行（明細の番号の順）。</summary>
    protected async Task<IReadOnlyList<LabItemRow>> LabItemsAsync(string submissionId)
    {
        var rows = await RowsAdminAsync("""
            SELECT item_no, lab_order_id, lab_order_version_id, order_item_no, send_trigger, test_code, test_claim_code, test_name, destination
            FROM billing_link.submission_lab_item WHERE submission_id = @s ORDER BY item_no
            """, ("s", Guid.Parse(submissionId)));
        return rows.Select(r => new LabItemRow(Convert.ToInt32(r["item_no"], CultureInfo.InvariantCulture), (Guid)r["lab_order_id"]!, (Guid)r["lab_order_version_id"]!,
            Convert.ToInt32(r["order_item_no"], CultureInfo.InvariantCulture), (string)r["send_trigger"]!, (string)r["test_code"]!, (string)r["test_claim_code"]!,
            (string)r["test_name"]!, (string)r["destination"]!)).ToList();
    }

    /// <summary>
    /// 送信の検査の明細が、<paramref name="expected"/> の指示（確定の順に並べたもの）の行を、指示の確定の順・行番号の順に、版の ID・行番号・符号・名前・
    /// 行が指す版の請求用コード・外注か院内か・送るきっかけ same_day_order のまま写したものであることを確かめる（明細の番号は1から続く）。
    /// </summary>
    protected async Task AssertLabItemsAsync(string submissionId, params Lab543[] expected)
    {
        var rows = await LabItemsAsync(submissionId);
        var wanted = new List<LabItemRow>();
        foreach (var lab in expected)
        {
            for (var i = 0; i < lab.Spec.Codes.Length; i++)
            {
                var code = lab.Spec.Codes[i];
                var claim = await ClaimCodeOfAsync(lab.Release, code);
                Assert.True(claim is not null && claim.Length == 9 && claim.All(char.IsAsciiDigit), $"試験の前提：版 {lab.Release} の {code} に9桁の請求用コードがある（推測 (1)）。実際 {claim ?? "NULL"}");
                wanted.Add(new LabItemRow(wanted.Count + 1, Guid.Parse(lab.LabOrderId), Guid.Parse(lab.VersionId!), i + 1, "same_day_order", code, claim!, LabNames[code], lab.Spec.Destination));
            }
        }

        Assert.True(wanted.SequenceEqual(rows),
            $"検査の明細が違う。\n期待：{string.Join("\n", wanted)}\n実際：{string.Join("\n", rows)}");
    }

    /// <summary>送信の栄養指導の明細の行（明細の番号の順）。</summary>
    protected async Task<IReadOnlyList<NutritionItemRow>> NutritionItemsAsync(string submissionId)
    {
        var rows = await RowsAdminAsync("""
            SELECT item_no, record_id, record_version_id, record_version_number, guided_at, guidance_minutes, guidance_form, nutrition_request_id, recorded_by
            FROM billing_link.submission_nutrition_item WHERE submission_id = @s ORDER BY item_no
            """, ("s", Guid.Parse(submissionId)));
        return rows.Select(r => new NutritionItemRow(Convert.ToInt32(r["item_no"], CultureInfo.InvariantCulture), (Guid)r["record_id"]!, (Guid)r["record_version_id"]!,
            Convert.ToInt32(r["record_version_number"], CultureInfo.InvariantCulture), AsOffset(r["guided_at"]), Convert.ToInt32(r["guidance_minutes"], CultureInfo.InvariantCulture),
            (string)r["guidance_form"]!, r["nutrition_request_id"] as Guid?, (Guid)r["recorded_by"]!)).ToList();
    }

    /// <summary>送信の行の件数の4列（NULL は null）。</summary>
    protected async Task<(int? Drug, int? Disease, int? Lab, int? Nutrition)> ItemCountsOfAsync(string submissionId)
    {
        var row = (await RowsAdminAsync("SELECT drug_item_count, disease_item_count, lab_item_count, nutrition_item_count FROM billing_link.submission WHERE id = @s",
            ("s", Guid.Parse(submissionId)))).Single();
        static int? I(object? v) => v is null ? null : Convert.ToInt32(v, CultureInfo.InvariantCulture);
        return (I(row["drug_item_count"]), I(row["disease_item_count"]), I(row["lab_item_count"]), I(row["nutrition_item_count"]));
    }

    protected Task<long> LabItemCountAsync(TestTenant tenant) =>
        AdminCountAsync("SELECT count(*) FROM billing_link.submission_lab_item WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> NutritionItemCountAsync(TestTenant tenant) =>
        AdminCountAsync("SELECT count(*) FROM billing_link.submission_nutrition_item WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>何も書かれていないことの確かめ：BL-5 の数（送信・試行・結果・明細・印・結び付け・削除・取消・「直した」・受付の状態）に、検査・栄養指導の明細の数と監査の数を足したもの。</summary>
    protected async Task<string> Written543Async(TestTenant tenant) =>
        await Written431Async(tenant) + "|" + await LabItemCountAsync(tenant) + "|" + await NutritionItemCountAsync(tenant)
        + "|" + await AdminCountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action LIKE 'billing_link.%'", ("t", tenant.Id));

    /// <summary>
    /// 受付の「当日」の指示の、今の確定版（取消していないもの）の版の ID の集まり（12.5 の CurrentSameDayVersions を DB から引いたもの。試験の期待値）。
    /// 今は訂正（版2）がないので、指示ごとの最大の版。
    /// </summary>
    protected async Task<Guid[]> CurrentSameDayVersionsAsync(string encounterId) =>
        (await RowsAdminAsync("""
            SELECT v.id FROM orders.lab_order o
            JOIN orders.lab_order_version v ON v.tenant_id = o.tenant_id AND v.lab_order_id = o.id
            JOIN orders.lab_order_content c ON c.tenant_id = v.tenant_id AND c.id = v.content_id
            WHERE o.encounter_id = @e AND c.timing = 'same_day'
              AND v.version_number = (SELECT max(v2.version_number) FROM orders.lab_order_version v2 WHERE v2.tenant_id = o.tenant_id AND v2.lab_order_id = o.id)
              AND NOT EXISTS (SELECT 1 FROM orders.lab_order_cancellation x WHERE x.tenant_id = o.tenant_id AND x.lab_order_id = o.id)
            """, ("e", Guid.Parse(encounterId)))).Select(r => (Guid)r["id"]!).Order().ToArray();

    /// <summary>受付の、生きている確定した栄養指導の記録の今の版の ID の集まり（12.5 の CurrentVersions を DB から引いたもの）。</summary>
    protected async Task<Guid[]> CurrentNutritionVersionsAsync(string encounterId) =>
        (await RowsAdminAsync("""
            SELECT v.id FROM records.clinical_record r
            JOIN records.record_version v ON v.tenant_id = r.tenant_id AND v.record_id = r.id
            WHERE r.encounter_id = @e AND r.record_type = 'nutrition_guidance'
              AND v.version_number = (SELECT max(v2.version_number) FROM records.record_version v2 WHERE v2.tenant_id = r.tenant_id AND v2.record_id = r.id)
              AND NOT EXISTS (SELECT 1 FROM records.record_voiding x WHERE x.tenant_id = r.tenant_id AND x.record_id = r.id)
            """, ("e", Guid.Parse(encounterId)))).Select(r => (Guid)r["id"]!).Order().ToArray();

    /// <summary>
    /// 送った中途データの行を「この節より前に送った中途データ」の形にする（試験の準備。管理用の接続）：検査・栄養指導の明細の行を消し、件数の2列を NULL にする。
    /// #543 の前に送った中途データには検査・栄養指導の明細がなく、件数の列もなかった（12.4・12.7 の2）。
    /// </summary>
    protected async Task MakeLegacyAsync(string submissionId)
    {
        var id = Guid.Parse(submissionId);
        await ExecAdminAsync("DELETE FROM billing_link.submission_lab_item WHERE submission_id = @s", ("s", id));
        await ExecAdminAsync("DELETE FROM billing_link.submission_nutrition_item WHERE submission_id = @s", ("s", id));
        Assert.Equal(1, await ExecAdminAsync("UPDATE billing_link.submission SET lab_item_count = NULL, nutrition_item_count = NULL WHERE id = @s", ("s", id)));
    }

    /// <summary>受付の最後の「レセコンで直した」の記録の写し（検査・栄養指導）。NULL は null。</summary>
    protected async Task<(Guid[]? Labs, Guid[]? Nutrition)> LastResolutionCopiesAsync(string encounterId)
    {
        var row = (await RowsAdminAsync("""
            SELECT lab_order_versions, nutrition_record_versions FROM billing_link.manual_resolution
            WHERE encounter_id = @e AND kind = 'fixed_at_receipt' ORDER BY seq DESC LIMIT 1
            """, ("e", Guid.Parse(encounterId)))).Single();
        return (((Guid[]?)row["lab_order_versions"])?.Order().ToArray(), ((Guid[]?)row["nutrition_record_versions"])?.Order().ToArray());
    }

    /// <summary>処方を取消す（REQ-405。医師）。</summary>
    protected static async Task CancelRxAsync(Ready543 r, Rx430 rx)
    {
        var response = await r.S.Physician.PostAsync($"/api/prescriptions/{rx.PrescriptionId}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["versionId"] = rx.VersionId,
            ["cause"] = "mixup", ["reason"] = "架空の理由：別の患者の受付に確定した",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"処方の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>その受付の、最大の世代の中途データの送信の ID（なければ null）。</summary>
    protected async Task<string?> LatestMdAsync(string encounterId)
    {
        var generations = await MdGenerationsAsync(encounterId);
        return generations.Count == 0 ? null : generations[^1];
    }

    // ---------- 模擬の相手（推測 (5)） ----------

    /// <summary>模擬の相手が受け付けた中途データの件そのもの（反射）。</summary>
    protected IReadOnlyList<object> ReceivedRaw(Guid tenant)
    {
        var mock = MockObject();
        var method = mock.GetType().GetMethod("ReceivedMedicalData", [typeof(TenantId)]) ?? throw new Xunit.Sdk.XunitException("MockReceiptSystem に ReceivedMedicalData(TenantId) がない");
        return ((System.Collections.IEnumerable)method.Invoke(mock, [new TenantId(tenant)])!).Cast<object>().ToList();
    }

    /// <summary>件の中の、名前が <paramref name="name"/> の一覧の項目（Labs・Nutrition）の各要素の葉の値。件の型に項目がなければ落ちる。</summary>
    protected static IReadOnlyList<IReadOnlyList<string>> ReceivedItemsOf(object received, string name)
    {
        var holder = received.GetType().GetProperty(name) is not null ? received
            : received.GetType().GetProperties().Select(p => p.GetValue(received)).FirstOrDefault(v => v?.GetType().GetProperty(name) is not null)
              ?? throw new Xunit.Sdk.XunitException($"模擬の相手の件 {received.GetType().Name} に {name} がない（設計メモ 12.9。推測 (5)）");
        var list = (System.Collections.IEnumerable?)holder.GetType().GetProperty(name)!.GetValue(holder) ?? Array.Empty<object>();
        return list.Cast<object>().Select(MdMock.Leaves).ToList();
    }

    // ---------- DueFromEarlier の差し替え（LN-15。推測 (7)） ----------

    /// <summary>差し替えを効かせるか（試験の途中で切り替える）。効かせると、DueFromEarlier の各行の患者を <see cref="SwapPatientTo"/> にする。</summary>
    protected bool SwapDueFromEarlier
    {
        get => Volatile.Read(ref _swapDueFromEarlier);
        set => Volatile.Write(ref _swapDueFromEarlier, value);
    }

    private bool _swapDueFromEarlier;

    /// <summary>差し替えた行に入れる患者（別の患者の ID）。</summary>
    protected Guid SwapPatientTo { get; set; }

    /// <summary>LN-15 の差し替えを使う試験のクラスだけが true にする（ほかのクラスは本物の口のまま）。</summary>
    protected virtual bool WrapDueFromEarlier => false;

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        if (!WrapDueFromEarlier) return;
        builder.ConfigureServices(services =>
        {
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Zero.Modules.Orders.IEncounterLabOrdersForBilling")).FirstOrDefault(t => t is not null);
            if (type is null) return; // 口がない版（実装の前）では差し替えない。試験は該当の項目で落ちる
            foreach (var original in services.Where(d => d.ServiceType == type).ToList())
            {
                services.Remove(original);
                services.Add(new ServiceDescriptor(type, sp =>
                {
                    var inner = original.ImplementationInstance ?? original.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!);
                    var proxy = typeof(DispatchProxy).GetMethod(nameof(DispatchProxy.Create), 2, Type.EmptyTypes)!.MakeGenericMethod(type, typeof(DueFromEarlierPort)).Invoke(null, null)!;
                    ((DueFromEarlierPort)proxy).Inner = inner;
                    ((DueFromEarlierPort)proxy).Owner = this;
                    return proxy;
                }, original.Lifetime));
            }
        });
    }

    /// <summary>IEncounterLabOrdersForBilling の包み：ListAsync の結果の DueFromEarlier の各行の PatientId を、試験の指定した患者にする。</summary>
    public class DueFromEarlierPort : Issue429Base.InnerHolder
    {
        public Issue543Base? Owner { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = Forward(targetMethod!, args);
            if (targetMethod!.Name != "ListAsync" || Owner is null || !Owner.SwapDueFromEarlier || result is not Task task) return result;
            var t = targetMethod.ReturnType.GetGenericArguments()[0];
            return typeof(DueFromEarlierPort).GetMethod(nameof(SwapAsync), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(t).Invoke(null, [task, Owner.SwapPatientTo]);
        }

        private static async Task<T> SwapAsync<T>(Task task, Guid patient)
        {
            var value = await (Task<T>)task;
            var due = typeof(T).GetProperty("DueFromEarlier") ?? throw new Xunit.Sdk.XunitException($"{typeof(T).Name} に DueFromEarlier がない（設計メモ 12.5。推測 (7)）");
            var rows = ((System.Collections.IEnumerable)due.GetValue(value)!).Cast<object>().ToList();
            if (rows.Count == 0) return value;
            var elementType = rows[0].GetType();
            var listType = typeof(List<>).MakeGenericType(due.PropertyType.IsGenericType ? due.PropertyType.GetGenericArguments()[0] : elementType);
            var swapped = (System.Collections.IList)Activator.CreateInstance(listType)!;
            foreach (var row in rows)
            {
                var clone = row.GetType().GetMethod("<Clone>$")!.Invoke(row, null)!;
                var property = clone.GetType().GetProperty("PatientId")!;
                property.SetValue(clone, PatientId.From(patient));
                swapped.Add(clone);
            }

            var copy = typeof(T).GetMethod("<Clone>$")!.Invoke(value, null)!;
            due.SetValue(copy, swapped);
            return (T)copy;
        }
    }
}
