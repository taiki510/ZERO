using Npgsql;
using NpgsqlTypes;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Orders;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.BillingLink;

/// <summary>中途データの送信の行（billing-medical-data.md 4.1）。<paramref name="Visit"/> は結び付けたレセコンの受付（visit_link の識別子）。</summary>
internal sealed record MedicalSubmission(
    BillingSubmissionId Id, EncounterId Encounter, PatientId Patient, Guid IdempotencyKey, ExternalPatientNumber Number, DateOnly ServiceDate,
    ReceiptDepartmentCode Department, ReceiptPhysicianCode Physician, Guid VisitLinkId, ExternalVisitRef Visit, string Owner)
{
    /// <summary>世代（1 から。新しい世代の送り直しで増える。billing-link-m3.md 12.4）。</summary>
    public int Generation { get; init; } = 1;
}

/// <summary>送る明細の行（元の処方の版と行、院内・院外を添える）。</summary>
internal sealed record MedicalDrugRow(MedicalDataDrugItem Item, PrescriptionId Prescription, PrescriptionVersionId Version, int LineNo, string Dispensing, IReadOnlyList<string> Conversions)
{
    /// <summary>送る量の単位の表示名と、用法の名前（下見に見せるためだけ。送る値・内容の印・台帳には入れない。#543）。</summary>
    public string? UnitLabel { get; init; }

    public string? UsageName { get; init; }
}

/// <summary>送る病名の行（元の病名と、その受付で確定した版を添える。BL-4b。billing-link-m3.md 12.3 の病名の写しに使う）。</summary>
internal sealed record MedicalDiseaseRow(MedicalDataDiseaseItem Item, DiseaseId Disease, DiseaseVersionId Version);

/// <summary>中途データの送信の試行（照会の窓を決めるため。6.4）。</summary>
internal sealed record MedicalSendAttempt(DateTimeOffset StartedAt, string? Outcome, string? UnknownCause);

/// <summary>
/// 中途データの台帳の読み書き（billing-medical-data.md 4.1〜4.3）。どれも作業の単位のトランザクションの中で動き、行単位のセキュリティに加えて医療機関の条件を明示する。
/// 試行・結果の行は <see cref="SubmissionLedger"/> の同じ口で足す（種類は送信の行・試行の行から SQL で写す）。
/// </summary>
internal sealed class MedicalDataLedger(IUnitOfWork unitOfWork, ITenantContext tenant)
{
    private const string Columns = """
        s.id, s.encounter_id, s.patient_id, s.idempotency_key, s.external_patient_number, s.service_date, s.department_code, s.physician_code,
        s.visit_link_id, v.external_visit_ref, s.owner, s.generation
        """;

    private const string From = """
        FROM billing_link.submission s JOIN billing_link.visit_link v ON v.tenant_id = s.tenant_id AND v.id = s.visit_link_id
        """;

