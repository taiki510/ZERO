using System.Text.Json;

namespace Zero.Modules.Access;

/// <summary>
/// 区分 Permission の設定の定義（tenant-settings.md 3.2・7.1）。1つの定義は1つの操作だけを変える。値は職種の集合（JSON の文字列の配列）。
/// 既定値と読めないときの値は、どちらも空（広げない。4.3 の4・5）。
/// 設定のモジュール（ADR-0014）ができるまで、値はこのモジュールの表（access.permission_setting）に置く（認証の設定 access.auth_setting と同じ扱い）。
/// </summary>
internal sealed class PermissionSettingDefinition(string key, Operation operation, params StaffRole[] candidateRoles)
{
    public string Key { get; } = key;

    /// <summary>この設定が広げる操作（書く操作）。</summary>
    public Operation Operation { get; } = operation;

    /// <summary>広げられる職種（表でその操作が「△」の職種に限る。起動時に確かめる）。</summary>
    public IReadOnlySet<StaffRole> CandidateRoles { get; } = candidateRoles.ToHashSet();
}

/// <summary>区分 Permission の設定の一覧と、値の検証（tenant-settings.md 6.1・7.1、T-F3・T-F4）。</summary>
internal static class PermissionSettings
{
    public const int ReasonMaxLength = 500;

    /// <summary>
    /// 申請の「求めた値」で、既定値に戻すことを表す JSON（staff-administration.md 5.9）。設定の表と変更の履歴では、既定値は列の NULL で表すが、
    /// 申請の列の NULL は「値のない申請」と見分けられず CHECK が拒む。直すのは <see cref="ToRequested"/>・<see cref="FromRequested"/> だけ。
    /// </summary>
    public const string DefaultValueJson = "null";

    public static string ToRequested(string? value) => value ?? DefaultValueJson;

    public static string? FromRequested(string requested) => requested == DefaultValueJson ? null : requested;

    public static readonly IReadOnlyList<PermissionSettingDefinition> All =
    [
        new("staff.patient_registration_roles", Operation.PatientRegister, StaffRole.Nurse),
        new("staff.delegated_entry.record", Operation.DelegatedEntryRecord, StaffRole.Nurse, StaffRole.Clerk),
        new("staff.delegated_entry.prescription", Operation.DelegatedEntryPrescription, StaffRole.Nurse, StaffRole.Clerk),
        new("staff.delegated_entry.lab_order", Operation.DelegatedEntryLabOrder, StaffRole.Nurse, StaffRole.Clerk),
        new("staff.delegated_entry.procedure", Operation.DelegatedEntryProcedure, StaffRole.Nurse, StaffRole.Clerk),
        new("staff.prescription_print_roles", Operation.PrescriptionPrint, StaffRole.Nurse),
    ];

