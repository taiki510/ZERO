using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Identifiers;

namespace Zero.Modules.Records;

/// <summary>
/// 開発用の架空の医療機関に入れる、架空の記録のひな形（record-templates.md 16節の A）。本物の医療機関には入れない（ソフト付属のひな形はない。1節）。
/// 中身は形を確かめるための例で、診療の内容の推奨ではない。
/// </summary>
internal static class RecordTemplateDevelopmentSeed
{
    private static readonly (string Target, string Name, TemplateItemContent[] Items)[] Templates =
    [
        (TemplateCodes.PhysicianSoap, "定期受診（架空）",
        [
            Choice("subjective", "喫煙", "single", "なし", "あり"),
            Choice("subjective", "口渇", "single", "なし", "あり"),
            Number("subjective", "歩数", "{steps}/d", 0),
            Text("plan", "次回も同じ項目を聞く（架空の文）。"),
        ]),
        (TemplateCodes.NutritionGuidance, "栄養指導の聞き取り（架空）",
        [
            Number("subjective", "間食の回数", "/wk", 0),
            Choice("subjective", "食事を作る人", "multiple", "本人", "家族", "外食が多い"),
        ]),
        (TemplateCodes.PreinterviewInterview, "生活習慣の聞き取り（架空）",
        [
            Choice(TemplateCodes.Interview, "喫煙", "single", "なし", "あり"),
            Number(TemplateCodes.Interview, "睡眠", "h/d", 1),
        ]),
    ];

    /// <summary>医療機関のひな形を、同じ使う場所と名前がないものだけ足す。作成者は開発の管理者。足した数を返す。</summary>
    public static async Task<int> AddAsync(RecordsDbContext db, StaffId admin, CancellationToken ct)
    {
        var existing = await db.Templates.AsNoTracking().Where(t => t.OwnerStaffId == null).Select(t => new { t.Target, t.Name }).ToListAsync(ct);
        var now = (await db.Database.SqlQuery<DateTimeOffset>($"""SELECT now() AS "Value" """).ToListAsync(ct)).Single();
        var added = 0;
        short order = 0;
        foreach (var (target, name, items) in Templates)
        {
            order += 10;
            if (existing.Any(e => e.Target == target && e.Name == name))
            {
                continue;
            }

            if (!RecordTemplateContent.IsValidName(name) || RecordTemplateContent.CheckItems(target, items) is not null)
            {
                throw new InvalidOperationException("開発用のひな形の中身が、入力の決まりに合いません。");
            }

            var template = new RecordTemplateRow
            {
                Id = RecordTemplateId.New(),
                Target = target,
                Name = name,
                DisplayOrder = order,
                Active = true,
                CreatedAt = now,
                CreatedBy = admin,
                UpdatedAt = now,
                UpdatedBy = admin,
                CreateRequestId = Guid.NewGuid(),
            };
            db.Templates.Add(template);
            RecordTemplateStore.AddItems(db, template.Id, target, items);
            added++;
        }

        await db.SaveChangesAsync(ct);
        return added;
    }

    private static TemplateItemContent Text(string section, string body) => new(section, TemplateCodes.TextKind, body, null, null, [], null, null);

    private static TemplateItemContent Choice(string section, string label, string selection, params string[] choices) =>
        new(section, TemplateCodes.ChoiceKind, null, label, selection, choices, null, null);

    private static TemplateItemContent Number(string section, string label, string unit, int places) =>
        new(section, TemplateCodes.NumberKind, null, label, null, [], unit, places);
}
