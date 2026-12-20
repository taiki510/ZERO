using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Identifiers;
using Zero.Modules.Orders;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 書き出し・取り込みの試験で処方を作る部品（#447、docs/specs/tenant-export.md 15.9。実装より先に qa が書いた）。
/// マスタは、取り込み先の ZERO が持つ「マスタの目録」と同じ埋め込みのファイル（Orders のアセンブリの Masters/*.json）を <see cref="OrdersModule.LoadMasterAsync"/>
/// （所有者の接続）で読み込む。試験だけの出典（「ZERO試験マスタ」）で入れたマスタは目録にないので、書き出すと正しい実装でも (M) で止まる（15.9 の「元のマスタの用意」）。
/// 処方は通常の API（prescriptions.md 7.2）で作る（7.3節の決まり）。
/// 設計メモが決めていなくて推測した点：(1) 埋め込みの資源の名前は今の2つと同じ形（Zero.Modules.Orders.Masters.zero-fictional-master-&lt;版&gt;.json）。
/// </summary>
public abstract partial class TenantExportTestBase
{
    /// <summary>今の埋め込みの医薬品・用法のマスタの出典（2026.12.1〜.3 で同じ）。</summary>
    protected internal const string CatalogSource = "ZERO架空マスタ";

    protected internal const string CatalogDrugVersion2 = "2026.12.2";

    /// <summary>#447 の実装で埋め込みに足す架空の版（15.3 の「試験の場面のための架空の版」）。</summary>
    protected internal const string CatalogDrugVersion3 = "2026.12.3";

    /// <summary>架空薬A錠 250（錠・小数1桁、mg・成分量・小数0桁、含量 250mg/錠）。</summary>
    protected internal const string CatalogDrugA = "ZX0001";

    /// <summary>架空インスリン注U（単位・小数0桁）。</summary>
    protected internal const string CatalogInsulin = "ZX0101";

    /// <summary>
    /// 架空経口血糖降下薬X錠 50（錠・小数1桁。2026.12.2 と 2026.12.3 で同じ）。時点ごとの量の行に使う内服の薬。
    /// #911 から注射・外用の行は投与総量がないと確定できず、2026.12.2・2026.12.3 には投与総量の単位がないので、これらの版で確定する時点ごとの量の行は内服の錠にする。
    /// </summary>
    protected internal const string CatalogTimedTablet = "ZX0002";

    /// <summary>投与総量の単位を持つ埋め込みの版（#911。注射・外用の行を確定する場面はこの版を読み込む）。</summary>
    protected internal const string CatalogTotalVersion = "2026.12.4";

    protected internal const string CatalogTid = "ZU0103";
    protected internal const string CatalogQd = "ZU0101";
    protected internal const string CatalogBedtime = "ZU0104";
    protected internal const string CatalogPrn = "ZU0900";

    /// <summary>読み込んだ版（医薬品・用法）の ID。</summary>
    protected internal sealed record CatalogRelease(string Version, Guid DrugRelease, Guid UsageRelease);

