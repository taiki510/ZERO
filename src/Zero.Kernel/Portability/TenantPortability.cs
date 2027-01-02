using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Kernel.Identifiers;

namespace Zero.Kernel.Portability;

/// <summary>
/// 書き出しの形の項目の種類（docs/specs/tenant-export.md 5.3節）。1つの種類が1つのファイルになる。
/// <paramref name="Fields"/> は JSON の項目名で、書き出しの照会の列の順と同じ順に並べる（照会の列を左から順にこの名前で書く）。
/// <paramref name="SinceFormatVersion"/> は、この種類を足した形の版（5.4節）。それより前の版の書き出しにはこのファイルがなく、取り込みでは0件として読む。
/// <paramref name="FieldsSinceFormatVersion"/> は、後の版で既にある種類に足した項目と、足した形の版（例：#368 で受付に足した appointmentId は版3）。
/// それより前の版の書き出しの行にはその項目がなく、取り込みでは null として読む（今の版の形に直して入れる。5.4節）。その版より前を名乗る行にその項目があれば、
/// 知らない項目として拒む。
/// </summary>
public sealed record PortableItemType(
    string Name, string Path, IReadOnlyList<string> Fields, int SinceFormatVersion = 1, IReadOnlyDictionary<string, int>? FieldsSinceFormatVersion = null, bool Blob = false)
{
    /// <summary>
    /// バイト列の項目の種類（<see cref="Blob"/> が真）。<see cref="Path"/> はフォルダ（末尾の / まで）で、1件1ファイルを「フォルダ＋名前（小文字の UUID）」に置く。
    /// 目録の files には1件ごとに1行（count はバイト数）を書く。0件なら目録に行がない（#546、docs/specs/questionnaire-intake.md 11節、tenant-export.md 24節）。
    /// </summary>
    public static PortableItemType BlobFolder(string name, string folder, int sinceFormatVersion) =>
        new(name, folder.EndsWith('/') ? folder : throw new ArgumentException("フォルダは / で終えてください。", nameof(folder)), [], sinceFormatVersion, Blob: true);

    /// <summary>その形の版の書き出しの行にある項目。</summary>
    public IReadOnlyList<string> FieldsIn(int formatVersion) =>
        FieldsSinceFormatVersion is null ? Fields : Fields.Where(f => !FieldsSinceFormatVersion.TryGetValue(f, out var since) || since <= formatVersion).ToList();
}

/// <summary>
/// 医療機関単位の書き出しと取り込みの口（docs/specs/tenant-export.md 3節、ADR-0028 の決定2・7）。各モジュールが自分の項目の種類を受け持つ。
/// 医療機関は <see cref="Tenancy.ITenantContext"/> からだけ決まり、どのメソッドも医療機関を引数に取らない（8節の6。試験が確かめる）。
/// 読み書きは作業の単位（<see cref="Data.IUnitOfWork"/>）の接続とトランザクションで行う（行単位のセキュリティの内側）。
/// </summary>
public interface ITenantPortableSection
{
    /// <summary>部分の名前（例："patients"）。目録の scope.included に書く。</summary>
    string Section { get; }

    /// <summary>この部分の項目の種類。</summary>
    IReadOnlyList<PortableItemType> ItemTypes { get; }

    /// <summary>読み取りだけのトランザクションの中で、項目の種類ごとに行を書く（5.3節の並べ方の順）。</summary>
    Task ExportAsync(IPortableWriter writer, CancellationToken cancellationToken);

    /// <summary>
    /// 何かを書く前の確かめ（6.2節の1〜3）。DB には触れない。反していれば <see cref="PortableImportException"/>。
    /// </summary>
    Task ValidateAsync(IPortableReader reader, CancellationToken cancellationToken);

    /// <summary>
    /// 取り込みのトランザクションの中で、行を型に読んで確かめ（3.3節）、入れる（6.2節の5）。反していれば <see cref="PortableImportException"/>。
    /// 呼ぶ側がトランザクションを取り消す。
    /// </summary>
    Task ImportAsync(IPortableReader reader, CancellationToken cancellationToken);

    /// <summary>
    /// 取り込みで拒まずに入れ、知らせる食い違い（3.1節。例：docs/specs/appointments.md 5.3節の reception.appointment_encounter_cancelled）。
    /// <see cref="ImportAsync"/> の後に読む。値・患者の情報は持たない（行のIDと規則の符号だけ）。
    /// </summary>
    IReadOnlyList<PortableNotice> Notices => [];
}

