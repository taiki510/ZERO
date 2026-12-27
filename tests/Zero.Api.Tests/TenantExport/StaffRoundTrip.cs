using System.Globalization;
using System.Text.RegularExpressions;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 職員・申請・決定・履歴の、書き出し → 空の DB への取り込み → もう一度の書き出しの往復（#84。docs/specs/staff-administration.md 14節）。
/// どの操作の並びの後でも呼べるように、試験の土台の継承でなく関数で置く（順番を変える試験 Issue84ApprovalOrderIndependenceTests の終わりでも使う）。
/// 正しく使った医療機関の書き出しを取り込みが拒む・違う中身で入れる、という誤りを見つける。失敗の文には、値でなく表の名前だけを出す。
/// </summary>
public static class StaffRoundTrip
{
    private static readonly string[] Files =
    [
        "access/user.ndjson", "access/staff.ndjson", "access/staff_role_change.ndjson", "access/staff_change_request.ndjson", "access/staff_change_decision.ndjson", "access/user_usage_change.ndjson",
    ];

    /// <summary>
    /// 表ごとの行。取り込みで捨てる資格情報の列と、書き出さない登録の要求の番号（14節）は除く。資格情報の版は、取り込みで1つ進むので、<c>@d</c> を足して比べる。
    /// </summary>
    private static readonly (string Table, string Sql)[] Rows =
    [
        ("access.user_account",
            """
            SELECT ((to_jsonb(u) - ARRAY['tenant_id', 'password_hash', 'must_change_password', 'temporary_until', 'temporary_issued_by', 'second_factor_secret', 'second_factor_enrolled_by', 'second_factor_last_step',
                                         'unfamiliar_failure_count', 'unfamiliar_window_started_at', 'unfamiliar_locked_until', 'credential_status'])
                    || jsonb_build_object('credential_revision', u.credential_revision + @d))::text
            FROM access.user_account u WHERE tenant_id = @t ORDER BY id
            """),
        ("access.staff", "SELECT (to_jsonb(s) - 'tenant_id' - 'register_request_id')::text FROM access.staff s WHERE tenant_id = @t AND @d IS NOT NULL ORDER BY id"),
        ("access.staff_role_change", "SELECT (to_jsonb(c) - 'tenant_id' - 'id')::text FROM access.staff_role_change c WHERE tenant_id = @t AND @d IS NOT NULL ORDER BY id"),
        ("access.staff_change_request", "SELECT (to_jsonb(r) - 'tenant_id')::text FROM access.staff_change_request r WHERE tenant_id = @t AND @d IS NOT NULL ORDER BY id"),
        ("access.staff_change_decision", "SELECT (to_jsonb(d) - 'tenant_id')::text FROM access.staff_change_decision d WHERE tenant_id = @t AND @d IS NOT NULL ORDER BY change_request_id"),
        ("access.user_usage_change", "SELECT (to_jsonb(h) - 'tenant_id')::text FROM access.user_usage_change h WHERE tenant_id = @t AND @d IS NOT NULL ORDER BY user_id, revision"),
    ];

    /// <summary>往復して、行もファイルも変わらない（違うのは資格情報の版が1つ進むことだけ）ことと、全員の資格情報が「再発行を待つ」になることを確かめる。</summary>
    public static async Task VerifyAsync(TestDatabase source, FakeClock clock, TestTenant tenant, Func<string, string> because)
    {
        var parent = Directory.CreateTempSubdirectory("zero-export-");
        await using var target = await NewTargetAsync(clock);
        try
        {
            var first = await ExportAsync(source, tenant, Path.Combine(parent.FullName, "first"), because);
            var (exit, output) = await TenantExportTestBase.ImportAsync(target, first);
            Assert.True(exit == 0, because($"正しく使った医療機関の書き出しを取り込めない（{exit}）：{output}"));

            foreach (var (table, sql) in Rows)
            {
                var expected = await TenantExportTestBase.TextsAsync(source, sql, ("t", tenant.Id), ("d", 1));
                var actual = await TenantExportTestBase.TextsAsync(target.Database, sql, ("t", tenant.Id), ("d", 0));
                Assert.True(expected.SequenceEqual(actual, StringComparer.Ordinal), because($"取り込んだ {table} の行が元と違う（元 {expected.Count} 行、取り込み先 {actual.Count} 行）"));
            }

            var statuses = await TenantExportTestBase.TextsAsync(target.Database, "SELECT DISTINCT credential_status FROM access.user_account WHERE tenant_id = @t", ("t", tenant.Id));
            Assert.True(statuses is ["awaiting_reissue"], because("取り込んだ人の中に、再発行を待たない人がいる"));

            var second = await ExportAsync(target.Database, tenant, Path.Combine(parent.FullName, "second"), because);
            foreach (var file in Files)
            {
                var expected = TenantExportTestBase.LinesOf(first, file).Select(l => file == Files[0] ? Advanced(l) : l);
                Assert.True(expected.SequenceEqual(TenantExportTestBase.LinesOf(second, file), StringComparer.Ordinal), because($"取り込んだ先からの書き出しの {file} が、元の書き出しと違う"));
            }
        }
        finally
        {
            parent.Delete(recursive: true);
        }
    }

    private static string Advanced(string line) => Regex.Replace(
        line, "\"credentialRevision\":([0-9]+)", m => $"\"credentialRevision\":{int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) + 1}");

    private static async Task<string> ExportAsync(TestDatabase from, TestTenant tenant, string destination, Func<string, string> because)
    {
        var (exit, _) = await TenantExportTestBase.RunAsync(from, "", "--export-tenant", tenant.Code, destination);
        Assert.True(exit == 0, because($"書き出しが {exit} で終わった"));
        return destination;
    }

    private static async Task<TenantExportTestBase.TargetSite> NewTargetAsync(FakeClock clock)
    {
        var root = new ZeroApiFactory();
        await root.InitializeAsync();
        var (exit, _) = await TenantExportTestBase.RunAsync(root.Database, "", "--migrate");
        Assert.Equal(0, exit);
        return new TenantExportTestBase.TargetSite(root, clock);
    }
}
