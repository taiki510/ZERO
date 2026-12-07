using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;

namespace Zero.Modules.Patients.Background;

/// <summary>
/// 自動の読み直しの口を、人が開いた患者についてだけ受け付けるための印（docs/specs/patient-background.md 7.1節。PR #403 のセキュリティのレビューの必須1）。
/// 中身は「医療機関・セッション・職員・患者・口の種類・発行の時刻」で、ASP.NET Core の Data Protection で暗号化と改ざん検知をした不透明な文字列。
/// 患者情報（氏名など）は入れない。DB に何も足さない。寿命はセッションの最長の寿命（ADR-0005）で、別の長さを持たせない。
/// </summary>
internal sealed class BackgroundOpenToken(IDataProtectionProvider provider, ITenantContext tenant, ICurrentUser user, TimeProvider clock)
{
    public const string Purpose = "Zero.Patients.BackgroundOpenToken.v1";

    /// <summary>要求の見出しの名前（URL に入れない。アクセスのログや履歴に残さないため）。</summary>
    public const string Header = "X-Zero-Open-Token";

    public const string Allergies = "allergies";
    public const string MedicalBackground = "medical-background";

    private IDataProtector Protector => provider.CreateProtector(Purpose);

    /// <summary>いまの医療機関・セッション・職員で、<paramref name="patient"/> の <paramref name="kind"/> の口の印を作る。</summary>
    public string Issue(PatientId patient, string kind)
    {
        var session = user.SessionId ?? throw new InvalidOperationException("セッションのない要求で印を作ろうとしました。");
        var staff = user.StaffId ?? throw new InvalidOperationException("職員でない利用者が印を作ろうとしました。");
        var payload = string.Join(
            '|',
            tenant.Required.Value.ToString("N"),
            session.ToString("N"),
            staff.Value.ToString("N"),
            patient.Value.ToString("N"),
            kind,
            clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        return Protector.Protect(payload);
    }

    /// <summary>印が、いまの医療機関・セッション・職員で、パスの患者 <paramref name="pathPatient"/> の <paramref name="kind"/> の口に発行したもので、寿命の内か。</summary>
    public bool IsValid(string? token, PatientId pathPatient, string kind)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 2000 || user.SessionId is not { } session || user.StaffId is not { } staff || tenant.Current is not { } current)
        {
            return false;
        }

        string payload;
        try
        {
            payload = Protector.Unprotect(token);
        }
        catch (CryptographicException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }

        var parts = payload.Split('|');
        if (parts.Length != 6 || !long.TryParse(parts[5], NumberStyles.None, CultureInfo.InvariantCulture, out var issued))
        {
            return false;
        }

        var age = clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(issued);
        return parts[0] == current.Value.ToString("N")
            && parts[1] == session.ToString("N")
            && parts[2] == staff.Value.ToString("N")
            && parts[3] == pathPatient.Value.ToString("N")
            && parts[4] == kind
            && age > TimeSpan.FromMinutes(-5)
            && age < SessionLimits.AbsoluteLifetime;
    }
}
