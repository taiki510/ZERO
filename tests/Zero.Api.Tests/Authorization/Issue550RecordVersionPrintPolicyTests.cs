using Zero.Modules.Access;

namespace Zero.Api.Tests.Authorization;

/// <summary>
/// 記録の版の印刷の操作 record.version.print の定義と権限の表（#550 の残り、リスクA：認可の定義を変える）の受入試験。実装より先に qa が、実装者とは独立に書いた。
/// 根拠：docs/specs/documents.md 7.4・8節・24節の2、docs/requirements/common.md の REQ-701 の1・2と表の「確定した記録の版の印刷・出力」の行、docs/specs/authorization.md 3.1・4節、docs/specs/tenant-settings.md 6節。
/// DB を使わない。印刷の口を実際に呼ぶ確かめ（誰が刷れるか、断ったときの記録）は <c>Documents/Issue550RecordPrintOperationTests.cs</c>。
/// 操作の C# の名前（<c>Operation.…</c>）は設計メモにないので使わず、識別子で探す。
/// </summary>
[Trait("Issue", "550")]
public sealed class Issue550RecordVersionPrintPolicyTests
{
    /// <summary>操作の識別子（documents.md 8節の表）。</summary>
    public const string PrintId = "record.version.print";

    private static readonly StaffRole[] Roles = [StaffRole.Physician, StaffRole.Nurse, StaffRole.Dietitian, StaffRole.Clerk, StaffRole.Admin];

    private static Operation Defined(string id) => Operation.Find(id) ?? throw new Xunit.Sdk.XunitException($"操作 {id} の定義がない");

    /// <summary>職種の組み合わせの全部（職種なしを含む32通り）。</summary>
    private static IEnumerable<HashSet<StaffRole>> EveryCombination() =>
        Enumerable.Range(0, 1 << Roles.Length).Select(bits => Roles.Where((_, i) => (bits & (1 << i)) != 0).ToHashSet());

    private static string Names(IEnumerable<StaffRole> roles) => string.Join('+', roles.Select(StaffRoles.Name)) is { Length: > 0 } names ? names : "職種なし";

    /// <summary>
    /// 要求の表の写し（<see cref="Req701Table"/>）に行を足したこと。足すと、写しを使う既存の試験（表の「×」の全部、設定を最大に広げた場合、設定の表に範囲の外の値を直接書いた場合、
    /// 設定を読めない場合、ログインしていない場合、医師だけの一覧の一致）が、この操作にもかかる。写しにない操作は、それらの試験の外に残る。
    /// </summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701-1")]
    [Trait("Req", "REQ-701-2")]
    public void REQ701_1_REQ701_2_the_copy_of_the_requirement_table_has_the_row_as_physician_only()
    {
        var row = Req701Table.Rows.SingleOrDefault(r => r.Id == PrintId) ?? throw new Xunit.Sdk.XunitException($"Req701Table.Rows に {PrintId} の行がない");
        Assert.Equal((Cell.Yes, Cell.No, Cell.No, Cell.No, (string?)null), (row.Physician, row.Nurse, row.Dietitian, row.Clerk, row.SettingKey));
        Assert.Contains(PrintId, Req701Table.PhysicianOnly);
    }

    /// <summary>コードの権限の表の行：医師だけ「○」、ほかは「×」（「△」でも「閲」でもない）。見る操作の組（authorization.md 3.1）も同じ行にある。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701-1")]
    public void REQ701_1_the_row_in_the_code_allows_only_the_physician_and_has_no_cell_a_setting_could_widen()
    {
        foreach (var (id, isView) in new[] { (PrintId, false), (PrintId + ".view", true) })
        {
            var found = PermissionTable.Find(Defined(id)) ?? throw new Xunit.Sdk.XunitException($"{id} の行が権限の表にない");
            Assert.Equal((PrintId, isView), (found.Row.Write.Id, found.IsView));
            Assert.Equal(["Yes", "No", "No", "No", "No"], Roles.Select(r => found.Row.For(r).ToString()));
            Assert.Empty(found.Row.BySettingRoles);
        }
    }

    /// <summary>「医師だけの操作」の一覧に入っていること（documents.md 8節）。表の行だけだと、後で「△」に変えるか設定の定義を足すかで広げられる。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701-2")]
    public void REQ701_2_it_is_in_the_physician_only_list_that_no_setting_can_change()
    {
        Assert.Contains(PrintId, PhysicianOnlyOperations.All.Select(o => o.Id));
        Assert.True(PhysicianOnlyOperations.Contains(Defined(PrintId)));
    }

    /// <summary>
    /// 職種の組み合わせの全部で、医師を含むときだけ許す。設定の読み手は「全部の職種を許す」と答える（どんな値が保存されていても、に当たる）が、
    /// それでも広がらず、読むこと自体もない（tenant-settings.md 6.1 の2・T-F2）。
    /// </summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701-2")]
    public async Task REQ701_2_of_all_32_combinations_of_roles_only_those_with_the_physician_are_allowed_and_no_setting_is_read()
    {
        foreach (var id in new[] { PrintId, PrintId + ".view" })
        {
            var operation = Defined(id);
            foreach (var roles in EveryCombination())
            {
                var reads = 0;
                ValueTask<IReadOnlySet<StaffRole>> AllowEveryone(PermissionSettingDefinition definition, CancellationToken cancellationToken)
                {
                    reads++;
                    return ValueTask.FromResult<IReadOnlySet<StaffRole>>(Roles.ToHashSet());
                }

                var allowed = await OperationPolicy.IsAllowedAsync(operation, roles, AllowEveryone, TestContext.Current.CancellationToken);
                Assert.True(roles.Contains(StaffRole.Physician) == allowed, $"{Names(roles)} の {id} が {(allowed ? "許された" : "拒まれた")}");
                Assert.True(reads == 0, $"{Names(roles)} の {id} の判断で設定を読んだ");
            }
        }
    }

    /// <summary>この操作を広げる設定の定義がなく、足そうとすると、どの職種を候補にしても起動時の検査が、医師だけの操作であることを理由に止める（tenant-settings.md T-F3）。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-701-2")]
    public void REQ701_2_there_is_no_setting_for_it_and_adding_one_for_any_role_stops_the_startup()
    {
        var operation = Defined(PrintId);
        Assert.DoesNotContain(PrintId, PermissionSettings.All.Select(d => d.Operation.Id));
        foreach (var candidate in Roles)
        {
            var definition = new PermissionSettingDefinition("staff.record_version_print_roles", operation, candidate);
            var error = Assert.Throws<InvalidOperationException>(() => PermissionSettings.EnsureSafe([.. PermissionSettings.All, definition]));
            Assert.Contains($"医師だけの操作 {PrintId} ", error.Message, StringComparison.Ordinal); // ほかの理由（候補の職種が「△」の外、など）で偶然に止まっていないこと
        }
    }
}
