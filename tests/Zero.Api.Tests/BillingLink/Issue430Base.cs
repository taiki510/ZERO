using System.Collections;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;

using Npgsql;

using Zero.Api.Tests.Auth;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計連携 BL-4：処方の中途データの送信、明細の表、エラー80、警告つき受理、「会計待ち」の印（#430、リスクA）の受入試験の共通部分。
/// 実装より先に、実装者とは別に qa が書いた（実装の PR で Status=Pending を外した）。
/// 設計メモ：docs/specs/billing-medical-data.md（4〜7節。試験の番号 MD-01〜MD-15 は 7.1 の表）、docs/specs/billing-link-m3.md、docs/specs/visit-flow.md 10.5。
/// 危険事象：HZ-106・HZ-107・HZ-111。病名（BL-4b、#467）は範囲外。
/// <para>
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、名前の合わせ込みはこのファイルだけで済むようにしてある。PR 本文にも挙げた）：
/// (1) 送信の 200 の本文は中途データの状態（status・submissionId・warningCode・partialRegistered・awaitingBillingMark・differentItems・unknownCause）を
///     最上位か <c>state</c> の下に持つ（<see cref="BillingLinkTestBase.StateOf"/> と同じ読み方）。409・503 は problem の type が urn:zero:problem:符号。
/// (2) 受付一覧の行と GET …/billing-submissions の応答は、中途データの状態を <c>medicalData</c>（最上位か <c>billing</c>・<c>state</c> の下）に持つ（<see cref="MedicalDataOf"/>）。
/// (3) 409 dose-not-convertible・drug-claim-code-missing の本文は、当たった行を <c>lines</c> の配列（各要素に lineNo と drugName）で返す。試験は件数と薬の名前が本文にあることまで見る。
/// (4) 下見の応答は patientId・encounterId・externalPatientNumber・serviceDate・departmentCode と、明細 <c>drugs</c>（各要素に drugName・claimCode・amount・unit・per・durationValue・conversions、
///     時点ごとの量は timings）と、止まる理由 <c>blockers</c>（符号 code の配列）。
/// (5) 模擬の相手の故障は、#428 と同じく <c>MockReceiptSystemControl.Arrange(TenantId, MockReceiptFault, DateOnly, ReceiptDepartmentCode)</c> が患者番号を返す形で、
///     設計メモ 5.2 の (a)〜(f) を次の名前で足す：MedicalDataStoredThenTimeout・MedicalDataLostTimeout・MedicalDataAcceptedWithWarning・
///     MedicalDataPartialDrugsOnly・VisitAcceptedWithWarning・AwaitingBillingMarkUnknown。
/// (6) 模擬の相手の試験の手段（5.2）は名前だけが決まっている。引数は型で合わせる（<see cref="MdMock"/>）。会計済みの印は名前が決まっていないので、
///     名前に Billed か BillingFinalized を含む Control のメソッドを探す。
/// (7) 「会計待ち」の印の付け直しの 200 の本文も中途データの状態（awaitingBillingMark が marked）。
/// (8) 架空のマスタの請求用コードは 99 で始まる9桁（実在の医薬品の請求用コードは 6 で始まるので重ならない）。
/// </para>
/// 架空の値：薬は「架空薬A錠 250」など（OrdersTestBase と同じ符号）。レセコンの患者番号は R で始まる英数字（NewNumber）、医師コード D0001、診療科 01・03。
/// </summary>
public abstract class Issue430Base : Issue429Base
{
    protected const string DrugA = "ZXT001";
    protected const string DrugNoStrength = "ZXN001";
    protected const string DrugInsulin = "ZXI001";
    protected const string DrugNoClaim = "ZXC001";
    protected const string DrugAName = "架空薬A錠 250";
    protected const string DrugNoClaimName = "架空薬C錠";
    protected const string ClaimA = "990000011";
    protected const string ClaimN = "990000029";
    protected const string ClaimInsulin = "990000037";
    protected const string Tid = "ZU0103";
    protected const string Qd = "ZU0101";
    protected const string Prn = "ZU0900";

    protected const string CheckViolation = "23514";
    protected const string NotNullViolation = "23502";
    protected const string UniqueViolation = "23505";
    protected const string ForeignKeyViolation = "23503";

    // ---------- 架空のマスタ（請求用コードつき。4.5） ----------

    protected sealed record Masters(Guid DrugRelease, Guid UsageRelease);

