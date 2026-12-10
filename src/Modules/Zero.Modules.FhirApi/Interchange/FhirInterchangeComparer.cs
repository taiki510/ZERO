using System.Globalization;
using Zero.Modules.Patients;
using Zero.Modules.Records;

namespace Zero.Modules.FhirApi.Interchange;

/// <summary>
/// 書き出す前の写しと、書き出したものを読み直した写しを、docs/specs/fhir-interchange.md 5.4 の「一致」の項目ごとに比べる（6節の4）。
/// 食い違った項目の名前（値は入れない）を返す。取消した記録の S/O/A/P は書き出さないので比べない（3.5 の甲2）。
/// この比べは書き出しと読み直しが同じように誤る不具合を見つけられない（10節）。食い違う書き出しを渡さないための最後の守りで、変換の正しさの根拠ではない。
/// </summary>
internal static class FhirInterchangeComparer
{
    public static IReadOnlyList<string> Differences(PatientInterchangeSnapshot original, IReadOnlyList<RecordInterchangeSnapshot> originalRecords, FhirInterchangeReadResult read)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(originalRecords);
        ArgumentNullException.ThrowIfNull(read);
        var differences = new List<string>();
        if (read.Patient is not { } patient)
        {
            differences.Add("patient.unreadable");
            return differences;
        }

        if (patient.PatientId != original.PatientId)
        {
            differences.Add("patient.id");
        }

        if (patient.PatientNumber != original.PatientNumber)
        {
            differences.Add("patient.number");
        }

        Compare(original.Versions, patient.Versions, "patient.version", (a, b) => a == b, differences);
        Compare(original.Links, patient.Links, "patient.identity_link", (a, b) => a == b, differences);

        var expectedRecords = originalRecords.OrderBy(r => r.CreatedAt).ThenBy(r => r.RecordId.Value.ToString("D"), StringComparer.Ordinal).ToList();
        if (expectedRecords.Count != read.Records.Count)
        {
            differences.Add("record.count");
            return differences;
        }

        for (var i = 0; i < expectedRecords.Count; i++)
        {
            var a = expectedRecords[i];
            var b = read.Records[i];
            var at = "record[" + i.ToString(CultureInfo.InvariantCulture) + "]";
            if (a.RecordId != b.RecordId || a.PatientId != b.PatientId || a.EncounterId != b.EncounterId || a.RecordType != b.RecordType || a.Author != b.Author || a.CreatedAt != b.CreatedAt)
            {
                differences.Add(at + ".record");
            }

            if (a.Voiding != b.Voiding)
            {
                differences.Add(at + ".voiding");
            }

            var voided = a.Voiding is not null;
            Compare(a.Versions, b.Versions, at + ".version", (x, y) => voided ? x with { Subjective = "", Objective = "", Assessment = "", Plan = "" } == y : x == y, differences);
        }

        return differences;
    }

    private static void Compare<T>(IReadOnlyList<T> expected, IReadOnlyList<T> actual, string name, Func<T, T, bool> equal, List<string> differences)
    {
        if (expected.Count != actual.Count)
        {
            differences.Add(name + ".count");
            return;
        }

        for (var i = 0; i < expected.Count; i++)
        {
            if (!equal(expected[i], actual[i]))
            {
                differences.Add(name + "[" + i.ToString(CultureInfo.InvariantCulture) + "]");
            }
        }
    }
}
