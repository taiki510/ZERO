using Zero.Modules.Patients;

namespace Zero.Api.Tests.Patients;

/// <summary>
/// #1629（リスクA）の受入試験：患者番号の入力の口が、正規化の関数が例外を投げる文字（U+FFFE、対でないサロゲート）を、例外でなく「読めない」とすること
/// （specimen-collection.md 12節の5。Damm の計算を Zero.Kernel に移す、分け方の1つ目の PR で当てる）。実装より先に qa が書いた。
/// </summary>
public sealed class Issue1629PatientNumberInputTests
{
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Issue", "1629")]
    [Trait("Req", "REQ-101-2")]
    public void A_patient_number_with_a_noncharacter_or_an_unpaired_surrogate_is_refused_without_an_exception()
    {
        Assert.True(PatientNumber.TryParse("13", out _)); // 対照
        // 文字の値は、試験の名前と出力に載せない（xunit の出力に書けないため）ので、番号で示す
        string[] inputs = ["13\uFFFE", "\uFFFE", "1\uD8003", "\uDC0013", "13\uD83D", "\uDE00\uD83D13"];
        for (var i = 0; i < inputs.Length; i++)
        {
            var input = inputs[i];
            var thrown = Record.Exception(() => Assert.False(PatientNumber.TryParse(input, out _)));
            Assert.True(thrown is null, $"{i} 番目の入力で {thrown?.GetType().Name}");
        }
    }
}
