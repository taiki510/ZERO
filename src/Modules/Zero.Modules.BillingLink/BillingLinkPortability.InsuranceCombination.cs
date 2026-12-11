using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Modules.Access;
using Zero.Modules.Patients;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 保険の組合せ番号の対応の3表（docs/specs/insurance.md 9節、#611）。指す先の保険の4表と一緒に #612 で範囲に足した（tenant-export.md 19節）。
/// 取り込みでは、DB の制約が確かめない判断を確かめる（19.3）：組の中身の件・版が、取り込んだ保険のその患者の版であること（スキーマをまたぐので外部キーがない。HZ-301）、
/// 位置と保険の種類の組、付け替えの鎖、同じ患者・同じ番号の有効な対応は1つ、記録者の時点の権限。値は出さない。
/// </summary>
internal sealed partial class BillingLinkPortableSection
{
    /// <summary>組合せ番号の対応の3表を足した形の版（tenant-export.md 19.4、5.4節）。</summary>
    internal const int InsuranceCombinationSinceVersion = 13;

    /// <summary>付け替えた前の対応が、同じ患者・同じ番号の対応でない、または付け替えた対応が外されている（insurance.md 9.5）。</summary>
    internal const string CombinationReplacesMismatchRule = "billing_link.insurance_combination_replaces_mismatch";

    /// <summary>同じ患者・同じ番号の有効な対応（付け替えられず、外されていない対応）が2つ以上ある（insurance.md 9.5。勧告ロックの下で確かめている）。</summary>
    internal const string CombinationActiveDuplicateRule = "billing_link.insurance_combination_active_duplicate";

    /// <summary>組の中身が決まりに合わない：1〜5件、位置0は主保険・1〜4は公費で1から詰める（insurance.md 9.5）。</summary>
    internal const string CombinationMembersInvalidRule = "billing_link.insurance_combination_members_invalid";

    /// <summary>組の中身の版が、件と合わない・位置に合わない種類・対応づけた時点より後に記録された版（insurance.md 9.2）。</summary>
    internal const string CombinationMemberMismatchRule = "billing_link.insurance_combination_member_mismatch";

    private const int MaxCombinationMembers = 5;

    internal static readonly PortableItemType CombinationLink = new("billing_link.insurance_combination_link", "billing_link/insurance_combination_link.ndjson",
        ["id", "patientId", "patientLinkId", "combinationNumber", "verification", "replacesLinkId", "recordedAt", "recordedBy"],
        SinceFormatVersion: InsuranceCombinationSinceVersion);

    internal static readonly PortableItemType CombinationMember = new("billing_link.insurance_combination_member", "billing_link/insurance_combination_member.ndjson",
        ["linkId", "patientId", "position", "insuranceId", "insuranceVersionId"], SinceFormatVersion: InsuranceCombinationSinceVersion);

    internal static readonly PortableItemType CombinationRemoval = new("billing_link.insurance_combination_link_removal",
        "billing_link/insurance_combination_link_removal.ndjson", ["linkId", "patientId", "reason", "removedAt", "removedBy"],
        SinceFormatVersion: InsuranceCombinationSinceVersion);

    private async Task ExportInsuranceCombinationsAsync(IPortableWriter writer, CancellationToken cancellationToken)
    {
        await Write(writer, CombinationLink, """
            SELECT id, patient_id, patient_link_id, combination_number, verification, replaces_link_id, recorded_at, recorded_by
            FROM billing_link.insurance_combination_link WHERE tenant_id = @tenant ORDER BY id
            """, cancellationToken);
        await Write(writer, CombinationMember, """
            SELECT link_id, patient_id, position, insurance_id, insurance_version_id
            FROM billing_link.insurance_combination_member WHERE tenant_id = @tenant ORDER BY link_id, position
            """, cancellationToken);
        await Write(writer, CombinationRemoval, """
            SELECT link_id, patient_id, reason, removed_at, removed_by
            FROM billing_link.insurance_combination_link_removal WHERE tenant_id = @tenant ORDER BY link_id
            """, cancellationToken);
    }

