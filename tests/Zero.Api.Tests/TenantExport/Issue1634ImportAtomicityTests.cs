using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Data;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 取り込みの失敗が何も残さず、同じ DB でやり直せること（#1634、リスクA）の受入試験。実装前の受入テスト（qa が実装より先に書いた）。
/// 設計メモ docs/specs/tenant-import-retry.md 9.2節の IR-1〜IR-6・IR-9・IR-11・IR-12 と、操作の順番を入れ替える試験（docs/process/design-and-verification.md 3.5）。
/// 推測した点は <see cref="Issue1634ImportRetryTestBase"/> の注。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "1634")]
public sealed partial class Issue1634ImportAtomicityTests : Issue1634ImportRetryTestBase
{
    // ======================= IR-1：段ごとの失敗 =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    [Trait("Req", "NFR-015")]
    public async Task IR1_a_failure_at_any_stage_leaves_every_table_as_before_and_the_same_export_is_imported_into_the_same_database_afterwards()
    {
        var a = await SeedEverySectionAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var (target, _, _) = await NewTargetUsedByAnotherClinicAsync();
        Assert.True(RowsOf(folder, "orders/master_reference.ndjson").Count >= 2, "場面に、参照するマスタが2つ以上ない（T3 の2つ目の失敗を起こせない）");

        var db = target.Database;
        var before = await WholeDatabaseAsync(db);
        var stages = new List<(string Stage, string Table, string On, string When, bool Deferred, string Rule)>
        {
            ("T2 医療機関の作成", "tenancy.tenant", "INSERT", "true", false, FailureRule),
            ("T3 マスタの2つ目の版", "orders.master_release", "INSERT", "(SELECT count(*) FROM orders.master_release r WHERE r.tenant_id = NEW.tenant_id) >= 1", false, "orders.master_load_failed"),
            ("T3 今の版の合わせ", "orders.master_current", "INSERT", "true", false, "orders.master_load_failed"),
        };
        foreach (var schema in new[] { "access", "patients", "reception", "records", "orders", "documents", "billing_link", "care" })
            stages.Add(($"T5 の部分 {schema}", await LastExportedTableWithRowsAsync(schema, a.Tenant.Id), "INSERT", "true", false, FailureRule));
        stages.Add(("T6 監査", "audit.audit_entry", "INSERT", "NEW.action = 'tenant_import'", false, FailureRule));
        stages.Add(("T7 遅らせた制約", "patients.patient", "INSERT", "true", true, FailureRule));
        stages.Add(("T8 有効化", "tenancy.tenant", "UPDATE", "true", false, FailureRule));
        stages.Add(("T8 成功の記録", "tenancy.import_event", "INSERT", "NEW.event = 'succeeded'", false, FailureRule));

        foreach (var (stage, table, on, when, deferred, rule) in stages)
        {
            var earlier = (await EventsAsync(db)).Count;
            await AddFailureAsync(db, table, on, when, deferred);

            var (exit, output) = await ImportAsync(target, folder);

            Assert.True(exit == 1, $"{stage}：終了コードが {exit}：{output}");
            Assert.Contains(RolledBack, output, StringComparison.Ordinal);
            await AssertNoContentLeaksAsync(target, a, output);
            AssertNothingChanged(before, await WholeDatabaseAsync(db), stage);
            AssertOneImport([.. (await EventsAsync(db)).Skip(earlier)], folder, a.Tenant.Id, "failed", rule);
            await RemoveFailureAsync(db);
        }

        var count = (await EventsAsync(db)).Count;
        await ImportOkAsync(target, folder);

        await AssertImportedAsync(target, a.Tenant.Id, "失敗の後のやり直し：");
        AssertOnlyRowsOfTenantWereAdded(before, await WholeDatabaseAsync(db), a.Tenant.Id);
        AssertOneImport([.. (await EventsAsync(db)).Skip(count)], folder, a.Tenant.Id, "succeeded");
    }

    /// <summary>その部分の、書き出す表（試験の目録）のうち、場面に行のある最後の表。</summary>
    private async Task<string> LastExportedTableWithRowsAsync(string schema, Guid tenant)
    {
        foreach (var table in TenantExportTableCatalog.Tables.Where(t => t.Value.Kind == TenantExportTableCatalog.Kind.Exported).Select(t => t.Key)
                     .Where(t => t.StartsWith(schema + ".", StringComparison.Ordinal)).Reverse())
        {
            if (await CountAsync(Root.Database, $"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", tenant)) > 0) return table;
        }

        throw new Xunit.Sdk.XunitException($"場面に {schema} の行がない（この部分の失敗を起こせない）");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    public async Task IR1_an_export_refused_before_the_import_starts_writes_nothing_not_even_the_import_record()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = Clone(await ExportOkAsync(a.Tenant));
        Rewrite(folder, "patients/demographics_version.ndjson", rows => { rows[0]["address"] = "架空県の別の住所"; return rows; }, fixManifest: false);
        var target = await NewTargetAsync();
        var before = await WholeDatabaseAsync(target.Database);