    /// <summary>
    /// 医療機関に試験のマスタの版を入れ、今の版にする（所有者の接続。OrdersTestBase.SeedMastersAsync と同じ形に、4.5 の <c>orders.drug.claim_code</c> を足した）。
    /// ZXT001 架空薬A錠 250（錠・小数1桁、含量 250mg/錠、請求用コード 990000011）、ZXN001 架空薬N錠（含量なし、990000029）、
    /// ZXI001 架空インスリン注（単位・小数0桁、注射、990000037）、ZXC001 架空薬C錠（請求用コードなし＝NULL）。
    /// </summary>
    protected async Task<Masters> SeedMastersAsync(TestTenant tenant, string version = "2026.12.2")
    {
        var drugRelease = Guid.NewGuid();
        var usageRelease = Guid.NewGuid();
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
        foreach (var (id, kind) in new[] { (drugRelease, "drug"), (usageRelease, "usage") })
        {
            await Exec("""
                INSERT INTO orders.master_release (id, tenant_id, kind, source, version, published_on, content_sha256)
                VALUES (@id, @t, @k, 'ZERO試験マスタ', @v, DATE '2026-12-01', @sha)
                """, ("id", id), ("t", tenant.Id), ("k", kind), ("v", version), ("sha", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(id.ToByteArray()))));
        }

        var drugs = new (string Code, string Name, string Kana, string ProductUnit, decimal? Strength, string? StrengthUnit, string Route, string? Claim, (string Code, string Label, string Substance, short Decimals)[] Units)[]
        {
            (DrugA, DrugAName, "カクウヤクエージョウ", "tablet", 250m, "mg", "oral", ClaimA, [("tablet", "錠", "product", 1), ("mg", "mg", "ingredient", 0)]),
            (DrugNoStrength, "架空薬N錠", "カクウヤクエヌジョウ", "tablet", null, null, "oral", ClaimN, [("tablet", "錠", "product", 1)]),
            (DrugInsulin, "架空インスリン注", "カクウインスリンチュウ", "unit", null, null, "injection", ClaimInsulin, [("unit", "単位", "product", 0)]),
            (DrugNoClaim, DrugNoClaimName, "カクウヤクシージョウ", "tablet", null, null, "oral", null, [("tablet", "錠", "product", 1)]),
        };
        foreach (var d in drugs)
        {
            await Exec("""
                INSERT INTO orders.drug (tenant_id, release_id, release_kind, code, name, name_kana, product_unit, strength_amount, strength_unit, route, available, claim_code)
                VALUES (@t, @r, 'drug', @c, @n, @k, @pu, @sa, @su, @route, true, @claim)
                """, ("t", tenant.Id), ("r", drugRelease), ("c", d.Code), ("n", d.Name), ("k", d.Kana), ("pu", d.ProductUnit), ("sa", d.Strength), ("su", d.StrengthUnit),
                ("route", d.Route), ("claim", d.Claim));
            foreach (var u in d.Units)
            {
                await Exec("""
                    INSERT INTO orders.drug_unit (tenant_id, release_id, drug_code, unit_code, unit_label, substance, decimals)
                    VALUES (@t, @r, @c, @u, @l, @s, @d)
                    """, ("t", tenant.Id), ("r", drugRelease), ("c", d.Code), ("u", u.Code), ("l", u.Label), ("s", u.Substance), ("d", u.Decimals));
            }
        }

        var usages = new (string Code, string Name, string[] Timings, short? Times, string Kind)[]
        {
            (Tid, "1日3回 毎食後", ["morning", "noon", "evening"], 3, "days"),
            (Qd, "1日1回 朝食後", ["morning"], 1, "days"),
            (Prn, "頓用 痛いとき", [], null, "times"),
        };
        foreach (var u in usages)
        {
            await Exec("""
                INSERT INTO orders.usage (tenant_id, release_id, release_kind, code, name, timings, times_per_day, duration_kind, available)
                VALUES (@t, @r, 'usage', @c, @n, @tm, @x, @k, true)
                """, ("t", tenant.Id), ("r", usageRelease), ("c", u.Code), ("n", u.Name), ("tm", u.Timings), ("x", u.Times), ("k", u.Kind));
        }

        foreach (var (id, kind) in new[] { (drugRelease, "drug"), (usageRelease, "usage") })
        {
            await Exec("""
                INSERT INTO orders.master_current (tenant_id, kind, release_id) VALUES (@t, @k, @r)
                ON CONFLICT (tenant_id, kind) DO UPDATE SET release_id = EXCLUDED.release_id
                """, ("t", tenant.Id), ("k", kind), ("r", id));
        }

