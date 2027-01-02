using System.Data.Common;
using System.Globalization;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Orders;

// マスタの行の型（docs/specs/order-master-loading.md、#1668）。ファイル（JSON）からと DB の版からの両方を、この型にそろえて読む。
// 種まき・取り込み・運用者の読み込みが同じ読み方（FromJson）と同じ書き方（InsertAsync）を使う：読み方が変わると、同じ要約値から違う行ができる（4.4節）。

/// <summary>量に使える単位。<paramref name="Substance"/> は製剤量か成分量か。</summary>
internal sealed record MasterUnit(DoseUnitCode Code, string Label, DoseSubstance Substance, short Decimals);

/// <summary>投与総量の単位（prescription-slips.md 5.2。注射・外用の薬だけ）。量の単位と取り違えないように型を分ける。</summary>
internal sealed record MasterTotalUnit(TotalUnitCode Code, string Label, short Decimals);

/// <summary>医薬品の1件。</summary>
internal sealed record MasterDrug(
    string Code, string Name, string NameKana, DoseUnitCode ProductUnit, DrugStrength? Strength, string Route, bool Available, string? ClaimCode,
    IReadOnlyList<MasterUnit> Units, IReadOnlyList<MasterTotalUnit> TotalUnits)
{
    /// <summary>単位の表示名（量の単位にあれば。なければ符号）。</summary>
    public string LabelOf(DoseUnitCode unit) => Units.FirstOrDefault(u => u.Code == unit)?.Label ?? unit.Value;
}

/// <summary>用法の1件。</summary>
internal sealed record MasterUsage(string Code, string Name, IReadOnlyList<string> Timings, short? TimesPerDay, string DurationKind, bool Available);

/// <summary>病名の1件。</summary>
internal sealed record MasterDisease(string Code, string Name, string NameKana, string ClaimCode, bool Available);

/// <summary>修飾語の1件。</summary>
internal sealed record MasterModifier(string Code, string Name, string NameKana, string Position, string ClaimCode, bool Available);

/// <summary>検査の1件。</summary>
internal sealed record MasterLabTest(string Code, string Name, string NameKana, string Specimen, bool Available, string? ClaimCode);

/// <summary>1つのファイル、または1つの版の中身。ない種類は空。</summary>
internal sealed record MasterContent(
    IReadOnlyList<MasterDrug> Drugs, IReadOnlyList<MasterUsage> Usages, IReadOnlyList<MasterDisease> Diseases,
    IReadOnlyList<MasterModifier> Modifiers, IReadOnlyList<MasterLabTest> LabTests)
{
    public static readonly MasterContent Empty = new([], [], [], [], []);
}

/// <summary>マスタの行の読み方と書き方。</summary>
internal static class OrderMasterItems
{
    /// <summary>1回に送る行の数。大きな版を1つの文で送って、片方の端の記憶を使い切らないようにする。</summary>
    private const int ChunkSize = 10_000;

    /// <summary>1つの文の待ちの上限（秒）。数万件の版を、既定の30秒で打ち切らない（lessons の PR #1338・#1676）。</summary>
    private const int CommandTimeoutSeconds = 600;

    // ======================= ファイルから =======================

    /// <summary>ファイルの中の1つの版（<see cref="OrdersModule.MasterReleasesOf"/> の種類と中身）を型にする。形の合わない値は、値を出さずに例外にする。</summary>
    public static MasterContent FromJson(string kind, JsonNode items) => kind switch
    {
        "drug" => MasterContent.Empty with { Drugs = Map(items.AsArray(), DrugOf) },
        "usage" => MasterContent.Empty with { Usages = Map(items.AsArray(), UsageOf) },
        "disease" => MasterContent.Empty with { Diseases = Map(items["diseases"]!.AsArray(), DiseaseOf), Modifiers = Map(items["modifiers"]!.AsArray(), ModifierOf) },
        "lab" => MasterContent.Empty with { LabTests = Map(items.AsArray(), LabTestOf) },
        _ => throw new InvalidOperationException("マスタの種類が正しくありません。"),
    };

    private static List<T> Map<T>(JsonArray items, Func<JsonNode, T> read) => [.. items.Select(i => read(i!))];

