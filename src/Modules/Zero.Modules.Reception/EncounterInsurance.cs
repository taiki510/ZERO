using Zero.Modules.Patients;

namespace Zero.Modules.Reception;

/// <summary>受付の資格確認の結果（docs/specs/reception-insurance.md 5.3・5.4節）。</summary>
internal enum EligibilityOutcome
{
    /// <summary>確認できた（方法と保険がある）。</summary>
    Verified,

    /// <summary>確認できなかった（REQ-104 の1）。</summary>
    NotVerified,
}

/// <summary>受付の資格確認のまとめ（6.3節）。受付一覧と受付1件で同じ値を返す。</summary>
internal enum EncounterEligibilitySummary
{
    /// <summary>未記録。</summary>
    None,

    /// <summary>確認済み。</summary>
    Verified,

    /// <summary>確認できなかった（数える行に1つでもある）。</summary>
    NotVerified,

    /// <summary>選んだ保険のうち、まだ確かめていないものがある。</summary>
    Incomplete,
}

/// <summary>まとめを決めるための、資格確認の1行（受付の中の番号、結果、確かめた件、何についての確認か）。</summary>
internal sealed record EligibilityFact(int Sequence, EligibilityOutcome Outcome, Guid? InsuranceId, InsuranceKind TargetKind);

/// <summary>受付の保険の選択と資格確認の符号（DB の CHECK と同じ一覧。5.2・5.3節）。</summary>
internal static class EligibilityCodes
{
    public const string Verified = "verified";
    public const string NotVerified = "not_verified";
    public const string Medical = "medical";
    public const string PublicExpense = "public_expense";

    /// <summary>方法の符号（Patients の確かめの方法 <see cref="InsuranceVerificationMethod"/> と同じ5つ。insurance.md 4.3節）。</summary>
    public static readonly IReadOnlyDictionary<string, InsuranceVerificationMethod> Methods = new Dictionary<string, InsuranceVerificationMethod>(StringComparer.Ordinal)
    {
        ["online_qualification"] = InsuranceVerificationMethod.OnlineQualification,
        ["qualification_certificate"] = InsuranceVerificationMethod.QualificationCertificate,
        ["insurance_card"] = InsuranceVerificationMethod.InsuranceCard,
        ["recipient_certificate"] = InsuranceVerificationMethod.RecipientCertificate,
        ["other"] = InsuranceVerificationMethod.Other,
    };

    public const string MethodSqlList = "'online_qualification','qualification_certificate','insurance_card','recipient_certificate','other'";

    public static string Outcome(EligibilityOutcome outcome) => outcome == EligibilityOutcome.Verified ? Verified : NotVerified;

    public static bool TryParseOutcome(string? code, out EligibilityOutcome outcome)
    {
        (var ok, outcome) = code switch
        {
            Verified => (true, EligibilityOutcome.Verified),
            NotVerified => (true, EligibilityOutcome.NotVerified),
            _ => (false, default),
        };
        return ok;
    }

    public static EligibilityOutcome ParseOutcome(string code) =>
        TryParseOutcome(code, out var outcome) ? outcome : throw new InvalidOperationException("資格確認の結果の符号が一覧にありません。");

    public static string Kind(InsuranceKind kind) => kind == InsuranceKind.Medical ? Medical : PublicExpense;

    public static bool TryParseKind(string? code, out InsuranceKind kind)
    {
        (var ok, kind) = code switch
        {
            Medical => (true, InsuranceKind.Medical),
            PublicExpense => (true, InsuranceKind.PublicExpense),
            _ => (false, default),
        };
        return ok;
    }

    public static InsuranceKind ParseKind(string code) => TryParseKind(code, out var kind) ? kind : throw new InvalidOperationException("保険の種類の符号が一覧にありません。");

    public static string Summary(EncounterEligibilitySummary summary) => summary switch
    {
        EncounterEligibilitySummary.None => "none",
        EncounterEligibilitySummary.Verified => "verified",
        EncounterEligibilitySummary.NotVerified => "not_verified",
        EncounterEligibilitySummary.Incomplete => "incomplete",
        _ => throw new ArgumentOutOfRangeException(nameof(summary), summary, null),
    };

    public static string Validity(InsuranceValidityStatus status) => status switch
    {
        InsuranceValidityStatus.Within => "within",
        InsuranceValidityStatus.NotYetValid => "not_yet_valid",
        InsuranceValidityStatus.Expired => "expired",
        InsuranceValidityStatus.Unspecified => "unspecified",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };
}

/// <summary>
/// 受付の資格確認のまとめの規則（reception-insurance.md 6.3節）。受付一覧・受付1件・書き込みの応答のすべてがここだけを使う。
/// Reception の表（資格確認の行と今の選択の件）だけで決め、Patients を呼ばない。
/// </summary>
internal static class EligibilitySummaryRule
{
    /// <param name="checks">受付の資格確認の行（順は問わない。番号で並べる）。</param>
    /// <param name="selected">受付の今の選択の件（選択がない・空の組なら空か null）。</param>
    public static EncounterEligibilitySummary Decide(IReadOnlyCollection<EligibilityFact> checks, IReadOnlyCollection<Guid>? selected)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var hasSelection = selected is { Count: > 0 };
        var chosen = hasSelection ? selected!.ToHashSet() : [];
        bool Counts(Guid insurance) => !hasSelection || chosen.Contains(insurance);

        // 2. 保険を指す行は、件ごとに最も後の行だけ。
        var latestByInsurance = checks.Where(c => c.InsuranceId is not null)
            .GroupBy(c => c.InsuranceId!.Value)
            .Select(g => g.MaxBy(c => c.Sequence)!)
            .ToList();

        // 3. 保険を指さない行は、種類ごとに最も後の行だけ。それより後に、同じ種類の、数える件を指す行があれば解けたとして捨てる。
        var unresolved = checks.Where(c => c.InsuranceId is null)
            .GroupBy(c => c.TargetKind)
            .Select(g => g.MaxBy(c => c.Sequence)!)
            .Where(u => !checks.Any(c => c.InsuranceId is { } id && c.TargetKind == u.TargetKind && c.Sequence > u.Sequence && Counts(id)))
            .ToList();

        var counted = latestByInsurance.Where(c => Counts(c.InsuranceId!.Value)).Concat(unresolved).ToList();
        if (counted.Any(c => c.Outcome == EligibilityOutcome.NotVerified))
        {
            return EncounterEligibilitySummary.NotVerified;
        }

        if (!hasSelection)
        {
            return counted.Count == 0 ? EncounterEligibilitySummary.None : EncounterEligibilitySummary.Verified;
        }

        // 4. 選択あり：選んだ件のすべてに確認済みの行があれば確認済み。数える行がなければ未記録。それ以外は確認が済んでいない保険がある。
        var verified = latestByInsurance.Where(c => c.Outcome == EligibilityOutcome.Verified).Select(c => c.InsuranceId!.Value).ToHashSet();
        if (chosen.All(verified.Contains))
        {
            return EncounterEligibilitySummary.Verified;
        }

        return counted.Count == 0 ? EncounterEligibilitySummary.None : EncounterEligibilitySummary.Incomplete;
    }
}
