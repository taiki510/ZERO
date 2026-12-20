using System.Globalization;
using Npgsql;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方の表（orders スキーマ。docs/specs/prescriptions.md 5節・11.1 の DB、ADR-0036）の、DB での守りの受入試験（#421、リスクA）。実装より先に qa が書いた。実装前なので Status=Pending。
/// 受入条件：「処方の患者と受付（の患者）が一致しない行は DB の制約で保存できない（複合の外部キーなど、記録と同じ守り方）」
/// 「基準・単位のない量は DB の制約で保存できない」「単位は選んだ薬に使える単位だけ」「確定した処方はアプリの接続の DB の役割から UPDATE・DELETE できない（REQ-320 の3、ADR-0024）」。
/// 加えて、設計メモ 3.2 のマスタの版の不変（所有者の接続でも書き換え・削除できない、ZR002）と、5.3 の冒頭の複合の外部キーの列の非NULL（MATCH SIMPLE の穴）。
/// 受付と処方の患者の組は、スキーマをまたぐ外部キーを張らない（visit-flow.md 5節）ので、DB では「処方の中身・下書き・版・写した元が、処方と違う患者を指せない」ことを確かめ、
/// 「受付の患者と処方の患者の照合」は API の試験（Issue421PrescriptionMixupAcceptanceTests）が受け持つ。
/// 設計メモが決めていなくて推測した点：中身の created_at・created_by は既定なしとして明示で入れる。下書きの守る列のトリガーは ZR001（5.1）、マスタは ZR002（3.2）。
/// 起動時の確かめ（DatabaseRoleGuard の7）と関門のファイル（DatabasePrivilegeRules）への表の追加は、既存の DatabasePrivilegeRulesGateTests の形が実装の PR で確かめる（関門のファイルなので、この PR では触らない）。
/// </summary>
public sealed class Issue421PrescriptionDatabaseTests : OrdersTestBase
{
    private static async Task InTransactionAsync(string connectionString, Guid? tenant, Func<NpgsqlConnection, NpgsqlTransaction, Task> body)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        if (tenant is not null)
        {
            await using var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx);
            set.Parameters.AddWithValue("t", tenant.Value.ToString());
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

    private static async Task<int> ExecAsync(NpgsqlConnection c, NpgsqlTransaction tx, string sql, IEnumerable<KeyValuePair<string, object?>> parameters)
    {
        await using var command = new NpgsqlCommand(sql, c, tx);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    private static Task<int> ExecAsync(NpgsqlConnection c, NpgsqlTransaction tx, string sql, params (string Name, object? Value)[] parameters) =>
        ExecAsync(c, tx, sql, parameters.Select(p => new KeyValuePair<string, object?>(p.Name, p.Value)));

    /// <summary>アプリの接続（zero_app_login）で、1つの文を流して拒まれることを確かめる。拒んだ SQLSTATE が allowed のどれかであること。</summary>
    private static async Task AssertRejectedAsync(string connectionString, Guid tenant, string sql, IReadOnlyDictionary<string, object?> parameters, params string[] allowed)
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
        Assert.True(error is not null, $"拒まれなかった：{sql}");
        Assert.Contains(error!.SqlState, allowed);
    }

    /// <summary>同じ文が受け付けられること（拒まれる試験が、別の理由で拒まれているのでないことの確かめ）。</summary>
    private static async Task AssertAcceptedAsync(string connectionString, Guid tenant, string sql, IReadOnlyDictionary<string, object?> parameters)
    {
        await InTransactionAsync(connectionString, tenant, async (c, tx) => Assert.Equal(1, await ExecAsync(c, tx, sql, parameters)));
    }

    private const string NotNull = "23502";
    private const string Check = "23514";
    private const string ForeignKey = "23503";
    private const string Privilege = "42501";

    private sealed record Fixture(Setup S, MasterIds M, string P1, string E1, string P2, string E2,
        Guid Rx1, Guid Version1, Guid Content1, Guid Rx2, Guid Version2, Guid Content2, Guid DraftRx1, Guid DraftContent1, Guid IncompleteContent1);

