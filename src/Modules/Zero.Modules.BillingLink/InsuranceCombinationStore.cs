using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Patients;

namespace Zero.Modules.BillingLink;

/// <summary>レセコンの保険の組合せ番号（ORCA の Insurance_Combination_Number。半角の数字4桁。insurance.md 9.1節）。値を直さずに拒む（全角・前後の空白・改行つきは不正）。</summary>
internal readonly record struct InsuranceCombinationNumber
{
    private InsuranceCombinationNumber(string value) => Value = value;

    public string Value { get; }

    public static bool TryParse(string? text, out InsuranceCombinationNumber result)
    {
        if (text is { Length: 4 } && text.All(char.IsAsciiDigit))
        {
            result = new InsuranceCombinationNumber(text);
            return true;
        }

        result = default;
        return false;
    }

    public override string ToString() => Value;
}

/// <summary>組の中の1件（位置 0 が主保険、1〜4 が公費）と、対応づけたときに見ていた版。</summary>
internal sealed record InsuranceCombinationMember(int Position, InsuranceId Insurance, InsuranceVersionId Version);

/// <summary>組合せ番号の対応の記録の行。</summary>
internal sealed record InsuranceCombinationLinkRow(
    Guid Id, PatientId Patient, InsuranceCombinationNumber Number, string Verification, Guid? ReplacesLinkId, DateTimeOffset RecordedAt, StaffId RecordedBy,
    IReadOnlyList<InsuranceCombinationMember> Members)
{
    /// <summary>付け替えられた（後の対応がこの行を指す）。</summary>
    public bool Replaced { get; init; }

    /// <summary>外された（外した記録がある）。</summary>
    public bool Removed { get; init; }

    /// <summary>有効な対応（付け替えられておらず、外されていない）。</summary>
    public bool Effective => !Replaced && !Removed;
}

/// <summary>
/// 組合せ番号の対応の表（billing_link.insurance_combination_link・_member・_link_removal。insurance.md 9.1節、#611）の読み書き。
/// 作業の単位（Kernel の IUnitOfWork）の接続とトランザクションに乗る。行単位のセキュリティに加えて、どの SQL も tenant_id = @t で絞る。
/// </summary>
internal sealed class InsuranceCombinationStore(IUnitOfWork unitOfWork, ITenantContext tenant)
{
    private TenantId Tenant => tenant.Required;

    private const string LinkColumns = """
        l.id, l.patient_id, l.combination_number, l.verification, l.replaces_link_id, l.recorded_at, l.recorded_by,
        EXISTS (SELECT 1 FROM billing_link.insurance_combination_link n WHERE n.tenant_id = l.tenant_id AND n.replaces_link_id = l.id) AS replaced,
        EXISTS (SELECT 1 FROM billing_link.insurance_combination_link_removal r WHERE r.tenant_id = l.tenant_id AND r.link_id = l.id) AS removed
        """;

