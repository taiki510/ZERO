using System;
using System.Buffers.Binary;

namespace Zero.ImageFiles;

/// <summary>
/// 画像のバイト列を、区画（JPEG）・チャンク（PNG）の構造だけ辿って確かめ、付帯の情報を落とす（設計メモ 3.3）。
/// 復号も展開もしない。再帰を使わず、記憶の確保は入力の長さ以下の出力の写しと数十バイトだけ、どの繰り返しも1回ごとに読む位置が前へ進む。
/// 同じ道を2回辿る：1回目で確かめて出力の長さと向きを決め、2回目で出力に写す（道が同じなので2回目は失敗しない）。
/// </summary>
public static class ImageFileInspector
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>確かめる。DB・医療機関・患者の情報を受け取らず、時計を読まない。例外を投げずに結果を返す。</summary>
    public static ImageInspectionResult Inspect(ReadOnlySpan<byte> file, ImageLimits limits)
    {
        if (limits is null) return new ImageRejection(ImageRejectionCode.Unreadable);
        if (file.Length == 0) return new ImageRejection(ImageRejectionCode.FormatUnsupported);
        if (file.Length > limits.MaxBytes) return new ImageRejection(ImageRejectionCode.Unreadable);

        // 入力を1回だけ写して、内部は Span で辿る（ReadOnlySpan の添字は ref readonly で、許す型の一覧の外の InAttribute を参照するため。写しは入力の長さだけ）
        Span<byte> copy = file.ToArray();
        if (copy.Length >= 2 && copy[0] == 0xFF && copy[1] == 0xD8) return InspectJpeg(copy, limits);
        if (copy.Length >= 8 && copy[..8].SequenceEqual(PngSignature)) return InspectPng(copy, limits);
        return new ImageRejection(ImageRejectionCode.FormatUnsupported);
    }

    // ---- 出力 ----

    /// <summary>出力に写す（無効なら長さだけ数える）。</summary>
    private ref struct Writer
    {
        private readonly Span<byte> _out;
        private readonly bool _on;

        public Writer(Span<byte> output, bool on)
        {
            _out = output;
            _on = on;
            Position = 0;
        }

        public int Position { get; private set; }

        public void Put(ReadOnlySpan<byte> bytes)
        {
            if (_on) bytes.CopyTo(_out[Position..]);
            Position += bytes.Length;
        }
    }

    // ---- JPEG ----

    private const int JfifAppLength = 18; // FF E0、長さ 16
    private const int OrientationAppLength = 36; // FF E1、長さ 34

    private struct JpegFacts
    {
        public bool HasJfif;
        public byte VersionMajor;
        public byte VersionMinor;
        public byte Units;
        public ushort DensityX;
        public ushort DensityY;
        public bool ExifSeen;
        public int Orientation;
        public int Width;
        public int Height;
    }

    private static ImageInspectionResult InspectJpeg(Span<byte> file, ImageLimits limits)
    {
        var facts = new JpegFacts { Orientation = 1 };
        var counter = new Writer(Span<byte>.Empty, on: false);
        var code = WalkJpeg(file, limits, ref facts, ref counter);
        if (code is { } rejected) return new ImageRejection(rejected);

        var header = 2 + (facts.HasJfif ? JfifAppLength : 0) + (facts.Orientation != 1 ? OrientationAppLength : 0);
        var output = new byte[header + counter.Position];
        output[0] = 0xFF;
        output[1] = 0xD8;
        var at = 2;
        if (facts.HasJfif)
        {
            var app0 = output.AsSpan(at, JfifAppLength);
            app0[0] = 0xFF;
            app0[1] = 0xE0;
            BinaryPrimitives.WriteUInt16BigEndian(app0[2..], 16);
            "JFIF\0"u8.CopyTo(app0[4..]);
            app0[9] = facts.VersionMajor;
            app0[10] = facts.VersionMinor;
            app0[11] = facts.Units;
            BinaryPrimitives.WriteUInt16BigEndian(app0[12..], facts.DensityX);
            BinaryPrimitives.WriteUInt16BigEndian(app0[14..], facts.DensityY);
            app0[16] = 0; // 見本の画像の幅
            app0[17] = 0; // 見本の画像の高さ
            at += JfifAppLength;
        }

        if (facts.Orientation != 1)
        {
            var app1 = output.AsSpan(at, OrientationAppLength);
            app1[0] = 0xFF;
            app1[1] = 0xE1;
            BinaryPrimitives.WriteUInt16BigEndian(app1[2..], 34);
            "Exif\0\0"u8.CopyTo(app1[4..]);
            var tiff = app1[10..];
            tiff[0] = 0x4D; // MM（大きい方の並び）
            tiff[1] = 0x4D;
            BinaryPrimitives.WriteUInt16BigEndian(tiff[2..], 42);
            BinaryPrimitives.WriteUInt32BigEndian(tiff[4..], 8);
            BinaryPrimitives.WriteUInt16BigEndian(tiff[8..], 1); // 項目は向きの1つ
            BinaryPrimitives.WriteUInt16BigEndian(tiff[10..], 0x0112);
            BinaryPrimitives.WriteUInt16BigEndian(tiff[12..], 3); // SHORT
            BinaryPrimitives.WriteUInt32BigEndian(tiff[14..], 1);
            BinaryPrimitives.WriteUInt16BigEndian(tiff[18..], (ushort)facts.Orientation);
            BinaryPrimitives.WriteUInt16BigEndian(tiff[20..], 0);
            BinaryPrimitives.WriteUInt32BigEndian(tiff[22..], 0); // 次の IFD はない
            at += OrientationAppLength;
        }

        var second = new JpegFacts { Orientation = 1 };
        var writer = new Writer(output.AsSpan(at), on: true);
        WalkJpeg(file, limits, ref second, ref writer);
        return new InspectedImage(ImageFormat.Jpeg, facts.Width, facts.Height, facts.Orientation, output);
    }

    /// <summary>
    /// SOI の後から EOI までを辿る。残す区画（APP14・DQT・DHT・DRI・SOF・SOS と符号化された部分・EOI）だけを writer に写す。
    /// APP0（JFIF）と APP1（EXIF）は facts に読み取るだけで写さない（呼び手が組み直して先頭に置く）。
    /// </summary>
    private static ImageRejectionCode? WalkJpeg(Span<byte> f, ImageLimits limits, ref JpegFacts facts, ref Writer w)
    {
        const ImageRejectionCode U = ImageRejectionCode.Unreadable;
        var i = 2;
        int segments = 0, scans = 0, quantTables = 0, huffmanTables = 0, components = 0;
        bool sofSeen = false, progressive = false;
        int quantDefined = 0, dcDefined = 0, acDefined = 0;
        Span<byte> componentIds = stackalloc byte[3];
        Span<byte> componentQuant = stackalloc byte[3];

        while (true)
        {
            if (i >= f.Length || f[i] != 0xFF) return U;
            while (i < f.Length && f[i] == 0xFF) i++; // マーカーの前の埋めの FF（写さない）
            if (i >= f.Length) return U;
            var marker = f[i];
            i++;

            if (marker == 0xD9)
            {
                if (scans == 0 || i != f.Length) return U; // EOI の後にバイトがない
                w.Put([0xFF, 0xD9]);
                return null;
            }

            if (++segments > limits.MaxJpegSegments) return U;
            if (marker is 0x00 or 0x01 or 0xD8 || marker is >= 0xD0 and <= 0xD7) return U;
            if (i + 2 > f.Length) return U;
            int length = BinaryPrimitives.ReadUInt16BigEndian(f.Slice(i, 2));
            if (length < 2 || length > f.Length - i) return U;
            var payload = f.Slice(i + 2, length - 2);
            var whole = f.Slice(i - 2, length + 2);
            var next = i + length;

            switch (marker)
            {
                case 0xE0:
                    if (!facts.HasJfif && payload.Length >= 14 && payload[..5].SequenceEqual("JFIF\0"u8))
                    {
                        facts.HasJfif = true;
                        facts.VersionMajor = payload[5];
                        facts.VersionMinor = payload[6];
                        facts.Units = payload[7];
                        facts.DensityX = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(8, 2));
                        facts.DensityY = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(10, 2));
                    }

                    break; // 元の APP0（見本の画像・JFXX）は写さない
                case 0xE1:
                    if (!facts.ExifSeen && payload.Length >= 6 && payload[..6].SequenceEqual("Exif\0\0"u8))
                    {
                        facts.ExifSeen = true;
                        facts.Orientation = ReadOrientation(payload[6..], limits);
                    }

                    break; // EXIF・XMP は写さない
                case 0xEE:
                    if (length != 14) return U;
                    if (payload[..5].SequenceEqual("Adobe"u8)) w.Put(whole);
                    break;
                case >= 0xE2 and <= 0xEF:
                case 0xFE:
                    break; // ほかの APP・COM は落とす
                case 0xDB:
                    {
                        if (payload.Length == 0) return U;
                        var k = 0;
                        while (k < payload.Length)
                        {
                            var pq = payload[k] >> 4;
                            var tq = payload[k] & 0x0F;
                            if (pq > 1 || tq > 3) return U;
                            var size = pq == 0 ? 64 : 128;
                            if (size > payload.Length - k - 1) return U;
                            if (++quantTables > limits.MaxJpegTables) return U;
                            quantDefined |= 1 << tq;
                            k += 1 + size;
                        }

                        w.Put(whole);
                        break;
                    }

                case 0xC4:
                    {
                        if (payload.Length == 0) return U;
                        var k = 0;
                        while (k < payload.Length)
                        {
                            if (payload.Length - k < 17) return U;
                            var tc = payload[k] >> 4;
                            var th = payload[k] & 0x0F;
                            if (tc > 1 || th > 3) return U;
                            var symbols = 0;
                            for (var j = 1; j <= 16; j++) symbols += payload[k + j];
                            if (symbols == 0 || symbols > 256 || symbols > payload.Length - k - 17) return U;
                            if (++huffmanTables > limits.MaxJpegTables) return U;
                            if (tc == 0) dcDefined |= 1 << th;
                            else acDefined |= 1 << th;
                            k += 17 + symbols;
                        }

                        w.Put(whole);
                        break;
                    }

                case 0xDD:
                    if (length != 4) return U;
                    w.Put(whole);
                    break;
                case 0xC0:
                case 0xC1:
                case 0xC2:
                    {
                        if (sofSeen || scans > 0) return U;
                        sofSeen = true;
                        progressive = marker == 0xC2;
                        if (payload.Length < 6 || payload[0] != 8) return U;
                        int height = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(1, 2));
                        int width = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(3, 2));
                        components = payload[5];
                        if (components is not (1 or 3) || payload.Length != 6 + (3 * components)) return U;
                        if (width == 0 || height == 0) return U; // 高さ 0（DNL）は受けない
                        for (var c = 0; c < components; c++)
                        {
                            var id = payload[6 + (3 * c)];
                            var sampling = payload[7 + (3 * c)];
                            var tq = payload[8 + (3 * c)];
                            if ((sampling >> 4) is < 1 or > 4 || (sampling & 0x0F) is < 1 or > 4 || tq > 3) return U;
                            for (var d = 0; d < c; d++)
                                if (componentIds[d] == id) return U;
                            componentIds[c] = id;
                            componentQuant[c] = tq;
                        }

                        if (width > limits.MaxSide || height > limits.MaxSide || (long)width * height > limits.MaxPixels)
                            return ImageRejectionCode.DimensionsTooLarge;
                        facts.Width = width;
                        facts.Height = height;
                        w.Put(whole);
                        break;
                    }

                case 0xDA:
                    {
                        if (!sofSeen) return U;
                        if (++scans > limits.MaxJpegScans) return U;
                        if (payload.Length < 1) return U;
                        var ns = payload[0];
                        if (ns < 1 || ns > components || payload.Length != 1 + (2 * ns) + 3) return U;
                        var ss = payload[1 + (2 * ns)];
                        var se = payload[2 + (2 * ns)];
                        var ah = payload[3 + (2 * ns)] >> 4;
                        if (ss > 63 || se > 63 || ss > se) return U;
                        for (var c = 0; c < ns; c++)
                        {
                            var selector = payload[1 + (2 * c)];
                            var tables = payload[2 + (2 * c)];
                            var td = tables >> 4;
                            var ta = tables & 0x0F;
                            if (td > 3 || ta > 3) return U;
                            var index = -1;
                            for (var d = 0; d < components; d++)
                                if (componentIds[d] == selector) index = d;
                            if (index < 0) return U;
                            if ((quantDefined & (1 << componentQuant[index])) == 0) return U; // 量子化表が使う前に定義されている
                            var needsDc = progressive ? ss == 0 && ah == 0 : true;
                            var needsAc = progressive ? ss > 0 : true;
                            if (needsDc && (dcDefined & (1 << td)) == 0) return U;
                            if (needsAc && (acDefined & (1 << ta)) == 0) return U;
                        }

                        // 符号化された部分を、次のマーカー（FF のあとに 00・RST・FF でないもの）まで辿る
                        var s = next;
                        while (true)
                        {
                            if (s >= f.Length) return U;
                            if (f[s] != 0xFF)
                            {
                                s++;
                                continue;
                            }

                            if (s + 1 >= f.Length) return U;
                            var n = f[s + 1];
                            if (n == 0x00 || n is >= 0xD0 and <= 0xD7)
                            {
                                s += 2;
                                continue;
                            }

                            break;
                        }

                        w.Put(f.Slice(i - 2, s - (i - 2)));
                        next = s;
                        break;
                    }

                default:
                    return U; // 知らないマーカー（算術符号・可逆・階層の SOF、DNL、DHP、EXP、JPGn など）
            }

            i = next;
        }
    }

    /// <summary>
    /// EXIF の最初の IFD だけを辿って向き（0x0112）を読む。規則に反する（壊れている・細工されている）ときは 1（APP1 ごと落とすので害がない）。
    /// 次の IFD・ほかの IFD への位置は辿らない。
    /// </summary>
    private static int ReadOrientation(Span<byte> tiff, ImageLimits limits)
    {
        if (tiff.Length < 8) return 1;
        bool big;
        if (tiff[0] == 0x4D && tiff[1] == 0x4D) big = true;
        else if (tiff[0] == 0x49 && tiff[1] == 0x49) big = false;
        else return 1;
        if (Read16(tiff[2..], big) != 42) return 1;
        var ifd = Read32(tiff[4..], big);
        if (ifd < 8 || ifd > (uint)(tiff.Length - 2)) return 1;
        var at = (int)ifd;
        int count = Read16(tiff[at..], big);
        if (count == 0 || count > limits.MaxExifEntries) return 1;
        if ((long)at + 2 + (12L * count) > tiff.Length) return 1;
        for (var e = 0; e < count; e++)
        {
            var entry = tiff.Slice(at + 2 + (12 * e), 12);
            if (Read16(entry, big) != 0x0112) continue;
            if (Read16(entry[2..], big) != 3 || Read32(entry[4..], big) != 1) return 1;
            int value = Read16(entry[8..], big);
            return value is >= 1 and <= 8 ? value : 1;
        }

        return 1;
    }

    private static ushort Read16(ReadOnlySpan<byte> s, bool big) =>
        big ? BinaryPrimitives.ReadUInt16BigEndian(s) : BinaryPrimitives.ReadUInt16LittleEndian(s);

    private static uint Read32(ReadOnlySpan<byte> s, bool big) =>
        big ? BinaryPrimitives.ReadUInt32BigEndian(s) : BinaryPrimitives.ReadUInt32LittleEndian(s);

    // ---- PNG ----

    private struct PngFacts
    {
        public int Width;
        public int Height;
    }

    private static ImageInspectionResult InspectPng(Span<byte> file, ImageLimits limits)
    {
        var facts = new PngFacts();
        var counter = new Writer(Span<byte>.Empty, on: false);
        var code = WalkPng(file, limits, ref facts, ref counter);
        if (code is { } rejected) return new ImageRejection(rejected);
        var output = new byte[8 + counter.Position];
        PngSignature.CopyTo(output, 0);
        var second = new PngFacts();
        var writer = new Writer(output.AsSpan(8), on: true);
        WalkPng(file, limits, ref second, ref writer);
        return new InspectedImage(ImageFormat.Png, facts.Width, facts.Height, 1, output);
    }

    private static ImageRejectionCode? WalkPng(Span<byte> f, ImageLimits limits, ref PngFacts facts, ref Writer w)
    {
        const ImageRejectionCode U = ImageRejectionCode.Unreadable;
        var i = 8;
        var chunks = 0;
        bool seenIhdr = false, seenPlte = false, seenTrns = false, seenIend = false;
        var idat = 0; // 0：まだ、1：連続の中、2：連続の後
        var colorType = 0;
        var bitDepth = 0;
        var paletteEntries = 0;
        var keptAncillary = 0; // pHYs・gAMA・cHRM・sRGB を1つずつ

        while (i < f.Length)
        {
            if (seenIend) return U; // IEND の後にバイトがある
            if (f.Length - i < 12) return U;
            var declared = BinaryPrimitives.ReadUInt32BigEndian(f.Slice(i, 4));
            if (declared > int.MaxValue || declared > (uint)(f.Length - i - 12)) return U;
            var length = (int)declared;
            var type = f.Slice(i + 4, 4);
            foreach (var t in type)
                if (t is not ((>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z'))) return U;
            if (++chunks > limits.MaxPngChunks) return U;
            var crc = BinaryPrimitives.ReadUInt32BigEndian(f.Slice(i + 8 + length, 4));
            if (Crc32(f.Slice(i + 4, 4 + length)) != crc) return U;
            var data = f.Slice(i + 8, length);
            var whole = f.Slice(i, 12 + length);
            var isIdat = type.SequenceEqual("IDAT"u8);
            if (!isIdat && idat == 1) idat = 2;

            if (!seenIhdr)
            {
                if (!type.SequenceEqual("IHDR"u8) || length != 13) return U;
                seenIhdr = true;
                var width = BinaryPrimitives.ReadUInt32BigEndian(data[..4]);
                var height = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4, 4));
                bitDepth = data[8];
                colorType = data[9];
                if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue) return U;
                var depthOk = colorType switch
                {
                    0 => bitDepth is 1 or 2 or 4 or 8 or 16,
                    2 or 4 or 6 => bitDepth is 8 or 16,
                    3 => bitDepth is 1 or 2 or 4 or 8,
                    _ => false,
                };
                if (!depthOk || data[10] != 0 || data[11] != 0 || data[12] > 1) return U;
                if (width > (uint)limits.MaxSide || height > (uint)limits.MaxSide || (long)width * height > limits.MaxPixels)
                    return ImageRejectionCode.DimensionsTooLarge;
                facts.Width = (int)width;
                facts.Height = (int)height;
                w.Put(whole);
            }
            else if (type.SequenceEqual("IHDR"u8))
            {
                return U;
            }
            else if (type.SequenceEqual("PLTE"u8))
            {
                if (seenPlte || idat != 0 || colorType is 0 or 4) return U;
                if (length == 0 || length % 3 != 0 || length / 3 > 256) return U;
                if (colorType == 3 && length / 3 > (1 << bitDepth)) return U;
                seenPlte = true;
                paletteEntries = length / 3;
                w.Put(whole);
            }
            else if (isIdat)
            {
                if (idat == 2) return U; // IDAT が連続していない
                if (colorType == 3 && !seenPlte) return U;
                idat = 1;
                w.Put(whole);
            }
            else if (type.SequenceEqual("IEND"u8))
            {
                if (length != 0 || idat == 0) return U;
                seenIend = true;
                w.Put(whole);
            }
            else if (type.SequenceEqual("tRNS"u8))
            {
                if (seenTrns || idat != 0) return U;
                var ok = colorType switch
                {
                    0 => length == 2,
                    2 => length == 6,
                    3 => seenPlte && length >= 1 && length <= paletteEntries,
                    _ => false, // アルファを持つ色の種類（4・6）
                };
                if (!ok) return U;
                seenTrns = true;
                w.Put(whole);
            }
            else if (type.SequenceEqual("acTL"u8) || type.SequenceEqual("fcTL"u8) || type.SequenceEqual("fdAT"u8))
            {
                return U; // 動く画像
            }
            else if (type[0] is >= (byte)'A' and <= (byte)'Z')
            {
                return U; // 知らない必須のチャンク
            }
            else
            {
                var bit = AncillaryBit(type, length);
                if (bit != 0 && idat == 0 && (keptAncillary & bit) == 0)
                {
                    keptAncillary |= bit;
                    w.Put(whole);
                }

                // ほかの付帯のチャンク（tEXt・zTXt・iTXt・iCCP・eXIf など）は落とす
            }

            i += 12 + length;
        }

        return seenIend ? null : U;
    }

    /// <summary>残す付帯のチャンク（長さが仕様で決まったもの）の印。長さが違えば 0（落とす）。</summary>
    private static int AncillaryBit(ReadOnlySpan<byte> type, int length)
    {
        if (type.SequenceEqual("pHYs"u8)) return length == 9 ? 1 : 0;
        if (type.SequenceEqual("gAMA"u8)) return length == 4 ? 2 : 0;
        if (type.SequenceEqual("cHRM"u8)) return length == 32 ? 4 : 0;
        if (type.SequenceEqual("sRGB"u8)) return length == 1 ? 8 : 0;
        return 0;
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }

        return table;
    }

    private static uint Crc32(Span<byte> data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var x in data) c = CrcTable[(int)((c ^ x) & 0xFF)] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
