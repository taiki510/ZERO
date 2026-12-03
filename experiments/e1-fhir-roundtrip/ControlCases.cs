using Hl7.Fhir.Model;

namespace Zero.Experiments.E1;

/// <summary>対照をどの検証器で検証するか。</summary>
internal enum ControlValidator
{
    /// <summary>FHIR 本体・JP Core 1.2.0・用語集（本番の構成）。</summary>
    Standard,

    /// <summary>Standard に ZERO 独自の拡張の定義を足したもの。</summary>
    WithOwnDefinitions,

    /// <summary>用語集を読み込まないもの（FHIR 本体と JP Core 1.2.0 だけ）。</summary>
    WithoutTerminology,
}

/// <summary>
/// 検証器が本当に検査しているかを確かめる対照（わざと崩したデータ）。「誤りなし」が検証の素通りでないことを示すために使う。
/// </summary>
internal static class ControlCases
{
    /// <summary>(説明, 崩したデータ, 使う検証器, 期待)。</summary>
    public static IEnumerable<(string Label, Resource Resource, ControlValidator Validator, string Expectation)> Build(ZeroPatient sample, ZeroShortRecord record)
    {
        Patient Fresh(ExportLevel level) =>
            PatientMapping.Export(sample, level, FictionalData.InstitutionCode10).Entry.Select(e => e.Resource).OfType<Patient>().Last();

        var noIdentifier = Fresh(ExportLevel.JpPatientOnly);
        noIdentifier.Identifier.Clear();
        yield return ("JP_Patient：患者ID（identifier）なし", noIdentifier, ControlValidator.Standard, "誤り（JP_Patient は identifier 1..*）");

        var noValue = Fresh(ExportLevel.JpPatientOnly);
        noValue.Identifier[0].Value = null;
        noValue.Identifier[0].Period = new Period { Start = "2026-04-01" };
        yield return ("JP_Patient：identifier.value なし", noValue, ControlValidator.Standard, "誤り（JP_Patient は identifier.value 1..1。FHIR 本体では任意）");

        var postal = Fresh(ExportLevel.JpPatientOnly);
        postal.Address[0].PostalCode = "0000000";
        yield return ("JP_Patient：郵便番号をハイフンなし7桁", postal, ControlValidator.Standard, "JP Core の説明は「3桁-4桁」だが、制約として検査されるか");

        var wrongRepresentation = Fresh(ExportLevel.JpPatientOnly);
        wrongRepresentation.Name[1].Extension[0].Value = new Code("XYZ");
        yield return ("JP_Patient：氏名の表記の種別を一覧にない値", wrongRepresentation, ControlValidator.Standard, "誤り（EntityNameRepresentation は required）");

        var withExtensionNoDefinition = Fresh(ExportLevel.WithZeroExtensions);
        yield return ("独自の拡張つきの Patient を、拡張の定義なしで検証", withExtensionNoDefinition, ControlValidator.Standard, "定義のない拡張をどう扱うか");

        var badExtension = Fresh(ExportLevel.WithZeroExtensions);
        badExtension.Extension.First(e => e.Url == PatientMapping.IdentityLinkExtension).AddExtension("unknownPart", new FhirString("x"));
        yield return ("独自の拡張に、定義にない部分を足す", badExtension, ControlValidator.WithOwnDefinitions, "誤り（部分の一覧は閉じている）");

        var missingPart = Fresh(ExportLevel.WithZeroExtensions);
        missingPart.Extension.First(e => e.Url == PatientMapping.IdentityLinkExtension).RemoveExtension("reason");
        yield return ("独自の拡張から、必須の部分（理由）を除く", missingPart, ControlValidator.WithOwnDefinitions, "誤り（reason 1..1）");

        // contentType の束縛（MimeType）。値セット MimeType は urn:ietf:bcp:13 のコードを含むと定めるが、
        // 用語集 jpfhir-terminology.r4 2.2611.0 がこのコード体系を「content: complete・805件」の一覧として定義しており、
        // 検証器はその一覧と照らす。一覧にある書き方・ない書き方・MIME 型でない値を、用語集の有無の両方で試す。
        var contentTypes = new (string Value, string Note)[]
        {
            ("text/plain", "一覧にある"),
            ("text/plain;charset=UTF-8", "一覧にある（記録の書き出しで使う形）"),
            ("text/plain;charset=utf-8", "一覧にない（小文字）。FHIR 本体は charset などの引数を含めてよいとする"),
            ("text/plain; charset=UTF-8", "一覧にない（空白つき）"),
            ("text/plain;charset=Shift_JIS", "一覧にある"),
            ("TEXT/PLAIN", "一覧にない（大文字）。一覧の caseSensitive は false"),
            ("json", "一覧にあるが MIME 型ではない"),
            ("application/x-zero-nonexistent", "一覧にも登録にもない MIME 型"),
        };
        foreach (var (kind, kindLabel) in new[] { (ControlValidator.Standard, "用語集あり"), (ControlValidator.WithoutTerminology, "用語集なし") })
        {
            foreach (var (value, note) in contentTypes)
            {
                var doc = RecordMapping.Export(record);
                foreach (var c in doc.Content)
                {
                    c.Attachment.ContentType = value;
                }

                yield return ($"DocumentReference：contentType を {value}（{kindLabel}）", doc, kind, note);
            }
        }
    }
}