    private async Task<NpgsqlCommand> CommandAsync(string sql, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        // CA2100 抑制の理由：sql の呼び出し元は、このクラスの定数・固定の文字列だけ（CommandAsync( を grep で確認）。値はパラメータで渡す。
#pragma warning disable CA2100
        var command = new NpgsqlCommand(sql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("t", tenant.Required.Value);
        return command;
    }

    /// <summary>受付の中途データの最大の世代の送信（billing-link-m3.md 12.4）。</summary>
    public Task<MedicalSubmission?> FindLatestByEncounterAsync(EncounterId encounter, CancellationToken ct) =>
        ReadAsync($"SELECT {Columns} {From} WHERE s.tenant_id = @t AND s.encounter_id = @x AND s.kind = 'medical_data' ORDER BY s.generation DESC LIMIT 1", encounter.Value, ct);

    /// <summary>受付の中途データの送信のうち、冪等キーが <paramref name="key"/> のもの（どの世代でも）。</summary>
    public async Task<MedicalSubmission?> FindByKeyAsync(EncounterId encounter, Guid key, CancellationToken ct)
    {
        await using var command = await CommandAsync(
            "SELECT id FROM billing_link.submission WHERE tenant_id = @t AND encounter_id = @e AND kind = 'medical_data' AND idempotency_key = @k", ct);
        command.Parameters.AddWithValue("e", encounter.Value);
        command.Parameters.AddWithValue("k", key);
        return await command.ExecuteScalarAsync(ct) is Guid id ? await FindAsync(BillingSubmissionId.From(id), ct) : null;
    }

    public Task<MedicalSubmission?> FindAsync(BillingSubmissionId id, CancellationToken ct) =>
        ReadAsync($"SELECT {Columns} {From} WHERE s.tenant_id = @t AND s.id = @x AND s.kind = 'medical_data'", id.Value, ct);

    private async Task<MedicalSubmission?> ReadAsync(string sql, Guid key, CancellationToken ct)
    {
        await using var command = await CommandAsync(sql, ct);
        command.Parameters.AddWithValue("x", key);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        // 値は DB の CHECK が形を守っている。読めなければ不具合として止める（値を文言に入れない）。
        if (!ExternalPatientNumber.TryParse(reader.GetString(4), out var number) || !ReceiptDepartmentCode.TryParse(reader.GetString(6), out var department)
            || !ReceiptPhysicianCode.TryParse(reader.IsDBNull(7) ? null : reader.GetString(7), out var physician)
            || !ExternalVisitRef.TryParse(reader.GetString(9), out var visit))
        {
            throw new InvalidOperationException("中途データの送信の行の値の形が誤っています。");
        }

        return new MedicalSubmission(
            BillingSubmissionId.From(reader.GetGuid(0)), EncounterId.From(reader.GetGuid(1)), PatientId.From(reader.GetGuid(2)), reader.GetGuid(3), number,
            reader.GetFieldValue<DateOnly>(5), department, physician, reader.GetGuid(8), visit, reader.GetString(10)) { Generation = reader.GetInt32(11) };
    }

    /// <summary>同じ冪等キーの送信が、別の受付か同じ受付の別の種類の送信にあるか。</summary>
    public async Task<bool> KeyUsedElsewhereAsync(Guid idempotencyKey, EncounterId encounter, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT EXISTS (SELECT 1 FROM billing_link.submission
                           WHERE tenant_id = @t AND idempotency_key = @k AND (encounter_id <> @e OR kind <> 'medical_data'))
            """, ct);
        command.Parameters.AddWithValue("k", idempotencyKey);
        command.Parameters.AddWithValue("e", encounter.Value);
        return (bool)(await command.ExecuteScalarAsync(ct))!;
    }

    /// <summary>同じ鍵（患者番号・診療日・診療科）の中途データの送信が別の受付にあるか（6.1 の手順7）。</summary>
    public async Task<(EncounterId Encounter, PatientId Patient)?> SameKeyElsewhereAsync(
        ExternalPatientNumber number, DateOnly serviceDate, ReceiptDepartmentCode department, EncounterId encounter, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT encounter_id, patient_id FROM billing_link.submission
            WHERE tenant_id = @t AND external_patient_number = @n AND service_date = @d AND department_code = @c
              AND kind = 'medical_data' AND generation = 1 AND encounter_id <> @e
            LIMIT 1
            """, ct);
        command.Parameters.AddWithValue("n", number.Value);
        command.Parameters.AddWithValue("d", serviceDate);
        command.Parameters.AddWithValue("c", department.Value);
        command.Parameters.AddWithValue("e", encounter.Value);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (EncounterId.From(reader.GetGuid(0)), PatientId.From(reader.GetGuid(1))) : null;
    }

