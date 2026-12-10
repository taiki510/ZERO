using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Patients;

/// <summary>
/// 姓・名の分け目（ADR-0029、docs/specs/patient-name-parts.md）。「姓＋全角空白＋名」が1つの文字列の氏名（カナ）と一致する形だけを正しいとする。
/// 分け目の列はまだ DB にないので、往復変換の口（<see cref="IFhirInterchangePatientReads"/>）は常に null を返す（docs/specs/fhir-interchange.md 4.4）。
/// </summary>
public sealed record PatientNameParts(string Family, string Given)
{
    /// <summary>つなぐと保存の形の氏名になるか（ADR-0029 の「姓＋全角空白＋名＝1つの文字列」）。</summary>
    public bool Matches(string storedName) =>
        Family.Length > 0 && Given.Length > 0 && string.Equals(Family + "　" + Given, storedName, StringComparison.Ordinal);
}

/// <summary>基本情報の版の種類（patients.demographics_version.change_kind の CHECK と同じ3つ。patients.md 4.3）。</summary>
public enum DemographicsChangeKind
{
    Registration,
    ContactUpdate,
    IdentityCorrection,
}

/// <summary>
/// FHIR の往復変換（#307、docs/specs/fhir-interchange.md 4.4）のための患者の読みの口。読み取りだけ。
/// 操作の権限も閲覧の記録も確かめない（呼ぶ側の運用者の手順 <c>--export-fhir</c> が監査を受け持つ）。医療機関の全患者の住所・電話・全部の版・印を読めるので、
/// サーバーの DI の容器には登録しない（<see cref="PatientsFhirInterchange.AddPatientsFhirInterchange"/> を呼ぶのは運用者の手順の容器だけ。ADR-0040、T-U3・T-U4）。
/// 医療機関は作業の単位の <see cref="ITenantContext"/> だけから決まる（設定していなければ失敗する）。呼ぶ側のトランザクションの中で呼ぶ。
/// </summary>
public interface IFhirInterchangePatientReads
{
    /// <summary>医療機関の患者IDを患者IDの順（DB の uuid の順）に、<paramref name="after"/> より後から最大 <paramref name="limit"/> 件。</summary>
    Task<IReadOnlyList<PatientId>> ListPatientIdsAsync(PatientId? after, int limit, CancellationToken ct);

    /// <summary>患者の全部の版と、その患者が片方に入る印（外した記録を含む）。いまの医療機関にいなければ null。</summary>
    Task<PatientInterchangeSnapshot?> GetAsync(PatientId patient, CancellationToken ct);
}

/// <summary>患者の往復変換の写し（4.4）。<paramref name="Versions"/> は版の番号の順で1から欠けなく続く。<paramref name="Links"/> は印の行の順（相手・世代）。</summary>
public sealed record PatientInterchangeSnapshot(
    PatientId PatientId,
    PatientNumber PatientNumber,
    IReadOnlyList<DemographicsVersionSnapshot> Versions,
    IReadOnlyList<IdentityLinkSnapshot> Links);

/// <summary>基本情報の版の写し（保存の形のまま。郵便番号は7桁の数字）。</summary>
public sealed record DemographicsVersionSnapshot(
    Guid VersionRowId,
    int Version,
    DemographicsChangeKind ChangeKind,
    string Name,
    string NameKana,
    PatientNameParts? NameParts,
    PatientNameParts? NameKanaParts,
    DateOnly BirthDate,
    Sex Sex,
    string? PostalCode7,
    string? Address,
    string? Phone,
    string? Reason,
    DateTimeOffset RecordedAt,
    StaffId RecordedBy);

/// <summary>同一人物の疑いの印の写し。<paramref name="Other"/> は相手の患者。</summary>
public sealed record IdentityLinkSnapshot(
    Guid LinkId,
    PatientId Other,
    int Generation,
    string Reason,
    DateTimeOffset CreatedAt,
    StaffId CreatedBy,
    IdentityLinkRemovalSnapshot? Removal);

/// <summary>印を外した記録の写し。</summary>
public sealed record IdentityLinkRemovalSnapshot(string Reason, DateTimeOffset RemovedAt, StaffId RemovedBy);