    /// <summary>
    /// 同じ患者の組合せの対応の書き込みを1件ずつにする勧告ロック（insurance.md 9.1節「同じ患者の同じ組合せ番号の有効な対応は1つ」を確かめてから書くため）。
    /// 医療機関と患者は SQL のパラメータで渡す。
    /// </summary>
    public async Task LockPatientAsync(PatientId patient, CancellationToken ct)
    {
        await using var command = await CommandAsync(
            "SELECT pg_advisory_xact_lock(hashtextextended('billing_link.insurance_combination:' || @t::text || ':' || @p::text, 0))", ct);
        command.Parameters.AddWithValue("p", patient.Value);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>その患者の有効な対応（付け替えられておらず、外されていない）。組合せ番号の順。</summary>
    public Task<List<InsuranceCombinationLinkRow>> ListEffectiveAsync(PatientId patient, CancellationToken ct) => ListEffectiveCoreAsync(patient, ct);

    /// <summary>医療機関のすべての患者の有効な対応（確かめ待ちの一覧のため）。</summary>
    public Task<List<InsuranceCombinationLinkRow>> ListAllEffectiveAsync(CancellationToken ct) => ListEffectiveCoreAsync(null, ct);

    private async Task<List<InsuranceCombinationLinkRow>> ListEffectiveCoreAsync(PatientId? patient, CancellationToken ct)
    {
        var heads = new List<InsuranceCombinationLinkRow>();
        await using (var command = await CommandAsync($"""
            SELECT {LinkColumns}
            FROM billing_link.insurance_combination_link l
            WHERE l.tenant_id = @t AND (@p::uuid IS NULL OR l.patient_id = @p)
              AND NOT EXISTS (SELECT 1 FROM billing_link.insurance_combination_link n WHERE n.tenant_id = l.tenant_id AND n.replaces_link_id = l.id)
              AND NOT EXISTS (SELECT 1 FROM billing_link.insurance_combination_link_removal r WHERE r.tenant_id = l.tenant_id AND r.link_id = l.id)
            ORDER BY l.patient_id, l.combination_number, l.id
            """, ct))
        {
            command.Parameters.Add(new NpgsqlParameter("p", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = patient is { } p ? p.Value : DBNull.Value });
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                heads.Add(ReadLink(reader));
            }
        }

        return await WithMembersAsync(heads, ct);
    }

    /// <summary>その患者の対応の記録（有効でないものも）。別の患者・別の医療機関の記録なら null。</summary>
    public async Task<InsuranceCombinationLinkRow?> FindAsync(PatientId patient, Guid linkId, CancellationToken ct)
    {
        InsuranceCombinationLinkRow? row = null;
        await using (var command = await CommandAsync($"""
            SELECT {LinkColumns}
            FROM billing_link.insurance_combination_link l
            WHERE l.tenant_id = @t AND l.patient_id = @p AND l.id = @id
            """, ct))
        {
            command.Parameters.AddWithValue("p", patient.Value);
            command.Parameters.AddWithValue("id", linkId);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
            {
                row = ReadLink(reader);
            }
        }

        return row is null ? null : (await WithMembersAsync([row], ct))[0];
    }

    /// <summary>対応を外した記録（なければ null）。</summary>
    public async Task<(string Reason, DateTimeOffset RemovedAt, StaffId RemovedBy)?> FindRemovalAsync(Guid linkId, CancellationToken ct)
    {
        await using var command = await CommandAsync(
            "SELECT reason, removed_at, removed_by FROM billing_link.insurance_combination_link_removal WHERE tenant_id = @t AND link_id = @id", ct);
        command.Parameters.AddWithValue("id", linkId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? (reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1), StaffId.From(reader.GetGuid(2)))
            : null;
    }

    /// <summary>レセコンの患者番号の対応がいまある患者（確かめ待ちの「どの対応にも入っていない件」を出す範囲）。</summary>
    public async Task<List<PatientId>> ListPatientsWithReceiptLinkAsync(CancellationToken ct)
    {
        var result = new List<PatientId>();
        await using var command = await CommandAsync("SELECT patient_id FROM billing_link.patient_link_current WHERE tenant_id = @t", ct);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(PatientId.From(reader.GetGuid(0)));
        }

