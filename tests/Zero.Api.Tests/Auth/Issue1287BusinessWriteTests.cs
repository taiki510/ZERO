using System.Net;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.Documents;
using Zero.Api.Tests.Orders;
using static Zero.Api.Tests.Auth.ScreenUserMatch;

namespace Zero.Api.Tests.Auth;

/// <summary>
/// SU-3（#1287、docs/specs/session-user-match.md 8.1、リスクA）：実在の対象への代表の書き込みを、前の利用者のタブから送る。実装より先に qa が、実装者とは独立に書いた。
/// 次にログインした人は同じ医療機関の医師と医事職員を兼ね、どの操作もできる（権限や医療機関の違いで断られたのを、照合の効果と取り違えないため）。
/// 断られて DB の何も変わらないこと（業務の行・監査ログ・拒否の記録・後の利用者の無操作の時刻）と、本人がそのタブでログインし直せば、同じ本文が通ることを見る。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "1287")]
[Trait("Req", "NFR-012-3")]
[Trait("Req", "NFR-007")]
public sealed class Issue1287BusinessWriteTests : Issue541SlipTestBase
{
    [Theory]
    [InlineData("患者の登録")]
    [InlineData("受付の作成")]
    [InlineData("記録の確定")]
    [InlineData("処方の確定")]
    [InlineData("処方箋の印刷の記録")]
    public async Task SU3_a_business_write_from_the_previous_users_tab_is_refused_and_leaves_no_row(string write)
    {
        var w = await WorldAsync();
        var at = await VisitAsync(w);
        var id = Guid.NewGuid();
        Func<Browser, Task<HttpResponseMessage>> send;
        switch (write)
        {
            case "患者の登録":
                send = tab => RegisterAsync(tab, Person(2), id);
                break;
            case "受付の作成":
                var another = await RegisterOkAsync(w.Clerk, Person(2));
                var encounter = CreateBody(another.Id, w.S);
                send = tab => CreateAsync(tab, encounter);
                break;
            case "記録の確定":
                var (record, revision) = await CreateDraftOkAsync(w.Physician, at.E, at.P);
                revision = await SaveOkAsync(w.Physician, record, at.P, at.E, revision, "架空の訴え", "架空の所見", "架空の評価", "架空の計画");
                send = tab => FinalizeAsync(tab, record, at.P, at.E, revision, id);
                break;
            case "処方の確定":
                var (rx, rxRevision) = await CreateRxOkAsync(w.Physician, at.E, at.P);
                rxRevision = await SaveRxOkAsync(w.Physician, rx, at.P, at.E, rxRevision, StandardLine(w.M, 1, "1"));
                send = tab => FinalizeRxAsync(tab, rx, at.P, at.E, rxRevision, id);
                break;
            case "処方箋の印刷の記録":
                var finalized = await FinalizedAsync(w, at);
                var body = await PreparedBodyAsync(w.Clerk, finalized); // 窓で見た中身の要約値まで、前の利用者のうちに用意する
                send = tab => PostIssueAsync(tab, finalized.Rx, body);
                break;
            default:
                throw new ArgumentException(write);
        }

        var physician = write is "記録の確定" or "処方の確定";
        var now = physician ? w.Physician : w.Clerk;
        var first = physician ? w.S.PhysicianStaff.User : new TestUser(w.Tenant, "test-user-01", "架空 事務一", Password, SecretFor("test-user-01"), false);
        var next = await CreateStaffAsync(w.Tenant, "test-user-21", "試験 次郎", Role.Physician, Role.Clerk);
        var old = await SwitchInAnotherTabAsync(now, next.User, Clock);

        await RefusedWithoutTraceAsync(Root.Database, $"前のタブの{write}", () => send(old));

        await LogInAsync(old, first, Clock);
        using var accepted = await send(old);
        Assert.True(accepted.IsSuccessStatusCode, $"本人がログインし直した後の{write}が {(int)accepted.StatusCode}：{await accepted.Content.ReadAsStringAsync(Ct)}");
    }
}

/// <summary>SU-3 の続き：記録の版の印刷の記録と、検査結果のファイルの取り込み（JSON でない本文）。準備の部品が別の系統なので、クラスを分けた。</summary>
[Trait("Status", "Pending")]
[Trait("Issue", "1287")]
[Trait("Req", "NFR-012-3")]
[Trait("Req", "NFR-007")]
public sealed class Issue1287PrintAndImportTests : Issue550RecordPrintBase
{
    [Theory]
    [InlineData("記録の版の印刷の記録")]
    [InlineData("検査結果のファイルの取り込み")]
    public async Task SU3_a_print_or_an_import_from_the_previous_users_tab_is_refused_and_leaves_no_row(string write)
    {
        var w = await WorldAsync();
        var print = write == "記録の版の印刷の記録";
        Func<Browser, Task<HttpResponseMessage>> send;
        if (print)
        {
            var version = await WrittenAsync(w.Doctor, w.P1, w.E1, "架空の訴え");
            send = tab => RecordPrintRawAsync(tab, version);
        }
        else
        {
            var (file, id) = (Batch(TwoItems(w.Q.C, "SU-0003", viaOrder: false)), Guid.NewGuid());
            send = tab => ImportRawAsync(tab, file, id);
        }

        var tenant = w.Q.S.Tenant;
        var now = print ? w.Doctor : w.Clerk;
        var first = print ? w.Q.S.PhysicianStaff.User : new TestUser(tenant, "test-user-01", "架空 事務一", Password, SecretFor("test-user-01"), false);
        var next = await CreateStaffAsync(tenant, "test-user-21", "試験 次郎", Role.Physician, Role.Clerk);
        var old = await SwitchInAnotherTabAsync(now, next.User, Clock);

        await RefusedWithoutTraceAsync(Root.Database, $"前のタブの{write}", () => send(old));

        await LogInAsync(old, first, Clock);
        using var accepted = await send(old);
        Assert.True(accepted.StatusCode == HttpStatusCode.Created, $"本人がログインし直した後の{write}が {(int)accepted.StatusCode}：{await accepted.Content.ReadAsStringAsync(Ct)}");
    }
}