/// <summary>往復変換の口の登録（4.4）。<c>AddPatientsModule()</c>・<c>AddPatientsPortability()</c> からは呼ばない。</summary>
public static class PatientsFhirInterchange
{
    /// <summary>往復変換の読みの口と、読みに要る DbContext を登録する。AddZeroKernel の後に呼ぶ。呼ぶのは運用者の手順 --export-fhir の容器だけ。</summary>
    public static IServiceCollection AddPatientsFhirInterchange(this IServiceCollection services)
    {
        services.AddTenantScopedDbContext<PatientsDbContext>(
            npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", PatientsModule.Schema),
            options => options.UseSnakeCaseNamingConvention());
        services.AddScoped<IFhirInterchangePatientReads, FhirInterchangePatientReads>();
        return services;
    }

    /// <summary>DB の版の種類の符号から（DB の CHECK で3つに限られる）。</summary>
    internal static DemographicsChangeKind ParseChangeKind(string code) => code switch
    {
        PatientChangeKind.Registration => DemographicsChangeKind.Registration,
        PatientChangeKind.ContactUpdate => DemographicsChangeKind.ContactUpdate,
        PatientChangeKind.IdentityCorrection => DemographicsChangeKind.IdentityCorrection,
        _ => throw new InvalidOperationException("版の種類の符号が一覧にありません。"),
    };
}

/// <summary>
/// 往復変換の読み直し（FHIR → ZERO の形。fhir-interchange.md 8節）が、氏名・カナ・郵便番号・電話・住所・理由を、登録の入力と同じ検査の関数で確かめるための口。
/// どれも「保存の形とちょうど同じ文字列か」（検査と正規化を通した結果が元の文字列と一致するか）を返す。正規化で形を変えて受けることはしない
/// （そろえると、書き出しの誤りが読み直しで打ち消されて見えなくなるため。8節）。誤りの文・値は返さない。
/// </summary>
public static class PatientStoredForm
{
    /// <summary>氏名の保存の形（前後の空白なし、語の間は全角空白1つ、1〜100字、使えない文字なし）。</summary>
    public static bool IsName(string? value) => value is not null && DemographicsInput.NormalizeName(value, new Dictionary<string, string[]>()) == value;

    /// <summary>カナの保存の形。</summary>
    public static bool IsNameKana(string? value) => value is not null && DemographicsInput.NormalizeKana(value, "nameKana", new Dictionary<string, string[]>()) == value;

    /// <summary>生年月日の決まり（1870-01-01 以降、医療機関の地域の今日より後でない）。</summary>
    public static bool IsBirthDate(DateOnly value) =>
        value >= DemographicsInput.MinBirthDate && value <= DemographicsInput.Today(TimeProvider.System).AddDays(1); // 時刻の境の1日の差は許す（書き出しと読み直しの間に日が変わる）

    /// <summary>郵便番号の保存の形（7桁の数字）。</summary>
    public static bool IsPostalCode7(string? value) =>
        value is { Length: 7 } && value.All(c => c is >= '0' and <= '9');

    /// <summary>電話の保存の形（区切りを除いた数字。先頭の + は許す）。</summary>
    public static bool IsPhone(string? value) => value is not null && DemographicsInput.NormalizePhone(value, "phone", new Dictionary<string, string[]>()) == value;

    /// <summary>住所の保存の形（前後の空白なし、1〜200字、使えない文字なし）。</summary>
    public static bool IsAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || DemographicsInput.HasForbiddenCharacters(value) || value.Trim(' ', '　') != value)
        {
            return false;
        }

        return value.EnumerateRunes().Count() <= 200;
    }

    /// <summary>理由の保存の形（前後の空白・改行なし、1〜500字、改行のほかの制御文字なし）。</summary>
    public static bool IsReason(string? value) =>
        value is not null && DemographicsInput.NormalizeReason(value, new Dictionary<string, string[]>(), out _) == value;

    /// <summary>カナから読みの鍵を作れるか（取り込みと同じ規則。保存の列 name_kana_key は書き出さず、読み直しで作り直す。5.4）。</summary>
    public static bool HasReadingKey(string nameKana) => PatientReading.TryCreateKey(nameKana, out _);

    /// <summary>患者番号の保存の形（検査用の数字が合い、先頭の 0・区切りのない数字だけ）。</summary>
    public static bool TryParsePatientNumber(string? value, out PatientNumber number) =>
        PatientNumber.TryParse(value, out number) && string.Equals(number.ToString(), value, StringComparison.Ordinal);
}

