using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;

namespace Zero.Api.Tests.Authorization;

// 職員・職種と、操作ごとの認可（#85、リスクA）の受入テストの共通部分。実装より先に、受入条件だけから書いている（qa、PR #125）。
// 仮定は次の3つの入れ物に閉じ込めた。
//   1. AuthzApi：APIのパスと本文の形
//   2. Req701Table：REQ-701 の表を、実装とは別に、試験のデータとして書き写したもの（実装の定数を読み込まない）
//   3. AuthzTestBase の「接ぎ目」：職員の作成、設定のDB直書き、記録の読み出しなど
// 実装担当が決めたこと（設計メモ docs/specs/authorization.md）：
//   - AuthzApi のパスと本文の形は、仮定のまま実装した（PUT /api/admin/staff/{staffId}/roles、GET …/roles/history、/api/settings/{key}）。
//   - 操作の識別子は Req701Table の Id をそのまま実装の Operation の Id にした。見る操作は Id + ".view"。
//   - 職種は access.staff の名前の配列で持つ（職種ごとの行は作らない）。CountStaffRoleRowsVisibleToAsync は配列の長さの合計を数える。
//   - 拒否の記録は access.authorization_denial、職種の変更の記録は access.staff_role_change（#86 の監査ができたら移す）。
//   - 権限の設定は、設定のモジュールができるまで access.permission_setting に置く。設定を読めない状態は、zero_app の SELECT を外して作る。
//   - 職員の作成は、職員を登録するAPI（#84）ができるまで、運用者のコマンドと同じ所有者の経路（AccessOperator）を使う。
// 架空のデータだけを使う（試験 太郎、kakuu-01 など）。乱数は使わず、同じデータが毎回作れる。

/// <summary>REQ-701 の表の列。管理者は表の列にない職種で、単独では診療の操作を持たない、と仮定する（確認事項 Q-17）。</summary>
public enum Role
{
    Physician,
    Nurse,
    Dietitian,
    Clerk,
    Admin,
}

public static class RoleNames
{
    /// <summary>APIと保存で使う職種の識別子（推測）。</summary>
    public static string Of(Role role) => role switch
    {
        Role.Physician => "physician",
        Role.Nurse => "nurse",
        Role.Dietitian => "dietitian",
        Role.Clerk => "clerk",
        Role.Admin => "admin",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };
}

/// <summary>表の1つの欄。</summary>
public enum Cell
{
    /// <summary>○：できる。</summary>
    Yes,

    /// <summary>×：できない。</summary>
    No,

    /// <summary>△：医療機関の設定で許せる（既定は許さない）。</summary>
    BySetting,

    /// <summary>閲：見るだけ。書く操作（行のID）は拒まれ、見る操作（行のID + ".view"）はできる。</summary>
    ViewOnly,

    /// <summary>―：当てはまらない。試験しない。</summary>
    NotApplicable,
}

/// <param name="Id">操作の識別子（推測。接ぎ目 MapOperationProbes が実装の操作に対応づける）。</param>
/// <param name="Reqs">表の行が指す要求の番号。</param>
/// <param name="SettingKey">「△」の欄を広げる設定のキー（tenant-settings.md 7.1節）。</param>
public sealed record Row(string Id, string Label, string Reqs, Cell Physician, Cell Nurse, Cell Dietitian, Cell Clerk, string? SettingKey = null)
{
    public Cell For(Role role) => role switch
    {
        Role.Physician => Physician,
        Role.Nurse => Nurse,
        Role.Dietitian => Dietitian,
        Role.Clerk => Clerk,
        Role.Admin => Cell.No, // 管理者は表の列にない。単独では診療の操作を持たない（推測）
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };

    public string ViewId => Id + ".view";
}

/// <summary>
/// REQ-701 の既定の範囲の表（docs/requirements/common.md）を書き写したもの。
/// 「食物アレルギーのみ○」などの限定つきの欄は、限定の中身を別の行（.food など）に分けた。
/// 「閲」の欄は、書く操作（行のID）が拒まれ、見る操作（行のID + ".view"）が通ることを確かめる。
/// 表を変える変更は、この一覧も変える必要があり、レビューで目に入る。
/// </summary>
public static class Req701Table
{
    private const Cell O = Cell.Yes;
    private const Cell X = Cell.No;
    private const Cell D = Cell.BySetting;
    private const Cell V = Cell.ViewOnly;
    private const Cell N = Cell.NotApplicable;

