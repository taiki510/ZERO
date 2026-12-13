using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace Zero.LabResultFiles;

/// <summary>
/// 検査結果のファイルを読む（docs/specs/lab-results-import.md 4節の zero-fictional-v1。この部品の中の定義が形式の正本）。
/// 入力はバイト列だけで、DB・ネットワーク・ファイル・時計を使わない。日付の決まりの基準（取り込む日）は口で受け取る（3.2）。
/// 1つでも決まりに合わない行があればファイル全体を拒む（全部か無しか。3.3）。照合できない行（指示の識別子・患者番号の書式違い）は拒まない（照合の側の理由になる）。
/// </summary>
public static class LabResultFileReader
{
    private const char FieldSeparator = ',';

    private static readonly string[] HeaderFields = ["recordType", "format", "formatVersion", "sourceCode", "senderBatchId", "createdAt"];

    private static readonly string[] ResultFields =
    [
        "recordType", "accessionNo", "orderRef", "patientNumber", "subjectName", "subjectNameKana", "birthDate", "sex", "collectionDate", "reportDate",
        "itemCode", "itemName", "valueKind", "value", "unit", "referenceLow", "referenceHigh", "referenceText", "labFlag",
    ];

    private static readonly string[] TrailerFields = ["recordType", "resultRowCount"];

    private static readonly DateOnly MinBirthDate = new(1900, 1, 1);

