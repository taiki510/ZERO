using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.Authorization;

// 職員・職種と、操作ごとの認可（#85、リスクA）の受入テストの共通部分。実装より先に、受入条件だけから書いている（qa）。
// #85 用の設計メモはまだない。仮定は次の3つの入れ物に閉じ込めた。#85 の設計で決まったら、この1ファイルだけを直す。
//   1. AuthzApi：APIのパスと本文の形（推測）
//   2. Req701Table：REQ-701 の表を、実装とは別に、試験のデータとして書き写したもの（実装の定数を読み込まない）
//   3. AuthzTestBase の「接ぎ目」：職員の作成、設定のDB直書き、記録の読み出しなど。まだない部分は NotImplementedException を投げる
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
        new("insurance.record", "保険の記録", "REQ-207", V, V, X, O),
        new("allergy.record", "アレルギー・既往・服薬歴の記録", "REQ-205・206", O, O, X, V),
        new("allergy.record.food", "食物アレルギーの記録", "REQ-205", O, O, O, X),
        new("appointment.manage", "予約・受付", "REQ-101・103", O, O, X, O),
        new("appointment.manage.nutrition", "栄養指導の予約", "REQ-101", O, O, O, O),
        new("questionnaire.import", "問診の取込と確認", "REQ-102", O, O, V, O),
        new("preinterview.record", "予診の記録", "REQ-106", O, O, X, X),
        new("preinterview.record.height_weight", "予診の身長・体重", "REQ-106", O, O, O, X),
        new("record.physician.write", "医師の記録（SOAP）を書く・確定する", "REQ-303・320", O, X, X, X),
        new("record.nursing.write", "看護記録を書く・確定する", "REQ-305", V, O, V, X),
        new("record.nutrition.write", "栄養指導の記録を書く・確定する", "REQ-306", V, V, O, X),
        new("delegated_entry.record", "代行入力（記録）", "REQ-307", N, D, X, D, "staff.delegated_entry.record"),
        new("delegated_entry.prescription", "代行入力（処方）", "REQ-307", N, D, X, D, "staff.delegated_entry.prescription"),
        new("delegated_entry.lab_order", "代行入力（検査）", "REQ-307", N, D, X, D, "staff.delegated_entry.lab_order"),
        new("delegated_entry.procedure", "代行入力（処置）", "REQ-307", N, D, X, D, "staff.delegated_entry.procedure"),
        new("order.confirm", "病名・処方・検査・処置の指示の確定", "REQ-401・404・410・413", O, X, X, X),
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
    ];

    /// <summary>REQ-701 の2：設定で変えられない、医師だけの操作（tenant-settings.md 6.1節の一覧と同じ中身）。</summary>
    public static readonly IReadOnlySet<string> PhysicianOnly = new HashSet<string>(StringComparer.Ordinal)
    {
        "order.confirm", // 処方・検査・処置・病名の確定
        "order.nutrition_request.confirm", // 栄養指導の依頼の確定
        "record.physician.write", // 医師の記録の確定
        "verbal_order.confirm", // 口頭指示の追認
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

/// <summary>#85 の設計で確定したら直す、APIの形の仮定（すべて推測。報告に列挙した）。</summary>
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

    // ---- 接ぎ目 ----

    /// <summary>
    /// 試験のアプリに、操作ごとの探り口（Req701Table の各行の Id と ViewId）を足す。実装の `.RequireOperation(Operation.X)` で認可をかけ、
    /// 認可を通ったら ProbeBody(id) を返す。パスは AuthzApi.Probe。業務のAPI（患者・処方など）はまだないので、
    /// 操作の認可の仕組みそのものを探り口で確かめる。M3 以降の行は後続のチケットが足す。
    /// </summary>
    protected virtual void MapOperationProbes(IEndpointRouteBuilder endpoints, IReadOnlyList<string> operationIds) =>
        throw new NotImplementedException("設計メモがまだない：操作の探り口（RequireOperation の形）。#85 の設計で決まったら実装する。");

    /// <summary>表のどの行にも載っていない操作の探り口（M3 以降の行が足される前の状態）。</summary>
    protected virtual void MapUnlistedOperationProbe(IEndpointRouteBuilder endpoints, string path) =>
        throw new NotImplementedException("設計メモがまだない：表にない操作の探り口。#85 の設計で決まったら実装する。");

    /// <summary>職員（利用者と職員の対）を作り、職種を付ける。職種なしなら空の一覧。所有者の接続で作る。</summary>
    protected virtual Task<TestStaff> CreateStaffAsync(TestTenant tenant, string userId, string displayName, params Role[] roles) =>
        throw new NotImplementedException("設計メモがまだない：職員と職種の作成（#84 の職員の登録との境目）。");

    /// <summary>医療機関ごとの設定（区分 Permission）の保存値を、DBに直接書く（APIの検証を通さない）。</summary>
    protected virtual Task WritePermissionSettingDirectAsync(TestTenant tenant, string key, string jsonValue) =>
        throw new NotImplementedException("設計メモがまだない：設定のテーブルへの直接の書き込み（#81 の実装の形）。");

    /// <summary>設定のテーブルを読めない状態にする（医師だけの判定は設定を読まない。tenant-settings.md T-F2）。</summary>
    protected virtual Task MakeSettingsUnreadableAsync() =>
        throw new NotImplementedException("設計メモがまだない：設定を読めない状態にする方法。");

    /// <summary>拒まれた操作の記録（誰が・いつ・何を）を読む（REQ-701 の5）。形は #86 の監査に合わせる。</summary>
    protected virtual Task<IReadOnlyList<DeniedRecord>> ReadDeniedRecordsAsync(TestTenant tenant) =>
        throw new NotImplementedException("設計メモがまだない：拒否の記録の読み出し（#86 の形）。");

    /// <summary>職種の変更の記録を読む（REQ-701 の3）。</summary>
    protected virtual Task<IReadOnlyList<RoleChangeRecord>> ReadRoleChangesAsync(TestTenant tenant, Guid staffId) =>
        throw new NotImplementedException("設計メモがまだない：職種の変更の記録の読み出し。");

    /// <summary>職員の職種の表の行数を、その医療機関の文脈で数える（別の医療機関の行が見えないことの確認）。</summary>
    protected virtual Task<long> CountStaffRoleRowsVisibleToAsync(TestTenant tenant) =>
        throw new NotImplementedException("設計メモがまだない：職員の職種のテーブル。");

    /// <summary>「医師だけの操作」の一覧を、実装が持つ定数から読み出す（tenant-settings.md T-F5）。</summary>
    protected virtual IReadOnlySet<string> ReadPhysicianOnlyOperationIds() =>
        throw new NotImplementedException("設計メモがまだない：PhysicianOnlyOperations の読み出し方。");

    /// <summary>操作の種類の定義の一覧を、実装の定義から読み出す。「操作」と「情報の区分」の組み合わせ（NFR-008 の1）。</summary>
    protected virtual IReadOnlyList<(string Id, string InformationCategory, string Action)> ReadOperationDefinitions() =>
        throw new NotImplementedException("設計メモがまだない：操作の定義の読み出し方。");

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

    protected static object RolesBody(string[] roles) => new { roles, reason = "試験のため" };

    protected static async Task PutRolesAsync(Browser admin, Guid staffId, string reason, params Role[] roles)
    {
        using var response = await admin.SendAsync(HttpMethod.Put, AuthzApi.StaffRoles(staffId), new { roles = roles.Select(RoleNames.Of).ToArray(), reason });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    protected static Task<HttpResponseMessage> PutSettingAsync(Browser admin, string key, object value, int expectedRevision = 0) =>
        admin.SendAsync(HttpMethod.Put, AuthzApi.Setting(key), new { value, useDefault = false, expectedRevision, reason = "試験のため" });
}
