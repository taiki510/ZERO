using System.Net;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Audit;

/// <summary>
/// NFR-017 の3・4（改ざんの検出と (a) の限界）と、設計メモ 8.1・8.3・8.4。実装より先に qa が書いた受入試験（PR #140）。#86 の実装で Pending の印を外した。
/// 前準備は設計メモ 8.1 のとおり：医療機関Aの audit の連鎖に5件、5番の時点で要約値を1つ。医療機関Bは記録なし。
/// 記録の準備と壊し方は、実装を通さずにDBへ直接行う（記録のハッシュ値は ReferenceChain で計算）。検証は実装のAPIを呼び、
/// 異常の一覧と「一致」で照合する。
/// </summary>
public sealed class AuditChainIntegrityTests : AuditTestBase
{
    private async Task<(TestTenant A, TestTenant B, Browser AdminA, IReadOnlyList<StoredEntry> Chain)> PrepareAsync()
    {
        var a = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var b = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var (admin, _) = await LoggedInAdminAsync(a);
        var chain = await SeedChainAsync(a, "audit", FiveVariedEntries());
        await SeedCheckpointAsync(a, "audit", chain[4]);
        return (a, b, admin, chain);
    }

    [Fact]
    [Trait("Req", "NFR-017-3")]
    public async Task Nfr017_3_Untouched_chain_verifies_without_anomalies()
    {
        var (_, _, admin, _) = await PrepareAsync();

        AssertAnomalies(await VerifyAsync(admin));
    }

    [Fact]
    [Trait("Req", "NFR-017-3")]
    public async Task Nfr017_3_Chain_with_nulls_ipv6_microseconds_and_japanese_text_matches_the_fixed_encoding()
    {
        // 設計メモ 8.4：並べ方（uuid のバイト順、マイクロ秒、NULL、IPv6、連鎖の種類）を実装がうっかり変えると落ちる。
        // 前準備の5件が、ReferenceChain の並べ方で検証を通ること。
        var (_, _, admin, chain) = await PrepareAsync();
        Assert.Contains(chain, e => e.Fields.Client is null);
        Assert.Contains(chain, e => e.Fields.Client?.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6);

        AssertAnomalies(await VerifyAsync(admin));
    }

    [Fact]
    [Trait("Req", "NFR-017-3")]
    public async Task Nfr017_3_Rewriting_only_the_content_is_detected()
    {
        var (a, _, admin, _) = await PrepareAsync();
        await ExecuteAdminAsync("UPDATE audit.audit_entry SET action = 'patient.viewed_tampered' WHERE tenant_id = @t AND chain_kind = 'audit' AND chain_seq = 3", ("t", a.Id));

        AssertAnomalies(await VerifyAsync(admin), new Anomaly(3, "content_mismatch"));
    }

    [Fact]
    [Trait("Req", "NFR-017-3")]
    public async Task Nfr017_3_Deleting_one_entry_is_detected()
    {
        var (a, _, admin, _) = await PrepareAsync();
        await ExecuteAdminAsync("DELETE FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND chain_seq = 3", ("t", a.Id));

        AssertAnomalies(await VerifyAsync(admin), new Anomaly(3, "gap"), new Anomaly(4, "link_mismatch"));
    }

    [Fact]
    [Trait("Req", "NFR-017-3")]
    public async Task Nfr017_3_Deleting_the_tail_up_to_checkpoint_is_detected()
    {
        var (a, _, admin, _) = await PrepareAsync();
        await ExecuteAdminAsync("DELETE FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND chain_seq = 5", ("t", a.Id));

        AssertAnomalies(await VerifyAsync(admin), new Anomaly(5, "shorter_than_checkpoint"));
    }

    [Fact]
    [Trait("Req", "NFR-017-3")]
    public async Task Nfr017_3_Moving_an_entry_to_another_tenant_is_detected()
    {
        var (a, b, adminA, _) = await PrepareAsync();
        var (adminB, _) = await LoggedInAdminAsync(b, "test-admin-02");
        await ExecuteAdminAsync("UPDATE audit.audit_entry SET tenant_id = @b WHERE tenant_id = @a AND chain_kind = 'audit' AND chain_seq = 3", ("a", a.Id), ("b", b.Id));

        AssertAnomalies(await VerifyAsync(adminA), new Anomaly(3, "gap"), new Anomaly(4, "link_mismatch"));
        // Bでは 1番と2番の gap、3番の content_mismatch（医療機関IDがハッシュ値に入るため）。Bに要約値はないので要約値の異常は出ない
        AssertAnomalies(await VerifyAsync(adminB), new Anomaly(1, "gap"), new Anomaly(2, "gap"), new Anomaly(3, "content_mismatch"));
    }

