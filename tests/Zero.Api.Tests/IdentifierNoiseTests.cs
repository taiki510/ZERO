namespace Zero.Api.Tests;

/// <summary>#673：番号の確かめの部品が、GUID の中の偶然の一致では通り、GUID の外の番号では落ちること（両方向）。</summary>
public sealed class IdentifierNoiseTests
{
    private const string Guid7421 = "5889d448-7421-4a17-8b00-123456781234";

    [Fact]
    public void Issue673_a_number_inside_a_guid_is_not_found()
    {
        var line = $"ログインしました（医療機関 {Guid7421}）";
        Assert.False(IdentifierNoise.ContainsWordOutsideIds(line, "7421"));
        Assert.False(IdentifierNoise.ContainsWordOutsideIds(line, "1234"));
        Assert.False(IdentifierNoise.ContainsOutsideIds($"{{\"id\":\"{Guid7421}\"}}", "1234"));
        Assert.False(IdentifierNoise.ContainsOutsideIds($"{{\"id\":\"{Guid7421}\"}}", "5678"));
    }

    [Fact]
    public void Issue673_a_number_outside_ids_is_still_found()
    {
        Assert.True(IdentifierNoise.ContainsWordOutsideIds($"医療機関 {Guid7421} 番号 7421 を受け付けた", "7421"));
        Assert.True(IdentifierNoise.ContainsWordOutsideIds("combination=7421", "7421"));
        Assert.True(IdentifierNoise.ContainsOutsideIds($"{{\"id\":\"{Guid7421}\",\"number\":\"1234\"}}", "1234"));
        Assert.True(IdentifierNoise.ContainsOutsideIds("{\"number\":\"12345\"}", "1234")); // 部分一致は今までどおり
        Assert.Throws<Xunit.Sdk.XunitException>(() => IdentifierNoise.AssertDoesNotContainOutsideIds("1234", $"{Guid7421} 1234"));
    }

    [Fact]
    public void Issue673_a_guid_itself_is_still_searched_for()
    {
        Assert.True(IdentifierNoise.ContainsOutsideIds($"患者 {Guid7421}", Guid7421));
        Assert.True(IdentifierNoise.ContainsOutsideIds($"患者 {Guid7421.ToUpperInvariant()}", Guid7421));
        Assert.True(IdentifierNoise.ContainsWordOutsideIds($"レセコンの識別子 {Guid7421} を受け取った", Guid7421));
        Assert.True(IdentifierNoise.ContainsWordOutsideIds($"dataRef={Guid7421.ToUpperInvariant()}", Guid7421));
        Assert.Throws<Xunit.Sdk.XunitException>(() => IdentifierNoise.AssertDoesNotContainOutsideIds(Guid7421, $"dataRef {Guid7421}"));
    }

    [Fact]
    public void Issue673_removing_a_guid_does_not_join_the_text_around_it()
    {
        Assert.False(IdentifierNoise.ContainsOutsideIds($"74{Guid7421}21", "7421"));
    }
}
