using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using Zero.Kernel.Identifiers;
using Zero.Modules.Orders;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 送る中途データの内容の印（billing-medical-data.md 6.1a。下見の <c>contentsVersion</c> と、送信の本文の <c>expectedContentsVersion</c>）。医事職員が窓で見た内容と、
/// 受付のロックの後に読み直した内容が同じかを比べるための、中身の読めない値（SHA-256 の Base64url、43文字）。DB に保存せず、ログにも出さない。
/// </summary>
internal readonly record struct MedicalDataContentsVersion
{
    /// <summary>作り方の版。材料か並べ方を変えたら上げる（前の作り方の印は合わなくなり、見直してもらう側に倒れる）。</summary>
    private const string Recipe = "zero-medical-data-contents-1";

    private const int Length = 43;

    private MedicalDataContentsVersion(string value) => Value = value;

    public string Value { get; }

    /// <summary>印の形（43文字の Base64url）だけを確かめる。中身が合うかは受付のロックの後に比べる。</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out MedicalDataContentsVersion version)
    {
        if (HasShape(text))
        {
            version = new MedicalDataContentsVersion(text);
            return true;
        }

        version = default;
        return false;
    }

    /// <summary>内容の印の形（SHA-256 の Base64url）か。「レセコンで直した」の印（<see cref="CorrectionContentsVersion"/>）も同じ形。</summary>
    internal static bool HasShape([NotNullWhen(true)] string? text) => text is { Length: Length } && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>
    /// 受付と患者・結び付けたレセコンの受付（どこへ送るか。HZ-106）と、送る明細の版と値（何を送るか。HZ-111）から作る。明細は版の ID と行番号で並べてから入れる
    /// （読みの並びの揺れで違う印にしない）。送らない検査・記録のない依頼の数・記録の変更の数・担当医のコード・表示名は入れない（下見に出ていないか、送る内容でない）。
    /// </summary>
    public static MedicalDataContentsVersion Of(
        EncounterId encounter, PatientId patient, VisitLink link, IReadOnlyList<MedicalDrugRow> drugs, IReadOnlyList<MedicalDiseaseRow> diseases,
        IReadOnlyList<MedicalDataLabItem> labs, IReadOnlyList<MedicalDataNutritionItem> nutrition)
    {
        var material = new
        {
            recipe = Recipe,
            encounter = encounter.Value,
            patient = patient.Value,
            link = new { id = link.Id, number = link.Number.Value, serviceDate = link.ServiceDate, department = link.ReceiptDepartmentCode },
            drugs = drugs.OrderBy(d => d.Version.Value).ThenBy(d => d.LineNo).Select(d => new
            {
                version = d.Version.Value,
                line = d.LineNo,
                prescription = d.Prescription.Value,
                dispensing = d.Dispensing,
                drug = d.Item.Drug.Value,
                claimCode = d.Item.ClaimCode.Value,
                route = d.Item.Route,
                dose = DoseOf(d.Item.Dose),
                usage = d.Item.Usage.Value,
                timesPerDay = d.Item.TimesPerDay,
                durationKind = d.Item.DurationKind,
                durationValue = d.Item.DurationValue,
                conversions = d.Conversions,
            }),
            diseases = diseases.OrderBy(d => d.Version.Value).Select(d => new
            {
                version = d.Version.Value,
                disease = d.Disease.Value,
                claimCode = d.Item.ClaimCode.Value,
                uncodedName = d.Item.UncodedName,
                modifiers = d.Item.Modifiers.Select(m => m.Value),
                startedOn = d.Item.StartedOn,
                suspected = d.Item.Suspected,
                primary = d.Item.Primary,
                outcome = DiseaseOutcomeCodes.Of(d.Item.Outcome.Outcome),
                outcomeOn = d.Item.Outcome.On,
            }),
            labs = labs.OrderBy(l => l.LabOrderVersionId.Value).ThenBy(l => l.OrderItemNo).Select(l => new
            {
                version = l.LabOrderVersionId.Value,
                item = l.OrderItemNo,
                order = l.LabOrderId.Value,
                test = l.LabTestCode.Value,
                claimCode = l.LabTestClaimCode.Value,
                destination = LabDestinationCodes.Of(l.Destination),
            }),
            nutrition = nutrition.OrderBy(n => n.RecordVersionId.Value).Select(n => new
            {
                version = n.RecordVersionId.Value,
                record = n.RecordId.Value,
                number = n.VersionNumber,
                guidedAt = n.GuidedAt.UtcDateTime,
                minutes = n.GuidanceMinutes,
                form = GuidanceFormCodes.Of(n.Form),
                request = n.Request?.Value,
                recordedBy = n.RecordedBy.Value,
            }),
        };
        return new MedicalDataContentsVersion(Base64Url.EncodeToString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(material))));
    }

    private static object DoseOf(LineDose dose) => dose switch
    {
        UniformDose u => new
        {
            amount = u.Quantity.Amount.ToString(),
            unit = u.Quantity.Unit.Value,
            per = DoseCodes.Of(u.Quantity.Per),
            substance = u.Quantity.Substance.ToString(),
        },
        TimedDoses t => new
        {
            unit = t.Unit.Value,
            substance = t.Substance.ToString(),
            timings = t.Doses.Select(d => new { timing = DoseCodes.Of(d.Timing), amount = d.Amount.ToString() }).ToList(),
        },
        _ => throw new InvalidOperationException("送る量の種類を知りません。"),
    };

    /// <summary>印の値をログ・例外の文に出さない。</summary>
    public override string ToString() => nameof(MedicalDataContentsVersion);
}