    private static MasterDrug DrugOf(JsonNode item)
    {
        var strength = item["strength"];
        return new MasterDrug(
            (string)item["code"]!, (string)item["name"]!, (string)item["nameKana"]!, DoseUnit((string)item["productUnit"]!),
            strength is null ? null : new DrugStrength(decimal.Parse((string)strength["amount"]!, CultureInfo.InvariantCulture), DoseUnit((string)strength["unit"]!)),
            (string)item["route"]!, (bool)item["available"]!,
            (string?)item["claimCode"], // 請求用コード（billing-medical-data.md 4.5。ない版は NULL）
            Map(item["units"]!.AsArray(), u => new MasterUnit(DoseUnit((string)u["code"]!), (string)u["label"]!, Substance((string)u["substance"]!), (short)(int)u["decimals"]!)),
            Map(item["totalUnits"]?.AsArray() ?? [], u => new MasterTotalUnit(TotalUnit((string)u["code"]!), (string)u["label"]!, (short)(int)u["decimals"]!)));
    }

    private static MasterUsage UsageOf(JsonNode item) => new(
        (string)item["code"]!, (string)item["name"]!, Map(item["timings"]!.AsArray(), t => (string)t!),
        item["timesPerDay"] is null ? null : (short)(int)item["timesPerDay"]!, (string)item["durationKind"]!, (bool)item["available"]!);

    /// <summary>傷病名コード（7桁）の書式と、未コード化の符号 0000999 と重ならないことは、値の型で確かめる（DB の CHECK も拒む。diseases.md 5.2節）。</summary>
    private static MasterDisease DiseaseOf(JsonNode item)
    {
        if (!DiseaseClaimCode.TryParse((string?)item["claimCode"], out var claimCode) || claimCode == DiseaseClaimCode.Uncoded)
        {
            throw new InvalidOperationException("病名のマスタの傷病名コードが7桁の数字でないか、未コード化の符号と重なっています。");
        }

        return new MasterDisease((string)item["code"]!, (string)item["name"]!, (string)item["nameKana"]!, claimCode.Value, (bool)item["available"]!);
    }

    private static MasterModifier ModifierOf(JsonNode item)
    {
        if (!DiseaseModifierClaimCode.TryParse((string?)item["claimCode"], out var claimCode))
        {
            throw new InvalidOperationException("修飾語のマスタの修飾語コードが4桁の数字ではありません。");
        }

        return new MasterModifier((string)item["code"]!, (string)item["name"]!, (string)item["nameKana"]!, (string)item["position"]!, claimCode.Value, (bool)item["available"]!);
    }

    /// <summary>符号の書式（ZL と4桁）と請求用コード（9桁。ない版は NULL）は、値の型で確かめる（DB の CHECK も拒む。lab-orders-and-nutrition-requests.md 5.2節）。</summary>
    private static MasterLabTest LabTestOf(JsonNode item)
    {
        if (!LabTestCode.TryParse((string?)item["code"], out var code))
        {
            throw new InvalidOperationException("検査のマスタの符号が ZL と4桁の数字ではありません。");
        }

        var claimText = (string?)item["claimCode"];
        if (claimText is not null && !LabTestClaimCode.TryParse(claimText, out _))
        {
            throw new InvalidOperationException("検査のマスタの請求用コードが9桁の数字ではありません。");
        }

        return new MasterLabTest(code.Value, (string)item["name"]!, (string)item["nameKana"]!, (string)item["specimen"]!, (bool)item["available"]!, claimText);
    }

    private static DoseUnitCode DoseUnit(string text) =>
        DoseUnitCode.TryParse(text, out var code) ? code : throw new InvalidOperationException("マスタの単位の符号の形が正しくありません。");

    private static TotalUnitCode TotalUnit(string text) =>
        TotalUnitCode.TryParse(text, out var code) ? code : throw new InvalidOperationException("マスタの投与総量の単位の符号の形が正しくありません。");

    private static DoseSubstance Substance(string text) =>
        DoseCodes.TryParseSubstance(text, out var substance) ? substance : throw new InvalidOperationException("マスタの単位の基準が正しくありません。");

    // ======================= DB へ（まとめて入れる。6.1節） =======================

