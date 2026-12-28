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
/// 「レセコンで直した」（<c>fixed_at_receipt</c>）の行が写すもの全部（billing-link-m3.md 12.5）：診察の記録の変更の数と、処方・病名・検査・栄養指導の今の版の ID。
/// 台帳の応答の印・記録のときの照らし・行に書く値が、この1つの値を使う（照らした値と書く値を食い違わせない。#1327。HZ-111）。
/// 「送った後に変わった」が比べない部分（来院だけを送った受付の処方・病名・検査・栄養指導など）も、行が写すので省かない。
/// </summary>
internal sealed record CorrectionContents(int RecordChangeCount, Guid[] Prescriptions, Guid[] Diseases, Guid[] LabOrders, Guid[] NutritionRecords)
{
    public static CorrectionContents Of(
        EncounterRecordFacts records, EncounterPrescriptionFacts prescriptions, IReadOnlyCollection<Guid> diseaseVersions, EncounterLabOrderFacts labs, EncounterNutritionRecordFacts nutrition) =>
        new(records.ChangeCount,
            [.. prescriptions.CurrentVersions.Select(v => v.Value)],
            [.. diseaseVersions],
            [.. labs.CurrentSameDayVersions.Select(v => v.Value)],
            [.. nutrition.CurrentVersions.Select(v => v.Value)]);
}

/// <summary>
/// 職員が見た内容の印（billing-link-m3.md 12.5。台帳の応答の <c>correctionContentsVersion</c> と、「レセコンで直した」の本文の <c>expectedCorrectionContentsVersion</c>。#1327）。
/// 中身の読めない値（SHA-256 の Base64url、43文字）で、DB に保存せず、ログ・監査・例外の文に出さない。下見の印（<see cref="MedicalDataContentsVersion"/>）とは材料も作り方も別で、
/// 互いに通らない（下見の印には診察の記録の変更が入らず、止まる理由があると null になる）。
/// </summary>
internal readonly record struct CorrectionContentsVersion
{
    /// <summary>作り方の版。材料か並べ方を変えたら上げる（前の作り方の印は合わなくなり、見直してもらう側に倒れる）。</summary>
    private const string Recipe = "zero-correction-contents-1";

    private CorrectionContentsVersion(string value) => Value = value;

    public string Value { get; }

    /// <summary>印の形だけを確かめる。中身が合うかは受付のロックの後に比べる。</summary>
    public static bool TryParse([NotNullWhen(true)] string? text, out CorrectionContentsVersion version)
    {
        var wellFormed = MedicalDataContentsVersion.HasShape(text);
        version = wellFormed ? new CorrectionContentsVersion(text!) : default;
        return wellFormed;
    }

    /// <summary>
    /// 受付・患者・記録の基準の送信 R（12.3 の2。どの世代を見たか）と、<see cref="CorrectionContents"/> から作る。版の ID は並べてから入れる（読みの並びの揺れで違う印にしない）。
    /// 送信・削除の状態、前の「直した」の記録、結び付け、名前、時刻は入れない（状態の食い違いは今ある 409 が止める）。
    /// </summary>
    public static CorrectionContentsVersion Of(EncounterId encounter, PatientId patient, SnapSubmission basis, CorrectionContents contents)
    {
        var material = new
        {
            recipe = Recipe,
            encounter = encounter.Value,
            patient = patient.Value,
            basis = basis.Id,
            recordChangeCount = contents.RecordChangeCount,
            prescriptions = contents.Prescriptions.Distinct().Order(),
            diseases = contents.Diseases.Distinct().Order(),
            labOrders = contents.LabOrders.Distinct().Order(),
            nutritionRecords = contents.NutritionRecords.Distinct().Order(),
        };
        return new CorrectionContentsVersion(Base64Url.EncodeToString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(material))));
    }

    /// <summary>印の値をログ・例外の文に出さない。</summary>
    public override string ToString() => nameof(CorrectionContentsVersion);
}