    [Fact]
    [Trait("Req", "NFR-017-3")]
    public async Task Nfr017_3_Swapping_two_entries_is_detected()
    {
        var (a, _, admin, _) = await PrepareAsync();
        // 2番と3番の内容（操作の種類・患者・対象）を入れ替える。ハッシュ値の列はそのまま
        await ExecuteAdminAsync(
            """
            UPDATE audit.audit_entry x SET action = y.action, patient_id = y.patient_id, target_id = y.target_id, outcome = y.outcome
            FROM (SELECT chain_seq, action, patient_id, target_id, outcome FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND chain_seq IN (2, 3)) y
            WHERE x.tenant_id = @t AND x.chain_kind = 'audit' AND x.chain_seq IN (2, 3) AND x.chain_seq <> y.chain_seq
            """,
            ("t", a.Id));

        AssertAnomalies(await VerifyAsync(admin), new Anomaly(2, "content_mismatch"), new Anomaly(3, "content_mismatch"));
    }

    [Fact]
    [Trait("Req", "NFR-017-3")]
    public async Task Nfr017_3_Checkpoint_is_not_created_when_verification_finds_anomalies()
    {
        var (a, _, admin, chain) = await PrepareAsync();
        var more = await SeedChainAsync(a, "audit", [Sample(6), Sample(7)], startSeq: 6, prev: chain[4].EntryHash);
        Assert.Equal(7, more[1].Seq);
        await ExecuteAdminAsync("UPDATE audit.audit_entry SET action = 'patient.viewed_tampered' WHERE tenant_id = @t AND chain_kind = 'audit' AND chain_seq = 3", ("t", a.Id));

        using var response = await admin.PostAsync(AuditApi.Verify, new { kind = "audit" });
        var anomalies = await ReadAnomaliesAsync(response);

        AssertAnomalies(anomalies, new Anomaly(3, "content_mismatch")); // 検証の実行の記録（8番）は、この検証の結果に含まれない
        Assert.Equal(5, await MaxCheckpointSeqAsync(a, "audit")); // 異常のある連鎖に「確かめ済み」の印を付けない
        Assert.Equal(1, await CountCheckpointsAsync(a, "audit"));
        var verified = Assert.Single(await EntriesOfActionAsync(a, AuditActions.ChainVerified));
        Assert.Equal(8, verified.Seq);
    }

    [Fact]
    [Trait("Req", "NFR-017-3")]
    public async Task Nfr017_3_Clean_verification_creates_a_checkpoint_at_the_verified_end_and_records_the_run_after_it()
    {
        var (a, _, admin, chain) = await PrepareAsync();
        await SeedChainAsync(a, "audit", [Sample(6), Sample(7)], startSeq: 6, prev: chain[4].EntryHash);

        using var response = await admin.PostAsync(AuditApi.Verify, new { kind = "audit" });
        AssertAnomalies(await ReadAnomaliesAsync(response));

        Assert.Equal(7, await MaxCheckpointSeqAsync(a, "audit")); // 検証した範囲（1〜7）の末尾で作る
        var verified = Assert.Single(await EntriesOfActionAsync(a, AuditActions.ChainVerified));
        Assert.Equal(8, verified.Seq); // 検証の実行の記録は、対象にも要約値にも入らない
        AssertAnomalies(await VerifyAsync(admin)); // 次の検証では対象になり、連鎖は壊れていない
    }

    // ---- (a) の限界を示す試験（ADR-0012 の4。名前で「(a) の対象外」と分かるようにし、(b) を入れたら書き換える） ----

    [Fact]
    [Trait("Req", "NFR-017-4")]
    public async Task Nfr017_4_Rewriting_content_hashes_and_checkpoints_together_is_out_of_scope_in_option_a()
    {
        var (a, _, admin, _) = await PrepareAsync();
        // 3番の内容を変え、3〜5番のハッシュ値と要約値を計算し直して書き直す（DBを直接書き換えられる者）
        await ExecuteAdminAsync("DELETE FROM audit.chain_checkpoint WHERE tenant_id = @t", ("t", a.Id));
        await ExecuteAdminAsync("DELETE FROM audit.audit_entry WHERE tenant_id = @t", ("t", a.Id));
        var forged = FiveVariedEntries().ToList();
        forged[2] = forged[2] with { Action = "output.printed_rewritten" };
        var chain = await SeedChainAsync(a, "audit", forged);
        await SeedCheckpointAsync(a, "audit", chain[4]);

        AssertAnomalies(await VerifyAsync(admin)); // (a) では異常なし。(b) を入れたら、書き出した要約値との checkpoint_mismatch を検出する試験に書き換える
    }

