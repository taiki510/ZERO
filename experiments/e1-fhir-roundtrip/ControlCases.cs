using Hl7.Fhir.Model;

namespace Zero.Experiments.E1;

/// <summary>
/// 検証器が本当に検査しているかを確かめる対照（わざと崩したデータ）。「誤りなし」が検証の素通りでないことを示すために使う。
/// </summary>
internal static class ControlCases
{
    /// <summary>(説明, 崩したデータ, 独自の定義を読み込んだ検証器を使うか, 期待)。</summary>
    public static IEnumerable<(string Label, Resource Resource, bool WithOwnDefinitions, string Expectation)> Build(ZeroPatient sample, ZeroShortRecord record)
    {
        Patient Fresh(ExportLevel level) =>
            PatientMapping.Export(sample, level, FictionalData.InstitutionCode10).Entry.Select(e => e.Resource).OfType<Patient>().Last();

        var noIdentifier = Fresh(ExportLevel.JpPatientOnly);
        noIdentifier.Identifier.Clear();
        yield return ("JP_Patient：患者ID（identifier）なし", noIdentifier, false, "誤り（JP_Patient は identifier 1..*）");

        var noValue = Fresh(ExportLevel.JpPatientOnly);
        noValue.Identifier[0].Value = null;
        noValue.Identifier[0].Period = new Period { Start = "2026-04-01" };
        yield return ("JP_Patient：identifier.value なし", noValue, false, "誤り（JP_Patient は identifier.value 1..1。FHIR 本体では任意）");

        var postal = Fresh(ExportLevel.JpPatientOnly);
        postal.Address[0].PostalCode = "0000000";
        yield return ("JP_Patient：郵便番号をハイフンなし7桁", postal, false, "JP Core の説明は「3桁-4桁」だが、制約として検査されるか");

        var wrongRepresentation = Fresh(ExportLevel.JpPatientOnly);
        wrongRepresentation.Name[1].Extension[0].Value = new Code("XYZ");
        yield return ("JP_Patient：氏名の表記の種別を一覧にない値", wrongRepresentation, false, "誤り（EntityNameRepresentation は required）");

        var withExtensionNoDefinition = Fresh(ExportLevel.WithZeroExtensions);
        yield return ("独自の拡張つきの Patient を、拡張の定義なしで検証", withExtensionNoDefinition, false, "定義のない拡張をどう扱うか");

        var badExtension = Fresh(ExportLevel.WithZeroExtensions);
        badExtension.Extension.First(e => e.Url == PatientMapping.IdentityLinkExtension).AddExtension("unknownPart", new FhirString("x"));
        yield return ("独自の拡張に、定義にない部分を足す", badExtension, true, "誤り（部分の一覧は閉じている）");

        var missingPart = Fresh(ExportLevel.WithZeroExtensions);
        missingPart.Extension.First(e => e.Url == PatientMapping.IdentityLinkExtension).RemoveExtension("reason");
        yield return ("独自の拡張から、必須の部分（理由）を除く", missingPart, true, "誤り（reason 1..1）");

        var plain = RecordMapping.Export(record);
        foreach (var c in plain.Content)
        {
            c.Attachment.ContentType = "text/plain";
        }

        yield return ("DocumentReference：contentType を text/plain（charset なし）", plain, false, "MimeType（required）を通るか");

        var unknownMime = RecordMapping.Export(record);
        foreach (var c in unknownMime.Content)
        {
            c.Attachment.ContentType = "application/x-zero-nonexistent";
        }

        yield return ("DocumentReference：contentType を登録のない MIME 型", unknownMime, false, "MimeType の束縛が実際に検査されているか");

        var spaced = RecordMapping.Export(record);
        foreach (var c in spaced.Content)
        {
            c.Attachment.ContentType = "text/plain; charset=UTF-8";
        }

        yield return ("DocumentReference：contentType を text/plain; charset=UTF-8（空白・大文字）", spaced, false, "FHIR 本体は charset などの引数を含めてよいとする");
    }
}
