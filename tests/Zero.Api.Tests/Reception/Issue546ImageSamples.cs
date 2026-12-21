using System.Buffers.Binary;
using System.Text;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 問診の画像（#546、設計メモ docs/specs/questionnaire-intake.md 3.3）の試験に使う、架空の画像のバイト列を組み立てる部品。
/// 画像の部品（依存部品）を足さず、JPEG・PNG の区画を手で並べる。画素はすべて 0 で、中身に患者の情報はない。
/// 付帯の情報（EXIF・XMP・ICC・COM・tEXt など）には、落ちたかを探すための印（KAKUU-…-MARK）を入れる。
/// </summary>
internal static class Issue546ImageSamples
{
    public const string ExifMark = "KAKUU-EXIF-GPS-MARK";
    public const string XmpMark = "KAKUU-XMP-MARK";
    public const string IccMark = "KAKUU-ICC-MARK";
    public const string ComMark = "KAKUU-COM-MARK";
    public const string JfxxMark = "KAKUU-JFXX-MARK";
    public const string ThumbMark = "KAKUU-THUMB";
    public const string PngTextMark = "KAKUU-PNG-TEXT-MARK";

    public static readonly string[] AllMarks = [ExifMark, XmpMark, IccMark, ComMark, JfxxMark, PngTextMark];

    // ---- JPEG ----

    public sealed record JpegOptions
    {
        public int Width { get; init; } = 8;
        public int Height { get; init; } = 8;
        public bool Jfif { get; init; } = true;
        public bool JfifThumbnail { get; init; }
        public bool Jfxx { get; init; }
        public int? ExifOrientation { get; init; }
        public bool Xmp { get; init; }
        public bool Icc { get; init; }
        public bool Comment { get; init; }
        public int? App14Length { get; init; }
        public byte SofMarker { get; init; } = 0xC0;
        public int Components { get; init; } = 1;
        public int Scans { get; init; } = 1;
        public byte[]? Trailer { get; init; }
        public byte[]? RawExifPayload { get; init; }
        public int ExtraEmptyAppSegments { get; init; }
    }

    public static byte[] Jpeg(JpegOptions? options = null)
    {
        var o = options ?? new JpegOptions();
        var b = new List<byte> { 0xFF, 0xD8 };
        if (o.Jfif)
        {
            var thumb = o.JfifThumbnail ? 2 : 0;
            var payload = new List<byte>();
            payload.AddRange("JFIF\0"u8.ToArray());
            payload.AddRange(new byte[] { 1, 2, 1, 0, 72, 0, 72, (byte)thumb, (byte)thumb });
            if (thumb > 0)
            {
                var pixels = new byte[3 * thumb * thumb];
                Encoding.ASCII.GetBytes(ThumbMark).AsSpan(0, Math.Min(ThumbMark.Length, pixels.Length)).CopyTo(pixels);
                payload.AddRange(pixels);
            }

            Segment(b, 0xE0, [.. payload]);
        }

        if (o.Jfxx) Segment(b, 0xE0, [.. "JFXX\0"u8.ToArray(), 0x10, .. Encoding.ASCII.GetBytes(JfxxMark)]);
        if (o.RawExifPayload is { } raw) Segment(b, 0xE1, raw);
        else if (o.ExifOrientation is { } orientation) Segment(b, 0xE1, ExifPayload(orientation));
        if (o.Xmp) Segment(b, 0xE1, [.. "http://ns.adobe.com/xap/1.0/\0"u8.ToArray(), .. Encoding.ASCII.GetBytes("<x:xmpmeta>" + XmpMark + "</x:xmpmeta>")]);
        if (o.Icc) Segment(b, 0xE2, [.. "ICC_PROFILE\0"u8.ToArray(), 1, 1, .. Encoding.ASCII.GetBytes(IccMark)]);
        if (o.App14Length is { } len14)
        {
            var app14 = new byte[len14 - 2];
            "Adobe"u8.ToArray().AsSpan(0, Math.Min(5, app14.Length)).CopyTo(app14);
            Segment(b, 0xEE, app14);
        }

        for (var i = 0; i < o.ExtraEmptyAppSegments; i++) Segment(b, 0xE3, []);
        if (o.Comment) Segment(b, 0xFE, Encoding.ASCII.GetBytes(ComMark));

        var dqt = new byte[65];
        dqt.AsSpan(1).Fill(1);
        Segment(b, 0xDB, dqt);

        var sof = new List<byte> { 8, (byte)(o.Height >> 8), (byte)o.Height, (byte)(o.Width >> 8), (byte)o.Width, (byte)o.Components };
        for (var c = 1; c <= o.Components; c++) sof.AddRange(new byte[] { (byte)c, 0x11, 0 });
        Segment(b, o.SofMarker, [.. sof]);

        // DC・AC とも、符号1つ（長さ1の "0"、記号 0x00）だけの表
        var table = new byte[16];
        table[0] = 1;
        Segment(b, 0xC4, [0x00, .. table, 0x00, 0x10, .. table, 0x00]);

        for (var s = 0; s < o.Scans; s++)
        {
            var sos = new List<byte> { (byte)o.Components };
            for (var c = 1; c <= o.Components; c++) sos.AddRange(new byte[] { (byte)c, 0x00 });
            sos.AddRange(new byte[] { 0, 63, 0 });
            Segment(b, 0xDA, [.. sos]);
            b.Add(0x3F); // DC の差 0（"0"）と AC の終わり（"0"）を、1で埋めた1バイト
        }

        b.Add(0xFF);
        b.Add(0xD9);
        if (o.Trailer is { } trailer) b.AddRange(trailer);
        return [.. b];
    }