    [Fact]
    [Trait("Req", "NFR-017-4")]
    public async Task Nfr017_4_Deleting_entries_after_last_checkpoint_is_out_of_scope_in_option_a()
    {
        var (a, _, admin, chain) = await PrepareAsync();
        await SeedChainAsync(a, "audit", [Sample(6), Sample(7)], startSeq: 6, prev: chain[4].EntryHash);
        await ExecuteAdminAsync("DELETE FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND chain_seq IN (6, 7)", ("t", a.Id));

        AssertAnomalies(await VerifyAsync(admin)); // 検出の遅れの上限は要約値を作る間隔
    }

    [Fact]
    [Trait("Req", "NFR-017-4")]
    public async Task Nfr017_4_Deleting_tail_with_its_checkpoint_is_out_of_scope_in_option_a()
    {
        var (a, _, admin, _) = await PrepareAsync();
        await ExecuteAdminAsync("DELETE FROM audit.chain_checkpoint WHERE tenant_id = @t AND chain_seq = 5", ("t", a.Id));
        await ExecuteAdminAsync("DELETE FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND chain_seq = 5", ("t", a.Id));

        AssertAnomalies(await VerifyAsync(admin));
    }

    [Fact]
    [Trait("Req", "NFR-017-4")]
    public async Task Nfr017_4_Appending_forged_entry_with_valid_hash_is_out_of_scope()
    {
        var (a, _, admin, chain) = await PrepareAsync();
        // アプリの実行用の資格情報を奪った者は、実行用の利用者で正しいハッシュ値の偽の6番を足せる（ADR-0012 の4）。所有者の利用者には直さない
        var forged = Sample(6, "patient.viewed", PatientP3, Actor2);
        var hash = ReferenceChain.ComputeHash("audit", a.Id, 6, chain[4].EntryHash, 1, forged with { At = new DateTimeOffset(forged.At.UtcTicks / 10 * 10, TimeSpan.Zero) });
        await using var connection = new Npgsql.NpgsqlConnection(Root.Database.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await TenantIsolation.IsolationDb.BeginForAsync(connection, a.Id.ToString());
        await using var command = new Npgsql.NpgsqlCommand(
            """
            INSERT INTO audit.audit_entry (tenant_id, chain_kind, chain_seq, entry_id, occurred_at, actor_kind, actor_user_id, action, outcome, patient_id, target_type, target_id,
              client_address, correlation_id, format_version, prev_hash, entry_hash)
            VALUES (@t, 'audit', 6, @e, @at, 'staff', @au, 'patient.viewed', 'succeeded', @p, 'patient', @p, @ca, @c, 1, @ph, @eh)
            """,
            connection, transaction);
        command.Parameters.AddWithValue("t", a.Id);
        command.Parameters.AddWithValue("e", Guid.Parse("e0000000-0000-4000-8000-0000000000ff"));
        command.Parameters.AddWithValue("at", new DateTimeOffset(forged.At.UtcTicks / 10 * 10, TimeSpan.Zero));
        command.Parameters.AddWithValue("au", Actor2);
        command.Parameters.AddWithValue("p", PatientP3);
        command.Parameters.Add(new Npgsql.NpgsqlParameter("ca", NpgsqlTypes.NpgsqlDbType.Inet) { Value = forged.Client });
        command.Parameters.AddWithValue("c", forged.Correlation);
        command.Parameters.AddWithValue("ph", chain[4].EntryHash);
        command.Parameters.AddWithValue("eh", hash);
        await command.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);

        AssertAnomalies(await VerifyAsync(admin)); // (a)・(b) とも、偽の追加は連鎖では見分けられない
    }

