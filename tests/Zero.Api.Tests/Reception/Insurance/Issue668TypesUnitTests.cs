using Zero.Modules.Access;
using Zero.Modules.Reception;

namespace Zero.Api.Tests.Reception.Insurance;

/// <summary>受付の保険の選択・資格確認の専用の型（reception-insurance.md 5.4節。#668）と、取り込みが置いている権限の表の前提（8節）。</summary>
public sealed class Issue668TypesUnitTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Issue668_位置の型は0から4を受ける(int value) => Assert.Equal(value, new InsuranceSelectionPosition(value).Value);

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    public void Issue668_位置の型は0から4の外を拒む(int value) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new InsuranceSelectionPosition(value));

    [Fact]
    public void Issue668_公費の位置は主保険の位置を作れない() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => InsuranceSelectionPosition.PublicExpense(0));

    [Fact]
    public void Issue668_選択と資格確認のIDは空のGUIDを拒む()
    {
        Assert.Throws<ArgumentException>(() => EncounterInsuranceSelectionId.From(Guid.Empty));
        Assert.Throws<ArgumentException>(() => EncounterEligibilityCheckId.From(Guid.Empty));
    }

    /// <summary>
    /// 取り込み（tenant-export.md）は、選択・資格確認の職員を appointment.manage だけで照らす。「appointment.manage を持ちうる職種はみな
    /// insurance.record.view を持つ」という前提が表の変更で崩れたら、ここで落ちる（PR #657 のセキュリティの推奨）。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-701")]
    public void Issue668_受付の予約を扱いうる職種はみな保険を見られる()
    {
        var appointment = PermissionTable.Rows.Single(r => r.Write == Operation.AppointmentManage);
        var insurance = PermissionTable.Rows.Single(r => r.View == Operation.InsuranceRecordView);
        var roles = StaffRoles.All.Where(r => appointment.For(r) is Cell.Yes or Cell.BySetting).ToList();

        Assert.NotEmpty(roles);
        Assert.All(roles, role => Assert.True(insurance.For(role) is Cell.Yes or Cell.ViewOnly, $"{role} は受付の予約を扱えるが保険を見られない"));
    }
}
