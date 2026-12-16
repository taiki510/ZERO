using Zero.Modules.Patients;

namespace Zero.SyntheticData;

/// <summary>落ちやすい形の架空の患者の一覧の1件（<see cref="NewPatient"/> と同じ項目。生成器の規則の外の、決まった値）。</summary>
internal sealed record InterchangeShape(string Name, string NameKana, string BirthDate, string Sex, string? PostalCode, string? Address, string? Phone)
{
    public NewPatient ToNewPatient() => new(Name, NameKana, BirthDate, Sex, PostalCode, Address, Phone);

    public override string ToString() => "InterchangeShape(***)"; // 患者情報を文字列に出さない
}

/// <summary>
/// 往復変換などの試験の準備に使う、落ちやすい形の架空の患者の一覧（docs/specs/synthetic-patients.md 5.5節、#307 の申し送り）。
/// 全角空白・3語の氏名・空白のない氏名・英字の氏名・中黒と長音・2月29日生まれ・性別 other と unknown・最古の生年月日・住所や電話のない患者を持つ。
/// 値は 5.2節の方針の形（姓は「架空」で始まる、郵便番号は 000、住所は「架空県」、電話は 000-）。
/// 試験が値を文字列で持つ必要がある場面（InlineData など）のために、値は定数でも置く。
/// </summary>
internal static class SyntheticPatientCatalog
{
    // P1：全角空白の姓名。住所・電話あり。登録の後に連絡先を直し（<c>P1Contact*</c>）、続けて識別情報を3語の氏名に直す（<c>P1Corrected*</c>）。
    public const string P1Name = "架空川　太郎";
    public const string P1Kana = "カクウガワ　タロウ";
    public const string P1BirthDate = "1980-04-02";
    public const string P1Sex = "male";
    public const string P1Postal = "0000001";
    public const string P1Address = "架空県架空市架空町1-2-3";
    public const string P1Phone = "000-0000-0001";

    public const string P1ContactPostal = "0000002";
    public const string P1ContactAddress = "架空県架空市架空町9-9-9";
    public const string P1ContactPhone = "000-1111-2222";

    /// <summary>連絡先の電話番号の保存の形（区切りを除く）。</summary>
    public const string P1ContactPhoneStored = "00011112222";

    public const string P1CorrectedName = "架空川　太郎　次郎";
    public const string P1CorrectedKana = "カクウガワ　タロウ　ジロウ";

    // 3語の氏名の分け目（姓＝先頭の2語、名＝最後の1語）。分け目の列が DB にできるまで、試験が変換を直接呼ぶときの値。
    public const string P1CorrectedFamily = "架空川　太郎";
    public const string P1CorrectedGiven = "次郎";
    public const string P1CorrectedKanaFamily = "カクウガワ　タロウ";
    public const string P1CorrectedKanaGiven = "ジロウ";

    // JP-CLINS 向けの書き出しは、全角空白を半角空白にする（fhir-interchange.md 5.5節）。上の値の半角空白の形。
    public const string P1CorrectedNameHalfWidth = "架空川 太郎 次郎";
    public const string P1CorrectedFamilyHalfWidth = "架空川 太郎";
    public const string P1CorrectedKanaHalfWidth = "カクウガワ タロウ ジロウ";
    public const string P1CorrectedKanaFamilyHalfWidth = "カクウガワ タロウ";

    // P2：英字の氏名（名が先）、性別 other、2月29日生まれ。郵便番号・住所・電話なし。
    public const string P2Name = "John Kakuuzawa";
    public const string P2Kana = "ジョン　カクウザワ";
    public const string P2BirthDate = "2000-02-29";
    public const string P2Sex = "other";

    /// <summary>登録で語の間の空白は全角1つになる（保存の形）。</summary>
    public const string P2NameStored = "John　Kakuuzawa";

    public const string P2KanaHalfWidth = "ジョン カクウザワ";

    public const string P2Family = "John";
    public const string P2Given = "Kakuuzawa";
    public const string P2KanaFamily = "ジョン";
    public const string P2KanaGiven = "カクウザワ";

    // P3：空白のない氏名、最古の生年月日（1870-01-01）、性別 unknown。郵便番号だけ。
    public const string P3Name = "架空原花子";
    public const string P3Kana = "カクウバラハナコ";
    public const string P3BirthDate = "1870-01-01";
    public const string P3Sex = "unknown";
    public const string P3Postal = "0000010";

    // P4：中黒と長音。住所・電話あり、郵便番号なし。
    public const string P4Name = "架空橋　ルーシー・マリー";
    public const string P4Kana = "カクウバシ　ルーシー・マリー";
    public const string P4BirthDate = "1990-12-31";
    public const string P4Sex = "female";
    public const string P4Address = "架空県架空町";
    public const string P4Phone = "000-0000-0004";

    // 往復変換の試験の補助：氏名だけを変えて登録する患者（訂正の前の氏名）。
    public const string OtherName = "架空沢　一郎";
    public const string OtherKana = "カクウザワ　イチロウ";

    /// <summary>落ちやすい形の一覧（登録の入力。P1〜P4 の順）。</summary>
    public static IReadOnlyList<InterchangeShape> InterchangeShapes { get; } =
    [
        new(P1Name, P1Kana, P1BirthDate, P1Sex, P1Postal, P1Address, P1Phone),
        new(P2Name, P2Kana, P2BirthDate, P2Sex, null, null, null),
        new(P3Name, P3Kana, P3BirthDate, P3Sex, P3Postal, null, null),
        new(P4Name, P4Kana, P4BirthDate, P4Sex, null, P4Address, P4Phone),
    ];

    /// <summary>訂正の値（P1 の識別情報の訂正の後の氏名・カナ。3語）。</summary>
    public static InterchangeShape CorrectedP1 { get; } = new(P1CorrectedName, P1CorrectedKana, P1BirthDate, P1Sex, P1ContactPostal, P1ContactAddress, P1ContactPhone);
}
