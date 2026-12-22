namespace Zero.Api.Tests.Kernel;

/// <summary>#947 の確かめ（設計メモの8節の4）のために、組2をわざと落とす。取り込む前に消す。</summary>
public sealed class DeliberateFailure947Tests
{
    [Fact]
    public void Issue947_part2_fails_on_purpose() => Assert.Fail("#947 の確かめのため、わざと落としている");
}
