using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 検査の指示の表（orders スキーマ。設計メモ 5節・11.1 の LO-1・LO-2、ADR-0036・ADR-0042）の、DB での守りの受入試験（#532、リスクA）。実装より先に qa が書いた。実装前なので Status=Pending。
/// 受入条件：「受付の患者と指示の患者が一致しなければ保存できない（複合の外部キー）」「確定した指示はアプリの接続から UPDATE・DELETE できない」
/// 「検査マスタの行は所有者でも書き換え・削除できない」「同じ検査の二度入れ、日付の CHECK は DB も拒む」「複合の外部キーの列の NULL は拒む（MATCH SIMPLE の穴）」。
/// 設計メモが決めていなくて推測した点：中身の created_at・created_by は明示で入れる。SQLSTATE は標準の 23xxx・42501 を使い、トリガーの独自の符号（ZR 系）は問わない（拒まれることだけ見る）。
/// 起動時の確かめ（DatabaseRoleGuard）と関門のファイルへの表の追加は、既存の DatabasePrivilegeRulesGateTests の形が実装の PR で確かめる。
/// </summary>
public sealed class Issue532LabOrderDatabaseTests : Issue532LabTestBase
{
    private const string NotNull = "23502";
    private const string Check = "23514";
    private const string ForeignKey = "23503";
    private const string Unique = "23505";
    private const string Privilege = "42501";

    private string App => Root.Database.ConnectionString;

    private string Owner => Root.Database.OwnerConnectionString;

    private sealed record Fx(LabCtx C, Guid Order1, Guid Version1, Guid Content1, Guid Order2, Guid Content2, string ServiceDate1, Guid Free);

