using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 注射・外用の投与総量（#911、M3-12b、リスクA）の受入試験の共通部分。実装より先に qa が、実装者とは独立に書いた。
/// 設計は docs/specs/prescription-slips.md の 3.4・3.5・5.2・5.3・7.6・13節・17.11 と ADR-0056 の決定3、元の設計は docs/specs/prescriptions.md（4.4・6.3・6.4・6.7・7.2・7.3）。
/// Orders の型は参照せず、HTTP の形と DB の表（設計メモ 5.2・5.3 の名前）だけを使う（実装前でも試験の部品全体がコンパイルできるように）。
///
/// 試験のマスタは、所有者の接続で直接 orders.master_release・drug・drug_unit・drug_total_unit・usage・master_current に入れる（<see cref="OrdersTestBase.SeedMastersAsync"/> と同じ道。
/// 出典は「ZERO試験マスタ」）。読み込みの確かめ（PS-38・PS-41）は <c>Issue911TotalUnitMasterTests</c> が埋め込みのファイルと LoadMasterAsync で行う。
/// 薬の名前は実在の製品名・会社名を使わない（「架空」で始める）。
///
/// 設計メモが決めていなくて推測した点（実装で食い違えば、設計メモか試験のどちらかを直す。名前の合わせ込みはこのファイルで済むようにしてある）：
/// T1 保存の本文の行の投与総量は <c>"total": { "amount": "3", "unit": "kit" }</c>（5.3「行の項目に total（amount・unit・unitLabel）を足す。量と同じく文字列で受け」）。
///    読み（一覧・版の一覧・写す元の候補）の行の total は amount・unit・unitLabel、review の行の total は amount・unitLabel（7.6）。投与総量のない行の total は null か、項目がない。
/// T2 投与総量の 400 の errors の field は "total" か "total." で始まる名前（"total.amount"・"total.unit" など）。符号は 4.4 の読み取りの符号と total-unit-not-allowed（7.6）。
/// T3 確定の 400 prescription-incomplete の本文は、揃っていない行ごとに、行の番号（名前に "line" を含む項目）と理由の符号 total-quantity-missing を同じ JSON のオブジェクトに持つ
///    （7.6「揃っていない行の番号と理由 total-quantity-missing」。項目名は決まっていないので、名前でなく値で探す。<see cref="LinesFlagged"/>）。
/// T4 投与総量の要らない行に total を送ると 400 total-unit-not-allowed（7.6「本文の版の薬に投与総量の単位がない・違う単位は 400 total-unit-not-allowed」）。
/// T5 投与総量の片方だけ（amount だけ・unit だけ）の行は 400（符号は決まっていないので照らさない。dose の dose-incomplete と同じ扱いを想定）。
/// T6 total の中の知らない項目（substance・per など）は 400（prescriptions.md 7 節「本文の知らない項目は 400」）。
/// </summary>
public abstract class Issue911TotalQuantityTestBase : OrdersTestBase
{
    /// <summary>架空インスリン注キット：投与経路 injection、量の単位は「単位」（製剤量・小数0桁）、投与総量の単位は kit（キット・0桁）。</summary>
    protected const string Insulin = "ZXJ001";

    /// <summary>架空軟膏G：投与経路 external、量の単位は g（製剤量・小数1桁）、投与総量の単位は g（小数1桁）。</summary>
    protected const string Ointment = "ZXG001";

    /// <summary>架空貼付剤S：投与経路 external、量の単位は sheet（枚・製剤量・0桁）、投与総量の単位は sheet（枚・0桁）。</summary>
    protected const string Patch = "ZXS001";

    /// <summary>1日3回 毎食直前（朝・昼・夕、3回、日数）。インスリンの用法。</summary>
    protected const string BeforeMeals = "ZU0201";

    /// <summary>1日2回 患部に塗布（時点なし、2回、日数）。外用の用法。</summary>
    protected const string Apply = "ZU0301";

    /// <summary>頓用（日数で出す。マスタの誤りの形。3.5 の as-needed-requires-times を拾う守りの試験だけに使う）。</summary>
    protected const string PrnByDays = "ZU0902";

    protected const string InsulinName = "架空インスリン注キット";

