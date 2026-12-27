using Zero.Api.Tests.FhirApi.Interchange;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 運用者のコマンドが断ったときの標準エラーに、渡したパスワードが混ざらないこと（#84 の実装D。docs/specs/staff-administration.md 12節の「秘密の扱い」、21.5節の D-15）。実装前の受入テスト。
/// 標準エラーはプロセスに1つなので、ほかの試験と重ねずに動かす集まりに入れる。
/// </summary>
[Trait("Issue", "84")]
[Trait("Status", "Pending")]
[Collection(nameof(Issue307ConsoleCapture))]
public sealed class Issue84OperatorCommandConsoleTests : Issue84OperatorTestBase
{
    [Theory]
    [InlineData("weak-password")]
    [InlineData("not-an-admin")]
    [InlineData("suspend-nobody")]
    [InlineData("audit-broken")]
    [Trait("Req", "SA-42")]
    public async Task SA42_the_password_given_to_the_recovery_never_appears_in_the_message_of_the_refusal(string mistake)
    {
        var (tenant, _, admin) = await OneAdminAsync();
        var nurse = await NurseAsync(tenant);
        var password = mistake == "weak-password" ? "zQ7kWv" : StaffOperator.Temporary;
        if (mistake == "audit-broken") await StaffOperator.BreakAuditAsync(Root);
        string[] suspend = mistake == "suspend-nobody" ? ["--suspend", "nobody.at.all"] : [];
        var error = new StringWriter();
        var original = Console.Error;
        int exit;
        string output;
        Console.SetError(error);
        try
        {
            (exit, output) = await StaffOperator.RunAsync(Root, password + "\n",
                [StaffOperator.Recover, tenant.Code, (mistake == "not-an-admin" ? nurse : admin).User.UserId, .. suspend, "--reason", StaffOperator.Reason]);
        }
        finally
        {
            Console.SetError(original);
        }

        Assert.NotEqual(0, exit);
        Assert.False(string.IsNullOrWhiteSpace(error.ToString()), "断った理由が、標準エラーに何も出ていない");
        Assert.DoesNotContain(password, error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(password, output, StringComparison.Ordinal);
    }
}