/// <summary>
/// 取り込みで拒まずに入れた食い違いの知らせ。<paramref name="ItemType"/> の行 <paramref name="Id"/> が、規則 <paramref name="Rule"/> に当たる。値は持たない。
/// 行に結び付かない知らせ（書き出し全体についての知らせ。例：古い版の書き出しに処方がない。tenant-export.md 15.5 の最後）は <paramref name="Id"/> が null で、
/// 当たった行の件数だけを <paramref name="Count"/> に持つことがある。
/// </summary>
public sealed record PortableNotice(string ItemType, Guid? Id, string Rule, long? Count = null);

/// <summary>書き出しの書き手（Zero.Api の運用者の手順が作る）。</summary>
public interface IPortableWriter
{
    /// <summary>
    /// 照会の結果を、その項目の種類のファイルに1行ずつ書く。列の順は <see cref="PortableItemType.Fields"/> の順。
    /// 値は 3.2節の決まりで書く（日時は UTC・マイクロ秒の6桁、UUID は小文字、bytea は小文字の16進、配列は文字列の配列）。
    /// </summary>
    Task WriteAsync(PortableItemType itemType, DbDataReader rows, CancellationToken cancellationToken);

    /// <summary>
    /// バイト列の項目の種類（<see cref="PortableItemType.Blob"/>）に1件を書く。名前は ID（小文字の UUID の文字）だけ。中身は流して書き、全部を記憶に読まない。
    /// </summary>
    Task WriteBlobAsync(PortableItemType itemType, Guid id, Stream content, CancellationToken cancellationToken);

    /// <summary>目録に、部分ごとの情報を足す（例：監査の記録庫の末尾。5.2節の auditArchive）。</summary>
    void SetManifestEntry(string name, JsonNode value);
}

/// <summary>目録にあるバイト列の1件（<see cref="PortableItemType.Blob"/>）。</summary>
public sealed record PortableBlob(string ItemType, string Path, Guid Id, long Size, string Sha256);

/// <summary>取り込みの読み手。ファイルの行は、目録の確かめと項目の名前の確かめ（5.4節）を通ったもの。</summary>
public interface IPortableReader
{
    /// <summary>その項目の種類の行（ファイルの順）。</summary>
    IReadOnlyList<PortableRow> Rows(PortableItemType itemType);

    /// <summary>バイト列の項目の種類の、目録にある件（ID・バイト数・SHA-256）。目録の確かめ（ファイルの有無）を通ったもの。</summary>
    IReadOnlyList<PortableBlob> Blobs(PortableItemType itemType);

    /// <summary>1件のバイト列を読み、目録のバイト数・SHA-256 と照らす（違えば file.hash_mismatch）。</summary>
    Task<byte[]> ReadBlobAsync(PortableBlob blob, CancellationToken cancellationToken);

    /// <summary>目録の項目（例：auditArchive）。なければ null。</summary>
    JsonNode? ManifestEntry(string name);
}

/// <summary>
/// 取り込みを拒む理由。値は持たず、どのファイルの何行目の、どの項目が、どの規則に反したかだけを持つ（3.1節。患者の情報を出さない）。
/// </summary>
public sealed class PortableImportException : Exception
{
    public PortableImportException()
        : this("-", null, null, "unknown")
    {
    }

    public PortableImportException(string message)
        : this("-", null, null, message)
    {
    }

    public PortableImportException(string message, Exception innerException)
        : base(message, innerException)
    {
        Path = "-";
        Rule = message;
    }

    public PortableImportException(string path, int? line, string? field, string rule)
        : base(Describe(path, line, field, rule))
    {
        Path = path;
        Line = line;
        Field = field;
        Rule = rule;
    }

    /// <summary>ファイル（目録なら manifest.json）。</summary>
    public string Path { get; }

    /// <summary>1から数えた行の番号。ファイル全体の規則なら null。</summary>
    public int? Line { get; }

    /// <summary>項目の名前。行全体の規則なら null。</summary>
    public string? Field { get; }

    /// <summary>規則の符号（例：reference.missing、role.not_held_at_time）。</summary>
    public string Rule { get; }

