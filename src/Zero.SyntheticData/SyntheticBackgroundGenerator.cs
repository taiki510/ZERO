using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Zero.Modules.Patients;

namespace Zero.SyntheticData;

/// <summary>生成した保険1件（記録の識別子と内容）。</summary>
internal sealed record SyntheticInsurance(InsuranceRequestId RequestId, NewInsurance Input)
{
    public override string ToString() => $"SyntheticInsurance({Input.Kind})"; // 保険の番号を文字列に出さない
}

/// <summary>生成したアレルギー1件（記録の識別子と内容）。</summary>
internal sealed record SyntheticAllergy(BackgroundRequestId RequestId, NewAllergy Input)
{
    public override string ToString() => $"SyntheticAllergy({Input.Category})"; // 原因・症状を文字列に出さない
}

/// <summary>患者1人に付ける保険・アレルギー。<see cref="Insurances"/> は主保険、公費の順（あるものだけ）。</summary>
internal sealed record SyntheticBackground(int Index, IReadOnlyList<SyntheticInsurance> Insurances, IReadOnlyList<SyntheticAllergy> Allergies);

/// <summary>
/// 架空の保険・アレルギーの生成（DB を使わない純粋な部品。docs/specs/synthetic-patients.md 5.2節・8節）。
/// 患者の基本情報とは別の乱数の流れ（<see cref="Stream"/>）から作るので、保険・アレルギーを足しても、患者の基本情報と登録の識別子は変わらない
/// （すでに患者だけが入っている DB に、同じ種でもう一度流して、保険・アレルギーだけを足せる）。同じ種なら同じ内容と識別子で、件数を変えても前の件は同じ。
/// 保険者番号・公費負担者番号は都道府県に当たる桁を <c>00</c> にし（insurance.md 8.4節）、記号は「カクウ」を含め、アレルギーの原因は「架空」で始める。
/// 割合（目安）：主保険 約95%、公費 約10%、アレルギー 約20%の患者に1〜2件。
/// </summary>
internal static class SyntheticBackgroundGenerator
{
    /// <summary>患者の基本情報の流れ（0）と分けるための印。</summary>
    internal const ulong Stream = 0x5EED_B0CC_0000_0001UL;

    // 法別番号（主保険：協会けんぽ・組合・共済・国保・後期高齢者など。公費：それぞれの法別）。都道府県に当たる桁は 00 にする。
    private static readonly string[] MedicalLegalCodes = ["01", "02", "03", "04", "06", "07", "34", "39", "67"];
    private static readonly string[] PublicLegalCodes = ["12", "15", "19", "21", "54"];

    private static readonly string[] DrugCauses = ["架空薬A", "架空薬B", "架空薬C", "架空薬D", "架空薬E", "架空薬F", "架空薬G", "架空薬H"];
    private static readonly string[] FoodCauses = ["架空食品A", "架空食品B", "架空食品C", "架空食品D", "架空食品E", "架空食品F"];
    private static readonly string[] OtherCauses = ["架空物質A", "架空物質B", "架空物質C", "架空物質D"];
    private static readonly string?[] Symptoms = ["発疹", "かゆみ", "嘔吐", "息苦しさ", "じんましん", null, null];