    /// <summary>
    /// 対応・中身・外した記録の確かめ（19.3）。職員は <paramref name="staff"/> に足す（呼ぶ側がまとめて確かめる）。
    /// 返すのは、入れる順（付け替えた前の対応を先に）に並べた対応の行。保険の版は Patients の取り込みの後に Patients の公開の口で読む。
    /// </summary>
    private async Task<List<PortableRow>> ValidateInsuranceCombinationsAsync(
        IPortableReader reader, int formatVersion, IReadOnlyList<PortableRow> patientLinks, Action<PortableRow, string, string, Operation?> staff,
        CancellationToken cancellationToken)
    {
        if (formatVersion < InsuranceCombinationSinceVersion)
        {
            return []; // 版12以下には組合せ番号の対応がない（保険の知らせ patients.insurance_not_in_export が含む）
        }

        // 1. 対応。患者番号の対応は書き出しの中の、同じ患者の対応（DB の複合の外部キーでも止まる）。
        var patientLinkPatients = patientLinks.ToDictionary(r => r.Uuid("id"), r => r.Id<PatientId>("patientId"));
        var links = new Dictionary<Guid, PortableRow>();
        foreach (var row in reader.Rows(CombinationLink))
        {
            if (!links.TryAdd(row.Uuid("id"), row))
            {
                throw row.Violation("id", "value.duplicate");
            }

            if (!patientLinkPatients.TryGetValue(row.Uuid("patientLinkId"), out var linkedPatient))
            {
                throw row.Violation("patientLinkId", "reference.missing");
            }

            if (linkedPatient != row.Id<PatientId>("patientId"))
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            if (row.Text("combinationNumber") is not { Length: 4 } number || !number.All(char.IsAsciiDigit))
            {
                throw row.Violation("combinationNumber", "value.invalid");
            }

            if (row.Text("verification") is not ("not_verified" or "matched"))
            {
                throw row.Violation("verification", "value.invalid");
            }

            staff(row, "recordedBy", "recordedAt", Operation.BillingOperate);
        }

        // 2. 付け替え：前の対応は書き出しの中の、同じ患者・同じ番号の対応で、1つの対応を付け替えるのは1回だけ。
        var replaced = new HashSet<Guid>();
        foreach (var row in links.Values)
        {
            if (row.NullableUuid("replacesLinkId") is not { } previousId)
            {
                continue;
            }

            if (!links.TryGetValue(previousId, out var previous))
            {
                throw row.Violation("replacesLinkId", "reference.missing");
            }

            if (previous.Uuid("patientId") != row.Uuid("patientId") || previous.Text("combinationNumber") != row.Text("combinationNumber"))
            {
                throw row.Violation("replacesLinkId", CombinationReplacesMismatchRule);
            }

            if (!replaced.Add(previousId))
            {
                throw row.Violation("replacesLinkId", "value.duplicate");
            }
        }

        // 3. 外した記録：書き出しの中の対応で、患者は対応と同じ。付け替えられた対応は外せない（409 combination-link-replaced）。
        var removed = new HashSet<Guid>();
        foreach (var row in reader.Rows(CombinationRemoval))
        {
            var linkId = row.Uuid("linkId");
            if (!links.TryGetValue(linkId, out var link))
            {
                throw row.Violation("linkId", "reference.missing");
            }

            if (link.Uuid("patientId") != row.Uuid("patientId"))
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            if (replaced.Contains(linkId))
            {
                throw row.Violation("linkId", CombinationReplacesMismatchRule);
            }

            if (!removed.Add(linkId))
            {
                throw row.Violation("linkId", "value.duplicate");
            }

            staff(row, "removedBy", "removedAt", Operation.BillingOperate);
        }

        // 4. 同じ患者・同じ番号の有効な対応は1つ。
        var active = new HashSet<(Guid, string)>();
        foreach (var row in links.Values.Where(r => !replaced.Contains(r.Uuid("id")) && !removed.Contains(r.Uuid("id"))).OrderBy(r => r.Line))
        {
            if (!active.Add((row.Uuid("patientId"), row.Text("combinationNumber"))))
            {
                throw row.Violation("combinationNumber", CombinationActiveDuplicateRule);
            }
        }

        // 5. 組の中身：対応ごとに1〜5件、位置0は主保険・1〜4は公費で1から詰める。件・版は取り込んだ保険の、対応の患者の版（HZ-301）で、
        //    件は版の件、対応づけた時点に記録済みの版。
        var members = reader.Rows(CombinationMember);
        var facts = await insuranceCheck.GetVersionsAsync(members.Select(r => r.Id<InsuranceVersionId>("insuranceVersionId")).ToList(), cancellationToken);
        var positions = new Dictionary<Guid, List<int>>();
        foreach (var row in members)
        {
            var linkId = row.Uuid("linkId");
            if (!links.TryGetValue(linkId, out var link))
            {
                throw row.Violation("linkId", "reference.missing");
            }

            var patient = row.Id<PatientId>("patientId");
            if (patient.Value != link.Uuid("patientId"))
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }

            var position = row.Number32("position");
            if (position is < 0 or >= MaxCombinationMembers)
            {
                throw row.Violation("position", CombinationMembersInvalidRule);
            }

            if (!facts.TryGetValue(row.Id<InsuranceVersionId>("insuranceVersionId"), out var version))
            {
                throw row.Violation("insuranceVersionId", "reference.missing");
            }

            if (version.PatientId != patient)
            {
                throw row.Violation("insuranceVersionId", "reference.patient_mismatch");
            }

            if (version.InsuranceId != row.Id<InsuranceId>("insuranceId") || (position == 0) != (version.Kind == InsuranceKind.Medical)
                || version.RecordedAt.UtcDateTime > link.Timestamp("recordedAt"))
            {
                throw row.Violation("insuranceVersionId", CombinationMemberMismatchRule);
            }

            if (!positions.TryGetValue(linkId, out var list))
            {
                positions[linkId] = list = [];
            }

            list.Add(position);
        }

