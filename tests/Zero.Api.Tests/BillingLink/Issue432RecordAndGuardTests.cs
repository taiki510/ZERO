using System.Net;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #432（BL-6）の受入試験：照合の結果が追記だけの表に残ること（受入条件5、REQ-504 の3）と、権限・入力・別の医療機関・同時の実行・台帳を書き換えないこと・ログ（HZ-107、REQ-701）。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue432RecordAndGuardTests : Issue432Base
{
    // ======================= 結果と職員・日時が追記だけの表に残る（REQ-504 の3） =======================

    [Fact]
    [Trait("Req", "REQ-504-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC5_a_run_adds_one_run_row_and_one_item_row_per_listed_line_with_the_staff_and_a_time()
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1);
        var receiptOnly = ReceiptSide(s.Tenant.Id, NewNumber(), r.R.Today, "ﾃｽﾄ", new DateOnly(1980, 1, 1));
        var runs = await RunsAsync(s.Tenant);
        var items = await ItemRowsAsync(s.Tenant);

        var run = await RunOkAsync(s.Clerk, r.R.Today);

        Assert.Equal(runs + 1, await RunsAsync(s.Tenant));
        Assert.Equal(items + ItemsOf(run).Count, await ItemRowsAsync(s.Tenant));
        var row = (string?)await ScalarAdminAsync("SELECT t::text FROM billing_link.reconciliation_run t WHERE t.tenant_id = @t ORDER BY t.ctid DESC LIMIT 1", ("t", s.Tenant.Id));
        Assert.Contains(s.ClerkStaffId.ToString(), row, StringComparison.OrdinalIgnoreCase); // 照合した職員
        Assert.Contains(D(r.R.Today), row, StringComparison.Ordinal);     // 照合した日
        var itemRows = (string?)await ScalarAdminAsync("SELECT string_agg(t::text, ' ') FROM billing_link.reconciliation_item t WHERE t.tenant_id = @t", ("t", s.Tenant.Id));
        Assert.Contains("receipt_only", itemRows, StringComparison.Ordinal);
        Assert.Contains("match", itemRows, StringComparison.Ordinal);
        Assert.Contains(receiptOnly, itemRows, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-504-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC5_a_second_run_adds_a_new_run_and_leaves_the_first_one_as_it_was_even_when_the_result_changed()
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1);
        var first = await RunOkAsync(s.Clerk, r.R.Today);
        Assert.Equal("match", KindOf(ItemOfEncounter(first, r.EncounterId)!));
        var runs = await RunsAsync(s.Tenant);
        var items = await ItemRowsAsync(s.Tenant);

        Means().CancelReceiptSide(s.Tenant.Id, await VisitRefOfAsync(r));
        var second = await RunOkAsync(s.Clerk, r.R.Today);

        Assert.NotEqual("match", KindOf(ItemOfEncounter(second, r.EncounterId)!));
        Assert.Equal(runs + 1, await RunsAsync(s.Tenant));
        Assert.Equal(items + ItemsOf(second).Count, await ItemRowsAsync(s.Tenant));
        // 取り出しても、最初の結果は一致のまま（追記だけ）
        var again = await s.Clerk.GetAsync($"{Recon}/{(string)first["runId"]!}");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var body = JsonNode.Parse(await again.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal("match", KindOf(ItemOfEncounter(body, r.EncounterId)!));
    }

    [Fact]
    [Trait("Req", "REQ-504-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC5_both_tables_are_append_only_for_the_app_with_row_level_security_forced()
    {
        _ = await SetUpReceptionAsync();
        foreach (var table in new[] { RunTable, ItemTable })
        {
            Assert.Equal(true, await ScalarAdminAsync($"SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = '{table}'::regclass"));
            foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
                Assert.Equal(false, await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', '{table}', '{privilege}')"));
            Assert.Equal(false, await ScalarAdminAsync($"SELECT has_any_column_privilege('zero_app', '{table}', 'UPDATE')"));
            foreach (var privilege in new[] { "SELECT", "INSERT" })
                Assert.Equal(true, await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', '{table}', '{privilege}')"));
            Assert.Contains(table, Zero.Modules.BillingLink.BillingLinkModule.AppendOnlyTables);
        }
    }

    [Fact]
    [Trait("Req", "REQ-504-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC5_a_result_is_not_readable_from_another_clinic_and_a_run_id_there_is_404()
    {
        var a = await SetUpReceptionAsync();
        var r = await SentAsync(a, 1);
        var run = await RunOkAsync(a.Clerk, r.R.Today);
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        var response = await other.Clerk.GetAsync($"{Recon}/{(string)run["runId"]!}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain(r.EncounterId, await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await a.Clerk.GetAsync($"{Recon}/{(string)run["runId"]!}")).StatusCode); // 対照
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_a_run_in_another_clinic_never_shows_this_clinics_visits()
    {
        var a = await SetUpReceptionAsync();
        var r = await SentAsync(a, 1);
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var otherOnly = ReceiptSide(other.Tenant.Id, NewNumber(), r.R.Today, "ﾃｽﾄ", new DateOnly(1980, 1, 1));
        var runsA = await RunsAsync(a.Tenant);

        var run = await RunOkAsync(other.Clerk, r.R.Today);

        Assert.Null(ItemOfEncounter(run, r.EncounterId));
        Assert.Equal(["receipt_only"], ItemsOf(run).Select(i => KindOf(i!)).ToArray());
        Assert.Equal(otherOnly, (string?)ItemsOf(run)[0]!["externalVisitRef"]);
        Assert.Equal(runsA, await RunsAsync(a.Tenant)); // 別の医療機関の照合は、こちらの表に書かない
    }

    // ======================= 権限・入力 =======================

    [Theory]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(Role.Physician)]
    [InlineData(Role.Nurse)]
    [InlineData(Role.Dietitian)]
    [InlineData(Role.Admin)]
    public async Task AC2_staff_without_billing_operate_get_403_on_run_and_read_with_a_denial_recorded_and_nothing_written_or_asked(Role role)
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1);
        var run = await RunOkAsync(s.Clerk, r.R.Today);
        var user = await LoginAsync(s.Tenant, "test-user-16", "架空 職員", role);
        var runs = await RunsAsync(s.Tenant);
        var items = await ItemRowsAsync(s.Tenant);
        var denials = await DenialsAsync(s.Tenant, "billing.operate");
        var calls = CallsOf("ListVisitsAsync");

        var post = await RunAsync(user, r.R.Today);
        var get = await user.GetAsync($"{Recon}/{(string)run["runId"]!}");

        Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, get.StatusCode);
        Assert.DoesNotContain(r.EncounterId, await get.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(runs, await RunsAsync(s.Tenant));
        Assert.Equal(items, await ItemRowsAsync(s.Tenant));
        Assert.Equal(denials + 2, await DenialsAsync(s.Tenant, "billing.operate"));
        Assert.Equal(calls, CallsOf("ListVisitsAsync"));
    }

    [Fact]
    [Trait("Req", "REQ-701")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_a_request_without_a_login_is_401_and_writes_nothing()
    {
        var s = await SetUpReceptionAsync();
        var runs = await RunsAsync(s.Tenant);

        var response = await NewBrowser().PostAsync(Recon, new JsonObject { ["serviceDate"] = D(await DbTodayAsync()) });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(runs, await RunsAsync(s.Tenant));
    }

    [Theory]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-13-40")]
    [InlineData("きのう")]
    [InlineData("0001-01-01")]
    public async Task AC2_a_missing_or_invalid_date_is_refused_and_writes_nothing_and_does_not_ask_the_receipt_system(string? date)
    {
        var s = await SetUpReceptionAsync();
        var runs = await RunsAsync(s.Tenant);
        var calls = CallsOf("ListVisitsAsync");

        var response = await s.Clerk.PostAsync(Recon, new JsonObject { ["serviceDate"] = date });

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(runs, await RunsAsync(s.Tenant));
        Assert.Equal(calls, CallsOf("ListVisitsAsync"));
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_an_unknown_run_id_is_404()
    {
        var s = await SetUpReceptionAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await s.Clerk.GetAsync($"{Recon}/{Guid.NewGuid()}")).StatusCode);
    }

    // ======================= 台帳を書き換えない・二重・ログ =======================

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_a_run_only_reads_the_receipt_system_and_writes_nothing_to_the_ledger_links_or_the_mock()
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1);
        var unsent = await UnsentUnknownAsync(s, 2);
        ReceiptSide(s.Tenant.Id, NewNumber(), r.R.Today, "ﾃｽﾄ", new DateOnly(1980, 1, 1));
        var ledger = await LedgerAsync432(s.Tenant);
        var received = Mock().ReceivedCount(s.Tenant.Id);
        var submits = CallsOf("SubmitVisitAsync");
        var cancels = CallsOf("CancelVisitAsync");

        await RunOkAsync(s.Clerk, r.R.Today);
        await RunOkAsync(s.Clerk, r.R.Today);

        Assert.Equal(ledger, await LedgerAsync432(s.Tenant)); // 食い違いを見つけても、送り直し・取消・結び付けはしない（職員が決める）
        Assert.Equal(received, Mock().ReceivedCount(s.Tenant.Id));
        Assert.Equal(submits, CallsOf("SubmitVisitAsync"));
        Assert.Equal(cancels, CallsOf("CancelVisitAsync"));
        Assert.Equal("unknown", Status(await GetBillingOkAsync(s.Clerk, unsent.EncounterId) is { } b ? StateOf(b) : null!));
    }

    [Fact]
    [Trait("Req", "REQ-504-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC5_two_runs_at_once_each_keep_a_whole_result_and_neither_loses_a_row()
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1);
        ReceiptSide(s.Tenant.Id, NewNumber(), r.R.Today, "ﾃｽﾄ", new DateOnly(1980, 1, 1));
        var runs = await RunsAsync(s.Tenant);
        var items = await ItemRowsAsync(s.Tenant);

        var both = await Task.WhenAll(RunOkAsync(s.Clerk, r.R.Today), RunOkAsync(s.Clerk, r.R.Today));

        Assert.All(both, run => Assert.Equal(2, ItemsOf(run).Count));
        Assert.NotEqual((string?)both[0]["runId"], (string?)both[1]["runId"]);
        Assert.Equal(runs + 2, await RunsAsync(s.Tenant));
        Assert.Equal(items + 4, await ItemRowsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC2_the_logs_carry_no_patient_number_name_or_receipt_visit_reference()
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1);
        var visit = ReceiptSide(s.Tenant.Id, NewNumber(), r.R.Today, "ﾆｯｷﾃｽﾄ", new DateOnly(1980, 1, 1));
        var linked = await VisitRefOfAsync(r);

        await RunOkAsync(s.Clerk, r.R.Today);
        FailVisitList(s.Tenant.Id, r.R.Today);
        await RunOkAsync(s.Clerk, r.R.Today);

        AssertNoWordInLogs(r.R.Number, r.R.ZeroNumber, visit, linked, "ﾆｯｷﾃｽﾄ");
    }
}