    private static string Describe(string path, int? line, string? field, string rule) =>
        $"取り込みを拒みました：{path}" + (line is { } l ? $" の {l} 行目" : string.Empty) + (field is null ? string.Empty : $" の項目 {field}") + $" が規則 {rule} に反しています。";
}

/// <summary>
/// 書き出しを拒む理由（tenant-export.md 14.2・14.8。例：作れないはずの M2.5 の形の送信の行がある）。値は持たず、規則の符号と件数だけを持つ。
/// 投げると、呼ぶ側は何も書き出さずに（一時フォルダを消し、監査に書き出しを残さずに）失敗する。
/// </summary>
public sealed class PortableExportRefusedException : Exception
{
    public PortableExportRefusedException()
        : this("unknown", 0)
    {
    }

    public PortableExportRefusedException(string message)
        : this(message, 0)
    {
    }

    public PortableExportRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
        Rule = message;
    }

    public PortableExportRefusedException(string rule, long count)
        : base($"書き出しを拒みました：規則 {rule} に当たる行が {count} 件あります。")
    {
        Rule = rule;
        Count = count;
    }

    /// <summary>規則の符号（例：billing_link.legacy_submission_present）。</summary>
    public string Rule { get; }

    /// <summary>当たった行の数。</summary>
    public long Count { get; }
}

/// <summary>取り込む1行。型に読むときに、形の誤りを <see cref="PortableImportException"/> にする（値は例外に入れない）。</summary>
public sealed class PortableRow
{
    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";
    private readonly JsonObject _values;

    public PortableRow(string path, int line, JsonObject values)
    {
        Path = path;
        Line = line;
        _values = values ?? throw new ArgumentNullException(nameof(values));
    }

    public string Path { get; }

    public int Line { get; }

    /// <summary>この行の、この項目の規則の違反。</summary>
    public PortableImportException Violation(string field, string rule) => new(Path, Line, field, rule);

    /// <summary>時計のずれの幅を使う確かめ（<see cref="ImportClockTolerance"/>）に渡す、この行の出どころ。ID は、読める UUID のときだけ入れる（知らせにほかの文字を出さない）。</summary>
    public PortableRowSource Source(string field, string rule) =>
        new(Path, Line, field, rule, _values["id"] is JsonValue v && v.TryGetValue<string>(out var s) && System.Guid.TryParseExact(s, "D", out var id) ? id : null);

    public bool IsNull(string field) => _values[field] is null;

    public string Text(string field) => NullableText(field) ?? throw Violation(field, "value.required");

