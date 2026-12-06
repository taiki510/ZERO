using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;

namespace Zero.Kernel.Chain;

/// <summary>
/// 連鎖の種類（docs/specs/audit-integrity-chain.md 3.1・4節）。符号は並べ方（3.2節）にも入り、勧告ロックの key1 を決める。
/// </summary>
public sealed class ChainKind : IEquatable<ChainKind>
{
    /// <summary>認証後の閲覧・書き込み・出力など。</summary>
    public static readonly ChainKind Audit = new("audit", 0x5A430001);

    /// <summary>認証前に誰でも起こせる出来事（ログインの成功・失敗、失敗の繰り返しによる停止）。</summary>
    public static readonly ChainKind Auth = new("auth", 0x5A430002);

    /// <summary>確定記録の版（M3、T-25）。</summary>
    public static readonly ChainKind RecordVersion = new("record_version", 0x5A430003);

    private static readonly ChainKind[] All = [Audit, Auth, RecordVersion];

    private ChainKind(string code, int lockKey1)
    {
        Code = code;
        LockKey1 = lockKey1;
    }

    /// <summary>英字の符号（DBの chain_kind の値）。</summary>
    public string Code { get; }

    /// <summary>
    /// 勧告ロックの key1（4節「ロックのキー」）。<c>0x5A43</c> は ASCII の <c>ZC</c>。advisory lock をほかの目的に使うときは、
    /// 1引数の形を使うか、<c>0x5A43xxxx</c> 以外の値を使う。
    /// </summary>
    public int LockKey1 { get; }

    public static bool TryParse(string? code, out ChainKind kind)
    {
        kind = All.FirstOrDefault(k => string.Equals(k.Code, code, StringComparison.Ordinal))!;
        return kind is not null;
    }

    public bool Equals(ChainKind? other) => other is not null && string.Equals(Code, other.Code, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is ChainKind other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Code);

    public override string ToString() => Code;
}

/// <summary>連鎖のハッシュ値（SHA-256 の32バイト）。中身は作った後に変えられない。</summary>
public sealed class ChainHash : IEquatable<ChainHash>
{
    public const int Length = 32;

    /// <summary>1番目の記録の prev_hash（32バイトの0）。</summary>
    public static readonly ChainHash Zero = new(new byte[Length]);

    private readonly byte[] _bytes;

    private ChainHash(byte[] bytes) => _bytes = bytes;

    /// <summary>32バイトでなければ <see cref="ArgumentException"/>。渡した配列は写して持つ。</summary>
    public static ChainHash From(ReadOnlySpan<byte> bytes) =>
        bytes.Length == Length ? new ChainHash(bytes.ToArray()) : throw new ArgumentException($"ハッシュ値は {Length} バイトです。", nameof(bytes));

    /// <summary>DBに書く・比べるための写し。</summary>
    public byte[] ToArray() => (byte[])_bytes.Clone();

    public bool Equals(ChainHash? other) => other is not null && CryptographicOperations.FixedTimeEquals(_bytes, other._bytes);

    public override bool Equals(object? obj) => obj is ChainHash other && Equals(other);

    public override int GetHashCode() => BinaryPrimitives.ReadInt32BigEndian(_bytes);

    /// <summary>16進の小文字64桁（要約値の書き出しの形。3.3節）。</summary>
    public override string ToString() => Convert.ToHexStringLower(_bytes);
}

/// <summary>並べ方の版（3.2節）。並べ方を変えるときは版を上げ、移行で CHECK を変える。</summary>
public static class ChainFormatVersion
{
    public const short Current = 1;
}

/// <summary>
/// 並べ方の1項目（3.2節「各項目の書き方」）。中身は「4バイトの長さ（ビッグエンディアン）＋中身」で書き、NULL は長さ 0xFFFFFFFF で中身なし。
/// 作り方を型ごとに1つずつ用意し、ここ以外でバイト列を作らない。
/// </summary>
public sealed class ChainField
{
    private ChainField(byte[]? content) => Content = content;

    internal byte[]? Content { get; }

