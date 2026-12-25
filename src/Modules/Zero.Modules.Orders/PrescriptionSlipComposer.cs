using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using Zero.Kernel.Printing;

namespace Zero.Modules.Orders;

// 処方箋の印字の写しと、それを作る規則（docs/specs/prescription-slips.md 6節・17.7、ADR-0056、#541）。DB も時計も読まない。

/// <summary>写し（orders.prescription_slip.content。6.8）。値は文字列か整数か null だけ（量を JSON の数にしない）。</summary>
internal sealed record SlipDocument(
    int Schema, string FormEdition, string SlipLabel, int IssueNumber, SlipReissueText? Reissue, string SlipDate, string SlipDateText, SlipPatientText Patient,
    SlipInsuranceText? Insurance, SlipFacilityText Facility, SlipPrescriberText Prescriber, IReadOnlyList<SlipPage> Pages, IReadOnlyList<string> Remarks);

/// <summary>再発行の見出しと備考の文（6.6）。Cause は、刷る前の見本で区分がまだ決まっていないとき（同じ版の再発行）だけ null。</summary>
internal sealed record SlipReissueText(string? Cause, string Headline, string Remark);

internal sealed record SlipPatientText(string PatientNumber, string Name, string BirthDateText, string AgeText, string Sex, string? Relationship);

internal sealed record SlipInsuranceText(SlipMainInsuranceText? Main, IReadOnlyList<SlipPublicExpenseText> PublicExpenses);

internal sealed record SlipMainInsuranceText(string InsurerNumber, string? Symbol, string? Number, string? Branch);

internal sealed record SlipPublicExpenseText(string PayerNumber, string? RecipientNumber);

internal sealed record SlipFacilityText(string Name, string Address, string? Phone, string PrefectureCode, string ScoreTableCode, string InstitutionCode);

internal sealed record SlipPrescriberText(string? Name, string SignatureMode);

internal sealed record SlipPage(int PageNumber, int PageCount, IReadOnlyList<SlipLineText> Lines);

internal sealed record SlipLineText(int LineNo, string DrugName, string QuantityLabel, string QuantityText, string DirectionsText, string? NoteText);

/// <summary>印刷を止める理由（符号と、行ごとの理由なら行の番号。7.1 の手順5・8.1）。</summary>
internal sealed record SlipBlocker(string Code, int? LineNo = null);

/// <summary>印刷を止める理由の符号（7.1 の手順4・5）。</summary>
internal static class SlipBlockers
{
    public const string OnceNotConvertible = "once-not-convertible";
    public const string AsNeededRequiresOnce = "as-needed-requires-once";
    public const string AsNeededRequiresTimes = "as-needed-requires-times";
    public const string LineTooLong = "line-too-long-for-slip";
    public const string FrameTooLong = "slip-frame-too-long";

    /// <summary>ページが <see cref="PrescriptionSlipComposer.MaxPages"/> を超える（DB の page_count の上限。長い行の多い処方）。</summary>
    public const string TooManyPages = "too-many-pages-for-slip";

    /// <summary>
    /// 刷る値に、制御文字・書式の文字（文字の並びを逆にする印など）がある。補足は処方の保存でこれらを拒んでいないので、紙の字が入れ替わって読める処方箋を刷らない。
    /// 取り込みが拒む写し（13節）を、発行で作らないためでもある。
    /// </summary>
    public const string TextNotPrintable = "text-not-printable";

    public const string FacilityMissing = "facility-profile-missing";
    public const string InsuranceNotSelected = "insurance-not-selected";
    public const string InsuranceStale = "insurance-selection-stale";
    public const string InsurancePatientMismatch = "insurance-patient-mismatch";
    public const string TooManyPublicExpenses = "insurance-too-many-public-expenses";
}

/// <summary>処方の1行（呼ぶ側が、版の行とその行が指すマスタの版から読んで渡す）。</summary>
/// <param name="TimesPerDay">用法の1日の回数。頓用は null。</param>
internal sealed record SlipLineInput(
    int LineNo, string DrugName, string Route, LineDose? Dose, int DoseDecimals, string DoseUnitLabel, TotalQuantity? Total, string TotalUnitLabel,
    string UsageName, int? TimesPerDay, string DurationKind, int DurationValue, string Note);