    public static readonly IReadOnlyList<Row> Rows =
    [
        new("patient.register", "患者の登録・基本情報の訂正", "REQ-201・208", O, D, X, O, "staff.patient_registration_roles"),
        new("patient.duplicate_flag", "同一人物の疑いの印", "REQ-209", O, O, X, O),
        new("patient.basic.read", "患者の検索・基本情報の閲覧", "REQ-203", O, O, O, O),
        new("insurance.record", "保険の記録", "REQ-207", V, V, X, O),
        new("allergy.record", "アレルギー・既往・服薬歴の記録", "REQ-205・206", O, O, X, V),
        new("allergy.record.food", "食物アレルギーの記録", "REQ-205", O, O, O, X),
        new("appointment.manage", "予約・受付", "REQ-101・103", O, O, X, O),
        new("appointment.manage.nutrition", "栄養指導の予約", "REQ-101", O, O, O, O),
        new("questionnaire.import", "問診の取込と確認", "REQ-102", O, O, V, O),
        new("preinterview.record", "予診の記録", "REQ-106", O, O, X, X),
        new("preinterview.record.height_weight", "予診の身長・体重", "REQ-106", O, O, O, X),
        new("record.physician.write", "医師の記録（SOAP）を書く・確定する", "REQ-303・320", O, X, X, X),
        new("record.history.read", "患者の過去の記録（時系列）を読む", "REQ-302", O, O, O, X),
        new("record.version.print", "確定した記録の版の印刷・出力", "REQ-324", O, X, X, X), // #550。どの設定でも広げられない
        new("record.nursing.write", "看護記録を書く・確定する", "REQ-305", V, O, V, X),
        new("record.nutrition.write", "栄養指導の記録を書く・確定する", "REQ-306", V, V, O, X),
        new("delegated_entry.record", "代行入力（記録）", "REQ-307", N, D, X, D, "staff.delegated_entry.record"),
        new("delegated_entry.prescription", "代行入力（処方）", "REQ-307", N, D, X, D, "staff.delegated_entry.prescription"),
        new("delegated_entry.lab_order", "代行入力（検査）", "REQ-307", N, D, X, D, "staff.delegated_entry.lab_order"),
        new("delegated_entry.procedure", "代行入力（処置）", "REQ-307", N, D, X, D, "staff.delegated_entry.procedure"),
        new("order.confirm", "病名・処方・検査・処置の指示の確定", "REQ-401・404・410・413", O, X, X, X),
        new("disease.read", "病名を見る", "REQ-407", O, V, V, X), // #470。看護師・管理栄養士は今の病名だけ
        new("order.nutrition_request.confirm", "栄養指導の依頼を出す・確定する", "REQ-412", O, X, X, X),
        new("procedure.execution.record", "処置・注射の実施の記録", "REQ-413", O, O, X, X),
        new("verbal_order.execution.record", "口頭指示による実施の記録", "REQ-414", O, O, X, X),
        new("verbal_order.confirm", "口頭指示の追認", "REQ-414", O, X, X, X),
        new("specimen.collect", "検体の採取の記録", "REQ-411", O, O, X, X),
        new("specimen.submit", "検体の提出の記録", "REQ-411", O, O, X, O),
        new("billing.operate", "会計連携の操作・照合", "REQ-501〜505", V, V, X, O),
        new("prescription.print", "処方箋の印刷", "REQ-511", O, D, X, O, "staff.prescription_print_roles"),
        new("lab_result.import", "検査結果の取込・照合", "REQ-601・602", O, O, X, O),
        new("lab_result.confirm", "検査結果の確認", "REQ-604", O, X, X, X),
        new("lab_result.respond", "結果への対応の記録", "REQ-605", O, O, O, O),
        // 継続管理（#273、docs/specs/care-followup.md 8.3節。職種の範囲は【推測】で、M5 の要求で analyst が確かめる）
        new("care.task.read", "継続管理の作業の一覧・詳細を読む", "care-followup.md 8.3", O, O, O, O),
        new("care.extraction.run", "受診中断の抽出を動かす", "care-followup.md 8.3", O, O, O, O),
        new("care.task.handle", "継続管理の作業の割当・連絡・閉じる", "care-followup.md 8.3", O, O, O, O),
        new("care.enrollment.manage", "管理対象の台帳の登録・終了", "care-followup.md 8.3", O, O, X, X),
        // 文書（#550、docs/specs/documents.md 8節）。文書を書く・確定する・訂正する・取消す・破棄する・知らせを確かめる・中身を読むのは医師だけ。代行入力（REQ-307）は後のチケット
        new("document.write", "文書を書く・確定する・訂正する・取消す", "REQ-330・331", O, X, X, X),
        new("document.print", "確定した文書の印刷・交付の記録と一覧", "REQ-330・332", O, O, X, O),
    ];

