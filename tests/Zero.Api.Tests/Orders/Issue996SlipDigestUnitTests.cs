using Zero.Modules.Orders;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 窓で見た中身と刷る中身を照らす要約値と、使用期間（docs/specs/prescription-slips.md 3.7・7.1 の手順6・8.1、#996）の、API からは作りにくい境目の単体の試験。
/// 日付をまたいだ発行は、API の試験では時計を動かせないので、ここで確かめる（PR #1066 の「確かめていないこと」から回したもの）。
/// </summary>
[Trait("Req", "REQ-511-2")]
[Trait("Issue", "996")]
public sealed class Issue996SlipDigestUnitTests
{
    private static readonly DateOnly Day = new(2026, 12, 17);

    private static SlipDraft Draft(DateOnly slipDate, int issueNumber = 1, SlipReissueInput? reissue = null, string name = "架空　太郎", string note = "", string? relationship = null)
    {
        Assert.True(DoseUnitCode.TryParse("tablet", out var unit));
        var amount = DoseAmount.Parse("1", 0).Amount ?? throw new InvalidOperationException("量を読めない");
        return PrescriptionSlipComposer.Compose(new SlipInput(
            issueNumber, slipDate, reissue, new SlipPatientInput("13", name, new DateOnly(1958, 4, 5), "male", relationship), null,
            new SlipFacilityText("架空内科", "架空県架空市1-1", "000-000-0000", "99", "1", "0000000"), new SlipPrescriberText("架空 一郎", "seal"),
            [new SlipLineInput(1, "架空錠", "oral", new UniformDose(new DoseQuantity(amount, unit, DosePer.Once, DoseSubstance.Product)), 0, "錠", null, "", "1日3回 毎食後", 3, "days", 28, note)], []));
    }

    [Fact]
    [Trait("Hazard", "HZ-564")]
    public void PS50_the_digest_of_a_first_issue_changes_when_the_day_changes_so_a_window_opened_yesterday_cannot_print_today()
    {
        // 第1回の交付年月日は発行の日。23:59 に開いた窓の要約値は、日付が変わった後の発行と合わない（409 slip-preview-changed）
        var opened = Draft(Day).Digest(Day, false);
        var issued = Draft(Day.AddDays(1)).Digest(Day.AddDays(1), false);
        Assert.NotEqual(opened, issued);
        Assert.Equal(opened, Draft(Day).Digest(Day, false));
    }

    [Fact]
    [Trait("Hazard", "HZ-564")]
    public void PS50_the_digest_changes_with_the_patient_the_lines_the_issue_number_and_both_warnings()
    {
        var baseline = Draft(Day).Digest(Day, false);
        var previous = new SlipReissueInput(null, false, "3F9A21C0-1");
        string[] others =
        [
            Draft(Day, name: "架空　太朗").Digest(Day, false),
            Draft(Day, note: "朝は食後").Digest(Day, false),
            Draft(Day, relationship: "dependent").Digest(Day, false),
            Draft(Day).Digest(Day, true), // 保険の有効期間の外の知らせ
            Draft(Day).Digest(Day.AddDays(4), false), // 使用期間を過ぎる知らせ
            Draft(Day, 2, previous).Digest(Day, false),
            Draft(Day, 3, previous).Digest(Day, false),
        ];
        Assert.DoesNotContain(baseline, others);
        Assert.Equal(others.Length, others.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void PS50_the_reissue_cause_is_chosen_in_the_window_and_does_not_change_the_digest()
    {
        static SlipDraft Of(string? cause) => Draft(Day, 2, new SlipReissueInput(cause, false, "3F9A21C0-1"));
        Assert.Equal(Of(null).Digest(Day, false), Of("lost").Digest(Day, false));
    }

    [Theory]
    [InlineData("2026-12-17", false)]
    [InlineData("2026-12-20", false)] // 交付の日を含めて4日目
    [InlineData("2026-12-21", true)]
    public void PS13_the_use_period_includes_the_day_of_issue_and_ends_after_the_fourth_day(string on, bool elapsed)
    {
        Assert.Equal(new DateOnly(2026, 12, 20), PrescriptionSlipComposer.UsePeriodLastDate(Day));
        Assert.Equal(elapsed, PrescriptionSlipComposer.UsePeriodElapsed(Day, DateOnly.ParseExact(on, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Theory]
    [InlineData(2, "1")]
    [InlineData(10, "9")]
    [InlineData(100, "99")]
    public void PS10_the_reissue_remark_names_the_same_prescription_and_the_previous_label_and_fits_two_rows(int issueNumber, string previous)
    {
        var label = $"3F9A21C0-{previous}";
        var draft = Draft(Day, issueNumber, new SlipReissueInput(null, false, label));
        var remark = Assert.IsType<SlipReissueText>(draft.Reissue).Remark;
        Assert.Equal($"再発行（第{issueNumber}回）。同じ処方の、この紙より前に発行した処方箋（第{previous}回まで。直前の発行の番号 {label}）は使用しないでください。", remark);
        // どの回でも備考の基準の2段に収まり、処方の欄の段を減らさない（6.7・17.7）
        Assert.InRange(PrescriptionSlipComposer.HalfWidths(remark), 1, PrescriptionSlipComposer.SlipRemarksCharsPerRow * 4);
        Assert.Equal(0, PrescriptionSlipComposer.ExcessRows(draft.Patient, draft.Insurance, draft.Facility, draft.Prescriber, remark, []));
        Assert.DoesNotContain("2026", remark, StringComparison.Ordinal);
    }
}