    /// <summary>
    /// この医療機関の中途データの送信が受理された・一致した・一部だけ登録された相手の識別子（相違で見つかった別のものは含めない）。
    /// <paramref name="except"/> の送信の結果は除く（照会の 6.4 の手順2「ほかの送信」）。
    /// </summary>
    public async Task<IReadOnlySet<string>> ZeroDataRefsAsync(BillingSubmissionId? except, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT r.external_data_ref FROM billing_link.submission_attempt_result r
            JOIN billing_link.submission_attempt a ON a.tenant_id = r.tenant_id AND a.id = r.attempt_id
            WHERE r.tenant_id = @t AND r.submission_kind = 'medical_data' AND r.external_data_ref IS NOT NULL
              AND r.outcome IN ('accepted','accepted_with_warning','found','partial')
              AND (@x::uuid IS NULL OR a.submission_id <> @x::uuid)
              -- 削除済み（削除の送信の結果が deleted）の世代の識別子は除かない＝相手に残っていれば数える（二重に送らない。billing-link-m3.md 12.4。HZ-107）
              AND NOT EXISTS (
                SELECT 1 FROM billing_link.submission d
                JOIN billing_link.submission_attempt da ON da.tenant_id = d.tenant_id AND da.submission_id = d.id
                JOIN billing_link.submission_attempt_result dr ON dr.tenant_id = da.tenant_id AND dr.attempt_id = da.id
                WHERE d.tenant_id = @t AND d.kind = 'medical_data_deletion' AND d.target_submission_id = a.submission_id AND dr.outcome = 'deleted')
            """, ct);
        command.Parameters.Add(new NpgsqlParameter("x", NpgsqlDbType.Uuid) { Value = except is { } e ? e.Value : DBNull.Value });
        var refs = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            refs.Add(reader.GetString(0));
        }

        return refs;
    }

    /// <summary>送信の、送った試行（mode = send）の開始の時刻と結果（6.4 の窓）。</summary>
    public async Task<IReadOnlyList<MedicalSendAttempt>> SendAttemptsAsync(BillingSubmissionId submission, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT a.started_at, r.outcome, r.unknown_cause FROM billing_link.submission_attempt a
            LEFT JOIN billing_link.submission_attempt_result r ON r.tenant_id = a.tenant_id AND r.attempt_id = a.id
            WHERE a.tenant_id = @t AND a.submission_id = @s AND a.mode = 'send'
            """, ct);
        command.Parameters.AddWithValue("s", submission.Value);
        var rows = new List<MedicalSendAttempt>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            rows.Add(new MedicalSendAttempt(reader.GetFieldValue<DateTimeOffset>(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }

        return rows;
    }

    /// <summary>
    /// 中途データの送信の行・薬・病名・検査・栄養指導の明細・時点ごとの量を足す（6.1 の手順10・12.6 の手順10。送信の行と同じトランザクション）。足した行の医療機関を返す。
    /// 中途データの行を足す道（手動の送信・自動の送信・新しい世代）はどれもこの1つの口を通り、検査・栄養指導の件数は明細の一覧の数（null にできない int）で入れる
    /// （件数 NULL は「この節より前の行」と読まれ、検査・栄養指導の部分を比べなくなる。12.4、HZ-111）。
    /// </summary>
    public async Task<TenantId> InsertAsync(
        BillingSubmissionId id, EncounterId encounter, PatientId patient, Guid idempotencyKey, BillingActor requestedBy, VisitLink link,
        StaffId attendingPhysician, ReceiptPhysicianCode physician, Guid physicianLinkId, Guid departmentLinkId, DepartmentId departmentId, string visitKind,
        int finalizedRecordCount, IReadOnlyList<MedicalDrugRow> drugs, IReadOnlyList<MedicalDiseaseRow> diseases, IReadOnlyList<MedicalDataLabItem> labs,
        IReadOnlyList<MedicalDataNutritionItem> nutrition, int generation, BillingSubmissionId? previousGeneration, int recordChangeCount, CancellationToken ct)
    {
        TenantId rowTenant;
        await using (var command = await CommandAsync("""
            INSERT INTO billing_link.submission
              (id, tenant_id, encounter_id, patient_id, kind, generation, idempotency_key, requested_by, requested_by_kind, patient_link_id,
               external_patient_number, service_date, department_code, attending_physician, physician_code, visit_kind, finalized_record_count,
               visit_time, physician_link_id, department_link_id, department_id, owner, visit_link_id, drug_item_count, disease_item_count, previous_generation_id, record_change_count,
               lab_item_count, nutrition_item_count)
            VALUES (@id, @t, @e, @p, 'medical_data', @gen, @k, @by, @byKind,
                    (SELECT patient_link_id FROM billing_link.visit_link WHERE tenant_id = @t AND id = @vl), @n, @d, @c, @phys, @pcode, @vk, @count,
                    NULL, @phlink, @dlink, @dept, @owner, @vl, @drugs, @diseases, @prev, @changes, @labs, @nutrition)
            RETURNING tenant_id
            """, ct))
        {
            int labCount = labs.Count, nutritionCount = nutrition.Count; // null にできない（12.4）
            command.Parameters.AddWithValue("labs", labCount);
            command.Parameters.AddWithValue("nutrition", nutritionCount);
            command.Parameters.AddWithValue("id", id.Value);
            command.Parameters.AddWithValue("e", encounter.Value);
            command.Parameters.AddWithValue("p", patient.Value);
            command.Parameters.AddWithValue("k", idempotencyKey);
            command.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = requestedBy.DbStaff });
            command.Parameters.AddWithValue("byKind", requestedBy.Kind);
            command.Parameters.AddWithValue("n", link.Number.Value);
            command.Parameters.AddWithValue("d", link.ServiceDate);
            command.Parameters.AddWithValue("c", link.ReceiptDepartmentCode);
            command.Parameters.AddWithValue("phys", attendingPhysician.Value);
            command.Parameters.AddWithValue("pcode", physician.Value);
            command.Parameters.AddWithValue("vk", visitKind);
            command.Parameters.AddWithValue("count", finalizedRecordCount);
            command.Parameters.AddWithValue("phlink", physicianLinkId);
            command.Parameters.AddWithValue("dlink", departmentLinkId);
            command.Parameters.AddWithValue("dept", departmentId.Value);
            command.Parameters.AddWithValue("owner", link.Owner);
            command.Parameters.AddWithValue("vl", link.Id);
            command.Parameters.AddWithValue("drugs", drugs.Count);
            command.Parameters.AddWithValue("diseases", diseases.Count); // 件数と明細の行の数が合う（4.1。下で同じ数の行を足す）
            command.Parameters.AddWithValue("gen", generation);
            command.Parameters.Add(new NpgsqlParameter("prev", NpgsqlDbType.Uuid) { Value = previousGeneration is { } prev ? prev.Value : DBNull.Value });
            command.Parameters.AddWithValue("changes", recordChangeCount); // 送った時点の記録の数の写し（受付のロックの後に読んだ値。12.3）
            rowTenant = TenantId.From((Guid)(await command.ExecuteScalarAsync(ct))!);
        }

