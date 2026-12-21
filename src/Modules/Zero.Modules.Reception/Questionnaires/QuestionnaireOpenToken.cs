using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;

namespace Zero.Modules.Reception.Questionnaires;

/// <summary>
/// 問診の自動の読み直しの口を、人が開いた受付についてだけ受け付けるための印（docs/specs/questionnaire-intake.md 6.9、ADR-0032 の決定5）。
/// 中身は「医療機関・セッション・職員・患者・受付・口の種類・発行の時刻」で、Data Protection で暗号化と改ざん検知をした不透明な文字列。
/// Patients の印（BackgroundOpenToken）と同じ形だが、印は Reception の中に持ち、Patients の印を使わない。DB に何も足さない。
/// </summary>
internal sealed class QuestionnaireOpenToken(IDataProtectionProvider provider, ITenantContext tenant, ICurrentUser user, TimeProvider clock)
{
    public const string Purpose = "Zero.Reception.QuestionnaireOpenToken.v1";

    /// <summary>要求の見出しの名前（URL に入れない）。</summary>
    public const string Header = "X-Zero-Open-Token";

    private const string Kind = "questionnaire";

    private IDataProtector Protector => provider.CreateProtector(Purpose);

    public string Issue(Guid patient, Guid encounter)
    {
        var session = user.SessionId ?? throw new InvalidOperationException("セッションのない要求で印を作ろうとしました。");
        var staff = user.StaffId ?? throw new InvalidOperationException("職員でない利用者が印を作ろうとしました。");
        var payload = string.Join(
            '|',
            tenant.Required.Value.ToString("N"),
            session.ToString("N"),
            staff.Value.ToString("N"),
            patient.ToString("N"),
            encounter.ToString("N"),
            Kind,
            clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        return Protector.Protect(payload);
    }

    public bool IsValid(string? token, Guid patient, Guid encounter)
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
        if (parts.Length != 7 || !long.TryParse(parts[6], NumberStyles.None, CultureInfo.InvariantCulture, out var issued))
        {
            return false;
        }

        var age = clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(issued);
        return parts[0] == current.Value.ToString("N")
            && parts[1] == session.ToString("N")
            && parts[2] == staff.Value.ToString("N")
            && parts[3] == patient.ToString("N")
            && parts[4] == encounter.ToString("N")
            && parts[5] == Kind
            && age > TimeSpan.FromMinutes(-5)
            && age < SessionLimits.AbsoluteLifetime;
    }
}
