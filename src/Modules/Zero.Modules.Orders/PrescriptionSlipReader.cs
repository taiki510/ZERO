using System.Globalization;
using System.Text;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Orders;

/// <summary>受付で選んだ保険の、処方箋に刷るときの状態（docs/specs/prescription-slips.md 3.9・8.1）。</summary>
/// <param name="State">8.1 の insurance.state の符号。</param>
/// <param name="Blocker">刷れないときの理由の符号（刷れるなら null）。</param>
internal sealed record SlipInsuranceChoice(
    string State, string? Blocker, int Sequence, SlipInsuranceText? Text, string? Relationship, Guid? Main, Guid? PublicExpense1, Guid? PublicExpense2,
    IReadOnlyList<InsuranceValidityPeriod> Periods)
{
    public static SlipInsuranceChoice Unusable(string state, string blocker, int sequence, Guid? main = null, Guid? first = null, Guid? second = null) =>
        new(state, blocker, sequence, null, null, main, first, second, []);

    public bool OutOfPeriodOn(DateOnly date) => Periods.Any(p => PrescriptionSlipReader.IsOutOfPeriod(p, date));
}

/// <summary>1つの受付の処方箋を刷るときに共通の材料（患者・医療機関・保険・設定・今日）。</summary>
internal sealed record SlipContext(
    PatientId Patient, int DemographicsVersion, PatientDemographics Demographics, string PatientNumber, FacilityProfile? Facility, SlipInsuranceChoice Insurance,
    string SignatureMode, DateOnly Today);

/// <summary>処方の1つの確定版の中身（行とマスタ）。</summary>
internal sealed record SlipVersionContent(VersionRow Version, string Dispensing, IReadOnlyList<SlipLineInput> Lines);