    /// <summary>EXIF（TIFF の大きい方の並び）。IFD0 に画像の説明（印）と向きの2項目。</summary>
    public static byte[] ExifPayload(int orientation, uint? nextIfdOffset = null, ushort? entryCountOverride = null)
    {
        var description = Encoding.ASCII.GetBytes(ExifMark + "\0");
        var tiff = new List<byte> { 0x4D, 0x4D, 0x00, 0x2A, 0, 0, 0, 8 };
        tiff.AddRange(U16(entryCountOverride ?? 2));
        tiff.AddRange(U16(0x010E));
        tiff.AddRange(U16(2));
        tiff.AddRange(U32((uint)description.Length));
        tiff.AddRange(U32(8 + 2 + 24 + 4));
        tiff.AddRange(U16(0x0112));
        tiff.AddRange(U16(3));
        tiff.AddRange(U32(1));
        tiff.AddRange(U16((ushort)orientation));
        tiff.AddRange(U16(0));
        tiff.AddRange(U32(nextIfdOffset ?? 0));
        tiff.AddRange(description);
        return [.. "Exif\0\0"u8.ToArray(), .. tiff];
    }

    private static byte[] U16(ushort v)
    {
        var a = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(a, v);
        return a;
    }

    private static byte[] U32(uint v)
    {
        var a = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(a, v);
        return a;
    }

    private static void Segment(List<byte> b, byte marker, byte[] payload)
    {
        b.Add(0xFF);
        b.Add(marker);
        b.AddRange(U16((ushort)(payload.Length + 2)));
        b.AddRange(payload);
    }

    /// <summary>JPEG の区画（SOI から SOS の前まで）を辿って、マーカーと中身の組を返す（試験で保存したバイト列を読むため）。</summary>
    public static List<(byte Marker, byte[] Payload)> JpegSegments(byte[] jpeg)
    {
        var list = new List<(byte, byte[])>();
        Assert.True(jpeg.Length >= 4 && jpeg[0] == 0xFF && jpeg[1] == 0xD8, "保存したバイト列が SOI で始まらない");
        var i = 2;
        while (i + 4 <= jpeg.Length && jpeg[i] == 0xFF)
        {
            var marker = jpeg[i + 1];
            var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(i + 2));
            list.Add((marker, jpeg.AsSpan(i + 4, length - 2).ToArray()));
            if (marker == 0xDA) break;
            i += 2 + length;
        }

