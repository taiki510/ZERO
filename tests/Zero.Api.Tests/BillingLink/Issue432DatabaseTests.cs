namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #432（BL-6）の実装の PR で足した試験：照合の表の CHECK（docs/specs/billing-link-m3.md 13.2）。NULL になれる列を NULL にした行も当てる
/// （lessons の「DBの CHECK は OR の片方が NULL で素通りする」）。既存の行を一時表に写し、1か所だけ書き換えて入れ直す（id は新しくする）。
/// </summary>
public sealed class Issue432DatabaseTests : Issue432Base
{
    private const string Item = "billing_link.reconciliation_item";
    private const string Run = "billing_link.reconciliation_run";

    [Fact]
    [Trait("Req", "REQ-504-3")]
    [Trait("Hazard", "HZ-107")]
    public async Task AC5_the_item_and_run_checks_refuse_rows_that_mix_up_the_sides_signs_reasons_and_outcomes()
    {
        var s = await SetUpReceptionAsync();
        var r = await SentAsync(s, 1);
        var unsent = await UnsentUnknownAsync(s, 2);
        ReceiptSide(s.Tenant.Id, NewNumber(), r.R.Today, "ﾃｽﾄ", new DateOnly(1980, 1, 1));
        var run = await RunOkAsync(s.Clerk, r.R.Today);
        Assert.Equal(3, ItemsOf(run).Count);
        var runId = Guid.Parse((string)run["runId"]!);

        var states = await AsAdminAsync(s.Tenant.Id, async (c, tx) =>
        {
            var p = new (string, object?)[] { ("run", runId) };
            Task<string?> Copy(string kind, string set) =>
                InsertCopyAsync(c, tx, Item, $"run_id = @run AND kind = '{kind}'", $"id = gen_random_uuid(), seq = seq + 100, {set}", p);
            Task<string?> CopyRun(string set) => InsertCopyAsync(c, tx, Run, "id = @run", $"id = gen_random_uuid(), {set}", p);
            return new Dictionary<string, string?>
            {
                ["baseline"] = await Copy("match", "kind = 'match'"),
                ["match-without-encounter"] = await Copy("match", "encounter_id = NULL, patient_id = NULL, submission_id = NULL, visit_link_id = NULL"),
                ["receipt-only-with-encounter"] = await Copy("receipt_only", $"encounter_id = '{unsent.EncounterId}'"),
                ["match-without-ref"] = await Copy("match", "external_visit_ref = NULL"),
                ["zero-only-with-ref"] = await Copy("zero_only", "external_visit_ref = '20261209-00001'"),
                ["receipt-only-without-number"] = await Copy("receipt_only", "receipt_patient_number = NULL, receipt_department_code = NULL"),
                ["number-without-department"] = await Copy("match", "receipt_department_code = NULL"),
                ["zero-only-with-receipt-time"] = await Copy("zero_only", "receipt_visit_time = '09:00'"),
                ["match-with-split-sign"] = await Copy("match", "owner_split_sign = true"),
                ["match-with-reasons"] = await Copy("match", "reasons = ARRAY['physician']"),
                ["mismatch-without-reasons"] = await Copy("match", "kind = 'mismatch'"),
                ["mismatch-with-null-reason"] = await Copy("match", "kind = 'mismatch', reasons = ARRAY[NULL]::text[]"),
                ["mismatch-with-unknown-reason"] = await Copy("match", "kind = 'mismatch', reasons = ARRAY['looks_fine']"),
                ["reasons-null"] = await Copy("match", "reasons = NULL"),
                ["receipt-only-with-zero-state"] = await Copy("receipt_only", "zero_visit_state = 'accepted'"),
                ["unknown-zero-state"] = await Copy("match", "zero_visit_state = 'fine'"),
                ["related-on-match"] = await Copy("match", $"related_encounter_id = '{unsent.EncounterId}'"),
                ["unknown-kind"] = await Copy("match", "kind = 'ok'"),
                ["bad-ref"] = await Copy("match", "external_visit_ref = 'a b'"),
                ["run-baseline"] = await CopyRun("item_count = 0"),
                ["run-completed-with-cause"] = await CopyRun("unknown_cause = 'timeout'"),
                ["run-failed-without-cause"] = await CopyRun("outcome = 'could_not_reconcile', item_count = 0"),
                ["run-failed-with-items"] = await CopyRun("outcome = 'could_not_reconcile', unknown_cause = 'timeout', item_count = 3"),
                ["run-owner-null"] = await CopyRun("owner = NULL"),
                ["run-unknown-owner"] = await CopyRun("owner = 'both'"),
                ["run-negative-count"] = await CopyRun("item_count = -1"),
            };
        });

        Assert.Null(states["baseline"]);
        Assert.Null(states["run-baseline"]);
        string[] check = [CheckViolation];
        string[] checkOrNull = [CheckViolation, NotNullViolation];
        foreach (var name in states.Keys.Where(k => k is not ("baseline" or "run-baseline")))
        {
            var expected = name is "reasons-null" or "run-owner-null" ? checkOrNull : check;
            Assert.True(expected.Contains(states[name]), $"{name}：期待 {string.Join("/", expected)}、実際 {states[name] ?? "通った"}");
        }
    }
}
