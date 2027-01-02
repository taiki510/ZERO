using Npgsql;

namespace Zero.Api.Tests.DatabaseVersion;

/// <summary>
/// UP-04 のうち、アプリの起動（#1679、docs/specs/upgrade-and-rollback.md 3.3）。DB に当たった移行と、アプリに入っている移行が1つでも違えば起動しない。実装前の受入テスト。
/// 実装の PR で Status=Pending を外す。照らしを外す・カタログから拾うのをやめて自分の並びだけを見る、の2つの変異で落ちることは、実装の PR で確かめる。
/// </summary>
[Trait("Issue", "1679")]
[Trait("Req", "UP-04")]
public sealed class Issue1679StartupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Modules => [.. VersionedSite.Modules];

    [Theory]
    [MemberData(nameof(Modules))]
    [Trait("Status", "Pending")]
    public async Task UP04_the_app_does_not_start_when_any_one_migration_of_a_module_is_missing(string schema)
    {
        await using var site = await VersionedSite.CreateAsync();
        var applied = (await site.AppliedAsync()).Where(a => a.Schema == schema).ToList();

        // 最後の1つ（移行の忘れ・途中で止まった）と、最初の1つ（最後の移行だけを比べる照らしでは見えない）
        foreach (var missing in new[] { applied[^1], applied[0] }.Distinct().Select(Mismatch.Missing))
        {
            await site.BreakAsync(missing);
            await site.AssertRefusesToStartAsync(missing);
            await site.RepairAsync(missing);
        }
    }

    [Theory]
    [MemberData(nameof(Modules))]
    [Trait("Status", "Pending")]
    public async Task UP04_the_app_does_not_start_when_a_known_module_has_a_migration_it_does_not_know(string schema)
    {
        // 前の版のアプリを、新しくなった DB につないだ場面。依頼番号を足した移行の後に前の版が動くと、番号のない指示ができる（#1683 の2。orders の行）
        await using var site = await VersionedSite.CreateAsync();
        var newer = Mismatch.Unknown(schema);

        await site.BreakAsync(newer);

        await site.AssertRefusesToStartAsync(newer);
    }

    [Fact]
    [Trait("Status", "Pending")]
    public async Task UP04_an_unknown_migration_is_found_even_when_its_name_sorts_before_the_ones_the_app_knows()
    {
        // 名前の順では自分の最後の移行より前に入る（別のブランチで先に作られた移行など）。最後の移行だけ・件数だけを比べる照らしでは見えない
        await using var site = await VersionedSite.CreateAsync();
        var inserted = Mismatch.Unknown("records", "20261201000000_KakuuEarlierChange");
        var missing = Mismatch.Missing((await site.AppliedAsync()).First(a => a.Schema == "records"));

        await site.BreakAsync(inserted);
        await site.AssertRefusesToStartAsync(inserted);

        await site.BreakAsync(missing); // 件数は元と同じ
        await site.AssertRefusesToStartAsync(inserted, missing);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [Trait("Status", "Pending")]
    public async Task UP04_the_app_does_not_start_when_only_a_module_it_does_not_know_was_added(bool grantedToTheApp)
    {
        // 知っているモジュールの履歴はすべて一致する。前の版が、増えたモジュール（例：文書）を知らないまま動くのを止める（3.3 の3つ目）
        await using var site = await VersionedSite.CreateAsync();
        var added = Mismatch.UnknownModule();
        await site.BreakAsync(added);
        if (grantedToTheApp)
            await site.ExecAsync($"GRANT USAGE ON SCHEMA {Mismatch.FutureSchema} TO zero_app; GRANT SELECT ON {Mismatch.FutureSchema}.__ef_migrations_history TO zero_app");

        await site.AssertRefusesToStartAsync(added);

        await site.ExecAsync($"DELETE FROM {Mismatch.FutureSchema}.__ef_migrations_history"); // 表だけがあって行がない（作ったところで止まった）
        await site.AssertRefusesToStartAsync(added);
    }

    [Theory]
    [MemberData(nameof(Modules))]
    [Trait("Status", "Pending")]
    public async Task UP04_the_app_does_not_start_when_the_history_of_a_module_is_absent_or_cannot_be_read(string schema)
    {
        await using var site = await VersionedSite.CreateAsync();
        foreach (var unreadable in new[] { Mismatch.NoTable(schema), Mismatch.UnreadableByApp(schema) })
        {
            await site.BreakAsync(unreadable);
            await site.AssertRefusesToStartAsync(unreadable);
            await site.RepairAsync(unreadable);
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    public async Task UP04_the_app_does_not_start_on_a_database_where_one_module_or_every_module_was_never_migrated()
    {
        // モジュールが丸ごとない（新しい版で増えたモジュールの移行を忘れた）。「まだ移行していない表は飛ばす」形を写すと通り抜ける（3.3）
        await using var site = await VersionedSite.CreateAsync();
        await site.ExecAsync("DROP SCHEMA care CASCADE");
        await site.AssertRefusesToStartAsync(new Mismatch("care が丸ごとない", ["care"], "", ""));

        await site.ExecAsync(string.Join(";", VersionedSite.Modules.Select(m => $"DROP SCHEMA IF EXISTS {m} CASCADE")));
        await site.AssertRefusesToStartAsync([.. VersionedSite.Modules.Select(m => new Mismatch($"{m} が丸ごとない", [m], "", ""))]);
    }

    [Fact]
    [Trait("Status", "Pending")]
    public async Task UP04_a_database_whose_migration_stopped_halfway_does_not_start_the_app_until_migrate_is_repeated()
    {
        // 本物の --migrate を Reception の途中で止める（下調べの V2・V3・V4 と同じ場面）
        await using var site = await VersionedSite.CreateAsync();
        var complete = await site.AppliedAsync();
        await site.ExecAsync(string.Join(";", VersionedSite.Modules.Select(m => $"DROP SCHEMA IF EXISTS {m} CASCADE")));
        await site.ExecAsync(
            """
            CREATE FUNCTION public.zz_test_stop() RETURNS event_trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF EXISTS (SELECT 1 FROM pg_event_trigger_ddl_commands() WHERE object_identity = 'reception.appointment') THEN RAISE EXCEPTION 'stopped for the test'; END IF;
            END $$;
            CREATE EVENT TRIGGER zz_test_stop ON ddl_command_end EXECUTE FUNCTION public.zz_test_stop();
            """);

        var (exit, _) = await site.RunAsync("", "--migrate");

        Assert.NotEqual(0, exit);
        await site.ExecAsync("DROP EVENT TRIGGER zz_test_stop; DROP FUNCTION public.zz_test_stop()"); // 関数を残すと、権限の確かめ（DatabaseRoleGuard）が先に止める
        var halfway = await site.AppliedAsync();
        Assert.Equal(complete.Where(a => a.Schema == "patients"), halfway.Where(a => a.Schema == "patients")); // 前のモジュールは新しい
        Assert.DoesNotContain(halfway, a => a.Schema == "records"); // 後ろのモジュールはまだない
        await site.AssertRefusesToStartAsync(new Mismatch("移行が途中で止まった", ["reception", "records", "care"], "", ""));

        // 照らしは --migrate には効かない。残りが当たれば起動する
        await site.RunOkAsync("", "--migrate");
        Assert.Equal(complete, await site.AppliedAsync());
        await site.AssertStartsAsync("残りの移行を当てた後");
    }

    [Fact]
    [Trait("Status", "Pending")]
    public async Task UP04_with_migrate_on_startup_the_check_runs_after_the_migration()
    {
        // 起動時の移行は、足りない移行は当てるが、知らない移行があっても何も言わない。移行の後に照らさないと、新しい DB に前の版がつながる
        await using var site = await VersionedSite.CreateAsync();
        foreach (var mismatch in new[] { Mismatch.Unknown("orders"), Mismatch.UnknownModule() })
        {
            await site.BreakAsync(mismatch);
            VersionedSite.AssertRefusal(await site.StartAsync(migrateOnStartup: true), mismatch);
            await site.RepairAsync(mismatch);
        }

        // 足りない移行は、起動時の移行が先に当てるので止めない（移行の前に照らすと、開発の環境が毎回止まる）
        await site.ExecAsync("DROP INDEX platform.ux_instance_single_row");
        await site.BreakAsync(Mismatch.Missing((await site.AppliedAsync()).Single(a => a.Id == "20261201041352_EnforceSingleInstanceRow")));
        var failure = await site.StartAsync(migrateOnStartup: true);
        Assert.True(failure is null, failure is null ? "" : VersionedSite.MessagesOf(failure));
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("LocalCompose")]
    [Trait("Status", "Pending")]
    public async Task UP04_the_check_runs_in_every_environment_that_can_be_started_here(string environment)
    {
        // Production は、会計連携の部品が模擬しかないので、DB を見る前に止まる（ReceiptSystemAdapterRegistration）。ここでは確かめられない
        await using var site = await VersionedSite.CreateAsync();
        var healthy = await site.StartAsync(environment: environment);
        Assert.True(healthy is null, $"対照：{environment} で、版の合う DB なら起動するはず。{(healthy is null ? "" : VersionedSite.MessagesOf(healthy))}");

        foreach (var mismatch in new[] { Mismatch.Missing((await site.AppliedAsync())[^1]), Mismatch.Unknown("orders"), Mismatch.UnknownModule(), Mismatch.NoTable("records") })
        {
            await site.BreakAsync(mismatch);
            VersionedSite.AssertRefusal(await site.StartAsync(environment: environment), mismatch);
            await site.RepairAsync(mismatch);
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    public async Task UP04_every_mismatch_is_named_when_there_are_several_and_nothing_else_is()
    {
        // 移行の忘れ（--migrate で直る）だけが出て、版の取り違えが隠れると、直し方を誤る
        await using var site = await VersionedSite.CreateAsync();
        var applied = await site.AppliedAsync();
        Mismatch[] mismatches =
            [Mismatch.Missing(applied.Last(a => a.Schema == "access")), Mismatch.Missing(applied.Last(a => a.Schema == "reception")), Mismatch.Unknown("orders"), Mismatch.UnknownModule(), Mismatch.NoTable("documents")];
        foreach (var mismatch in mismatches) await site.BreakAsync(mismatch);

        var failure = await site.StartAsync();

        VersionedSite.AssertRefusal(failure, mismatches);
        var message = VersionedSite.MessagesOf(failure!);
        foreach (var agreed in applied.Where(a => a.Schema is not ("documents") && !mismatches.Any(m => m.Names.Contains(a.Id)))) // 合っている移行は出さない（documents は全部が足りないので問わない）
            Assert.DoesNotContain(agreed.Id, message, StringComparison.Ordinal);
    }

    /// <summary>
    /// 崩す・直すの順番を入れ替えても、食い違いが1つでもある間は起動せず、なくなれば起動する（design-and-verification.md 3.5）。種は 1679。
    /// </summary>
    [Fact]
    [Trait("Status", "Pending")]
    public async Task UP04_in_any_order_of_breaking_and_repairing_the_app_starts_only_while_nothing_differs_seed_1679()
    {
        await using var site = await VersionedSite.CreateAsync();
        var applied = await site.AppliedAsync();
        Mismatch[] all =
        [
            Mismatch.Missing(applied.Last(a => a.Schema == "records")), Mismatch.Unknown("orders"), Mismatch.UnknownModule(), Mismatch.NoTable("patients"), Mismatch.UnreadableByApp("audit"),
        ];
        var random = new Random(1679);
        var plan = new List<Mismatch>(); // 同じ食い違いの1回目は崩す、2回目は直す
        var open = new List<Mismatch>();
        var clean = 0; // 食い違いがなくなった回数
        while (plan.Count < 16 || open.Count > 0 || clean < 2 || all.Any(m => !plan.Contains(m))) // どの食い違いも1回は試し、途中でも1回は全部直る
        {
            var next = open.Count > 0 && random.Next(2) == 0 ? open[random.Next(open.Count)] : all[random.Next(all.Length)];
            plan.Add(next);
            if (!open.Remove(next)) open.Add(next);
            if (open.Count == 0) clean++;
            Assert.True(plan.Count < 40, "種 1679 の列が長すぎる");
        }

        open.Clear();
        var done = new List<string>();
        foreach (var step in plan)
        {
            var repairing = open.Remove(step);
            await site.ExecAsync(repairing ? step.Repair : step.Break);
            if (!repairing) open.Add(step);
            done.Add((repairing ? "直す：" : "崩す：") + step.Title);
            var failure = await site.StartAsync();
            Assert.True(failure is null == (open.Count == 0), $"種 1679、{string.Join(" → ", done)} の後で、残る食い違い {open.Count} 件なのに、{(failure is null ? "起動した" : "止まった：" + VersionedSite.MessagesOf(failure))}");
            if (failure is not null) VersionedSite.AssertRefusal(failure, [.. open]);
        }
    }

    [Fact]
    public async Task UP04_the_app_starts_when_every_migration_matches()
    {
        // 照らしが正しい環境で誤って止めると、診療を始められない。今も成り立つので Status=Pending を付けない
        await using var site = await VersionedSite.CreateAsync();
        await site.AssertStartsAsync("移行がすべてそろった DB");
    }

    // ---- 実行用の利用者の権限（3.3 の「権限」） ----

    [Fact]
    [Trait("Status", "Pending")]
    public async Task UP04_the_app_login_reads_every_migration_history_and_cannot_write_any_of_them()
    {
        // 書けると、履歴に行を足して照らしをごまかせる
        await using var site = await VersionedSite.CreateAsync();
        var applied = await site.AppliedAsync();
        await using var app = new NpgsqlConnection(site.Database.ConnectionString);
        await app.OpenAsync(Ct);
        foreach (var schema in VersionedSite.Modules)
        {
            var table = $"{schema}.__ef_migrations_history";
            foreach (var write in new[]
                     {
                         $"INSERT INTO {table} (migration_id, product_version) VALUES ('{Mismatch.FutureMigration}', '10.0.0')",
                         $"UPDATE {table} SET product_version = product_version", $"DELETE FROM {table}", $"TRUNCATE {table}",
                     })
            {
                var refused = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(app, write));
                Assert.Equal((write, PostgresErrorCodes.InsufficientPrivilege), (write, refused.SqlState));
            }

            await using var read = new NpgsqlCommand($"SELECT count(*) FROM {table}", app);
            Assert.Equal((schema, (long)applied.Count(a => a.Schema == schema)), (schema, (long)(await read.ExecuteScalarAsync(Ct))!));
        }

        Assert.Equal(applied, await site.AppliedAsync());
    }

    [Fact]
    [Trait("Status", "Pending")]
    public async Task UP04_select_on_the_table_to_zero_app_is_the_only_grant_on_every_migration_history()
    {
        // PUBLIC・ログインの利用者への直接の付与・列単位・又貸し（GRANT OPTION）は、今までどおり禁じる
        await using var site = await VersionedSite.CreateAsync();

        var grants = await site.TextsAsync(
            """
            SELECT n.nspname || '：' || CASE WHEN a.grantee = 0 THEN 'PUBLIC' ELSE pg_get_userbyid(a.grantee) END || ' ' || a.privilege_type || a.kind || CASE WHEN a.is_grantable THEN '（又貸し可）' ELSE '' END
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            CROSS JOIN LATERAL (
              SELECT x.grantee, x.privilege_type, x.is_grantable, '' AS kind FROM aclexplode(c.relacl) x
              UNION ALL
              SELECT x.grantee, x.privilege_type, x.is_grantable, '（列 ' || t.attname || '）' FROM pg_attribute t CROSS JOIN LATERAL aclexplode(t.attacl) x WHERE t.attrelid = c.oid
            ) a
            WHERE c.relname = '__ef_migrations_history'
              AND (a.grantee = 0 OR pg_get_userbyid(a.grantee) IN ('zero_app', 'zero_app_login'))
            """);

        Assert.Equal(VersionedSite.Modules.Select(m => $"{m}：zero_app SELECT").Order(StringComparer.Ordinal), grants.Order(StringComparer.Ordinal));
    }

    private static async Task ExecAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
