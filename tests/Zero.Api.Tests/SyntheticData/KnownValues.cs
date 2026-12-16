namespace Zero.Api.Tests.SyntheticData;

/// <summary>
/// 生成器の既知の値（T8。.NET の版を上げても並びが変わらないことを確かめる）。登録の識別子は SHA-256 を別の道具（sha256sum）で計算した値と照合済み。
/// 生成の規則を変えたときは、規則の版（SyntheticPatientGenerator.RuleVersion）を上げて、ここを直す。
/// </summary>
internal static class KnownValues
{
    public static readonly ulong[] FirstStream = [6791897765849424158UL, 17405687883870564846UL, 834844254806117752UL];

    public static readonly string[] RequestIds =
    [
        "516cd53d-6a0f-885e-8a2b-da24e61ce036",
        "fc241997-c349-8cef-be53-c03521f8815c",
        "07bd6fe7-3928-8891-b6da-04738b3bf17e",
    ];

    public static readonly string[] Inputs =
    [
        "架空坂　夏子|カクウザカ　ナツコ|1956-03-19|female|||",
        "架空郷　勇|カクウゴウ　イサム|1955-11-14|male|0004108|架空県架空市架空町1-17-8|000-4563-9789",
        "架空塚　敬子|カクウヅカ　ケイコ|1978-04-26|female|0002709||",
    ];
}
