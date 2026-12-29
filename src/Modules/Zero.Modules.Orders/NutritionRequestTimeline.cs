using System.Globalization;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using Zero.Modules.Records;

namespace Zero.Modules.Orders;

/// <summary>
/// 過去の記録の時系列に足す、確定した栄養指導の依頼（docs/specs/lab-orders-and-nutrition-requests.md 7.7節、#752）。患者の今の確定版だけを、受診の新しい順に返す（日付の決まりは処方の行と同じ。<see cref="OrderVisits"/>。#1397）。
/// 取消した依頼は <see cref="PatientTimelineQuery.IncludeVoided"/> のときだけ「取消」の印つきで出す。取消の理由は、どの職種にも返さない（検査の指示の行と違う。管理栄養士も読み、
/// 理由には取り違えた別の患者のことが書かれうる。HZ-535）。読めるのは record.nutrition.write.view（医師・看護師・管理栄養士）だけで、ほかの職種には空を返す。下書きは出さない。
/// </summary>
internal sealed class NutritionRequestTimelineSource(NutritionRequestStore store, IEncounterDirectory encounters, IStaffDirectory staff) : IPatientTimelineSource
{
    public const string ItemType = "nutrition-request";

    public IReadOnlyDictionary<string, string> ItemTypes { get; } = new Dictionary<string, string>(StringComparer.Ordinal) { [ItemType] = "physician" };

    public Task<bool> CanReadAsync(CancellationToken cancellationToken) =>
        staff.CanStaffPerformAsync(store.CurrentStaff, Operation.NutritionRecordWriteView, cancellationToken);

    public async Task<IReadOnlyList<PatientTimelineItem>> ListAsync(PatientTimelineQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if ((query.Profession is not null && query.Profession != "physician") || (query.ItemType is not null && query.ItemType != ItemType))
        {
            return [];
        }

        if (!await CanReadAsync(cancellationToken))
        {
            return [];
        }

        var all = await store.VersionsOfPatientAsync(query.Patient.Value, query.IncludeVoided, cancellationToken);
        var requests = (await store.RequestsAsync(all.Select(v => v.NutritionRequestId).ToList(), cancellationToken)).ToDictionary(r => r.Id);
        var shown = await OrderVisits.NewestVisitFirstAsync(
            encounters, query.Patient, all, v => requests[v.NutritionRequestId].EncounterId, query.From, query.Before, query.Limit, cancellationToken);
        if (shown.Count == 0)
        {
            return [];
        }

        var versions = shown.Select(x => x.Item).ToList();
        var cancellations = (await store.CancellationsAsync(versions.Select(v => v.NutritionRequestId).ToList(), cancellationToken)).ToDictionary(c => c.NutritionRequestId);
        var staffIds = versions.SelectMany(v => new[] { v.Author, v.FinalizedBy }).Concat(cancellations.Values.Select(c => c.CancelledBy)).Distinct().Select(StaffId.From).ToList();
        var names = await staff.GetDisplayNamesAsync(staffIds, cancellationToken);
        object Name(Guid id) => new { staffId = id, displayName = names.TryGetValue(StaffId.From(id), out var n) ? n : null };

        return shown.Select(item =>
        {
            var (v, visit) = item;
            var cancelled = cancellations.GetValueOrDefault(v.NutritionRequestId);
            var row = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["patientId"] = v.PatientId,
                ["nutritionRequestId"] = v.NutritionRequestId,
                ["versionId"] = v.Id,
                ["versionNumber"] = v.VersionNumber,
                ["encounterId"] = visit.EncounterId.Value,
                ["recordType"] = ItemType,
                ["profession"] = "physician",
                ["status"] = cancelled is null ? "finalized" : "cancelled",
                ["author"] = Name(v.Author),
                ["clinicalAt"] = visit.AcceptedAt,
                ["finalizedAt"] = v.FinalizedAt,
                ["finalizedBy"] = Name(v.FinalizedBy),
                ["orderedOn"] = visit.ServiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), // 依頼を出した受付の診療日（検査の指示の orderedOn と同じ意味）
                ["purpose"] = v.Text.Purpose,
                ["requestedGuidance"] = v.Text.RequestedGuidance,
                ["cautions"] = v.Text.Cautions,
                ["cancellation"] = NutritionRequestsEndpoints.CancellationJson(cancelled, Name),
            };
            row.AddVisit(visit);
            return new PatientTimelineItem(PatientId.From(v.PatientId), v.NutritionRequestId, visit.AcceptedAt, row);
        }).ToList();
    }
}