/// <summary>患者の欄に要る値（基本情報の今の版）。</summary>
internal sealed record SlipPatientInput(string PatientNumber, string Name, DateOnly BirthDate, string Sex, string? Relationship);

/// <summary>再発行の種類（6.6）。PreviousLabel は直前の発行の番号（紙の欄外に刷った値）。</summary>
internal sealed record SlipReissueInput(string? Cause, bool NewVersion, string PreviousLabel);

/// <summary>窓に出す中身の全体（8.1 の preview）。写し（6.8）のうち、発行で決まる項目を除いたもの。</summary>
internal sealed record SlipPreview(
    SlipPatientText Patient, SlipInsuranceText? Insurance, SlipFacilityText? Facility, SlipPrescriberText Prescriber, string SlipDate, string SlipDateText,
    IReadOnlyList<SlipPage> Pages, IReadOnlyList<string> Remarks, SlipReissueText? Reissue);

/// <summary>要約値を作る値（8.1 の previewDigest）。見本の全体と、窓に出す2つの知らせ。</summary>
internal sealed record SlipPreviewDigestInput(SlipPreview Preview, bool UsePeriodElapsed, bool InsuranceOutOfPeriod);

/// <summary>1枚の処方箋の中身の材料。<see cref="Facility"/> が null なら刷れない（刷る前の見本は作れる範囲で作る）。</summary>
internal sealed record SlipInput(
    int IssueNumber, DateOnly SlipDate, SlipReissueInput? Reissue, SlipPatientInput Patient, SlipInsuranceText? Insurance, SlipFacilityText? Facility,
    SlipPrescriberText Prescriber, IReadOnlyList<SlipLineInput> Lines, IReadOnlyList<string> Remarks);