    /// <summary>埋め込みの目録のファイル（JSON の文字列）。ない版（#447 の実装の前の 2026.12.3 など）は、その旨で落とす。</summary>
    protected internal static string CatalogMasterJson(string version)
    {
        var name = $"Zero.Modules.Orders.Masters.zero-fictional-master-{version}.json";
        using var stream = typeof(OrdersModule).Assembly.GetManifestResourceStream(name)
            ?? throw new Xunit.Sdk.XunitException($"埋め込みのマスタ {version} がない（2026.12.3 は #447 の実装で足す。tenant-export.md 15.3）");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// 医療機関に、埋め込みの目録の医薬品・用法のマスタの版を読み込む（所有者の接続。読み込んだ版が今の版になる＝今の LoadMasterAsync の動き）。
    /// 同じ版をもう一度読み込んでも行は増えない（今の版はその版に切り替わる）。
    /// </summary>
    protected internal async Task<CatalogRelease> LoadCatalogMasterAsync(TestTenant tenant, string version, TestDatabase? db = null)
    {
        db ??= Root.Database;
        await OrdersModule.LoadMasterAsync(db.OwnerConnectionString, new TenantId(tenant.Id), CatalogMasterJson(version), Ct);
        return await CatalogReleaseOfAsync(db, tenant.Id, version);
    }

    protected internal static async Task<CatalogRelease> CatalogReleaseOfAsync(TestDatabase db, Guid tenantId, string version)
    {
        async Task<Guid> Of(string kind) => Guid.Parse((await TextsAsync(db,
            "SELECT id::text FROM orders.master_release WHERE tenant_id = @t AND kind = @k AND source = @s AND version = @v",
            ("t", tenantId), ("k", kind), ("s", CatalogSource), ("v", version))).Single());
        return new CatalogRelease(version, await Of("drug"), await Of("usage"));
    }

    /// <summary>今の版を切り替える（所有者の接続で orders.master_current を書き換える。REQ402_9 の試験と同じ形。15.9 の「元のマスタの用意」）。</summary>
    protected internal static async Task SetCurrentReleaseAsync(TestDatabase db, Guid tenantId, CatalogRelease release)
    {
        await using var connection = new NpgsqlConnection(db.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task Exec(string sql, params (string Name, object Value)[] parameters)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await Exec("SELECT set_config('zero.tenant_id', @t, true)", ("t", tenantId.ToString()));
        await Exec("UPDATE orders.master_current SET release_id = @r WHERE tenant_id = @t AND kind = 'drug'", ("r", release.DrugRelease), ("t", tenantId));
        await Exec("UPDATE orders.master_current SET release_id = @r WHERE tenant_id = @t AND kind = 'usage'", ("r", release.UsageRelease), ("t", tenantId));
        await tx.CommitAsync(Ct);
    }

    // ---- 処方の本文（prescriptions.md 7.2） ----

    protected internal static JsonObject CatalogUniform(string amount, string unit = "tablet", string per = "once", string substance = "product") => new()
    {
        ["mode"] = "uniform", ["amount"] = amount, ["unit"] = unit, ["per"] = per, ["substance"] = substance,
    };

    protected internal static JsonObject CatalogPerTiming(params (string Timing, string Amount)[] doses) => CatalogPerTimingIn("unit", doses);

    /// <summary>時点ごとの量（単位を選ぶ。内服の錠なら "tablet"）。</summary>
    protected internal static JsonObject CatalogPerTimingIn(string unit, params (string Timing, string Amount)[] doses) => new()
    {
        ["mode"] = "per_timing",
        ["unit"] = unit,
        ["substance"] = "product",
        ["doses"] = new JsonArray([.. doses.Select(d => (JsonNode?)new JsonObject { ["timing"] = d.Timing, ["amount"] = d.Amount })]),
    };

    /// <summary>行の1件。dose が null なら量のない行、usageCode が null なら用法のない行、days が null なら日数のない行（下書き）。</summary>
    protected internal static JsonObject CatalogLine(CatalogRelease m, int lineNo, string drugCode, JsonObject? dose, string? usageCode = CatalogTid, string? days = "14",
        string durationKind = "days", string note = "")
    {
        var line = new JsonObject { ["lineNo"] = lineNo, ["drugReleaseId"] = m.DrugRelease.ToString(), ["drugCode"] = drugCode, ["note"] = note };
        if (dose is not null) line["dose"] = dose;
        if (usageCode is not null)
        {
            line["usageReleaseId"] = m.UsageRelease.ToString();
            line["usageCode"] = usageCode;
        }

        if (days is not null) line["duration"] = new JsonObject { ["kind"] = durationKind, ["value"] = days };
        return line;
    }

    // ---- 病名（#554、tenant-export.md 16節。通常の API） ----

    /// <summary>基本の場面の病名に使う、埋め込みの病名のマスタの版（#466）。</summary>
    protected internal const string CatalogDiseaseVersion = "2026.12.1";

    /// <summary>
    /// 基本の場面（7.3節）の病名：埋め込みの病名のマスタ 2026.12.1 を読み込み、受付に病名（高尿酸血症・急性の修飾語つき）を付け、同じ受付で疑いを付ける（updated）。
    /// 病名の4つの表のどれにも行がある場面にする（行の比較・網羅の試験が病名の表を見逃さないように）。病名は Issue554 の試験の病名（ZD0001〜ZD0004）と重ならないものにする
    /// （同じ患者に同じ病名を重ねて付けると 409。Issue554 の乱数の試験が同じ患者に病名を付ける）。受付が記録の確定の前（受付済み・診察中）のときに呼ぶ。
    /// </summary>
    protected internal static async Task SeedBaseDiseaseAsync(TestTenant tenant, Browser physician, string encounterId, string patientId, TestDatabase db)
    {
        var name = $"Zero.Modules.Orders.Masters.zero-fictional-disease-master-{CatalogDiseaseVersion}.json";
        await using (var stream = typeof(OrdersModule).Assembly.GetManifestResourceStream(name)
                     ?? throw new Xunit.Sdk.XunitException($"埋め込みの病名のマスタ {CatalogDiseaseVersion} がない"))
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            await OrdersModule.LoadMasterAsync(db.OwnerConnectionString, new TenantId(tenant.Id), await reader.ReadToEndAsync(Ct), Ct);
        }

        var release = (await TextsAsync(db, "SELECT id::text FROM orders.master_release WHERE tenant_id = @t AND kind = 'disease' AND version = @v",
            ("t", tenant.Id), ("v", CatalogDiseaseVersion))).Single();
        JsonObject Body(bool suspected) => new()
        {
            ["name"] = new JsonObject { ["coded"] = true, ["releaseId"] = release, ["code"] = "ZD0005" },
            ["modifiers"] = new JsonArray(new JsonObject { ["releaseId"] = release, ["code"] = "ZM0001" }),
            ["startedOn"] = "2025-05-01",
            ["suspected"] = suspected,
            ["primary"] = false,
            ["outcome"] = new JsonObject { ["kind"] = "none" },
        };
        var added = await RxOkAsync(await physician.PostAsync($"{Enc}/{encounterId}/diseases", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["disease"] = Body(suspected: false),
        }), HttpStatusCode.Created);
        await RxOkAsync(await physician.PostAsync($"/api/diseases/{(string)added["diseaseId"]!}/versions", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedVersionId"] = (string)added["versionId"]!,
            ["changeKind"] = "updated", ["disease"] = Body(suspected: true),
        }), HttpStatusCode.Created);
    }

    /// <summary>
    /// 基本の場面（7.3節）の病名の取消（#470、diseases.md 15.9）：受付に病名（糖尿病性腎症。版1だけ）を付け、同じ受付から区分 other で取消す。
    /// 病名の取消の表に行がある場面にする（行の比較・網羅の試験が取消の表を見逃さないように）。<see cref="SeedBaseDiseaseAsync"/> で病名のマスタを読み込んだ後に呼ぶ。
    /// 病名は Issue554・Issue470 の試験の病名（ZD0001〜ZD0004）と基本の場面の病名（ZD0005）と重ならないものにする。
    /// Issue470 の取消の場面（p1・p2）と分けるため、別の患者（p4）の、取り消さない受付に付ける。
    /// </summary>
    protected internal static async Task SeedBaseDiseaseCancellationAsync(TestTenant tenant, Browser physician, string encounterId, string patientId, TestDatabase db)
    {
        var release = (await TextsAsync(db, "SELECT id::text FROM orders.master_release WHERE tenant_id = @t AND kind = 'disease' AND version = @v",
            ("t", tenant.Id), ("v", CatalogDiseaseVersion))).Single();
        var added = await RxOkAsync(await physician.PostAsync($"{Enc}/{encounterId}/diseases", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId,
            ["disease"] = new JsonObject
            {
                ["name"] = new JsonObject { ["coded"] = true, ["releaseId"] = release, ["code"] = "ZD0006" },
                ["modifiers"] = new JsonArray(),
                ["startedOn"] = "2025-06-01",
                ["suspected"] = false,
                ["primary"] = false,
                ["outcome"] = new JsonObject { ["kind"] = "none" },
            },
        }), HttpStatusCode.Created);
        await RxOkAsync(await physician.PostAsync($"/api/diseases/{(string)added["diseaseId"]!}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["versionId"] = (string)added["versionId"]!,
            ["cause"] = "other", ["reason"] = "架空の取消理由：二重に付けた（基本の場面）",
        }), HttpStatusCode.OK);
    }

    // ---- 処方の操作（通常の API） ----

    private static async Task<JsonNode> RxOkAsync(HttpResponseMessage response, params HttpStatusCode[] expected)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(expected.Contains(response.StatusCode), $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri}：{(int)response.StatusCode} {text}");
        return JsonNode.Parse(text)!;
    }

    /// <summary>処方を作る（写すなら copyFromVersionId）。(処方の ID, revision) を返す。</summary>
    protected internal static async Task<(string PrescriptionId, int Revision)> CreatePrescriptionAsync(Browser physician, string encounterId, string patientId,
        string? copyFromVersionId = null, string? dispensing = null)
    {
        var body = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId };
        if (copyFromVersionId is not null) body["copyFromVersionId"] = copyFromVersionId;
        if (dispensing is not null) body["dispensing"] = dispensing;
        var json = await RxOkAsync(await physician.PostAsync($"/api/encounters/{encounterId}/prescriptions", body), HttpStatusCode.Created);
        return ((string)json["prescriptionId"]!, (int)json["revision"]!);
    }

    /// <summary>下書きを保存し、新しい revision を返す。</summary>
    protected internal static async Task<int> SavePrescriptionAsync(Browser physician, string prescriptionId, string encounterId, string patientId, int revision,
        string dispensing, params JsonObject[] lines)
    {
        var json = await RxOkAsync(await physician.SendAsync(HttpMethod.Put, $"/api/prescriptions/{prescriptionId}/draft", new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedRevision"] = revision,
            ["dispensing"] = dispensing,
            ["lines"] = new JsonArray([.. lines.Select(l => (JsonNode?)l.DeepClone())]),
        }), HttpStatusCode.OK);
        return (int)json["revision"]!;
    }

    protected internal static Task<HttpResponseMessage> FinalizePrescriptionRawAsync(Browser physician, string prescriptionId, string encounterId, string patientId, int revision,
        params int[] acknowledgedNoteLines) =>
        physician.PostAsync($"/api/prescriptions/{prescriptionId}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedRevision"] = revision,
            ["acknowledgedNoteLines"] = new JsonArray([.. acknowledgedNoteLines.Select(n => (JsonNode?)JsonValue.Create(n))]),
        });

    /// <summary>確定して版の ID を返す。</summary>
    protected internal static async Task<string> FinalizePrescriptionAsync(Browser physician, string prescriptionId, string encounterId, string patientId, int revision,
        params int[] acknowledgedNoteLines) =>
        (string)(await RxOkAsync(await FinalizePrescriptionRawAsync(physician, prescriptionId, encounterId, patientId, revision, acknowledgedNoteLines), HttpStatusCode.OK))["versionId"]!;

    protected internal static async Task DiscardPrescriptionAsync(Browser physician, string prescriptionId, string encounterId, string patientId, int revision) =>
        await RxOkAsync(await physician.PostAsync($"/api/prescriptions/{prescriptionId}/discard", new JsonObject
        {
            ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = revision, ["versionNumber"] = 1, ["attemptNumber"] = 1,
        }), HttpStatusCode.OK, HttpStatusCode.NoContent);

    /// <summary>
    /// 処方の訂正と取消（#540、prescriptions.md 15.10）。1つ目の処方は、訂正の下書き（試み1）を破棄してから、試み2を理由つきで確定して版2にする。
    /// 2つ目の処方は取消す。書き出しで、取消・訂正の項目と試みの番号が往復することを確かめるため。
    /// </summary>
    protected internal static async Task SeedPrescriptionCorrectionsAsync(Browser physician, string encounterId, string patientId, params JsonObject[] lines)
    {
        var (corrected, v1) = await FinalizedPrescriptionAsync(physician, encounterId, patientId, [], lines);
        async Task<int> StartAsync() => (int)(await RxOkAsync(await physician.PostAsync($"/api/prescriptions/{corrected}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["baseVersionId"] = v1,
        }), HttpStatusCode.Created))["revision"]!;
        var first = await StartAsync();
        await RxOkAsync(await physician.PostAsync($"/api/prescriptions/{corrected}/discard", new JsonObject
        {
            ["patientId"] = patientId, ["encounterId"] = encounterId, ["expectedRevision"] = first, ["versionNumber"] = 2, ["attemptNumber"] = 1,
        }), HttpStatusCode.OK, HttpStatusCode.NoContent);
        var second = await StartAsync();
        var saved = (int)(await RxOkAsync(await physician.SendAsync(HttpMethod.Put, $"/api/prescriptions/{corrected}/draft", new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedRevision"] = second,
            ["dispensing"] = "outside",
            ["correctionReason"] = "架空の理由：日数の誤り",
            ["lines"] = new JsonArray([.. lines.Select(l => (JsonNode?)l.DeepClone())]),
        }), HttpStatusCode.OK))["revision"]!;
        await FinalizePrescriptionAsync(physician, corrected, encounterId, patientId, saved);

        var (cancelled, version) = await FinalizedPrescriptionAsync(physician, encounterId, patientId, [], lines);
        await RxOkAsync(await physician.PostAsync($"/api/prescriptions/{cancelled}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId, ["encounterId"] = encounterId, ["versionId"] = version,
            ["cause"] = "other", ["reason"] = "架空の理由：重複して確定した",
        }), HttpStatusCode.OK, HttpStatusCode.Created);
    }

    /// <summary>作って保存し（院外）、確定する。(処方の ID, 版の ID) を返す。</summary>
    protected internal static async Task<(string PrescriptionId, string VersionId)> FinalizedPrescriptionAsync(Browser physician, string encounterId, string patientId,
        int[] acknowledgedNoteLines, params JsonObject[] lines)
    {
        var (rx, revision) = await CreatePrescriptionAsync(physician, encounterId, patientId);
        revision = await SavePrescriptionAsync(physician, rx, encounterId, patientId, revision, "outside", lines);
        return (rx, await FinalizePrescriptionAsync(physician, rx, encounterId, patientId, revision, acknowledgedNoteLines));
    }

    /// <summary>作って保存する（院外。確定しない）。(処方の ID, revision) を返す。</summary>
    protected internal static async Task<(string PrescriptionId, int Revision)> DraftPrescriptionAsync(Browser physician, string encounterId, string patientId, params JsonObject[] lines)
    {
        var (rx, revision) = await CreatePrescriptionAsync(physician, encounterId, patientId);
        return (rx, await SavePrescriptionAsync(physician, rx, encounterId, patientId, revision, "outside", lines));
    }
}