        await tx.CommitAsync(Ct);
        return new Masters(drugRelease, usageRelease);
    }

    // ---------- 処方の行（prescriptions.md 7.2 の本文） ----------

    protected static JsonObject Uniform(string amount, string unit = "tablet", string per = "once", string substance = "product") => new()
    {
        ["mode"] = "uniform",
        ["amount"] = amount,
        ["unit"] = unit,
        ["per"] = per,
        ["substance"] = substance,
    };

    protected static JsonObject PerTiming(params (string Timing, string Amount)[] doses) => new()
    {
        ["mode"] = "per_timing",
        ["unit"] = "unit",
        ["substance"] = "product",
        ["doses"] = new JsonArray(doses.Select(d => (JsonNode?)new JsonObject { ["timing"] = d.Timing, ["amount"] = d.Amount }).ToArray()),
    };

    protected static JsonObject Line(Masters m, int lineNo, string drugCode, JsonObject dose, string usageCode = Tid, string days = "28", string durationKind = "days") => new()
    {
        ["lineNo"] = lineNo,
        ["drugReleaseId"] = m.DrugRelease.ToString(),
        ["drugCode"] = drugCode,
        ["note"] = "",
        ["dose"] = dose,
        ["usageReleaseId"] = m.UsageRelease.ToString(),
        ["usageCode"] = usageCode,
        ["duration"] = new JsonObject { ["kind"] = durationKind, ["value"] = days },
    };

    /// <summary>1回量 1.5錠・製剤量、1日3回毎食後、28日。送る量は1日量 4.5錠（DailyFromOnce）。</summary>
    protected static JsonObject OnceLine(Masters m, int lineNo = 1) => Line(m, lineNo, DrugA, Uniform("1.5"));

    /// <summary>1日量 750mg・成分量、1日3回、28日。送る量は1日量 3錠（ProductFromIngredient）。</summary>
    protected static JsonObject IngredientDailyLine(Masters m, int lineNo = 1) => Line(m, lineNo, DrugA, Uniform("750", "mg", "daily", "ingredient"));

    /// <summary>1回量 250mg・成分量、1日3回、14日。送る量は1日量 3錠（DailyFromOnce の後に ProductFromIngredient）。</summary>
    protected static JsonObject IngredientOnceLine(Masters m, int lineNo = 1) => Line(m, lineNo, DrugA, Uniform("250", "mg", "once", "ingredient"), Tid, "14");

    /// <summary>インスリンの時点ごとの量 朝4・昼6・夕8単位、14日。時点ごとのまま送る（足して1日量にしない）。</summary>
    protected static JsonObject TimedLine(Masters m, int lineNo = 1) => Line(m, lineNo, DrugInsulin, PerTiming(("morning", "4"), ("noon", "6"), ("evening", "8")), Tid, "14");

    /// <summary>頓用 1回量 1錠、5回。送る量は1回量 1錠（変換なし）。</summary>
    protected static JsonObject PrnLine(Masters m, int lineNo = 1) => Line(m, lineNo, DrugA, Uniform("1"), Prn, "5", "times");

    /// <summary>1日量 1mg・成分量（含量 250mg/錠で 0.004錠。錠の桁（小数1桁）に収まらない）。変換できない行（4.4。409 dose-not-convertible）。</summary>
    protected static JsonObject NotConvertibleLine(Masters m, int lineNo = 1) => Line(m, lineNo, DrugA, Uniform("1", "mg", "daily", "ingredient"));

    /// <summary>請求用コードのない薬（ZXC001）の行（409 drug-claim-code-missing）。</summary>
    protected static JsonObject NoClaimLine(Masters m, int lineNo = 1) => Line(m, lineNo, DrugNoClaim, Uniform("1"), Qd, "7");

    // ---------- 受付・処方・記録・結び付けの準備 ----------

    protected sealed record Rx430(string PrescriptionId, string VersionId);

    protected sealed record Ready(Setup S, Masters M, string PatientId, string ZeroNumber, string Number, DateOnly Today, string EncounterId,
        IReadOnlyList<Rx430> Prescriptions, string Owner, string? VisitSubmissionId);

    /// <summary>処方を作って確定する（版の ID を返す）。</summary>
    protected static async Task<Rx430> FinalizedRxAsync(Setup s, string encounterId, string patientId, params JsonObject[] lines)
    {
        var created = await s.Physician.PostAsync($"{Enc}/{encounterId}/prescriptions", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId });
        Assert.True(created.StatusCode == HttpStatusCode.Created, $"処方の作成が {(int)created.StatusCode}: {await created.Content.ReadAsStringAsync(Ct)}");
        var json = (await JsonOf(created))!;
        var rx = (string)json["prescriptionId"]!;
        var revision = await SaveRxAsync(s, rx, encounterId, patientId, (int)json["revision"]!, lines);
        var finalized = await s.Physician.PostAsync($"/api/prescriptions/{rx}/finalize", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedRevision"] = revision,
            ["acknowledgedNoteLines"] = new JsonArray(),
        });
        Assert.True(finalized.StatusCode == HttpStatusCode.OK, $"処方の確定が {(int)finalized.StatusCode}: {await finalized.Content.ReadAsStringAsync(Ct)}");
        return new Rx430(rx, (string)(await JsonOf(finalized))!["versionId"]!);
    }

    /// <summary>処方の下書きを作って保存し、(処方の ID, revision) を返す（確定しない）。</summary>
    protected static async Task<(string PrescriptionId, int Revision)> DraftRxAsync(Setup s, string encounterId, string patientId, params JsonObject[] lines)
    {
        var created = await s.Physician.PostAsync($"{Enc}/{encounterId}/prescriptions", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patientId });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var json = (await JsonOf(created))!;
        var rx = (string)json["prescriptionId"]!;
        return (rx, await SaveRxAsync(s, rx, encounterId, patientId, (int)json["revision"]!, lines));
    }

    private static async Task<int> SaveRxAsync(Setup s, string rx, string encounterId, string patientId, int revision, JsonObject[] lines)
    {
        var saved = await s.Physician.SendAsync(HttpMethod.Put, $"/api/prescriptions/{rx}/draft", new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["expectedRevision"] = revision,
            ["dispensing"] = "outside",
            ["lines"] = new JsonArray(lines.Select(l => (JsonNode?)l.DeepClone()).ToArray()),
        });
        Assert.True(saved.StatusCode == HttpStatusCode.OK, $"処方の保存が {(int)saved.StatusCode}: {await saved.Content.ReadAsStringAsync(Ct)}");
        return (int)(await JsonOf(saved))!["revision"]!;
    }

    /// <summary>
    /// 中途データを送れる受付を用意する。owner が zero なら、来院を送って受理（visit_link ができる）まで、receipt_system ならレセコンの受付を結び付けるまで進める。
    /// prescriptions の各要素が1件の処方（その行）。処方は記録の確定の前に確定する（prescriptions.md 3.3：記録の確定の後は処方を作れない）。
    /// number を渡すと、その患者番号（故障の値など）で患者を対応づける。link = false なら結び付け（来院の送信・レセコンの受付の結び付け）をしない。
    /// </summary>
    protected async Task<Ready> ReadyAsync(string owner = ZeroOwner, Func<Masters, JsonObject[][]>? prescriptions = null, Setup? setup = null, Masters? masters = null,
        int person = 1, string? number = null, bool link = true, bool finalizeRecord = true, string department = "01")
    {
        var s = setup ?? await SetUpReceptionAsync();
        var m = masters ?? await SeedMastersAsync(s.Tenant);
        if (setup is null && owner == ReceiptSystemOwner) await SetOwnerAsync(s, ReceiptSystemOwner);
        number ??= NewNumber();
        var p = await PatientAsync(s, person, number);
        var today = await DbTodayAsync();
        var departmentId = department == "03" ? s.Diabetes : s.Internal;
        var e = await EncounterAsync(s, p.PatientId, departmentId);
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p.PatientId);
        revision = await SaveOkAsync(s.Physician, recordId, p.PatientId, e, revision, "咳が続く", "胸部に雑音なし", "架空の評価", "架空の計画");
        var rxs = new List<Rx430>();
        foreach (var lines in (prescriptions ?? (mm => [[OnceLine(mm)]]))(m))
            rxs.Add(await FinalizedRxAsync(s, e, p.PatientId, lines));
        if (finalizeRecord) Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, recordId, p.PatientId, e, revision)).StatusCode);

        string? visitSubmission = null;
        if (link && owner == ZeroOwner)
        {
            var state = await StateAsync(await SubmitAsync(s.Clerk, e, p.PatientId), HttpStatusCode.OK);
            Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"来院の送信が受理にならない：{state.ToJsonString()}");
            visitSubmission = SubmissionIdOf(state);
        }
        else if (link)
        {
            var visitRef = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate, department);
            await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e, p.PatientId, today, visitRef), HttpStatusCode.OK);
        }

        return new Ready(s, m, p.PatientId, p.ZeroNumber, number, today, e, rxs, owner, visitSubmission);
    }

    // ---------- 中途データの口（6.1・6.2・6.6） ----------

    protected static string MdPath(string encounterId) => $"{Enc}/{encounterId}/medical-data-submissions";

    protected static Task<HttpResponseMessage> SendMdAsync(Browser browser, string encounterId, string patientId, Guid? key = null) =>
        browser.PostAsync(MdPath(encounterId), new JsonObject { ["patientId"] = patientId, ["idempotencyKey"] = (key ?? Guid.NewGuid()).ToString() });

    protected static Task<HttpResponseMessage> SendMdAsync(Ready r, Guid? key = null) => SendMdAsync(r.S.Clerk, r.EncounterId, r.PatientId, key);

    protected static async Task<JsonNode> SendMdOkAsync(Ready r, Guid? key = null) => await StateAsync(await SendMdAsync(r, key), HttpStatusCode.OK);

    protected static Task<HttpResponseMessage> PreviewAsync(Browser browser, string encounterId) => browser.GetAsync($"{Enc}/{encounterId}/medical-data-preview");

    protected static Task<HttpResponseMessage> MarkAsync(Browser browser, string submissionId, string patientId, string encounterId) =>
        browser.PostAsync($"{Billing}/{submissionId}/awaiting-billing-marks", new JsonObject { ["patientId"] = patientId, ["encounterId"] = encounterId });

    /// <summary>中途データの状態（推測 (2)：medicalData は最上位・billing の下・state の下のどれか）。</summary>
    protected static JsonNode? MedicalDataOf(JsonNode node) =>
        node["medicalData"] ?? node["billing"]?["medicalData"] ?? node["state"]?["medicalData"];

    /// <summary>受付一覧の行の中途データの状態の status。</summary>
    protected static async Task<string?> ListedMdStatusAsync(Browser browser, string encounterId)
    {
        var row = RowOf(await ListAsync(browser), encounterId) ?? throw new Xunit.Sdk.XunitException("受付一覧に受付がない");
        return (string?)MedicalDataOf(row)?["status"];
    }

    /// <summary>GET …/billing-submissions の中途データの状態。</summary>
    protected static async Task<JsonNode> ScreenMdStateAsync(Browser browser, string encounterId) =>
        MedicalDataOf(await GetBillingOkAsync(browser, encounterId)) ?? throw new Xunit.Sdk.XunitException("GET …/billing-submissions に medicalData がない（推測 (2)）");

    // ---------- 台帳（管理用の接続） ----------

    protected async Task<long> AdminCountAsync(string sql, params (string Name, object Value)[] parameters) =>
        Convert.ToInt64(await ScalarAdminAsync(sql, parameters), System.Globalization.CultureInfo.InvariantCulture);

    protected Task<long> MdSubmissionsAsync(TestTenant tenant) =>
        AdminCountAsync("SELECT count(*) FROM billing_link.submission WHERE tenant_id = @t AND kind = 'medical_data'", ("t", tenant.Id));

    protected Task<long> DrugItemsAsync(TestTenant tenant) =>
        AdminCountAsync("SELECT count(*) FROM billing_link.submission_drug_item WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>何も書かれていないことの確かめ：送信・試行・結果・明細・時点ごとの量・印の行と、結び付けの数。</summary>
    protected async Task<long[]> MdWrittenAsync(TestTenant tenant) =>
    [
        await SubmissionsAsync(tenant), await AttemptsAsync(tenant), await ResultsAsync(tenant), await DrugItemsAsync(tenant),
        await AdminCountAsync("SELECT count(*) FROM billing_link.submission_drug_item_timing WHERE tenant_id = @t", ("t", tenant.Id)),
        await AdminCountAsync("SELECT count(*) FROM billing_link.awaiting_billing_mark WHERE tenant_id = @t", ("t", tenant.Id)),
        await VisitLinksAsync(tenant),
    ];

    protected sealed record DrugItemRow(int ItemNo, Guid PrescriptionId, Guid VersionId, int LineNo, string DrugCode, string ClaimCode, string DrugName, string DoseMode,
        decimal? Amount, string Unit, string Substance, string Per, string? UsageCode, int? TimesPerDay, string DurationKind, int DurationValue, string[] Conversions,
        IReadOnlyDictionary<string, decimal> Timings);

    /// <summary>その受付の中途データの送信の明細の行（時点ごとの量を含む）。</summary>
    protected async Task<IReadOnlyList<DrugItemRow>> DrugItemRowsAsync(string encounterId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT i.item_no, i.prescription_id, i.prescription_version_id, i.line_no, i.drug_code, i.drug_claim_code, i.drug_name, i.dose_mode,
                   i.dose_amount, i.dose_unit, i.dose_substance, i.dose_per, i.usage_code, i.times_per_day, i.duration_kind, i.duration_value, i.conversions,
                   coalesce((SELECT string_agg(t.timing || '=' || t.amount::text, ';' ORDER BY t.timing) FROM billing_link.submission_drug_item_timing t
                             WHERE t.tenant_id = i.tenant_id AND t.submission_id = i.submission_id AND t.item_no = i.item_no), '')
            FROM billing_link.submission_drug_item i JOIN billing_link.submission s ON s.tenant_id = i.tenant_id AND s.id = i.submission_id
            WHERE s.encounter_id = @e AND s.kind = 'medical_data' ORDER BY i.item_no
            """, connection);
        command.Parameters.AddWithValue("e", Guid.Parse(encounterId));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<DrugItemRow>();
        while (await reader.ReadAsync(Ct))
        {
            var timings = reader.GetString(17).Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Split('=')).ToDictionary(x => x[0], x => decimal.Parse(x[1], System.Globalization.CultureInfo.InvariantCulture));
            rows.Add(new DrugItemRow(Convert.ToInt32(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture), reader.GetGuid(1), reader.GetGuid(2),
                Convert.ToInt32(reader.GetValue(3), System.Globalization.CultureInfo.InvariantCulture), reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetDecimal(8), reader.GetString(9), reader.GetString(10), reader.GetString(11), reader.IsDBNull(12) ? null : reader.GetString(12),
                reader.IsDBNull(13) ? null : Convert.ToInt32(reader.GetValue(13), System.Globalization.CultureInfo.InvariantCulture), reader.GetString(14),
                Convert.ToInt32(reader.GetValue(15), System.Globalization.CultureInfo.InvariantCulture), (string[])reader.GetValue(16), timings));
        }

        return rows;
    }

    /// <summary>中途データの送信の試行と結果（試行の番号の順）。</summary>
    protected async Task<IReadOnlyList<(int Number, string Mode, string? Outcome, string? Cause, string? Code, string? DataRef, string? VisitRef)>> MdLedgerAsync(string submissionId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT a.attempt_number, a.mode, r.outcome, r.unknown_cause, r.error_code, r.external_data_ref, r.external_visit_ref
            FROM billing_link.submission_attempt a
            LEFT JOIN billing_link.submission_attempt_result r ON r.tenant_id = a.tenant_id AND r.attempt_id = a.id
            WHERE a.submission_id = @s ORDER BY a.attempt_number
            """, connection);
        command.Parameters.AddWithValue("s", Guid.Parse(submissionId));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<(int, string, string?, string?, string?, string?, string?)>();
        string? S(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
        while (await reader.ReadAsync(Ct)) rows.Add((reader.GetInt32(0), reader.GetString(1), S(2), S(3), S(4), S(5), S(6)));
        return rows;
    }

    // ---------- DB の制約を当てる（管理用の接続。必ず取り消す） ----------

    /// <summary>
    /// 管理用（スーパーユーザー）の接続でトランザクションを開き、医療機関を設定して <paramref name="body"/> を流し、必ず取り消す。
    /// 所有者（zero_owner）には一時表を作る権限（TEMPORARY）がなく、<see cref="InsertCopyAsync"/> の一時表が 42501 で断られるため管理用の接続を使う。
    /// CHECK・外部キー・一意の制約は接続の利用者によらず当たるので、確かめる中身は変わらない（行の分離（RLS）は当たらないが、写す行は ID で選ぶ）。
    /// </summary>
    protected async Task<T> AsAdminAsync<T>(Guid tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> body)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", tenant.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        try
        {
            return await body(connection, tx);
        }
        finally
        {
            await tx.RollbackAsync(Ct);
        }
    }

    /// <summary>SQL を保存点の中で流し、失敗の SQLSTATE を返す（通れば null）。</summary>
    protected static async Task<string?> SqlStateOfAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string sql, params (string Name, object? Value)[] parameters)
    {
        await using (var savepoint = new NpgsqlCommand("SAVEPOINT qa430", connection, tx)) await savepoint.ExecuteNonQueryAsync(Ct);
        try
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
            await using var release = new NpgsqlCommand("RELEASE SAVEPOINT qa430", connection, tx);
            await release.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException ex)
        {
            await using var rollback = new NpgsqlCommand("ROLLBACK TO SAVEPOINT qa430", connection, tx);
            await rollback.ExecuteNonQueryAsync(Ct);
            return ex.SqlState;
        }
    }

    /// <summary>
    /// 既存の1行（<paramref name="where"/> で選ぶ）を一時表に写し、<paramref name="set"/> で書き換えてから同じ表に入れ直す。SQLSTATE を返す（通れば null）。
    /// 列の一覧に頼らずに「1か所だけ違う行」を当てるため（設計メモの列が増えても試験を直さなくてよい）。
    /// </summary>
    protected static Task<string?> InsertCopyAsync(NpgsqlConnection c, NpgsqlTransaction tx, string table, string where, string set, params (string Name, object? Value)[] parameters) =>
        SqlStateOfAsync(c, tx, $"""
            DROP TABLE IF EXISTS pg_temp.qa430_copy;
            CREATE TEMP TABLE qa430_copy ON COMMIT DROP AS SELECT * FROM {table} WHERE {where};
            UPDATE pg_temp.qa430_copy SET {set};
            INSERT INTO {table} SELECT * FROM pg_temp.qa430_copy;
            """, parameters);

    // ---------- 模擬の相手（5.2） ----------

    protected MdMock Md() => new(MockObject());

    /// <summary>模擬の相手そのもの（部品を包んだ試験では、包みの中の本物）。包みの工場が先に走るよう、先に DI から引く。</summary>
    protected object MockObject()
    {
        var resolved = Services.GetService(BillingReflection.Find("IReceiptSystemAdapter")) ?? throw new Xunit.Sdk.XunitException("IReceiptSystemAdapter が登録されていない。");
        return InnerAdapter ?? resolved;
    }

    /// <summary>設計メモ 5.2 の故障 (a)〜(f) を起こす患者番号（推測 (5)）。</summary>
    protected string FaultNumber(Guid tenant, string fault, DateOnly date, string department = "01")
    {
        var mock = MockObject();
        var controlType = mock.GetType().Assembly.GetType("Zero.ReceiptSystem.Mock.MockReceiptSystemControl") ?? throw new Xunit.Sdk.XunitException("MockReceiptSystemControl がない。");
        var faultType = mock.GetType().Assembly.GetType("Zero.ReceiptSystem.Mock.MockReceiptFault") ?? throw new Xunit.Sdk.XunitException("MockReceiptFault がない。");
        if (!Enum.TryParse(faultType, fault, out var value)) throw new Xunit.Sdk.XunitException($"MockReceiptFault.{fault} がない（設計メモ 5.2 の故障。試験の推測 (5) の名前）。");
        var control = Activator.CreateInstance(controlType, mock)!;
        var arrange = controlType.GetMethod("Arrange")!;
        var departmentType = arrange.GetParameters()[3].ParameterType;
        return BillingReflection.Flat(arrange.Invoke(control, [new TenantId(tenant), value, date, BillingReflection.Make(departmentType, department)]))!;
    }

    /// <summary>
    /// 模擬の相手の、試験からだけ使う中途データの手段を反射で呼ぶ包み（推測 (6)）。引数は型で合わせる
    /// （TenantId・ExternalPatientNumber・DateOnly・ReceiptDepartmentCode・ReceiptPhysicianCode・DateTimeOffset・UnknownCause・ExternalMedicalDataRef）。
    /// </summary>
    public sealed class MdMock(object mock)
    {
        public object Mock { get; } = mock;

        private object Control()
        {
            var type = Mock.GetType().Assembly.GetType("Zero.ReceiptSystem.Mock.MockReceiptSystemControl") ?? throw new Xunit.Sdk.XunitException("MockReceiptSystemControl がない。");
            return Activator.CreateInstance(type, Mock)!;
        }

        private static object? Invoke(object target, Func<MethodInfo, bool> pick, string what, Dictionary<string, object?> values)
        {
            var method = target.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(pick)
                ?? throw new Xunit.Sdk.XunitException($"{target.GetType().Name} に {what} がない（設計メモ 5.2）。");
            var args = method.GetParameters().Select(p =>
            {
                var type = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
                if (!values.TryGetValue(type.Name, out var raw)) throw new Xunit.Sdk.XunitException($"{what} の引数 {type.Name} を用意していない（試験の推測 (6) を直す）。");
                return raw switch
                {
                    Guid g when type == typeof(TenantId) => new TenantId(g),
                    string text when type.IsEnum => Enum.Parse(type, text),
                    string text when type != typeof(string) => BillingReflection.Make(type, text),
                    _ => raw,
                };
            }).ToArray();
            try
            {
                return method.Invoke(target, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        /// <summary>レセコンの職員が手で入れた中途データを置き、相手の識別子を返す（PlaceMedicalData）。</summary>
        public string Place(Guid tenant, string number, DateOnly date, string department, string physician, DateTimeOffset registeredAt) =>
            BillingReflection.Flat(Invoke(Control(), m => m.Name == "PlaceMedicalData", "PlaceMedicalData", new()
            {
                ["TenantId"] = tenant,
                ["ExternalPatientNumber"] = number,
                ["DateOnly"] = date,
                ["ReceiptDepartmentCode"] = department,
                ["ReceiptPhysicianCode"] = physician,
                ["DateTimeOffset"] = registeredAt,
            }))!;

        /// <summary>中途データに会計済みの印を付ける（名前は推測 (6)）。</summary>
        public void MarkBilled(Guid tenant, string dataRef) =>
            Invoke(Control(), m => m.Name.Contains("Billed", StringComparison.Ordinal) || m.Name.Contains("BillingFinalized", StringComparison.Ordinal),
                "中途データに会計済みの印を付ける手段", new() { ["TenantId"] = tenant, ["ExternalMedicalDataRef"] = dataRef });

        /// <summary>その鍵（か日）の FindMedicalDataAsync を Unknown にする（FailMedicalDataList）・戻す（RestoreMedicalDataList）。</summary>
        public void FailList(Guid tenant, string number, DateOnly date, string department, bool restore = false) =>
            Invoke(Control(), m => m.Name == (restore ? "RestoreMedicalDataList" : "FailMedicalDataList"), restore ? "RestoreMedicalDataList" : "FailMedicalDataList", new()
            {
                ["TenantId"] = tenant,
                ["ExternalPatientNumber"] = number,
                ["DateOnly"] = date,
                ["ReceiptDepartmentCode"] = department,
                ["UnknownCause"] = "Timeout",
            });

        private IEnumerable<object> List(string name, Guid tenant)
        {
            var method = Mock.GetType().GetMethod(name, [typeof(TenantId)]) ?? throw new Xunit.Sdk.XunitException($"MockReceiptSystem に {name}(TenantId) がない（設計メモ 5.2）。");
            return ((IEnumerable)method.Invoke(Mock, [new TenantId(tenant)])!).Cast<object>();
        }

        /// <summary>受け付けた中途データ（ReceivedMedicalData）。各件を、値の型の中身まで開いた葉の値の集まりにする（項目名に頼らない）。</summary>
        public IReadOnlyList<IReadOnlyList<string>> Received(Guid tenant) => List("ReceivedMedicalData", tenant).Select(Leaves).ToList();

        /// <summary>削除済みでない受け付けた中途データの数。削除済みの印は bool の項目（名前に Deleted を含む）。</summary>
        public int LiveCount(Guid tenant) => List("ReceivedMedicalData", tenant).Count(x =>
            !x.GetType().GetProperties().Any(p => p.PropertyType == typeof(bool) && p.Name.Contains("Deleted", StringComparison.Ordinal) && (bool)p.GetValue(x)!));

        /// <summary>「会計待ち」の印の記録（AwaitingBillingMarks）の数。</summary>
        public int Marks(Guid tenant) => List("AwaitingBillingMarks", tenant).Count();

        /// <summary>「会計待ち」の印の記録の、葉の値の集まり。</summary>
        public IReadOnlyList<IReadOnlyList<string>> MarkValues(Guid tenant) => List("AwaitingBillingMarks", tenant).Select(Leaves).ToList();

        /// <summary>入れ子（明細の一覧、量の型）までたどって、葉の値（文字列・数・日付・列挙）を並べる。10進は正規の表記（末尾の0なし）。</summary>
        public static IReadOnlyList<string> Leaves(object item)
        {
            var output = new List<string>();
            void Walk(object? value, int depth)
            {
                if (value is null || depth > 8) return;
                switch (value)
                {
                    case string s: output.Add(s); return;
                    case decimal d: output.Add(d.ToString("G29", System.Globalization.CultureInfo.InvariantCulture)); return;
                    case DateOnly or DateTimeOffset or Guid or Enum or int or long or short or bool:
                        output.Add(BillingReflection.Flat(value) ?? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!); return;
                    case IEnumerable list:
                        foreach (var x in list) Walk(x, depth + 1);
                        return;
                }

                var type = value.GetType();
                var inner = type.GetProperty("Value", BindingFlags.Public | BindingFlags.Instance);
                if (inner is not null && type.GetProperties().Length == 1)
                {
                    Walk(inner.GetValue(value), depth + 1);
                    return;
                }

                foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract"))
                    Walk(p.GetValue(value), depth + 1);
            }

            Walk(item, 0);
            return output;
        }
    }

    /// <summary>部品の FindMedicalDataAsync・SubmitMedicalDataAsync の呼ばれた回数を数える包み（AdapterBehavior から使う）。</summary>
    protected sealed class CallCounter
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _counts = new();

        public int this[string method] => _counts.TryGetValue(method, out var n) ? n : 0;

        public object? Forward(MethodInfo method, object?[] args, object? inner)
        {
            _counts.AddOrUpdate(method.Name, 1, (_, n) => n + 1);
            try
            {
                return method.Invoke(inner, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }
    }

    /// <summary>10進を正規の表記（末尾の0なし）で比べる。</summary>
    protected static string N(decimal value) => value.ToString("G29", System.Globalization.CultureInfo.InvariantCulture);
}