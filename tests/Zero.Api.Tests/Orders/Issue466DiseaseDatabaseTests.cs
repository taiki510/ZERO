using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 病名の表（orders.disease・disease_content・disease_content_modifier・disease_version とマスタ。docs/specs/diseases.md 5節・11.1 の DZ-02〜DZ-06・DZ-08・DZ-23）の、
/// DB での守りの受入試験（#466、リスクA）。実装より先に qa が書いた。実装の PR（#466）で Status=Pending を外した。
/// 受入条件（#466）：1 病名は患者に属す（中身・版が別の患者・別の病名を指せない）、4 型つきの項目（転帰と転帰日の組、7桁の傷病名コード、マスタにない病名・修飾語は入らない）、
/// 5 版は書き換えず訂正は新しい版（版の連なりは枝分かれしない、アプリの接続に UPDATE・DELETE がない、版が指した中身に修飾語を足せない ZR003）、6 医療機関の分離。
/// 受付と病名の患者の組はスキーマをまたぐ外部キーを張らない（5節）ので、API の試験（DZ-20）と順番の試験（DZ-25）が受け持つ。
/// 起動時の確かめ（DatabaseRoleGuard の7）と関門のファイル（DatabasePrivilegeRules）・その写し（DatabasePrivilegeManifest）・分離の事例（TenantIsolation/OrdersCases）への
/// 表とエンドポイントの追加は、実装の PR で行う（既存の目録の試験が、足さなければ落ちる）。
/// 試験の値の組は、拒まれる条件が1つだけになるように作り、同じ文の正しい形が受け付けられること（AssertAcceptedAsync）も見る。
/// </summary>
public sealed class Issue466DiseaseDatabaseTests : DiseasesTestBase
{
    private const string NotNull = "23502";
    private const string Check = "23514";
    private const string ForeignKey = "23503";
    private const string Unique = "23505";
    private const string Privilege = "42501";
    private const string Sealed = "ZR003";
    private const string MasterImmutable = "ZR002";

    private string App => Root.Database.ConnectionString;

    private string Owner => Root.Database.OwnerConnectionString;