    // ---- 連鎖の順序と並行（設計メモ 8.3。実装のAPIを通して記録を作る。権限の変更は audit の連鎖に記録される前提） ----

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Nfr017_3_Chain_assigns_consecutive_numbers_under_concurrent_writes()
    {
        var a = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAdminAsync(a);
        var staff = new List<TestStaff>();
        for (var i = 0; i < 20; i++)
        {
            staff.Add(await CreateStaffAsync(a, $"test-nurse-{i:D2}", $"試験 看護{i:D2}", Role.Nurse));
        }

        var revision = await AllowSelfApprovalAndReadRolesRevisionAsync(admin, staff[0].StaffId); // 全員が1回目の変更なので、版番号は同じ 0
        // 同じ医療機関で20本の書き込みを同時に走らせる
        var statuses = await Task.WhenAll(staff.Select(async s =>
        {
            using var response = await admin.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(s.StaffId), new { roles = NurseAndClerk, reason = "試験のため", rolesRevision = revision });
            return response.StatusCode;
        }));

        Assert.All(statuses, s => Assert.Equal(HttpStatusCode.OK, s));
        var entries = await ReadEntriesAsync(a, "audit");
        Assert.True(entries.Count >= 20, $"20本の書き込みに対して記録が {entries.Count} 件しかない");
        Assert.Equal(Enumerable.Range(1, entries.Count).Select(i => (long)i), entries.Select(e => e.Seq)); // 欠けも重なりもない
        AssertAnomalies(await VerifyAsync(admin));
    }

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Nfr017_3_Chains_of_two_tenants_are_numbered_independently()
    {
        var a = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var b = await CreateTenantAsync("kakuu-02", "架空第二クリニック");
        var (adminA, _) = await LoggedInAdminAsync(a);
        var (adminB, _) = await LoggedInAdminAsync(b, "test-admin-02");
        var nurseA = await CreateStaffAsync(a, "test-nurse-01", "試験 看護A", Role.Nurse);
        var nurseB = await CreateStaffAsync(b, "test-nurse-02", "試験 看護B", Role.Nurse);
        await PutRolesAsync(adminA, nurseA.StaffId, "試験のため", Role.Nurse, Role.Clerk);
        await PutRolesAsync(adminB, nurseB.StaffId, "試験のため", Role.Nurse, Role.Clerk);

        var entriesA = await ReadEntriesAsync(a, "audit");
        var entriesB = await ReadEntriesAsync(b, "audit");

        Assert.Equal(1, entriesA[0].Seq);
        Assert.Equal(1, entriesB[0].Seq);
        Assert.All(entriesA, e => Assert.Equal(a.Id, e.TenantId));
        Assert.All(entriesB, e => Assert.Equal(b.Id, e.TenantId));
        AssertAnomalies(await VerifyAsync(adminA));
        AssertAnomalies(await VerifyAsync(adminB));
    }

    [Fact]
    [Trait("Req", "NFR-016-1")]
    public async Task Nfr017_3_Audit_and_auth_chains_are_numbered_independently()
    {
        var a = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAdminAsync(a); // ログインは auth の連鎖
        var nurse = await CreateStaffAsync(a, "test-nurse-01", "試験 看護A", Role.Nurse);
        await PutRolesAsync(admin, nurse.StaffId, "試験のため", Role.Nurse, Role.Clerk); // 認証後の操作は audit の連鎖

        var auth = await ReadEntriesAsync(a, "auth");
        var audit = await ReadEntriesAsync(a, "audit");

        Assert.NotEmpty(auth);
        Assert.NotEmpty(audit);
        Assert.Equal(1, auth[0].Seq);
        Assert.Equal(1, audit[0].Seq);
        AssertAnomalies(await VerifyAsync(admin, "audit"));
        AssertAnomalies(await VerifyAsync(admin, "auth"));
    }

    [Fact]
    [Trait("Req", "NFR-016-3")]
    public async Task Nfr017_3_Rolled_back_business_transaction_leaves_no_gap_in_chain()
    {
        var a = await CreateTenantAsync("kakuu-01", "架空第一クリニック");
        var (admin, _) = await LoggedInAdminAsync(a);
        var nurse = await CreateStaffAsync(a, "test-nurse-01", "試験 看護A", Role.Nurse);
        await RevokeAppInsertOnAuditAsync(); // 監査の書き込みが失敗する → 業務の書き込みごと取り消される
        using (var failed = await admin.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(nurse.StaffId), RolesBody(["nurse", "clerk"])))
        {
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        }

        await GrantAppInsertOnAuditAsync();
        await PutRolesAsync(admin, nurse.StaffId, "試験のため", Role.Nurse, Role.Clerk);

        var entries = await ReadEntriesAsync(a, "audit");
        Assert.Equal(1, entries[0].Seq); // 取り消された書き込みが番号を使っていない
        AssertAnomalies(await VerifyAsync(admin));
    }
}