        foreach (var row in drugs)
        {
            var item = row.Item;
            var (mode, amount, unit, per) = item.Dose switch
            {
                UniformDose u => ("uniform", (decimal?)u.Quantity.Amount.Value, u.Quantity.Unit.Value, DoseCodes.Of(u.Quantity.Per)),
                TimedDoses t => ("per_timing", (decimal?)null, t.Unit.Value, "once"),
                _ => throw new InvalidOperationException("明細の量の形が想定と違います。"),
            };
            await using (var command = await CommandAsync("""
                INSERT INTO billing_link.submission_drug_item
                  (tenant_id, submission_id, submission_kind, item_no, prescription_id, prescription_version_id, line_no, drug_code, drug_claim_code, drug_name,
                   dispensing, route, dose_mode, dose_amount, dose_unit, dose_substance, dose_per, usage_code, times_per_day, duration_kind, duration_value, conversions)
                VALUES (@t, @s, 'medical_data', @no, @rx, @ver, @line, @code, @claim, @name, @disp, @route, @mode, @amount, @unit, 'product', @per, @usage, @times,
                        @dk, @dv, @conv)
                """, ct))
            {
                command.Parameters.AddWithValue("s", id.Value);
                command.Parameters.AddWithValue("no", (short)item.ItemNo);
                command.Parameters.AddWithValue("rx", row.Prescription.Value);
                command.Parameters.AddWithValue("ver", row.Version.Value);
                command.Parameters.AddWithValue("line", (short)row.LineNo);
                command.Parameters.AddWithValue("code", item.Drug.Value);
                command.Parameters.AddWithValue("claim", item.ClaimCode.Value);
                command.Parameters.AddWithValue("name", item.DrugName);
                command.Parameters.AddWithValue("disp", row.Dispensing);
                command.Parameters.AddWithValue("route", item.Route);
                command.Parameters.AddWithValue("mode", mode);
                command.Parameters.Add(new NpgsqlParameter("amount", NpgsqlDbType.Numeric) { Value = amount is { } a ? a : DBNull.Value });
                command.Parameters.AddWithValue("unit", unit);
                command.Parameters.AddWithValue("per", per);
                command.Parameters.AddWithValue("usage", item.Usage.Value);
                command.Parameters.Add(new NpgsqlParameter("times", NpgsqlDbType.Smallint) { Value = item.TimesPerDay is { } x ? (short)x : DBNull.Value });
                command.Parameters.AddWithValue("dk", item.DurationKind);
                command.Parameters.AddWithValue("dv", item.DurationValue);
                command.Parameters.Add(new NpgsqlParameter("conv", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = row.Conversions.ToArray() });
                await command.ExecuteNonQueryAsync(ct);
            }

            if (item.Dose is TimedDoses timed)
            {
                foreach (var dose in timed.Doses)
                {
                    await using var command = await CommandAsync("""
                        INSERT INTO billing_link.submission_drug_item_timing (tenant_id, submission_id, item_no, item_dose_mode, timing, amount)
                        VALUES (@t, @s, @no, 'per_timing', @timing, @amount)
                        """, ct);
                    command.Parameters.AddWithValue("s", id.Value);
                    command.Parameters.AddWithValue("no", (short)item.ItemNo);
                    command.Parameters.AddWithValue("timing", DoseCodes.Of(dose.Timing));
                    command.Parameters.AddWithValue("amount", dose.Amount.Value);
                    await command.ExecuteNonQueryAsync(ct);
                }
            }
        }