    /// <summary>
    /// 文字列：UTF-8。NFC への正規化は、記録を受け取る境界（監査の出来事の型など）で確かめる。ここでは確かめない
    /// （DBから読み直した値で検証するとき、書き換えられた値で例外にせず、ハッシュ値の食い違いとして見つけるため）。
    /// </summary>
    public static ChainField Text(string? value) => new(value is null ? null : Encoding.UTF8.GetBytes(value));

    /// <summary>uuid：RFC 4122 のバイト順の16バイト（<see cref="Guid.ToByteArray()"/> は使わない。11節 [N1][N2]）。</summary>
    public static ChainField Uuid(Guid? value)
    {
        if (value is not { } guid)
        {
            return new ChainField(null);
        }

        var bytes = new byte[16];
        guid.TryWriteBytes(bytes, bigEndian: true, out _);
        return new ChainField(bytes);
    }

    /// <summary>整数：8バイトの符号つき、ビッグエンディアン。</summary>
    public static ChainField Number(long value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        return new ChainField(bytes);
    }

    /// <summary>
    /// 時刻：協定世界時の1970年1月1日からのマイクロ秒（8バイト）。DBから読んだ値（マイクロ秒の精度）を渡す。
    /// マイクロ秒より細かい端数があれば <see cref="ArgumentException"/>（アプリで作った時刻をそのまま使わない。3.2節）。
    /// </summary>
    public static ChainField Timestamp(DateTimeOffset value)
    {
        var ticks = value.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
        if (ticks % 10 != 0)
        {
            throw new ArgumentException("連鎖に入れる時刻は、DBから読んだマイクロ秒の精度の値にします。", nameof(value));
        }

        return Number(ticks / 10); // 1970年より前でも割り切れる（端数がない）ので、切り捨ての向きは問題にならない
    }

    /// <summary>inet：アドレスのバイト列（IPv4 は4バイト、IPv6 は16バイト）。文字列の表現は使わない。</summary>
    public static ChainField Inet(IPAddress? value) => new(value?.GetAddressBytes());

    /// <summary>そのままのバイト列（ハッシュ値など）。</summary>
    public static ChainField Bytes(ReadOnlySpan<byte> value) => new(value.ToArray());

    internal void WriteTo(Stream stream)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, Content is null ? 0xFFFFFFFF : (uint)Content.Length);
        stream.Write(length);
        if (Content is not null)
        {
            stream.Write(Content);
        }
    }
}

/// <summary>連鎖の末尾（ロックを取った後に読んだもの）と、そのときのDBの時計。</summary>
/// <param name="LastSequence">末尾の番号。記録がなければ 0。</param>
/// <param name="LastHash">末尾のハッシュ値。記録がなければ <see cref="ChainHash.Zero"/>。</param>
/// <param name="DatabaseNow">DBの <c>clock_timestamp()</c>（NFR-018 の1。マイクロ秒の精度）。</param>
public sealed record ChainHead(long LastSequence, ChainHash LastHash, DateTimeOffset DatabaseNow);

/// <summary>検証に渡す1件。<paramref name="Fields"/> は種類ごとに決めた順の項目（3.2節の4）。</summary>
public sealed record ChainRecord(long Sequence, short FormatVersion, ChainHash PreviousHash, ChainHash EntryHash, IReadOnlyList<ChainField> Fields);

/// <summary>要約値（3.3節）。</summary>
public sealed record ChainCheckpoint(TenantId Tenant, ChainKind Kind, long Sequence, ChainHash EntryHash, DateTimeOffset CreatedAt)
{
    /// <summary>書き出すときの1行の JSON（(a) の表と (b) の保管先で同じ形。3.3節）。</summary>
    public string ToJsonLine() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $$"""{"v":1,"tenant":"{{Tenant.Value:D}}","kind":"{{Kind.Code}}","seq":{{Sequence}},"hash":"{{EntryHash}}","at":"{{CreatedAt.UtcDateTime:yyyy-MM-ddTHH:mm:ss.ffffffZ}}"}""");
}