    /// <summary>
    /// 医療機関に試験のマスタの1つの版を入れ、今の版にする。
    /// <paramref name="withTotalUnits"/> が false なら、どの薬にも投与総量の単位を入れない（2026.12.4 を読み込む前の環境＝2026.12.3 と同じ形。3.4 の R9）。
    /// <paramref name="extraInsulinTotal"/> を渡すと、インスリンの投与総量の単位にそれ（桁0）を足す（写すときの「投与総量の単位の集まりが同じ」の試験。5.2）。
    /// </summary>
    protected async Task<MasterIds> SeedTotalMastersAsync(TestTenant tenant, string version = "2026.12.4", bool withTotalUnits = true,
        (string Code, string Label)? extraInsulinTotal = null)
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
                VALUES (@id, @t, @k, @s, @v, DATE '2026-12-04', @sha)
                """, ("id", id), ("t", tenant.Id), ("k", kind), ("s", MasterSource), ("v", version),
                ("sha", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(id.ToByteArray()))));
        }

        var insulinTotals = new List<(string, string, short)> { ("kit", "キット", 0) };
        if (extraInsulinTotal is { } extra) insulinTotals.Add((extra.Code, extra.Label, 0));
        var drugs = new (string Code, string Name, string Kana, string ProductUnit, decimal? Strength, string? StrengthUnit, string Route,
            (string Code, string Label, string Substance, short Decimals)[] Units, (string Code, string Label, short Decimals)[] Totals)[]
        {
            (DrugA, DrugAName, "カクウヤクエージョウ", "tablet", 250m, "mg", "oral", [("tablet", "錠", "product", 1), ("mg", "mg", "ingredient", 0)], []),
            (Insulin, InsulinName, "カクウインスリンチュウキット", "unit", null, null, "injection", [("unit", "単位", "product", 0)], [.. insulinTotals]),
            (Ointment, "架空軟膏G", "カクウナンコウジー", "g", null, null, "external", [("g", "g", "product", 1)], [("g", "g", 1)]),
            (Patch, "架空貼付剤S", "カクウチョウフザイエス", "sheet", null, null, "external", [("sheet", "枚", "product", 0)], [("sheet", "枚", 0)]),
        };
        foreach (var d in drugs)
        {
            await Exec("""
                INSERT INTO orders.drug (tenant_id, release_id, release_kind, code, name, name_kana, product_unit, strength_amount, strength_unit, route, available)
                VALUES (@t, @r, 'drug', @c, @n, @k, @pu, @sa, @su, @route, true)
                """, ("t", tenant.Id), ("r", drugRelease), ("c", d.Code), ("n", d.Name), ("k", d.Kana), ("pu", d.ProductUnit), ("sa", d.Strength), ("su", d.StrengthUnit),
                ("route", d.Route));
            foreach (var u in d.Units)
            {
                await Exec("""
                    INSERT INTO orders.drug_unit (tenant_id, release_id, drug_code, unit_code, unit_label, substance, decimals)
                    VALUES (@t, @r, @c, @u, @l, @s, @d)
                    """, ("t", tenant.Id), ("r", drugRelease), ("c", d.Code), ("u", u.Code), ("l", u.Label), ("s", u.Substance), ("d", u.Decimals));
            }

            if (!withTotalUnits) continue;
            foreach (var u in d.Totals)
            {
                await Exec("""
                    INSERT INTO orders.drug_total_unit (tenant_id, release_id, drug_code, unit_code, unit_label, decimals)
                    VALUES (@t, @r, @c, @u, @l, @d)
                    """, ("t", tenant.Id), ("r", drugRelease), ("c", d.Code), ("u", u.Code), ("l", u.Label), ("d", u.Decimals));
            }
        }

        var usages = new (string Code, string Name, string[] Timings, short? Times, string Kind)[]
        {
            (Tid, "1日3回 毎食後", ["morning", "noon", "evening"], 3, "days"),
            (Qd, "1日1回 朝食後", ["morning"], 1, "days"),
            (Prn, "頓用 痛いとき", [], null, "times"),
            (BeforeMeals, "1日3回 毎食直前", ["morning", "noon", "evening"], 3, "days"),
            (Apply, "1日2回 患部に塗布", [], 2, "days"),
            (PrnByDays, "頓用 かゆいとき（日数）", [], null, "days"),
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
        return new MasterIds(drugRelease, usageRelease);
    }

    /// <summary>今の版（医薬品・用法）を、既に入れた版に切り替える（所有者の接続。REQ402_9 の試験と同じ形）。</summary>
    protected async Task SetCurrentAsync(TestTenant tenant, MasterIds m)
    {
        await using var connection = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        foreach (var sql in new[]
                 {
                     "SELECT set_config('zero.tenant_id', @t, true)",
                     "UPDATE orders.master_current SET release_id = @d WHERE tenant_id = @tid AND kind = 'drug'",
                     "UPDATE orders.master_current SET release_id = @u WHERE tenant_id = @tid AND kind = 'usage'",
                 })
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            command.Parameters.AddWithValue("t", tenant.Id.ToString());
            command.Parameters.AddWithValue("tid", tenant.Id);
            command.Parameters.AddWithValue("d", m.DrugRelease);
            command.Parameters.AddWithValue("u", m.UsageRelease);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await tx.CommitAsync(Ct);
    }

    // ---------- 本文の部品（T1） ----------

    protected static JsonObject Total(string amount, string unit) => new() { ["amount"] = amount, ["unit"] = unit };

    /// <summary>行に投与総量を足す（行を書き換えて返す）。</summary>
    protected static JsonObject WithTotal(JsonObject line, string amount, string unit)
    {
        line["total"] = Total(amount, unit);
        return line;
    }

    /// <summary>インスリンの行：時点ごとの量（朝6・昼4・夕8単位、製剤量）、毎食直前、28日。total が null なら投与総量のない行。</summary>
    protected static JsonObject InsulinLine(MasterIds m, int lineNo = 1, string? totalAmount = "3", string totalUnit = "kit", Guid? drugRelease = null, Guid? usageRelease = null)
    {
        var line = Line(m, lineNo, Insulin, PerTiming("unit", "product", ("morning", "6"), ("noon", "4"), ("evening", "8")), BeforeMeals, "28",
            drugRelease: drugRelease, usageRelease: usageRelease);
        return totalAmount is null ? line : WithTotal(line, totalAmount, totalUnit);
    }

    /// <summary>軟膏の行：1回 2.5g、1日2回 患部に塗布、14日。</summary>
    protected static JsonObject OintmentLine(MasterIds m, int lineNo = 1, string? totalAmount = "50", string totalUnit = "g")
    {
        var line = Line(m, lineNo, Ointment, Uniform("2.5", "g"), Apply, "14");
        return totalAmount is null ? line : WithTotal(line, totalAmount, totalUnit);
    }

    /// <summary>貼付剤の行：1回1枚、1日1回 朝食後、14日。</summary>
    protected static JsonObject PatchLine(MasterIds m, int lineNo = 1, string? totalAmount = "14", string totalUnit = "sheet")
    {
        var line = Line(m, lineNo, Patch, Uniform("1", "sheet"), Qd, "14");
        return totalAmount is null ? line : WithTotal(line, totalAmount, totalUnit);
    }

    // ---------- 準備 ----------

    /// <summary>1人の患者の受付と、投与総量の単位を持つ試験のマスタ（今の版）を用意する。</summary>
    protected async Task<(Setup S, MasterIds M, string PatientId, string EncounterId)> OneTotalEncounterAsync(bool withTotalUnits = true)
    {
        var s = await SetUpReceptionAsync();
        var m = await SeedTotalMastersAsync(s.Tenant, withTotalUnits: withTotalUnits);
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var encounterId = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        return (s, m, patient.Id, encounterId);
    }

    /// <summary>空の下書き（版1、行なし）を作る。</summary>
    protected static async Task<(string Rx, int Revision)> EmptyRxAsync(Setup s, string patientId, string encounterId) =>
        await CreateRxOkAsync(s.Physician, encounterId, patientId);

    /// <summary>保存して確定し、版の ID を返す（どこかで落ちたら本文つきで落とす）。</summary>
    protected static async Task<(string Rx, string VersionId)> FinalizedWithAsync(Setup s, string patientId, string encounterId, params JsonObject[] lines)
    {
        var (rx, revision) = await EmptyRxAsync(s, patientId, encounterId);
        var saved = await SaveRxAsync(s.Physician, rx, RxSaveBody(patientId, encounterId, revision, lines));
        Assert.True(saved.StatusCode == HttpStatusCode.OK, $"保存が {(int)saved.StatusCode}: {await saved.Content.ReadAsStringAsync(Ct)}");
        var finalize = await FinalizeRxAsync(s.Physician, rx, patientId, encounterId, (int)(await JsonOf(saved))!["revision"]!);
        Assert.True(finalize.StatusCode == HttpStatusCode.OK, $"確定が {(int)finalize.StatusCode}: {await finalize.Content.ReadAsStringAsync(Ct)}");
        return (rx, (string)(await JsonOf(finalize))!["versionId"]!);
    }

    // ---------- 読み ----------

    /// <summary>行の total（T1）。ない（null か項目がない）なら null。</summary>
    protected static JsonNode? TotalOf(JsonNode line) => line["total"] is JsonObject o ? o : null;

    /// <summary>行の投与総量の (数, 単位, 表示名)。表示名がなければ null。</summary>
    protected static (decimal Amount, string? Unit, string? Label) TotalValues(JsonNode line)
    {
        var total = TotalOf(line) ?? throw new Xunit.Sdk.XunitException($"行に投与総量がない：{line.ToJsonString()}");
        return (Dec(total["amount"]), (string?)total["unit"], (string?)total["unitLabel"]);
    }

    /// <summary>DB の行の投与総量の3つの列（管理用の接続）。content と行の番号で引く。NULL は "-"。</summary>
    protected async Task<string> TotalColumnsAsync(Guid contentId, int lineNo) =>
        (string?)await ScalarAdminAsync("""
            SELECT coalesce(total_amount::text, '-') || '|' || coalesce(total_unit, '-') || '|' || coalesce(total_unit_decimals::text, '-')
            FROM orders.prescription_line WHERE content_id = @c AND line_no = @n
            """, ("c", contentId), ("n", (short)lineNo)) ?? throw new Xunit.Sdk.XunitException("行がない");

    /// <summary>版の中身の ID。</summary>
    protected async Task<Guid> VersionContentIdAsync(string versionId) =>
        (Guid)(await ScalarAdminAsync("SELECT content_id FROM orders.prescription_version WHERE id = @v", ("v", Guid.Parse(versionId))))!;

    /// <summary>
    /// 本文の中から、行の番号（名前に "line" を含む整数の項目）と理由の符号 <paramref name="code"/>（どこかの文字列の値、または文字列の配列の要素）を
    /// 同じオブジェクトに持つものを探し、その行の番号の集まりを返す（T3）。オブジェクトの入れ子も見る。
    /// </summary>
    protected static int[] LinesFlagged(JsonNode? body, string code)
    {
        var result = new SortedSet<int>();
        void Walk(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject o:
                    var numbers = o.Where(p => p.Key.Contains("line", StringComparison.OrdinalIgnoreCase) && p.Value is JsonValue v && v.TryGetValue<int>(out _))
                        .Select(p => p.Value!.GetValue<int>()).ToList();
                    var hasCode = o.Any(p => p.Value is JsonValue v && v.TryGetValue<string>(out var t) && t == code
                        || p.Value is JsonArray a && a.Any(x => x is JsonValue xv && xv.TryGetValue<string>(out var xt) && xt == code));
                    if (hasCode) foreach (var n in numbers) result.Add(n);
                    foreach (var (_, child) in o) Walk(child);
                    break;
                case JsonArray a:
                    foreach (var child in a) Walk(child);
                    break;
            }
        }

        Walk(body);
        return [.. result];
    }

    /// <summary>400 の errors のうち、投与総量の項目（field が total で始まる）の符号の一覧（T2）。</summary>
    protected static async Task<List<(int? LineNo, string Code, int? AllowedDecimals)>> TotalErrorsOf(HttpResponseMessage response) =>
        [.. (await ErrorsOf(response)).Where(e => e.Field is not null && (e.Field == "total" || e.Field.StartsWith("total.", StringComparison.Ordinal)))
            .Select(e => (e.LineNo, e.Code, e.AllowedDecimals))];

    protected Task<long> CountLinesAsync(TestTenant tenant) =>
        CountAsync("SELECT count(*) FROM orders.prescription_line WHERE tenant_id = @t", ("t", tenant.Id));

    protected static string Invariant(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}