        foreach (var row in diseases)
        {
            var item = row.Item;
            await using var command = await CommandAsync("""
                INSERT INTO billing_link.submission_disease_item
                  (tenant_id, submission_id, submission_kind, item_no, disease_id, disease_version_id, disease_claim_code, disease_name, modifier_codes,
                   started_on, suspected, is_primary, outcome, outcome_on)
                VALUES (@t, @s, 'medical_data', @no, @d, @v, @claim, @name, @mods, @started, @suspected, @primary, @outcome, @on)
                """, ct);
            command.Parameters.AddWithValue("s", id.Value);
            command.Parameters.AddWithValue("no", (short)item.ItemNo);
            command.Parameters.AddWithValue("d", row.Disease.Value);
            command.Parameters.AddWithValue("v", row.Version.Value);
            command.Parameters.AddWithValue("claim", item.ClaimCode.Value);
            command.Parameters.Add(new NpgsqlParameter<string?>("name", item.UncodedName) { NpgsqlDbType = NpgsqlDbType.Text });
            command.Parameters.Add(new NpgsqlParameter("mods", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = item.Modifiers.Select(m => m.Value).ToArray() });
            command.Parameters.AddWithValue("started", item.StartedOn);
            command.Parameters.AddWithValue("suspected", item.Suspected);
            command.Parameters.AddWithValue("primary", item.Primary);
            command.Parameters.AddWithValue("outcome", DiseaseOutcomeCodes.Of(item.Outcome.Outcome));
            command.Parameters.Add(new NpgsqlParameter("on", NpgsqlDbType.Date) { Value = item.Outcome.On is { } on ? on : DBNull.Value });
            await command.ExecuteNonQueryAsync(ct);
        }

