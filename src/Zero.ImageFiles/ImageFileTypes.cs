namespace Zero.ImageFiles;

/// <summary>受ける画像の形式（設計メモ 3.2）。</summary>
public enum ImageFormat
{
    Jpeg,
    Png,
}

/// <summary>拒否の符号（設計メモ 3.3）。本体が HTTP の問題の符号に変える。</summary>
public enum ImageRejectionCode
{
    /// <summary>JPEG・PNG の印でない（PDF・GIF・HEIC など）。</summary>
    FormatUnsupported,

    /// <summary>印は JPEG・PNG だが、構造が壊れている・許さない形。</summary>
    Unreadable,

    /// <summary>画素の数が上限を超える。</summary>
    DimensionsTooLarge,
}

/// <summary>
/// 確かめの上限（設計メモ 3.2・3.3 の【推測】の値）。診療ルールの値ではないので設定にせず、コードの定数とする。
/// </summary>
public sealed class ImageLimits
{
    /// <summary>決めた値の上限。</summary>
    public static ImageLimits Default { get; } = new();

    /// <summary>1枚の大きさ（5 MiB）。</summary>
    public int MaxBytes { get; init; } = 5 * 1024 * 1024;

    /// <summary>1辺の画素。</summary>
    public int MaxSide { get; init; } = 10_000;

    /// <summary>1枚の画素。</summary>
    public long MaxPixels { get; init; } = 30_000_000;

    /// <summary>JPEG の区画（符号化された部分を除くマーカー）の数。</summary>
    public int MaxJpegSegments { get; init; } = 1_000;

    /// <summary>JPEG の走査（SOS）の数。</summary>
    public int MaxJpegScans { get; init; } = 64;

    /// <summary>JPEG の量子化表・ハフマン表のそれぞれの定義の数。</summary>
    public int MaxJpegTables { get; init; } = 32;

    /// <summary>PNG のチャンクの数。</summary>
    public int MaxPngChunks { get; init; } = 10_000;

    /// <summary>EXIF の最初の IFD の項目の数。超えたら向きを 1 として APP1 ごと落とす。</summary>
    public int MaxExifEntries { get; init; } = 256;
}

/// <summary>確かめの結果（<see cref="InspectedImage"/> か <see cref="ImageRejection"/>）。</summary>
public abstract class ImageInspectionResult
{
    private protected ImageInspectionResult()
    {
    }
}

/// <summary>確かめて付帯の情報を落とした画像。<see cref="SanitizedBytes"/> にもう一度確かめを当てると同じバイト列が返る。</summary>
public sealed class InspectedImage : ImageInspectionResult
{
    internal InspectedImage(ImageFormat format, int width, int height, int orientation, byte[] sanitizedBytes)
    {
        Format = format;
        Width = width;
        Height = height;
        Orientation = orientation;
        SanitizedBytes = sanitizedBytes;
    }

    public ImageFormat Format { get; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>EXIF の向き（1〜8）。PNG と、向きのない・読めない JPEG は 1。</summary>
    public int Orientation { get; }

    public byte[] SanitizedBytes { get; }
}

/// <summary>拒否。理由の符号だけを持つ（中身を持たない）。</summary>
public sealed class ImageRejection : ImageInspectionResult
{
    internal ImageRejection(ImageRejectionCode code)
    {
        Code = code;
    }

    public ImageRejectionCode Code { get; }
}
