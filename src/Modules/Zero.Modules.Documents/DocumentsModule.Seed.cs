using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Documents;

public static partial class DocumentsModule
{
    /// <summary>開発用の架空の様式の名前（実在の様式の写しではない。documents.md 14節の8）。</summary>
    private const string SeedCarePlan = "療養計画書（架空の様式）";
    private const string SeedReferral = "紹介状（架空の様式）";

    /// <summary>
    /// 開発用の架空の様式（療養計画書・紹介状）を、同じ種類と名前がなければ入れ、入れた数を返す。測定の項目・検査会社への対応は医療機関ごとなので、値の欄は手で入れる形にする。
    /// 本番の構成で呼ばせない確かめは、呼ぶ側（DevelopmentSeed）が先に通す。
    /// </summary>
    internal static async Task<int> SeedDevelopmentTemplatesAsync(string ownerConnectionString, TenantId tenant, StaffId createdBy, CancellationToken cancellationToken = default)
    {
        // 医療機関は Kernel の作業の単位で渡す（医療機関の設定を書くのは Kernel だけ。NFR-015 の2）。
        var services = new ServiceCollection();
        services.AddZeroKernel(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Zero"] = ownerConnectionString }).Build());
        services.AddLogging();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<ITenantContext>();
        await context.SetAsync(tenant, cancellationToken);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var store = new DocumentStore(new DocumentsDb(unitOfWork, context), new SeedUser(createdBy));
        await store.LockTemplatesAsync(cancellationToken);
        var existing = (await store.TemplatesAsync(cancellationToken)).Select(t => (t.Kind, t.Name)).ToHashSet();
        var added = 0;
        foreach (var (kind, name, title, fields) in new[]
        {
            (DocumentKinds.CarePlan, SeedCarePlan, "療養計画書", CarePlanFields()), (DocumentKinds.Referral, SeedReferral, "診療情報提供書", ReferralFields()),
        })
        {
            if (existing.Contains((kind, name)))
            {
                continue;
            }

            var id = Guid.CreateVersion7();
            await store.InsertTemplateAsync(id, kind, name, cancellationToken);
            await store.InsertTemplateVersionAsync(new TemplateVersion(Guid.CreateVersion7(), id, 1, title, Guid.CreateVersion7(), fields), cancellationToken);
            added++;
        }

        await unitOfWork.CommitAsync(cancellationToken);
        return added;
    }

    private static List<TemplateField> Numbered(params TemplateField[] fields) => fields.Select((f, i) => f with { No = (short)(i + 1) }).ToList();

    private static TemplateField Seed(string key, string kind, string label, string? role = null, bool required = false, string? unit = null, params (string Key, string Label)[] choices) =>
        new(0, key, kind, label, role, required, unit, unit is null ? null : ValueOrigins.Manual, null, choices.Select((c, i) => new TemplateChoice((short)(i + 1), c.Key, c.Label)).ToList(), []);

    private static List<TemplateField> CarePlanFields() => Numbered(
        Seed("patient", FieldKinds.PatientIdentity, "患者"),
        Seed("entry_date", FieldKinds.EntryDate, "記入日"),
        Seed("round", FieldKinds.PlanRound, "回"),
        Seed("main_disease", FieldKinds.SingleChoice, "主病", "primary_disease", required: true, choices: [("diabetes", "糖尿病"), ("hypertension", "高血圧症"), ("dyslipidemia", "脂質異常症")]),
        Seed("weight", FieldKinds.Value, "体重", unit: "kg"),
        Seed("blood_pressure", FieldKinds.BloodPressure, "血圧", unit: "mm[Hg]"),
        Seed("focus", FieldKinds.MultiChoice, "重点を置く領域", FieldRoles.FocusArea, choices: [("diet", "食事"), ("exercise", "運動"), ("smoking", "たばこ"), ("medication", "服薬")]),
        Seed("goal", FieldKinds.Text, "目標", "goal", required: true),
        Seed("behavior_goal", FieldKinds.Text, "行動目標", "behavior_goal"),
        Seed("guidance", FieldKinds.Text, "指導の内容", "guidance"),
        Seed("achievement", FieldKinds.Text, "前回の目標の達成の状況", "achievement"),
        Seed("diseases", FieldKinds.DiseaseList, "病名"),
        Seed("results", FieldKinds.LabList, "検査の結果"),
        Seed("understood", FieldKinds.UnderstoodCheck, "患者が内容を理解したことを確かめた"),
        Seed("signature", "patient_signature", "患者の署名"),
        Seed("physician", "physician", "医師"),
        Seed("facility", FieldKinds.Facility, "医療機関"));

    private static List<TemplateField> ReferralFields() => Numbered(
        Seed("patient", FieldKinds.PatientIdentity, "患者"),
        Seed("sex", "patient_sex", "性別"),
        Seed("address", "patient_address", "住所"),
        Seed("entry_date", FieldKinds.EntryDate, "記入日"),
        Seed("destination", FieldKinds.Text, "紹介先", FieldRoles.General, required: true),
        Seed("purpose", FieldKinds.Text, "紹介の目的", FieldRoles.General, required: true),
        Seed("diseases", FieldKinds.DiseaseList, "病名"),
        Seed("course", FieldKinds.Text, "経過", FieldRoles.General),
        Seed("results", FieldKinds.LabList, "検査の結果"),
        Seed("prescriptions", FieldKinds.PrescriptionList, "処方"),
        Seed("physician", "physician", "医師"),
        Seed("facility", FieldKinds.Facility, "医療機関"));

    /// <summary>種を入れるときの職員（開発の管理者）。</summary>
    private sealed class SeedUser(StaffId staff) : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public UserId? UserId => null;

        public StaffId? StaffId => staff;

        public Guid? SessionId => null;
    }
}
