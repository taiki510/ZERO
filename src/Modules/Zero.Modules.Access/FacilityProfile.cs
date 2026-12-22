using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Access;

/// <summary>
/// 医療機関の届け出た情報の版の ID（access.facility_profile_version の行。docs/specs/prescription-slips.md 4.2・5.7、#910）。
/// 公開の口で素の Guid を受け渡さないための型。空の GUID は拒む。
/// </summary>
[JsonConverter(typeof(GuidIdentifierJsonConverter<FacilityProfileVersionId>))]
public readonly record struct FacilityProfileVersionId : IGuidIdentifier<FacilityProfileVersionId>
{
    public FacilityProfileVersionId(Guid value) => Value = GuidIdentifier.RequireNotEmpty(value, nameof(FacilityProfileVersionId));

    public Guid Value { get; }

    public static FacilityProfileVersionId From(Guid value) => new(value);

    public static bool TryParse(string? text, out FacilityProfileVersionId result) => GuidIdentifier.TryParse(text, out result);

    public override string ToString() => Value.ToString();
}

/// <summary>
/// 都道府県番号（2桁。01〜47。処方箋の様式の「都道府県番号」。docs/specs/prescription-slips.md 5.7）。数として扱わず、先頭の0を落とさない。
/// </summary>
public readonly partial record struct PrefectureCode
{
    private PrefectureCode(string value) => Value = value;

    public string Value { get; }

    /// <summary>01〜47 の2桁の半角数字だけを受ける（末尾の改行も拒む。.NET の <c>$</c> は改行の前でも一致するので <c>\z</c>）。</summary>
    public static bool TryParse(string? text, out PrefectureCode result)
    {
        result = default;
        if (text is null || !Pattern().IsMatch(text))
        {
            return false;
        }

        result = new PrefectureCode(text);
        return true;
    }

    public override string ToString() => Value;

    [GeneratedRegex(@"^(0[1-9]|[1-3][0-9]|4[0-7])\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

/// <summary>
/// 保険医療機関の医療機関コード（7桁の半角数字。docs/specs/prescription-slips.md 5.7）。ログインの医療機関コード（Tenancy）とは別。
/// 数として扱わず、先頭の0を落とさない。検証番号の規則は、出典で確かめられるまで当てない（5.7。insurance.md 4.2 の保険者番号と同じ扱い）。
/// </summary>
public readonly partial record struct MedicalInstitutionCode
{
    private MedicalInstitutionCode(string value) => Value = value;

    public string Value { get; }

    /// <summary>7桁の半角数字だけを受ける（全角の数字・末尾の改行は拒む）。</summary>
    public static bool TryParse(string? text, out MedicalInstitutionCode result)
    {
        result = default;
        if (text is null || !Pattern().IsMatch(text))
        {
            return false;
        }

        result = new MedicalInstitutionCode(text);
        return true;
    }

    public override string ToString() => Value;

    [GeneratedRegex(@"^[0-9]{7}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

/// <summary>
/// 医療機関の届け出た情報の1つの版（docs/specs/prescription-slips.md 3.10・5.7）。処方箋・文書に刷る値。
/// 点数表番号は医科の <see cref="MedicalScoreTableCode"/> に固定し、版には持たない（3.10）。
/// </summary>
/// <param name="Id">版の ID（発行の行に残す。3.10）。</param>
/// <param name="Version">版の番号（1から飛ばずに続く）。</param>
/// <param name="Name">届け出た名称（前後の空白を除いた形で保存）。</param>
/// <param name="Address">届け出た所在地。</param>
/// <param name="Phone">電話番号（ハイフン区切りの半角数字。省けば null）。</param>
/// <param name="PrefectureCode">都道府県番号。</param>
/// <param name="InstitutionCode">医療機関コード（7桁）。</param>
/// <param name="RecordedAt">記録した時刻（DB の now()）。</param>
/// <param name="RecordedBy">記録した職員（管理者）。</param>
public sealed record FacilityProfile(
    FacilityProfileVersionId Id, int Version, string Name, string Address, string? Phone, PrefectureCode PrefectureCode, MedicalInstitutionCode InstitutionCode,
    DateTimeOffset RecordedAt, StaffId RecordedBy)
{
    /// <summary>点数表番号（医科）。この試作は医科だけなので固定（3.10）。</summary>
    public const string MedicalScoreTableCode = "1";
}

/// <summary>
/// 医療機関の届け出た情報の公開の読み（docs/specs/prescription-slips.md 4.2、#910）。医療機関は <c>ITenantContext</c> から決まり、
/// 別の医療機関の版は照会の共通フィルタと行単位のセキュリティで見えない。作業の単位（<c>IUnitOfWork</c>）は中で始める（始まっていれば何もしない。#910 のコードの R1）。
/// 読みは処方箋の発行と管理者の画面だけ（どちらもログインの後。3.10）。
/// </summary>
public interface IFacilityProfileDirectory
{
    /// <summary>今の医療機関の今の版（版の番号の最も大きい行）。なければ null。</summary>
    Task<FacilityProfile?> GetCurrentAsync(CancellationToken cancellationToken);

    /// <summary>版の ID で読む（古い版も読める）。別の医療機関の版・存在しない版は null。</summary>
    Task<FacilityProfile?> GetVersionAsync(FacilityProfileVersionId id, CancellationToken cancellationToken);
}

/// <summary>
/// 届け出た情報の値の決まり（docs/specs/prescription-slips.md 5.7、PS-27）。API の境界と書き出しの取り込みが同じ関数を使う
/// （13節「元の入口が境界でかける検査を、取り込みでも同じ関数でかける」）。DB の CHECK（移行 FacilityProfileVersions）と同じ決まり。
/// 誤りの文には入力の値を含めない。
/// </summary>
internal static partial class FacilityProfileRules
{
    public const int NameMaxLength = 100;

    public const int AddressMaxLength = 200;

    /// <summary>前後から除く空白（半角・全角）。</summary>
    private static readonly char[] Spaces = [' ', '　'];

    /// <summary>DB の CHECK で前後から除く空白（btrim の2つ目の引数。<see cref="Spaces"/> と同じ文字）。</summary>
    public const string SqlSpaces = "' 　'";

    /// <summary>名称：前後の空白を除いて1〜100文字。制御文字・書式の文字・対になっていないサロゲートを拒む（patients.md 4.3 の共通の拒否）。保存は前後の空白を除いた形。</summary>
    public static string? Name(string? value, Dictionary<string, string[]> errors, string field = "name") =>
        Text(value, NameMaxLength, errors, field, $"名称を1〜{NameMaxLength}文字で入力してください（改行・制御文字は使えません）");

    /// <summary>所在地：前後の空白を除いて1〜200文字。文字の決まりは名称と同じ。</summary>
    public static string? Address(string? value, Dictionary<string, string[]> errors, string field = "address") =>
        Text(value, AddressMaxLength, errors, field, $"所在地を1〜{AddressMaxLength}文字で入力してください（改行・制御文字は使えません）");

    /// <summary>電話番号：ハイフン区切りの半角数字（2〜5桁-1〜4桁-3〜4桁）。null は省略。</summary>
    public static bool Phone(string? value, Dictionary<string, string[]> errors, string field = "phone")
    {
        if (value is null || PhonePattern().IsMatch(value))
        {
            return true;
        }

        errors[field] = ["電話番号はハイフン区切りの半角数字で入力してください（例：000-0000-0000）"];
        return false;
    }

    public static PrefectureCode? Prefecture(string? value, Dictionary<string, string[]> errors, string field = "prefectureCode")
    {
        if (PrefectureCode.TryParse(value, out var code))
        {
            return code;
        }

        errors[field] = ["都道府県番号は 01〜47 の2桁で入力してください"];
        return null;
    }

    public static MedicalInstitutionCode? Institution(string? value, Dictionary<string, string[]> errors, string field = "institutionCode")
    {
        if (MedicalInstitutionCode.TryParse(value, out var code))
        {
            return code;
        }

        errors[field] = ["医療機関コードは7桁の半角数字で入力してください"];
        return null;
    }

    private static string? Text(string? value, int max, Dictionary<string, string[]> errors, string field, string message)
    {
        var trimmed = value?.Trim(Spaces);
        if (trimmed is null || trimmed.Length == 0 || HasForbiddenCharacters(trimmed) || trimmed.EnumerateRunes().Count() > max)
        {
            errors[field] = [message];
            return null;
        }

        return trimmed;
    }

    /// <summary>
    /// 書式の文字（Cf）・対になっていないサロゲート・制御文字（Cc。改行を含む）を含むか（patients.md 4.3 の共通の拒否。
    /// Patients の <c>DemographicsInput.HasForbiddenCharacters</c> と同じ作り。モジュールの中身は他のモジュールから使わない決まりなので写した）。
    /// </summary>
    public static bool HasForbiddenCharacters(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                {
                    return true;
                }

                if (Rune.GetUnicodeCategory(new Rune(c, text[i + 1])) == UnicodeCategory.Format)
                {
                    return true;
                }

                i++;
                continue;
            }

            if (char.IsLowSurrogate(c))
            {
                return true;
            }

            var category = char.GetUnicodeCategory(c);
            if (category is UnicodeCategory.Format or UnicodeCategory.Control)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>DB の CHECK と同じ形（末尾は <c>\z</c>）。</summary>
    [GeneratedRegex(@"^[0-9]{2,5}-[0-9]{1,4}-[0-9]{3,4}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PhonePattern();
}

/// <summary>
/// 医療機関の届け出た情報の版（access.facility_profile_version。追記だけ：zero_app には SELECT と INSERT だけ。docs/specs/prescription-slips.md 5.7）。
/// CHECK・版のつながりの外部キー・行単位のセキュリティ・権限は移行の SQL（FacilityProfileVersions）にあり、EF のモデルには出ない。
/// </summary>
internal sealed class FacilityProfileVersionRecord : ITenantScoped
{
    public Guid Id { get; set; }

    public TenantId TenantId { get; private set; }

    public int Version { get; set; }

    public int? PrevVersion { get; set; }

    public required string Name { get; set; }

    public required string Address { get; set; }

    public string? Phone { get; set; }

    public required string PrefectureCode { get; set; }

    public required string InstitutionCode { get; set; }

    /// <summary>記録した時刻（DB の now() が入る）。</summary>
    public DateTimeOffset RecordedAt { get; set; }

    public StaffId RecordedBy { get; set; }

    public Guid RequestId { get; set; }

    public FacilityProfile ToProfile()
    {
        if (!Zero.Modules.Access.PrefectureCode.TryParse(PrefectureCode, out var prefecture) || !MedicalInstitutionCode.TryParse(InstitutionCode, out var institution))
        {
            // DB の CHECK と同じ決まりなので起きない。起きたら値を出さずに止める。
            throw new InvalidOperationException("医療機関の届け出た情報の版の値の形が決まりと違います。");
        }

        return new FacilityProfile(FacilityProfileVersionId.From(Id), Version, Name, Address, Phone, prefecture, institution, RecordedAt, RecordedBy);
    }
}

/// <summary><see cref="IFacilityProfileDirectory"/> の実装。照会の共通フィルタ（AccessDbContext）と行単位のセキュリティの二重で医療機関を分ける。</summary>
internal sealed class FacilityProfileDirectory(AccessDbContext db, IUnitOfWork unitOfWork) : IFacilityProfileDirectory
{
    public async Task<FacilityProfile?> GetCurrentAsync(CancellationToken cancellationToken)
    {
        // 始めずに読むと、行単位のセキュリティがすべての行を隠し、版があっても「ない」になる（#910 のコードの R1）。
        await unitOfWork.BeginAsync(cancellationToken);
        return (await db.FacilityProfileVersions.AsNoTracking().OrderByDescending(v => v.Version).FirstOrDefaultAsync(cancellationToken))?.ToProfile();
    }

    public async Task<FacilityProfile?> GetVersionAsync(FacilityProfileVersionId id, CancellationToken cancellationToken)
    {
        await unitOfWork.BeginAsync(cancellationToken);
        return (await db.FacilityProfileVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == id.Value, cancellationToken))?.ToProfile();
    }
}