    /// <summary>REQ-701 の2：設定で変えられない、医師だけの操作（tenant-settings.md 6.1節の一覧と同じ中身）。</summary>
    public static readonly IReadOnlySet<string> PhysicianOnly = new HashSet<string>(StringComparer.Ordinal)
    {
        "order.confirm", // 処方・検査・処置・病名の確定
        "order.nutrition_request.confirm", // 栄養指導の依頼の確定
        "record.physician.write", // 医師の記録の確定
        "verbal_order.confirm", // 口頭指示の追認
        "document.write", // 文書の確定・訂正・取消（#550）
        "record.version.print", // 確定した記録の版の印刷（#550）
    };

    /// <summary>医師以外の職種が医師だけの操作をするための組み合わせ（職種を複数持つ場合を含む。医師を含まない）。</summary>
    public static readonly IReadOnlyList<Role[]> NonPhysicianCombinations =
    [
        [Role.Nurse],
        [Role.Dietitian],
        [Role.Clerk],
        [Role.Admin],
        [Role.Nurse, Role.Admin],
        [Role.Nurse, Role.Dietitian, Role.Clerk, Role.Admin],
    ];

    /// <summary>表で「×」「閲」の欄（書く操作が拒まれる）と、設定を足さない既定での「△」。管理者は表の列にないので Admin 単独も加える。</summary>
    public static IEnumerable<TheoryDataRow<string, Role>> ForbiddenCells() =>
        from row in Rows
        from role in Enum.GetValues<Role>()
        where row.For(role) is Cell.No or Cell.ViewOnly or Cell.BySetting
        select new TheoryDataRow<string, Role>(row.Id, role);

    public static IEnumerable<TheoryDataRow<string, Role>> AllowedCells() =>
        from row in Rows
        from role in Enum.GetValues<Role>()
        where row.For(role) == Cell.Yes
        select new TheoryDataRow<string, Role>(row.Id, role);

    public static IEnumerable<TheoryDataRow<string, Role>> ViewOnlyCells() =>
        from row in Rows
        from role in Enum.GetValues<Role>()
        where row.For(role) == Cell.ViewOnly
        select new TheoryDataRow<string, Role>(row.Id, role);

    public static IEnumerable<TheoryDataRow<string, Role>> BySettingCells() =>
        from row in Rows
        from role in Enum.GetValues<Role>()
        where row.For(role) == Cell.BySetting
        select new TheoryDataRow<string, Role>(row.Id, role);

    public static IEnumerable<TheoryDataRow<string>> PhysicianOnlyIds() =>
        PhysicianOnly.Order(StringComparer.Ordinal).Select(id => new TheoryDataRow<string>(id));

    public static IEnumerable<TheoryDataRow<string>> AllRowIds() => Rows.Select(r => new TheoryDataRow<string>(r.Id));

    public static Row Find(string id) => Rows.Single(r => r.Id == id);
}

/// <summary>APIの形（qa が推測で書き、#85 の実装がこのとおりにした。docs/specs/authorization.md 5節）。</summary>
public static class AuthzApi
{
    /// <summary>職員の職種を差し替える（PUT。管理者だけ）。本文 { roles: [...], reason }。</summary>
    public static string StaffRoles(Guid staffId) => $"/api/admin/staff/{staffId}/roles";

    /// <summary>職種の変更の履歴（GET。管理者だけ）。</summary>
    public static string StaffRoleHistory(Guid staffId) => $"/api/admin/staff/{staffId}/roles/history";

    /// <summary>設定のAPI（tenant-settings.md 8節）。</summary>
    public static string Setting(string key) => $"/api/settings/{Uri.EscapeDataString(key)}";