/// <summary>異常の種類（5節）。符号は検証の応答と監査の記録に出す。</summary>
public enum ChainAnomalyKind
{
    /// <summary>記録の項目から計算し直したハッシュ値が entry_hash と違う。</summary>
    ContentMismatch,

    /// <summary>1から最大の番号までの間で欠けている番号。</summary>
    Gap,

    /// <summary>prev_hash が、欠番を飛ばした直前の記録の entry_hash と違う。</summary>
    LinkMismatch,

    /// <summary>要約値の番号の記録がない。</summary>
    ShorterThanCheckpoint,

    /// <summary>要約値の番号の記録の entry_hash が要約値と違う。</summary>
    CheckpointMismatch,
}

public sealed record ChainAnomaly(long Sequence, ChainAnomalyKind Kind)
{
    public string Code => Kind switch
    {
        ChainAnomalyKind.ContentMismatch => "content_mismatch",
        ChainAnomalyKind.Gap => "gap",
        ChainAnomalyKind.LinkMismatch => "link_mismatch",
        ChainAnomalyKind.ShorterThanCheckpoint => "shorter_than_checkpoint",
        ChainAnomalyKind.CheckpointMismatch => "checkpoint_mismatch",
        _ => throw new InvalidOperationException(),
    };
}

/// <summary>検証の結果。異常が上限を超えたら、そこで数えるのをやめて <see cref="Truncated"/> を真にする。</summary>
public sealed record ChainVerificationResult(IReadOnlyList<ChainAnomaly> Anomalies, long VerifiedThrough, bool Truncated)
{
    public bool IsClean => Anomalies.Count == 0 && !Truncated;
}

/// <summary>
/// (b) へ広げる口（6節）。(a) では要約値の表に書く実装だけを持つ。(b) では書き換えられない保管先へ書く実装を足す。
/// </summary>
public interface IChainCheckpointSink
{
    Task WriteAsync(ChainCheckpoint checkpoint, CancellationToken cancellationToken);

    IAsyncEnumerable<ChainCheckpoint> ReadAsync(TenantId tenant, ChainKind kind, CancellationToken cancellationToken);
}

/// <summary>
/// ハッシュ値の連鎖の共通部品（ADR-0012 の決定3、docs/specs/audit-integrity-chain.md 3.2・4・5節）。並べ方・ロックのキー・末尾の取得・検証を、
/// ここの1か所だけに書く。監査のモジュール（audit・auth）と、M3 の記録のモジュール（record_version）が使う。
/// </summary>
public static class HashChain
{
    /// <summary>異常の数の上限（検証の応答を大きくしすぎない）。</summary>
    public const int MaxAnomalies = 1000;

    private static ReadOnlySpan<byte> Magic => "ZERO-CHAIN"u8;

    /// <summary>決まった並べ方（3.2節）で並べたバイト列の SHA-256。</summary>
    public static ChainHash ComputeEntryHash(ChainKind kind, TenantId tenant, long sequence, ChainHash previous, short formatVersion, IReadOnlyList<ChainField> fields)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(fields);
        using var stream = new MemoryStream();
        stream.Write(Magic);
        Span<byte> version = stackalloc byte[2];
        BinaryPrimitives.WriteInt16BigEndian(version, formatVersion);
        stream.Write(version);
        ChainField.Text(kind.Code).WriteTo(stream);
        ChainField.Uuid(tenant.Value).WriteTo(stream);
        ChainField.Number(sequence).WriteTo(stream);
        ChainField.Bytes(previous.ToArray()).WriteTo(stream);
        foreach (var field in fields)
        {
            field.WriteTo(stream);
        }

