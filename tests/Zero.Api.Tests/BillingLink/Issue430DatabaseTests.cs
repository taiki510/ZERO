using Npgsql;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #430（BL-4）の受入試験：DB の守り（設計メモ billing-medical-data.md 4.1〜4.3。MD-04・MD-05・MD-06、表の性格と権限）。HZ-106・HZ-107・HZ-111。
/// 実際の流れで作った行（受理した中途データの送信・明細・試行・結果）を管理用の接続で一時表に写し、1か所だけ変えて入れ直す（<see cref="Issue430Base.InsertCopyAsync"/>）。
/// どの試験も、変えない写し（基準）が通ることを先に確かめる（拒まれたのが変えた1か所のためだと言えるように）。トランザクションは必ず取り消す。
/// CHECK は、NULL になれる列を NULL にした行も当てる（lessons の「DBの CHECK は OR の片方が NULL で素通りする」）。
/// DatabasePrivilegeRules（関門のファイル）に4つの表を載せることは、既存の DatabasePrivilegeRulesGateTests が実装の PR で確かめる。
/// </summary>
public sealed class Issue430DatabaseTests : Issue430Base
{
    /// <summary>zero の医療機関で、1回量の行（item_no 1、uniform）と時点ごとの量の行（item_no 2、per_timing）の中途データを受理まで進める。</summary>
    private async Task<(Ready R, string Md, string Visit)> AcceptedAsync()
    {
        var r = await ReadyAsync(prescriptions: m => [[OnceLine(m, 1), TimedLine(m, 2)]]);
        var md = SubmissionIdOf(await SendMdOkAsync(r));
        var items = await DrugItemRowsAsync(r.EncounterId);
        Assert.Equal(["uniform", "per_timing"], items.OrderBy(i => i.ItemNo).Select(i => i.DoseMode).ToArray());
        return (r, md, r.VisitSubmissionId!);
    }

    private static void AssertRejected(Dictionary<string, string?> states, Dictionary<string, string[]> expected)
    {
        foreach (var (name, codes) in expected)
            Assert.True(codes.Contains(states[name]), $"{name}：期待 {string.Join("/", codes)}、実際 {states[name] ?? "通った"}");
    }

    // ---------- 表の性格と権限（4.3） ----------