        foreach (var row in links.Values.OrderBy(r => r.Line))
        {
            var list = positions.GetValueOrDefault(row.Uuid("id")) ?? [];
            var publicPositions = list.Where(p => p > 0).Order().ToList();
            if (list.Count is 0 or > MaxCombinationMembers || list.Distinct().Count() != list.Count || !publicPositions.SequenceEqual(Enumerable.Range(1, publicPositions.Count)))
            {
                throw row.Violation("id", CombinationMembersInvalidRule);
            }
        }

        // 入れる順：付け替えた前の対応を先に（前の対応への外部キーのため）。鎖は上で、前の対応が1回だけ付け替えられることを確かめてある。
        var ordered = new List<PortableRow>();
        var inserted = new HashSet<Guid>();
        var pending = links.Values.OrderBy(r => r.Line).ToList();
        while (pending.Count > 0)
        {
            var ready = pending.Where(r => r.NullableUuid("replacesLinkId") is not { } previous || inserted.Contains(previous)).ToList();
            if (ready.Count == 0)
            {
                throw pending[0].Violation("replacesLinkId", CombinationReplacesMismatchRule); // 付け替えが輪になっている
            }

            foreach (var row in ready)
            {
                ordered.Add(row);
                inserted.Add(row.Uuid("id"));
                pending.Remove(row);
            }
        }

        return ordered;
    }

    /// <summary>対応（前の対応を先に）→ 中身 → 外した記録の順に入れる。</summary>
    private async Task InsertInsuranceCombinationsAsync(IPortableReader reader, List<PortableRow> links, CancellationToken cancellationToken)
    {
        foreach (var row in links)
        {
            await Exec("""
                INSERT INTO billing_link.insurance_combination_link
                  (id, tenant_id, patient_id, patient_link_id, combination_number, verification, replaces_link_id, recorded_at, recorded_by)
                VALUES (@id, @tenant, @patient, @patientLink, @number, @verification, @replaces, @at, @by)
                """, cancellationToken, ("id", row.Uuid("id")), ("patient", row.Id<PatientId>("patientId").Value), ("patientLink", row.Uuid("patientLinkId")),
                ("number", row.Text("combinationNumber")), ("verification", row.Text("verification")), ("replaces", row.NullableUuid("replacesLinkId")),
                ("at", row.Timestamp("recordedAt")), ("by", row.Id<StaffId>("recordedBy").Value));
        }

        foreach (var row in reader.Rows(CombinationMember))
        {
            await Exec("""
                INSERT INTO billing_link.insurance_combination_member (tenant_id, link_id, patient_id, position, insurance_id, insurance_version_id)
                VALUES (@tenant, @link, @patient, @position, @insurance, @version)
                """, cancellationToken, ("link", row.Uuid("linkId")), ("patient", row.Id<PatientId>("patientId").Value), ("position", row.Number16("position")),
                ("insurance", row.Id<InsuranceId>("insuranceId").Value), ("version", row.Id<InsuranceVersionId>("insuranceVersionId").Value));
        }

        foreach (var row in reader.Rows(CombinationRemoval))
        {
            await Exec("""
                INSERT INTO billing_link.insurance_combination_link_removal (tenant_id, link_id, patient_id, reason, removed_at, removed_by)
                VALUES (@tenant, @link, @patient, @reason, @at, @by)
                """, cancellationToken, ("link", row.Uuid("linkId")), ("patient", row.Id<PatientId>("patientId").Value), ("reason", row.Text("reason")),
                ("at", row.Timestamp("removedAt")), ("by", row.Id<StaffId>("removedBy").Value));
        }
    }
}
