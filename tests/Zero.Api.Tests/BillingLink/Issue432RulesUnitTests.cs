using Zero.Kernel.Identifiers;
using Zero.Modules.BillingLink;
using Zero.Modules.Reception;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #432（BL-6）の照合の分け方（<c>ReconciliationRules</c>）の単体の試験。DB も部品も使わない。
/// 模擬の相手では作りにくい入力（患者番号・診療科の違い、削除が済んでいない中途データ）を、決め方に直接渡して確かめる
/// （PR #482 の臨床安全の必須1・推奨1）。期待は設計メモ 13.3・13.4 の表（billing-link-m3.md）の符号で書く。
/// </summary>
public sealed class Issue432RulesUnitTests
{
    private const string Ref = "V0001";

    private static ExternalPatientNumber Number(string text) => ExternalPatientNumber.TryParse(text, out var n) ? n : throw new ArgumentException(text);

    private static ReceiptDepartmentCode Department(string text) => ReceiptDepartmentCode.TryParse(text, out var d) ? d : throw new ArgumentException(text);

    private static ReceiptPhysicianCode Physician(string text) => ReceiptPhysicianCode.TryParse(text, out var p) ? p : throw new ArgumentException(text);

    private static ReceiptVisitListItem Receipt(string number, string department, string physician = "D0001", TimeOnly? time = null) =>
        new(ExternalVisitRef.TryParse(Ref, out var r) ? r : throw new ArgumentException(Ref), Number(number), new DateOnly(2026, 12, 9), Department(department),
            new ReceiptVisitFacts(Physician(physician), Department(department), time ?? new TimeOnly(9, 30)), null);

    private static ReconZeroVisit Zero(string linkNumber = "123", string linkDepartment = "01", bool cancelled = false) =>
        new(new EncounterId(Guid.NewGuid()), PatientId.New(), Guid.NewGuid(), linkNumber, linkDepartment, "D0001", new TimeOnly(9, 30, 15),
            Guid.NewGuid(), Ref, "zero", linkNumber, linkDepartment, "accepted", false, cancelled);

    private static ReconItem Only(ReconZeroVisit zero, ReceiptVisitListItem receipt) =>
        Assert.Single(ReconciliationRules.Classify([zero], [receipt], "zero", new Dictionary<string, PatientId>()));

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public void AC2_the_same_visit_is_a_match_as_the_control_of_the_tests_below()
    {
        var item = Only(Zero(), Receipt("123", "01"));

        Assert.Equal("match", item.Kind);
        Assert.Empty(item.Reasons);
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public void AC2_a_linked_visit_whose_patient_number_differs_at_the_receipt_system_is_a_mismatch_by_patient_number()
    {
        var item = Only(Zero(linkNumber: "123"), Receipt("124", "01"));

        Assert.Equal("mismatch", item.Kind);
        Assert.Equal(["patient_number"], item.Reasons);
        Assert.Equal("124", item.ReceiptPatientNumber); // 職員が見比べられるよう、レセコンの側の値を行に残す
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-107")]
    public void AC2_a_linked_visit_whose_department_differs_at_the_receipt_system_is_a_mismatch_by_department()
    {
        var item = Only(Zero(linkDepartment: "01"), Receipt("123", "02"));

        Assert.Equal("mismatch", item.Kind);
        Assert.Equal(["department"], item.Reasons);
        Assert.Equal("02", item.ReceiptDepartmentCode);
    }

    [Fact]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-123")]
    public void HZ123_a_cancelled_zero_encounter_with_no_receipt_visit_is_a_match_only_when_it_was_read_as_cancelled()
    {
        // 推奨3：取消と読めた受付だけが「両方で取り消した」の一致。読めなかった受付（Cancelled=false）は receipt_visit_missing
        var read = Assert.Single(ReconciliationRules.Classify([Zero(cancelled: true)], [], "zero", new Dictionary<string, PatientId>()));
        var notRead = Assert.Single(ReconciliationRules.Classify([Zero(cancelled: false)], [], "zero", new Dictionary<string, PatientId>()));

        Assert.Equal("match", read.Kind);
        Assert.Equal("mismatch", notRead.Kind);
        Assert.Equal(["receipt_visit_missing"], notRead.Reasons);
    }

    [Theory]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-111")]
    [InlineData("rejected")]
    [InlineData("still_present")]
    [InlineData("not_delivered")]
    [InlineData("auth_failure")]
    [InlineData("other_terminal_in_use")]
    public void HZ111_medical_data_whose_deletion_did_not_take_and_is_still_at_the_receipt_system_is_never_a_match(string deletion)
    {
        // 必須1：元の世代の受理で「あるはず」と読まない。消したいのに残っているので食い違い
        var expectation = ReconciliationRules.Expect("accepted", deletion, "M0001");

        Assert.Equal(MedicalExpectation.DeletionNotDone, expectation);
        Assert.Equal(["medical_data_deletion_not_done"], ReconciliationRules.MedicalReasons(expectation, "M0001", ["M0001"], fixedAtReceipt: false));
        Assert.Empty(ReconciliationRules.MedicalReasons(expectation, "M0001", [], fixedAtReceipt: false)); // 対照：レセコンから消えていれば理由はない
    }

    [Theory]
    [Trait("Req", "REQ-504-1")]
    [Trait("Hazard", "HZ-111")]
    [InlineData("deleting")]
    [InlineData("unknown")]
    public void HZ111_medical_data_whose_deletion_is_in_flight_stays_unsettled(string deletion)
    {
        var expectation = ReconciliationRules.Expect("accepted", deletion, "M0001");

        Assert.Equal(MedicalExpectation.Unsettled, expectation);
        Assert.Equal(["medical_data_unsettled"], ReconciliationRules.MedicalReasons(expectation, "M0001", [], fixedAtReceipt: false));
    }
}