    /// <summary>ファイル全体を読み、4節のすべての決まりを確かめる。</summary>
    /// <param name="file">ファイルのバイト列（上限は <see cref="LabResultFileLimits.MaxFileBytes"/>）。</param>
    /// <param name="format">検査会社に登録した形式。</param>
    /// <param name="importDate">取り込む日（本体が DB の now() を日本の日付にしたもの）。報告日・生年月日の「取り込む日以前」の基準。</param>
    public static LabResultFileReadResult Read(ReadOnlySpan<byte> file, LabResultFileFormat format, DateOnly importDate)
    {
        if (format != LabResultFileFormat.ZeroFictionalV1)
        {
            throw new ArgumentOutOfRangeException(nameof(format));
        }

        if (file.IsEmpty)
        {
            return LabResultFileReadResult.Reject("file-empty");
        }

        if (file.Length > LabResultFileLimits.MaxFileBytes)
        {
            return LabResultFileReadResult.Reject("file-too-large");
        }

        // 配列に写してから読む（上限の 1 MiB までなので写しても小さい。読み取りだけの参照の添字は、許すものの一覧の外の型を参照するため使わない）。
        var bytes = file.ToArray();

        // 先頭の BOM は1つだけ読み飛ばす（4.1）。2つ目は見出し行の最初の欄の見えない文字として拒む。
        var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        if (!Utf8.IsValid(bytes.AsSpan(offset)))
        {
            return LabResultFileReadResult.Reject("encoding-invalid");
        }

        var text = Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        var lines = SplitLines(text);
        if (lines.Count == 0)
        {
            return LabResultFileReadResult.Reject("file-empty");
        }

        // 行の数の上限は、欄を分ける前に確かめる（見出しと終わりの2行を除いた数が結果の行の上限を超えれば拒む）。
        if (lines.Count > LabResultFileLimits.MaxResultRows + 2)
        {
            return LabResultFileReadResult.Reject("too-many-rows");
        }

        for (var i = 0; i < lines.Count; i++)
        {
            if (Encoding.UTF8.GetByteCount(lines[i]) > LabResultFileLimits.MaxLineBytes)
            {
                return LabResultFileReadResult.Reject("line-too-long", i + 1);
            }
        }

        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Length == 0)
            {
                return LabResultFileReadResult.Reject("empty-line", i + 1);
            }
        }

        // 見出し行（4.2）
        var header = lines[0].Split(FieldSeparator);
        if (header[0] != "H")
        {
            return LabResultFileReadResult.Reject(InvisibleOrControl(header[0]) ? "field-invalid" : "format-unknown", 1, InvisibleOrControl(header[0]) ? HeaderFields[0] : null);
        }

        if (header.Length != HeaderFields.Length)
        {
            return LabResultFileReadResult.Reject("field-count", 1);
        }

        if (FirstInvalidCharacterField(header, HeaderFields) is { } badHeaderField)
        {
            return LabResultFileReadResult.Reject("field-invalid", 1, badHeaderField);
        }

        if (header[1] != "ZLR")
        {
            return LabResultFileReadResult.Reject("format-unknown", 1, HeaderFields[1]);
        }

        if (header[2] != "1")
        {
            return LabResultFileReadResult.Reject("format-version-unsupported", 1, HeaderFields[2]);
        }

        if (!IsAsciiPattern(header[3], 2, 8, upper: true, lower: false, digit: true, hyphen: false))
        {
            return LabResultFileReadResult.Reject("field-invalid", 1, HeaderFields[3]);
        }

        if (!IsAsciiPattern(header[4], 1, 32, upper: true, lower: true, digit: true, hyphen: true))
        {
            return LabResultFileReadResult.Reject("field-invalid", 1, HeaderFields[4]);
        }

        if (!DateTimeOffset.TryParseExact(header[5], "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var createdAt))
        {
            return LabResultFileReadResult.Reject("field-invalid", 1, HeaderFields[5]);
        }

        // 終わりの行（4.4）。最後の行が T でなければ途中で切れたファイル。
        var lastLineNumber = lines.Count;
        var trailer = lines[^1].Split(FieldSeparator);
        if (lines.Count < 2 || trailer[0] != "T")
        {
            return LabResultFileReadResult.Reject("trailer-missing");
        }

        if (trailer.Length != TrailerFields.Length)
        {
            return LabResultFileReadResult.Reject("field-count", lastLineNumber);
        }

        if (!TryParseCount(trailer[1], out var declaredCount))
        {
            return LabResultFileReadResult.Reject("field-invalid", lastLineNumber, TrailerFields[1]);
        }

        // 結果の行（4.3）
        var rows = new List<ResultRow>();
        for (var i = 1; i < lines.Count - 1; i++)
        {
            var lineNumber = i + 1;
            var fields = lines[i].Split(FieldSeparator);
            if (fields[0] != "R")
            {
                return LabResultFileReadResult.Reject("field-invalid", lineNumber, ResultFields[0]);
            }

            if (fields.Length != ResultFields.Length)
            {
                return LabResultFileReadResult.Reject("field-count", lineNumber);
            }

            var parsed = ParseResultRow(fields, lineNumber, importDate, out var rejection);
            if (parsed is null)
            {
                return rejection!;
            }

            rows.Add(parsed);
        }

        if (rows.Count == 0)
        {
            return LabResultFileReadResult.Reject("trailer-count-mismatch", lastLineNumber, TrailerFields[1]);
        }

        if (rows.Count > LabResultFileLimits.MaxResultRows)
        {
            return LabResultFileReadResult.Reject("too-many-rows");
        }

        if (declaredCount != rows.Count)
        {
            return LabResultFileReadResult.Reject("trailer-count-mismatch", lastLineNumber, TrailerFields[1]);
        }

        // 報告ごとにまとめる（4.3 の下の決まり：同じ受付番号の行は2〜10の欄がすべて同じ、項目の符号は重ならない）。
        var order = new List<string>();
        var groups = new Dictionary<string, List<ResultRow>>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!groups.TryGetValue(row.Fields[1], out var group))
            {
                if (order.Count == LabResultFileLimits.MaxReports)
                {
                    return LabResultFileReadResult.Reject("too-many-reports", row.Line);
                }

                group = [];
                groups.Add(row.Fields[1], group);
                order.Add(row.Fields[1]);
            }
            else
            {
                var first = group[0];
                for (var f = 2; f <= 9; f++)
                {
                    if (!string.Equals(first.Fields[f], row.Fields[f], StringComparison.Ordinal))
                    {
                        return LabResultFileReadResult.Reject("report-inconsistent", row.Line, ResultFields[f]);
                    }
                }

                foreach (var other in group)
                {
                    if (string.Equals(other.Item.ItemCode, row.Item.ItemCode, StringComparison.Ordinal))
                    {
                        return LabResultFileReadResult.Reject("duplicate-item", row.Line, ResultFields[10]);
                    }
                }
            }

            group.Add(row);
        }

        var reports = new List<LabResultFileReport>(order.Count);
        foreach (var accession in order)
        {
            var group = groups[accession];
            var sorted = new List<ResultRow>(group);
            sorted.Sort((a, b) => string.CompareOrdinal(a.Item.ItemCode, b.Item.ItemCode));
            var canonical = new StringBuilder();
            var items = new List<LabResultFileItem>(sorted.Count);
            for (var k = 0; k < sorted.Count; k++)
            {
                if (k > 0)
                {
                    canonical.Append('\u001E');
                }

                for (var f = 1; f < ResultFields.Length; f++)
                {
                    if (f > 1)
                    {
                        canonical.Append('\u001F');
                    }

                    canonical.Append(sorted[k].Fields[f]);
                }

                items.Add(sorted[k].Item);
            }

            var head = group[0];
            reports.Add(new LabResultFileReport(head.Line, accession, head.Fields[2], head.Fields[3], head.Fields[4].Length == 0 ? null : head.Fields[4], head.Fields[5],
                head.BirthDate, head.Fields[7], head.CollectedOn, head.ReportedOn, items, canonical.ToString()));
        }

        return LabResultFileReadResult.Accept(new LabResultFile(header[3], header[4], createdAt, rows.Count, reports));
    }

    private sealed class ResultRow
    {
        public ResultRow(int line, string[] fields, DateOnly birthDate, DateOnly collectedOn, DateOnly reportedOn, LabResultFileItem item)
        {
            _line = line;
            _fields = fields;
            _birthDate = birthDate;
            _collectedOn = collectedOn;
            _reportedOn = reportedOn;
            _item = item;
        }

        private readonly int _line;


        public int Line => _line;

        private readonly string[] _fields;


        public string[] Fields => _fields;

        private readonly DateOnly _birthDate;


        public DateOnly BirthDate => _birthDate;

        private readonly DateOnly _collectedOn;


        public DateOnly CollectedOn => _collectedOn;

        private readonly DateOnly _reportedOn;


        public DateOnly ReportedOn => _reportedOn;

        private readonly LabResultFileItem _item;


        public LabResultFileItem Item => _item;
    }

    private static ResultRow? ParseResultRow(string[] f, int line, DateOnly importDate, out LabResultFileReadResult? rejection)
    {
        rejection = null;
        LabResultFileReadResult Bad(int index) => LabResultFileReadResult.Reject("field-invalid", line, ResultFields[index]);

        if (FirstInvalidCharacterField(f, ResultFields) is { } badField)
        {
            rejection = LabResultFileReadResult.Reject("field-invalid", line, badField);
            return null;
        }

        int? bad = null;
        if (!IsAsciiPattern(f[1], 1, 20, upper: true, lower: true, digit: true, hyphen: true))
        {
            bad = 1;
        }
        else if (CharacterCount(f[2]) > 64)
        {
            bad = 2;
        }
        else if (CharacterCount(f[3]) > 20)
        {
            bad = 3;
        }
        else if (CharacterCount(f[4]) > 100)
        {
            bad = 4;
        }
        else if (CharacterCount(f[5]) is < 1 or > 100)
        {
            bad = 5;
        }

        if (bad is { } b1)
        {
            rejection = Bad(b1);
            return null;
        }

        if (!TryParseDate(f[6], out var birth) || birth < MinBirthDate || birth > importDate)
        {
            rejection = Bad(6);
            return null;
        }

        if (f[7] is not ("M" or "F" or "U"))
        {
            rejection = Bad(7);
            return null;
        }

        if (!TryParseDate(f[9], out var reported) || reported > importDate)
        {
            rejection = Bad(9);
            return null;
        }

        if (!TryParseDate(f[8], out var collected) || collected < birth || collected > reported)
        {
            rejection = Bad(8);
            return null;
        }

        if (!IsAsciiPattern(f[10], 1, 16, upper: true, lower: true, digit: true, hyphen: false))
        {
            rejection = Bad(10);
            return null;
        }

        if (CharacterCount(f[11]) is < 1 or > 60)
        {
            rejection = Bad(11);
            return null;
        }

        LabResultValueKind kind;
        decimal? numeric = null;
        switch (f[12])
        {
            case "N":
                kind = LabResultValueKind.Numeric;
                if (!TryParseNumber(f[13], out var n))
                {
                    rejection = Bad(13);
                    return null;
                }

                numeric = n;
                break;
            case "T":
                kind = LabResultValueKind.Text;
                if (CharacterCount(f[13]) is < 1 or > 200)
                {
                    rejection = Bad(13);
                    return null;
                }

                break;
            default:
                rejection = Bad(12);
                return null;
        }

        if (CharacterCount(f[14]) > 20)
        {
            rejection = Bad(14);
            return null;
        }

        decimal? low = null;
        decimal? high = null;
        if (f[15].Length > 0)
        {
            if (!TryParseNumber(f[15], out var l))
            {
                rejection = Bad(15);
                return null;
            }

            low = l;
        }

        if (f[16].Length > 0)
        {
            if (!TryParseNumber(f[16], out var h))
            {
                rejection = Bad(16);
                return null;
            }

            high = h;
        }

        if (low is { } lo && high is { } hi && lo > hi)
        {
            rejection = Bad(16);
            return null;
        }

        if (CharacterCount(f[17]) > 60)
        {
            rejection = Bad(17);
            return null;
        }

        if (f[18] is not ("" or "H" or "L" or "HH" or "LL" or "A" or "P"))
        {
            rejection = Bad(18);
            return null;
        }

        var item = new LabResultFileItem(line, f[10], f[11], kind, f[13], numeric, f[14], low, high, f[17], f[18]);
        return new ResultRow(line, f, birth, collected, reported, item);
    }

    /// <summary>LF か CRLF で行に分ける。最後の行の後の改行はあってもなくてもよい。</summary>
    private static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        var start = 0;
        while (start < text.Length)
        {
            var end = text.IndexOf('\n', start);
            if (end < 0)
            {
                lines.Add(text[start..]);
                break;
            }

            var lineEnd = end > start && text[end - 1] == '\r' ? end - 1 : end;
            lines.Add(text[start..lineEnd]);
            start = end + 1;
        }

        return lines;
    }

    /// <summary>
    /// 欄の中に許さない文字があれば、その欄の名前（4.1）：制御文字（U+0000〜U+001F・U+007F〜U+009F。タブ・CR を含む）、二重引用符、
    /// 見えない・向きを変える文字（一般カテゴリ Cf）、行と段落の区切り（Zl・Zp）。
    /// </summary>
    private static string? FirstInvalidCharacterField(string[] fields, string[] names)
    {
        for (var i = 0; i < fields.Length && i < names.Length; i++)
        {
            if (InvisibleOrControl(fields[i]))
            {
                return names[i];
            }
        }

        return null;
    }

    private static bool InvisibleOrControl(string value)
    {
        foreach (var rune in value.EnumerateRunes())
        {
            var v = rune.Value;
            if (v < 0x20 || (v >= 0x7F && v <= 0x9F) || v == '"')
            {
                return true;
            }

            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>文字の数（Unicode の符号位置の数。DB の char_length と同じ数え方）。</summary>
    private static int CharacterCount(string value)
    {
        var count = 0;
        foreach (var unused in value.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    private static bool IsAsciiPattern(string value, int min, int max, bool upper, bool lower, bool digit, bool hyphen)
    {
        if (value.Length < min || value.Length > max)
        {
            return false;
        }

        foreach (var c in value)
        {
            var ok = (upper && c is >= 'A' and <= 'Z') || (lower && c is >= 'a' and <= 'z') || (digit && c is >= '0' and <= '9') || (hyphen && c == '-');
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseDate(string value, out DateOnly date) =>
        value.Length == 10 && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date) || Fail(out date);

    private static bool Fail(out DateOnly date)
    {
        date = default;
        return false;
    }

    /// <summary>10進の件数（0〜99999999。先頭の0・符号・空白を許さない）。</summary>
    private static bool TryParseCount(string value, out int count)
    {
        count = 0;
        if (value.Length is 0 or > 8 || (value.Length > 1 && value[0] == '0'))
        {
            return false;
        }

        foreach (var c in value)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }

            count = (count * 10) + (c - '0');
        }

        return true;
    }

    /// <summary>
    /// 数の書式 ^-?(0|[1-9][0-9]{0,8})(\.[0-9]{1,6})?\z（4.3 の14）を手で確かめ、通ったものだけを decimal にする。
    /// 指数・桁区切り・全角の数字・+・&lt; を許さない（正規表現の $ の教訓を避けるため、終わりまで1文字ずつ見る）。
    /// </summary>
    private static bool TryParseNumber(string value, out decimal number)
    {
        number = 0;
        var i = 0;
        if (i < value.Length && value[i] == '-')
        {
            i++;
        }

        var intStart = i;
        while (i < value.Length && value[i] is >= '0' and <= '9')
        {
            i++;
        }

        var intLength = i - intStart;
        if (intLength == 0 || intLength > 9 || (intLength > 1 && value[intStart] == '0'))
        {
            return false;
        }

        if (i < value.Length)
        {
            if (value[i] != '.')
            {
                return false;
            }

            i++;
            var fracStart = i;
            while (i < value.Length && value[i] is >= '0' and <= '9')
            {
                i++;
            }

            var fracLength = i - fracStart;
            if (fracLength is 0 or > 6 || i != value.Length)
            {
                return false;
            }
        }

        return decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number);
    }
}
