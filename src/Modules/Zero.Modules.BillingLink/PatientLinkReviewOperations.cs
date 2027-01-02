using Microsoft.AspNetCore.Http;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Modules.Audit;
using Zero.Modules.Patients;

namespace Zero.Modules.BillingLink;

/// <summary>書き方の違う同じ番号に、別の患者の対応もある対応（orca-adapter.md 4.4）。<see cref="ToString"/> は値を出さない（組の鍵は番号のゆるい形）。</summary>
internal sealed record OverlappingLink(string GroupKey, Guid LinkId, PatientId Patient, DateTimeOffset LinkedAt)
{
    public override string ToString() => "OverlappingLink(***)";
}

/// <summary>
/// 書き方の違う同じ番号（123 と 0000123）に2人以上が対応づいている組の一覧（orca-adapter.md 4.4。#1636、HZ-106）。相手に照会しないので、切り替えの前に見られる。
/// 応答にレセコンの番号・住所・電話番号を入れない。読むたびに監査を1件残し、書けなければ患者の情報を返さない。
/// </summary>
internal sealed class PatientLinkReviewOperations(SubmissionLedger ledger, IPatientDirectory patients, IUnitOfWork unitOfWork, IAuditRecorder recorder)
{
    /// <summary>返す組の上限。組の途中で切らない（1人だけ出ると見比べられない）。</summary>
    internal const int MaxGroups = 100;

    private const string SameNumber = "same-number";

    public async Task<IResult> ListAsync(CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);

        // 組の中は対応づけの古い順、組は中の最も新しい対応づけが新しい順。同じ時刻なら対応の ID の順（4.4）。
        var groups = (await ledger.ListOverlappingLinksAsync(ct))
            .GroupBy(l => l.GroupKey, StringComparer.Ordinal)
            .Select(g => g.OrderBy(l => l.LinkedAt).ThenBy(l => l.LinkId.ToString("D"), StringComparer.Ordinal).ToList())
            .OrderByDescending(g => g[^1].LinkedAt)
            .ThenBy(g => g[^1].LinkId.ToString("D"), StringComparer.Ordinal)
            .ToList();
        var shown = groups.Take(MaxGroups).ToList();
        var banners = await patients.GetBannersAsync([.. shown.SelectMany(g => g).Select(l => l.Patient)], ct);

        // 行は患者IDを鍵にして組み立てる（並び順で組み合わせない）。組は応答の中だけの通し番号で、番号から作らない。
        var items = shown.SelectMany((group, index) => group.Select(link =>
        {
            var banner = banners.TryGetValue(link.Patient, out var b) ? b : throw new InvalidOperationException("対応の患者が見えません。");
            return new
            {
                linkId = link.LinkId,
                patientId = link.Patient.Value,
                reason = SameNumber,
                group = index + 1,
                patientNumber = banner.PatientNumber.ToString(),
                name = banner.Name,
                nameKana = banner.NameKana,
                birthDate = banner.BirthDate,
                age = banner.Age,
                sex = SexCode(banner.Sex),
            };
        })).ToList();

        // 患者の識別情報をまとめて見た記録（0組でも1件。患者も対象もなし）。同じトランザクションで積み、コミットが済んでから返す。
        recorder.Record(new AuditEvent(AuditAction.BillingLinkPatientLinkReviewsViewed, AuditOutcome.Succeeded));
        await unitOfWork.CommitAsync(ct);
        return Results.Ok(new { items, groupCount = shown.Count, truncated = groups.Count > MaxGroups });
    }

    private static string SexCode(Sex sex) => sex switch
    {
        Sex.Male => "male",
        Sex.Female => "female",
        Sex.Other => "other",
        Sex.Unknown => "unknown",
        _ => throw new ArgumentOutOfRangeException(nameof(sex)),
    };
}
