using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #543（M3-14、リスクA）の受入試験 LN-09：DB の制約（billing-medical-data.md 12.4）と、アプリが書く新しい中途データの行の件数（12.4・12.6 の手順10）。
/// CHECK・NOT NULL・外部キー・一意は、管理用の接続で「1か所だけ違う行」を当てて SQLSTATE で確かめる（NULL を当てた行を含む。lessons）。
/// 件数の2列の必須は DB の CHECK にせず（NOT VALID の CHECK にも足さない）、書く口の型で守るので、手動の送信・新しい世代・同じ世代の送り直し・
/// 自動の送信（BL-8。臨床安全のレビューの R1・R2、#543 のコメント）で書いた行の件数が NULL でないことを確かめる。
/// 実装より先に qa が書いた（実装の PR で Status=Pending を外す）。危険事象：HZ-111（件数 NULL の行は「比べない」に倒れ、印が出なくなる）。
/// </summary>
public sealed class Issue543DatabaseTests : Issue543Base
{
    /// <summary>
    /// 処方1件・当日の検査1件・栄養指導の記録1件を送り（zero。来院の送信あり）、当日の検査をもう1件取消して「レセコンで直した」を記録した受付。
    /// (受付, 中途データの送信の ID, 来院の送信の ID)。
    /// </summary>
    private async Task<(Ready543 R, string Md, string Visit)> LedgerAsync()
    {
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c), Lab(SameDay, Fpg)]);
        await FinalizedNgAsync(r);
        var md = await SendMdIdAsync(r.X);
        await CancelLabOkAsync(r, r.LabOf(Fpg));
        await FixedAtReceiptOkAsync(r.X, md);
        return (r, md, r.R.VisitSubmissionId!);
    }

    /// <summary>
    /// <paramref name="sql"/> を流して SQLSTATE を返し（通れば null）、通っても通らなくても元に戻す。
    /// 共通の <see cref="Issue430Base.SqlStateOfAsync"/> は通った文を残すので、同じ行を順に書き換えて1か所だけ違う形を当てる試験では、前の場面が次の場面に残る。
    /// </summary>
    private static async Task<string?> SqlStateUndoneAsync(Npgsql.NpgsqlConnection connection, Npgsql.NpgsqlTransaction tx, string sql, params (string Name, object? Value)[] parameters)
    {
        await using (var savepoint = new Npgsql.NpgsqlCommand("SAVEPOINT qa543", connection, tx)) await savepoint.ExecuteNonQueryAsync(Ct);
        try
        {
            await using var command = new Npgsql.NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (Npgsql.PostgresException ex)
        {
            return ex.SqlState;
        }
        finally
        {
            await using (var rollback = new Npgsql.NpgsqlCommand("ROLLBACK TO SAVEPOINT qa543", connection, tx)) await rollback.ExecuteNonQueryAsync(Ct);
            await using (var release = new Npgsql.NpgsqlCommand("RELEASE SAVEPOINT qa543", connection, tx)) await release.ExecuteNonQueryAsync(Ct);
        }
    }

    private static string Describe(IEnumerable<(string Case, string? Expected, string? Actual)> results) =>
        string.Join("\n", results.Where(x => x.Expected != x.Actual).Select(x => $"{x.Case}：期待 {x.Expected ?? "通る"}、実際 {x.Actual ?? "通った"}"));

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN09_the_lab_item_table_rejects_rows_outside_its_checks_null_values_a_visit_submission_and_a_duplicate_version_row()
    {
        var (r, md, visit) = await LedgerAsync();
        var cases = new (string Case, string Set, string? Expected)[]
        {
            ("通る対照（行番号だけ違う）", "item_no = 100, order_item_no = 2", null),
            ("send_trigger の値", "item_no = 101, send_trigger = 'specimen_collected'", CheckViolation),
            ("send_trigger が NULL", "item_no = 102, send_trigger = NULL", NotNullViolation),
            ("test_code の書式", "item_no = 103, test_code = 'ZX0001'", CheckViolation),
            ("test_claim_code が8桁", "item_no = 104, test_claim_code = '12345678'", CheckViolation),
            ("test_claim_code に数字以外", "item_no = 105, test_claim_code = '12345678a'", CheckViolation),
            ("test_claim_code が NULL", "item_no = 106, test_claim_code = NULL", NotNullViolation),
            ("test_name が空", "item_no = 107, test_name = ''", CheckViolation),
            ("test_name が101文字", "item_no = 108, test_name = repeat('架', 101)", CheckViolation),
            ("destination の値", "item_no = 109, destination = 'home'", CheckViolation),
            ("destination が NULL", "item_no = 110, destination = NULL", NotNullViolation),
            ("lab_order_id が NULL", "item_no = 111, lab_order_id = NULL", NotNullViolation),
            ("lab_order_version_id が NULL", "item_no = 112, lab_order_version_id = NULL", NotNullViolation),
            ("order_item_no が51", "item_no = 113, order_item_no = 51", CheckViolation),
            ("order_item_no が0", "item_no = 114, order_item_no = 0", CheckViolation),
            ("item_no が0", "item_no = 0", CheckViolation),
            ("item_no が201", "item_no = 201", CheckViolation),
            ("submission_kind が来院", "item_no = 115, submission_kind = 'visit_registration'", CheckViolation),
            ("submission_kind が NULL", "item_no = 116, submission_kind = NULL", NotNullViolation),
            ("来院の送信を指す", "item_no = 117, order_item_no = 3, submission_id = @visit", ForeignKeyViolation),
            ("同じ送信の同じ版・同じ行番号", "item_no = 118", UniqueViolation),
        };

        var results = await AsAdminAsync(r.S.Tenant.Id, async (c, tx) =>
        {
            var output = new List<(string, string?, string?)>();
            foreach (var (name, set, expected) in cases)
                output.Add((name, expected, await InsertCopyAsync(c, tx, "billing_link.submission_lab_item", "submission_id = @s AND item_no = 1", set,
                    ("s", Guid.Parse(md)), ("visit", Guid.Parse(visit)))));
            return output;
        });

        Assert.True(Describe(results).Length == 0, Describe(results));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN09_the_nutrition_item_table_rejects_rows_outside_its_checks_null_values_a_visit_submission_and_a_second_row_of_the_same_record()
    {
        var (r, md, visit) = await LedgerAsync();
        var cases = new (string Case, string Set, string? Expected)[]
        {
            ("通る対照（別の記録・依頼なし）", "item_no = 10, record_id = gen_random_uuid(), record_version_id = gen_random_uuid(), nutrition_request_id = NULL", null),
            ("guidance_minutes が0", "item_no = 11, record_id = gen_random_uuid(), guidance_minutes = 0", CheckViolation),
            ("guidance_minutes が601", "item_no = 12, record_id = gen_random_uuid(), guidance_minutes = 601", CheckViolation),
            ("guidance_minutes が NULL", "item_no = 13, record_id = gen_random_uuid(), guidance_minutes = NULL", NotNullViolation),
            ("guidance_form の値", "item_no = 14, record_id = gen_random_uuid(), guidance_form = 'phone'", CheckViolation),
            ("guidance_form が NULL", "item_no = 15, record_id = gen_random_uuid(), guidance_form = NULL", NotNullViolation),
            ("record_version_number が0", "item_no = 16, record_id = gen_random_uuid(), record_version_number = 0", CheckViolation),
            ("record_version_number が NULL", "item_no = 17, record_id = gen_random_uuid(), record_version_number = NULL", NotNullViolation),
            ("guided_at が NULL", "item_no = 18, record_id = gen_random_uuid(), guided_at = NULL", NotNullViolation),
            ("recorded_by が NULL", "item_no = 19, record_id = gen_random_uuid(), recorded_by = NULL", NotNullViolation),
            ("record_id が NULL", "item_no = 20, record_id = NULL", NotNullViolation),
            ("record_version_id が NULL", "item_no = 2, record_id = gen_random_uuid(), record_version_id = NULL", NotNullViolation),
            ("item_no が0", "item_no = 0, record_id = gen_random_uuid()", CheckViolation),
            ("item_no が21", "item_no = 21, record_id = gen_random_uuid()", CheckViolation),
            ("submission_kind が来院", "item_no = 3, record_id = gen_random_uuid(), submission_kind = 'visit_registration'", CheckViolation),
            ("来院の送信を指す", "item_no = 4, record_id = gen_random_uuid(), submission_id = @visit", ForeignKeyViolation),
            ("同じ送信の同じ記録の2行目", "item_no = 5, record_version_id = gen_random_uuid()", UniqueViolation),
        };

        var results = await AsAdminAsync(r.S.Tenant.Id, async (c, tx) =>
        {
            var output = new List<(string, string?, string?)>();
            foreach (var (name, set, expected) in cases)
                output.Add((name, expected, await InsertCopyAsync(c, tx, "billing_link.submission_nutrition_item", "submission_id = @s AND item_no = 1", set,
                    ("s", Guid.Parse(md)), ("visit", Guid.Parse(visit)))));
            return output;
        });

        Assert.True(Describe(results).Length == 0, Describe(results));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN09_the_submission_counts_must_be_both_null_or_both_set_non_negative_only_on_medical_data_and_items_of_some_kind_are_required()
    {
        var (r, md, visit) = await LedgerAsync();
        var cases = new (string Case, string Id, string Set, string? Expected)[]
        {
            ("両方 NULL（この節より前の行の形。DB では通る）", md, "lab_item_count = NULL, nutrition_item_count = NULL", null),
            ("検査だけ NULL", md, "lab_item_count = NULL", CheckViolation),
            ("栄養指導だけ NULL", md, "nutrition_item_count = NULL", CheckViolation),
            ("検査の件数が負", md, "lab_item_count = -1", CheckViolation),
            ("栄養指導の件数が負", md, "nutrition_item_count = -1", CheckViolation),
            ("全部0", md, "drug_item_count = 0, disease_item_count = 0, lab_item_count = 0, nutrition_item_count = 0", CheckViolation),
            ("検査だけ", md, "drug_item_count = 0, disease_item_count = 0, lab_item_count = 1, nutrition_item_count = 0", null),
            ("栄養指導だけ", md, "drug_item_count = 0, disease_item_count = 0, lab_item_count = 0, nutrition_item_count = 1", null),
            ("処方・病名0で検査・栄養指導 NULL（COALESCE で素通りしない）", md, "drug_item_count = 0, disease_item_count = 0, lab_item_count = NULL, nutrition_item_count = NULL", CheckViolation),
            ("来院の送信に件数", visit, "lab_item_count = 0, nutrition_item_count = 0", CheckViolation),
        };

        var results = await AsAdminAsync(r.S.Tenant.Id, async (c, tx) =>
        {
            var output = new List<(string, string?, string?)>();
            foreach (var (name, id, set, expected) in cases)
                output.Add((name, expected, await SqlStateUndoneAsync(c, tx, $"UPDATE billing_link.submission SET {set} WHERE id = @s", ("s", Guid.Parse(id)))));
            return output;
        });

        Assert.True(Describe(results).Length == 0, Describe(results));

        // 新しい行の件数の必須を NOT VALID の CHECK に足さない（足すと #543 の前に送った医療機関の書き出しが止まる。12.4）
        var notValid = (string?)await ScalarAdminAsync("""
            SELECT string_agg(pg_get_constraintdef(oid), ' ') FROM pg_constraint WHERE conname = 'ck_submission_new_visit_registration_required'
            """);
        Assert.False(notValid is not null && (notValid.Contains("lab_item_count", StringComparison.Ordinal) || notValid.Contains("nutrition_item_count", StringComparison.Ordinal)),
            $"NOT VALID の CHECK に件数の必須が入っている：{notValid}");
    }

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN09_the_manual_resolution_copies_allow_no_null_element_and_only_belong_to_fixed_at_receipt()
    {
        var (r, _, _) = await LedgerAsync();
        var visitLink = (Guid)(await ScalarAdminAsync("SELECT id FROM billing_link.visit_link WHERE encounter_id = @e", ("e", Guid.Parse(r.EncounterId))))!;
        const string OtherKind = "id = gen_random_uuid(), idempotency_key = gen_random_uuid(), kind = 'receipt_visit_cancelled_at_receipt', submission_id = NULL, visit_link_id = @vl, "
            + "record_change_count = NULL, prescription_versions = NULL, disease_versions = NULL";
        var results = await AsAdminAsync(r.S.Tenant.Id, async (c, tx) =>
        {
            var output = new List<(string, string?, string?)>();
            async Task Update(string name, string set, string? expected) =>
                output.Add((name, expected, await SqlStateOfAsync(c, tx, $"UPDATE billing_link.manual_resolution SET {set} WHERE encounter_id = @e", ("e", Guid.Parse(r.EncounterId)))));
            async Task Copy(string name, string set, string? expected) =>
                output.Add((name, expected, await InsertCopyAsync(c, tx, "billing_link.manual_resolution", "encounter_id = @e AND kind = 'fixed_at_receipt'", set,
                    ("e", Guid.Parse(r.EncounterId)), ("vl", visitLink))));

            await Update("検査の写しに NULL の要素", "lab_order_versions = ARRAY[NULL]::uuid[]", CheckViolation);
            await Update("栄養指導の写しに NULL の要素", "nutrition_record_versions = ARRAY[gen_random_uuid(), NULL]", CheckViolation);
            await Update("写しが両方 NULL（この節より前の記録。DB では通る）", "lab_order_versions = NULL, nutrition_record_versions = NULL", null);
            await Copy("通る対照（取消の記録、写しなし）", OtherKind + ", lab_order_versions = NULL, nutrition_record_versions = NULL", null);
            await Copy("取消の記録に検査の写し", OtherKind + ", lab_order_versions = ARRAY[gen_random_uuid()], nutrition_record_versions = NULL", CheckViolation);
            await Copy("取消の記録に栄養指導の写し", OtherKind + ", lab_order_versions = NULL, nutrition_record_versions = ARRAY[gen_random_uuid()]", CheckViolation);
            return output;
        });

        Assert.True(Describe(results).Length == 0, Describe(results));
    }

    [Fact]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    public async Task LN09_the_app_role_can_only_select_and_insert_on_the_item_tables_and_they_are_isolated_by_tenant()
    {
        foreach (var table in new[] { "billing_link.submission_lab_item", "billing_link.submission_nutrition_item" })
        {
            Assert.True((bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', '{table}', 'SELECT') AND has_table_privilege('zero_app', '{table}', 'INSERT')"))!, $"{table}：zero_app が SELECT・INSERT できない");
            foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE", "TRIGGER" })
                Assert.False((bool)(await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', '{table}', '{privilege}')"))!, $"{table}：zero_app に {privilege} がある（追記だけ）");
            Assert.False((bool)(await ScalarAdminAsync($"SELECT has_any_column_privilege('zero_app', '{table}', 'UPDATE')"))!, $"{table}：zero_app が列の UPDATE を持つ");
            var rls = (await RowsAdminAsync("SELECT relrowsecurity, relforcerowsecurity FROM pg_class WHERE oid = @t::regclass", ("t", table))).Single();
            Assert.True((bool)rls["relrowsecurity"]! && (bool)rls["relforcerowsecurity"]!, $"{table}：行単位のセキュリティ（FORCE）がない（ADR-0015）");
        }

        Assert.Contains("billing_link.submission_lab_item", Zero.Modules.BillingLink.BillingLinkModule.AppendOnlyTables);
        Assert.Contains("billing_link.submission_nutrition_item", Zero.Modules.BillingLink.BillingLinkModule.AppendOnlyTables);
    }

    // ======================= アプリが書く行の件数（R1・R2） =======================

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    [InlineData("manual_prescription_only")]
    [InlineData("manual_lab_only")]
    [InlineData("manual_nutrition_only")]
    [InlineData("new_generation")]
    [InlineData("same_generation_resend")]
    [InlineData("auto_send_on_physician_finalize")]
    public async Task LN09_every_medical_data_row_the_app_writes_has_both_new_counts_set_and_matching_its_item_rows(string how)
    {
        // 件数 NULL は「この節より前の行」と読まれ、検査・栄養指導の部分を比べなくなる（12.7 の2）。書く口は件数を null にできない型で受け、どの書く道も同じ口を通る
        Setup s;
        string encounterId;
        switch (how)
        {
            case "manual_prescription_only":
                {
                    var r = await Ready543Async();
                    s = r.S;
                    encounterId = r.EncounterId;
                    await SendMdIdAsync(r.X);
                    break;
                }

            case "manual_lab_only":
                {
                    var r = await Ready543Async(prescriptions: _ => [], labs: [Lab(SameDay, Hba1c)]);
                    s = r.S;
                    encounterId = r.EncounterId;
                    await SendMdIdAsync(r.X);
                    break;
                }

            case "manual_nutrition_only":
                {
                    var r = await Ready543Async(ReceiptSystemOwner, prescriptions: _ => []);
                    s = r.S;
                    encounterId = r.EncounterId;
                    await FinalizedNgAsync(r);
                    await SendMdIdAsync(r.X);
                    break;
                }

            case "new_generation":
                {
                    var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)]);
                    s = r.S;
                    encounterId = r.EncounterId;
                    var ng = await FinalizedNgAsync(r);
                    var md = await SendMdIdAsync(r.X);
                    await CorrectNgAsync(r, ng);
                    Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.X, md)).StatusCode);
                    Assert.Equal(HttpStatusCode.OK, (await ReplaceMdAsync(r.X, md)).StatusCode);
                    Assert.Equal(2, (await MdGenerationsAsync(encounterId)).Count);
                    break;
                }

            case "same_generation_resend":
                {
                    var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)]);
                    s = r.S;
                    encounterId = r.EncounterId;
                    await FinalizedNgAsync(r);
                    Respond("SubmitMedicalDataAsync", "NotDelivered");
                    var md = SubmissionIdOf(await SendMdOkAsync(r.R));
                    var resent = await StateAsync(await ResendAsync(r.S.Clerk, md, r.PatientId, r.EncounterId), HttpStatusCode.OK);
                    Assert.Equal("accepted", Status(resent)); // 送り直しは同じ行を使う（行を足さない）
                    Assert.Single(await MdGenerationsAsync(encounterId));
                    break;
                }

            default:
                {
                    // BL-8：医師の確定と同時に送る設定。背景の処理が送る（billing-automation.md 8.3）
                    s = await SetUpReceptionAsync();
                    await SetOwnerAsync(s, ReceiptSystemOwner);
                    await UseOnFinalizeAsync(s);
                    var r = await Ready543Async(ReceiptSystemOwner, setup: s, link: false, labs: [Lab(SameDay, Hba1c)]);
                    encounterId = r.EncounterId;
                    await LinkLaterAsync(r.X, 1);
                    await RoundAsync(s);
                    Assert.Equal("submitted", (await JobOutcomeAsync(encounterId))?.Outcome);
                    Assert.Single(await MdGenerationsAsync(encounterId));
                    break;
                }
        }

        var rows = await RowsAdminAsync("""
            SELECT s.id, s.lab_item_count, s.nutrition_item_count,
                   (SELECT count(*) FROM billing_link.submission_lab_item i WHERE i.tenant_id = s.tenant_id AND i.submission_id = s.id) AS labs,
                   (SELECT count(*) FROM billing_link.submission_nutrition_item i WHERE i.tenant_id = s.tenant_id AND i.submission_id = s.id) AS nutrition
            FROM billing_link.submission s WHERE s.encounter_id = @e AND s.kind = 'medical_data'
            """, ("e", Guid.Parse(encounterId)));
        Assert.NotEmpty(rows);
        foreach (var row in rows)
        {
            Assert.True(row["lab_item_count"] is not null && row["nutrition_item_count"] is not null, $"{how}：新しい中途データの行の件数が NULL（12.4。HZ-111）");
            Assert.Equal(Convert.ToInt64(row["labs"], System.Globalization.CultureInfo.InvariantCulture), Convert.ToInt64(row["lab_item_count"], System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(Convert.ToInt64(row["nutrition"], System.Globalization.CultureInfo.InvariantCulture), Convert.ToInt64(row["nutrition_item_count"], System.Globalization.CultureInfo.InvariantCulture));
        }

        _ = s;
    }
}