/// <summary>
/// 処方箋の中身の材料を読んで、<see cref="PrescriptionSlipComposer"/> に渡す（6・7.1 の手順5〜8・8.1）。発行・刷る前の見本・止める判定は、どれもここを通る。
/// 読むのは公開の口だけ（患者・保険は Patients、選択は Reception、医療機関の情報と職員は Access）。
/// </summary>
internal sealed class PrescriptionSlipReader(
    PrescriptionStore store, IPatientDirectory patients, IPatientInsuranceDirectory insurance, IEncounterInsuranceSelectionReader selections,
    IFacilityProfileDirectory facilities, OrdersSettingStore settings, PrescriptionSlipStore slips)
{
    /// <summary>選べる公費の数（様式の欄は第1公費・第2公費だけ。3.9）。</summary>
    private const int MaxPublicExpenses = 2;

    public static bool IsOutOfPeriod(InsuranceValidityPeriod period, DateOnly date) =>
        InsuranceValidity.On(period, date) is InsuranceValidityStatus.NotYetValid or InsuranceValidityStatus.Expired;

    public async Task<SlipContext> ContextAsync(PatientId patient, EncounterId encounter, CancellationToken ct)
    {
        var version = await patients.GetCurrentDemographicsVersionAsync(patient, ct) ?? throw new InvalidOperationException("処方の患者が見えません。");
        var demographics = await patients.GetDemographicsAsync(patient, version, ct) ?? throw new InvalidOperationException("処方の患者の基本情報が見えません。");
        var banner = (await patients.GetBannersAsync([patient], ct)).TryGetValue(patient, out var b) ? b : throw new InvalidOperationException("処方の患者が見えません。");
        return new SlipContext(patient, version, demographics, banner.PatientNumber.ToString(), await facilities.GetCurrentAsync(ct), await InsuranceAsync(patient, encounter, ct),
            await settings.ReadSignatureModeAsync(ct), await slips.TodayAsync(ct));
    }

    /// <summary>
    /// 受付の保険の選択を読み、患者と組で確かめる（3.9）。別の患者の版は「その患者の版でない」として番号を読まずに止める（番号を返さない）。
    /// </summary>
    private async Task<SlipInsuranceChoice> InsuranceAsync(PatientId patient, EncounterId encounter, CancellationToken ct)
    {
        if (await selections.GetCurrentAsync(encounter, ct) is not { } selection)
        {
            return SlipInsuranceChoice.Unusable("not-selected", SlipBlockers.InsuranceNotSelected, 0);
        }

        if (selection.Members.Count == 0)
        {
            return new SlipInsuranceChoice("no-insurance", null, selection.Sequence, null, null, null, null, null, []);
        }

        var members = selection.Members.OrderBy(m => m.Position).ToList();
        var main = members.Where(m => m.Kind == InsuranceKind.Medical).Select(m => (InsuranceVersionId?)m.VersionId).SingleOrDefault();
        var publics = members.Where(m => m.Kind == InsuranceKind.PublicExpense).Select(m => m.VersionId).ToList();
        SlipInsuranceChoice Stop(string state, string blocker) => SlipInsuranceChoice.Unusable(state, blocker, selection.Sequence, main?.Value,
            publics.Count > 0 ? publics[0].Value : null, publics.Count > 1 ? publics[1].Value : null);

        var ids = members.Select(m => m.VersionId).ToList();
        var checks = await insurance.CheckVersionsAsync(patient, ids, ct);
        if (ids.Any(id => !checks.ContainsKey(id)))
        {
            return Stop("patient-mismatch", SlipBlockers.InsurancePatientMismatch);
        }

        if (ids.Any(id => !checks[id].IsCurrent || checks[id].InsuranceRetracted))
        {
            return Stop("stale", SlipBlockers.InsuranceStale);
        }

        if (publics.Count > MaxPublicExpenses)
        {
            return Stop("too-many-public-expenses", SlipBlockers.TooManyPublicExpenses);
        }

        var versions = new List<PatientInsuranceVersion>();
        foreach (var id in ids)
        {
            versions.Add(await insurance.GetVersionAsync(patient, id, ct) ?? throw new InvalidOperationException("確かめた保険の版が見えません。"));
        }

        var medical = versions.SingleOrDefault(v => v.Kind == InsuranceKind.Medical);
        var text = new SlipInsuranceText(
            medical is null ? null : new SlipMainInsuranceText(medical.InsurerNumber!.Value.Value, medical.InsuredSymbol, medical.InsuredNumber, medical.InsuredBranch),
            versions.Where(v => v.Kind == InsuranceKind.PublicExpense).Select(v => new SlipPublicExpenseText(v.PayerNumber!.Value.Value, v.RecipientNumber?.Value)).ToList());
        var relationship = medical?.InsuredRelationship switch
        {
            InsuredRelationship.Insured => "insured",
            InsuredRelationship.Dependent => "dependent",
            _ => null,
        };
        return new SlipInsuranceChoice("ok", null, selection.Sequence, text, relationship, main?.Value, publics.Count > 0 ? publics[0].Value : null,
            publics.Count > 1 ? publics[1].Value : null, versions.Select(v => v.ValidityPeriod).ToList());
    }

    /// <summary>発行に使った保険の版が、交付年月日に有効期間の外だったか（送り直しの応答でも同じ答えになる）。</summary>
    public async Task<bool> OutOfPeriodAsync(SlipRow slip, CancellationToken ct)
    {
        foreach (var id in InsuranceIdsOf(slip))
        {
            if (await insurance.GetVersionAsync(PatientId.From(slip.PatientId), id, ct) is { } version && IsOutOfPeriod(version.ValidityPeriod, slip.SlipDate))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>刷った後に、受付で選んだ保険が変わったか、刷った保険の版が直された・取り消されたか（8.1 の insuranceChangedSincePrint）。発行の ID の集まりを返す。</summary>
    public async Task<HashSet<Guid>> InsuranceChangedAsync(PatientId patient, SlipInsuranceChoice now, IReadOnlyCollection<SlipRow> rows, CancellationToken ct)
    {
        var ids = rows.SelectMany(InsuranceIdsOf).Distinct().ToList();
        var checks = ids.Count == 0 ? new Dictionary<InsuranceVersionId, InsuranceVersionCheck>() : await insurance.CheckVersionsAsync(patient, ids, ct);
        return rows.Where(s =>
                (s.MainInsuranceVersionId, s.PublicExpense1VersionId, s.PublicExpense2VersionId) != (now.Main, now.PublicExpense1, now.PublicExpense2)
                || InsuranceIdsOf(s).Any(id => !checks.TryGetValue(id, out var c) || !c.IsCurrent || c.InsuranceRetracted))
            .Select(s => s.Id).ToHashSet();
    }

    private static IEnumerable<InsuranceVersionId> InsuranceIdsOf(SlipRow slip) =>
        new[] { slip.MainInsuranceVersionId, slip.PublicExpense1VersionId, slip.PublicExpense2VersionId }.OfType<Guid>().Select(InsuranceVersionId.From);

    /// <summary>確定版の行を、その行が指すマスタの版の薬・用法と合わせて読む。</summary>
    public Task<Dictionary<Guid, SlipVersionContent>> ContentsAsync(IReadOnlyCollection<VersionRow> versions, CancellationToken ct) =>
        ContentsOfAsync(store, versions, ct);

    /// <summary><see cref="ContentsAsync"/> の中身。処方箋を刷らない読み（文書に写す文。<see cref="QuotableOrders"/>）も同じものを使う。</summary>
    internal static async Task<Dictionary<Guid, SlipVersionContent>> ContentsOfAsync(PrescriptionStore store, IReadOnlyCollection<VersionRow> versions, CancellationToken ct)
    {
        var contents = (await store.ContentsAsync(versions.Select(v => v.ContentId).ToList(), ct)).ToDictionary(c => c.Id);
        var lines = await store.LinesAsync(versions.Select(v => v.ContentId).ToList(), ct);
        var masters = await MasterIndex.LoadAsync(store, lines.Values.SelectMany(l => l), ct);
        return versions.ToDictionary(v => v.Id, v => new SlipVersionContent(v, contents[v.ContentId].Dispensing, lines[v.ContentId].Select(l => LineOf(l, masters)).ToList()));
    }

    private static SlipLineInput LineOf(LineRow line, MasterIndex masters)
    {
        var drug = masters.Drug(line.DrugReleaseId, line.DrugCode) ?? throw new InvalidOperationException("処方の行の薬がマスタにありません。");
        var usage = masters.Usage(line.UsageReleaseId, line.UsageCode) ?? throw new InvalidOperationException("処方の行の用法がマスタにありません。");
        return new SlipLineInput(line.LineNo, line.DrugName, drug.Route, MasterIndex.DoseOf(line), line.DoseUnitDecimals ?? 0, drug.Unit(line.DoseUnit)?.Label ?? line.DoseUnit ?? string.Empty,
            MasterIndex.TotalOf(line), drug.TotalUnit(line.TotalUnit)?.Label ?? line.TotalUnit ?? string.Empty, usage.Name, usage.TimesPerDay, line.DurationKind ?? string.Empty,
            line.DurationValue ?? 0, line.Note);
    }

    /// <summary>
    /// 今刷るとしたときの中身と、刷れない理由（7.1 の手順5）。<paramref name="last"/> はその処方の最後の発行（なければ null）。
    /// <paramref name="cause"/> は再発行の区分（刷る前の見本で、同じ版なら決まっていないので null）。
    /// </summary>
    public static SlipDraft Draft(SlipContext context, SlipVersionContent content, SlipRow? last, string? cause, string? prescriberName)
    {
        var newVersion = last is not null && last.VersionNumber < content.Version.VersionNumber;
        // 交付年月日（3.7）：最初の発行と訂正の後の版は今日。同じ版の再発行は前の紙の日のまま（使用期間を延ばさない）。
        var date = last is null || newVersion ? context.Today : last.SlipDate;
        var facility = context.Facility is { } f
            ? new SlipFacilityText(f.Name, f.Address, f.Phone, f.PrefectureCode.Value, FacilityProfile.MedicalScoreTableCode, f.InstitutionCode.Value)
            : null;
        var draft = PrescriptionSlipComposer.Compose(new SlipInput(
            (last?.IssueNumber ?? 0) + 1, date,
            last is null ? null : new SlipReissueInput(newVersion ? ReissueCauses.Correction : cause, newVersion, PrescriptionSlipComposer.LabelOf(last.Id, last.IssueNumber)),
            new SlipPatientInput(context.PatientNumber, context.Demographics.Name, context.Demographics.BirthDate, SexCode(context.Demographics.Sex), context.Insurance.Relationship),
            context.Insurance.Text, facility,
            new SlipPrescriberText(context.SignatureMode == SignatureModes.Signature ? null : prescriberName, context.SignatureMode),
            content.Lines, []));
        var blockers = draft.Blockers.ToList();
        if (facility is null)
        {
            blockers.Add(new SlipBlocker(SlipBlockers.FacilityMissing));
        }

        if (context.Insurance.Blocker is { } reason)
        {
            blockers.Add(new SlipBlocker(reason));
        }

        return draft with { Blockers = blockers };
    }

    private static string SexCode(Sex sex) => sex switch
    {
        Sex.Male => "male",
        Sex.Female => "female",
        Sex.Other => "other",
        Sex.Unknown => "unknown",
        _ => throw new ArgumentOutOfRangeException(nameof(sex), sex, null),
    };
}

/// <summary>再発行の区分（7.2。DB の CHECK と同じ一覧）。</summary>
internal static class ReissueCauses
{
    public const string Correction = "correction";
    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [Correction, "print_failed", "damaged", "lost", Other];
}

/// <summary>医師の氏名の刷り方（3.11。押印の枠か、手書きの署名の空き）。</summary>
internal static class SignatureModes
{
    public const string Seal = "seal";
    public const string Signature = "signature";

    public static readonly IReadOnlyList<string> All = [Seal, Signature];
}

/// <summary>
/// 理由・補足の文字の決まり（再発行の理由・始末の補足・出さないの記録の補足。5節）。API の境界と書き出しの取り込みが同じ関数を使う。
/// </summary>
internal static class SlipText
{
    /// <summary>理由・補足の長さの上限（DB の CHECK と同じ数え方。Unicode のスカラー値）。</summary>
    public const int MaxLength = 200;

    /// <summary>前後の空白とみなす文字（DB の CHECK と同じ。改行などの制御文字は、除く前に <see cref="HasForbiddenCharacters"/> が拒む）。</summary>
    private static readonly char[] Blank = [' ', '\t', '\n', '\r', '\f', '\v', '　'];

    public static string Trim(string text) => text.Trim(Blank);

    /// <summary>前後の空白を除いた値として保存できるか（1〜200字、制御文字・書式の文字なし）。</summary>
    public static bool IsValid(string text) =>
        !HasForbiddenCharacters(text) && Trim(text) is { Length: > 0 } trimmed && trimmed.EnumerateRunes().Count() <= MaxLength;

    /// <summary>
    /// 制御文字（Cc。改行を含む）・書式の文字（Cf。文字の並びを逆にする印など）・対になっていないサロゲートを含むか。
    /// Access の <c>FacilityProfileRules.HasForbiddenCharacters</c> と同じ決まり（モジュールの中身は他のモジュールから使わない決まりなので、ここに持つ）。
    /// </summary>
    public static bool HasForbiddenCharacters(string text)
    {
        for (var i = 0; i < text.Length;)
        {
            if (!Rune.TryGetRuneAt(text, i, out var rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format)
            {
                return true;
            }

            i += rune.Utf16SequenceLength;
        }

        return false;
    }
}