        foreach (var item in labs)
        {
            await using var command = await CommandAsync("""
                INSERT INTO billing_link.submission_lab_item
                  (tenant_id, submission_id, submission_kind, item_no, lab_order_id, lab_order_version_id, order_item_no, send_trigger, test_code, test_claim_code,
                   test_name, destination)
                VALUES (@t, @s, 'medical_data', @no, @o, @v, @line, 'same_day_order', @code, @claim, @name, @dest)
                """, ct);
            command.Parameters.AddWithValue("s", id.Value);
            command.Parameters.AddWithValue("no", (short)item.ItemNo);
            command.Parameters.AddWithValue("o", item.LabOrderId.Value);
            command.Parameters.AddWithValue("v", item.LabOrderVersionId.Value);
            command.Parameters.AddWithValue("line", (short)item.OrderItemNo);
            command.Parameters.AddWithValue("code", item.LabTestCode.Value);
            command.Parameters.AddWithValue("claim", item.LabTestClaimCode.Value);
            command.Parameters.AddWithValue("name", item.TestName);
            command.Parameters.AddWithValue("dest", LabDestinationCodes.Of(item.Destination));
            await command.ExecuteNonQueryAsync(ct);
        }

        foreach (var item in nutrition)
        {
            await using var command = await CommandAsync("""
                INSERT INTO billing_link.submission_nutrition_item
                  (tenant_id, submission_id, submission_kind, item_no, record_id, record_version_id, record_version_number, guided_at, guidance_minutes, guidance_form,
                   nutrition_request_id, recorded_by)
                VALUES (@t, @s, 'medical_data', @no, @r, @v, @vn, @at, @min, @form, @req, @by)
                """, ct);
            command.Parameters.AddWithValue("s", id.Value);
            command.Parameters.AddWithValue("no", (short)item.ItemNo);
            command.Parameters.AddWithValue("r", item.RecordId.Value);
            command.Parameters.AddWithValue("v", item.RecordVersionId.Value);
            command.Parameters.AddWithValue("vn", item.VersionNumber);
            command.Parameters.AddWithValue("at", item.GuidedAt.ToUniversalTime());
            command.Parameters.AddWithValue("min", (short)item.GuidanceMinutes);
            command.Parameters.AddWithValue("form", GuidanceFormCodes.Of(item.Form));
            command.Parameters.Add(new NpgsqlParameter("req", NpgsqlDbType.Uuid) { Value = item.Request is { } request ? request.Value : DBNull.Value });
            command.Parameters.AddWithValue("by", item.RecordedBy.Value);
            await command.ExecuteNonQueryAsync(ct);
        }