internal sealed class FhirInterchangePatientReads(PatientsDbContext db, IUnitOfWork unitOfWork, ITenantContext tenantContext) : IFhirInterchangePatientReads
{
    public async Task<IReadOnlyList<PatientId>> ListPatientIdsAsync(PatientId? after, int limit, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        // 医療機関を設定していなければ、ここで失敗する（全医療機関を読まない）。行単位のセキュリティも重ねて効く（ADR-0015）。
        await using var command = PortableSql.Command(unitOfWork, tenantContext,
            "SELECT id FROM patients.patient WHERE tenant_id = @tenant AND (@after::uuid IS NULL OR id > @after::uuid) ORDER BY id LIMIT @limit");
        command.Parameters.Add(new Npgsql.NpgsqlParameter("after", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = after is { } a ? a.Value : DBNull.Value });
        command.Parameters.AddWithValue("limit", limit);
        var result = new List<PatientId>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(PatientId.From(reader.GetGuid(0)));
        }

        return result;
    }

    public async Task<PatientInterchangeSnapshot?> GetAsync(PatientId patient, CancellationToken ct)
    {
        _ = tenantContext.Required; // 医療機関を設定していなければ失敗する
        var row = await db.Patients.AsNoTracking().SingleOrDefaultAsync(p => p.Id == patient, ct);
        if (row is null)
        {
            return null;
        }

        var versions = await db.Versions.AsNoTracking().Where(v => v.PatientId == patient).OrderBy(v => v.Version).ToListAsync(ct);
        var links = await db.IdentityLinks.AsNoTracking().Where(l => l.PatientLow == patient || l.PatientHigh == patient).ToListAsync(ct);
        var linkIds = links.Select(l => l.Id).ToList();
        var removals = await db.IdentityLinkRemovals.AsNoTracking().Where(r => linkIds.Contains(r.LinkId)).ToDictionaryAsync(r => r.LinkId, ct);

        var versionSnapshots = versions.Select(v => new DemographicsVersionSnapshot(
            v.Id,
            v.Version,
            PatientsFhirInterchange.ParseChangeKind(v.ChangeKind),
            v.Name,
            v.NameKana,
            null, // 分け目の列はまだ DB にない（4.4。列ができたら T-C2 がこの口への追加を求める）
            null,
            v.BirthDate,
            SexCodes.Parse(v.Sex),
            v.PostalCode,
            v.Address,
            v.Phone,
            v.Reason,
            v.RecordedAt,
            v.RecordedBy)).ToList();
        for (var i = 0; i < versionSnapshots.Count; i++)
        {
            if (versionSnapshots[i].Version != i + 1)
            {
                throw new InvalidOperationException("基本情報の版の番号が1から欠けなく続いていません。");
            }
        }

        var linkSnapshots = links
            .Select(l => new IdentityLinkSnapshot(
                l.Id,
                l.PatientLow == patient ? l.PatientHigh : l.PatientLow,
                l.Generation,
                l.Reason,
                l.CreatedAt,
                l.CreatedBy,
                removals.TryGetValue(l.Id, out var r) ? new IdentityLinkRemovalSnapshot(r.Reason, r.RemovedAt, r.RemovedBy) : null))
            .OrderBy(l => l.Other.Value.ToString("D", CultureInfo.InvariantCulture), StringComparer.Ordinal)
            .ThenBy(l => l.Generation)
            .ToList();

        return new PatientInterchangeSnapshot(row.Id, new PatientNumber(row.PatientNumber), versionSnapshots, linkSnapshots);
    }
}