    private async Task<Fx> FixtureAsync()
    {
        var c = await TwoLabPatientsAsync();
        var (o1, v1) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1);
        var (o2, v2) = await FinalizedLabAsync(c.S, c.M, c.P2, c.E2);
        async Task<Guid> ContentOf(string v) => (Guid)(await ScalarAdminAsync("SELECT content_id FROM orders.lab_order_version WHERE id = @v", ("v", Guid.Parse(v))))!;
        var date = (string)(await ScalarAdminAsync("SELECT service_date::text FROM orders.lab_order WHERE id = @o", ("o", Guid.Parse(o1))))!;
        // 下書きも版も指していない、揃っていない中身（行を足せる）
        var free = (Guid)(await ScalarAdminAsync("""
            INSERT INTO orders.lab_order_content (id, tenant_id, lab_order_id, patient_id, order_service_date, complete, created_at, created_by)
            VALUES (gen_random_uuid(), @t, @o, @p, @d::date, false, now(), @by) RETURNING id
            """, ("t", c.S.Tenant.Id), ("o", Guid.Parse(o1)), ("p", Guid.Parse(c.P1)), ("d", date), ("by", c.S.PhysicianStaff.StaffId)))!;
        return new Fx(c, Guid.Parse(o1), Guid.Parse(v1), await ContentOf(v1), Guid.Parse(o2), await ContentOf(v2), date, free);
    }

    private static async Task<PostgresException?> TryAsync(string connectionString, Guid tenant, string sql, params (string Name, object? Value)[] parameters)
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
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException e)
        {
            return e;
        }
        finally
        {
            await tx.RollbackAsync(Ct); // どの試験も行を残さない
        }
    }

    private async Task AssertRejectedAsync(Fx f, string sql, string[] allowed, params (string Name, object? Value)[] parameters)
    {
        var error = await TryAsync(App, f.C.S.Tenant.Id, sql, parameters);
        Assert.True(error is not null, $"拒まれなかった：{sql}");
        if (allowed.Length > 0) Assert.Contains(error!.SqlState, allowed);
    }

    private async Task AssertAcceptedAsync(Fx f, string sql, params (string Name, object? Value)[] parameters)
    {
        var error = await TryAsync(App, f.C.S.Tenant.Id, sql, parameters);
        Assert.True(error is null, $"拒まれた（{error?.SqlState} {error?.MessageText}）：{sql}");
    }

    private const string InsertContent = """
        INSERT INTO orders.lab_order_content (id, tenant_id, lab_order_id, patient_id, order_service_date, timing, scheduled_on, destination, complete, created_at, created_by)
        VALUES (gen_random_uuid(), @t, @o, @p, @d::date, @timing, @on::date, @dest, @complete, now(), @by)
        """;

    private static (string, object?)[] ContentArgs(Fx f, Guid? order = null, Guid? patient = null, string? date = null, string? timing = "same_day", string? on = null, string? dest = "inside", bool complete = true) =>
    [
        ("t", f.C.S.Tenant.Id), ("o", order ?? f.Order1), ("p", patient ?? Guid.Parse(f.C.P1)), ("d", date ?? f.ServiceDate1),
        ("timing", timing), ("on", on), ("dest", dest), ("complete", complete), ("by", f.C.S.PhysicianStaff.StaffId),
    ];

    // ---------- LO-1：中身の守り ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-410-6")]
    public async Task LO1_a_content_row_is_accepted_when_consistent_and_refused_for_another_patient_another_service_date_or_a_missing_key_column()
    {
        var f = await FixtureAsync();
        await AssertAcceptedAsync(f, InsertContent, ContentArgs(f));
        await AssertRejectedAsync(f, InsertContent, [ForeignKey], ContentArgs(f, patient: Guid.Parse(f.C.P2))); // 別の患者の中身を P1 の指示に
        await AssertRejectedAsync(f, InsertContent, [ForeignKey], ContentArgs(f, order: f.Order2)); // P1 の患者で P2 の指示に
        await AssertRejectedAsync(f, InsertContent, [ForeignKey], ContentArgs(f, date: "2001-01-01"));
        await AssertRejectedAsync(f, InsertContent, [NotNull], ContentArgs(f, patient: Guid.Empty).Select(a => a.Item1 == "p" ? ("p", (object?)null) : a).ToArray());
        await AssertRejectedAsync(f, InsertContent, [NotNull], ContentArgs(f).Select(a => a.Item1 == "d" ? ("d", (object?)null) : a).ToArray());
        await AssertRejectedAsync(f, InsertContent, [NotNull], ContentArgs(f).Select(a => a.Item1 == "o" ? ("o", (object?)null) : a).ToArray());
        await AssertRejectedAsync(f, InsertContent, [NotNull], ContentArgs(f).Select(a => a.Item1 == "t" ? ("t", (object?)null) : a).ToArray());
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-410-2")]
    public async Task LO1_checks_refuse_a_date_without_a_day_a_day_that_is_not_after_the_order_day_a_day_without_date_timing_and_a_complete_content_that_is_not_complete()
    {
        var f = await FixtureAsync();
        var after = Iso(f.ServiceDate1, 3);
        await AssertAcceptedAsync(f, InsertContent, ContentArgs(f, timing: "date", on: after));
        await AssertAcceptedAsync(f, InsertContent, ContentArgs(f, timing: null, dest: null, complete: false)); // 選ぶ前の下書き
        await AssertRejectedAsync(f, InsertContent, [Check], ContentArgs(f, timing: "date", on: null));
        await AssertRejectedAsync(f, InsertContent, [Check], ContentArgs(f, timing: "date", on: f.ServiceDate1)); // 指示の日と同じ日
        await AssertRejectedAsync(f, InsertContent, [Check], ContentArgs(f, timing: "date", on: "2001-01-01")); // 指示の日より前
        await AssertRejectedAsync(f, InsertContent, [Check], ContentArgs(f, timing: "next_visit", on: after));
        await AssertRejectedAsync(f, InsertContent, [Check], ContentArgs(f, timing: null, dest: "inside", on: after));
        await AssertRejectedAsync(f, InsertContent, [Check], ContentArgs(f, timing: "tomorrow"));
        await AssertRejectedAsync(f, InsertContent, [Check], ContentArgs(f, dest: "home"));
        await AssertRejectedAsync(f, InsertContent, [Check], ContentArgs(f, timing: null, complete: true));
        await AssertRejectedAsync(f, InsertContent, [Check], ContentArgs(f, dest: null, complete: true));
    }

    private const string InsertItem = """
        INSERT INTO orders.lab_order_item (tenant_id, content_id, content_complete, item_no, test_release_id, test_code, test_name)
        VALUES (@t, @c, @cc, @n, @r, @code, @name)
        """;

    private static (string, object?)[] ItemArgs(Fx f, Guid content, int no, string code, bool complete = false, Guid? release = null) =>
    [
        ("t", f.C.S.Tenant.Id), ("c", content), ("cc", complete), ("n", no), ("r", release ?? f.C.M.Release), ("code", code), ("name", "写しの名前"),
    ];

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-410-1")]
    public async Task LO1_an_item_must_point_to_a_test_of_the_given_release_and_the_same_test_cannot_be_twice_in_one_content_and_the_item_number_is_bounded()
    {
        var f = await FixtureAsync();
        await AssertAcceptedAsync(f, InsertItem, ItemArgs(f, f.Free, 1, Hba1c));
        await AssertRejectedAsync(f, InsertItem, [ForeignKey], ItemArgs(f, f.Free, 1, "ZL9999")); // マスタにない符号
        await AssertRejectedAsync(f, InsertItem, [ForeignKey], ItemArgs(f, f.Free, 1, Hba1c, release: Guid.NewGuid())); // 版がない
        await AssertRejectedAsync(f, InsertItem, [ForeignKey], ItemArgs(f, f.Free, 1, Hba1c, complete: true)); // 中身の complete と合わない
        await AssertRejectedAsync(f, InsertItem, [Check], ItemArgs(f, f.Free, 0, Hba1c));
        await AssertRejectedAsync(f, InsertItem, [Check], ItemArgs(f, f.Free, 51, Hba1c));
        await AssertRejectedAsync(f, InsertItem, [NotNull], ItemArgs(f, f.Free, 1, Hba1c).Select(a => a.Item1 == "r" ? ("r", (object?)null) : a).ToArray());
        await AssertRejectedAsync(f, InsertItem, [NotNull], ItemArgs(f, f.Free, 1, Hba1c).Select(a => a.Item1 == "code" ? ("code", (object?)null) : a).ToArray());

        // 同じ中身に同じ検査を別の行番号で二度入れる
        var twice = """
            INSERT INTO orders.lab_order_item (tenant_id, content_id, content_complete, item_no, test_release_id, test_code, test_name)
            VALUES (@t, @c, false, 1, @r, @code, 'a'), (@t, @c, false, 2, @r, @code, 'b')
            """;
        await AssertRejectedAsync(f, twice, [Unique], ("t", f.C.S.Tenant.Id), ("c", f.Free), ("r", f.C.M.Release), ("code", Hba1c));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-410-3")]
    public async Task LO2_the_seal_refuses_an_item_added_to_a_content_that_a_version_or_a_draft_already_points_to()
    {
        var f = await FixtureAsync();
        var inVersion = await TryAsync(App, f.C.S.Tenant.Id, InsertItem.Replace("@cc", "true"), ("t", f.C.S.Tenant.Id), ("c", f.Content1), ("n", 9), ("r", f.C.M.Release), ("code", Urine), ("name", "尿一般"));
        Assert.NotNull(inVersion);
        var draftContent = (Guid)(await ScalarAdminAsync("SELECT content_id FROM orders.lab_order_draft WHERE lab_order_id = @o", ("o", f.Order1)))!;
        var inDraft = await TryAsync(App, f.C.S.Tenant.Id, InsertItem.Replace("@cc", "false"), ("t", f.C.S.Tenant.Id), ("c", draftContent), ("n", 9), ("r", f.C.M.Release), ("code", Urine), ("name", "尿一般"));
        Assert.NotNull(inDraft);
    }

    // ---------- LO-2：確定した版は書き換え・削除できない（REQ-320 の3、ADR-0024） ----------

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-410-3")]
    [Trait("Hazard", "HZ-103")]
    [InlineData("UPDATE orders.lab_order_version SET finalized_at = now()")]
    [InlineData("UPDATE orders.lab_order_version SET content_id = gen_random_uuid()")]
    [InlineData("DELETE FROM orders.lab_order_version")]
    [InlineData("TRUNCATE orders.lab_order_version CASCADE")]
    [InlineData("UPDATE orders.lab_order SET patient_id = gen_random_uuid()")]
    [InlineData("UPDATE orders.lab_order SET encounter_id = gen_random_uuid()")]
    [InlineData("DELETE FROM orders.lab_order")]
    [InlineData("UPDATE orders.lab_order_content SET timing = 'same_day'")]
    [InlineData("UPDATE orders.lab_order_content SET destination = 'inside'")]
    [InlineData("DELETE FROM orders.lab_order_content")]
    [InlineData("UPDATE orders.lab_order_item SET test_code = 'ZL9003'")]
    [InlineData("UPDATE orders.lab_order_item SET test_name = '別の名前'")]
    [InlineData("DELETE FROM orders.lab_order_item")]
    [InlineData("TRUNCATE orders.lab_order_item")]
    public async Task LO2_the_application_role_cannot_update_delete_or_truncate_finalized_lab_order_rows(string sql)
    {
        var f = await FixtureAsync();
        await AssertRejectedAsync(f, sql, [Privilege]);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-410-3")]
    public async Task LO2_a_cancellation_row_is_append_only_and_one_per_order_and_the_author_must_be_the_canceller()
    {
        var f = await FixtureAsync();
        var versionNumber = 1;
        const string insert = """
            INSERT INTO orders.lab_order_cancellation (tenant_id, lab_order_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason, cancelled_by, cancelled_at, cancel_request_id)
            VALUES (@t, @o, @p, @a, @v, @n, @cause, @reason, @by, now(), @r)
            """;
        (string, object?)[] Args(Guid order, Guid patient, Guid version, Guid author, Guid by, string cause = "mixup") =>
        [
            ("t", f.C.S.Tenant.Id), ("o", order), ("p", patient), ("a", author), ("v", version), ("n", versionNumber), ("cause", cause),
            ("reason", "別の患者の指示だった"), ("by", by), ("r", Guid.NewGuid()),
        ];
        var doctor = f.C.S.PhysicianStaff.StaffId;
        await AssertAcceptedAsync(f, insert, Args(f.Order1, Guid.Parse(f.C.P1), f.Version1, doctor, doctor));
        await AssertRejectedAsync(f, insert, [ForeignKey], Args(f.Order1, Guid.Parse(f.C.P2), f.Version1, doctor, doctor)); // 別の患者
        await AssertRejectedAsync(f, insert, [ForeignKey], Args(f.Order2, Guid.Parse(f.C.P2), f.Version1, doctor, doctor)); // 別の指示の版
        await AssertRejectedAsync(f, insert, [Check], Args(f.Order1, Guid.Parse(f.C.P1), f.Version1, doctor, Guid.NewGuid())); // 書き手でない人の取消
        await AssertRejectedAsync(f, insert, [Check], Args(f.Order1, Guid.Parse(f.C.P1), f.Version1, doctor, doctor, "whim"));
        await AssertRejectedAsync(f, "UPDATE orders.lab_order_cancellation SET reason = 'x'", [Privilege]);
        await AssertRejectedAsync(f, "DELETE FROM orders.lab_order_cancellation", [Privilege]);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-410-3")]
    public async Task LO2_a_second_cancellation_for_the_same_order_is_refused_by_the_primary_key()
    {
        var f = await FixtureAsync();
        var doctor = f.C.S.PhysicianStaff.StaffId;
        const string insert = """
            INSERT INTO orders.lab_order_cancellation (tenant_id, lab_order_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason, cancelled_by, cancelled_at, cancel_request_id)
            VALUES (@t, @o, @p, @a, @v, 1, 'mixup', '理由', @a, now(), @r), (@t, @o, @p, @a, @v, 1, 'mixup', '理由', @a, now(), gen_random_uuid())
            """;
        await AssertRejectedAsync(f, insert, [Unique], ("t", f.C.S.Tenant.Id), ("o", f.Order1), ("p", Guid.Parse(f.C.P1)), ("a", doctor), ("v", f.Version1), ("r", Guid.NewGuid()));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-410-3")]
    public async Task LO2_a_draft_cannot_point_to_a_content_of_another_order_or_patient_and_the_protected_columns_of_a_draft_cannot_be_changed()
    {
        var f = await FixtureAsync();
        var draftOrder = f.Order1;
        await AssertRejectedAsync(f, "UPDATE orders.lab_order_draft SET content_id = @c WHERE lab_order_id = @o", [ForeignKey, "23514"], ("c", f.Content2), ("o", draftOrder));
        await AssertRejectedAsync(f, "UPDATE orders.lab_order_draft SET patient_id = @p WHERE lab_order_id = @o", [], ("p", Guid.Parse(f.C.P2)), ("o", draftOrder));
        await AssertRejectedAsync(f, "UPDATE orders.lab_order_draft SET author = gen_random_uuid() WHERE lab_order_id = @o", [], ("o", draftOrder));
        await AssertRejectedAsync(f, "UPDATE orders.lab_order_draft SET finalized_version_id = NULL WHERE lab_order_id = @o", [], ("o", draftOrder)); // 確定した印は外せない
        await AssertRejectedAsync(f, "UPDATE orders.lab_order_draft SET discarded_at = now(), discarded_by = author WHERE lab_order_id = @o", [], ("o", draftOrder)); // 確定した下書きは破棄できない
        await AssertRejectedAsync(f, "DELETE FROM orders.lab_order_draft", [Privilege]);
        await AssertRejectedAsync(f, "UPDATE orders.lab_order_draft SET version_number = 2 WHERE lab_order_id = @o", [], ("o", draftOrder)); // 版1だけ（3.5）
    }

    // ---------- 検査マスタの版の不変（LO-2、ADR-0036 の決定2、ADR-0039） ----------

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-410-1")]
    [InlineData("UPDATE orders.lab_test SET name = '書き換え'")]
    [InlineData("UPDATE orders.lab_test SET available = NOT available")]
    [InlineData("DELETE FROM orders.lab_test")]
    [InlineData("TRUNCATE orders.lab_test")]
    public async Task LO2_lab_master_rows_cannot_be_updated_deleted_or_truncated_even_by_the_owner_and_never_by_the_application_role(string sql)
    {
        var f = await FixtureAsync();
        Assert.NotNull(await TryAsync(Owner, f.C.S.Tenant.Id, sql));
        Assert.NotNull(await TryAsync(App, f.C.S.Tenant.Id, sql));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-410-1")]
    public async Task LO2_a_lab_test_row_cannot_be_put_into_a_release_of_another_kind_and_the_code_format_is_checked()
    {
        var f = await FixtureAsync();
        var drugRelease = (await SeedMastersAsync(f.C.S.Tenant, "2026.12.9")).DrugRelease;
        const string insert = """
            INSERT INTO orders.lab_test (tenant_id, release_id, release_kind, code, name, name_kana, specimen, available)
            VALUES (@t, @r, @k, @c, '検査', 'ケンサ', @sp, true)
            """;
        (string, object?)[] Args(Guid release, string kind, string code, string specimen = "blood") =>
            [("t", f.C.S.Tenant.Id), ("r", release), ("k", kind), ("c", code), ("sp", specimen)];
        Assert.Null(await TryAsync(Owner, f.C.S.Tenant.Id, insert, Args(f.C.M.Release, "lab", "ZL9100")));
        Assert.NotNull(await TryAsync(Owner, f.C.S.Tenant.Id, insert, Args(drugRelease, "lab", "ZL9100"))); // 薬の版に検査は入れられない
        Assert.NotNull(await TryAsync(Owner, f.C.S.Tenant.Id, insert, Args(f.C.M.Release, "lab", "XX9100")));
        Assert.NotNull(await TryAsync(Owner, f.C.S.Tenant.Id, insert, Args(f.C.M.Release, "lab", "ZL910")));
        Assert.NotNull(await TryAsync(Owner, f.C.S.Tenant.Id, insert, Args(f.C.M.Release, "lab", "ZL9100", "saliva")));
    }

    // ---------- 医療機関の分離（HZ-011） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-011")]
    public async Task LO_another_medical_institution_connection_sees_no_lab_rows_and_cannot_write_rows_for_this_one()
    {
        var f = await FixtureAsync();
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        foreach (var table in new[] { "lab_order", "lab_order_content", "lab_order_item", "lab_order_version", "lab_order_draft", "lab_set", "lab_set_item", "lab_order_cancellation" })
        {
            await using var connection = new NpgsqlConnection(App);
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
            {
                set.Parameters.AddWithValue("t", other.Tenant.Id.ToString());
                await set.ExecuteScalarAsync(Ct);
            }

            await using var count = new NpgsqlCommand($"SELECT count(*) FROM orders.{table}", connection, tx);
            Assert.Equal(0L, Convert.ToInt64(await count.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture));
            await tx.RollbackAsync(Ct);
        }

        // 別の医療機関の接続で、この医療機関の指示・患者を指す行を入れられない
        var error = await TryAsync(App, other.Tenant.Id, InsertContent, ContentArgs(f));
        Assert.NotNull(error);
        Assert.Equal(2L, await CountLabOrdersAsync(f.C.S.Tenant));
        Assert.Equal(0L, await CountLabOrdersAsync(other.Tenant));
    }
}
