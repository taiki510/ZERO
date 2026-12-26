using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Zero.Kernel.Printing;
using Zero.Modules.Access;
using Zero.Modules.Patients;
using static Zero.Kernel.Printing.PaperTexts;

namespace Zero.Modules.Documents;

/// <summary>文書の紙の足（文書の番号・出力日時）と、刷った中身の要約値（documents.md 5.6・6.8）。</summary>
internal static class DocumentPaperOutput
{
    public static Paper Issued(this Paper paper, Guid document, int printNumber, DateTimeOffset at) => paper.Issued(ReferenceOf(document, printNumber), at);

    /// <summary>
    /// 文書の番号（6.8）：ID の先頭8文字・末尾4文字・印刷の番号。ID の先頭は作った時刻なので、約65秒の間に作った別の患者の文書と同じになる。乱数の末尾を足して見分ける。
    /// </summary>
    internal static string ReferenceOf(Guid document, int printNumber) =>
        string.Create(CultureInfo.InvariantCulture, $"{document.ToString("D")[..8].ToUpperInvariant()}-{document.ToString("D")[^4..].ToUpperInvariant()}-{printNumber}");

    private static readonly JsonSerializerOptions HashOptions = new(JsonSerializerDefaults.Web);

    /// <summary>刷った中身の要約値（5.6）。患者の値から作るので、応答・ログ・409 に出さない。</summary>
    public static byte[] Hash(this Paper paper) => SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(paper, HashOptions));
}

/// <summary>紙の材料：確定した版と、その時点の患者・医療機関の値。今の値は入れない。</summary>
/// <param name="AgeOn">年齢を数える日（記入日。記入日の欄がない様式では、第1版を確定した日。6.5）。</param>
internal sealed record PaperInput(
    TemplateVersion Template, VersionRow Version, ContentRows Content, PatientMatchIdentity Identity, string? Address, FacilityProfile? Facility, DateOnly AgeOn);

/// <summary>写しだけに刷るもの：版の状態、登録の変化、欄の状態（6.8）。渡すための紙には作らない。</summary>
internal sealed record PaperCopy(string CopyText, string? RegistrationChangeText, IReadOnlyDictionary<SourceRef, SourceFacts> States, IReadOnlyCollection<Notice> Notices);

/// <summary>
/// 紙を組み立てる部品（documents.md 6.8・20.11）。印刷・送り直し・文書の読み・確定の枚数の上限が、どれもここを通る。ページの割り方は記録の版と共通の <see cref="PaperSheet"/>。
/// </summary>
internal static class DocumentPaper
{
    /// <summary>確定できる枚数の上限（6.5 の5）。印刷では見ない（確定した文書が刷れない行き止まりを作らない）。</summary>
    public const int MaxPages = 10;

    internal const int LabelWidth = PaperSheet.LabelWidth;
    internal const int ValueWidth = PaperSheet.ValueWidth;
    internal const int NameWidth = PaperSheet.NameWidth;

    internal static PaperTextWidth Font => PaperSheet.Font;

    public static Paper Compose(PaperInput input, PaperCopy? copy)
    {
        var version = input.Version;
        var correction = version.Number == 1 ? null : string.Create(CultureInfo.InvariantCulture, $"訂正版。この文書の前の版（第{version.Number - 1}版まで）は使用しないでください。");
        return PaperSheet.Compose(
            new PaperHead(input.Template.Title, version.Number, input.Identity.Name, input.Identity.BirthDate, copy?.CopyText, copy?.RegistrationChangeText, correction),
            input.Template.Fields.Where(f => f.Kind != FieldKinds.PatientIdentity).Select(f => new PaperField(f.Label, TextsOf(input, f, copy))));
    }