        return list;
    }

    /// <summary>APP1 の EXIF の IFD0 から向き（0x0112）を読む（どちらの並びでも）。</summary>
    public static int? OrientationOf(byte[] app1)
    {
        if (app1.Length < 14 || !app1.AsSpan(0, 6).SequenceEqual("Exif\0\0"u8)) return null;
        var t = app1.AsSpan(6);
        var big = t[0] == 0x4D;
        ushort R16(ReadOnlySpan<byte> s) => big ? BinaryPrimitives.ReadUInt16BigEndian(s) : BinaryPrimitives.ReadUInt16LittleEndian(s);
        uint R32(ReadOnlySpan<byte> s) => big ? BinaryPrimitives.ReadUInt32BigEndian(s) : BinaryPrimitives.ReadUInt32LittleEndian(s);
        var ifd = (int)R32(t[4..]);
        var count = R16(t[ifd..]);
        for (var e = 0; e < count; e++)
        {
            var entry = t.Slice(ifd + 2 + (12 * e), 12);
            if (R16(entry) == 0x0112) return R16(entry[8..]);
        }

        return null;
    }

    // ---- PNG ----

    public static byte[] Png(int width = 4, int height = 4, byte colorType = 2, IEnumerable<(string Type, byte[] Data)>? beforeIdat = null,
        IEnumerable<(string Type, byte[] Data)>? afterIdat = null, byte[]? trailer = null, bool corruptIdatCrc = false, int idatChunks = 1, byte interlace = 0)
    {
        var b = new List<byte>(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var ihdr = new List<byte>();
        ihdr.AddRange(U32((uint)width));
        ihdr.AddRange(U32((uint)height));
        ihdr.AddRange(new byte[] { 8, colorType, 0, 0, interlace });
        Chunk(b, "IHDR", [.. ihdr]);
        if (colorType == 3) Chunk(b, "PLTE", [0, 0, 0, 255, 255, 255]);
        foreach (var (type, data) in beforeIdat ?? []) Chunk(b, type, data);

        var bpp = colorType switch { 2 => 3, 6 => 4, 4 => 2, _ => 1 };
        var rows = Math.Min(height, 64);
        var raw = new byte[rows * (1 + (Math.Min(width, 64) * bpp))];
        var zlib = StoredZlib(raw);
        var per = Math.Max(1, (zlib.Length + idatChunks - 1) / idatChunks);
        for (var k = 0; k < idatChunks; k++)
        {
            var start = Math.Min(zlib.Length, k * per);
            var part = zlib.AsSpan(start, Math.Min(per, zlib.Length - start)).ToArray();
            Chunk(b, "IDAT", part, corrupt: corruptIdatCrc && k == 0);
        }

        foreach (var (type, data) in afterIdat ?? []) Chunk(b, type, data);
        Chunk(b, "IEND", []);
        if (trailer is not null) b.AddRange(trailer);
        return [.. b];
    }

    public static (string, byte[]) TextChunk() => ("tEXt", [.. "Comment\0"u8.ToArray(), .. Encoding.ASCII.GetBytes(PngTextMark)]);

    public static void Chunk(List<byte> b, string type, byte[] data, bool corrupt = false)
    {
        b.AddRange(U32((uint)data.Length));
        var typeBytes = Encoding.ASCII.GetBytes(type);
        b.AddRange(typeBytes);
        b.AddRange(data);
        var crc = Crc32([.. typeBytes, .. data]);
        b.AddRange(U32(corrupt ? crc ^ 0xFFFFFFFFu : crc));
    }

    /// <summary>PNG のチャンクの種類の並び（試験で保存したバイト列を読むため）。</summary>
    public static List<string> PngChunkTypes(byte[] png)
    {
        var list = new List<string>();
        var i = 8;
        while (i + 12 <= png.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(i));
            list.Add(Encoding.ASCII.GetString(png, i + 4, 4));
            i += 12 + length;
        }

        return list;
    }

    private static byte[] StoredZlib(byte[] raw)
    {
        var z = new List<byte> { 0x78, 0x01, 0x01 };
        z.AddRange(new[] { (byte)raw.Length, (byte)(raw.Length >> 8), (byte)~raw.Length, (byte)(~raw.Length >> 8) });
        z.AddRange(raw);
        uint a = 1, s = 0;
        foreach (var x in raw)
        {
            a = (a + x) % 65521;
            s = (s + a) % 65521;
        }

        z.AddRange(U32((s << 16) | a));
        return [.. z];
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }

        return t;
    }

    public static uint Crc32(byte[] data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var x in data) c = CrcTable[(c ^ x) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    // ---- 受けない形式の見本 ----

    public static byte[] Pdf() => "%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n"u8.ToArray();

    public static byte[] Gif() => [.. "GIF89a"u8.ToArray(), 1, 0, 1, 0, 0, 0, 0, 0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0, 2, 2, 0x44, 0x01, 0, 0x3B];

    public static byte[] Heic() => [0, 0, 0, 0x18, .. "ftypheic"u8.ToArray(), 0, 0, 0, 0, .. "mif1heic"u8.ToArray()];

    public static byte[] ZipTrailer() => [0x50, 0x4B, 0x03, 0x04, 0x14, 0, 0, 0, 0, 0, .. Enumerable.Repeat((byte)0, 20)];

    public static bool Contains(byte[] haystack, string mark) => haystack.AsSpan().IndexOf(Encoding.ASCII.GetBytes(mark)) >= 0;
}