    public static PermissionSettingDefinition? Find(string key) => All.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.Ordinal));

    public static PermissionSettingDefinition? ForOperation(Operation write) => All.FirstOrDefault(d => ReferenceEquals(d.Operation, write));

    /// <summary>
    /// 起動時の検査（tenant-settings.md 4.3 の3、6.1、T-F3）。違反があれば <see cref="InvalidOperationException"/>（アプリを起動しない）。
    /// <list type="bullet">
    /// <item>変える操作が、医師だけの操作でない。</item>
    /// <item>変える操作が表にあり、候補の職種がその行で「△」の職種に限られる。</item>
    /// <item>キーが <c>staff.</c> で始まり、重ならない。1つの操作を2つの定義が変えない。</item>
    /// </list>
    /// </summary>
    public static void EnsureSafe(IEnumerable<PermissionSettingDefinition> definitions)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var operations = new HashSet<Operation>();
        foreach (var definition in definitions)
        {
            if (PhysicianOnlyOperations.Contains(definition.Operation))
            {
                throw new InvalidOperationException($"設定 {definition.Key} が医師だけの操作 {definition.Operation.Id} を変えようとしています（REQ-701 の2）。");
            }

            if (PermissionTable.Find(definition.Operation) is not { IsView: false } found)
            {
                throw new InvalidOperationException($"設定 {definition.Key} の操作 {definition.Operation.Id} が REQ-701 の表の書く操作にありません。");
            }

            if (definition.CandidateRoles.Count == 0 || !definition.CandidateRoles.IsSubsetOf(found.Row.BySettingRoles))
            {
                throw new InvalidOperationException($"設定 {definition.Key} の候補の職種が、表で「△」の職種の外にあります。");
            }

            if (!definition.Key.StartsWith("staff.", StringComparison.Ordinal) || !keys.Add(definition.Key) || !operations.Add(definition.Operation))
            {
                throw new InvalidOperationException($"設定 {definition.Key} のキーが重なるか、このモジュールの先頭（staff.）で始まりません。");
            }
        }
    }

    /// <summary>
    /// 値を確かめる。受け付けるのは重ならない職種の名前の配列で、どの職種もその行で「△」（候補）か「○」（もともとできる。広げない）のもの。
    /// 医師だけの操作・候補外の職種・未知の名前・配列でない値は拒む。通れば広げる職種（候補だけ）を返す。
    /// </summary>
    public static bool TryValidate(PermissionSettingDefinition definition, JsonElement value, out IReadOnlySet<StaffRole> granted, out string? error)
    {
        granted = new HashSet<StaffRole>();
        error = null;
        if (value.ValueKind != JsonValueKind.Array)
        {
            error = "職種の名前の配列で指定してください。";
            return false;
        }

        var row = PermissionTable.Find(definition.Operation)!.Value.Row;
        var seen = new HashSet<StaffRole>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !StaffRoles.TryParse(item.GetString(), out var role))
            {
                error = "知らない職種が含まれています。";
                return false;
            }

            if (!seen.Add(role))
            {
                error = "同じ職種が重なっています。";
                return false;
            }

            if (!definition.CandidateRoles.Contains(role) && row.For(role) != Cell.Yes)
            {
                error = $"この設定で許せる職種は {string.Join("・", definition.CandidateRoles.Select(StaffRoles.Name))} だけです。";
                return false;
            }
        }

        granted = seen.Where(definition.CandidateRoles.Contains).ToHashSet();
        return true;
    }

    /// <summary>保存された値（JSON の文字列）を読む。いまの定義を通らない・読めない値は、読めないときの値（空。広げない）。</summary>
    public static IReadOnlySet<StaffRole>? ReadStored(PermissionSettingDefinition definition, string? json)
    {
        if (json is null)
        {
            return new HashSet<StaffRole>(); // 既定値（空）
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return TryValidate(definition, document.RootElement, out var granted, out _) ? granted : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// 操作ごとの認可の判断（tenant-settings.md 6.1 の順）。許すのはすべての段を通ったときだけ。
/// <list type="number">
/// <item>職種がなければ拒む（NFR-008 の3）。</item>
/// <item>医師だけの操作で、医師の職種がなければ拒んで終える。この段は設定を読まない。通っても許可の理由にはならない。</item>
/// <item>表（コードの定数）で決める。設定を読むのは、「○」の職種がなく、「△」の職種を持つときだけ。読めなければ広げない。</item>
/// <item>操作ごとの条件と患者単位の認可（口頭指示を出した医師本人だけが追認できる、など）は、その操作を作るチケット（M3）で足す。</item>
/// </list>
/// </summary>
internal static class OperationPolicy
{
    public delegate ValueTask<IReadOnlySet<StaffRole>> SettingReader(PermissionSettingDefinition definition, CancellationToken cancellationToken);

    public static async ValueTask<bool> IsAllowedAsync(Operation operation, IReadOnlySet<StaffRole> roles, SettingReader readSetting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentNullException.ThrowIfNull(readSetting);
        if (roles.Count == 0)
        {
            return false;
        }

        if (PhysicianOnlyOperations.Contains(operation) && !roles.Contains(StaffRole.Physician))
        {
            return false;
        }

        if (PermissionTable.Find(operation) is not { } found)
        {
            return false; // 表にない操作は誰にも許さない
        }

        var widenable = new List<StaffRole>();
        foreach (var role in roles)
        {
            switch (found.Row.For(role))
            {
                case Cell.Yes:
                case Cell.ViewOnly when found.IsView:
                    return true;
                case Cell.BySetting:
                    widenable.Add(role);
                    break;
            }
        }

        if (widenable.Count == 0 || PermissionSettings.ForOperation(found.Row.Write) is not { } definition)
        {
            return false;
        }

        var granted = await readSetting(definition, cancellationToken);
        return widenable.Any(granted.Contains);
    }

    /// <summary>
    /// 画面の出し分けに渡す権限の名前（設定を読まずに決まるもの）。画面の表示の補助にすぎず、サーバーは要求ごとに判断する（ADR-0005）。
    /// 「△」の操作は入れない（設定を読むと要求ごとに DB を引くため。拒むのはサーバー）。
    /// </summary>
    public static IReadOnlyList<string> StaticPermissions(IReadOnlySet<StaffRole> roles)
    {
        var names = new List<string>();
        foreach (var row in PermissionTable.Rows)
        {
            var cells = roles.Select(row.For).ToList();
            if (cells.Contains(Cell.Yes))
            {
                names.Add(row.Write.Id);
            }

            if (row.View is { } view && (cells.Contains(Cell.Yes) || cells.Contains(Cell.ViewOnly)))
            {
                names.Add(view.Id);
            }
        }

        if (roles.Contains(StaffRole.Admin))
        {
            names.Add(AccessModule.AdminPermission);
        }

        return names;
    }
}
