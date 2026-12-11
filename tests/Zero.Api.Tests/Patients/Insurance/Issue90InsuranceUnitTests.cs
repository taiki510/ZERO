using System.Text.Json;
using Zero.Modules.Access;
using Zero.Modules.Patients;

namespace Zero.Api.Tests.Patients.Insurance;

/// <summary>保険の専用の型・期間の内外の規則・権限の包含（insurance.md 10.1節。DB なし）。番号は架空（8.4節）。</summary>
public sealed class Issue90InsuranceUnitTests
{
    [Theory]
    [Trait("Req", "NFR-014-2")]
    [InlineData("06000003", "06000003")]
    [InlineData("000001", "000001")] // 先頭の 0 を落とさない
    [InlineData("０６０００００３", "06000003")] // 全角の数字
    [InlineData("06-000-003", "06000003")]
    [InlineData(" 0600 0003　", "06000003")]
    public void Issue90_NFR014_2_保険者番号は整えて6桁か8桁の数字にする(string input, string expected)
    {
        Assert.True(InsurerNumber.TryParse(input, out var number));
        Assert.Equal(expected, number.Value);
    }

    [Theory]
    [Trait("Req", "NFR-014-2")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0600003")]
    [InlineData("060000031")]
    [InlineData("0600000A")]
    [InlineData("06000003\n")]
    [InlineData("06000003\r")]
    [InlineData("06000003.")]
    public void Issue90_NFR014_2_保険者番号の形でない値は読めず構築子も拒む(string? input)
    {
        Assert.False(InsurerNumber.TryParse(input, out _));
        if (input is not null)
        {
            Assert.Throws<ArgumentException>(() => new InsurerNumber(input));
        }
    }

    [Fact]
    [Trait("Req", "NFR-014-2")]
    public void Issue90_NFR014_2_公費負担者番号は8桁で受給者番号は7桁の数字で改行つきは拒む()
    {
        Assert.True(PublicExpensePayerNumber.TryParse("５４０００００４", out var payer));
        Assert.Equal("54000004", payer.Value);
        Assert.False(PublicExpensePayerNumber.TryParse("540004", out _));
        Assert.Throws<ArgumentException>(() => new PublicExpensePayerNumber("54000004\n"));
        Assert.True(PublicExpenseRecipientNumber.TryParse("000-0001", out var recipient));
        Assert.Equal("0000001", recipient.Value);
        Assert.False(PublicExpenseRecipientNumber.TryParse("00000001", out _));
        Assert.Throws<ArgumentException>(() => new PublicExpenseRecipientNumber("0000001\n"));
    }

    [Fact]
    [Trait("Req", "NFR-014-2")]
    public void Issue90_NFR014_2_番号の型はJSONで文字列として読み書きし形の違う値を拒む()
    {
        Assert.Equal("\"06000003\"", JsonSerializer.Serialize(new InsurerNumber("06000003")));
        Assert.Equal("06000003", JsonSerializer.Deserialize<InsurerNumber>("\"06000003\"").Value);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<InsurerNumber>("6000003"));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PublicExpensePayerNumber>("\"5400000\""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<InsuranceId>("\"00000000-0000-0000-0000-000000000000\""));
        Assert.Throws<ArgumentException>(() => InsuranceVersionId.From(Guid.Empty));
    }

    [Fact]
    [Trait("Req", "REQ-207-1")]
    public void Issue90_REQ207_1_有効期間は開始日が終了日より後なら作れない()
    {
        Assert.Throws<ArgumentException>(() => new InsuranceValidityPeriod(new DateOnly(2026, 5, 1), new DateOnly(2026, 4, 30)));
        var same = new InsuranceValidityPeriod(new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 1));
        Assert.Equal(same.From, same.To);
    }

    [Theory]
    [Trait("Req", "REQ-207-2")]
    [InlineData("2026-04-01", "2026-09-30", "2026-03-31", InsuranceValidityStatus.NotYetValid)]
    [InlineData("2026-04-01", "2026-09-30", "2026-04-01", InsuranceValidityStatus.Within)] // 開始日ちょうど
    [InlineData("2026-04-01", "2026-09-30", "2026-06-15", InsuranceValidityStatus.Within)]
    [InlineData("2026-04-01", "2026-09-30", "2026-09-30", InsuranceValidityStatus.Within)] // 終了日ちょうど
    [InlineData("2026-04-01", "2026-09-30", "2026-10-01", InsuranceValidityStatus.Expired)]
    [InlineData("2026-04-01", null, "2026-03-31", InsuranceValidityStatus.NotYetValid)] // 開始日だけ
    [InlineData("2026-04-01", null, "2099-01-01", InsuranceValidityStatus.Within)]
    [InlineData(null, "2026-09-30", "2000-01-01", InsuranceValidityStatus.Within)] // 終了日だけ
    [InlineData(null, "2026-09-30", "2026-10-01", InsuranceValidityStatus.Expired)]
    [InlineData(null, null, "2026-06-15", InsuranceValidityStatus.Unspecified)] // どちらもない
    public void Issue90_REQ207_2_期間の内外の判定は開始日と終了日を含み片方だけならある方で決める(string? from, string? to, string on, InsuranceValidityStatus expected)
    {
        var period = new InsuranceValidityPeriod(from is null ? null : DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture), to is null ? null : DateOnly.Parse(to, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(expected, InsuranceValidity.On(period, DateOnly.Parse(on, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    [Trait("Req", "REQ-208-5")]
    public void Issue90_REQ208_5_確かめ待ちを読める職種はみな保険を読めるので保険の行を足しても見られない職員に出ない()
    {
        var register = PermissionTable.Rows.Single(r => r.Write == Operation.PatientRegister);
        var insurance = PermissionTable.Rows.Single(r => r.Write == Operation.InsuranceRecord);
        foreach (var role in StaffRoles.All)
        {
            if (register.For(role) != Cell.No)
            {
                Assert.True(insurance.For(role) is Cell.Yes or Cell.ViewOnly, $"{role} は確かめ待ちを読めるが保険を読めない");
            }
        }
    }
}