    /// <summary>P1・P1' それぞれに確定した処方、P1 にもう1件の下書き（揃っていない中身）まで API で用意する。</summary>
    private async Task<Fixture> FixtureAsync()
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var (rx1, v1) = await FinalizedRxAsync(s, m, p1, e1);
        var (rx2, v2) = await FinalizedRxAsync(s, m, p2, e2);
        var (draft, rev) = await CreateRxOkAsync(s.Physician, e1, p1);
        await SaveRxOkAsync(s.Physician, draft, p1, e1, rev, Line(m, 1, DrugA, null, null, null)); // 量のない行（complete = false）
        async Task<Guid> ContentOf(string sql, Guid id) => (Guid)(await ScalarAdminAsync(sql, ("i", id)))!;
        // 行を足して確かめる先の、揃っていない中身。下書きも版もまだ指していない中身にする（指されている中身には行を足せない。5.3、ZR003）。
        var unreferenced = (Guid)(await ScalarAdminAsync("""
            INSERT INTO orders.prescription_content (id, tenant_id, prescription_id, patient_id, dispensing, complete, created_at, created_by)
            VALUES (gen_random_uuid(), @t, @rx, @p, 'outside', false, now(), @by) RETURNING id
            """, ("t", s.Tenant.Id), ("rx", Guid.Parse(draft)), ("p", Guid.Parse(p1)), ("by", s.PhysicianStaff.StaffId)))!;
        return new Fixture(s, m, p1, e1, p2, e2,
            Guid.Parse(rx1), Guid.Parse(v1), await ContentOf("SELECT content_id FROM orders.prescription_version WHERE id = @i", Guid.Parse(v1)),
            Guid.Parse(rx2), Guid.Parse(v2), await ContentOf("SELECT content_id FROM orders.prescription_version WHERE id = @i", Guid.Parse(v2)),
            Guid.Parse(draft), await ContentOf("SELECT content_id FROM orders.prescription_draft WHERE prescription_id = @i", Guid.Parse(draft)),
            unreferenced);
    }

    private string App => Root.Database.ConnectionString;

    private string Owner => Root.Database.OwnerConnectionString;

    // ---------- 確定した処方は書き換え・削除できない（REQ-404 の2、REQ-320 の3） ----------

    [Theory]
    [Trait("Req", "REQ-404-2")]
    [Trait("Req", "REQ-320-3")]
    [Trait("Hazard", "HZ-103")]
    [InlineData("UPDATE orders.prescription_version SET finalized_at = now()")]
    [InlineData("UPDATE orders.prescription_version SET finalized_by = gen_random_uuid()")]
    [InlineData("UPDATE orders.prescription_version SET content_id = gen_random_uuid()")]
    [InlineData("DELETE FROM orders.prescription_version")]
    [InlineData("TRUNCATE orders.prescription_version CASCADE")]
    [InlineData("UPDATE orders.prescription SET patient_id = gen_random_uuid()")]
    [InlineData("UPDATE orders.prescription SET encounter_id = gen_random_uuid()")]
    [InlineData("UPDATE orders.prescription SET copied_from_version_id = NULL")]
    [InlineData("DELETE FROM orders.prescription")]
    [InlineData("UPDATE orders.prescription_content SET dispensing = 'inside'")]
    [InlineData("DELETE FROM orders.prescription_content")]
    [InlineData("UPDATE orders.prescription_line SET dose_amount = 9")]
    [InlineData("UPDATE orders.prescription_line SET note = '書き換え'")]
    [InlineData("DELETE FROM orders.prescription_line")]
    [InlineData("TRUNCATE orders.prescription_line")]
    [InlineData("UPDATE orders.prescription_line_timing_dose SET amount = 9")]
    [InlineData("DELETE FROM orders.prescription_line_timing_dose")]
    [InlineData("DELETE FROM orders.prescription_draft")]
    public async Task REQ404_2_the_app_role_cannot_update_delete_or_truncate_finalized_prescription_rows(string sql)
    {
        var f = await FixtureAsync();
        await AssertRejectedAsync(App, f.S.Tenant.Id, sql, new Dictionary<string, object?>(), Privilege);
        Assert.Equal(2, await CountRxVersionsAsync(f.S.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-404-2")]
    public async Task REQ404_2_the_app_role_has_no_update_delete_or_truncate_privilege_on_the_append_only_tables_and_no_write_privilege_on_the_masters()
    {
        foreach (var table in new[] { "prescription", "prescription_content", "prescription_line", "prescription_line_timing_dose", "prescription_version" })
        {
            foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
            {
                Assert.False((bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app_login', 'orders.{table}', '{privilege}')"))!, $"{table} {privilege}");
            }

            Assert.False((bool)(await ScalarAdminAsync($"SELECT has_any_column_privilege('zero_app_login', 'orders.{table}', 'UPDATE')"))!, $"{table} の列の UPDATE");
        }

        foreach (var table in new[] { "master_release", "master_current", "drug", "drug_unit", "drug_total_unit", "usage" }) // drug_total_unit は #911
        {
            foreach (var privilege in new[] { "INSERT", "UPDATE", "DELETE", "TRUNCATE" })
                Assert.False((bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app_login', 'orders.{table}', '{privilege}')"))!, $"{table} {privilege}");
            Assert.False((bool)(await ScalarAdminAsync($"SELECT has_any_column_privilege('zero_app_login', 'orders.{table}', 'UPDATE')"))!, $"{table} の列の UPDATE");
        }

        Assert.False((bool)(await ScalarAdminAsync("SELECT has_table_privilege('zero_app_login', 'orders.prescription_draft', 'DELETE')"))!); // 下書きにも DELETE を与えない（ADR-0024）
    }

    [Theory]
    [Trait("Req", "REQ-404-2")]
    [InlineData("tenant_id = gen_random_uuid()")]
    [InlineData("prescription_id = gen_random_uuid()")]
    [InlineData("version_number = 2")]
    [InlineData("patient_id = gen_random_uuid()")]
    [InlineData("author = gen_random_uuid()")]
    public async Task REQ404_2_the_identity_columns_of_a_draft_cannot_be_changed_ZR001(string assignment)
    {
        var f = await FixtureAsync();
        await AssertRejectedAsync(App, f.S.Tenant.Id, $"UPDATE orders.prescription_draft SET {assignment} WHERE prescription_id = @r",
            new Dictionary<string, object?> { ["r"] = f.DraftRx1 }, "ZR001");
    }

    // ---------- 指されている中身には INSERT でも足せない（REQ-404 の2。5.3、ZR003。#449 のコードのレビューの必須1で実装者が足した） ----------

    private const string ContentSealed = "ZR003";

    [Theory]
    [Trait("Req", "REQ-404-2")]
    [Trait("Req", "REQ-320-3")]
    [Trait("Hazard", "HZ-103")]
    [InlineData("finalized-version")]
    [InlineData("open-draft")]
    public async Task REQ404_2_the_app_role_cannot_add_a_line_to_a_content_already_named_by_a_draft_or_a_finalized_version(string target)
    {
        var f = await FixtureAsync();
        var before = await VersionFingerprintAsync(f.Version1.ToString());
        var parameters = target == "finalized-version"
            ? LineParams(f, ("content_id", f.Content1), ("content_complete", true), ("line_no", (short)7))
            : LineParams(f, ("content_id", f.DraftContent1), ("line_no", (short)7));
        await AssertRejectedAsync(App, f.S.Tenant.Id, LineInsert, parameters, ContentSealed);
        Assert.Equal(before, await VersionFingerprintAsync(f.Version1.ToString()));

        // 同じ行は、まだ誰も指していない中身になら足せる（拒んだのが行の値でなく「指されている」ことによると確かめる）
        await AssertAcceptedAsync(App, f.S.Tenant.Id, LineInsert, LineParams(f, ("line_no", (short)7)));
    }

    [Fact]
    [Trait("Req", "REQ-404-2")]
    [Trait("Hazard", "HZ-103")]
    public async Task REQ404_2_the_app_role_cannot_add_a_timing_dose_to_a_line_whose_content_is_already_named_by_a_draft_or_a_finalized_version()
    {
        var f = await FixtureAsync();
        var t = f.S.Tenant.Id;
        const string InsertTiming = """
            INSERT INTO orders.prescription_line_timing_dose (tenant_id, content_id, line_no, line_dose_mode, unit_decimals, timing, amount)
            VALUES (@tenant_id, @content_id, 9, 'per_timing', 0, @timing, 6)
            """;
        var line = LineParams(f, ("drug_code", DrugInsulin), ("drug_name", "架空インスリン注"), ("dose_mode", "per_timing"), ("dose_amount", null), ("dose_unit", "unit"), ("dose_unit_decimals", (short)0));
        PostgresException? error = null;
        await InTransactionAsync(App, t, async (c, tx) =>
        {
            // 中身 → 行 → 朝の量 → 下書きの差し替え、までは正しい流れ。差し替えた後に昼の量を足すのを拒む
            Assert.Equal(1, await ExecAsync(c, tx, LineInsert, line));
            Assert.Equal(1, await ExecAsync(c, tx, InsertTiming, ("tenant_id", t), ("content_id", f.IncompleteContent1), ("timing", "morning")));
            Assert.Equal(1, await ExecAsync(c, tx, "UPDATE orders.prescription_draft SET content_id = @c, revision = revision + 1 WHERE prescription_id = @r",
                ("c", f.IncompleteContent1), ("r", f.DraftRx1)));
            try
            {
                await ExecAsync(c, tx, InsertTiming, ("tenant_id", t), ("content_id", f.IncompleteContent1), ("timing", "noon"));
            }
            catch (PostgresException e)
            {
                error = e;
            }
        });
        Assert.Equal(ContentSealed, error?.SqlState);
    }

    // ---------- 版の番号と supersedes・訂正の理由（記録の版と同じ CHECK。5.3） ----------

    private const string InsertVersionOf = """
        INSERT INTO orders.prescription_version (id, tenant_id, prescription_id, patient_id, version_number, supersedes_version_id, correction_reason,
            content_id, content_complete, author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version, acknowledged_note_lines)
        VALUES (gen_random_uuid(), @t, @rx, @p, @n, @sup, @reason, @c, true, @by, @by, now(), 1, gen_random_uuid(), 1, '{}')
        """;

    [Theory]
    [Trait("Req", "REQ-404-2")]
    [Trait("Hazard", "HZ-103")]
    [InlineData(9, false, null)] // 訂正の理由も supersedes もない2つ目の「今の確定版」
    [InlineData(2, false, "訂正")] // supersedes のない版2
    [InlineData(2, true, null)] // 訂正の理由のない版2
    [InlineData(2, true, "  ")] // 空白だけの理由
    [InlineData(1, true, "訂正")] // 版1が前の版を指す
    public async Task REQ404_2_a_version_without_the_supersedes_and_reason_pair_of_the_record_versions_is_refused_by_a_check(int number, bool supersedes, string? reason)
    {
        var f = await FixtureAsync();
        var by = f.S.PhysicianStaff.StaffId;
        Dictionary<string, object?> Values(int n, Guid? sup, string? why) =>
            P(("t", f.S.Tenant.Id), ("rx", f.Rx1), ("p", Guid.Parse(f.P1)), ("n", n), ("sup", sup), ("reason", why), ("c", f.Content1), ("by", by));
        await AssertRejectedAsync(App, f.S.Tenant.Id, InsertVersionOf, Values(number, supersedes ? f.Version1 : null, reason), Check);

        // 前の版を指し、理由のある版2は CHECK を通る（REQ-405 の訂正の形。拒んだのが組の誤りによると確かめる）
        await AssertAcceptedAsync(App, f.S.Tenant.Id, InsertVersionOf, Values(2, f.Version1, "訂正"));
        Assert.Equal(2, await CountRxVersionsAsync(f.S.Tenant));
    }

    // ---------- マスタの版は書き換えない（3.2、ZR002） ----------

    [Theory]
    [Trait("Req", "REQ-402-9")]
    [InlineData("UPDATE orders.drug SET strength_amount = 500 WHERE code = 'ZXT001'")]
    [InlineData("UPDATE orders.drug SET available = false WHERE code = 'ZXT001'")]
    [InlineData("UPDATE orders.drug_unit SET unit_label = '包' WHERE drug_code = 'ZXT001'")]
    [InlineData("UPDATE orders.drug_unit SET decimals = 3 WHERE drug_code = 'ZXT001'")]
    [InlineData("UPDATE orders.usage SET name = '1日2回' WHERE code = 'ZU0103'")]
    [InlineData("UPDATE orders.master_release SET version = '9.9'")]
    [InlineData("DELETE FROM orders.drug_unit")]
    [InlineData("DELETE FROM orders.usage WHERE code = 'ZU0900'")]
    [InlineData("DELETE FROM orders.master_release WHERE kind = 'usage' AND NOT EXISTS (SELECT 1 FROM orders.master_current c WHERE c.release_id = master_release.id)")]
    public async Task REQ402_9_even_the_owner_cannot_update_or_delete_a_loaded_master_release_row_ZR002(string sql)
    {
        var s = await SetUpReceptionAsync();
        await SeedMastersAsync(s.Tenant);
        await SeedMastersAsync(s.Tenant, "2026.12.2"); // 今の版でない古い版の行も守る
        await AssertRejectedAsync(Owner, s.Tenant.Id, sql, new Dictionary<string, object?>(), "ZR002");
    }

    [Fact]
    [Trait("Req", "REQ-402-9")]
    public async Task REQ402_9_switching_the_current_master_release_is_allowed_for_the_owner()
    {
        var s = await SetUpReceptionAsync();
        var first = await SeedMastersAsync(s.Tenant);
        await SeedMastersAsync(s.Tenant, "2026.12.2");
        await AssertAcceptedAsync(Owner, s.Tenant.Id, "UPDATE orders.master_current SET release_id = @r WHERE tenant_id = @t AND kind = 'drug'",
            new Dictionary<string, object?> { ["r"] = first.DrugRelease, ["t"] = s.Tenant.Id });
    }

    // ---------- 患者の違う行を DB が拒む（H2。5.3） ----------

    private static Dictionary<string, object?> P(params (string, object?)[] items) => items.ToDictionary(i => i.Item1, i => i.Item2);

    private const string InsertContent = """
        INSERT INTO orders.prescription_content (id, tenant_id, prescription_id, patient_id, dispensing, complete, created_at, created_by)
        VALUES (gen_random_uuid(), @t, @rx, @p, 'outside', @complete, now(), @by)
        """;

    private const string InsertVersion = """
        INSERT INTO orders.prescription_version (id, tenant_id, prescription_id, patient_id, version_number, supersedes_version_id, correction_reason,
            content_id, content_complete, author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version, acknowledged_note_lines)
        VALUES (gen_random_uuid(), @t, @rx, @p, 1, NULL, NULL, @c, @cc, @by, @by, now(), 1, gen_random_uuid(), 1, '{}')
        """;

    private const string InsertPrescription = """
        INSERT INTO orders.prescription (id, tenant_id, patient_id, encounter_id, author, copied_from_version_id, created_at, create_request_id)
        VALUES (gen_random_uuid(), @t, @p, @e, @by, @src, now(), gen_random_uuid())
        """;

    [Fact]
    [Trait("Req", "REQ-403-4")]
    [Trait("Hazard", "HZ-101")]
    public async Task H2_a_prescription_copied_from_another_patients_version_is_refused_by_the_foreign_key()
    {
        var f = await FixtureAsync();
        var by = f.S.PhysicianStaff.StaffId;
        await AssertAcceptedAsync(App, f.S.Tenant.Id, InsertPrescription, P(("t", f.S.Tenant.Id), ("p", Guid.Parse(f.P1)), ("e", Guid.Parse(f.E1)), ("by", by), ("src", f.Version1)));
        await AssertRejectedAsync(App, f.S.Tenant.Id, InsertPrescription, P(("t", f.S.Tenant.Id), ("p", Guid.Parse(f.P1)), ("e", Guid.Parse(f.E1)), ("by", by), ("src", f.Version2)), ForeignKey);
    }

    [Fact]
    [Trait("Req", "REQ-404-2")]
    [Trait("Hazard", "HZ-101")]
    public async Task H2_a_content_draft_or_version_that_names_another_patient_or_another_prescription_is_refused()
    {
        var f = await FixtureAsync();
        var t = f.S.Tenant.Id;
        var by = f.S.PhysicianStaff.StaffId;

        // 中身：処方 rx1（P1）に P1' の患者
        await AssertAcceptedAsync(App, t, InsertContent, P(("t", t), ("rx", f.Rx1), ("p", Guid.Parse(f.P1)), ("complete", false), ("by", by)));
        await AssertRejectedAsync(App, t, InsertContent, P(("t", t), ("rx", f.Rx1), ("p", Guid.Parse(f.P2)), ("complete", false), ("by", by)), ForeignKey);

        // 版：P1 の処方の版1が、P1' の処方の中身を指す／揃っていない中身を指す
        // （版のまだない処方 DraftRx1 に版1を入れる形。版の番号と supersedes の CHECK に先に当たらないようにする）
        await AssertRejectedAsync(App, t, InsertVersion, P(("t", t), ("rx", f.DraftRx1), ("p", Guid.Parse(f.P1)), ("c", f.Content2), ("cc", true), ("by", by)), ForeignKey);
        // 版：患者だけ P1' にする。処方 rx1 の版2（前の版 Version1、理由「訂正」、中身 Content1）で、患者のほかは
        // 受け付けられる形と同じにする（REQ404_2_a_version_without_the_supersedes_and_reason_pair... の受け付けられる形）。
        // 処方と中身の組は正しいので、拒まれるのは患者の照合による。
        await AssertRejectedAsync(App, t, InsertVersionOf, P(("t", t), ("rx", f.Rx1), ("p", Guid.Parse(f.P2)), ("n", 2), ("sup", f.Version1), ("reason", "訂正"), ("c", f.Content1), ("by", by)), ForeignKey);
        await AssertRejectedAsync(App, t, InsertVersion, P(("t", t), ("rx", f.DraftRx1), ("p", Guid.Parse(f.P1)), ("c", f.IncompleteContent1), ("cc", true), ("by", by)), ForeignKey);
        await AssertRejectedAsync(App, t, InsertVersion, P(("t", t), ("rx", f.DraftRx1), ("p", Guid.Parse(f.P1)), ("c", f.IncompleteContent1), ("cc", false), ("by", by)), Check, ForeignKey);

        // 下書き：処方 rx1 の下書きが、P1' の中身を指す
        const string InsertDraft = """
            INSERT INTO orders.prescription_draft (tenant_id, prescription_id, version_number, patient_id, author, content_id, revision, last_drafted_at,
                base_version_id, base_version_number, create_request_id)
            VALUES (@t, @rx, 2, @p, @by, @c, 1, now(), @base, 1, gen_random_uuid())
            """; // 版2の下書きは訂正の下書きなので、元の版（版1）と作成の要求を持つ（#540、prescriptions.md 15.5。CHECK に先に当たらないようにする）
        await AssertRejectedAsync(App, t, InsertDraft, P(("t", t), ("rx", f.Rx1), ("p", Guid.Parse(f.P1)), ("by", by), ("c", f.Content2), ("base", f.Version1)), ForeignKey);
        await AssertRejectedAsync(App, t, InsertDraft, P(("t", t), ("rx", f.Rx1), ("p", Guid.Parse(f.P2)), ("by", by), ("c", f.Content1), ("base", f.Version1)), ForeignKey);
    }

    [Theory]
    [Trait("Req", "REQ-404-2")]
    [Trait("Hazard", "HZ-101")]
    [InlineData("content.prescription_id")]
    [InlineData("content.patient_id")]
    [InlineData("version.prescription_id")]
    [InlineData("version.patient_id")]
    [InlineData("version.content_id")]
    [InlineData("version.content_complete")]
    [InlineData("draft.patient_id")]
    [InlineData("draft.content_id")]
    [InlineData("line.content_complete")]
    public async Task H2_a_null_in_a_composite_foreign_key_column_is_refused_so_the_match_simple_check_is_not_skipped(string column)
    {
        // 5.3 の冒頭：NULL 以外の値は、NULL でなければ外部キーで拒まれる組（別の患者・別の処方・揃っていない中身）にして、NULL のときだけ通る形にならないことを確かめる
        var f = await FixtureAsync();
        var t = f.S.Tenant.Id;
        var by = f.S.PhysicianStaff.StaffId;
        var (sql, parameters) = column switch
        {
            "content.prescription_id" => (InsertContent, P(("t", t), ("rx", null), ("p", Guid.Parse(f.P2)), ("complete", false), ("by", by))),
            "content.patient_id" => (InsertContent, P(("t", t), ("rx", f.Rx1), ("p", null), ("complete", false), ("by", by))),
            "version.prescription_id" => (InsertVersion, P(("t", t), ("rx", null), ("p", Guid.Parse(f.P1)), ("c", f.Content2), ("cc", true), ("by", by))),
            "version.patient_id" => (InsertVersion, P(("t", t), ("rx", f.Rx1), ("p", null), ("c", f.Content2), ("cc", true), ("by", by))),
            "version.content_id" => (InsertVersion, P(("t", t), ("rx", f.Rx1), ("p", Guid.Parse(f.P1)), ("c", null), ("cc", true), ("by", by))),
            "version.content_complete" => (InsertVersion, P(("t", t), ("rx", f.DraftRx1), ("p", Guid.Parse(f.P1)), ("c", f.IncompleteContent1), ("cc", null), ("by", by))),
            "draft.patient_id" => ("""
                INSERT INTO orders.prescription_draft (tenant_id, prescription_id, version_number, patient_id, author, content_id, revision, last_drafted_at)
                VALUES (@t, @rx, 2, @p, @by, @c, 1, now())
                """, P(("t", t), ("rx", f.Rx1), ("p", null), ("by", by), ("c", f.Content2))),
            "draft.content_id" => ("""
                INSERT INTO orders.prescription_draft (tenant_id, prescription_id, version_number, patient_id, author, content_id, revision, last_drafted_at)
                VALUES (@t, @rx, 2, @p, @by, @c, 1, now())
                """, P(("t", t), ("rx", f.Rx1), ("p", Guid.Parse(f.P1)), ("by", by), ("c", null))),
            _ => (LineInsert, LineParams(f, ("content_complete", null), ("content_id", f.IncompleteContent1))),
        };
        await AssertRejectedAsync(App, t, sql, parameters, NotNull);
    }

    // ---------- 量の組と単位（REQ-402 の2・10・12。5.3） ----------

    private const string LineInsert = """
        INSERT INTO orders.prescription_line (tenant_id, content_id, content_complete, line_no, drug_release_id, drug_code, drug_name,
            dose_mode, dose_amount, dose_unit, dose_substance, dose_unit_decimals, dose_per,
            usage_release_id, usage_code, duration_kind, duration_value, note)
        VALUES (@tenant_id, @content_id, @content_complete, @line_no, @drug_release_id, @drug_code, @drug_name,
            @dose_mode, @dose_amount, @dose_unit, @dose_substance, @dose_unit_decimals, @dose_per,
            @usage_release_id, @usage_code, @duration_kind, @duration_value, @note)
        """;

    /// <summary>揃っていない中身（IncompleteContent1）への、正しい1行（架空薬A錠 1.5錠 1回量・製剤量、毎食後 28日）の値。overrides で1つずつ壊す。</summary>
    private static Dictionary<string, object?> LineParams(Fixture f, params (string Name, object? Value)[] overrides)
    {
        var values = new Dictionary<string, object?>
        {
            ["tenant_id"] = f.S.Tenant.Id,
            ["content_id"] = f.IncompleteContent1,
            ["content_complete"] = false,
            ["line_no"] = (short)9,
            ["drug_release_id"] = f.M.DrugRelease,
            ["drug_code"] = DrugA,
            ["drug_name"] = DrugAName,
            ["dose_mode"] = "uniform",
            ["dose_amount"] = 1.5m,
            ["dose_unit"] = "tablet",
            ["dose_substance"] = "product",
            ["dose_unit_decimals"] = (short)1,
            ["dose_per"] = "once",
            ["usage_release_id"] = f.M.UsageRelease,
            ["usage_code"] = Tid,
            ["duration_kind"] = "days",
            ["duration_value"] = 28,
            ["note"] = "",
        };
        foreach (var (name, value) in overrides) values[name] = value;
        return values;
    }

    [Fact]
    [Trait("Req", "REQ-402-10")]
    public async Task REQ402_10_a_well_formed_line_is_accepted_by_the_app_role_so_the_refusals_below_are_caused_by_the_broken_value()
    {
        var f = await FixtureAsync();
        await AssertAcceptedAsync(App, f.S.Tenant.Id, LineInsert, LineParams(f));
        await AssertAcceptedAsync(App, f.S.Tenant.Id, LineInsert, LineParams(f, ("dose_mode", null), ("dose_amount", null), ("dose_unit", null), ("dose_substance", null), ("dose_unit_decimals", null), ("dose_per", null))); // 量がまだない行（揃っていない中身）
    }

    [Theory]
    [Trait("Req", "REQ-402-2")]
    [Trait("Req", "REQ-402-10")]
    [Trait("Req", "REQ-402-12")]
    [InlineData("no-basis", Check)]
    [InlineData("no-per", Check)]
    [InlineData("no-unit", Check)]
    [InlineData("no-mode-but-amount", Check)]
    [InlineData("zero", Check)]
    [InlineData("negative", Check)]
    [InlineData("too-many-decimals", Check)]
    [InlineData("per-timing-with-amount", Check)]
    [InlineData("per-timing-daily", Check)]
    [InlineData("unit-not-for-the-drug", ForeignKey)]
    [InlineData("basis-not-of-the-unit", ForeignKey)]
    [InlineData("decimals-not-of-the-unit", ForeignKey)]
    [InlineData("drug-not-in-master", ForeignKey)]
    [InlineData("usage-without-duration", Check)]
    [InlineData("duration-zero", Check)]
    [InlineData("duration-1000", Check)]
    [InlineData("complete-without-dose", Check)]
    public async Task REQ402_2_10_12_a_line_without_unit_or_basis_with_a_unit_not_allowed_or_beyond_the_decimals_is_refused_by_the_database(string defect, string state)
    {
        var f = await FixtureAsync();
        var parameters = defect switch
        {
            "no-basis" => LineParams(f, ("dose_substance", null)),
            "no-per" => LineParams(f, ("dose_per", null)),
            "no-unit" => LineParams(f, ("dose_unit", null)),
            "no-mode-but-amount" => LineParams(f, ("dose_mode", null)),
            "zero" => LineParams(f, ("dose_amount", 0m)),
            "negative" => LineParams(f, ("dose_amount", -1m)),
            "too-many-decimals" => LineParams(f, ("dose_amount", 1.25m)),
            "per-timing-with-amount" => LineParams(f, ("dose_mode", "per_timing")),
            "per-timing-daily" => LineParams(f, ("dose_mode", "per_timing"), ("dose_amount", null), ("dose_per", "daily")),
            "unit-not-for-the-drug" => LineParams(f, ("dose_unit", "unit"), ("dose_unit_decimals", (short)0), ("dose_amount", 2m)),
            "basis-not-of-the-unit" => LineParams(f, ("dose_substance", "ingredient")),
            "decimals-not-of-the-unit" => LineParams(f, ("dose_unit_decimals", (short)3), ("dose_amount", 1.125m)),
            "drug-not-in-master" => LineParams(f, ("drug_code", "ZX9999")),
            "usage-without-duration" => LineParams(f, ("duration_value", null)),
            "duration-zero" => LineParams(f, ("duration_value", 0)),
            "duration-1000" => LineParams(f, ("duration_value", 1000)),
            _ => LineParams(f, ("content_id", f.Content1), ("content_complete", true), ("line_no", (short)9), ("dose_mode", null), ("dose_amount", null), ("dose_unit", null), ("dose_substance", null), ("dose_unit_decimals", null), ("dose_per", null)),
        };
        // complete-without-dose：揃った中身（content_complete = true）に量のない行は CHECK で止まる
        await AssertRejectedAsync(App, f.S.Tenant.Id, LineInsert, parameters, state);
    }

    [Theory]
    [Trait("Req", "REQ-402-13")]
    [InlineData("morning", "6", true)]
    [InlineData("lunch", "6", false)]
    [InlineData("morning", "0", false)]
    [InlineData("morning", "6.5", false)] // 単位（unit）は小数0桁
    public async Task REQ402_13_a_timing_dose_is_only_accepted_on_a_per_timing_line_with_a_known_timing_and_a_positive_amount_within_the_decimals(string timing, string amount, bool accepted)
    {
        var f = await FixtureAsync();
        var t = f.S.Tenant.Id;
        var line = LineParams(f, ("drug_code", DrugInsulin), ("drug_name", "架空インスリン注"), ("dose_mode", "per_timing"), ("dose_amount", null), ("dose_unit", "unit"), ("dose_unit_decimals", (short)0));
        const string InsertTiming = """
            INSERT INTO orders.prescription_line_timing_dose (tenant_id, content_id, line_no, line_dose_mode, unit_decimals, timing, amount)
            VALUES (@tenant_id, @content_id, 9, 'per_timing', 0, @timing, @amount)
            """;
        PostgresException? error = null;
        await InTransactionAsync(App, t, async (c, tx) =>
        {
            Assert.Equal(1, await ExecAsync(c, tx, LineInsert, line));
            try
            {
                await ExecAsync(c, tx, InsertTiming, ("tenant_id", t), ("content_id", f.IncompleteContent1), ("timing", timing), ("amount", decimal.Parse(amount, CultureInfo.InvariantCulture)));
            }
            catch (PostgresException e)
            {
                error = e;
            }
        });
        Assert.Equal(accepted, error is null);
        if (!accepted) Assert.Equal(Check, error!.SqlState);

        // 一律の量の行（uniform）には時点ごとの量を付けられない
        await InTransactionAsync(App, t, async (c, tx) =>
        {
            Assert.Equal(1, await ExecAsync(c, tx, LineInsert, LineParams(f)));
            var e = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(c, tx, InsertTiming, ("tenant_id", t), ("content_id", f.IncompleteContent1), ("timing", "morning"), ("amount", 6m)));
            Assert.Equal(ForeignKey, e.SqlState);
        });
    }

    // ---------- 医療機関の分離（REQ-703） ----------

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-011")]
    public async Task ISO_the_app_role_sees_and_writes_prescription_and_master_rows_only_of_its_own_tenant()
    {
        var f = await FixtureAsync();
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await SeedMastersAsync(other.Tenant);
        foreach (var table in new[] { "prescription", "prescription_content", "prescription_line", "prescription_draft", "prescription_version", "drug", "drug_unit", "usage", "master_release", "master_current" })
        {
            long seen = -1;
            await InTransactionAsync(App, other.Tenant.Id, async (c, tx) =>
            {
                await using var command = new NpgsqlCommand($"SELECT count(*) FROM orders.{table} WHERE tenant_id = @t", c, tx);
                command.Parameters.AddWithValue("t", f.S.Tenant.Id);
                seen = Convert.ToInt64(await command.ExecuteScalarAsync(Ct), CultureInfo.InvariantCulture);
            });
            Assert.Equal(0, seen);
        }

        // 別の医療機関の ID で中身を足せない（行単位のセキュリティ）
        await AssertRejectedAsync(App, other.Tenant.Id, InsertContent,
            P(("t", f.S.Tenant.Id), ("rx", f.Rx1), ("p", Guid.Parse(f.P1)), ("complete", false), ("by", f.S.PhysicianStaff.StaffId)), Privilege, ForeignKey);
    }
}