/// <summary>組み立てた中身（刷る前の見本。発行で決まる発行の番号だけがない。8.1 の preview）と、紙に収まらない・量が書けない理由。</summary>
internal sealed record SlipDraft(
    SlipReissueText? Reissue, string SlipDate, string SlipDateText, SlipPatientText Patient, SlipInsuranceText? Insurance, SlipFacilityText? Facility,
    SlipPrescriberText Prescriber, IReadOnlyList<SlipPage> Pages, IReadOnlyList<string> Remarks, IReadOnlyList<SlipBlocker> Blockers)
{
    public SlipPreview Preview => new(Patient, Insurance, Facility, Prescriber, SlipDate, SlipDateText, Pages, Remarks, Reissue);

    /// <summary>交付年月日。</summary>
    public DateOnly SlipDay => DateOnly.ParseExact(SlipDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// 窓で見た中身と刷る中身が同じことを照らす要約値（7.1 の手順6・8.1、#996）。見本を返すときと発行のときに、同じこの関数で作る。
    /// 再発行の区分は、見本ではまだ決まっていないので（17.4）除く。写しや監査には残さない。
    /// </summary>
    public string Digest(DateOnly today, bool insuranceOutOfPeriod) => SlipDocumentJson.Digest(SlipDocumentJson.Serialize(new SlipPreviewDigestInput(
        Preview with { Reissue = Reissue is { } r ? r with { Cause = null } : null }, PrescriptionSlipComposer.UsePeriodElapsed(SlipDay, today), insuranceOutOfPeriod)));

    /// <summary>発行の写し。止める理由があるときは作れない（値の抜けた写しを残さない）。</summary>
    public SlipDocument ToDocument(Guid slipId, int issueNumber) => Blockers.Count == 0 && Facility is { } facility
        ? new SlipDocument(PrescriptionSlipComposer.Schema, PrescriptionSlipComposer.FormEdition, PrescriptionSlipComposer.LabelOf(slipId, issueNumber), issueNumber,
            Reissue, SlipDate, SlipDateText, Patient, Insurance, facility, Prescriber, Pages, Remarks)
        : throw new InvalidOperationException("印刷を止める理由のある処方箋の写しは作れません。");
}

/// <summary>
/// 処方箋の印字の規則（6節）。量は <see cref="DoseRules"/> の結果だけを使い、自分で計算しない。換算できないときは値を作らず、止める理由を返す。
/// 刷る前の見本（8.1）・発行の写し（7.1）・止める判定は、どれもこの1つを使う。
/// </summary>
internal static class PrescriptionSlipComposer
{
    public const int Schema = 1;

    /// <summary>様式の版（5.4 の form_edition。様式が変わったら足す）。</summary>
    public const string FormEdition = "2026-06-01";

    /// <summary>処方箋の使用期間（交付の日を含めて4日。法令の原則で、医療機関の設定にしない。3.7）。</summary>
    private const int UsePeriodDays = 4;

    // 17.7：処方の欄の段の数と、1段に入る全角の字の数。
    public const int SlipRowsPerPage = 15;
    public const int SlipDrugNameCharsPerRow = 22;
    public const int SlipQuantityCharsPerRow = 15;
    public const int SlipTextCharsPerRow = 32;
    public const int SlipFacilityCharsPerRow = 15;
    public const int SlipPatientNameCharsPerRow = 10;
    public const int SlipRemarksCharsPerRow = 32;
    public const int SlipNumberCharsPerRow = 10;
    public const int SlipBirthCharsPerRow = 15;
    public const int SlipPhoneCharsPerRow = 10;
    public const int SlipPrescriberCharsPerRow = 11;
    public const int SlipSecondPublicCharsPerRow = 32;

    /// <summary>1つの発行のページの数の上限（DB の page_count の CHECK と同じ）。</summary>
    public const int MaxPages = 20;

    /// <summary>備考（remarks）の件数と1件の長さの上限（6.8・17.7）。</summary>
    public const int MaxRemarks = 3;

    public const int MaxRemarkLength = 64;

    /// <summary>用法と量・日数の区切り（全角の空白）。</summary>
    private const string Gap = "　";

    private const string VariesByTimingWords = "時点ごとに異なる";

    private const string VariesByTimingText = VariesByTimingWords + "（用法及び用量の欄）";

    /// <summary>
    /// 元号の始まりの日（新しい順。Orders の中の1つの表）。明治は太陽暦になった日（明治6年1月1日）から使い、それより前の日は西暦だけで書く。
    /// </summary>
    private static readonly (string Name, DateOnly From, int FirstYear)[] Eras =
    [
        ("令和", new DateOnly(2019, 5, 1), 2019),
        ("平成", new DateOnly(1989, 1, 8), 1989),
        ("昭和", new DateOnly(1926, 12, 25), 1926),
        ("大正", new DateOnly(1912, 7, 30), 1912),
        ("明治", new DateOnly(1873, 1, 1), 1868),
    ];

    /// <summary>和暦の日付（「令和8年12月17日」。1年は「元年」）。</summary>
    public static string JapaneseDate(DateOnly date)
    {
        foreach (var (name, from, firstYear) in Eras)
        {
            if (date >= from)
            {
                var year = date.Year - firstYear + 1;
                return string.Create(CultureInfo.InvariantCulture, $"{name}{(year == 1 ? "元" : year.ToString(CultureInfo.InvariantCulture))}年{date.Month}月{date.Day}日");
            }
        }

        return string.Create(CultureInfo.InvariantCulture, $"{date.Year}年{date.Month}月{date.Day}日");
    }

    /// <summary>API・写しの日付（yyyy-MM-dd）。</summary>
    public static string IsoDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>生年月日（和暦と西暦の併記。「昭和33年4月5日（1958年）」）。</summary>
    public static string BirthDateText(DateOnly date) => string.Create(CultureInfo.InvariantCulture, $"{JapaneseDate(date)}（{date.Year}年）");

    /// <summary>交付年月日の時点の満年齢（誕生日の当日に1つ増える。2月29日生まれは、平年では3月1日に増える）。</summary>
    public static int AgeOn(DateOnly birthDate, DateOnly date) =>
        date.Year - birthDate.Year - ((date.Month, date.Day).CompareTo((birthDate.Month, birthDate.Day)) < 0 ? 1 : 0);

    /// <summary>使用期間の最後の日。</summary>
    public static DateOnly UsePeriodLastDate(DateOnly slipDate) => slipDate.AddDays(UsePeriodDays - 1);

    /// <summary><paramref name="on"/> の日に刷ると、使用期間を過ぎているか（3.7）。発行の前の知らせ（8.1）と発行の応答（7.1）が同じこの関数を使う。</summary>
    public static bool UsePeriodElapsed(DateOnly slipDate, DateOnly on) => on > UsePeriodLastDate(slipDate);

    /// <summary>欄外の発行の番号（6.6。発行の ID の先頭8文字と第N回）。</summary>
    public static string LabelOf(Guid slipId, int issueNumber) =>
        string.Create(CultureInfo.InvariantCulture, $"{slipId.ToString("N")[..8].ToUpperInvariant()}-{issueNumber}");

    /// <summary>刷る中身を組み立てる。</summary>
    public static SlipDraft Compose(SlipInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Remarks.Count > MaxRemarks || input.Remarks.Any(r => r.Length > MaxRemarkLength))
        {
            throw new ArgumentException("備考が上限を超えています。", nameof(input));
        }

        var blockers = new List<SlipBlocker>();
        var lines = new List<SlipLineText>();
        foreach (var line in input.Lines)
        {
            if (LineOf(line, out var text) is { } reason)
            {
                blockers.Add(new SlipBlocker(reason, line.LineNo));
            }
            else if (new[] { text!.DrugName, text.QuantityText, text.DirectionsText, text.NoteText }.Any(t => !SlipDocumentRules.IsPrintable(t)))
            {
                blockers.Add(new SlipBlocker(SlipBlockers.TextNotPrintable, line.LineNo));
            }
            else
            {
                lines.Add(text);
            }
        }

        if (FrameTexts(input).Any(t => !SlipDocumentRules.IsPrintable(t)))
        {
            blockers.Add(new SlipBlocker(SlipBlockers.TextNotPrintable));
        }

        var reissue = input.Reissue is { } r
            ? new SlipReissueText(r.Cause, string.Create(CultureInfo.InvariantCulture, $"再発行（第{input.IssueNumber}回）"),
                // 日付で指すと、同じ版の再発行では新しい紙自身の交付年月日と同じになる。紙に刷ってある番号と「この紙より前」で指す（6.6）。
                r.NewVersion
                    ? "処方の訂正による再発行。同じ処方の、先に発行した処方箋は使用しないでください。"
                    : string.Create(CultureInfo.InvariantCulture,
                        $"再発行（第{input.IssueNumber}回）。同じ処方の、この紙より前に発行した処方箋（第{input.IssueNumber - 1}回まで。直前の発行の番号 {r.PreviousLabel}）は使用しないでください。"))
            : null;
        var patient = new SlipPatientText(input.Patient.PatientNumber, input.Patient.Name, BirthDateText(input.Patient.BirthDate),
            string.Create(CultureInfo.InvariantCulture, $"満{AgeOn(input.Patient.BirthDate, input.SlipDate)}歳"), input.Patient.Sex, input.Patient.Relationship);
        var excess = ExcessRows(patient, input.Insurance, input.Facility, input.Prescriber, reissue?.Remark, input.Remarks);
        var pages = Paginate(lines, excess, blockers);
        return new SlipDraft(
            reissue, IsoDate(input.SlipDate), JapaneseDate(input.SlipDate), patient, input.Insurance, input.Facility, input.Prescriber, pages, input.Remarks, blockers);
    }

    private static IEnumerable<string?> FrameTexts(SlipInput i) =>
        new[] { i.Patient.Name, i.Insurance?.Main?.Symbol, i.Insurance?.Main?.Number, i.Insurance?.Main?.Branch, i.Facility?.Name, i.Facility?.Address, i.Facility?.Phone, i.Prescriber.Name }
            .Concat(i.Remarks);

    // ---- 量（6.1・6.2） ----

    /// <summary>1行を文字にする。書けなければ止める理由の符号を返す（値を作らない）。</summary>
    private static string? LineOf(SlipLineInput line, out SlipLineText? text)
    {
        text = null;
        var totalRequired = TotalQuantityRules.IsRequired(line.Route);
        if (totalRequired && line.Total is null)
        {
            return TotalQuantityRules.Missing;
        }

        var asNeeded = line.TimesPerDay is null;
        if (asNeeded && line.DurationKind != "times")
        {
            return SlipBlockers.AsNeededRequiresTimes;
        }

        if (asNeeded && line.Dose is UniformDose { Quantity.Per: DosePer.Daily })
        {
            return SlipBlockers.AsNeededRequiresOnce;
        }

        // 用法及び用量の欄の1回量と、1日量（内服だけが使う。時点ごとに違えば決まった文）
        var (once, dailyText) = AmountsOf(line);
        if (once is not { } onceText)
        {
            return SlipBlockers.OnceNotConvertible; // 1回量が割り切れない。量のない行は確定できない（prescriptions.md 6.3）。
        }

        string label;
        string quantity;
        if (totalRequired)
        {
            (label, quantity) = ("投与総量", Text(line.Total!.Value.Amount, DoseSubstance.Product, line.TotalUnitLabel));
        }
        else if (asNeeded)
        {
            (label, quantity) = ("1回分量", onceText.TrimStart());
        }
        else if (dailyText is not null)
        {
            (label, quantity) = ("1日分量", dailyText);
        }
        else
        {
            return SlipBlockers.OnceNotConvertible; // 1日量が型の上限を超える（値を作らない）。
        }

        text = new SlipLineText(line.LineNo, line.DrugName, label, quantity, $"1回{onceText}{Gap}{line.UsageName}{Gap}{DurationOf(line)}", NoteOf(line.Note));
        return null;
    }

    /// <summary>
    /// 行の1回量と1日量の文字（<see cref="DoseRules"/> の結果だけ。求まらなければ null）。処方箋の行（<see cref="LineOf"/>）と、
    /// 文書に写す文（<see cref="DocumentLineOf"/>）が共有する。
    /// </summary>
    private static (string? Once, string? Daily) AmountsOf(SlipLineInput line)
    {
        switch (line.Dose)
        {
            case UniformDose { Quantity: { Per: DosePer.Once } once }:
                return (Text(once.Amount, once.Substance, line.DoseUnitLabel), Converted(DoseRules.DailyFromOnce(once, line.TimesPerDay, line.DoseDecimals), line.DoseUnitLabel));
            case UniformDose { Quantity: var daily }:
                return (Converted(DoseRules.OnceFromDaily(daily, line.TimesPerDay, line.DoseDecimals), line.DoseUnitLabel), Text(daily.Amount, daily.Substance, line.DoseUnitLabel));
            case TimedDoses timed:
                return (" " + string.Join("・", timed.Doses.Select(d => $"{TimingName(d.Timing)}{d.Amount}{line.DoseUnitLabel}")) + Basis(timed.Substance),
                    DoseRules.DailyFromTimed(timed, line.DoseDecimals) switch
                    {
                        DoseConversion.Converted c => Text(c.Quantity.Amount, c.Quantity.Substance, line.DoseUnitLabel),
                        DoseConversion.NotConvertible { Reason: DoseRules.VariesByTiming } => VariesByTimingText,
                        _ => null,
                    });
            default:
                return (null, null);
        }
    }

    private static string DurationOf(SlipLineInput line) =>
        string.Create(CultureInfo.InvariantCulture, $"{line.DurationValue}{(line.DurationKind == "times" ? "回分" : "日分")}");

    /// <summary>
    /// 文書（紹介状など）に写す処方の1行の文（docs/specs/documents.md 4節、HZ-598）。量の名前・単位・基準は処方箋の行と同じ <see cref="AmountsOf"/> で書く。
    /// 処方箋なら刷るのを止める行も落とさない：求まらない量は「計算できない」、ない投与総量は「記載なし」と書き、医師が入れた形の量は必ず出す。値は作らない。
    /// </summary>
    internal static string DocumentLineOf(SlipLineInput line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var (once, daily) = AmountsOf(line);
        var dailyText = daily == VariesByTimingText ? VariesByTimingWords : daily; // 「（用法及び用量の欄）」は処方箋の欄を指す言葉なので付けない
        var parts = new List<string> { line.DrugName };
        if (TotalQuantityRules.IsRequired(line.Route))
        {
            parts.Add($"投与総量：{(line.Total is { } total ? Text(total.Amount, DoseSubstance.Product, line.TotalUnitLabel) : "記載なし")}");
            if (once is null)
            {
                parts.Add($"1日分量：{dailyText ?? "計算できない"}"); // 1回量が求まらないときも、医師が入れた1日量を落とさない
            }
        }
        else if (line.TimesPerDay is null && once is not null)
        {
            parts.Add($"1回分量：{once.TrimStart()}");
        }
        else
        {
            parts.Add($"1日分量：{dailyText ?? "計算できない"}");
        }

        parts.Add(once is null ? "1回量：計算できない" : $"1回{once}");
        parts.Add(line.UsageName);
        parts.Add(DurationOf(line));
        if (NoteOf(line.Note) is { } note)
        {
            parts.Add($"補足：{note}");
        }

        return string.Join(Gap, parts);
    }

    /// <summary>行の補足。紙は1つの続いた文として折り返すので、改行・タブは全角の空白1つに直す（ほかの文字は変えない）。空なら null。</summary>
    private static string? NoteOf(string note)
    {
        var text = string.Join(Gap, note.Split(['\r', '\n', '\t', '\v', '\f'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return text.Length == 0 ? null : text;
    }

    private static string Text(DoseAmount amount, DoseSubstance substance, string unitLabel) => $"{amount}{unitLabel}{Basis(substance)}";

    private static string? Converted(DoseConversion conversion, string unitLabel) =>
        conversion is DoseConversion.Converted c ? Text(c.Quantity.Amount, c.Quantity.Substance, unitLabel) : null;

    /// <summary>基準の書き方（6.1）。</summary>
    private static string Basis(DoseSubstance substance) => substance == DoseSubstance.Product ? "（製剤量）" : "【原薬量】";

    private static string TimingName(UsageTiming timing) => timing switch
    {
        UsageTiming.Morning => "朝",
        UsageTiming.Noon => "昼",
        UsageTiming.Evening => "夕",
        UsageTiming.Bedtime => "寝る前",
        _ => throw new ArgumentOutOfRangeException(nameof(timing), timing, null),
    };

    // ---- 段とページ（6.7・17.7） ----

    /// <summary>処方箋の紙の字の幅：半角は全角の半分（紙の欄は折り返すので、少し超えても切れない。6.7）。</summary>
    private const int HalfWidth = PaperTextWidth.Full / 2;

    private static readonly PaperTextWidth SlipFont = new(HalfWidth);

    /// <summary>字の幅（半角を1、全角を2と数える）。</summary>
    internal static int HalfWidths(string text) => SlipFont.Of(text) / HalfWidth;

    private static int Rows(int halfWidths, int charsPerRow) => (halfWidths + (charsPerRow * 2) - 1) / (charsPerRow * 2);

    /// <summary>1行が使う段（薬名の幅には、紙で頭に付く行の番号「N) 」の分を足す。臨床安全の N1）。</summary>
    internal static int RowsOf(SlipLineText line)
    {
        var number = line.LineNo.ToString(CultureInfo.InvariantCulture).Length + 2;
        return Math.Max(
                Rows(number + HalfWidths(line.DrugName), SlipDrugNameCharsPerRow),
                Rows(HalfWidths(line.QuantityLabel) + HalfWidths(line.QuantityText), SlipQuantityCharsPerRow))
            + Rows(HalfWidths(line.DirectionsText), SlipTextCharsPerRow)
            + (line.NoteText is null ? 0 : Rows(HalfWidths(line.NoteText) + 10, SlipTextCharsPerRow)); // 10 は「留意事項：」の分
    }

    /// <summary>
    /// 上の欄・下の欄の可変の値が、紙で取ってある段（基準）を超えた分（6.7）。紙の同じ行に並ぶ欄は、高い方だけが行を伸ばすので大きい方を数える
    /// （所在地と氏名だけは足す。安全側）。「再発行」の見出しは題の行の中に置くので数えない（17.7）。
    /// </summary>
    internal static int ExcessRows(
        SlipPatientText patient, SlipInsuranceText? insurance, SlipFacilityText? facility, SlipPrescriberText prescriber, string? reissueRemark, IReadOnlyList<string> remarks)
    {
        // 氏名は 12pt なので全角を 4/3 と数える（半角1つ分は 2/3 字）
        var name = Math.Max(0, (((HalfWidths(patient.Name) * 2) + (SlipPatientNameCharsPerRow * 3) - 1) / (SlipPatientNameCharsPerRow * 3)) - 1);
        // 所在地と名称の間の空白1字は数えない（受入テスト PS47 の境目）。ちょうどの長さで紙が1段多くなる分は、紙の余りで受ける（17.7。PS-44 の最も長い場面）
        var facilityCell = facility is null ? 0 : Over(HalfWidths(facility.Address) + HalfWidths(facility.Name), SlipFacilityCharsPerRow, 2);
        var remarkRows = (reissueRemark is null ? 0 : Rows(HalfWidths(reissueRemark), SlipRemarksCharsPerRow)) + remarks.Sum(r => Rows(HalfWidths(r), SlipRemarksCharsPerRow));

        var main = insurance?.Main;
        var first = insurance?.PublicExpenses.ElementAtOrDefault(0);
        var second = insurance?.PublicExpenses.ElementAtOrDefault(1);
        var payers = Math.Max(Over(Width(first?.PayerNumber), SlipNumberCharsPerRow, 1), Over(Width(main?.InsurerNumber), SlipNumberCharsPerRow, 1));
        // 記号・番号の間の「・」（全角1字）と「（枝番）」（全角4字）
        var member = Width(main?.Symbol) + Width(main?.Number) + 2 + (main?.Branch is { } branch ? Width(branch) + 8 : 0);
        var members = Math.Max(Over(Width(first?.RecipientNumber), SlipNumberCharsPerRow, 2), Over(member, SlipNumberCharsPerRow, 2));
        // 年齢の括弧と男女の前の空白（全角3字）と、男女の文字（全角5字まで見込む。「その他」「不明」を含む）
        var birth = Over(HalfWidths(patient.BirthDateText) + HalfWidths(patient.AgeText) + 16, SlipBirthCharsPerRow, 2);
        var birthRow = Math.Max(birth, Over(Width(facility?.Phone), SlipPhoneCharsPerRow, 2));
        var doctor = Over(Width(prescriber.Name), SlipPrescriberCharsPerRow, 2);
        // 「公費負担者番号（…）　受給者番号（…）」の、値のほかの字は全角17字
        var secondPublic = second is null ? 0 : Over(Width(second.PayerNumber) + Width(second.RecipientNumber) + 34, SlipSecondPublicCharsPerRow, 1);

        return facilityCell + name + Math.Max(0, remarkRows - 2) + payers + members + birthRow + doctor + secondPublic;

        static int Width(string? text) => text is null ? 0 : HalfWidths(text);
        static int Over(int halfWidths, int charsPerRow, int baseRows) => Math.Max(0, Rows(halfWidths, charsPerRow) - baseRows);
    }

    /// <summary>行を順に詰める（1つの行をページの間で割らない）。入らない行・欄は止める理由にする（切れた紙を刷らない）。</summary>
    private static List<SlipPage> Paginate(List<SlipLineText> lines, int excess, List<SlipBlocker> blockers)
    {
        if (SlipRowsPerPage - excess < 4)
        {
            blockers.Add(new SlipBlocker(SlipBlockers.FrameTooLong));
        }

        var pages = new List<List<SlipLineText>> { new() };
        var used = 0;
        foreach (var line in lines)
        {
            var rows = RowsOf(line);
            if (rows > SlipRowsPerPage - 2 - excess)
            {
                blockers.Add(new SlipBlocker(SlipBlockers.LineTooLong, line.LineNo));
            }

            var capacity = SlipRowsPerPage - (pages.Count == 1 ? 1 : 2) - excess;
            if (used + rows > capacity && pages[^1].Count > 0)
            {
                pages.Add([]);
                used = 0;
            }

            pages[^1].Add(line);
            used += rows;
        }

        if (pages.Count > MaxPages)
        {
            blockers.Add(new SlipBlocker(SlipBlockers.TooManyPages));
        }

        return pages.Select((p, i) => new SlipPage(i + 1, pages.Count, p)).ToList();
    }
}

/// <summary>写しの直列化（1か所。3.3・6.8）。DB の content は、ここが作った文字列そのもの。要約値はその UTF-8 のバイト列から作る（読み戻して作り直さない）。</summary>
internal static class SlipDocumentJson
{
    /// <summary>知らない項目・足りない項目・重なった項目・null にできない項目の null を拒む（書き出しの取り込みで使う。13節の orders.slip_content_invalid）。</summary>
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All), // 日本語をそのまま持つ（HTML で意味を持つ文字は \u で書く）
        NumberHandling = JsonNumberHandling.Strict,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public static string Serialize(SlipDocument document) => JsonSerializer.Serialize(document, Options);

    public static string Serialize(SlipPreviewDigestInput input) => JsonSerializer.Serialize(input, Options);

    /// <summary>写しを型に戻す。形が違えば <see cref="JsonException"/>。</summary>
    public static SlipDocument Deserialize(string content) =>
        JsonSerializer.Deserialize<SlipDocument>(content, Options) ?? throw new JsonException("処方箋の写しが null です。");

    /// <summary>要約値（SHA-256 の小文字の16進）。</summary>
    public static string Digest(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}
