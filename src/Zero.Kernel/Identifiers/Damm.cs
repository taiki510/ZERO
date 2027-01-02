using System.Globalization;

namespace Zero.Kernel.Identifiers;

/// <summary>
/// Damm 方式の検査用の数字（docs/specs/patients.md 3.1節、docs/specs/specimen-collection.md 3.1）。1桁の誤りと隣り合う2桁の入れ替えをすべて見つける。
/// 職員が打つ番号（患者番号と検査の依頼番号）が、この1か所の計算を使う（写しを作らない）。DB の側は、スキーマをまたいで頼らないよう
/// patients.damm_is_valid と orders.damm_is_valid を別に持ち、3つが同じ値になることを試験で照らす。
/// </summary>
public static class Damm
{
    // Damm の原典の、位数10の全反対称な準群の表（H. M. Damm, 2004）。
    private static readonly byte[,] Table =
    {
        { 0, 3, 1, 7, 5, 9, 8, 6, 4, 2 },
        { 7, 0, 9, 2, 1, 5, 4, 8, 6, 3 },
        { 4, 2, 0, 6, 8, 7, 1, 3, 5, 9 },
        { 1, 7, 5, 0, 9, 8, 3, 4, 2, 6 },
        { 6, 1, 2, 3, 0, 4, 5, 9, 7, 8 },
        { 3, 6, 7, 4, 2, 0, 9, 5, 8, 1 },
        { 5, 8, 6, 9, 7, 2, 0, 1, 3, 4 },
        { 8, 9, 4, 5, 3, 6, 2, 0, 1, 7 },
        { 9, 4, 3, 8, 6, 1, 7, 2, 0, 5 },
        { 2, 5, 8, 1, 4, 3, 6, 7, 9, 0 },
    };

    private static int Interim(long value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        var interim = 0;
        foreach (var c in text)
        {
            interim = Table[interim, c - '0'];
        }

        return interim;
    }

    /// <summary>連番の本体（0以上）に付ける検査用の数字。</summary>
    public static int CheckDigit(long body)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(body);
        return Interim(body);
    }

    /// <summary>最後の桁が検査用の数字として合うか。負の数は合わない（0 は合う。範囲は番号の型が確かめる）。</summary>
    public static bool IsValid(long number) => number >= 0 && Interim(number) == 0;
}