        return rowTenant;
    }

    /// <summary>送信の検査の明細を型に戻す（送り直しは同じ内容を送る。指示を読み直さない。6.2・12.6）。</summary>
    public async Task<IReadOnlyList<MedicalDataLabItem>> ReadLabItemsAsync(BillingSubmissionId submission, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT item_no, lab_order_id, lab_order_version_id, order_item_no, test_code, test_name, test_claim_code, destination
            FROM billing_link.submission_lab_item WHERE tenant_id = @t AND submission_id = @s ORDER BY item_no
            """, ct);
        command.Parameters.AddWithValue("s", submission.Value);
        var items = new List<MedicalDataLabItem>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            // 値は DB の CHECK が形を守っている。読めなければ不具合として止める（値を文言に入れない）。
            if (!LabTestCode.TryParse(reader.GetString(4), out var code) || !LabTestClaimCode.TryParse(reader.GetString(6), out var claim)
                || !LabDestinationCodes.TryParse(reader.GetString(7), out var destination))
            {
                throw new InvalidOperationException("検査の明細の行の値の形が誤っています。");
            }

            items.Add(new MedicalDataLabItem(reader.GetInt16(0), LabOrderId.From(reader.GetGuid(1)), LabOrderVersionId.From(reader.GetGuid(2)), reader.GetInt16(3),
                code, reader.GetString(5), claim, destination));
        }

        return items;
    }

    /// <summary>送信の栄養指導の明細を型に戻す（送り直しは同じ内容を送る。記録を読み直さない。6.2・12.6）。</summary>
    public async Task<IReadOnlyList<MedicalDataNutritionItem>> ReadNutritionItemsAsync(BillingSubmissionId submission, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT item_no, record_id, record_version_id, record_version_number, guided_at, guidance_minutes, guidance_form, nutrition_request_id, recorded_by
            FROM billing_link.submission_nutrition_item WHERE tenant_id = @t AND submission_id = @s ORDER BY item_no
            """, ct);
        command.Parameters.AddWithValue("s", submission.Value);
        var items = new List<MedicalDataNutritionItem>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (!GuidanceFormCodes.TryParse(reader.GetString(6), out var form))
            {
                throw new InvalidOperationException("栄養指導の明細の行の値の形が誤っています。");
            }

            items.Add(new MedicalDataNutritionItem(reader.GetInt16(0), RecordId.From(reader.GetGuid(1)), RecordVersionId.From(reader.GetGuid(2)), reader.GetInt32(3),
                reader.GetFieldValue<DateTimeOffset>(4), reader.GetInt16(5), form, reader.IsDBNull(7) ? null : NutritionRequestRef.From(reader.GetGuid(7)),
                StaffId.From(reader.GetGuid(8))));
        }

        return items;
    }

    /// <summary>送信の病名の明細を型に戻す（送り直しは同じ内容を送る。病名を読み直さない。6.2）。</summary>
    public async Task<IReadOnlyList<MedicalDataDiseaseItem>> ReadDiseaseItemsAsync(BillingSubmissionId submission, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            SELECT item_no, disease_claim_code, disease_name, modifier_codes, started_on, suspected, is_primary, outcome, outcome_on
            FROM billing_link.submission_disease_item WHERE tenant_id = @t AND submission_id = @s ORDER BY item_no
            """, ct);
        command.Parameters.AddWithValue("s", submission.Value);
        var items = new List<MedicalDataDiseaseItem>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            // 値は DB の CHECK が形を守っている。読めなければ不具合として止める（値を文言に入れない）。
            if (!DiseaseClaimCode.TryParse(reader.GetString(1), out var claim)
                || !DiseaseOutcomeCodes.TryParse(reader.GetString(7), out var outcomeKind)
                || !DiseaseOutcomeOn.TryCreate(outcomeKind, reader.IsDBNull(8) ? null : reader.GetFieldValue<DateOnly>(8), out var outcome))
            {
                throw new InvalidOperationException("病名の明細の行の値の形が誤っています。");
            }

            var modifiers = reader.GetFieldValue<string[]>(3).Select(text => DiseaseModifierClaimCode.TryParse(text, out var code)
                ? code
                : throw new InvalidOperationException("病名の明細の修飾語コードの形が誤っています。")).ToList();
            items.Add(new MedicalDataDiseaseItem(reader.GetInt16(0), claim, reader.IsDBNull(2) ? null : reader.GetString(2), modifiers,
                reader.GetFieldValue<DateOnly>(4), reader.GetBoolean(5), reader.GetBoolean(6), outcome));
        }

        return items;
    }

    /// <summary>送信の明細を量の型に戻す（送り直しは同じ内容を送る。処方を読み直さない。6.2）。</summary>
    public async Task<IReadOnlyList<MedicalDataDrugItem>> ReadItemsAsync(BillingSubmissionId submission, CancellationToken ct)
    {
        var timings = new List<(int ItemNo, string Timing, decimal Amount)>();
        await using (var command = await CommandAsync(
            "SELECT item_no, timing, amount FROM billing_link.submission_drug_item_timing WHERE tenant_id = @t AND submission_id = @s", ct))
        {
            command.Parameters.AddWithValue("s", submission.Value);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                timings.Add((reader.GetInt16(0), reader.GetString(1), reader.GetDecimal(2)));
            }
        }

        var items = new List<MedicalDataDrugItem>();
        await using (var command = await CommandAsync("""
            SELECT item_no, drug_code, drug_name, drug_claim_code, route, dose_mode, dose_amount, dose_unit, dose_per, usage_code, times_per_day, duration_kind, duration_value
            FROM billing_link.submission_drug_item WHERE tenant_id = @t AND submission_id = @s ORDER BY item_no
            """, ct))
        {
            command.Parameters.AddWithValue("s", submission.Value);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var itemNo = (int)reader.GetInt16(0);
                if (!DrugCode.TryParse(reader.GetString(1), out var drug) || !DrugClaimCode.TryParse(reader.GetString(3), out var claim)
                    || !DoseUnitCode.TryParse(reader.GetString(7), out var unit) || !UsageCode.TryParse(reader.GetString(9), out var usage))
                {
                    throw new InvalidOperationException("明細の行の値の形が誤っています。");
                }

                LineDose dose = reader.GetString(5) == "uniform"
                    ? new UniformDose(new DoseQuantity(Amount(reader.GetDecimal(6)), unit,
                        DoseCodes.TryParsePer(reader.GetString(8), out var per) ? per : throw new InvalidOperationException("明細の行の基準が誤っています。"), DoseSubstance.Product))
                    : new TimedDoses(unit, DoseSubstance.Product, timings.Where(t => t.ItemNo == itemNo)
                        .OrderBy(t => Array.IndexOf(TimingOrder, t.Timing))
                        .Select(t => new TimedDose(DoseCodes.TryParseTiming(t.Timing, out var timing) ? timing : throw new InvalidOperationException("明細の時点が誤っています。"), Amount(t.Amount)))
                        .ToList());
                items.Add(new MedicalDataDrugItem(itemNo, drug, reader.GetString(2), claim, reader.GetString(4), dose, usage,
                    reader.IsDBNull(10) ? null : reader.GetInt16(10), reader.GetString(11), reader.GetInt32(12)));
            }
        }

        return items;
    }

    private static readonly string[] TimingOrder = ["morning", "noon", "evening", "bedtime"];

    /// <summary>DB の量（numeric(14,4)）を量の型に戻す（末尾の0を落とす）。</summary>
    private static DoseAmount Amount(decimal value) =>
        DoseAmount.TryCreate(value / 1.000000000000000000000000000000000m, 4, out var amount) ? amount : throw new InvalidOperationException("明細の量が誤っています。");

    /// <summary>「会計待ち」の印の試みを1行足す（6.6）。返すのは足した行のID。</summary>
    public async Task<Guid> InsertMarkAsync(BillingSubmissionId submission, Guid visitLinkId, string outcome, string? errorCode, BillingActor triedBy, CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        await using var command = await CommandAsync("""
            INSERT INTO billing_link.awaiting_billing_mark (id, tenant_id, submission_id, submission_kind, visit_link_id, outcome, error_code, tried_by, tried_by_kind)
            VALUES (@id, @t, @s, 'medical_data', @v, @o, @c, @by, @byKind)
            """, ct);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("s", submission.Value);
        command.Parameters.AddWithValue("v", visitLinkId);
        command.Parameters.AddWithValue("o", outcome);
        command.Parameters.Add(new NpgsqlParameter<string?>("c", errorCode) { NpgsqlDbType = NpgsqlDbType.Text });
        command.Parameters.Add(new NpgsqlParameter("by", NpgsqlDbType.Uuid) { Value = triedBy.DbStaff });
        command.Parameters.AddWithValue("byKind", triedBy.Kind);
        await command.ExecuteNonQueryAsync(ct);
        return id;
    }
}