        return ChainHash.From(SHA256.HashData(stream.ToArray()));
    }

    /// <summary>
    /// 勧告ロックの key2（4節「ロックのキー」）：医療機関IDの RFC 4122 のバイト順の末尾4バイトを、ビッグエンディアンの符号つき32ビットで読む。
    /// プロセスや再起動で値が変わらない。
    /// </summary>
    public static int LockKey2(TenantId tenant)
    {
        Span<byte> bytes = stackalloc byte[16];
        tenant.Value.TryWriteBytes(bytes, bigEndian: true, out _);
        return BinaryPrimitives.ReadInt32BigEndian(bytes[12..]);
    }

    /// <summary>
    /// 連鎖のロックを取り（1つの文）、次の別の文で末尾とDBの時計を読む（4節の手順3の1・2。1つの文にしない）。
    /// <paramref name="headQuerySql"/> は末尾の1行（番号とハッシュ値の2列）を返す照会で、パラメータ <c>@tenant</c>・<c>@kind</c> を使う。
    /// 呼び出し側のモジュールの定数だけを渡す（外からの文字列を入れない）。
    /// </summary>
    public static async Task<ChainHead> LockAndReadHeadAsync(IUnitOfWork unitOfWork, ChainKind kind, TenantId tenant, string headQuerySql, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(headQuerySql);
        var connection = (NpgsqlConnection)unitOfWork.Connection;
        var transaction = (NpgsqlTransaction)unitOfWork.Transaction;

        await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@k1, @k2)", connection, transaction))
        {
            lockCommand.Parameters.AddWithValue("k1", kind.LockKey1);
            lockCommand.Parameters.AddWithValue("k2", LockKey2(tenant));
            await lockCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        // CA2100 抑制の理由：headQuerySql の呼び出し元は Audit の定数 AuditChainFields.HeadQuery だけ（grep で確認）。外からの入力は入らない。値は @tenant・@kind のパラメータで渡す。
#pragma warning disable CA2100
        await using var headCommand = new NpgsqlCommand(
            $"SELECT h.chain_seq, h.entry_hash, clock_timestamp() FROM (SELECT 1) AS one LEFT JOIN LATERAL ({headQuerySql}) AS h ON true",
            connection,
            transaction);
#pragma warning restore CA2100
        headCommand.Parameters.AddWithValue("tenant", tenant.Value);
        headCommand.Parameters.AddWithValue("kind", kind.Code);
        await using var reader = await headCommand.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        var now = new DateTimeOffset(reader.GetFieldValue<DateTime>(2), TimeSpan.Zero);
        return reader.IsDBNull(0)
            ? new ChainHead(0, ChainHash.Zero, now)
            : new ChainHead(reader.GetInt64(0), ChainHash.From(reader.GetFieldValue<byte[]>(1)), now);
    }

    /// <summary>
    /// 連鎖を検証する（5節の異常の種類と判定のしかた）。<paramref name="records"/> は番号の昇順。<paramref name="verifiedThrough"/> は
    /// 検証の対象の末尾の番号（検証を始めた時点の最大の番号。3.3節の「検証の要求の中の順序」）で、それより後ろの記録は渡さない。
    /// 記録を1件ずつ読みながら確かめたいときは <see cref="ChainVerification"/> を使う（全件をメモリに持たない）。
    /// </summary>
    public static ChainVerificationResult Verify(ChainKind kind, TenantId tenant, IEnumerable<ChainRecord> records, IReadOnlyList<ChainCheckpoint> checkpoints, long verifiedThrough)
    {
        ArgumentNullException.ThrowIfNull(records);
        var verification = new ChainVerification(kind, tenant, checkpoints, verifiedThrough);
        foreach (var record in records)
        {
            if (!verification.Accept(record))
            {
                break;
            }
        }

        return verification.Finish();
    }
}

/// <summary>
/// 連鎖の検証を、記録を1件ずつ受け取りながら進める（<see cref="HashChain.Verify"/> の中身）。直前の1件と要約値の番号のハッシュ値だけを持ち、
/// 全件をメモリに読み込まない（PR #140 のセキュリティレビュー R-5）。異常が上限（<see cref="HashChain.MaxAnomalies"/>）に達したら
/// <see cref="Accept"/> が false を返すので、呼び出し側は読むのをやめる。
/// </summary>
public sealed class ChainVerification
{
    private readonly ChainKind _kind;
    private readonly TenantId _tenant;
    private readonly IReadOnlyList<ChainCheckpoint> _checkpoints;
    private readonly long _verifiedThrough;
    private readonly List<ChainAnomaly> _anomalies = [];
    private readonly Dictionary<long, ChainHash> _hashes = [];
    private readonly HashSet<long> _wanted;
    private long _expectedNext = 1;
    private ChainRecord? _previous;
    private bool _truncated;
    private bool _finished;