    private static List<PaperText> TextsOf(PaperInput input, TemplateField field, PaperCopy? copy)
    {
        var row = input.Content.Field(field.No);
        var sources = input.Content.SourcesOf(field.No).ToList();
        var texts = new List<PaperText>();
        void Text(string text) => texts.Add(new PaperText(text, false));
        void States(IEnumerable<string> states) => texts.AddRange(states.Select(s => new PaperText(s, true)));
        if (FieldKinds.IsList(field.Kind))
        {
            foreach (var source in sources)
            {
                Text(source.Copy.Text is { } text ? ManyLines(text) : OneLine(ListItem(source.Copy)));
                States(SourceStatesOf(copy, source));
            }
        }
        else
        {
            Text(field.Kind switch
            {
                FieldKinds.Text => ManyLines(row.Text ?? string.Empty),
                FieldKinds.EntryDate => input.Version.EntryDate is { } on ? Day(on) : string.Empty,
                FieldKinds.PlanRound => input.Version.RoundKind switch
                {
                    PlanRounds.Initial => "初回",
                    PlanRounds.Continuation => string.Create(CultureInfo.InvariantCulture, $"継続（{input.Version.RoundNumber}回目）"),
                    _ => string.Empty,
                },
                FieldKinds.UnderstoodCheck => Box(row.Checked == true) + "患者が内容を理解したことを医師が確かめた",
                "patient_sex" => input.Identity.Sex switch { Sex.Male => "男", Sex.Female => "女", Sex.Other => "その他", _ => "不明" },
                "patient_age" => string.Create(CultureInfo.InvariantCulture, $"{Age(input.Identity.BirthDate, input.AgeOn)}歳"),
                "patient_number" => input.Identity.PatientNumber.ToString()!,
                "patient_address" => OneLine(input.Address ?? string.Empty),
                "physician" => OneLine(input.Version.PhysicianName),
                FieldKinds.Facility => input.Facility is { } f ? OneLine($"{f.Name}　{f.Address}" + (f.Phone is null ? string.Empty : $"　電話 {f.Phone}")) : string.Empty,

                // 署名欄は書くための空き（2段）。
                "patient_signature" => "\n",
                _ when FieldKinds.IsChoice(field.Kind) => OneLine(string.Join('　', field.Choices.Select(c =>
                    Box(input.Content.Choices.Any(s => s.FieldNo == field.No && s.ChoiceNo == c.No && s.Selected)) + c.Label))),
                _ => OneLine(ValueText(field, row, sources.SingleOrDefault())),
            });
            States(sources.SelectMany(s => SourceStatesOf(copy, s)));
        }

        if (copy is not null)
        {
            // 写した元の変化は、順にたどった先（2つ前の計画など）も含む。文は種類ごとに1段。
            States(copy.Notices.Where(n => n.FieldNo == field.No).Select(n => n.Kind).Distinct().Order(StringComparer.Ordinal).Select(kind => kind switch
            {
                NoticeKinds.CopiedCancelled => "※写した元が取消された",
                NoticeKinds.CopiedSuperseded => "※写した元が訂正された",
                _ => null,
            }).OfType<string>());
        }

        return texts;
    }

    private static string Box(bool on) => on ? "■" : "□";

    /// <summary>
    /// 値の欄。差し込みのままの値には出所の日付、手で直した・手で入れた値には医師が入れた日付だけを刷る（手で直した値に、検査会社がその日に報告した値と読める日付を付けない。HZ-597）。
    /// </summary>
    private static string ValueText(TemplateField field, FieldRow row, SourceRow? source)
    {
        if (row.Value is null)
        {
            return string.Empty;
        }

        var date = source is not null && !DocumentReader.IsEdited(row, source) ? DateOf(source.Copy) : row.ValueDate is { } on ? $"（{Slash(on)}）" : "（日付なし）";
        return WithUnit(row.Value + (row.Value2 is null ? string.Empty : "/" + row.Value2), field.Unit) + date;
    }

    /// <summary>一覧の検査結果・測定の1件。血圧の組は、上と下で項目の名前が違うので「血圧」と刷る。</summary>
    private static string ListItem(SourceCopy copy) =>
        $"{(copy.Ref.Id2 is null ? copy.ItemName : "血圧")} {WithUnit(copy.Value + (copy.Value2 is null ? string.Empty : "/" + copy.Value2), copy.Unit)}{DateOf(copy)}";

    private static string DateOf(SourceCopy copy) => copy.CollectedOn is { } collected ? Collected(collected)
        : copy.MeasuredAt is { } measured ? Measured(measured) : "（日付なし）";

    private static IEnumerable<string> SourceStatesOf(PaperCopy? copy, SourceRow source)
    {
        if (copy is null)
        {
            yield break;
        }

        var state = copy.States[source.Copy.Ref];
        var text = state.Code switch
        {
            SourceStateCodes.Superseded => state.CorrectedSince ? SourceCorrected : "※新しい版に変わった",
            SourceStateCodes.Withdrawn => SourceVoided,
            SourceStateCodes.Unlinked => SourceOfAnotherPatient,
            _ => null,
        };
        if (text is not null)
        {
            yield return text;
        }

        if (state.BlockedRejectionId is not null && state.Code is SourceStateCodes.Current or SourceStateCodes.Superseded)
        {
            yield return BlockedCorrection;
        }
    }

    internal static int Age(DateOnly birth, DateOnly on) => on.Year - birth.Year - (birth.AddYears(on.Year - birth.Year) > on ? 1 : 0);
}