    public string? NullableText(string field) => _values[field] switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => throw Violation(field, "value.not_text"),
    };

    public long Number(string field) => NullableNumber(field) ?? throw Violation(field, "value.required");

    public long? NullableNumber(string field) => _values[field] switch
    {
        null => null,
        JsonValue v when v.TryGetValue<long>(out var n) => n,
        _ => throw Violation(field, "value.not_integer"),
    };

    public int Number32(string field)
    {
        var value = Number(field);
        return value is >= int.MinValue and <= int.MaxValue ? (int)value : throw Violation(field, "value.out_of_range");
    }

    public short Number16(string field)
    {
        var value = Number(field);
        return value is >= short.MinValue and <= short.MaxValue ? (short)value : throw Violation(field, "value.out_of_range");
    }

    public bool Bool(string field) => _values[field] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : throw Violation(field, "value.not_boolean");

    public Guid Uuid(string field) => NullableUuid(field) ?? throw Violation(field, "value.required");

    /// <summary>小文字・ハイフンつきの UUID（3.2節）。空の UUID は拒む。</summary>
    public Guid? NullableUuid(string field)
    {
        var text = NullableText(field);
        if (text is null)
        {
            return null;
        }

        return System.Guid.TryParseExact(text, "D", out var value) && value != System.Guid.Empty && string.Equals(text, value.ToString("D"), StringComparison.Ordinal)
            ? value
            : throw Violation(field, "value.not_uuid");
    }

    /// <summary>識別子の型に読む（素の Guid のまま DB に渡さない。6.2節の5）。</summary>
    public T Id<T>(string field)
        where T : struct, IGuidIdentifier<T> => T.From(Uuid(field));

    public T? NullableId<T>(string field)
        where T : struct, IGuidIdentifier<T> => NullableUuid(field) is { } value ? T.From(value) : null;

    /// <summary>UTC の RFC 3339 で、秒の小数が6桁（3.2節）。</summary>
    public DateTime Timestamp(string field) => NullableTimestamp(field) ?? throw Violation(field, "value.required");

    public DateTime? NullableTimestamp(string field)
    {
        var text = NullableText(field);
        if (text is null)
        {
            return null;
        }

        return DateTime.TryParseExact(text, TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var value)
            ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : throw Violation(field, "value.not_timestamp");
    }

    public DateOnly Date(string field)
    {
        var text = Text(field);
        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value) ? value : throw Violation(field, "value.not_date");
    }

    /// <summary>整数の配列（例：処方の確定の acknowledgedNoteLines。tenant-export.md 15.4）。JSON の整数でない要素は拒む。</summary>
    public long[] NumberArray(string field)
    {
        if (_values[field] is not JsonArray array)
        {
            throw Violation(field, "value.not_array");
        }

        var result = new long[array.Count];
        for (var i = 0; i < array.Count; i++)
        {
            result[i] = array[i] is JsonValue v && v.TryGetValue<long>(out var n) ? n : throw Violation(field, "value.not_integer");
        }

        return result;
    }

    public string[] TextArray(string field)
    {
        if (_values[field] is not JsonArray array)
        {
            throw Violation(field, "value.not_array");
        }

        var result = new string[array.Count];
        for (var i = 0; i < array.Count; i++)
        {
            result[i] = array[i] is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw Violation(field, "value.not_text");
        }

        return result;
    }

    /// <summary>文字列の配列。null は null のまま（空の配列と区別する。tenant-export.md 14.4）。</summary>
    public string[]? NullableTextArray(string field) => _values[field] is null ? null : TextArray(field);

    /// <summary>UUID の配列（小文字・ハイフンつき）。null は null のまま（空の配列と区別する。tenant-export.md 14.4）。</summary>
    public Guid[]? NullableUuidArray(string field)
    {
        if (_values[field] is null)
        {
            return null;
        }

        var texts = TextArray(field);
        var result = new Guid[texts.Length];
        for (var i = 0; i < texts.Length; i++)
        {
            result[i] = System.Guid.TryParseExact(texts[i], "D", out var value) && value != System.Guid.Empty && string.Equals(texts[i], value.ToString("D"), StringComparison.Ordinal)
                ? value
                : throw Violation(field, "value.not_uuid");
        }

        return result;
    }

    /// <summary>時刻だけの値 <c>HH:mm:ss</c>（tenant-export.md 14.4。DB の値に秒の小数があれば、その桁も読む）。</summary>
    public TimeOnly? NullableTime(string field)
    {
        var text = NullableText(field);
        if (text is null)
        {
            return null;
        }

        // DB の time の文字列の形（秒の小数は、あるときだけ1〜6桁）。
        return TimeOnly.TryParseExact(text, ["HH:mm:ss", "HH:mm:ss.FFFFFF"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var value) && !text.EndsWith('.')
            ? value
            : throw Violation(field, "value.not_time");
    }

    /// <summary>
    /// 小数点以下4桁の10進の文字列（例："0.5000"。tenant-export.md 14.4）。JSON の数は受けない（読み手が2進の浮動小数に丸めうるため）。
    /// 整数部は1〜10桁。形を確かめるだけで、範囲は呼ぶ側の専用の型が確かめる。
    /// </summary>
    public decimal? NullableDecimal4(string field)
    {
        var text = NullableText(field);
        if (text is null)
        {
            return null;
        }

        var dot = text.IndexOf('.', StringComparison.Ordinal);
        if (dot is < 1 or > 10 || text.Length != dot + 5 || !text.Where((c, i) => i != dot).All(char.IsAsciiDigit))
        {
            throw Violation(field, "value.not_decimal");
        }

        return decimal.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }

    /// <summary>小文字の16進（3.2節）。</summary>
    public byte[] Hex(string field)
    {
        var text = Text(field);
        if (text.Length % 2 != 0 || text.Any(c => c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f'))))
        {
            throw Violation(field, "value.not_hex");
        }

        return Convert.FromHexString(text);
    }

    public IPAddress? NullableInet(string field)
    {
        var text = NullableText(field);
        if (text is null)
        {
            return null;
        }

        return IPAddress.TryParse(text, out var address) ? address : throw Violation(field, "value.not_inet");
    }
}