    /// <summary>試験用の探り口：操作ごとに1つ。見る操作（.view）は GET、そのほかは POST。</summary>
    public static string Probe(string operationId) => $"/api/test-probe/{operationId}";

    /// <summary>表のどの行にも載っていない操作の探り口。</summary>
    public const string UnlistedProbe = "/api/test-probe/unlisted";
}

public sealed record TestStaff(TestUser User, Guid StaffId, IReadOnlyList<Role> Roles);

/// <summary>拒まれた操作の記録。Body は記録の全部の列をつないだ文字列（患者情報が入っていないことの確認に使う）。</summary>
public sealed record DeniedRecord(string Operation, string Actor, DateTimeOffset At, string Body);

public sealed record RoleChangeRecord(string ChangedBy, DateTimeOffset At, IReadOnlyList<string> Before, IReadOnlyList<string> After);

/// <summary>職員・認可の試験の土台。接ぎ目（virtual）は #85 の実装で埋める。</summary>
public abstract class AuthzTestBase : AuthTestBase
{
    /// <summary>患者の名前に当たる架空の文字列。探り口の本文に入れ、ログ・記録に出ないことを確かめる。</summary>
    protected const string FictionalPatientName = "試験 花子（架空の患者）";

    protected static readonly string[] NurseNames = ["nurse"];
    protected static readonly string[] NurseAndClerk = ["nurse", "clerk"];
    protected static readonly string[] PhysicianNames = ["physician"];
    protected static readonly string[] PhysicianAndAdmin = ["physician", "admin"];
    protected static readonly string[] ActionNames = ["read", "create", "update", "confirm"];

    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _probeHits = new();

    /// <summary>探り口の本体まで届いた（認可を通った）操作の識別子。拒まれた操作はここに入らない。</summary>
    protected IReadOnlyList<string> ProbeHits => _probeHits.ToArray();

    /// <summary>
    /// 探り口の本体。MapOperationProbes はすべての探り口でこれを返す。認可を通ったときだけ呼ばれるので、
    /// 「拒んだ操作の中身が動いていない」ことまで確かめられる。
    /// </summary>
    protected IResult ProbeBody(string operationId)
    {
        _probeHits.Enqueue(operationId);
        return Results.Ok(new { operation = operationId });
    }

