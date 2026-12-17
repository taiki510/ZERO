using System.Net;
using Npgsql;
using Zero.Api.Tests.TenantIsolation;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 医療機関の届け出た情報の医療機関の分離（#910、PS-29、設計メモ docs/specs/prescription-slips.md の 3.10・4.2・5.7）。
/// 2つの医療機関 A・B に別々の版を入れ、API（GET /api/facility-profile）・公開の読みの口（IFacilityProfileDirectory）・
/// アプリが実際に使う役割（zero_app_login）の SQL のそれぞれで、相手の値が出ないことを確かめる。
/// 実装前の受入テスト（qa が実装より先に書いた）。
/// PS-29 のうち「A の処方の発行の写しの facility に B の値が出ない」「B に版がなく A にだけあるとき、B の発行は facility-profile-missing で止まる」は、
/// 処方箋の発行（M3-12c）の受入テストで確かめる（このチケットには発行がない）。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "910")]
public sealed class Issue910FacilityProfileIsolationTests : Issue910FacilityProfileTestBase
{
    /// <summary>A に版1・2、B に版1を入れる。</summary>
    private async Task<World> TwoTenantsAsync()
    {
        var w = await WorldAsync();
        await RecordOkAsync(w.AdminA, ProfileA(1), 0);
        await RecordOkAsync(w.AdminB, ProfileB(1), 0);
        await RecordOkAsync(w.AdminA, ProfileA(2), 1);
        return w;
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("Hazard", "HZ-566")]
    public async Task PS29_each_tenants_api_read_shows_only_its_own_current_version()
    {
        var w = await TwoTenantsAsync();

        var a = await CurrentTextAsync(w.AdminA);
        AssertShows(a, ProfileA(2), "A の読み");
        AssertDoesNotShow(a, ProfileB(1), "A の読みに B の値");

        var b = await CurrentTextAsync(w.AdminB);
        AssertShows(b, ProfileB(1), "B の読み");
        AssertDoesNotShow(b, ProfileA(2), "B の読みに A の今の版の値");
        AssertDoesNotShow(b, ProfileA(1), "B の読みに A の古い版の値");
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("Hazard", "HZ-566")]
    public async Task PS29_each_tenants_directory_get_current_returns_only_its_own_current_version()
    {
        var w = await TwoTenantsAsync();

        var a = await CallDirectoryAsync(w.A, "GetCurrentAsync");
        Assert.NotNull(a);
        AssertShows(a, ProfileA(2), "A の文脈の GetCurrentAsync");
        AssertDoesNotShow(a, ProfileB(1), "A の文脈の GetCurrentAsync に B の値");
        Assert.DoesNotContain(ProfileA(1).Name, a, StringComparison.Ordinal); // 今の版は version の最も大きい行（5.7）

        var b = await CallDirectoryAsync(w.B, "GetCurrentAsync");
        Assert.NotNull(b);
        AssertShows(b, ProfileB(1), "B の文脈の GetCurrentAsync");
        AssertDoesNotShow(b, ProfileA(2), "B の文脈の GetCurrentAsync に A の値");
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("Hazard", "HZ-566")]
    public async Task PS29_get_version_with_another_tenants_version_id_returns_null_and_with_its_own_returns_that_version()
    {
        var w = await TwoTenantsAsync();
        var a1 = await VersionIdAsync(w.A, 1);
        var b1 = await VersionIdAsync(w.B, 1);

        Assert.Null(await CallDirectoryAsync(w.A, "GetVersionAsync", b1));
        Assert.Null(await CallDirectoryAsync(w.B, "GetVersionAsync", a1));
        Assert.Null(await CallDirectoryAsync(w.A, "GetVersionAsync", Guid.NewGuid())); // 存在しない ID と同じ扱い

        var own = await CallDirectoryAsync(w.A, "GetVersionAsync", a1); // 古い版も ID で読める（発行に残した版。3.10）
        Assert.NotNull(own);
        AssertShows(own, ProfileA(1), "A の版1");
        Assert.DoesNotContain(ProfileA(2).Name, own, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("Hazard", "HZ-566")]
    public async Task PS29_a_tenant_without_a_version_reads_404_and_null_while_another_tenant_has_one()
    {
        var w = await WorldAsync();
        await RecordOkAsync(w.AdminA, ProfileA(1), 0);

        var response = await w.AdminB.GetAsync(ProfileApi);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        AssertDoesNotShow(await response.Content.ReadAsStringAsync(Ct), ProfileA(1), "B の 404 に A の値");
        Assert.Null(await CallDirectoryAsync(w.B, "GetCurrentAsync"));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task PS29_another_tenants_admin_cannot_add_a_version_to_this_tenant_and_its_own_record_starts_at_version_1()
    {
        var w = await WorldAsync();
        await RecordOkAsync(w.AdminA, ProfileA(1), 0);
        var beforeA = await VersionRowsAsync(w.A);

        // B の管理者が A の今の版（1）を名乗っても、B の今の版（なし＝0）に対して 409 で、A に版2は足されない
        await AssertProblemAsync(await RecordAsync(w.AdminB, ProfileB(2), 1), HttpStatusCode.Conflict, "facility-profile-version-conflict");
        Assert.Equal(beforeA, await VersionRowsAsync(w.A));
        Assert.Equal(0, await CountVersionsAsync(w.B));

        // B の記録は B の医療機関の版1になり、A は変わらない
        await RecordOkAsync(w.AdminB, ProfileB(1), 0);
        Assert.Equal(1, await CountAdminAsync($"SELECT count(*) FROM {Table} WHERE tenant_id = @t AND version = 1 AND prev_version IS NULL", ("t", w.B.Id)));
        Assert.Equal(beforeA, await VersionRowsAsync(w.A));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("Hazard", "HZ-566")]
    public async Task PS29_row_security_alone_hides_the_other_tenants_rows_from_the_app_role_and_refuses_writing_them()
    {
        // 照会の共通フィルタ（EF）を通らない生の SQL を、アプリが実際に使う役割（zero_app_login）で流す。行単位のセキュリティだけで分かれることを見る。
        var w = await TwoTenantsAsync();
        Assert.Equal(2, await CountVersionsAsync(w.A)); // 比べるため：管理用の接続には両方の行がある
        Assert.Equal(1, await CountVersionsAsync(w.B));

        Assert.Equal(2L, await AppScalarAsync(w.A.Id, $"SELECT count(*) FROM {Table}"));
        Assert.Equal(0L, await AppScalarAsync(w.A.Id, $"SELECT count(*) FROM {Table} WHERE tenant_id = @b", ("b", w.B.Id)));
        Assert.Equal(1L, await AppScalarAsync(w.B.Id, $"SELECT count(*) FROM {Table}"));
        Assert.Equal(0L, await AppScalarAsync(w.B.Id, $"SELECT count(*) FROM {Table} WHERE tenant_id = @a", ("a", w.A.Id)));
        Assert.Equal(0L, await AppScalarAsync(null, $"SELECT count(*) FROM {Table}")); // 医療機関が未設定ならどの行も見えない
        Assert.Equal(0L, await AppScalarAsync(w.A.Id, $"SELECT count(*) FROM {Table} WHERE name = @n", ("n", ProfileB(1).Name)));

        // A の文脈で B の医療機関の行を足そうとすると、行単位のセキュリティ（WITH CHECK）が拒む
        var state = await AppSqlStateAsync(w.A.Id, $"""
            INSERT INTO {Table} (id, tenant_id, version, prev_version, name, address, phone, prefecture_code, institution_code, recorded_at, recorded_by, request_id)
            VALUES (gen_random_uuid(), @b, 2, 1, '架空乙内科〈偽〉', '架空県乙市', NULL, '27', '0000002', now(), @s, gen_random_uuid())
            """, ("b", w.B.Id), ("s", w.AdminAStaff.StaffId));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, state);
        Assert.Equal(1, await CountVersionsAsync(w.B));
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    [Trait("Req", "NFR-015-3")]
    public async Task PS29_the_isolation_catalog_finds_the_table_with_a_non_null_tenant_id_and_exactly_the_tenant_policy()
    {
        await WorldAsync(); // 起動して移行を当てる
        await using var owner = await new IsolationDb(Root).OpenOwnerAsync();

        // 目録の照会（TenantCatalogTests の ModuleTables と同じ条件）にこの表が載る。医療機関で分けない表の一覧（ExemptTables）には入れない
        Assert.Equal(1L, await IsolationDb.ScalarAsync(owner, """
            SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind IN ('r', 'p') AND n.nspname = 'access' AND c.relname = 'facility_profile_version'
            """));
        Assert.Equal(1L, await IsolationDb.ScalarAsync(owner, """
            SELECT count(*) FROM pg_attribute
            WHERE attrelid = 'access.facility_profile_version'::regclass AND attname = 'tenant_id' AND atttypid = 'uuid'::regtype AND attnotnull AND NOT attisdropped
            """));
        // ENABLE と FORCE、許可のポリシーは1つで、目録の試験の定義（TO なし・FOR ALL・式が完全一致）と同じ
        Assert.Empty(await TenantCatalogTests.FindRowSecurityProblemsAsync(owner, [Table]));
        // 一意制約（版の番号・頼みの ID）は tenant_id を先頭に置く（5.7）
        Assert.Equal(2L, await IsolationDb.ScalarAsync(owner, """
            SELECT count(*) FROM pg_index i
            WHERE i.indrelid = 'access.facility_profile_version'::regclass AND i.indisunique AND i.indnkeyatts = 2
              AND (SELECT a.attname FROM pg_attribute a WHERE a.attrelid = i.indrelid AND a.attnum = i.indkey[0]) = 'tenant_id'
              AND (SELECT a.attname FROM pg_attribute a WHERE a.attrelid = i.indrelid AND a.attnum = i.indkey[1]) IN ('version', 'request_id')
            """));
    }
}
