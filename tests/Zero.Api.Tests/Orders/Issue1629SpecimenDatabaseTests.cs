using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1629（リスクA）の受入試験：採取・無効・取り違えの3つの表の DB の守り（SC-5。設計メモ 3.2〜3.4。番号の表は <see cref="Issue1629OrderNumberDatabaseTests"/>）。実装より先に qa が書いた。
/// API が作った本物の行を写し、1列だけを変えて実行用の接続で入れる。どの場面にも、通る行を対照に置く。
/// SQLSTATE：CHECK 23514、外部キー 23503、一意・主キー 23505、非NULL 23502、権限と行単位のセキュリティ 42501、追記だけの表のトリガー ZR005。
/// 採取の BEFORE INSERT のトリガー（3.2）の SQLSTATE は設計メモにないので、ほかの理由（権限・型・外部キー・一意・非NULL）でない拒みであることだけを見る。
/// </summary>
[Trait("Issue", "1629")]
[Trait("Req", "REQ-411-1")]
[Trait("Status", "Pending")]
public sealed class Issue1629SpecimenDatabaseTests : Issue1629SpecimenTestBase
{
    private const string Check = "23514";
    private const string ForeignKey = "23503";
    private const string Unique = "23505";
    private const string NotNull = "23502";
    private const string Privilege = "42501";
    private const string AppendOnly = "ZR005";
    private const string Collection = "lab_specimen_collection";
    private const string Void = "lab_specimen_collection_void";
    private const string Mixup = "lab_order_specimen_mixup";

