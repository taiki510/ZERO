using System.Text.Json.Nodes;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// 架空の連携元のリソースの組み立てを、土台の違う試験（書き出し・取り込みの TenantExportTestBase を継ぐもの）からも使えるようにする入口。
/// 組み立ての中身は <see cref="CareTestBase"/>・<see cref="Issue562Base"/> の1か所だけに置く（写しを作らない）。この型は作らない（静的な口だけ）。
/// </summary>
public abstract class Issue562Resources : Issue562Base
{
    public const string PatientIdentifierSystem = PatientSystem;
    public const string SourceBundles = DevBundles;
    public const string DaysKey = LabDays;

    public static string Number(int patient) => No(patient);

    public static JsonObject Patient(int patient) => PatientResource(Pt(patient), No(patient), $"架空　患者{patient}");

    public static JsonObject Visit(string id, int patient, DateOnly day, string status = "finished") => VisitResource(id, patient, day, status);

    public static JsonObject Order(string id, int patient, DateOnly authored, DateOnly? occurrence, string? encounterId = null, string status = "active") =>
        OrderResource(id, patient, authored, occurrence, encounterId, status);

    public static JsonObject Report(string id, int patient, string? order, DateOnly collected) => ReportResource(id, patient, order, collected);

    public static JsonObject Bundle(params JsonObject[] resources) => BundleOf(resources);
}
