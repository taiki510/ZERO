namespace Zero.Modules.Access;

/// <summary>
/// 職員の職種（REQ-701）。一人が複数を持てる（REQ-701 の4）。管理者は REQ-701 の表の列になく、診療の操作を持たない
/// （医療機関の管理の操作だけを持つ。確認事項 Q-17）。保存と API の名前は <see cref="StaffRoles"/>。
/// </summary>
public enum StaffRole
{
    Physician,
    Nurse,
    Dietitian,
    Clerk,
    Admin,
}

/// <summary>職種の保存・API での名前と、その変換。名前の一覧は DB の CHECK 制約（移行の SQL）と同じ。</summary>
internal static class StaffRoles
{
    public static readonly IReadOnlyList<StaffRole> All = Enum.GetValues<StaffRole>();

    public static string Name(StaffRole role) => role switch
    {
        StaffRole.Physician => "physician",
        StaffRole.Nurse => "nurse",
        StaffRole.Dietitian => "dietitian",
        StaffRole.Clerk => "clerk",
        StaffRole.Admin => "admin",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    };

    public static bool TryParse(string? name, out StaffRole role)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(Name(candidate), name, StringComparison.Ordinal))
            {
                role = candidate;
                return true;
            }
        }

        role = default;
        return false;
    }

    /// <summary>保存する形：名前を並べ替えた配列（同じ組み合わせは同じ値になる）。</summary>
    public static string[] ToStored(IEnumerable<StaffRole> roles) =>
        roles.Distinct().Select(Name).Order(StringComparer.Ordinal).ToArray();

    /// <summary>保存された名前を読む。知らない名前は捨てる（権限を広げる側に倒さない。DB の CHECK で入らない）。</summary>
    public static IReadOnlySet<StaffRole> FromStored(IEnumerable<string>? names)
    {
        var result = new HashSet<StaffRole>();
        foreach (var name in names ?? [])
        {
            if (TryParse(name, out var role))
            {
                result.Add(role);
            }
        }

        return result;
    }

    /// <summary>DB の CHECK 制約に書く名前の配列の式。</summary>
    public static string SqlArray => "ARRAY[" + string.Join(", ", All.Select(r => $"'{Name(r)}'")) + "]::text[]";
}