    public ChainVerification(ChainKind kind, TenantId tenant, IReadOnlyList<ChainCheckpoint> checkpoints, long verifiedThrough)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(checkpoints);
        _kind = kind;
        _tenant = tenant;
        _checkpoints = checkpoints;
        _verifiedThrough = verifiedThrough;
        _wanted = checkpoints.Select(c => c.Sequence).ToHashSet();
    }

    /// <summary>最後に受け取った記録の entry_hash（まだ受け取っていなければ null）。異常がなかったときの要約値に使う。</summary>
    public ChainHash? LastEntryHash => _previous?.EntryHash;

    /// <summary>次の記録（番号の昇順）を確かめる。異常が上限に達して数えるのをやめたら false（それより後ろの記録は渡さなくてよい）。</summary>
    public bool Accept(ChainRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (_finished)
        {
            throw new InvalidOperationException("検証はもう終わっています。");
        }

        if (_truncated)
        {
            return false;
        }

        // 番号の大きく飛んだ記録1件で検証が終わらなくならないよう、異常の上限に達したらすぐ抜ける（12.6節。PR #140 のコードレビュー 必須1）。
        for (var missing = _expectedNext; missing < record.Sequence; missing++)
        {
            if (!Add(missing, ChainAnomalyKind.Gap))
            {
                return false;
            }
        }

        var computed = HashChain.ComputeEntryHash(_kind, _tenant, record.Sequence, record.PreviousHash, record.FormatVersion, record.Fields);
        if (!computed.Equals(record.EntryHash))
        {
            Add(record.Sequence, ChainAnomalyKind.ContentMismatch);
        }

        if (_previous is not null)
        {
            if (!record.PreviousHash.Equals(_previous.EntryHash))
            {
                Add(record.Sequence, ChainAnomalyKind.LinkMismatch);
            }
        }
        else if (record.Sequence == 1 && !record.PreviousHash.Equals(ChainHash.Zero))
        {
            Add(record.Sequence, ChainAnomalyKind.LinkMismatch);
        }

        if (_wanted.Contains(record.Sequence))
        {
            _hashes[record.Sequence] = record.EntryHash;
        }

        _previous = record;
        _expectedNext = record.Sequence + 1;
        return !_truncated;
    }

    /// <summary>末尾の欠番と要約値を確かめ、結果を返す。</summary>
    public ChainVerificationResult Finish()
    {
        _finished = true;
        if (!_truncated)
        {
            for (var missing = _expectedNext; missing <= _verifiedThrough; missing++)
            {
                if (!Add(missing, ChainAnomalyKind.Gap))
                {
                    break;
                }
            }
        }

        foreach (var checkpoint in _checkpoints.OrderBy(c => c.Sequence))
        {
            if (_truncated)
            {
                break;
            }

            if (!_hashes.TryGetValue(checkpoint.Sequence, out var hash))
            {
                Add(checkpoint.Sequence, ChainAnomalyKind.ShorterThanCheckpoint);
            }
            else if (!hash.Equals(checkpoint.EntryHash))
            {
                Add(checkpoint.Sequence, ChainAnomalyKind.CheckpointMismatch);
            }
        }

        return new ChainVerificationResult(_anomalies.OrderBy(a => a.Sequence).ThenBy(a => a.Kind).ToList(), _verifiedThrough, _truncated);
    }

    private bool Add(long sequence, ChainAnomalyKind anomalyKind)
    {
        if (_anomalies.Count >= HashChain.MaxAnomalies)
        {
            _truncated = true;
            return false;
        }

        _anomalies.Add(new ChainAnomaly(sequence, anomalyKind));
        return true;
    }
}