    private static async Task InTransactionAsync(string connectionString, Guid tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task> body)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", tenant.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        try
        {
            await body(connection, tx);
        }
        finally
        {
            await tx.RollbackAsync(Ct); // どの試験も行を残さない
        }
    }

    private static async Task<int> ExecAsync(NpgsqlConnection c, NpgsqlTransaction tx, string sql, IReadOnlyDictionary<string, object?> parameters)
    {
        await using var command = new NpgsqlCommand(sql, c, tx);
        foreach (var (name, value) in parameters)
            if (sql.Contains("@" + name, StringComparison.Ordinal)) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task AssertRejectedAsync(string connectionString, Guid tenant, string sql, IReadOnlyDictionary<string, object?> parameters, string label, params string[] allowed)
    {
        PostgresException? error = null;
        await InTransactionAsync(connectionString, tenant, async (c, tx) =>
        {
            try
            {
                await ExecAsync(c, tx, sql, parameters);
            }
            catch (PostgresException e)
            {
                error = e;
            }
        });
        Assert.True(error is not null, $"拒まれなかった（{label}）：{sql}");
        Assert.True(allowed.Contains(error!.SqlState), $"{label}：SQLSTATE {error.SqlState}（{error.MessageText}）。期待 {string.Join("・", allowed)}");
    }

    private static async Task AssertAcceptedAsync(string connectionString, Guid tenant, string sql, IReadOnlyDictionary<string, object?> parameters, string label) =>
        await InTransactionAsync(connectionString, tenant, async (c, tx) => Assert.True(await ExecAsync(c, tx, sql, parameters) >= 1, label));

    /// <summary>P1 の病名 D1（修飾語つき、版1・版2）と、P1' の病名 D2（版1）。</summary>
    private sealed record Fixture(Setup S, DiseaseMaster M, MasterIds Drugs, Guid P1, Guid E1, Guid P2, Guid E2,
        Guid D1, Guid D1V1, Guid D1V2, Guid D1C1, Guid D2, Guid D2V1, Guid D2C1);

    private async Task<Fixture> FixtureAsync()
    {
        var (s, m, p1, e1, p2, e2) = await TwoDiseasePatientsAsync();
        var drugs = await SeedMastersAsync(s.Tenant);
        var (d1, d1v1) = await AddDiseaseOkAsync(s.Physician, e1, p1, Disease(Coded(m, T2dm), [Mod(m, ModAcute)]));
        var d1v2 = await ChangeDiseaseOkAsync(s.Physician, d1, p1, e1, d1v1, "updated", Disease(Coded(m, T2dm), [Mod(m, ModAcute)], primary: true));
        var (d2, d2v1) = await AddDiseaseOkAsync(s.Physician, e2, p2, Disease(Coded(m, Htn)));
        async Task<Guid> ContentOf(string v) => (Guid)(await ScalarAdminAsync("SELECT content_id FROM orders.disease_version WHERE id = @v", ("v", Guid.Parse(v))))!;
        return new Fixture(s, m, drugs, Guid.Parse(p1), Guid.Parse(e1), Guid.Parse(p2), Guid.Parse(e2),
            Guid.Parse(d1), Guid.Parse(d1v1), Guid.Parse(d1v2), await ContentOf(d1v1), Guid.Parse(d2), Guid.Parse(d2v1), await ContentOf(d2v1));
    }

    /// <summary>中身の行の既定の値（D1・P1、コード化の 2型糖尿病、転帰なし）。差し替えて1つだけ違反させる。</summary>
    private static Dictionary<string, object?> ContentValues(Fixture f, params (string Name, object? Value)[] overrides)
    {
        var values = new Dictionary<string, object?>
        {
            ["t"] = f.S.Tenant.Id, ["d"] = f.D1, ["p"] = f.P1, ["r"] = f.M.Release, ["rk"] = "disease", ["c"] = T2dm, ["n"] = T2dmName,
            ["s"] = new DateOnly(2025, 4, 1), ["o"] = "none", ["oo"] = null, ["mc"] = (short)0, ["by"] = f.S.PhysicianStaff.StaffId,
        };
        foreach (var (name, value) in overrides) values[name] = value;
        return values;
    }

    private const string InsertContent = """
        INSERT INTO orders.disease_content (id, tenant_id, disease_id, patient_id, disease_release_id, disease_release_kind, disease_code, disease_name,
                                            started_on, suspected, is_primary, outcome, outcome_on, modifier_count, created_at, created_by)
        VALUES (gen_random_uuid(), @t, @d, @p, @r, @rk, @c, @n, @s, false, false, @o, @oo, @mc, now(), @by)
        """;

    // ---------- DZ-02：型つきの項目の制約（受入条件4） ----------

    [Fact]
    [Trait("Req", "REQ-401-3")]
    public async Task DZ02_AC4_the_app_role_cannot_store_an_inconsistent_outcome_a_half_null_code_a_code_outside_the_master_or_a_drug_release()
    {
        var f = await FixtureAsync();
        var t = f.S.Tenant.Id;
        await AssertAcceptedAsync(App, t, InsertContent, ContentValues(f), "正しい中身");
        await AssertAcceptedAsync(App, t, InsertContent, ContentValues(f, ("r", null), ("c", null), ("n", "架空の未コード化病名")), "正しい未コード化の中身");
        await AssertAcceptedAsync(App, t, InsertContent, ContentValues(f, ("o", "cured"), ("oo", new DateOnly(2025, 4, 1))), "転帰日 = 開始日");

        var cases = new (string Label, (string, object?)[] Overrides, string[] Allowed)[]
        {
            ("転帰 none で日付あり", [("oo", new DateOnly(2025, 10, 1))], [Check]),
            ("転帰ありで日付なし", [("o", "cured")], [Check]),
            ("転帰日 < 開始日", [("o", "cured"), ("oo", new DateOnly(2025, 3, 31))], [Check]),
            ("知らない転帰", [("o", "recovered"), ("oo", new DateOnly(2025, 10, 1))], [Check]),
            ("版だけ NULL", [("r", null)], [Check]),
            ("符号だけ NULL", [("c", null)], [Check]),
            ("マスタにない符号", [("c", "ZD0000")], [ForeignKey]),
            ("disease_release_kind が drug", [("rk", "drug")], [Check]),
            ("薬のマスタの版を指す", [("r", f.Drugs.DrugRelease)], [ForeignKey]),
            ("名前が空", [("n", "")], [Check]),
            ("名前が201文字", [("n", new string('病', 201))], [Check]),
            ("修飾語の数が21", [("mc", (short)21)], [Check]),
        };
        foreach (var (label, overrides, allowed) in cases)
            await AssertRejectedAsync(App, t, InsertContent, ContentValues(f, overrides), label, allowed);
    }

    [Theory]
    [Trait("Req", "REQ-401")]
    [InlineData("900001", "6桁")]
    [InlineData("90000011", "8桁")]
    [InlineData("900000a", "数字でない")]
    [InlineData("0000999", "未コード化の符号と重なる")]
    public async Task DZ02_AC4_the_disease_master_refuses_a_claim_code_that_is_not_seven_digits_or_is_the_uncoded_code(string claim, string label)
    {
        var f = await FixtureAsync();
        await AssertRejectedAsync(Owner, f.S.Tenant.Id, """
            INSERT INTO orders.disease_master (tenant_id, release_id, release_kind, code, name, name_kana, claim_code, available)
            VALUES (@t, @r, 'disease', 'ZD9999', '架空の病名', 'カクウ', @cc, true)
            """, new Dictionary<string, object?> { ["t"] = f.S.Tenant.Id, ["r"] = f.M.Release, ["cc"] = claim }, label, Check);
    }

    [Fact]
    [Trait("Req", "REQ-401")]
    public async Task DZ02_AC4_modifier_rows_must_point_to_a_modifier_in_the_disease_master_and_the_modifier_master_refuses_bad_claim_codes()
    {
        var f = await FixtureAsync();
        var t = f.S.Tenant.Id;
        const string withModifier = """
            WITH c AS (
              INSERT INTO orders.disease_content (id, tenant_id, disease_id, patient_id, disease_release_id, disease_release_kind, disease_code, disease_name,
                                                  started_on, suspected, is_primary, outcome, outcome_on, modifier_count, created_at, created_by)
              VALUES (gen_random_uuid(), @t, @d, @p, @r, 'disease', @c, @n, DATE '2025-04-01', false, false, 'none', NULL, 1, now(), @by) RETURNING id)
            INSERT INTO orders.disease_content_modifier (tenant_id, content_id, seq, modifier_release_id, modifier_release_kind, modifier_code)
            SELECT @t, c.id, @seq, @mr, @mk, @mcode FROM c
            """;
        Dictionary<string, object?> V(params (string, object?)[] o)
        {
            var v = new Dictionary<string, object?>
            {
                ["t"] = t, ["d"] = f.D1, ["p"] = f.P1, ["r"] = f.M.Release, ["c"] = T2dm, ["n"] = T2dmName, ["by"] = f.S.PhysicianStaff.StaffId,
                ["seq"] = (short)1, ["mr"] = f.M.Release, ["mk"] = "disease", ["mcode"] = ModAcute,
            };
            foreach (var (k, x) in o) v[k] = x;
            return v;
        }

        await AssertAcceptedAsync(App, t, withModifier, V(), "正しい修飾語");
        await AssertRejectedAsync(App, t, withModifier, V(("mcode", "ZM0000")), "マスタにない修飾語", ForeignKey);
        await AssertRejectedAsync(App, t, withModifier, V(("mcode", T2dm)), "病名の符号を修飾語に", ForeignKey);
        await AssertRejectedAsync(App, t, withModifier, V(("mk", "drug")), "修飾語の release_kind が drug", Check);
        await AssertRejectedAsync(App, t, withModifier, V(("seq", (short)0)), "並びの番号 0", Check);
        await AssertRejectedAsync(App, t, withModifier, V(("seq", (short)21)), "並びの番号 21", Check);

        foreach (var (claim, label) in new[] { ("910", "3桁"), ("91011", "5桁"), ("91a1", "数字でない") })
        {
            await AssertRejectedAsync(Owner, t, """
                INSERT INTO orders.disease_modifier_master (tenant_id, release_id, release_kind, code, name, name_kana, position, claim_code, available)
                VALUES (@t, @r, 'disease', 'ZM9999', '架空', 'カクウ', 'prefix', @cc, true)
                """, new Dictionary<string, object?> { ["t"] = t, ["r"] = f.M.Release, ["cc"] = claim }, label, Check);
        }

        await AssertRejectedAsync(Owner, t, """
            INSERT INTO orders.disease_modifier_master (tenant_id, release_id, release_kind, code, name, name_kana, position, claim_code, available)
            VALUES (@t, @r, 'disease', 'ZM9999', '架空', 'カクウ', 'middle', '9199', true)
            """, new Dictionary<string, object?> { ["t"] = t, ["r"] = f.M.Release }, "位置が prefix・suffix でない", Check);
    }

    // ---------- DZ-03：複合の外部キーの列の非NULL（受入条件1・5） ----------

    [Theory]
    [Trait("Req", "REQ-401")]
    [Trait("Hazard", "HZ-125")]
    [InlineData("content.disease_id")]
    [InlineData("content.patient_id")]
    [InlineData("version.disease_id")]
    [InlineData("version.patient_id")]
    [InlineData("version.content_id")]
    [InlineData("modifier.content_id")]
    [InlineData("modifier.modifier_release_id")]
    [InlineData("modifier.modifier_code")]
    public async Task DZ03_AC1_a_null_in_a_composite_foreign_key_column_is_refused(string column)
    {
        var f = await FixtureAsync();
        var t = f.S.Tenant.Id;
        var (table, name) = (column.Split('.')[0], column.Split('.')[1]);
        // NULL でない値なら外部キーで拒まれる組（別の患者・別の病名の中身・存在しない行）を置き、NULL にしたときに MATCH SIMPLE で素通りしないことを見る
        object? Or(string col, object value) => col == name ? null : value;
        string sql;
        Dictionary<string, object?> values;
        switch (table)
        {
            case "content":
                sql = InsertContent;
                values = ContentValues(f, ("d", Or("disease_id", f.D1)), ("p", Or("patient_id", f.P2)));
                break;
            case "version":
                sql = """
                    INSERT INTO orders.disease_version (id, tenant_id, disease_id, patient_id, version_number, supersedes_version_id, supersedes_version_number,
                                                       change_kind, correction_reason, content_id, encounter_id, finalized_by, finalized_at, finalize_request_id, patient_demographics_version)
                    VALUES (gen_random_uuid(), @t, @vd, @vp, 3, @prev, 2, 'updated', NULL, @vc, @e, @by, now(), gen_random_uuid(), 1)
                    """;
                values = new Dictionary<string, object?>
                {
                    ["t"] = t, ["vd"] = Or("disease_id", f.D1), ["vp"] = Or("patient_id", f.P2), ["vc"] = Or("content_id", f.D2C1),
                    ["prev"] = f.D1V2, ["e"] = f.E1, ["by"] = f.S.PhysicianStaff.StaffId,
                };
                break;
            default:
                sql = """
                    INSERT INTO orders.disease_content_modifier (tenant_id, content_id, seq, modifier_release_id, modifier_release_kind, modifier_code)
                    VALUES (@t, @mc, 9, @mr, 'disease', @mcode)
                    """;
                values = new Dictionary<string, object?>
                {
                    ["t"] = t, ["mc"] = Or("content_id", Guid.NewGuid()), ["mr"] = Or("modifier_release_id", Guid.NewGuid()), ["mcode"] = Or("modifier_code", "ZM0000"),
                };
                break;
        }

        await AssertRejectedAsync(App, t, sql, values, column, NotNull);
    }

    // ---------- DZ-04：別の患者・別の病名を指せない（受入条件1・5） ----------

    [Fact]
    [Trait("Req", "REQ-401")]
    [Trait("Hazard", "HZ-125")]
    public async Task DZ04_AC1_a_content_or_version_that_names_another_patient_or_another_disease_is_refused_by_the_composite_foreign_keys()
    {
        var f = await FixtureAsync();
        var t = f.S.Tenant.Id;
        // 中身：D1 に P1' の患者
        await AssertRejectedAsync(App, t, InsertContent, ContentValues(f, ("p", f.P2)), "D1 の中身に P1'", ForeignKey);

        const string versionWithNewContent = """
            WITH c AS (
              INSERT INTO orders.disease_content (id, tenant_id, disease_id, patient_id, disease_release_id, disease_release_kind, disease_code, disease_name,
                                                  started_on, suspected, is_primary, outcome, outcome_on, modifier_count, created_at, created_by)
              VALUES (gen_random_uuid(), @t, @cd, @cp, NULL, 'disease', NULL, '架空の病名', DATE '2025-04-01', false, false, 'none', NULL, 0, now(), @by) RETURNING id)
            INSERT INTO orders.disease_version (id, tenant_id, disease_id, patient_id, version_number, supersedes_version_id, supersedes_version_number,
                                               change_kind, correction_reason, content_id, encounter_id, finalized_by, finalized_at, finalize_request_id, patient_demographics_version)
            SELECT gen_random_uuid(), @t, @vd, @vp, @n, @prev, @prevn, @k, @reason, c.id, @e, @by, now(), gen_random_uuid(), 1 FROM c
            """;
        Dictionary<string, object?> V(params (string, object?)[] o)
        {
            var v = new Dictionary<string, object?>
            {
                ["t"] = t, ["cd"] = f.D1, ["cp"] = f.P1, ["vd"] = f.D1, ["vp"] = f.P1, ["n"] = 3, ["prev"] = f.D1V2, ["prevn"] = 2, ["k"] = "updated",
                ["reason"] = null, ["e"] = f.E1, ["by"] = f.S.PhysicianStaff.StaffId,
            };
            foreach (var (k, x) in o) v[k] = x;
            return v;
        }

        await AssertAcceptedAsync(App, t, versionWithNewContent, V(), "正しい版3");
        await AssertRejectedAsync(App, t, versionWithNewContent, V(("vp", f.P2)), "D1 の版に P1'", ForeignKey);
        await AssertRejectedAsync(App, t, versionWithNewContent, V(("cd", f.D2), ("cp", f.P2)), "D1 の版が D2 の中身を指す", ForeignKey);
        await AssertRejectedAsync(App, t, versionWithNewContent, V(("prev", f.D2V1), ("prevn", 1), ("n", 2)), "D1 の版が D2 の版を前の版に指す", ForeignKey, Unique);
        // 既に D2 の版が指している中身を D1 の版が指す
        await AssertRejectedAsync(App, t, """
            INSERT INTO orders.disease_version (id, tenant_id, disease_id, patient_id, version_number, supersedes_version_id, supersedes_version_number,
                                               change_kind, correction_reason, content_id, encounter_id, finalized_by, finalized_at, finalize_request_id, patient_demographics_version)
            VALUES (gen_random_uuid(), @t, @vd, @vp, 3, @prev, 2, 'updated', NULL, @c, @e, @by, now(), gen_random_uuid(), 1)
            """, new Dictionary<string, object?> { ["t"] = t, ["vd"] = f.D1, ["vp"] = f.P1, ["prev"] = f.D1V2, ["c"] = f.D2C1, ["e"] = f.E1, ["by"] = f.S.PhysicianStaff.StaffId },
            "D1 の版が D2 の中身を指す（既存の中身）", ForeignKey, Unique);
    }

    // ---------- DZ-05：版の連なり（受入条件5） ----------

    [Fact]
    [Trait("Req", "REQ-320-3")]
    [Trait("Req", "REQ-321")]
    public async Task DZ05_AC5_the_version_chain_is_linear_numbered_without_gaps_and_a_correction_needs_a_reason()
    {
        var f = await FixtureAsync();
        var t = f.S.Tenant.Id;
        const string sql = """
            WITH c AS (
              INSERT INTO orders.disease_content (id, tenant_id, disease_id, patient_id, disease_release_id, disease_release_kind, disease_code, disease_name,
                                                  started_on, suspected, is_primary, outcome, outcome_on, modifier_count, created_at, created_by)
              VALUES (gen_random_uuid(), @t, @d, @p, NULL, 'disease', NULL, '架空の病名', DATE '2025-04-01', false, false, 'none', NULL, 0, now(), @by) RETURNING id)
            INSERT INTO orders.disease_version (id, tenant_id, disease_id, patient_id, version_number, supersedes_version_id, supersedes_version_number,
                                               change_kind, correction_reason, content_id, encounter_id, finalized_by, finalized_at, finalize_request_id, patient_demographics_version)
            SELECT gen_random_uuid(), @t, @d, @p, @n, @prev, @prevn, @k, @reason, c.id, @e, @by, now(), gen_random_uuid(), 1 FROM c
            """;
        Dictionary<string, object?> V(params (string, object?)[] o)
        {
            var v = new Dictionary<string, object?>
            {
                ["t"] = t, ["d"] = f.D1, ["p"] = f.P1, ["n"] = 3, ["prev"] = f.D1V2, ["prevn"] = 2, ["k"] = "updated", ["reason"] = null,
                ["e"] = f.E1, ["by"] = f.S.PhysicianStaff.StaffId,
            };
            foreach (var (k, x) in o) v[k] = x;
            return v;
        }

        await AssertAcceptedAsync(App, t, sql, V(), "正しい版3（版2を指す）");
        await AssertAcceptedAsync(App, t, sql, V(("k", "corrected"), ("reason", "架空の訂正理由")), "正しい訂正の版3");

        var cases = new (string Label, (string, object?)[] O, string[] Allowed)[]
        {
            ("前の版のない版3", [("prev", null), ("prevn", null)], [Check]),
            ("版1で前の版あり", [("n", 1), ("prev", f.D1V1), ("prevn", 0), ("k", "added")], [Check]),
            ("前の版の ID だけ", [("prevn", null)], [Check]),
            ("番号が飛ぶ（版1を指す版3）", [("prev", f.D1V1), ("prevn", 1)], [Check]),
            // 版2（今の版）を版5と称する版6。版1は既に版2に置き換えられているので、版1を指すと番号より先に「枝分かれしない」の一意（23505）で止まる
            // （PostgreSQL は一意を外部キーより先に確かめる）。今の版を指して、外部キーの番号の照合だけで止まる形にした（#466 の実装の PR で直した）。
            ("番号の偽り（版2を版5と称する）", [("n", 6), ("prev", f.D1V2), ("prevn", 5)], [ForeignKey]),
            ("枝分かれ（版1を指す2つ目の版2）", [("n", 2), ("prev", f.D1V1), ("prevn", 1)], [Unique]),
            ("訂正で理由なし", [("k", "corrected")], [Check]),
            ("訂正で空白だけの理由", [("k", "corrected"), ("reason", "   ")], [Check]),
            ("訂正で501文字の理由", [("k", "corrected"), ("reason", new string('理', 501))], [Check]),
            ("outcome で理由あり", [("k", "outcome"), ("reason", "架空の理由")], [Check]),
            ("版2以降が added", [("k", "added")], [Check]),
            ("版1が added でない", [("n", 1), ("prev", null), ("prevn", null), ("k", "outcome")], [Check]),
            ("知らない変わり方", [("k", "deleted")], [Check]),
            ("版の番号 0", [("n", 0), ("prev", null), ("prevn", null), ("k", "added")], [Check]),
        };
        foreach (var (label, o, allowed) in cases)
            await AssertRejectedAsync(App, t, sql, V(o), label, allowed);
    }

    // ---------- DZ-06：書き換え・削除の禁止と封（受入条件5） ----------

    [Theory]
    [Trait("Req", "REQ-320-3")]
    [Trait("Hazard", "HZ-126")]
    [InlineData("UPDATE orders.disease SET patient_id = gen_random_uuid()")]
    [InlineData("UPDATE orders.disease SET created_encounter_id = gen_random_uuid()")]
    [InlineData("DELETE FROM orders.disease")]
    [InlineData("TRUNCATE orders.disease CASCADE")]
    [InlineData("UPDATE orders.disease_content SET disease_name = '架空の書き換え'")]
    [InlineData("UPDATE orders.disease_content SET outcome = 'cured', outcome_on = started_on")]
    [InlineData("DELETE FROM orders.disease_content")]
    [InlineData("TRUNCATE orders.disease_content CASCADE")]
    [InlineData("UPDATE orders.disease_content_modifier SET modifier_code = 'ZM9002'")]
    [InlineData("DELETE FROM orders.disease_content_modifier")]
    [InlineData("TRUNCATE orders.disease_content_modifier")]
    [InlineData("UPDATE orders.disease_version SET finalized_at = now()")]
    [InlineData("UPDATE orders.disease_version SET finalized_by = gen_random_uuid()")]
    [InlineData("UPDATE orders.disease_version SET encounter_id = gen_random_uuid()")]
    [InlineData("UPDATE orders.disease_version SET content_id = content_id")]
    [InlineData("DELETE FROM orders.disease_version")]
    [InlineData("TRUNCATE orders.disease_version CASCADE")]
    public async Task DZ06_AC5_the_app_role_cannot_update_delete_or_truncate_finalized_disease_rows(string sql)
    {
        var f = await FixtureAsync();
        var fp = await DiseaseVersionFingerprintAsync(f.D1V1.ToString());
        await AssertRejectedAsync(App, f.S.Tenant.Id, sql, new Dictionary<string, object?>(), sql, Privilege);
        Assert.Equal(fp, await DiseaseVersionFingerprintAsync(f.D1V1.ToString()));
    }

    [Fact]
    [Trait("Req", "REQ-320-3")]
    public async Task DZ06_AC5_the_app_role_has_only_select_and_insert_on_the_four_disease_tables_and_only_select_on_the_masters()
    {
        foreach (var table in new[] { "disease", "disease_content", "disease_content_modifier", "disease_version", "disease_master", "disease_modifier_master" })
        {
            foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
            {
                Assert.False((bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', 'orders.{table}', '{privilege}')"))!, $"{table} {privilege}");
            }

            Assert.False((bool)(await ScalarAdminAsync($"SELECT has_any_column_privilege('zero_app', 'orders.{table}', 'UPDATE')"))!, $"{table} 列の UPDATE");
            Assert.True((bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', 'orders.{table}', 'SELECT')"))!, $"{table} SELECT");
            var insert = (bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', 'orders.{table}', 'INSERT')"))!;
            Assert.Equal(!table.EndsWith("master", StringComparison.Ordinal), insert);
        }
    }

    [Fact]
    [Trait("Req", "REQ-320-3")]
    public async Task DZ06_AC5_a_modifier_cannot_be_added_to_a_content_a_version_already_points_to_ZR003_but_can_be_added_to_an_unreferenced_content()
    {
        var f = await FixtureAsync();
        var fp = await DiseaseVersionFingerprintAsync(f.D1V1.ToString());
        const string addModifier = """
            INSERT INTO orders.disease_content_modifier (tenant_id, content_id, seq, modifier_release_id, modifier_release_kind, modifier_code)
            VALUES (@t, @c, 2, @r, 'disease', @m)
            """;
        var values = new Dictionary<string, object?> { ["t"] = f.S.Tenant.Id, ["c"] = f.D1C1, ["r"] = f.M.Release, ["m"] = ModRight };

        await AssertRejectedAsync(App, f.S.Tenant.Id, addModifier, values, "版1が指す中身に修飾語", Sealed);
        Assert.Equal(fp, await DiseaseVersionFingerprintAsync(f.D1V1.ToString()));

        // 誰も指していない中身には足せる（中身 → 修飾語 → 版 の正しい順）
        await AssertAcceptedAsync(App, f.S.Tenant.Id, """
            WITH c AS (
              INSERT INTO orders.disease_content (id, tenant_id, disease_id, patient_id, disease_release_id, disease_release_kind, disease_code, disease_name,
                                                  started_on, suspected, is_primary, outcome, outcome_on, modifier_count, created_at, created_by)
              VALUES (gen_random_uuid(), @t, @d, @p, @r, 'disease', @code, @n, DATE '2025-04-01', false, false, 'none', NULL, 1, now(), @by) RETURNING id)
            INSERT INTO orders.disease_content_modifier (tenant_id, content_id, seq, modifier_release_id, modifier_release_kind, modifier_code)
            SELECT @t, c.id, 1, @r, 'disease', @m FROM c
            """, new Dictionary<string, object?>
        {
            ["t"] = f.S.Tenant.Id, ["d"] = f.D1, ["p"] = f.P1, ["r"] = f.M.Release, ["code"] = T2dm, ["n"] = T2dmName, ["by"] = f.S.PhysicianStaff.StaffId, ["m"] = ModRight,
        }, "誰も指していない中身に修飾語");
    }

    // ---------- DZ-08：マスタの不変（受入条件5） ----------

    [Theory]
    [Trait("Req", "REQ-401")]
    [InlineData("UPDATE orders.disease_master SET claim_code = '9000099'")]
    [InlineData("UPDATE orders.disease_master SET available = false")]
    [InlineData("UPDATE orders.disease_master SET name = '架空の書き換え' WHERE code = 'ZD9004'")]
    [InlineData("DELETE FROM orders.disease_master WHERE code = 'ZD9004'")]
    [InlineData("DELETE FROM orders.disease_master WHERE code IN ('ZD9003', 'ZD9004')")]
    [InlineData("UPDATE orders.disease_modifier_master SET claim_code = '9199'")]
    [InlineData("UPDATE orders.disease_modifier_master SET available = false WHERE code = 'ZM9003'")]
    [InlineData("DELETE FROM orders.disease_modifier_master WHERE code = 'ZM9003'")]
    [InlineData("DELETE FROM orders.disease_modifier_master WHERE code IN ('ZM9002', 'ZM9003')")]
    public async Task DZ08_AC5_even_the_owner_cannot_update_or_delete_a_loaded_disease_master_row_ZR002(string sql)
    {
        var f = await FixtureAsync();
        await SeedDiseaseMasterAsync(f.S.Tenant, "2026.12.2"); // 今の版でない古い版の行も守る（処方の REQ402_9 と同じ）
        // DELETE の対象は、どの病名の版の中身からも指されていない行（ZD9003・ZD9004、ZM9002・ZM9003。FixtureAsync は ZD9001・ZD9002・ZM9001 だけを使う）。
        // 外部キー（23503）では止まらないので、マスタの行の不変のトリガー（ZR002）がなければこの試験は落ちる。
        Assert.Equal(0L, (long)(await ScalarAdminAsync("""
            SELECT count(*) FROM orders.disease_content c
            WHERE c.tenant_id = @t AND (c.disease_code IN ('ZD9003', 'ZD9004')
               OR EXISTS (SELECT 1 FROM orders.disease_content_modifier m WHERE m.content_id = c.id AND m.modifier_code IN ('ZM9002', 'ZM9003')))
            """, ("t", f.S.Tenant.Id)))!);
        await AssertRejectedAsync(Owner, f.S.Tenant.Id, sql, new Dictionary<string, object?>(), sql, MasterImmutable);
        await AssertRejectedAsync(App, f.S.Tenant.Id, sql, new Dictionary<string, object?>(), sql, Privilege);
    }

    [Theory]
    [Trait("Req", "REQ-401")]
    [InlineData("TRUNCATE orders.disease_master CASCADE")]
    [InlineData("TRUNCATE orders.disease_modifier_master CASCADE")]
    public async Task DZ08_AC5_even_the_owner_cannot_truncate_the_disease_master(string sql)
    {
        var f = await FixtureAsync();
        // TRUNCATE ... CASCADE は外部キー（23503）では止まらず、指している表まで消す。TRUNCATE を拒むトリガーだけで止まること
        // （SQLSTATE は設計メモにないので ZR002 か P0001 のどちらか）。止まった後、病名の版は1行も失われていない。
        var versions = (long)(await ScalarAdminAsync("SELECT count(*) FROM orders.disease_version WHERE tenant_id = @t", ("t", f.S.Tenant.Id)))!;
        await AssertRejectedAsync(Owner, f.S.Tenant.Id, sql, new Dictionary<string, object?>(), sql, MasterImmutable, "P0001");
        await AssertRejectedAsync(App, f.S.Tenant.Id, sql, new Dictionary<string, object?>(), sql, Privilege);
        Assert.Equal(versions, (long)(await ScalarAdminAsync("SELECT count(*) FROM orders.disease_version WHERE tenant_id = @t", ("t", f.S.Tenant.Id)))!);
        Assert.Equal((long)TestDiseases.Length, (long)(await ScalarAdminAsync(
            "SELECT count(*) FROM orders.disease_master WHERE release_id = @r", ("r", f.M.Release)))!);
    }

    [Fact]
    [Trait("Req", "REQ-401")]
    public async Task DZ08_the_master_release_kind_accepts_disease_alongside_drug_and_usage_and_nothing_else()
    {
        var f = await FixtureAsync();
        const string insert = """
            INSERT INTO orders.master_release (id, tenant_id, kind, source, version, published_on, content_sha256)
            VALUES (gen_random_uuid(), @t, @k, 'ZERO試験マスタ', '2099.1.1', DATE '2026-12-01', repeat('a', 64))
            """;
        await AssertAcceptedAsync(Owner, f.S.Tenant.Id, insert, new Dictionary<string, object?> { ["t"] = f.S.Tenant.Id, ["k"] = "disease" }, "disease");
        await AssertAcceptedAsync(Owner, f.S.Tenant.Id, insert, new Dictionary<string, object?> { ["t"] = f.S.Tenant.Id, ["k"] = "drug" }, "drug");
        await AssertRejectedAsync(Owner, f.S.Tenant.Id, insert, new Dictionary<string, object?> { ["t"] = f.S.Tenant.Id, ["k"] = "procedure" }, "procedure", Check);
    }

    // ---------- DZ-23：医療機関の分離（受入条件6） ----------

    [Fact]
    [Trait("Req", "NFR-012")]
    public async Task DZ23_AC6_the_app_role_sees_and_writes_disease_rows_only_of_its_own_tenant()
    {
        var f = await FixtureAsync();
        var other = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var tables = new[] { "disease_master", "disease_modifier_master", "disease", "disease_content", "disease_content_modifier", "disease_version" };

        await InTransactionAsync(App, other.Id, async (c, tx) =>
        {
            foreach (var table in tables)
            {
                await using var command = new NpgsqlCommand($"SELECT count(*) FROM orders.{table}", c, tx);
                Assert.Equal(0L, (long)(await command.ExecuteScalarAsync(Ct))!);
            }
        });
        await InTransactionAsync(App, f.S.Tenant.Id, async (c, tx) =>
        {
            foreach (var table in tables)
            {
                await using var command = new NpgsqlCommand($"SELECT count(*) FROM orders.{table}", c, tx);
                Assert.True((long)(await command.ExecuteScalarAsync(Ct))! > 0, table);
            }
        });

        // 別の医療機関の文脈で、A の tenant_id の中身を書けない（行単位のセキュリティ）
        await AssertRejectedAsync(App, other.Id, InsertContent, ContentValues(f), "別の医療機関の文脈で A の中身", Privilege, ForeignKey);
    }
}