    /// <summary>保険・アレルギーの記録の識別子。<c>SHA-256("zero-synthetic-patients/v1/" + 種 + "/" + i + "/" + 種類)</c> の先頭16バイトから作る（患者の識別子と同じ作り方）。</summary>
    internal static Guid RequestGuid(int seed, int index, string part)
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"zero-synthetic-patients/{SyntheticPatientGenerator.RuleVersion}/{seed}/{index}/{part}");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary><paramref name="index"/> 件目の患者に付ける保険・アレルギー。</summary>
    public static SyntheticBackground For(int seed, int index)
    {
        var random = SplitMix64.ForItem(seed, index, Stream);
        var insurances = new List<SyntheticInsurance>(2);
        if (random.Percent() < 95)
        {
            insurances.Add(new SyntheticInsurance(new InsuranceRequestId(RequestGuid(seed, index, "insurance-medical")), Medical(ref random)));
        }

        if (random.Percent() < 10)
        {
            insurances.Add(new SyntheticInsurance(new InsuranceRequestId(RequestGuid(seed, index, "insurance-public")), PublicExpense(ref random)));
        }

        var allergies = new List<SyntheticAllergy>(2);
        if (random.Percent() < 20)
        {
            var count = 1 + random.Next(2);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var n = 0; n < count; n++)
            {
                var allergy = Allergy(ref random);
                if (seen.Add(allergy.Cause))
                {
                    allergies.Add(new SyntheticAllergy(new BackgroundRequestId(RequestGuid(seed, index, "allergy-" + n.ToString(CultureInfo.InvariantCulture))), allergy));
                }
            }
        }

        return new SyntheticBackground(index, insurances, allergies);
    }

    private static NewInsurance Medical(ref SplitMix64 random)
    {
        var legal = MedicalLegalCodes[random.Next(MedicalLegalCodes.Length)];
        // 法別番号2桁＋都道府県番号 00＋保険者別番号3桁＋検証番号1桁（検証番号の規則は確かめない。insurance.md 12節の2）。
        var insurer = string.Create(CultureInfo.InvariantCulture, $"{legal}00{random.Next(1000):D3}{random.Next(10)}");
        var (from, to) = Period(ref random);
        return new NewInsurance
        {
            Kind = InsuranceKind.Medical,
            InsurerNumber = new InsurerNumber(insurer),
            InsuredSymbol = random.Percent() < 70 ? string.Create(CultureInfo.InvariantCulture, $"カクウ{random.Next(100):D2}") : null,
            InsuredNumber = (1 + random.Next(9999)).ToString(CultureInfo.InvariantCulture),
            InsuredBranch = random.Percent() < 60 ? string.Create(CultureInfo.InvariantCulture, $"{random.Next(100):D2}") : null,
            InsuredRelationship = random.Percent() < 70 ? InsuredRelationship.Insured : InsuredRelationship.Dependent,
            ValidFrom = from,
            ValidTo = to,
        };
    }

    private static NewInsurance PublicExpense(ref SplitMix64 random)
    {
        var legal = PublicLegalCodes[random.Next(PublicLegalCodes.Length)];
        var payer = string.Create(CultureInfo.InvariantCulture, $"{legal}00{random.Next(1000):D3}{random.Next(10)}");
        var (from, to) = Period(ref random);
        return new NewInsurance
        {
            Kind = InsuranceKind.PublicExpense,
            PayerNumber = new PublicExpensePayerNumber(payer),
            RecipientNumber = new PublicExpenseRecipientNumber(string.Create(CultureInfo.InvariantCulture, $"{1 + random.Next(9999):D7}")),
            ValidFrom = from,
            ValidTo = to,
        };
    }

    /// <summary>有効期間（今日の日付に頼らない固定の範囲。終わりは約15%にだけ入れる）。</summary>
    private static (DateOnly From, DateOnly? To) Period(ref SplitMix64 random)
    {
        var from = new DateOnly(2018, 1, 1).AddDays(random.Next(365 * 6));
        DateOnly? to = random.Percent() < 15 ? from.AddDays(180 + random.Next(540)) : null;
        return (from, to);
    }

    private static NewAllergy Allergy(ref SplitMix64 random)
    {
        var (category, causes) = random.Percent() switch
        {
            < 55 => (AllergyCategory.Drug, DrugCauses),
            < 85 => (AllergyCategory.Food, FoodCauses),
            _ => (AllergyCategory.Other, OtherCauses),
        };
        return new NewAllergy { Category = category, Cause = causes[random.Next(causes.Length)], Symptom = Symptoms[random.Next(Symptoms.Length)] };
    }
}