        var (exit, output) = await ImportAsync(target, folder);

        Assert.Equal(1, exit);
        Assert.Contains("file.hash_mismatch", output, StringComparison.Ordinal);
        AssertNothingChanged(before, await WholeDatabaseAsync(target.Database), "検証で拒んだ後");
        Assert.Empty(await EventsAsync(target.Database));
    }

    // ======================= IR-2：途中で接続が切れる =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    public async Task IR2_a_connection_killed_in_the_middle_of_the_data_leaves_nothing_and_the_import_can_be_run_again()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var (target, _, _) = await NewTargetUsedByAnotherClinicAsync();
        var db = target.Database;
        var before = await WholeDatabaseAsync(db);
        var earlier = (await EventsAsync(db)).Count;
        // 自分の接続を切るトリガー。切る権限は管理用の利用者のもの（SECURITY DEFINER）を使う
        await ExecAsync(db, """
            CREATE FUNCTION public.issue1634_die() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $f$
            BEGIN PERFORM pg_terminate_backend(pg_backend_pid()); PERFORM pg_sleep(10); RETURN NEW; END $f$;
            CREATE TRIGGER issue1634_die BEFORE INSERT ON records.record_version FOR EACH ROW EXECUTE FUNCTION public.issue1634_die();
            """);

        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit == 1, $"終了コードが {exit}：{output}");
        AssertNothingChanged(before, await WholeDatabaseAsync(db), "接続が切れた後");
        var events = (await EventsAsync(db)).Skip(earlier).ToList();
        Assert.Equal("started", events[0].Event);
        Assert.DoesNotContain(events, e => e.Event == "succeeded");

        await ExecAsync(db, "DROP FUNCTION public.issue1634_die() CASCADE");
        await ImportOkAsync(target, folder);
        await AssertImportedAsync(target, a.Tenant.Id);
        AssertOnlyRowsOfTenantWereAdded(before, await WholeDatabaseAsync(db), a.Tenant.Id);
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    public async Task IR2_an_import_whose_end_was_never_recorded_is_reported_and_does_not_block_the_next_import()
    {
        // プロセスが落ちると started だけが残る（8節）。その形を所有者の接続で作る
        var (tenant, _, _, _, _) = await SeedLightAsync();
        var folder = await ExportOkAsync(tenant);
        var target = await NewTargetAsync();
        await ExecAsync(target.Database, """
            INSERT INTO tenancy.import_event (id, import_id, event, export_id, manifest_sha256, target_tenant_id, clock_tolerance_minutes)
            VALUES (gen_random_uuid(), gen_random_uuid(), 'started', gen_random_uuid(), repeat('0', 64), @t, 10)
            """, ("t", tenant.Id));

        var (exit, output) = await ImportAsync(target, folder);

        Assert.True(exit == 0, output);
        Assert.Contains("終わりの記録がない", output, StringComparison.Ordinal);
        Assert.Equal(1, (await EventsAsync(target.Database)).Count(e => e.Event == "succeeded"));
    }

    // ======================= IR-3：コミットの結果が分からない =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IR3_after_an_unknown_commit_outcome_the_same_command_ends_with_exactly_one_import(bool committed)
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var target = await NewTargetAsync();
        var db = target.Database;
        var before = await WholeDatabaseAsync(db);
        var cut = 0;

        var (exit, output) = await ImportWithAsync(target, folder, services => services.Add(Committer(async (transaction, commit) =>
        {
            // 医療機関の行が見えるトランザクション＝取り込みの本体。ほかのコミット（始まりの記録など）には効かせない
            await using var probe = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM tenancy.tenant WHERE id = @t)", transaction.Connection, transaction);
            probe.Parameters.AddWithValue("t", a.Tenant.Id);
            var isImport = (bool)(await probe.ExecuteScalarAsync(CancellationToken.None))!;
            if (!isImport)
            {
                await commit();
                return;
            }

            cut++;
            if (committed) await commit();
            throw new NpgsqlException("試験：COMMIT のところで接続が切れた", new IOException("接続が切れた（試験）"));
        })));

        Assert.Equal(1, cut);
        Assert.True(exit == 2, $"終了コードが {exit}：{output}");
        Assert.Contains(RunTheSameCommandAgain, output, StringComparison.Ordinal);
        Assert.DoesNotContain(await EventsAsync(db), e => e.Event == "failed"); // 入っていることがあるので、失敗とは書かない
        if (committed) await AssertImportedAsync(target, a.Tenant.Id);
        else AssertNothingChanged(before, await WholeDatabaseAsync(db), "コミットの前に切れた後");

        var (again, secondOutput) = await ImportAsync(target, folder);

        Assert.Equal(committed ? 1 : 0, again);
        if (committed)
        {
            Assert.Contains(AlreadyExists, secondOutput, StringComparison.Ordinal);
            Assert.Contains(AlreadyImported, secondOutput, StringComparison.Ordinal);
        }

        await AssertImportedAsync(target, a.Tenant.Id);
        Assert.Equal(1, (await EventsAsync(db)).Count(e => e.Event == "succeeded"));
        Assert.Single(await AuditEntriesAsync(db, a.Tenant.Id));
    }

    // ======================= IR-4：拒まれた書き出しの後に、正しい書き出し =======================

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    public async Task IR4_after_a_refused_export_a_correct_export_with_other_master_versions_is_imported_without_leftover_masters()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var correct = await ExportOkAsync(a.Tenant);
        var source = await SnapshotAsync(Root.Database, a.Tenant.Id);
        await LoadCatalogMasterAsync(a.Tenant, CatalogDrugVersion3); // 今の版が替わるので、次の書き出しは版3も参照する
        var refused = Clone(await ExportOkAsync(a.Tenant));
        static bool Refers(string folder, string version) => RowsOf(folder, "orders/master_reference.ndjson").Any(r => (string?)r["version"] == version);
        Assert.True(Refers(refused, CatalogDrugVersion3) && !Refers(correct, CatalogDrugVersion3), "2つの書き出しの参照するマスタの版が違う場面になっていない");
        TamperAttendingPhysician(refused, a);
        var target = await NewTargetAsync();
        var before = await WholeDatabaseAsync(target.Database);

        var (exit, output) = await ImportAsync(target, refused);

        Assert.Equal(1, exit);
        Assert.Contains("role.not_held_at_time", output, StringComparison.Ordinal);
        Assert.Contains(RolledBack, output, StringComparison.Ordinal);
        AssertNothingChanged(before, await WholeDatabaseAsync(target.Database), "拒まれた後（医療機関の行も、読み込んだマスタも残らない）");
        AssertOneImport(await EventsAsync(target.Database), refused, a.Tenant.Id, "failed", "role.not_held_at_time");

        var (again, secondOutput) = await ImportAsync(target, correct);

        Assert.True(again == 0, secondOutput);
        Assert.Contains("role.not_held_at_time", secondOutput, StringComparison.Ordinal); // P1 の5：前の取り込みの失敗を、符号で知らせる
        AssertSnapshotsEqual(source, await SnapshotAsync(target.Database, a.Tenant.Id));
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM orders.master_release WHERE tenant_id = @t AND version = @v", ("t", a.Tenant.Id), ("v", CatalogDrugVersion3)));
    }

    // ======================= IR-5：既にある医療機関を指したら、何も変えない =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    [Trait("Req", "NFR-015")]
    [InlineData("in-use")]
    [InlineData("inactive-with-data")]
    [InlineData("same-id-without-data")]
    [InlineData("same-code-without-data")]
    [InlineData("another-clinic-by-id")]
    [InlineData("another-clinic-by-code")]
    public async Task IR5_pointing_at_an_existing_clinic_is_refused_and_changes_nothing(string existing)
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var (target, c, _) = await NewTargetUsedByAnotherClinicAsync();
        var db = target.Database;
        switch (existing)
        {
            case "in-use":
                // 使い始めた医療機関：取り込んだ後に管理者を戻し、ログインして書き込んだ
                await ImportOkAsync(target, folder);
                var (admin, _) = await ReissueAndLoginAsync(target, a.Tenant, a.AdminStaff1.User.UserId, a.AdminStaff1.User.DisplayName);
                await PutRolesAsync(admin, a.Setup.ClerkStaffId, "使い始めた後の変更（試験）", Role.Clerk, Role.Nurse);
                break;
            case "inactive-with-data":
                await ImportOkAsync(target, folder);
                Assert.Equal(0, (await RunAsync(db, "", "--deactivate-tenant", a.Tenant.Code)).Exit);
                break;
            case "same-id-without-data":
                await ExecAsync(db, "INSERT INTO tenancy.tenant (id, code, display_name, status, created_at) VALUES (@t, 'kakuu-09', '架空の空の医療機関', 'inactive', now())", ("t", a.Tenant.Id));
                break;
            case "same-code-without-data":
                Assert.Equal(0, (await RunAsync(db, "", "--create-tenant", a.Tenant.Code, "架空の同じコード")).Exit);
                break;
            case "another-clinic-by-code":
                // 別の使用中の医療機関 C（データがある）が、取り込み先で同じコードを使っている
                await ExecAsync(db, "UPDATE tenancy.tenant SET code = @code WHERE id = @t", ("code", a.Tenant.Code), ("t", c.Tenant.Id));
                break;
            case "another-clinic-by-id":
                // 目録の医療機関IDだけを、使用中の医療機関 C に書き換えた細工
                folder = Clone(folder);
                RewriteManifest(folder, m => m["tenant"]!["id"] = c.Tenant.Id.ToString());
                break;
        }

        var before = await WholeDatabaseAsync(db);
        var events = (await EventsAsync(db)).Count;

        var (exit, output) = await ImportAsync(target, folder);

        Assert.Equal(1, exit);
        if (existing != "another-clinic-by-id") Assert.Contains(AlreadyExists, output, StringComparison.Ordinal); // この細工だけは、監査の連鎖のハッシュ値が合わず、検証（P1 より前）で拒まれる
        AssertNothingChanged(before, await WholeDatabaseAsync(db), existing);
        Assert.Equal(events, (await EventsAsync(db)).Count); // 始まりの記録も書かない（P1 の4）
        Assert.Equal(existing is "in-use" or "inactive-with-data", output.Contains(AlreadyImported, StringComparison.Ordinal));
        Assert.DoesNotContain(AnotherExportIsIn, output, StringComparison.Ordinal); // 同じ医療機関IDの成功の記録があるときだけの文（4節の P1 の4）
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    public async Task IR5_the_refusal_tells_the_export_already_in_from_another_export_and_from_altered_files()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var imported = await ExportOkAsync(a.Tenant);
        var newer = await ExportOkAsync(a.Tenant); // 同じ医療機関の、後から作った別の書き出し
        var altered = Clone(imported);             // 書き出しIDは同じで、中身だけが違う
        Rewrite(altered, "patients/demographics_version.ndjson", rows => { rows[0]["address"] = "架空県架空市9-9-9"; return rows; });
        Assert.NotEqual(ExportIdOf(imported), ExportIdOf(newer));
        Assert.Equal(ExportIdOf(imported), ExportIdOf(altered));
        var target = await NewTargetAsync();
        await ImportOkAsync(target, imported);
        var before = await WholeDatabaseAsync(target.Database);

        var same = await ImportAsync(target, imported);
        var another = await ImportAsync(target, newer);
        var changed = await ImportAsync(target, altered);

        foreach (var (exit, output) in new[] { same, another, changed })
        {
            Assert.Equal(1, exit);
            Assert.Contains(AlreadyExists, output, StringComparison.Ordinal);
        }

        Assert.Contains(AlreadyImported, same.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(AnotherExportIsIn, same.Output, StringComparison.Ordinal);

        // 古い書き出しの入った DB を、最新を復元できたと読み違えさせない
        Assert.DoesNotContain(AlreadyImported, another.Output, StringComparison.Ordinal);
        Assert.Contains(AnotherExportIsIn, another.Output, StringComparison.Ordinal);
        Assert.Contains(ExportIdOf(imported).ToString("D"), another.Output, StringComparison.Ordinal);
        Assert.DoesNotContain(SameIdDifferentContent, another.Output, StringComparison.Ordinal);

        Assert.DoesNotContain(AlreadyImported, changed.Output, StringComparison.Ordinal);
        Assert.Contains(AnotherExportIsIn, changed.Output, StringComparison.Ordinal);
        Assert.Contains(SameIdDifferentContent, changed.Output, StringComparison.Ordinal);

        AssertNothingChanged(before, await WholeDatabaseAsync(target.Database), "どれも何も変えない");
        Assert.Equal(["started", "succeeded"], (await EventsAsync(target.Database)).Select(e => e.Event));
    }

    // ======================= IR-6：同時の取り込みと、取り込みの間のほかの医療機関 =======================

    /// <summary>
    /// 取り込みを、表 <paramref name="table"/> への書き込みのところで止めておくトリガー。<see cref="PausedImport.ReachedAsync"/> で着いたことを待ち、<see cref="PausedImport.ReleaseAsync"/> で続ける。
    /// 待ちは短い眠りの繰り返しにする（ロックの待ちにすると、作業の単位の lock_timeout（5秒）で止まるため）。
    /// </summary>
    private sealed class PausedImport(NpgsqlConnection gate) : IAsyncDisposable
    {
        public static async Task<PausedImport> AtAsync(TestDatabase db, string table, string on)
        {
            await ExecAsync(db, $"""
                CREATE FUNCTION public.issue1634_pause() RETURNS trigger LANGUAGE plpgsql AS $f$
                BEGIN
                  PERFORM pg_advisory_xact_lock_shared(1634, 2);
                  WHILE NOT pg_try_advisory_xact_lock_shared(1634, 1) LOOP PERFORM pg_sleep(0.05); END LOOP;
                  RETURN NEW;
                END $f$;
                CREATE TRIGGER issue1634_pause BEFORE {on} ON {table} FOR EACH ROW EXECUTE FUNCTION public.issue1634_pause();
                """);
            var gate = await OpenAsync(db);
            await using var command = new NpgsqlCommand("SELECT pg_advisory_lock(1634, 1)", gate);
            await command.ExecuteNonQueryAsync(Ct);
            return new PausedImport(gate);
        }

        public async Task ReachedAsync(Task import) => await UntilAsync(import,
            "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND classid = 1634 AND objid = 2 AND database = (SELECT oid FROM pg_database WHERE datname = current_database())",
            "取り込みが止める所に着かない");

        /// <summary>もう1つの取り込みが、ロックを待っている。</summary>
        public async Task AnotherIsWaitingAsync(Task import) => await UntilAsync(import,
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'", "後の取り込みが待ちに入らない");

        private async Task UntilAsync(Task import, string sql, string because)
        {
            for (var i = 0; i < 1200; i++)
            {
                await using var command = new NpgsqlCommand(sql, gate);
                if ((long)(await command.ExecuteScalarAsync(Ct))! > 0) return;
                if (import.IsCompleted) break;
                await Task.Delay(50, Ct);
            }

            throw new Xunit.Sdk.XunitException(because);
        }

        public async Task ReleaseAsync()
        {
            await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(1634, 1)", gate);
            await command.ExecuteNonQueryAsync(Ct);
        }

        public async ValueTask DisposeAsync() => await gate.DisposeAsync(); // 接続を返すと、残ったロックも放す
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    [Trait("Req", "NFR-015")]
    public async Task IR6_while_an_import_runs_it_is_invisible_others_can_write_and_a_second_import_of_it_is_refused()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var (target, c, _) = await NewTargetUsedByAnotherClinicAsync();
        var db = target.Database;
        var (adminC, _) = await ReissueAndLoginAsync(target, c.Tenant, c.AdminStaff1.User.UserId, c.AdminStaff1.User.DisplayName);
        var rowsOfC = await CountsAsync(db, c.Tenant.Id);
        var earlier = (await EventsAsync(db)).Count;
        await using var pause = await PausedImport.AtAsync(db, "reception.encounter", "INSERT"); // 患者を入れた後、受付を入れるところ

        var first = ImportAsync(target, folder);
        await pause.ReachedAsync(first);

        // 途中の状態は、ほかの接続から見えない
        Assert.Equal([c.Tenant.Id.ToString()], await TenantsOfAsync(db));
        Assert.All(await CountsAsync(db, a.Tenant.Id), t => Assert.True(t.Value == 0, $"取り込みの途中の {t.Key} が、ほかの接続から見える"));

        // C の職員はふつうに書き込める
        await PutRolesAsync(adminC, c.Setup.ClerkStaffId, "取り込みの間の変更（試験）", Role.Clerk, Role.Nurse);

        // 同じ書き出しの2つ目の取り込みは、待ちの上限で断る
        var (secondExit, secondOutput) = await ImportAsync(target, folder);
        Assert.Equal(1, secondExit);
        Assert.Contains("tenant.import_in_progress", secondOutput, StringComparison.Ordinal);
        Assert.False(first.IsCompleted);

        await pause.ReleaseAsync();
        var (firstExit, firstOutput) = await first;
        Assert.True(firstExit == 0, firstOutput);
        await AssertImportedAsync(target, a.Tenant.Id);

        var events = (await EventsAsync(db)).Skip(earlier).ToList();
        Assert.Equal(2, events.Count(e => e.Event == "started"));
        Assert.Equal(1, events.Count(e => e.Event == "succeeded"));
        Assert.Equal(["tenant.import_in_progress"], events.Where(e => e.Event == "failed").Select(e => e.Rule));

        // C の変わった行は、C の職員が書いた職種の変更だけ（1件増えた）
        rowsOfC["access.staff_role_change"]++;
        var after = await CountsAsync(db, c.Tenant.Id);
        foreach (var table in rowsOfC.Keys.Where(t => t is not ("access.staff_change_request" or "access.staff_change_decision")))
            Assert.True(rowsOfC[table] == after[table], $"C の {table} の行の数が変わった");
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    public async Task IR6_two_simultaneous_imports_of_the_same_export_end_with_one_import_and_the_later_one_learns_it_is_in()
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var target = await NewTargetAsync();
        var db = target.Database;
        // 先の取り込みを、終わりの直前（T8 の有効化）で止める。後の取り込みは医療機関の作成（T2）で待ち、先が済むと一意の制約に当たる
        await using var pause = await PausedImport.AtAsync(db, "tenancy.tenant", "UPDATE");

        var first = ImportAsync(target, folder);
        await pause.ReachedAsync(first);
        var second = ImportAsync(target, folder);
        await pause.AnotherIsWaitingAsync(second);
        await pause.ReleaseAsync();
        var (firstExit, firstOutput) = await first;
        var (secondExit, secondOutput) = await second;

        Assert.True(firstExit == 0, firstOutput);
        Assert.Equal(1, secondExit);
        Assert.Contains(AlreadyExists, secondOutput, StringComparison.Ordinal);
        Assert.Contains(AlreadyImported, secondOutput, StringComparison.Ordinal); // T2 で当たったときも、P1 の4と同じ文
        await AssertImportedAsync(target, a.Tenant.Id);
        var events = await EventsAsync(db);
        Assert.Equal(1, events.Count(e => e.Event == "succeeded"));
        Assert.Equal([AlreadyExists], events.Where(e => e.Event == "failed").Select(e => e.Rule));
    }

    // ======================= IR-9：取り込みの部品は、接続を開かず、コミットしない =======================

    [GeneratedRegex(@"\bCommitAsync\b|\bRunInNewTransactionAsync\b|\bBeginTransaction(Async)?\b|new NpgsqlConnection\b|\bNpgsqlDataSource\b|[cC]onnectionString")]
    private static partial Regex OwnConnectionOrCommit();

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    public void IR9_no_import_part_of_any_module_opens_a_connection_or_commits()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Directory.Packages.props"))) root = root.Parent;
        Assert.NotNull(root);
        var files = Directory.EnumerateFiles(Path.Combine(root.FullName, "src", "Modules"), "*Portab*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).ToList();
        Assert.True(files.Select(f => Path.GetRelativePath(Path.Combine(root.FullName, "src", "Modules"), f).Split(Path.DirectorySeparatorChar)[0]).Distinct().Count() >= 9, "調べる部品が見つからない（空振り）");

        var found = files.SelectMany(f => File.ReadAllLines(f).Select((line, i) => (Code: line.Split("//")[0], At: $"{Path.GetFileName(f)}:{i + 1}")))
            .Where(l => OwnConnectionOrCommit().IsMatch(l.Code)).Select(l => l.At).ToList();

        Assert.True(found.Count == 0, "取り込みの部品が、自分で接続を開くかコミットしている：" + string.Join("、", found));
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    [InlineData("commit")]
    [InlineData("new-transaction")]
    public async Task IR9_a_part_that_tries_to_commit_stops_the_whole_import_and_nothing_is_left(string attempt)
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var folder = await ExportOkAsync(a.Tenant);
        var target = await NewTargetAsync();
        var before = await WholeDatabaseAsync(target.Database);
        var tried = false;

        var (exit, output) = await ImportWithAsync(target, folder, Before("billing_link", async (services, ct) =>
        {
            tried = true;
            var unitOfWork = services.GetRequiredService<IUnitOfWork>();
            if (attempt == "commit") await unitOfWork.CommitAsync(ct);
            else await unitOfWork.RunInNewTransactionAsync((_, _, _) => Task.CompletedTask, ct);
        }));

        Assert.True(tried);
        Assert.True(exit == 1, $"終了コードが {exit}：{output}");
        AssertNothingChanged(before, await WholeDatabaseAsync(target.Database), attempt);
        Assert.Equal(["started", "failed"], (await EventsAsync(target.Database)).Select(e => e.Event));
    }

    // ======================= IR-11：取り込みの記録の表 =======================

    private const string InsertEvent = """
        INSERT INTO tenancy.import_event (id, import_id, event, export_id, manifest_sha256, target_tenant_id, clock_tolerance_minutes, rule)
        VALUES (gen_random_uuid(), @i, @e, gen_random_uuid(), @h, gen_random_uuid(), @m, @r)
        """;

    private static async Task<string?> StateOfAsync(string connectionString, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.Add(new NpgsqlParameter(name, value ?? DBNull.Value) { NpgsqlDbType = value switch { Guid => NpgsqlTypes.NpgsqlDbType.Uuid, int => NpgsqlTypes.NpgsqlDbType.Integer, _ => NpgsqlTypes.NpgsqlDbType.Text } });
        try
        {
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException ex)
        {
            return ex.SqlState;
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-015")]
    public async Task IR11_the_import_record_is_append_only_even_for_the_owner_and_closed_to_the_application()
    {
        var target = await NewTargetAsync();
        var (owner, app) = (target.Database.OwnerConnectionString, target.Database.ConnectionString);
        Assert.Null(await StateOfAsync(owner, InsertEvent, ("i", Guid.NewGuid()), ("e", "started"), ("h", new string('a', 64)), ("m", 10), ("r", null)));

        // 所有者：権限はあるので、拒むのはトリガー（42501 でも、構文・制約の誤りでもない）。値を変えない UPDATE も拒む
        foreach (var sql in new[] { "UPDATE tenancy.import_event SET occurred_at = occurred_at", "DELETE FROM tenancy.import_event", "TRUNCATE tenancy.import_event" })
        {
            var state = await StateOfAsync(owner, sql);
            Assert.True(state is not null, $"所有者の {sql.Split(' ')[0]} が通った");
            Assert.True(state!.StartsWith("ZR", StringComparison.Ordinal) || state == "P0001", $"所有者の {sql.Split(' ')[0]} を拒んだ理由がトリガーでない（{state}）");
        }

        Assert.Single(await EventsAsync(target.Database));

        // 実行用の利用者：どの操作の権限もない（列ごとの権限も）
        foreach (var sql in new[] { "SELECT count(*) FROM tenancy.import_event", "UPDATE tenancy.import_event SET rule = 'x'", "DELETE FROM tenancy.import_event", "TRUNCATE tenancy.import_event" })
            Assert.Equal("42501", await StateOfAsync(app, sql));
        Assert.Equal("42501", await StateOfAsync(app, InsertEvent, ("i", Guid.NewGuid()), ("e", "started"), ("h", new string('a', 64)), ("m", 10), ("r", null)));
        Assert.Equal(["false"], await TextsAsync(target.Database,
            "SELECT bool_or(has_any_column_privilege(r, 'tenancy.import_event', p))::text FROM unnest(ARRAY['zero_app', 'zero_app_login']) r, unnest(ARRAY['SELECT', 'INSERT', 'UPDATE', 'REFERENCES']) p"));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    public async Task IR11_the_import_record_accepts_only_the_documented_values_and_one_end_per_import()
    {
        var target = await NewTargetAsync();
        var owner = target.Database.OwnerConnectionString;
        var hash = new string('a', 64);
        Task<string?> AddAsync(Guid import, string kind, string? rule = null, int minutes = 10, string? sha = null) =>
            StateOfAsync(owner, InsertEvent, ("i", import), ("e", kind), ("h", sha ?? hash), ("m", minutes), ("r", rule));

        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        Assert.Null(await AddAsync(first, "started", minutes: 1440));
        Assert.Null(await AddAsync(first, "failed", "db.23503", 1440));
        Assert.Null(await AddAsync(second, "started"));
        Assert.Null(await AddAsync(second, "succeeded"));

        Assert.Equal("23505", await AddAsync(first, "started"));
        Assert.Equal("23505", await AddAsync(first, "succeeded"));             // 失敗の後に成功は書けない（終わりは1つ）
        Assert.Equal("23505", await AddAsync(second, "failed", "db.23503"));
        foreach (var (kind, rule, minutes) in new[]
                 {
                     ("unknown", (string?)null, 10), ("failed", null, 10), ("succeeded", "db.23503", 10), ("started", "db.23503", 10),
                     ("failed", "架空の文", 10), ("failed", "role not held", 10), ("failed", "Role.Held", 10), ("failed", "", 10),
                     ("started", null, 9), ("started", null, 1441),
                 })
            Assert.True(await AddAsync(Guid.NewGuid(), kind, rule, minutes) == "23514", $"{kind}・{rule ?? "null"}・{minutes} が CHECK で止まらない");
        foreach (var sha in new[] { new string('A', 64), new string('a', 63), "" })
            Assert.Equal("23514", await AddAsync(Guid.NewGuid(), "started", sha: sha));
    }

    // ======================= IR-12：承認の仕組みより前の職種の変更 =======================

    [Fact] // 今も通る（医療機関は無効のまま行を入れている）。T2 を有効で作る退行で落ちるための回帰試験なので、Pending を付けない
    [Trait("Req", "NFR-043")]
    public async Task IR12_role_changes_from_before_the_approval_rule_are_imported_because_the_clinic_is_inactive_until_the_end()
    {
        var (tenant, admin, _, physician, _) = await SeedLightAsync();
        var folder = Clone(await ExportOkAsync(tenant));
        AddRoleHistory(folder, physician.StaffId, admin.StaffId, (Clock.GetUtcNow().UtcDateTime.AddDays(-30), ["nurse"]));
        var target = await NewTargetAsync();

        await ImportOkAsync(target, folder);

        Assert.Equal(1, await CountAsync(target.Database,
            "SELECT count(*) FROM access.staff_role_change WHERE tenant_id = @t AND staff_id = @s AND approval_kind = 'before_approval'", ("t", tenant.Id), ("s", physician.StaffId)));
        Assert.Equal("active", await StatusAsync(target.Database, tenant.Id));
        // 前提の確かめ：有効な医療機関へは、同じ行を実行用の役割から入れられない（この守りがなくなると、上の確かめが空振りになる）
        var state = await StateOfAsync(target.Database.ConnectionString, $"""
            SELECT set_config('zero.tenant_id', '{tenant.Id}', false);
            INSERT INTO access.staff_role_change (tenant_id, staff_id, changed_by, changed_at, roles_before, roles_after, reason, approval_kind)
            SELECT tenant_id, staff_id, changed_by, changed_at, roles_before, roles_after, reason, 'before_approval' FROM access.staff_role_change WHERE staff_id = '{physician.StaffId}'
            """);
        Assert.True(state is not null and not "42703" and not "23502", $"有効な医療機関に、承認の仕組みより前の行を入れられた（{state ?? "通った"}）");
    }

    // ======================= 操作の順番を入れ替えても成り立つ（design-and-verification.md 3.5） =======================

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-043")]
    [Trait("Req", "NFR-015")]
    [InlineData(16341)]
    [InlineData(16342)]
    [InlineData(16343)]
    public async Task IR_in_any_order_of_refused_failed_and_correct_imports_the_clinic_is_either_absent_or_whole_and_others_are_untouched(int seed)
    {
        var a = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var source = await SnapshotAsync(Root.Database, a.Tenant.Id);
        var exports = new Dictionary<string, string> { ["正しい書き出し"] = await ExportOkAsync(a.Tenant), ["別の正しい書き出し"] = await ExportOkAsync(a.Tenant) };
        var tampered = Clone(exports["正しい書き出し"]);
        TamperAttendingPhysician(tampered, a);
        var broken = Clone(exports["正しい書き出し"]);
        Rewrite(broken, "patients/demographics_version.ndjson", rows => { rows[0]["address"] = "架空"; return rows; }, fixManifest: false);
        var (target, c, _) = await NewTargetUsedByAnotherClinicAsync();
        var db = target.Database;

        string[] operations = ["正しい書き出し", "別の正しい書き出し", "細工した書き出し", "細工した書き出し", "壊れた書き出し", "途中で失敗", "途中で失敗", "C の書き込み"];
        var random = new Random(seed);
        random.Shuffle(operations);
        // 正しい書き出しより前に失敗が1つはある並びにする（成功が先頭だと、以後はすべて「既にある」で断られ、片付けを確かめない）
        if (exports.ContainsKey(operations[0])) (operations[0], operations[^1]) = (operations[^1], operations[0]);
        if (exports.ContainsKey(operations[0])) operations = ["途中で失敗", .. operations];
        string? inside = null;
        var (succeeded, rolledBack) = (0, 0);
        for (var i = 0; i < operations.Length; i++)
        {
            var because = $"種 {seed}、{i + 1} 番目（{string.Join(" → ", operations[..(i + 1)])}）";
            if (operations[i] == "C の書き込み")
            {
                await ExecAsync(db, "INSERT INTO reception.department (id, tenant_id, code, name, display_order, active) VALUES (gen_random_uuid(), @t, '77', '架空の科', 77, true)", ("t", c.Tenant.Id));
                continue;
            }

            var before = await WholeDatabaseAsync(db);
            var earlier = (await EventsAsync(db)).Count;
            var failing = operations[i] == "途中で失敗";
            if (failing) await AddFailureAsync(db, "billing_link.submission");
            var (exit, output) = await ImportAsync(target, operations[i] switch { "細工した書き出し" => tampered, "壊れた書き出し" => broken, "途中で失敗" => exports["正しい書き出し"], var name => exports[name] });
            if (failing) await RemoveFailureAsync(db);
            var after = await WholeDatabaseAsync(db);
            var events = (await EventsAsync(db)).Skip(earlier).Select(e => e.Event).ToList();

            if (inside is null && exports.ContainsKey(operations[i]))
            {
                Assert.True(exit == 0, $"{because}：{output}");
                inside = operations[i];
                succeeded++;
                AssertSnapshotsEqual(source, await SnapshotAsync(db, a.Tenant.Id), because);
                AssertOnlyRowsOfTenantWereAdded(before, after, a.Tenant.Id);
                Assert.Equal(["started", "succeeded"], events);
            }
            else
            {
                Assert.True(exit == 1, $"{because}：{exit}：{output}");
                AssertNothingChanged(before, after, because);
                var started = inside is null && operations[i] != "壊れた書き出し";
                Assert.Equal(started ? ["started", "failed"] : [], events);
                if (started) rolledBack++;
                if (inside is null) Assert.Null(await StatusAsync(db, a.Tenant.Id));
                else if (operations[i] != "壊れた書き出し")
                    Assert.Equal(inside == operations[i] || (failing && inside == "正しい書き出し"), output.Contains(AlreadyImported, StringComparison.Ordinal));
            }
        }

        Assert.Equal(1, succeeded);
        Assert.True(rolledBack > 0, $"種 {seed}：途中まで書いて取り消した取り込みが1回もない");
        Assert.Equal("active", await StatusAsync(db, a.Tenant.Id));
    }
}
