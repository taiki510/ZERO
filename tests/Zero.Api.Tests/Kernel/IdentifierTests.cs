using System.Text.Json;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.Kernel;

/// <summary>
/// 識別子の型が、空の GUID（default や引数なしの構築子でできる値）を、DBに届く前のどの箇所でも拒むこと
/// （docs/specs/m2-modules.md 4節の1〜3。型ごとに確かめる）。
/// </summary>
public sealed class IdentifierTests
{
    private static readonly Guid Sample = Guid.Parse("c0000000-0000-4000-8000-0000000000c1");

    private static void AssertRejectsEmptyEverywhere<T>()
        where T : struct, IGuidIdentifier<T>
    {
        // 構築子
        Assert.Throws<ArgumentException>(() => T.From(Guid.Empty));

        // EF Core の値の変換（書き込み・読み込みの両方）
        var converter = new GuidIdentifierValueConverter<T>();
        Assert.Throws<ArgumentException>(() => converter.ConvertToProvider(default(T)));
        Assert.Throws<ArgumentException>(() => converter.ConvertFromProvider(Guid.Empty));
        Assert.Equal(Sample, converter.ConvertToProvider(T.From(Sample)));
        Assert.Equal(T.From(Sample), converter.ConvertFromProvider(Sample));

        // 外からの入力（パスの文字列、本文の JSON）
        Assert.False(GuidIdentifier.TryParse<T>(Guid.Empty.ToString(), out _));
        Assert.False(GuidIdentifier.TryParse<T>("not-a-guid", out _));
        Assert.False(GuidIdentifier.TryParse<T>(null, out _));
        Assert.True(GuidIdentifier.TryParse<T>(Sample.ToString(), out var parsed));
        Assert.Equal(Sample, parsed.Value);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<T>($"\"{Guid.Empty}\""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<T>("123"));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(default(T)));
        Assert.Equal(T.From(Sample), JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(T.From(Sample))));
    }

    [Fact]
    [Trait("Req", "NFR-015-3")]
    public void NFR015_3_tenant_id_rejects_the_empty_guid_in_constructor_db_conversion_and_input() => AssertRejectsEmptyEverywhere<TenantId>();

    [Fact]
    [Trait("Req", "NFR-014-2")]
    public void NFR014_2_patient_id_rejects_the_empty_guid_in_constructor_db_conversion_and_input() => AssertRejectsEmptyEverywhere<PatientId>();

    [Fact]
    [Trait("Req", "NFR-015-3")]
    public void NFR015_3_user_id_rejects_the_empty_guid_in_constructor_db_conversion_and_input() => AssertRejectsEmptyEverywhere<UserId>();

    [Fact]
    [Trait("Req", "NFR-015-3")]
    public void NFR015_3_staff_id_rejects_the_empty_guid_in_constructor_db_conversion_and_input() => AssertRejectsEmptyEverywhere<StaffId>();

    [Fact]
    [Trait("Req", "NFR-015-3")]
    public void NFR015_3_minimal_api_route_binding_rejects_the_empty_guid()
    {
        // Minimal API はパスの値を static TryParse(string, out T) で変える。失敗は 400 になる。
        Assert.False(TenantId.TryParse(Guid.Empty.ToString(), out _));
        Assert.False(PatientId.TryParse(Guid.Empty.ToString(), out _));
        Assert.True(PatientId.TryParse(Sample.ToString(), out var id));
        Assert.Equal(Sample, id.Value);
    }
}