    [Theory]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-111")]
    [InlineData("submission_drug_item")]
    [InlineData("submission_drug_item_timing")]
    [InlineData("awaiting_billing_mark")]
    public async Task MD04_the_detail_tables_have_forced_row_security_and_the_app_role_may_only_select_and_insert(string table)
    {
        _ = await SetUpReceptionAsync();
        Assert.Equal("true/true", (string?)await ScalarAdminAsync($"SELECT relrowsecurity::text || '/' || relforcerowsecurity::text FROM pg_class WHERE oid = to_regclass('billing_link.{table}')"));
        foreach (var (privilege, expected) in new[] { ("SELECT", true), ("INSERT", true), ("UPDATE", false), ("DELETE", false), ("TRUNCATE", false) })
        {
            Assert.True(expected == (bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', 'billing_link.{table}', @p)", ("p", privilege)))!, $"{table} の {privilege}");
        }

        Assert.False((bool)(await ScalarAdminAsync($"SELECT has_any_column_privilege('zero_app', 'billing_link.{table}', 'UPDATE')"))!);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-111")]
    public async Task MD04_the_app_role_of_another_clinic_sees_no_detail_rows()
    {
        var (a, _, _) = await AcceptedAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        await using var connection = new NpgsqlConnection(Root.Database.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", b.Tenant.Id.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        await using var command = new NpgsqlCommand("SELECT (SELECT count(*) FROM billing_link.submission_drug_item) + (SELECT count(*) FROM billing_link.submission_drug_item_timing)", connection, tx);
        Assert.Equal(0L, (long)(await command.ExecuteScalarAsync(Ct))!);
        Assert.True(await DrugItemsAsync(a.S.Tenant) == 2);
        await tx.RollbackAsync(Ct);
    }

    // ---------- 明細の CHECK と外部キー（MD-04） ----------

    [Fact]
    [Trait("Req", "REQ-501-8")]
    [Trait("Hazard", "HZ-111")]
    public async Task MD04_a_drug_item_with_ingredient_basis_a_missing_or_wrong_dose_a_wrong_per_or_a_visit_submission_is_rejected()
    {
        var (r, md, visit) = await AcceptedAsync();
        var states = await AsAdminAsync(r.S.Tenant.Id, async (c, tx) =>
        {
            const string Uni = "submission_id = @s AND item_no = 1";
            const string Timed = "submission_id = @s AND item_no = 2";
            const string Fresh = "item_no = 199, line_no = 99";
            var p = new (string, object?)[] { ("s", Guid.Parse(md)), ("v", Guid.Parse(visit)) };
            var result = new Dictionary<string, string?>
            {
                ["baseline-uniform"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh, p),
                ["baseline-timed"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Timed, "item_no = 198, line_no = 98", p),
                ["ingredient"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", dose_substance = 'ingredient'", p),
                ["substance-null"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", dose_substance = NULL", p),
                ["uniform-amount-null"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", dose_amount = NULL", p),
                ["uniform-amount-zero"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", dose_amount = 0", p),
                ["days-with-once"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", dose_per = 'once'", p),
                ["times-with-daily"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", duration_kind = 'times'", p),
                ["per-null"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", dose_per = NULL", p),
                ["mode-null"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", dose_mode = NULL", p),
                ["timed-with-amount"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Timed, "item_no = 198, line_no = 98, dose_amount = 1", p),
                ["timed-daily"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Timed, "item_no = 198, line_no = 98, dose_per = 'daily'", p),
                ["timed-times"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Timed, "item_no = 198, line_no = 98, duration_kind = 'times'", p),
                ["claim-8-digits"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", drug_claim_code = '99000001'", p),
                ["claim-null"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", drug_claim_code = NULL", p),
                ["conversion-unknown"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", conversions = ARRAY['made_up']", p),
                ["conversions-null"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", conversions = NULL", p),
                ["item-no-0"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, "item_no = 0, line_no = 99", p),
                ["route-unknown"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", route = 'nasal'", p),
                ["same-version-line"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, "item_no = 199", p),
                ["kind-visit"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", submission_kind = 'visit_registration'", p),
                ["points-at-visit-submission"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item", Uni, Fresh + ", submission_id = @v", p),
                ["timing-baseline"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item_timing", "submission_id = @s AND item_no = 2 AND timing = 'morning'", "timing = 'bedtime'", p),
                ["timing-amount-zero"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item_timing", "submission_id = @s AND item_no = 2 AND timing = 'morning'", "timing = 'bedtime', amount = 0", p),
                ["timing-unknown"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item_timing", "submission_id = @s AND item_no = 2 AND timing = 'morning'", "timing = 'midnight'", p),
                ["timing-on-uniform-item"] = await InsertCopyAsync(c, tx, "billing_link.submission_drug_item_timing", "submission_id = @s AND item_no = 2 AND timing = 'morning'", "item_no = 1", p),
            };
            return result;
        });

        Assert.Null(states["baseline-uniform"]);
        Assert.Null(states["baseline-timed"]);
        Assert.Null(states["timing-baseline"]);
        string[] check = [CheckViolation], notNullOrCheck = [NotNullViolation, CheckViolation], fk = [ForeignKeyViolation], checkOrFk = [CheckViolation, ForeignKeyViolation];
        AssertRejected(states, new Dictionary<string, string[]>
        {
            ["ingredient"] = check,
            ["substance-null"] = notNullOrCheck,
            ["uniform-amount-null"] = check,
            ["uniform-amount-zero"] = check,
            ["days-with-once"] = check,
            ["times-with-daily"] = check,
            ["per-null"] = notNullOrCheck,
            ["mode-null"] = notNullOrCheck,
            ["timed-with-amount"] = check,
            ["timed-daily"] = check,
            ["timed-times"] = check,
            ["claim-8-digits"] = check,
            ["claim-null"] = notNullOrCheck,
            ["conversion-unknown"] = check,
            ["conversions-null"] = notNullOrCheck,
            ["item-no-0"] = check,
            ["route-unknown"] = check,
            ["same-version-line"] = [UniqueViolation],
            ["kind-visit"] = checkOrFk,
            ["points-at-visit-submission"] = fk,
            ["timing-amount-zero"] = check,
            ["timing-unknown"] = check,
            ["timing-on-uniform-item"] = fk,
        });
    }

    // ---------- 送信の行（MD-05） ----------

    [Fact]
    [Trait("Req", "REQ-501-5")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-107")]
    public async Task MD05_a_medical_data_submission_whose_patient_number_date_department_or_patient_differs_from_its_visit_link_is_rejected()
    {
        var (a, md, _) = await AcceptedAsync();
        var b = await ReadyAsync(setup: a.S, masters: a.M, person: 2); // 結び付けがあり、中途データをまだ送っていない受付
        // b の結び付けに合わせた写し（基準）。1か所だけ変える行は、同じ列を2回代入しないよう（42601）、基準の代入のうちその列の分を差し替える。
        const string Link = "(SELECT {0} FROM billing_link.visit_link WHERE encounter_id = @e)";
        var toB = new Dictionary<string, string>
        {
            ["id"] = "gen_random_uuid()",
            ["idempotency_key"] = "gen_random_uuid()",
            ["encounter_id"] = "@e",
            ["visit_link_id"] = string.Format(System.Globalization.CultureInfo.InvariantCulture, Link, "id"),
            ["patient_id"] = string.Format(System.Globalization.CultureInfo.InvariantCulture, Link, "patient_id"),
            ["patient_link_id"] = string.Format(System.Globalization.CultureInfo.InvariantCulture, Link, "patient_link_id"),
            ["external_patient_number"] = string.Format(System.Globalization.CultureInfo.InvariantCulture, Link, "external_patient_number"),
            ["service_date"] = string.Format(System.Globalization.CultureInfo.InvariantCulture, Link, "service_date"),
            ["department_code"] = string.Format(System.Globalization.CultureInfo.InvariantCulture, Link, "receipt_department_code"),
        };
        string ToB(params (string Column, string Value)[] changes)
        {
            var set = new Dictionary<string, string>(toB);
            foreach (var (column, value) in changes) set[column] = value;
            return string.Join(", ", set.Select(x => $"{x.Key} = {x.Value}"));
        }

        var states = await AsAdminAsync(a.S.Tenant.Id, async (c, tx) =>
        {
            var p = new (string, object?)[] { ("s", Guid.Parse(md)), ("e", Guid.Parse(b.EncounterId)), ("pa", Guid.Parse(a.PatientId)) };
            const string Where = "id = @s";
            // 基準は最後に入れる（先に入れると残り、患者だけ変えた行が、外部キーより先に ux_submission_medical_data_key の一意（23505）で拒まれるため）
            return new Dictionary<string, string?>
            {
                ["other-number"] = await InsertCopyAsync(c, tx, "billing_link.submission", Where, ToB(("external_patient_number", "'RQA430X'")), p),
                ["other-date"] = await InsertCopyAsync(c, tx, "billing_link.submission", Where,
                    ToB(("service_date", string.Format(System.Globalization.CultureInfo.InvariantCulture, Link, "service_date") + " - 1")), p),
                ["other-department"] = await InsertCopyAsync(c, tx, "billing_link.submission", Where, ToB(("department_code", "'03'")), p),
                ["other-patient"] = await InsertCopyAsync(c, tx, "billing_link.submission", Where, ToB(("patient_id", "@pa")), p),
                ["visit-link-null"] = await InsertCopyAsync(c, tx, "billing_link.submission", Where, ToB(("visit_link_id", "NULL")), p),
                ["drug-count-null"] = await InsertCopyAsync(c, tx, "billing_link.submission", Where, ToB(("drug_item_count", "NULL")), p),
                ["no-items"] = await InsertCopyAsync(c, tx, "billing_link.submission", Where, ToB(("drug_item_count", "0"), ("disease_item_count", "0")), p),
                ["negative-count"] = await InsertCopyAsync(c, tx, "billing_link.submission", Where, ToB(("drug_item_count", "-1"), ("disease_item_count", "2")), p),
                ["owner-null"] = await InsertCopyAsync(c, tx, "billing_link.submission", Where, ToB(("owner", "NULL")), p),
                ["kind-unknown"] = await InsertCopyAsync(c, tx, "billing_link.submission", Where, ToB(("kind", "'medical_data_deletion'")), p),
                ["baseline"] = await InsertCopyAsync(c, tx, "billing_link.submission", Where, ToB(), p),
            };
        });

        Assert.Null(states["baseline"]);
        string[] fk = [ForeignKeyViolation], check = [CheckViolation];
        AssertRejected(states, new Dictionary<string, string[]>
        {
            ["other-number"] = fk,
            ["other-date"] = fk,
            ["other-department"] = fk,
            ["other-patient"] = fk,
            ["visit-link-null"] = check,
            ["drug-count-null"] = check,
            ["no-items"] = check,
            ["negative-count"] = check,
            ["owner-null"] = check,
            ["kind-unknown"] = check,
        });
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    public async Task MD12_there_is_a_unique_index_on_the_receipt_key_of_first_generation_medical_data()
    {
        _ = await SetUpReceptionAsync();
        var definition = (string?)await ScalarAdminAsync("SELECT indexdef FROM pg_indexes WHERE schemaname = 'billing_link' AND indexname = 'ux_submission_medical_data_key'");
        Assert.NotNull(definition);
        Assert.Contains("UNIQUE", definition, StringComparison.Ordinal);
        foreach (var column in new[] { "tenant_id", "external_patient_number", "service_date", "department_code", "medical_data", "generation" })
            Assert.Contains(column, definition, StringComparison.Ordinal);
    }

    // ---------- 識別子と種類の取り違え（MD-06） ----------

    [Fact]
    [Trait("Req", "REQ-502-2")]
    [Trait("Req", "REQ-503-7")]
    [Trait("Hazard", "HZ-107")]
    public async Task MD06_results_reject_a_visit_reference_on_medical_data_a_data_reference_on_a_visit_and_warnings_or_partials_without_their_fields()
    {
        var (r, md, visit) = await AcceptedAsync();
        var states = await AsAdminAsync(r.S.Tenant.Id, async (c, tx) =>
        {
            // 新しい試行（50番から）を写して足し、その試行の結果として、受理した結果の写しを1か所だけ変えて入れる
            var number = 50;
            async Task<string?> ResultAsync(string submission, string set)
            {
                var attempt = Guid.NewGuid();
                var p = new (string, object?)[] { ("s", Guid.Parse(submission)), ("a", attempt), ("n", number++) };
                Assert.Null(await InsertCopyAsync(c, tx, "billing_link.submission_attempt", "submission_id = @s AND attempt_number = 1",
                    "id = @a, attempt_key = gen_random_uuid(), attempt_number = @n", p));
                return await InsertCopyAsync(c, tx, "billing_link.submission_attempt_result",
                    "attempt_id = (SELECT id FROM billing_link.submission_attempt WHERE submission_id = @s AND attempt_number = 1)", "attempt_id = @a" + set, p);
            }

            return new Dictionary<string, string?>
            {
                ["md-baseline"] = await ResultAsync(md, ""),
                ["visit-baseline"] = await ResultAsync(visit, ""),
                ["md-with-visit-ref"] = await ResultAsync(md, ", external_visit_ref = 'QA430V'"),
                ["md-accepted-without-ref"] = await ResultAsync(md, ", external_data_ref = NULL"),
                ["md-bad-ref"] = await ResultAsync(md, ", external_data_ref = 'bad ref!'"),
                ["md-warning-without-code"] = await ResultAsync(md, ", outcome = 'accepted_with_warning', error_code = NULL"),
                ["md-warning-with-code"] = await ResultAsync(md, ", outcome = 'accepted_with_warning', error_code = 'K9'"),
                ["md-partial-without-part"] = await ResultAsync(md, ", outcome = 'partial', partial_registered = NULL"),
                ["md-partial-two-parts"] = await ResultAsync(md, ", outcome = 'partial', partial_registered = ARRAY['drugs','diseases']"),
                ["md-partial-unknown-part"] = await ResultAsync(md, ", outcome = 'partial', partial_registered = ARRAY['orders']"),
                ["md-partial-ok"] = await ResultAsync(md, ", outcome = 'partial', partial_registered = ARRAY['drugs']"),
                ["md-accepted-with-part"] = await ResultAsync(md, ", partial_registered = ARRAY['drugs']"),
                ["md-kind-visit"] = await ResultAsync(md, ", submission_kind = 'visit_registration'"),
                ["visit-with-data-ref"] = await ResultAsync(visit, ", external_data_ref = 'QA430D'"),
                ["visit-partial"] = await ResultAsync(visit, ", outcome = 'partial', partial_registered = ARRAY['drugs']"),
                ["visit-warning-ok"] = await ResultAsync(visit, ", outcome = 'accepted_with_warning', error_code = 'K2'"),
                ["unknown-cause-unrecognized-warning"] = await ResultAsync(md, ", outcome = 'unknown', external_data_ref = NULL, unknown_cause = 'unrecognized_warning'"),
                ["unknown-cause-made-up"] = await ResultAsync(md, ", outcome = 'unknown', external_data_ref = NULL, unknown_cause = 'made_up'"),
            };
        });

        foreach (var ok in new[] { "md-baseline", "visit-baseline", "md-warning-with-code", "md-partial-ok", "visit-warning-ok", "unknown-cause-unrecognized-warning" })
            Assert.True(states[ok] is null, $"{ok} が拒まれた：{states[ok]}");
        string[] check = [CheckViolation];
        AssertRejected(states, new Dictionary<string, string[]>
        {
            ["md-with-visit-ref"] = check,
            ["md-accepted-without-ref"] = check,
            ["md-bad-ref"] = check,
            ["md-warning-without-code"] = check,
            ["md-partial-without-part"] = check,
            ["md-partial-two-parts"] = check,
            ["md-partial-unknown-part"] = check,
            ["md-accepted-with-part"] = check,
            ["md-kind-visit"] = [ForeignKeyViolation, CheckViolation],
            ["visit-with-data-ref"] = check,
            ["visit-partial"] = check,
            ["unknown-cause-made-up"] = check,
        });
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-106")]
    public async Task MD06_an_attempt_cannot_claim_another_kind_than_its_submission_and_a_mark_cannot_point_at_another_visit_link()
    {
        var (r, md, visit) = await AcceptedAsync();
        var other = await ReadyAsync(setup: r.S, masters: r.M, person: 2);
        var states = await AsAdminAsync(r.S.Tenant.Id, async (c, tx) =>
        {
            var p = new (string, object?)[] { ("s", Guid.Parse(md)), ("v", Guid.Parse(visit)), ("e", Guid.Parse(other.EncounterId)) };
            return new Dictionary<string, string?>
            {
                ["attempt-baseline"] = await InsertCopyAsync(c, tx, "billing_link.submission_attempt", "submission_id = @s AND attempt_number = 1",
                    "id = gen_random_uuid(), attempt_key = gen_random_uuid(), attempt_number = 98", p),
                ["attempt-kind-visit"] = await InsertCopyAsync(c, tx, "billing_link.submission_attempt", "submission_id = @s AND attempt_number = 1",
                    "id = gen_random_uuid(), attempt_key = gen_random_uuid(), attempt_number = 97, submission_kind = 'visit_registration'", p),
                ["visit-attempt-kind-md"] = await InsertCopyAsync(c, tx, "billing_link.submission_attempt", "submission_id = @v AND attempt_number = 1",
                    "id = gen_random_uuid(), attempt_key = gen_random_uuid(), attempt_number = 97, submission_kind = 'medical_data'", p),
                ["mark-baseline"] = await SqlStateOfAsync(c, tx, """
                    INSERT INTO billing_link.awaiting_billing_mark (id, tenant_id, submission_id, submission_kind, visit_link_id, outcome, error_code, tried_at, tried_by)
                    SELECT gen_random_uuid(), s.tenant_id, s.id, 'medical_data', s.visit_link_id, 'marked', NULL, now(), s.requested_by FROM billing_link.submission s WHERE s.id = @s
                    """, p),
                ["mark-other-link"] = await SqlStateOfAsync(c, tx, """
                    INSERT INTO billing_link.awaiting_billing_mark (id, tenant_id, submission_id, submission_kind, visit_link_id, outcome, error_code, tried_at, tried_by)
                    SELECT gen_random_uuid(), s.tenant_id, s.id, 'medical_data', (SELECT id FROM billing_link.visit_link WHERE encounter_id = @e), 'marked', NULL, now(), s.requested_by
                    FROM billing_link.submission s WHERE s.id = @s
                    """, p),
                ["mark-on-visit-submission"] = await SqlStateOfAsync(c, tx, """
                    INSERT INTO billing_link.awaiting_billing_mark (id, tenant_id, submission_id, submission_kind, visit_link_id, outcome, error_code, tried_at, tried_by)
                    SELECT gen_random_uuid(), s.tenant_id, s.id, 'medical_data', (SELECT id FROM billing_link.visit_link WHERE encounter_id = s.encounter_id), 'marked', NULL, now(), s.requested_by
                    FROM billing_link.submission s WHERE s.id = @v
                    """, p),
                ["mark-bad-outcome"] = await SqlStateOfAsync(c, tx, """
                    INSERT INTO billing_link.awaiting_billing_mark (id, tenant_id, submission_id, submission_kind, visit_link_id, outcome, error_code, tried_at, tried_by)
                    SELECT gen_random_uuid(), s.tenant_id, s.id, 'medical_data', s.visit_link_id, 'done', NULL, now(), s.requested_by FROM billing_link.submission s WHERE s.id = @s
                    """, p),
            };
        });

        Assert.Null(states["attempt-baseline"]);
        Assert.Null(states["mark-baseline"]);
        AssertRejected(states, new Dictionary<string, string[]>
        {
            ["attempt-kind-visit"] = [ForeignKeyViolation, CheckViolation],
            ["visit-attempt-kind-md"] = [ForeignKeyViolation, CheckViolation],
            ["mark-other-link"] = [ForeignKeyViolation],
            ["mark-on-visit-submission"] = [ForeignKeyViolation, CheckViolation],
            ["mark-bad-outcome"] = [CheckViolation],
        });
    }
}