    protected override void ConfigureHost(IWebHostBuilder builder) =>
        builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(new ProbeStartupFilter(this)));

    private sealed class ProbeStartupFilter(AuthzTestBase test) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            // 実装側の認証・認可の後ろに、探り口を足す（足し方は接ぎ目の実装で決める。app がエンドポイントを足せない形なら、ここを直す）
            app.UseEndpoints(endpoints =>
            {
                test.MapOperationProbes(endpoints, AllProbeIds());
                test.MapUnlistedOperationProbe(endpoints, AuthzApi.UnlistedProbe);
            });
        };
    }

    // ---- 接ぎ目（#85 の実装に合わせて埋めた。実装担当） ----

    /// <summary>
    /// 試験のアプリに、操作ごとの探り口（Req701Table の各行の Id と ViewId）を足す。実装の `.RequireOperation(Operation.X)` で認可をかけ、
    /// 認可を通ったら ProbeBody(id) を返す。パスは AuthzApi.Probe。業務のAPI（患者・処方など）はまだないので、
    /// 操作の認可の仕組みそのものを探り口で確かめる。M3 以降の行は後続のチケットが足す。
    /// 試験の識別子に当たる操作が実装の定義になければ、試験の準備で止める（定義の漏れを見逃さない）。
    /// </summary>
    protected virtual void MapOperationProbes(IEndpointRouteBuilder endpoints, IReadOnlyList<string> operationIds)
    {
        foreach (var id in operationIds)
        {
            var operation = Operation.Find(id) ?? throw new InvalidOperationException($"操作 {id} が実装の定義（Operation）にない");
            var probe = id.EndsWith(".view", StringComparison.Ordinal)
                ? endpoints.MapGet(AuthzApi.Probe(id), () => ProbeBody(id))
                : endpoints.MapPost(AuthzApi.Probe(id), () => ProbeBody(id));
            probe.RequireOperation(operation);
        }
    }

    /// <summary>
    /// 表のどの行にも載っていない操作の探り口（M3 以降の行が足される前の状態）。操作の定義だけを作り（Operation.All には入らない）、
    /// 表（PermissionTable）には行を足さない。
    /// </summary>
    protected virtual void MapUnlistedOperationProbe(IEndpointRouteBuilder endpoints, string path) =>
        endpoints.MapPost(path, () => ProbeBody("unlisted")).RequireOperation(new Operation("unlisted", "test.unlisted", OperationAction.Create));

    /// <summary>
    /// 職員（利用者と職員の対）を作り、職種を付ける。職種なしなら空の一覧。所有者の接続で作る。
    /// 職員を作るAPIは #84 で作るので、運用者のコマンドと同じ所有者の経路（AccessOperator）を使う。作成は職種の変更の記録に入らない。
    /// </summary>
    protected virtual async Task<TestStaff> CreateStaffAsync(TestTenant tenant, string userId, string displayName, params Role[] roles)
    {
        var secret = SecretFor(userId);
        var (_, staff) = await AccessOperator.CreateUserAsync(
            Root.Database.OwnerConnectionString, new TenantId(tenant.Id), LoginId.Parse(userId), displayName, Password,
            roles.Select(ToStaffRole).ToArray(), secret, requireNoUsers: false, Clock, Ct);
        var user = new TestUser(tenant, userId, displayName, Password, secret, roles.Contains(Role.Admin));
        return new TestStaff(user, staff.Value, roles);
    }

    /// <summary>
    /// 医療機関ごとの設定（区分 Permission）の保存値を、DBに直接書く（APIの検証を通さない）。
    /// 設定のモジュールができるまでの置き場所 access.permission_setting（値は jsonb、DB は型だけを確かめる）。
    /// </summary>
    protected virtual async Task WritePermissionSettingDirectAsync(TestTenant tenant, string key, string jsonValue)
    {
        const string Sql = """
            INSERT INTO access.permission_setting (tenant_id, key, value, revision, updated_at, updated_by)
            VALUES (@t, @k, @v::jsonb, 1, now(), 'f0000000-0000-4000-8000-0000000000f0')
            ON CONFLICT (tenant_id, key) DO UPDATE SET value = EXCLUDED.value, revision = access.permission_setting.revision + 1
            """;
        await using var connection = await OwnerForAsync(tenant);
        await using var command = new NpgsqlCommand(Sql, connection.Connection, connection.Transaction);
        command.Parameters.AddWithValue("t", tenant.Id);
        command.Parameters.AddWithValue("k", key);
        command.Parameters.AddWithValue("v", jsonValue);
        await command.ExecuteNonQueryAsync(Ct);
        await connection.Transaction.CommitAsync(Ct);
    }

    /// <summary>
    /// 設定のテーブルを読めない状態にする（医師だけの判定は設定を読まない。tenant-settings.md T-F2）。
    /// 実行用の受け皿 zero_app から、この試験のDBの access.permission_setting の SELECT を外す（表の権限はDBごと）。
    /// </summary>
    protected virtual async Task MakeSettingsUnreadableAsync()
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("REVOKE SELECT ON access.permission_setting FROM zero_app", connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>
    /// 拒まれた操作の記録（誰が・いつ・何を）を読む（REQ-701 の5）。#86 の監査ができるまでの置き場所 access.authorization_denial。
    /// 本文は行の全部の列（row_to_json）。
    /// </summary>
    protected virtual async Task<IReadOnlyList<DeniedRecord>> ReadDeniedRecordsAsync(TestTenant tenant)
    {
        const string Sql = """
            SELECT d.operation, u.login_id, d.occurred_at, row_to_json(d)::text
            FROM access.authorization_denial d JOIN access.user_account u ON u.id = d.actor_user_id
            ORDER BY d.id
            """;
        var rows = new List<DeniedRecord>();
        await using var connection = await OwnerForAsync(tenant);
        await using var command = new NpgsqlCommand(Sql, connection.Connection, connection.Transaction);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new DeniedRecord(reader.GetString(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetString(3)));
        }

        return rows;
    }

    /// <summary>職種の変更の記録を読む（REQ-701 の3。access.staff_role_change）。変更者は利用者ID。</summary>
    protected virtual async Task<IReadOnlyList<RoleChangeRecord>> ReadRoleChangesAsync(TestTenant tenant, Guid staffId)
    {
        const string Sql = """
            SELECT u.login_id, c.changed_at, c.roles_before, c.roles_after
            FROM access.staff_role_change c JOIN access.user_account u ON u.id = c.changed_by
            WHERE c.staff_id = @s ORDER BY c.id
            """;
        var rows = new List<RoleChangeRecord>();
        await using var connection = await OwnerForAsync(tenant);
        await using var command = new NpgsqlCommand(Sql, connection.Connection, connection.Transaction);
        command.Parameters.AddWithValue("s", staffId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new RoleChangeRecord(reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetFieldValue<string[]>(2), reader.GetFieldValue<string[]>(3)));
        }

        return rows;
    }

    /// <summary>
    /// 職員の職種の数（職員と職種の組の数）を、その医療機関の文脈で数える（別の医療機関の行が見えないことの確認）。
    /// 職種は access.staff の名前の配列なので、配列の長さを足す。実行用の利用者の接続（行単位のセキュリティが効く）で読む。
    /// </summary>
    protected virtual async Task<long> CountStaffRoleRowsVisibleToAsync(TestTenant tenant)
    {
        await using var connection = await new TenantIsolation.IsolationDb(Root).OpenAppAsync();
        await using var transaction = await TenantIsolation.IsolationDb.BeginForAsync(connection, tenant.Id.ToString());
        await using var command = new NpgsqlCommand("SELECT coalesce(sum(cardinality(roles)), 0)::bigint FROM access.staff", connection, transaction);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>「医師だけの操作」の一覧を、実装が持つ定数から読み出す（tenant-settings.md T-F5）。</summary>
    protected virtual IReadOnlySet<string> ReadPhysicianOnlyOperationIds() =>
        PhysicianOnlyOperations.All.Select(o => o.Id).ToHashSet(StringComparer.Ordinal);

    /// <summary>操作の種類の定義の一覧を、実装の定義から読み出す。「操作」と「情報の区分」の組み合わせ（NFR-008 の1）。</summary>
    protected virtual IReadOnlyList<(string Id, string InformationCategory, string Action)> ReadOperationDefinitions() =>
        Operation.All.Select(o => (o.Id, o.InformationCategory, o.Action.ToString().ToLowerInvariant())).ToList();

    private static StaffRole ToStaffRole(Role role) => role switch
    {
        Role.Physician => StaffRole.Physician,
        Role.Nurse => StaffRole.Nurse,
        Role.Dietitian => StaffRole.Dietitian,
        Role.Clerk => StaffRole.Clerk,
        Role.Admin => StaffRole.Admin,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };

    private async Task<OwnerTransaction> OwnerForAsync(TestTenant tenant)
    {
        var connection = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        var transaction = await TenantIsolation.IsolationDb.BeginForAsync(connection, tenant.Id.ToString());
        return new OwnerTransaction(connection, transaction);
    }

    private sealed record OwnerTransaction(NpgsqlConnection Connection, NpgsqlTransaction Transaction) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Transaction.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }

    // ---- 判定の部品 ----

    protected static IReadOnlyList<string> AllProbeIds() =>
        Req701Table.Rows.SelectMany(r => new[] { r.Id, r.ViewId }).ToList();

    protected async Task<(Browser Browser, TestStaff Staff)> LoggedInAsync(TestTenant tenant, string userId, params Role[] roles)
    {
        var staff = await CreateStaffAsync(tenant, userId, "試験 " + userId, roles);
        var browser = NewBrowser();
        using var login = await browser.LoginAsync(staff.User, Clock.GetUtcNow());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return (browser, staff);
    }

    /// <summary>探り口を呼ぶ。見る操作（.view）は GET、そのほかは POST（本文に架空の患者の名前を入れる）。</summary>
    protected static Task<HttpResponseMessage> CallAsync(Browser browser, string operationId) =>
        operationId.EndsWith(".view", StringComparison.Ordinal)
            ? browser.GetAsync(AuthzApi.Probe(operationId))
            : browser.PostAsync(AuthzApi.Probe(operationId), new { patientName = FictionalPatientName });

    protected static async Task AssertForbiddenAsync(HttpResponseMessage response, string because)
    {
        Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{because}：403 のはずが {(int)response.StatusCode}");
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(FictionalPatientName, text, StringComparison.Ordinal);
    }

    protected static object RolesBody(string[] roles, int rolesRevision = 0) => new { roles, reason = "試験のため", rolesRevision };

    /// <summary>
    /// 職種を変える準備の操作（変更そのものを確かめる試験は、Access の Issue84Approval* にある）。職種の変更は、別の管理者の承認で適用される（#84）。
    /// 承認の流れを試さない場面のために、この医療機関を「申請した人が自分で承認できる」（兼務）にしてから変える。兼務でも、管理者の職種を付ける・外すなどの守る変更は、
    /// ほかの管理者がいれば、その人の承認が要るので、<paramref name="approver"/> を渡す。
    /// </summary>
    protected static async Task PutRolesApprovedAsync(Browser admin, Browser? approver, Guid staffId, string reason, params Role[] roles)
    {
        var revision = await AllowSelfApprovalAndReadRolesRevisionAsync(admin, staffId);
        using var response = await admin.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(staffId), new { roles = roles.Select(RoleNames.Of).ToArray(), reason, rolesRevision = revision });
        if (approver is null)
        {
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"職種の変更が {(int)response.StatusCode}（202 なら、ほかの管理者の承認が要る場面）");
            return;
        }

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var change = System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["change"]!["id"]!;
        using var approved = await approver.PostAsync($"/api/admin/staff-changes/{change}/approve");
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
    }

    /// <summary>承認する別の管理者が要らない場面の <see cref="PutRolesApprovedAsync"/>。</summary>
    protected static Task PutRolesAsync(Browser admin, Guid staffId, string reason, params Role[] roles) => PutRolesApprovedAsync(admin, null, staffId, reason, roles);

    /// <summary>この職員の医療機関に、運用者が兼務を認めた状態を作り（すでにあれば何もしない）、今の職種の版番号を返す。</summary>
    protected static async Task<int> AllowSelfApprovalAndReadRolesRevisionAsync(Browser admin, Guid staffId)
    {
        var database = admin.Database ?? throw new InvalidOperationException("DB の分からないブラウザ");
        await using var connection = new NpgsqlConnection(database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            WITH allowed AS (
                INSERT INTO access.approval_policy (tenant_id, self_approval, revision) SELECT tenant_id, true, 1 FROM access.staff WHERE id = @s
                ON CONFLICT (tenant_id) DO NOTHING RETURNING tenant_id),
            recorded AS (
                INSERT INTO access.approval_policy_change (id, tenant_id, self_approval_before, self_approval_after, revision, actor_kind, approval_kind, reason, changed_at)
                SELECT gen_random_uuid(), tenant_id, false, true, 1, 'operator', 'operator', '試験の準備', now() FROM allowed)
            SELECT roles_revision FROM access.staff WHERE id = @s
            """, connection);
        command.Parameters.AddWithValue("s", staffId);
        return (int)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>
    /// 設定を変える要求。権限の設定（<c>staff.…</c>）は、兼務を許していない医療機関では申請になり（202）、別の管理者が承認するまで変わらない（#84 の実装F。
    /// 変えるところまで進めるのは <see cref="ChangePermissionSettingAsync"/>）。ほかの区分の設定は、1人で変わる（200）。
    /// </summary>
    protected static Task<HttpResponseMessage> PutSettingAsync(Browser admin, string key, object value, int expectedRevision = 0) =>
        admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(key), new { value, useDefault = false, expectedRevision, reason = "試験のため" });

    /// <summary>権限の設定を、別の管理者 <paramref name="approver"/> の承認で変える（申請と承認そのものを確かめる試験は、Access の Issue84PermissionSetting* にある）。</summary>
    protected static async Task ChangePermissionSettingAsync(Browser requester, Browser approver, string key, object value, int expectedRevision = 0)
    {
        using var requested = await PutSettingAsync(requester, key, value, expectedRevision);
        await ApproveSettingAsync(requested, approver);
    }

    /// <summary>権限の設定の申請（202）を、別の管理者が承認する。</summary>
    protected static async Task ApproveSettingAsync(HttpResponseMessage requested, Browser approver)
    {
        var id = await Access.StaffApproval.AcceptedIdAsync(requested);
        using var approved = await Access.StaffApproval.ApproveAsync(approver, id);
        Assert.True(approved.StatusCode == HttpStatusCode.OK, $"権限の設定の承認が {(int)approved.StatusCode}：{await approved.Content.ReadAsStringAsync(Ct)}");
    }
}
