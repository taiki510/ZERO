using System.Text.RegularExpressions;
using Zero.Modules.Access;
using Zero.Modules.Records;

namespace Zero.Api.Tests.Records;

/// <summary>確定していない記録の一覧（#1599、docs/specs/unfinalized-records.md）の、実装で決めたことの試験（実装担当）。受入テストは Issue1599*AcceptanceTests。</summary>
[Trait("Issue", "1599")]
public sealed partial class UnfinalizedRecordsImplementationTests : Issue1599TestBase
{
    /// <summary>
    /// 書き手が確定できるかを決める「種類 → 書く操作」の表に、DB が受け付ける記録の種類がすべてあり、余分もない（#1604 のセキュリティ R3）。種類を足して表に足し忘れると、
    /// 全職員の分が 500 になるので、ここで先に落とす。どの種類がどの操作かも、1つずつ書き写して照らす。
    /// </summary>
    [Fact]
    [Trait("Req", "REQ-325-2")]
    public async Task Every_kind_of_record_the_database_accepts_has_its_own_operation_for_whether_the_author_can_finalize()
    {
        var check = (string)(await ScalarAdminAsync(
            "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 'ck_clinical_record_type' AND conrelid = 'records.clinical_record'::regclass"))!;
        var accepted = Quoted().Matches(check).Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(accepted, RecordsEndpoints.WriteOperationsByRecordType.Keys.Order(StringComparer.Ordinal));
        Assert.Same(Operation.PhysicianRecordWrite, RecordsEndpoints.WriteOperationsByRecordType[Soap]);
        Assert.Same(Operation.PhysicianRecordWrite, RecordsEndpoints.WriteOperationsByRecordType[Addendum]);
        Assert.Same(Operation.NutritionRecordWrite, RecordsEndpoints.WriteOperationsByRecordType[Nutrition]);
    }

    [GeneratedRegex("'([a-z_]+)'")]
    private static partial Regex Quoted();
}