    /// <summary>
    /// 1つの版の中身を、開いているトランザクションの中で入れる（コミットしない）。行単位のセキュリティの効く表には COPY で入れられないので、
    /// 配列を渡して unnest で行にする。表の制約（外部キー・CHECK）は、1行ずつ入れたときと同じに効く。
    /// </summary>
    public static async Task InsertAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, TenantId tenant, Guid releaseId, MasterContent content, CancellationToken ct)
    {
        async Task Exec<T>(string sql, IReadOnlyList<T> rows, Func<T[], (string Name, object? Value)[]> columns)
        {
            foreach (var chunk in rows.Chunk(ChunkSize))
            {
                await using var batch = PrescriptionStore.Batch(connection, transaction, sql, [("t", tenant.Value), ("r", releaseId), .. columns(chunk)]);
                batch.Timeout = CommandTimeoutSeconds;
                await batch.ExecuteNonQueryAsync(ct);
            }
        }

        await Exec("""
            INSERT INTO orders.drug (tenant_id, release_id, release_kind, code, name, name_kana, product_unit, strength_amount, strength_unit, route, available, claim_code)
            SELECT @t, @r, 'drug', * FROM unnest(@c, @n, @k, @pu, @sa, @su, @route, @av, @claim)
            """, content.Drugs, d =>
            [
                ("c", Column(d, x => x.Code)), ("n", Column(d, x => x.Name)), ("k", Column(d, x => x.NameKana)), ("pu", Column(d, x => x.ProductUnit.Value)),
                ("sa", Column(d, x => x.Strength?.Amount)), ("su", Column(d, x => x.Strength?.Unit.Value)), ("route", Column(d, x => x.Route)),
                ("av", Column(d, x => x.Available)), ("claim", Column(d, x => x.ClaimCode)),
            ]);
        await Exec("""
            INSERT INTO orders.drug_unit (tenant_id, release_id, drug_code, unit_code, unit_label, substance, decimals)
            SELECT @t, @r, * FROM unnest(@c, @u, @l, @s, @d)
            """, [.. content.Drugs.SelectMany(d => d.Units.Select(u => (Drug: d.Code, Unit: u)))], u =>
            [
                ("c", Column(u, x => x.Drug)), ("u", Column(u, x => x.Unit.Code.Value)), ("l", Column(u, x => x.Unit.Label)),
                ("s", Column(u, x => DoseCodes.Of(x.Unit.Substance))), ("d", Column(u, x => x.Unit.Decimals)),
            ]);

        // 投与総量に使える単位（prescription-slips.md 5.2。注射・外用の薬だけが持つ。要らない薬では書かない）
        await Exec("""
            INSERT INTO orders.drug_total_unit (tenant_id, release_id, drug_code, unit_code, unit_label, decimals)
            SELECT @t, @r, * FROM unnest(@c, @u, @l, @d)
            """, [.. content.Drugs.SelectMany(d => d.TotalUnits.Select(u => (Drug: d.Code, Unit: u)))], u =>
            [
                ("c", Column(u, x => x.Drug)), ("u", Column(u, x => x.Unit.Code.Value)), ("l", Column(u, x => x.Unit.Label)), ("d", Column(u, x => x.Unit.Decimals)),
            ]);

        // 時点は行ごとの並びなので、つないだ文字で渡して分ける（時点の符号にカンマは入らない。空の文字は空の並びになる）
        await Exec("""
            INSERT INTO orders.usage (tenant_id, release_id, release_kind, code, name, timings, times_per_day, duration_kind, available)
            SELECT @t, @r, 'usage', v.code, v.name, string_to_array(v.timings, ','), v.times, v.duration, v.available
            FROM unnest(@c, @n, @tm, @x, @k, @av) AS v(code, name, timings, times, duration, available)
            """, content.Usages, u =>
            [
                ("c", Column(u, x => x.Code)), ("n", Column(u, x => x.Name)), ("tm", Column(u, x => string.Join(',', x.Timings))), ("x", Column(u, x => x.TimesPerDay)),
                ("k", Column(u, x => x.DurationKind)), ("av", Column(u, x => x.Available)),
            ]);
        await Exec("""
            INSERT INTO orders.disease_master (tenant_id, release_id, release_kind, code, name, name_kana, claim_code, available)
            SELECT @t, @r, 'disease', * FROM unnest(@c, @n, @k, @cc, @av)
            """, content.Diseases, d =>
            [
                ("c", Column(d, x => x.Code)), ("n", Column(d, x => x.Name)), ("k", Column(d, x => x.NameKana)), ("cc", Column(d, x => x.ClaimCode)), ("av", Column(d, x => x.Available)),
            ]);
        await Exec("""
            INSERT INTO orders.disease_modifier_master (tenant_id, release_id, release_kind, code, name, name_kana, position, claim_code, available)
            SELECT @t, @r, 'disease', * FROM unnest(@c, @n, @k, @p, @cc, @av)
            """, content.Modifiers, m =>
            [
                ("c", Column(m, x => x.Code)), ("n", Column(m, x => x.Name)), ("k", Column(m, x => x.NameKana)), ("p", Column(m, x => x.Position)),
                ("cc", Column(m, x => x.ClaimCode)), ("av", Column(m, x => x.Available)),
            ]);
        await Exec("""
            INSERT INTO orders.lab_test (tenant_id, release_id, release_kind, code, name, name_kana, specimen, available, claim_code)
            SELECT @t, @r, 'lab', * FROM unnest(@c, @n, @k, @sp, @av, @claim)
            """, content.LabTests, l =>
            [
                ("c", Column(l, x => x.Code)), ("n", Column(l, x => x.Name)), ("k", Column(l, x => x.NameKana)), ("sp", Column(l, x => x.Specimen)),
                ("av", Column(l, x => x.Available)), ("claim", Column(l, x => x.ClaimCode)),
            ]);
    }

    private static TValue[] Column<TRow, TValue>(TRow[] rows, Func<TRow, TValue> value) => Array.ConvertAll(rows, r => value(r));

    // ======================= DB の版から =======================

    /// <summary>読み込んである版の中身を、開いているトランザクションの中で読む。並びは符号の順（大文字・小文字を区別する）。</summary>
    public static async Task<MasterContent> FromDatabaseAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, TenantId tenant, Guid releaseId, CancellationToken ct)
    {
        async Task<List<T>> Query<T>(string sql, Func<DbDataReader, T> map)
        {
            await using var batch = PrescriptionStore.Batch(connection, transaction, sql, [("t", tenant.Value), ("r", releaseId)]);
            batch.Timeout = CommandTimeoutSeconds;
            await using var reader = await batch.ExecuteReaderAsync(ct);
            var rows = new List<T>();
            while (await reader.ReadAsync(ct))
            {
                rows.Add(map(reader));
            }

            return rows;
        }

        static string? Text(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

        var units = (await Query("""
            SELECT drug_code, unit_code, unit_label, substance, decimals FROM orders.drug_unit WHERE tenant_id = @t AND release_id = @r
            ORDER BY drug_code COLLATE "C", unit_code COLLATE "C"
            """, r => (Drug: r.GetString(0), Unit: new MasterUnit(DoseUnit(r.GetString(1)), r.GetString(2), Substance(r.GetString(3)), r.GetInt16(4)))))
            .ToLookup(u => u.Drug, u => u.Unit, StringComparer.Ordinal);
        var totalUnits = (await Query("""
            SELECT drug_code, unit_code, unit_label, decimals FROM orders.drug_total_unit WHERE tenant_id = @t AND release_id = @r
            ORDER BY drug_code COLLATE "C", unit_code COLLATE "C"
            """, r => (Drug: r.GetString(0), Unit: new MasterTotalUnit(TotalUnit(r.GetString(1)), r.GetString(2), r.GetInt16(3)))))
            .ToLookup(u => u.Drug, u => u.Unit, StringComparer.Ordinal);
        var drugs = await Query("""
            SELECT code, name, name_kana, product_unit, strength_amount, strength_unit, route, available, claim_code FROM orders.drug
            WHERE tenant_id = @t AND release_id = @r ORDER BY code COLLATE "C"
            """, r => new MasterDrug(
                r.GetString(0), r.GetString(1), r.GetString(2), DoseUnit(r.GetString(3)),
                r.IsDBNull(4) ? null : new DrugStrength(r.GetDecimal(4), DoseUnit(r.GetString(5))), r.GetString(6), r.GetBoolean(7), Text(r, 8),
                [.. units[r.GetString(0)]], [.. totalUnits[r.GetString(0)]]));
        var usages = await Query("""
            SELECT code, name, timings, times_per_day, duration_kind, available FROM orders.usage WHERE tenant_id = @t AND release_id = @r ORDER BY code COLLATE "C"
            """, r => new MasterUsage(r.GetString(0), r.GetString(1), r.GetFieldValue<string[]>(2), r.IsDBNull(3) ? null : r.GetInt16(3), r.GetString(4), r.GetBoolean(5)));
        var diseases = await Query("""
            SELECT code, name, name_kana, claim_code, available FROM orders.disease_master WHERE tenant_id = @t AND release_id = @r ORDER BY code COLLATE "C"
            """, r => new MasterDisease(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetBoolean(4)));
        var modifiers = await Query("""
            SELECT code, name, name_kana, position, claim_code, available FROM orders.disease_modifier_master WHERE tenant_id = @t AND release_id = @r ORDER BY code COLLATE "C"
            """, r => new MasterModifier(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetBoolean(5)));
        var labTests = await Query("""
            SELECT code, name, name_kana, specimen, available, claim_code FROM orders.lab_test WHERE tenant_id = @t AND release_id = @r ORDER BY code COLLATE "C"
            """, r => new MasterLabTest(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetBoolean(4), Text(r, 5)));
        return new MasterContent(drugs, usages, diseases, modifiers, labTests);
    }
}
