using System.Net;

using Npgsql;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #542（M3-13）の受入試験：DB の制約（設計メモ 14.3・14.5・14.11 の M3B-35。4節の冒頭の決まり）。
/// NULL になれる列を NULL にした行も当てる（lessons の「DBの CHECK は OR の片方が NULL で素通りする」）。
/// 既存の行を一時表に写し、1か所だけ書き換えて入れ直す。CHECK は一意・外部キーより先に当たるので、制約の違反の見分けは SQLSTATE で行う。
/// 実装前の受入テスト。Status=Pending。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue542DatabaseTests : Issue542Base
{
    /// <summary>identity 列（seq）を写した値で入れ直す（GENERATED ALWAYS の列に値を入れるため OVERRIDING SYSTEM VALUE）。</summary>
    private static Task<string?> CopyOverridingAsync(NpgsqlConnection c, NpgsqlTransaction tx, string table, string where, string set, params (string Name, object? Value)[] parameters) =>
        SqlStateOfAsync(c, tx, $"""
            DROP TABLE IF EXISTS pg_temp.qa542_copy;
            CREATE TEMP TABLE qa542_copy ON COMMIT DROP AS SELECT * FROM {table} WHERE {where};
            UPDATE pg_temp.qa542_copy SET {set};
            INSERT INTO {table} OVERRIDING SYSTEM VALUE SELECT * FROM pg_temp.qa542_copy;
            """, parameters);

    [Fact]
    [Trait("Req", "REQ-510-3")]
    [Trait("Hazard", "HZ-130")]
    public async Task AC5_the_inquiry_checks_refuse_every_mix_of_outcome_cause_and_count_including_nulls()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);
        var found = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        Respond(FindMethod, "Unknown", "Timeout", null);
        var unavailable = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        Listed(NewNumber(), c.Kana, c.Birth, true, []);
        var mismatch = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        Listed(c.Number, c.Kana, c.Birth, true, [InvoiceOf(c, NewInvoice(), NewInvoice()), InvoiceOf(c, NewInvoice(), NewInvoice())]);
        var ambiguous = await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);
        Assert.Equal(["found", "unavailable", "patient_mismatch", "ambiguous"], new[] { found, unavailable, mismatch, ambiguous }.Select(SettleState));

        var states = await AsAdminAsync(s.Tenant.Id, async (conn, tx) =>
        {
            async Task<string?> Copy(JsonNodeId row, string set) =>
                await CopyOverridingAsync(conn, tx, InquiryTable, "id = @i", $"id = gen_random_uuid(), {set}", ("i", Guid.Parse(row.Id)));
            return new Dictionary<string, string?>
            {
                ["baseline-found"] = await Copy(new(InquiryIdOf(found)), "seq = seq + 100"),
                ["found-with-cause"] = await Copy(new(InquiryIdOf(found)), "seq = seq + 101, cause = 'timeout'"),
                ["found-with-count"] = await Copy(new(InquiryIdOf(found)), "seq = seq + 102, candidate_count = 2"),
                ["unknown-outcome"] = await Copy(new(InquiryIdOf(found)), "seq = seq + 103, outcome = 'ok'"),
                ["outcome-null"] = await Copy(new(InquiryIdOf(found)), "seq = seq + 104, outcome = NULL"),
                ["mismatch-cause-null"] = await Copy(new(InquiryIdOf(mismatch)), "seq = seq + 105, cause = NULL"),
                ["mismatch-wrong-cause"] = await Copy(new(InquiryIdOf(mismatch)), "seq = seq + 106, cause = 'timeout'"),
                ["mismatch-with-count"] = await Copy(new(InquiryIdOf(mismatch)), "seq = seq + 107, candidate_count = 2"),
                ["unavailable-cause-null"] = await Copy(new(InquiryIdOf(unavailable)), "seq = seq + 108, cause = NULL"),
                ["unavailable-wrong-cause"] = await Copy(new(InquiryIdOf(unavailable)), "seq = seq + 109, cause = 'identity_differs'"),
                ["unavailable-with-count"] = await Copy(new(InquiryIdOf(unavailable)), "seq = seq + 110, candidate_count = 2"),
                ["ambiguous-cause-null"] = await Copy(new(InquiryIdOf(ambiguous)), "seq = seq + 111, cause = NULL"),
                ["ambiguous-groups-count-null"] = await Copy(new(InquiryIdOf(ambiguous)), "seq = seq + 112, candidate_count = NULL"),
                ["ambiguous-groups-count-1"] = await Copy(new(InquiryIdOf(ambiguous)), "seq = seq + 113, candidate_count = 1"),
                ["ambiguous-unknown-cause"] = await Copy(new(InquiryIdOf(ambiguous)), "seq = seq + 114, cause = 'whatever'"),
                ["ambiguous-zero-encounters-count-1"] = await Copy(new(InquiryIdOf(ambiguous)), "seq = seq + 115, cause = 'multiple_zero_encounters', candidate_count = 1"),
                ["ambiguous-visits-count-1"] = await Copy(new(InquiryIdOf(ambiguous)), "seq = seq + 116, cause = 'receipt_visits_not_one', candidate_count = 1"),
                ["ambiguous-visits-count-null"] = await Copy(new(InquiryIdOf(ambiguous)), "seq = seq + 117, cause = 'receipt_visits_not_one', candidate_count = NULL"),
                ["ambiguous-elsewhere-with-count"] = await Copy(new(InquiryIdOf(ambiguous)), "seq = seq + 118, cause = 'invoice_settled_elsewhere', candidate_count = 2"),
                ["ok-ambiguous-visits-count-0"] = await Copy(new(InquiryIdOf(ambiguous)), "seq = seq + 119, cause = 'receipt_visits_not_one', candidate_count = 0"),
                ["ok-ambiguous-visits-count-3"] = await Copy(new(InquiryIdOf(ambiguous)), "seq = seq + 120, cause = 'receipt_visits_not_one', candidate_count = 3"),
                ["ok-ambiguous-elsewhere"] = await Copy(new(InquiryIdOf(ambiguous)), "seq = seq + 121, cause = 'invoice_settled_elsewhere', candidate_count = NULL"),
                ["number-null"] = await Copy(new(InquiryIdOf(found)), "seq = seq + 122, external_patient_number = NULL"),
                ["department-null"] = await Copy(new(InquiryIdOf(found)), "seq = seq + 123, receipt_department_code = NULL"),
                ["inquired-by-null"] = await Copy(new(InquiryIdOf(found)), "seq = seq + 124, inquired_by = NULL"),
            };
        });

        foreach (var (name, state) in states)
        {
            if (name.StartsWith("baseline", StringComparison.Ordinal) || name.StartsWith("ok-", StringComparison.Ordinal))
                Assert.True(state is null, $"{name}：通るはずが {state} で断られた");
            else if (name is "outcome-null" or "number-null" or "department-null" or "inquired-by-null")
                Assert.True(state is "23502" or "23514", $"{name}：期待 23502/23514、実際 {state ?? "通った"}");
            else
                Assert.True(state == CheckViolation, $"{name}：期待 {CheckViolation}、実際 {state ?? "通った"}");
        }
    }

    [Fact]
    [Trait("Req", "REQ-510-2")]
    [Trait("Hazard", "HZ-130")]
    public async Task AC5_the_invoice_amounts_refuse_negatives_except_unpaid_and_keep_null_apart_from_zero()
    {
        var s = await SetUpReceptionAsync();
        var c = await CaseAsync(s, 1);
        await SettledAtReceiptAsync(c);
        await InquireOkAsync542(s.Clerk, c.EncounterId, c.PatientId);

        var states = await AsAdminAsync(s.Tenant.Id, async (conn, tx) =>
        {
            Task<string?> Copy(string n, string set) =>
                InsertCopyAsync(conn, tx, InvoiceTable, "tenant_id = @t AND invoice_number NOT LIKE 'IQA%'", $"seq = seq + {100 + n.Length}, {(set.StartsWith("invoice_number", StringComparison.Ordinal) ? "" : $"invoice_number = 'IQA{n}', ")}{set}", ("t", s.Tenant.Id));
            return new Dictionary<string, string?>
            {
                ["ok-baseline"] = await Copy("a", "billed_amount = billed_amount"),
                ["ok-nulls"] = await Copy("bb", "billed_amount = NULL, paid_amount = NULL, unpaid_amount = NULL"),
                ["ok-negative-unpaid"] = await Copy("ccc", "unpaid_amount = -500"),
                ["negative-billed"] = await Copy("dddd", "billed_amount = -1"),
                ["negative-paid"] = await Copy("eeeee", "paid_amount = -1"),
                ["bad-invoice-number"] = await Copy("ffffff", "invoice_number = 'a b'"),
                ["invoice-number-null"] = await Copy("ggggggg", "invoice_number = NULL"),
            };
        });

        foreach (var (name, state) in states)
        {
            if (name.StartsWith("ok-", StringComparison.Ordinal)) Assert.True(state is null, $"{name}：通るはずが {state} で断られた");
            else Assert.True(state is CheckViolation or NotNullViolation, $"{name}：期待 23514/23502、実際 {state ?? "通った"}");
        }
    }

    [Fact]
    [Trait("Req", "REQ-510-4")]
    [Trait("Hazard", "HZ-129")]
    public async Task AC5_the_confirmation_tables_refuse_a_second_settlement_a_reused_invoice_a_reused_key_and_a_foreign_inquiry()
    {
        var s = await SetUpReceptionAsync();
        var c1 = await CaseAsync(s, 1);
        var c2 = await CaseAsync(s, 2);
        var c3 = await CaseAsync(s, 3);
        var invoice1 = await SettledAtReceiptAsync(c1);
        await SettledAtReceiptAsync(c2);
        await SettledAtReceiptAsync(c3);
        var key1 = Guid.NewGuid();
        await SettleOkAsync(c1, key1);
        await SettleOkAsync(c2);
        var inquiry3 = await InquireOkAsync542(s.Clerk, c3.EncounterId, c3.PatientId);
        var inquiry1 = (string)(await ScalarAdminAsync($"SELECT inquiry_id::text FROM {ConfirmationTable} WHERE encounter_id = @e", ("e", Guid.Parse(c1.EncounterId))))!;
        var confirm2 = (string)(await ScalarAdminAsync($"SELECT id::text FROM {ConfirmationTable} WHERE encounter_id = @e", ("e", Guid.Parse(c2.EncounterId))))!;
        Assert.NotNull(inquiry1);

        var states = await AsAdminAsync(s.Tenant.Id, async (conn, tx) =>
        {
            Task<string?> ConfCopy(string set) =>
                InsertCopyAsync(conn, tx, ConfirmationTable, "encounter_id = @e1", $"id = gen_random_uuid(), {set}", ("e1", Guid.Parse(c1.EncounterId)));
            var c3Set = $"encounter_id = '{c3.EncounterId}', patient_id = '{c3.PatientId}', inquiry_id = '{InquiryIdOf(inquiry3)}'";
            return new Dictionary<string, string?>
            {
                ["second-settlement-of-one-encounter"] = await ConfCopy("idempotency_key = gen_random_uuid()"),
                ["automatic-with-key"] = await ConfCopy($"{c3Set}, mode = 'automatic'"),
                ["manual-without-key"] = await ConfCopy($"{c3Set}, idempotency_key = NULL"),
                ["unknown-mode"] = await ConfCopy($"{c3Set}, mode = 'x'"),
                ["mode-null"] = await ConfCopy($"{c3Set}, mode = NULL"),
                ["confirmed-by-null"] = await ConfCopy($"{c3Set}, idempotency_key = gen_random_uuid(), confirmed_by = NULL"),
                ["reused-idempotency-key"] = await ConfCopy(c3Set), // 鍵は c1 のまま（別の受付で）
                ["inquiry-of-another-encounter"] = await ConfCopy($"encounter_id = '{c3.EncounterId}', patient_id = '{c3.PatientId}', idempotency_key = gen_random_uuid()"), // 照会は c1 のまま
                ["inquiry-of-another-patient"] = await ConfCopy($"encounter_id = '{c3.EncounterId}', patient_id = '{c1.PatientId}', inquiry_id = '{InquiryIdOf(inquiry3)}', idempotency_key = gen_random_uuid()"), // c3 の受付・c3 の照会に、別の患者 c1
                ["ok-own-inquiry-new-key"] = await ConfCopy($"{c3Set}, idempotency_key = gen_random_uuid()"),
                ["invoice-used-twice"] = await InsertCopyAsync(conn, tx, ConfirmedInvoiceTable, "confirmation_id = (SELECT id FROM billing_link.settlement_confirmation WHERE encounter_id = @e1)",
                    $"confirmation_id = '{confirm2}'", ("e1", Guid.Parse(c1.EncounterId))),
                ["confirmed-invoice-bad-number"] = await InsertCopyAsync(conn, tx, ConfirmedInvoiceTable, "confirmation_id = @c",
                    "invoice_number = 'a b'", ("c", Guid.Parse(confirm2))),
                ["confirmed-invoice-number-null"] = await InsertCopyAsync(conn, tx, ConfirmedInvoiceTable, "confirmation_id = @c",
                    "invoice_number = NULL", ("c", Guid.Parse(confirm2))),
                ["transition-to-settled-without-source"] = await InsertCopyAsync(conn, tx, "reception.encounter_status_change",
                    "encounter_id = @e1 AND to_status = 'settled'", "source_id = NULL", ("e1", Guid.Parse(c1.EncounterId))),
                ["transition-with-unknown-cause"] = await InsertCopyAsync(conn, tx, "reception.encounter_status_change",
                    "encounter_id = @e1 AND to_status = 'settled'", "cause = 'whatever'", ("e1", Guid.Parse(c1.EncounterId))),
            };
        });

        Assert.Equal(UniqueViolation, states["second-settlement-of-one-encounter"]);
        Assert.Equal(UniqueViolation, states["reused-idempotency-key"]);
        Assert.Equal(UniqueViolation, states["invoice-used-twice"]);
        Assert.Equal(ForeignKeyViolation, states["inquiry-of-another-encounter"]);
        Assert.Equal(ForeignKeyViolation, states["inquiry-of-another-patient"]);
        Assert.Null(states["ok-own-inquiry-new-key"]);
        foreach (var name in new[] { "automatic-with-key", "manual-without-key", "unknown-mode", "confirmed-invoice-bad-number", "transition-with-unknown-cause" })
            Assert.True(states[name] == CheckViolation, $"{name}：期待 {CheckViolation}、実際 {states[name] ?? "通った"}");
        foreach (var name in new[] { "mode-null", "confirmed-by-null", "confirmed-invoice-number-null" })
            Assert.True(states[name] is CheckViolation or NotNullViolation, $"{name}：期待 23514/23502、実際 {states[name] ?? "通った"}");
        Assert.True(states["transition-to-settled-without-source"] is CheckViolation or NotNullViolation, $"to_status = settled で source_id が NULL の遷移が通った：{states["transition-to-settled-without-source"] ?? "通った"}");
        Assert.NotEmpty(invoice1);
    }

    [Fact]
    [Trait("Req", "REQ-510-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task AC5_an_inquiry_row_pointing_at_another_patients_visit_link_is_refused_by_the_foreign_key()
    {
        var s = await SetUpReceptionAsync();
        var c1 = await CaseAsync(s, 1);
        var c2 = await CaseAsync(s, 2);
        await SettledAtReceiptAsync(c1);
        var inquiry = await InquireOkAsync542(s.Clerk, c1.EncounterId, c1.PatientId);
        var link2 = (string)(await ScalarAdminAsync("SELECT id::text FROM billing_link.visit_link WHERE encounter_id = @e", ("e", Guid.Parse(c2.EncounterId))))!;

        var state = await AsAdminAsync(s.Tenant.Id, (conn, tx) => CopyOverridingAsync(conn, tx, InquiryTable, "id = @i",
            $"id = gen_random_uuid(), seq = seq + 100, visit_link_id = '{link2}'", ("i", Guid.Parse(InquiryIdOf(inquiry)))));

        Assert.Equal(ForeignKeyViolation, state);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task AC5_the_settlement_tables_are_append_only_for_the_application_role_and_rows_are_tenant_scoped()
    {
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var ca = await CaseAsync(a, 1);
        await SettledAtReceiptAsync(ca);
        await SettleOkAsync(ca);

        foreach (var table in new[] { InquiryTable, InvoiceTable, ConfirmationTable, ConfirmedInvoiceTable })
        {
            var rows = Convert.ToInt64(await ScalarAdminAsync($"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", a.Tenant.Id)), System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(rows > 0, $"{table} に行がない");
            Assert.Equal(0, await AdminCountAsync($"SELECT count(*) FROM {table} WHERE tenant_id = @t", ("t", b.Tenant.Id)));
            // アプリの役割（zero_app）は SELECT・INSERT だけ（追記だけ）
            var privileges = (string?)await ScalarAdminAsync("""
                SELECT string_agg(privilege_type, ',' ORDER BY privilege_type) FROM information_schema.role_table_grants
                WHERE grantee = 'zero_app' AND table_schema || '.' || table_name = @n
                """, ("n", table));
            Assert.Equal("INSERT,SELECT", privileges);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await ViewSettlementAsync(b.Clerk, ca.EncounterId)).StatusCode);
    }

    private readonly record struct JsonNodeId(string Id);
}
