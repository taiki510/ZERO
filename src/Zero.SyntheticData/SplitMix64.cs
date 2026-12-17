namespace Zero.SyntheticData;

/// <summary>
/// 小さな擬似乱数（SplitMix64。64ビットの足し算・掛け算・シフトだけ）。.NET の <see cref="Random"/> の並びは版をまたいで同じである保証が文書にないので、
/// 「同じ種なら同じデータ」（docs/specs/synthetic-patients.md 3.3節）のために自前で持つ。暗号の用途には使えない（架空データの生成だけ）。
/// </summary>
internal struct SplitMix64
{
    private ulong _state;

    public SplitMix64(ulong state) => _state = state;

    /// <summary>種と件の番号から、件ごとに独立した流れを作る。</summary>
    public static SplitMix64 ForItem(int seed, int index, ulong stream = 0)
    {
        // stream は、同じ（種、件の番号）から別の流れを取りたいとき（保険・アレルギー）に使う。0 は患者の基本情報の流れで、値を変えない。
        var first = new SplitMix64((ulong)(uint)seed);
        var mixed = first.NextUInt64() ^ ((ulong)(uint)index * 0xD1B54A32D192ED03UL) ^ stream;
        return new SplitMix64(mixed);
    }

    public ulong NextUInt64()
    {
        unchecked
        {
            _state += 0x9E3779B97F4A7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>0 以上 <paramref name="bound"/> 未満の整数（割り算の余り。偏りは架空データには無視できる）。</summary>
    public int Next(int bound)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(bound, 0);
        return (int)(NextUInt64() % (ulong)bound);
    }

    /// <summary>0 以上 100 未満の整数（割合の判定に使う）。</summary>
    public int Percent() => Next(100);
}
