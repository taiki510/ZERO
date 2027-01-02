using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Modules.Access;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

/// <summary>
/// 次回の目安と版の2表（docs/specs/next-visit-guide.md 5.5、#539 の NV-d。tenant-export.md 21節）。
/// 取り込みでは、ファイルの中の形（版のつながり・中身。DB の CHECK と外部キーと同じ決まり）、受付の実在と、目安の患者・診療日が受付と同じこと（5.3 の1）、
/// 今の版が「記録」の目安の受付が取り消されていないこと（5.3 の2）、記録した職員がその時点に指示を確定できる職種だったことを確かめてから、目安 → 版（番号の順）で入れる。
/// 反するファイルは取り込み全体を拒む。拒む理由には、ファイル・行の番号・項目・規則の符号だけを出し、値（患者・メモ・理由・ID）は出さない（tenant-export.md 20.8 と同じ）。
/// </summary>
internal sealed partial class OrdersPortableSection
{
    private const int NextVisitSince = OrdersPortability.NextVisitGuideSinceFormatVersion;

    internal static readonly PortableItemType NextVisitGuide = new("orders.next_visit_guide", "orders/next_visit_guide.ndjson",
        ["id", "encounterId", "patientId", "serviceDate", "createdAt", "createdBy"], SinceFormatVersion: NextVisitSince);

    internal static readonly PortableItemType NextVisitGuideVersion = new("orders.next_visit_guide_version", "orders/next_visit_guide_version.ndjson",
    [
        "id", "guideId", "patientId", "baseDate", "versionNumber", "previousVersionNumber", "previousKind", "kind", "basis", "intervalCount", "targetDate", "memo",
        "removalCause", "removalReason", "requestId", "recordedAt", "recordedBy",
    ], SinceFormatVersion: NextVisitSince);

    // ---- 書き出し（5.5） ----

    private async Task ExportNextVisitGuidesAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await Write(writer, NextVisitGuide, """
            SELECT id, encounter_id, patient_id, service_date, created_at, created_by FROM orders.next_visit_guide WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, NextVisitGuideVersion, """
            SELECT id, guide_id, patient_id, base_date, version_number, previous_version_number, previous_kind, kind, basis, interval_count, target_date, memo,
                   removal_cause, removal_reason, request_id, recorded_at, recorded_by
            FROM orders.next_visit_guide_version WHERE tenant_id = @tenant ORDER BY guide_id, version_number
            """, cancellationToken);
    }

    // ---- 取り込み（5.5） ----

    private sealed record NvGuideIn(PortableRow Row, NextVisitGuideId Id, EncounterId Encounter, PatientId Patient, DateOnly ServiceDate, DateTime CreatedAt,
        StaffId CreatedBy);

    private sealed record NvVersionIn(PortableRow Row, Guid Id, NextVisitGuideId Guide, int Number, string Kind, string? Basis, short? IntervalCount,
        DateOnly? TargetDate, string? Memo, string? RemovalCause, string? RemovalReason, Guid RequestId, DateTime RecordedAt, StaffId RecordedBy);

    private async Task ImportNextVisitGuidesAsync(IPortableReader reader, CancellationToken cancellationToken)
    {
        // 古い版（版17以下）の書き出しには目安がない（目安はこの版と同時に作ったので、古い版の医療機関に目安はない。知らせは出さない）。
        if (FormatVersionOf(reader) < NextVisitSince)
        {
            return;
        }

        // ---- 行を型に読む（形の誤り、値の形、ファイルの中の参照） ----
        var guides = new Dictionary<NextVisitGuideId, NvGuideIn>();
        var guideList = new List<NvGuideIn>();
        var encountersSeen = new HashSet<EncounterId>();
        foreach (var row in reader.Rows(NextVisitGuide))
        {
            var guide = new NvGuideIn(row, row.Id<NextVisitGuideId>("id"), row.Id<EncounterId>("encounterId"), row.Id<PatientId>("patientId"), row.Date("serviceDate"),
                row.Timestamp("createdAt"), row.Id<StaffId>("createdBy"));
            if (!guides.TryAdd(guide.Id, guide))
            {
                throw row.Violation("id", "value.duplicate");
            }

            // 受付ごとに目安は1つ（DB の UNIQUE (tenant_id, encounter_id)。accounting.md の前提3）。
            if (!encountersSeen.Add(guide.Encounter))
            {
                throw row.Violation("encounterId", "value.duplicate");
            }

            guideList.Add(guide);
        }

        var versionIds = new HashSet<Guid>();
        var requests = new HashSet<(StaffId, Guid)>();
        var versionsOf = new Dictionary<NextVisitGuideId, SortedDictionary<int, NvVersionIn>>();
        var versionList = new List<NvVersionIn>();
        foreach (var row in reader.Rows(NextVisitGuideVersion))
        {
            var guideId = row.Id<NextVisitGuideId>("guideId");
            if (!guides.TryGetValue(guideId, out var guide))
            {
                throw row.Violation("guideId", "reference.missing");
            }

            // 版の患者と基準の日は、目安の行と同じ（DB の複合の外部キー。行の番号つきで先に確かめる）。
            if (row.Id<PatientId>("patientId") != guide.Patient)
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            if (row.Date("baseDate") != guide.ServiceDate)
            {
                throw row.Violation("baseDate", "value.invalid");
            }

            var version = ReadNextVisitVersion(row, guide);
            if (!versionIds.Add(version.Id))
            {
                throw row.Violation("id", "value.duplicate");
            }

            // 二重送信の鍵は職員ごとに1つ（DB の UNIQUE (tenant_id, recorded_by, request_id)）。
            if (!requests.Add((version.RecordedBy, version.RequestId)))
            {
                throw row.Violation("requestId", "value.duplicate");
            }

            var ofGuide = versionsOf.TryGetValue(guideId, out var found) ? found : versionsOf[guideId] = new SortedDictionary<int, NvVersionIn>();
            if (!ofGuide.TryAdd(version.Number, version))
            {
                throw row.Violation("versionNumber", "value.duplicate");
            }

            versionList.Add(version);
        }

        // 版のつながり（5.3 の3。DB の CHECK と外部キーと同じ）：番号は1から欠けずに続き、1件目は「記録」、前の版の種類は前の版のとおり、取り除きは「記録」の直後だけ。
        // 目安には版が1つ以上ある（目安の行は最初の記録と同じトランザクションで作る。6.2）。
        foreach (var guide in guideList)
        {
            if (!versionsOf.TryGetValue(guide.Id, out var ofGuide))
            {
                throw guide.Row.Violation("id", "orders.next_visit_guide_without_version");
            }

            var expected = 1;
            NvVersionIn? previous = null;
            foreach (var (number, version) in ofGuide)
            {
                if (number != expected)
                {
                    throw version.Row.Violation("versionNumber", "orders.version_chain_broken");
                }

                var previousNumber = version.Row.IsNull("previousVersionNumber") ? (int?)null : version.Row.Number32("previousVersionNumber");
                var previousKind = version.Row.NullableText("previousKind");
                if (previous is null
                    ? previousNumber is not null || previousKind is not null || version.Kind != NextVisitGuideCodes.Set
                    : previousNumber != previous.Number || previousKind != previous.Kind)
                {
                    throw version.Row.Violation("previousVersionNumber", "orders.version_chain_broken");
                }

                if (version.Kind == NextVisitGuideCodes.Removed && previous?.Kind != NextVisitGuideCodes.Set)
                {
                    throw version.Row.Violation("kind", "value.invalid");
                }

                previous = version;
                expected++;
            }
        }

        if (guideList.Count == 0)
        {
            return;
        }

        // ---- 確かめに使う事実をまとめて引く（受付・職員） ----
        var encounters = await encounterCheck.GetAsync(guideList.Select(g => g.Encounter).ToList(), cancellationToken);

        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();
        void Staff(PortableRow row, string field, StaffId staff, DateTime at) =>
            staffUses.Add((row, field, new PortableStaffUse(staff, new DateTimeOffset(at, TimeSpan.Zero), Operation.OrderConfirm)));

        // 目安の記録・取り除きは医師の操作（指示の確定。NextVisitGuidesEndpoints の PUT・remove と同じ操作）。
        foreach (var guide in guideList)
        {
            Staff(guide.Row, "createdBy", guide.CreatedBy, guide.CreatedAt);
        }

        foreach (var version in versionList)
        {
            Staff(version.Row, "recordedBy", version.RecordedBy, version.RecordedAt);
        }

        var staffResults = await staffCheck.CheckRowsAsync(staffUses, PortableStaffChecks.RoleNotHeld, cancellationToken);

        // ---- 受付の実在と、目安の患者・診療日が受付と同じこと（5.3 の1。ファイルの行の順に） ----
        foreach (var guide in guideList)
        {
            if (!encounters.TryGetValue(guide.Encounter, out var facts))
            {
                throw guide.Row.Violation("encounterId", "reference.missing");
            }

            if (facts.Patient != guide.Patient)
            {
                throw guide.Row.Violation("patientId", OrdersPortability.NextVisitGuideEncounterMismatchRule);
            }

            if (facts.ServiceDate != guide.ServiceDate)
            {
                throw guide.Row.Violation("serviceDate", OrdersPortability.NextVisitGuideEncounterMismatchRule);
            }
        }

        // ---- 職員の実在と時点の職種（目安 → 版の順） ----
        for (var i = 0; i < staffUses.Count; i++)
        {
            if (staffResults[i] == PortableStaffCheckResult.Missing)
            {
                throw staffUses[i].Row.Violation(staffUses[i].Field, "reference.missing");
            }
        }

        for (var i = 0; i < staffUses.Count; i++)
        {
            if (staffResults[i] != PortableStaffCheckResult.Ok)
            {
                throw staffUses[i].Row.Violation(staffUses[i].Field, "role.not_held_at_time");
            }
        }

        // ---- 取り消した受付に、今の版が「記録」の目安はない（5.3 の2。受付の取消は IEncounterRecordPresence で拒まれ、取り消した受付には記録できない） ----
        foreach (var guide in guideList.Where(g => encounters[g.Encounter].Cancelled))
        {
            if (versionsOf[guide.Id].Values.Last().Kind == NextVisitGuideCodes.Set)
            {
                throw guide.Row.Violation("encounterId", OrdersPortability.NextVisitGuideOnCancelledEncounterRule);
            }
        }

        // ---- 入れる：目安ごとに、目安 → 版（番号の順） ----
        foreach (var guide in guideList)
        {
            await Exec("""
                INSERT INTO orders.next_visit_guide (id, tenant_id, encounter_id, patient_id, service_date, created_at, created_by)
                VALUES (@id, @tenant, @encounter, @patient, @date, @at, @by)
                """, cancellationToken, ("id", guide.Id.Value), ("encounter", guide.Encounter.Value), ("patient", guide.Patient.Value), ("date", guide.ServiceDate),
                ("at", guide.CreatedAt), ("by", guide.CreatedBy.Value));

            NvVersionIn? previous = null;
            foreach (var version in versionsOf[guide.Id].Values)
            {
                await Exec("""
                    INSERT INTO orders.next_visit_guide_version (id, tenant_id, guide_id, patient_id, base_date, version_number, previous_version_number, previous_kind,
                        kind, basis, interval_count, target_date, memo, removal_cause, removal_reason, request_id, recorded_at, recorded_by)
                    VALUES (@id, @tenant, @guide, @patient, @base, @number, @previousNumber, @previousKind, @kind, @basis, @count, @target, @memo, @cause, @reason,
                        @request, @at, @by)
                    """, cancellationToken, ("id", version.Id), ("guide", guide.Id.Value), ("patient", guide.Patient.Value), ("base", guide.ServiceDate),
                    ("number", version.Number), ("previousNumber", previous?.Number), ("previousKind", previous?.Kind), ("kind", version.Kind), ("basis", version.Basis),
                    ("count", version.IntervalCount), ("target", version.TargetDate), ("memo", version.Memo), ("cause", version.RemovalCause),
                    ("reason", version.RemovalReason), ("request", version.RequestId), ("at", version.RecordedAt), ("by", version.RecordedBy.Value));
                previous = version;
            }
        }
    }

    /// <summary>
    /// 版の1行を読み、中身を DB の CHECK（5.2）と入口（6.2・6.3）と同じ決まりで確かめる：記録は決め方・目安の日（基準の日より後、731日まで、期間なら計算と同じ日）・
    /// メモ（任意。1〜500文字、改行・タブ以外の制御文字なし）を持ち、取り除きの項目を持たない。取り除きは理由の種類（mixup・withdrawn）と任意の理由の文（1〜200文字）を持ち、
    /// 記録の項目を持たない。通らなければ value.invalid（値は出さない）。
    /// </summary>
    private static NvVersionIn ReadNextVisitVersion(PortableRow row, NvGuideIn guide)
    {
        var number = row.Number32("versionNumber");
        if (number < 1)
        {
            throw row.Violation("versionNumber", "value.out_of_range");
        }

        var kind = row.Text("kind");
        if (kind is not (NextVisitGuideCodes.Set or NextVisitGuideCodes.Removed))
        {
            throw row.Violation("kind", "value.invalid");
        }

        var basis = row.NullableText("basis");
        short? count = row.IsNull("intervalCount") ? null : row.Number16("intervalCount");
        DateOnly? target = row.IsNull("targetDate") ? null : row.Date("targetDate");
        var memo = NextVisitText(row, "memo", NextVisitGuidesEndpoints.MemoMaxLength);
        var cause = row.NullableText("removalCause");
        var reason = NextVisitText(row, "removalReason", NextVisitGuidesEndpoints.ReasonMaxLength);
        if (kind == NextVisitGuideCodes.Set)
        {
            if (cause is not null)
            {
                throw row.Violation("removalCause", "value.invalid");
            }

            if (reason is not null)
            {
                throw row.Violation("removalReason", "value.invalid");
            }

            if (basis is not (NextVisitGuideCodes.Date or NextVisitGuideCodes.Weeks or NextVisitGuideCodes.Months))
            {
                throw row.Violation("basis", "value.invalid");
            }

            var countOk = basis switch
            {
                NextVisitGuideCodes.Date => count is null,
                NextVisitGuideCodes.Weeks => count is >= 1 and <= NextVisitGuidesEndpoints.MaxWeeks,
                _ => count is >= 1 and <= NextVisitGuidesEndpoints.MaxMonths,
            };
            if (!countOk)
            {
                throw row.Violation("intervalCount", "value.invalid");
            }

            if (target is not { } t || t <= guide.ServiceDate || t > guide.ServiceDate.AddDays(NextVisitGuidesEndpoints.MaxDaysAhead)
                || (basis != NextVisitGuideCodes.Date && t != NextVisitGuidesEndpoints.TargetDateOf(guide.ServiceDate, basis, null, count)))
            {
                throw row.Violation("targetDate", "value.invalid");
            }
        }
        else
        {
            if (cause is not (NextVisitGuideCodes.Mixup or NextVisitGuideCodes.Withdrawn))
            {
                throw row.Violation("removalCause", "value.invalid");
            }

            var stray = basis is not null ? "basis" : count is not null ? "intervalCount" : target is not null ? "targetDate" : memo is not null ? "memo" : null;
            if (stray is not null)
            {
                throw row.Violation(stray, "value.invalid");
            }
        }

        return new NvVersionIn(row, row.Uuid("id"), guide.Id, number, kind, basis, count, target, memo, cause, reason, row.Uuid("requestId"),
            row.Timestamp("recordedAt"), row.Id<StaffId>("recordedBy"));
    }

    /// <summary>任意の文（メモ・取り除きの理由）：null か、入口と同じ判定（1文字以上、上限まで、改行・タブ・CR 以外の制御文字なし）を通る文。</summary>
    private static string? NextVisitText(PortableRow row, string field, int maxLength)
    {
        string? text;
        try
        {
            text = row.NullableText(field);
        }
        catch (PortableImportException ex) when (ex.Rule == "value.not_text")
        {
            throw row.Violation(field, "value.invalid");
        }

        return text is null || (text.Length > 0 && NutritionRequestsEndpoints.IsAcceptableText(text, maxLength)) ? text : throw row.Violation(field, "value.invalid");
    }
}