        return result;
    }

    /// <summary>対応の記録と組の中身を足す。返すのは対応の記録の ID。</summary>
    public async Task<Guid> InsertAsync(
        PatientId patient, Guid patientLinkId, InsuranceCombinationNumber number, Guid? replaces, IReadOnlyList<InsuranceCombinationMember> members, StaffId by, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await using (var command = await CommandAsync("""
            INSERT INTO billing_link.insurance_combination_link (id, tenant_id, patient_id, patient_link_id, combination_number, verification, replaces_link_id, recorded_by)
            VALUES (@id, @t, @p, @pl, @n, 'not_verified', @r, @by)
            """, ct))
        {
            command.Parameters.AddWithValue("id", id);
            command.Parameters.AddWithValue("p", patient.Value);
            command.Parameters.AddWithValue("pl", patientLinkId);
            command.Parameters.AddWithValue("n", number.Value);
            command.Parameters.Add(new NpgsqlParameter("r", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = replaces is { } r ? r : DBNull.Value });
            command.Parameters.AddWithValue("by", by.Value);
            await command.ExecuteNonQueryAsync(ct);
        }

        foreach (var member in members)
        {
            await using var command = await CommandAsync("""
                INSERT INTO billing_link.insurance_combination_member (tenant_id, link_id, patient_id, position, insurance_id, insurance_version_id)
                VALUES (@t, @l, @p, @pos, @i, @v)
                """, ct);
            command.Parameters.AddWithValue("l", id);
            command.Parameters.AddWithValue("p", patient.Value);
            command.Parameters.AddWithValue("pos", (short)member.Position);
            command.Parameters.AddWithValue("i", member.Insurance.Value);
            command.Parameters.AddWithValue("v", member.Version.Value);
            await command.ExecuteNonQueryAsync(ct);
        }

        return id;
    }

    /// <summary>対応を外した記録を足す。</summary>
    public async Task InsertRemovalAsync(PatientId patient, Guid linkId, string reason, StaffId by, CancellationToken ct)
    {
        await using var command = await CommandAsync("""
            INSERT INTO billing_link.insurance_combination_link_removal (tenant_id, link_id, patient_id, reason, removed_by)
            VALUES (@t, @l, @p, @reason, @by)
            """, ct);
        command.Parameters.AddWithValue("l", linkId);
        command.Parameters.AddWithValue("p", patient.Value);
        command.Parameters.AddWithValue("reason", reason);
        command.Parameters.AddWithValue("by", by.Value);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static InsuranceCombinationLinkRow ReadLink(NpgsqlDataReader reader)
    {
        var number = InsuranceCombinationNumber.TryParse(reader.GetString(2), out var n) ? n : throw new InvalidOperationException("対応の行の組合せ番号の形が誤っています。");
        return new InsuranceCombinationLinkRow(
            reader.GetGuid(0), PatientId.From(reader.GetGuid(1)), number, reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetGuid(4),
            reader.GetFieldValue<DateTimeOffset>(5), StaffId.From(reader.GetGuid(6)), [])
        {
            Replaced = reader.GetBoolean(7),
            Removed = reader.GetBoolean(8),
        };
    }

    private async Task<List<InsuranceCombinationLinkRow>> WithMembersAsync(List<InsuranceCombinationLinkRow> links, CancellationToken ct)
    {
        if (links.Count == 0)
        {
            return links;
        }

        var members = new Dictionary<Guid, List<InsuranceCombinationMember>>();
        await using (var command = await CommandAsync("""
            SELECT link_id, position, insurance_id, insurance_version_id FROM billing_link.insurance_combination_member
            WHERE tenant_id = @t AND link_id = ANY(@ids) ORDER BY link_id, position
            """, ct))
        {
            command.Parameters.AddWithValue("ids", links.Select(l => l.Id).ToArray());
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var linkId = reader.GetGuid(0);
                if (!members.TryGetValue(linkId, out var list))
                {
                    members[linkId] = list = [];
                }

                list.Add(new InsuranceCombinationMember(reader.GetInt16(1), InsuranceId.From(reader.GetGuid(2)), InsuranceVersionId.From(reader.GetGuid(3))));
            }
        }

        return [.. links.Select(l => l with { Members = members.TryGetValue(l.Id, out var list) ? list : [] })];
    }

    private async Task<NpgsqlCommand> CommandAsync(string sql, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        // CA2100 抑制の理由：sql の呼び出し元は、このクラスの定数・固定の文字列（補間は定数 LinkColumns だけ）。外からの入力は入らない。値は @t などのパラメータで渡す。
#pragma warning disable CA2100
        var command = new NpgsqlCommand(sql, (NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("t", Tenant.Value);
        return command;
    }
}