    private static async Task<string?> StateAsync(string connectionString, Guid tenant, params (string Sql, JsonObject? Row)[] steps)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await IsolationDb.BeginForAsync(connection, tenant.ToString());
        try
        {
            foreach (var (sql, row) in steps)
                await IsolationDb.ExecAsync(connection, sql, tx, row is null ? [] : [("j", row.ToJsonString())]);
            await IsolationDb.ExecAsync(connection, "SET CONSTRAINTS ALL IMMEDIATE", tx); // 遅らせた制約があっても、ここで当てる
            return null;
        }
        catch (PostgresException e)
        {
            return e.SqlState;
        }
        finally
        {
            await tx.RollbackAsync(Ct);
        }
    }

    private static (string, JsonObject?) Insert(string table, JsonObject row) => ($"INSERT INTO orders.{table} SELECT * FROM jsonb_populate_record(NULL::orders.{table}, @j::jsonb)", row);

    private Task<string?> AppAsync(ScCtx x, params (string, JsonObject?)[] steps) => StateAsync(Root.Database.ConnectionString, x.S.Tenant.Id, steps);

    private async Task<JsonObject> RowAsync(string table, string where, string id) =>
        JsonNode.Parse((string)(await ScalarAdminAsync($"SELECT to_jsonb(r)::text FROM orders.{table} r WHERE {where} = @i", ("i", Guid.Parse(id))))!)!.AsObject();

    /// <summary>row の列を changes で差し替えた写し。設計メモにない列の名前は、試験の書き誤りとして落とす。</summary>
    private static JsonObject Copy(JsonObject row, params (string Column, object? Value)[] changes)
    {
        var next = (JsonObject)row.DeepClone();
        foreach (var (column, value) in changes)
        {
            Assert.True(next.ContainsKey(column), $"列 {column} がない（設計メモ 3節）");
            next[column] = value is null ? null : JsonValue.Create(value);
        }

        return next;
    }

    private static string NewId() => Guid.NewGuid().ToString();

    private static void AssertRefusedByTrigger(string? state) =>
        Assert.True(state is not null and not (ForeignKey or Unique or NotNull or Privilege) && !state.StartsWith("42", StringComparison.Ordinal) && !state.StartsWith("22", StringComparison.Ordinal),
            $"トリガーの拒みでない：{state ?? "通った"}");

    [Fact]
    [Trait("Hazard", "HZ-001")]
    public async Task SC5_the_database_refuses_collections_for_another_patient_out_of_sequence_or_of_a_cancelled_order()
    {
        var x = await ScSetupAsync();
        var other = await ScSetupAsync("kakuu-02", "架空第二クリニック");
        var first = await CollectOneAsync(x.Nurse, x.O1);
        var row = await RowAsync(Collection, "id", first);
        // 2回目の採取の形。1回目がまだ生きているので、そのままでは入らない
        var second = Copy(row, ("id", NewId()), ("attempt_no", 2), ("request_id", NewId()));
        AssertRefusedByTrigger(await AppAsync(x, Insert(Collection, second)));
        var voidRow = new JsonObject
        {
            ["tenant_id"] = x.S.Tenant.Id.ToString(), ["collection_id"] = first, ["lab_order_id"] = x.O1.Id, ["patient_id"] = x.P1, ["cause"] = "unusable", ["mixup_id"] = null,
            ["reason"] = "架空の理由", ["request_id"] = NewId(), ["voided_by"] = x.NurseStaff.StaffId.ToString(), ["voided_at"] = "2027-01-02T09:00:00+09:00",
        };
        Assert.Null(await AppAsync(x, Insert(Void, voidRow), Insert(Collection, second))); // 対照：無効にした後の2回目は通る
        AssertRefusedByTrigger(await AppAsync(x, Insert(Void, voidRow), Insert(Collection, Copy(second, ("attempt_no", 3))))); // 番号が続かない

        // 尿の1回目（対照）と、そこから1列だけを変えたもの
        var urine = Copy(row, ("id", NewId()), ("specimen", UrineSpecimen), ("request_id", NewId()));
        Assert.Null(await AppAsync(x, Insert(Collection, urine)));
        Assert.Equal(ForeignKey, await AppAsync(x, Insert(Collection, Copy(urine, ("patient_id", x.P2))))); // 指示の患者と違う
        Assert.Equal(ForeignKey, await AppAsync(x, Insert(Collection, Copy(urine, ("patient_id", NewId())))));
        var refusedOrder = await AppAsync(x, Insert(Collection, Copy(urine, ("lab_order_id", other.O1.Id), ("patient_id", other.P1))));
        Assert.NotNull(refusedOrder); // 別の医療機関の指示（外部キーかトリガー）
        Assert.Equal(Privilege, await AppAsync(x, Insert(Collection, Copy(urine, ("tenant_id", other.S.Tenant.Id.ToString()), ("lab_order_id", other.O1.Id), ("patient_id", other.P1)))));
        AssertRefusedByTrigger(await AppAsync(x, Insert(Collection, Copy(urine, ("attempt_no", 2))))); // 1回目がない
        Assert.Equal(Check, await AppAsync(x, Insert(Collection, Copy(urine, ("specimen", "serum")))));
        Assert.NotNull(await AppAsync(x, Insert(Collection, Copy(urine, ("attempt_no", 0)))));
        foreach (var column in new[] { "tenant_id", "id", "lab_order_id", "patient_id", "specimen", "attempt_no", "encounter_id", "collected_by", "collected_at", "request_id" })
            Assert.True(await AppAsync(x, Insert(Collection, Copy(urine, (column, null)))) is not null, $"{column} が NULL で通る");
        // 同じ要求の2行目（同じ検体。二重に送った）。別の検体なら、1回の要求で入る
        Assert.Null(await AppAsync(x, Insert(Collection, Copy(urine, ("request_id", (string)row["request_id"]!)))));
        Assert.Equal(Unique, await AppAsync(x, Insert(Void, voidRow), Insert(Collection, Copy(second, ("request_id", (string)row["request_id"]!)))));

        // 下書き（確定した版がない）と、取消した指示
        var (draft, _) = await CreateLabOkAsync(x.Doctor, x.E1, x.P1);
        AssertRefusedByTrigger(await AppAsync(x, Insert(Collection, Copy(urine, ("lab_order_id", draft)))));
        Assert.Equal(System.Net.HttpStatusCode.OK, (await CancelLabAsync(x.Doctor, x.O1.Id, x.P1, x.E1, x.O1.Version)).StatusCode);
        AssertRefusedByTrigger(await AppAsync(x, Insert(Collection, urine)));
    }

    [Fact]
    [Trait("Hazard", "HZ-001")]
    public async Task SC5_the_database_refuses_voids_and_mixups_pointing_at_another_collection_and_mixup_voids_without_a_mixup_row()
    {
        var x = await ScSetupAsync();
        // 手本：1回目は「取り違え」（無効の行が付く）、2回目は「使えない」で無効。どちらも API で作る
        var blood = await CollectOneAsync(x.Nurse, x.O1);
        var urine = await CollectOneAsync(x.Nurse, x.O1, UrineSpecimen);
        var theirs = await CollectOneAsync(x.Nurse, x.O2);
        var sibling = await OrderAsync(x, x.P1, x.E1);
        var siblings = await CollectOneAsync(x.Nurse, sibling);
        var model = await CollectOneAsync(x.Nurse, x.O2, UrineSpecimen);
        await MixupOkAsync(x.Nurse, x.O2, UrineSpecimen, model);
        var mixupModel = Copy(await RowAsync(Mixup, "collection_id", model), ("id", NewId()), ("lab_order_id", x.O1.Id), ("patient_id", x.P1), ("specimen", Blood), ("collection_id", blood), ("request_id", NewId()));
        var mixupVoid = Copy(await RowAsync(Void, "collection_id", model), ("collection_id", blood), ("lab_order_id", x.O1.Id), ("patient_id", x.P1), ("mixup_id", (string)mixupModel["id"]!));
        var plain = Copy(mixupVoid, ("cause", "unusable"), ("mixup_id", null), ("reason", "架空の理由"), ("request_id", NewId()));

        // 対照
        Assert.Null(await AppAsync(x, Insert(Mixup, mixupModel), Insert(Void, mixupVoid)));
        Assert.Null(await AppAsync(x, Insert(Void, plain)));
        Assert.Null(await AppAsync(x, Insert(Mixup, Copy(mixupModel, ("collection_id", null)))));
        Assert.Null(await AppAsync(x, Insert(Void, plain), Insert(Mixup, mixupModel))); // 別の区分で無効にした後の取り違え

        // 取り違え：別の患者・別の指示・別の検体の採取を指す、指示と患者がずれる
        foreach (var wrong in new[]
                 {
                     Copy(mixupModel, ("collection_id", theirs)), Copy(mixupModel, ("collection_id", siblings)), Copy(mixupModel, ("collection_id", urine)), Copy(mixupModel, ("collection_id", NewId())),
                     Copy(mixupModel, ("specimen", UrineSpecimen)), Copy(mixupModel, ("patient_id", x.P2)),
                     Copy(mixupModel, ("collection_id", null), ("patient_id", x.P2)), // NULL で外部キーを外しても、指示と患者は照らされる
                 })
            Assert.Equal(ForeignKey, await AppAsync(x, Insert(Mixup, wrong)));
        Assert.Equal(Check, await AppAsync(x, Insert(Mixup, Copy(mixupModel, ("collection_id", null), ("specimen", "serum")))));
        foreach (var reason in new[] { "", " 　 ", new string('あ', 501) }) Assert.Equal(Check, await AppAsync(x, Insert(Mixup, Copy(mixupModel, ("reason", reason)))));
        foreach (var column in new[] { "tenant_id", "id", "lab_order_id", "patient_id", "specimen", "reason", "reported_by", "reported_at", "request_id" })
            Assert.True(await AppAsync(x, Insert(Mixup, Copy(mixupModel, (column, null)))) is not null, $"取り違えの {column} が NULL で通る");
        // 同じ採取への2行目と、「採取の記録なし」（NULL）への2行目
        foreach (var target in new[] { blood, null })
        {
            var one = Copy(mixupModel, ("collection_id", target));
            Assert.Equal(Unique, await AppAsync(x, Insert(Mixup, one), Insert(Mixup, Copy(one, ("id", NewId()), ("request_id", NewId())))));
        }

        // 無効：取り違えの行がない・別の採取の取り違えを指す・区分と取り違えの組が合わない（NULL にした行でも CHECK が当たる）
        Assert.Equal(ForeignKey, await AppAsync(x, Insert(Void, mixupVoid)));
        Assert.Equal(ForeignKey, await AppAsync(x, Insert(Mixup, Copy(mixupModel, ("collection_id", null))), Insert(Void, mixupVoid)));
        foreach (var wrong in new[]
                 {
                     Copy(mixupVoid, ("mixup_id", null)), Copy(mixupVoid, ("mixup_id", null), ("reason", "架空の理由"), ("request_id", NewId())), Copy(mixupVoid, ("cause", "unusable")),
                     Copy(mixupVoid, ("reason", "架空の理由")), Copy(mixupVoid, ("request_id", NewId())), Copy(plain, ("reason", null)), Copy(plain, ("request_id", null)),
                     Copy(plain, ("cause", "other")), Copy(plain, ("reason", " 　 ")), Copy(plain, ("reason", "")), Copy(plain, ("reason", new string('あ', 501))),
                 })
            Assert.Equal(Check, await AppAsync(x, Insert(Mixup, mixupModel), Insert(Void, wrong)));
        foreach (var wrong in new[] { Copy(plain, ("patient_id", x.P2)), Copy(plain, ("lab_order_id", sibling.Id)), Copy(plain, ("collection_id", NewId())) })
            Assert.Equal(ForeignKey, await AppAsync(x, Insert(Void, wrong)));
        foreach (var column in new[] { "tenant_id", "collection_id", "lab_order_id", "patient_id", "cause", "voided_by", "voided_at" })
            Assert.True(await AppAsync(x, Insert(Void, Copy(plain, (column, null)))) is not null, $"無効の {column} が NULL で通る");
        Assert.Equal(Unique, await AppAsync(x, Insert(Void, plain), Insert(Void, Copy(plain, ("request_id", NewId()))))); // 採取ごとに1行
        Assert.Equal(Unique, await AppAsync(x, Insert(Void, plain), Insert(Void, Copy(plain, ("collection_id", urine))))); // 同じ要求の2行目
    }

    [Fact]
    public async Task SC5_collections_voids_and_mixups_can_be_added_but_never_changed_deleted_or_read_by_another_clinic()
    {
        var x = await ScSetupAsync();
        var other = await ScSetupAsync("kakuu-02", "架空第二クリニック");
        await MixupOkAsync(x.Nurse, x.O1, Blood, await CollectOneAsync(x.Nurse, x.O1));
        foreach (var (table, column) in new[] { (Collection, "collected_at"), (Void, "voided_at"), (Mixup, "reported_at") })
        {
            foreach (var sql in new[] { $"UPDATE orders.{table} SET {column} = now()", $"DELETE FROM orders.{table}", $"TRUNCATE orders.{table} CASCADE" })
            {
                Assert.True(Privilege == await AppAsync(x, (sql, null)), $"アプリの接続が権限で止まらない：{sql}");
                Assert.True(AppendOnly == await StateAsync(Root.Database.OwnerConnectionString, x.S.Tenant.Id, (sql, null)), $"所有者の接続がトリガーで止まらない：{sql}");
            }

            await using var connection = new NpgsqlConnection(Root.Database.ConnectionString);
            await connection.OpenAsync(Ct);
            foreach (var (tenant, expected) in new[] { (x.S.Tenant.Id, 1L), (other.S.Tenant.Id, 0L) })
            {
                await using var tx = await IsolationDb.BeginForAsync(connection, tenant.ToString());
                Assert.Equal(expected, await IsolationDb.ScalarAsync(connection, $"SELECT count(*) FROM orders.{table}", tx));
                await tx.RollbackAsync(Ct);
            }
        }

        Assert.Equal(new ScRows(1, 1, 1), await ScRowsAsync(x));
    }
}
