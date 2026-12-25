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

    // ---------- #1225：小数の値は、時刻と経過時間の小数部には当たらず、値として出れば当たる ----------

    [Theory]
    [InlineData("8.31", "{\"createdAt\":\"2026-12-25T12:00:28.3141+09:00\"}")]
    [InlineData("8.31", "(\"2026-12-25 12:00:08.312345+00\")")]
    [InlineData("8.3777", "Request finished - 200 - application/json 8.3777ms")]
    public void Issue1225_a_decimal_inside_a_time_or_an_elapsed_time_is_not_found(string value, string text)
    {
        Assert.Contains(value, text, StringComparison.Ordinal); // 対照：そのままの部分一致では当たる
        Assert.DoesNotContain(value, IdentifierNoise.StripTimingFractions(text), StringComparison.Ordinal);
        Assert.False(IdentifierNoise.ContainsOutsideIds(text, value));
    }

    [Theory]
    [InlineData("8.31", "{\"at\":\"2026-12-25T12:00:28.3141+09:00\",\"valueText\":\"8.31\"}")]
    [InlineData("8.31", "HbA1c 8.31%（12:00:00）")]
    [InlineData("8.31", "{\"value\":8.3100}")]
    [InlineData("8.31", "12:00:28 8.31")]
    public void Issue1225_a_decimal_shown_as_a_value_is_still_found(string value, string text)
    {
        Assert.Contains(value, IdentifierNoise.StripTimingFractions(text), StringComparison.Ordinal);
        Assert.True(IdentifierNoise.ContainsOutsideIds(text, value));
    }

    // ---------- #705：数字だけの番号・金額は、日付・時刻・ハッシュ・GUID の数字の並びと重なっても落ちず、値として出れば落ちる ----------

    /// <summary>2026-12-17 の main の CI（実行 50003583595）で AC1 を落とした監査の行のハッシュの一部（試験の架空の値）。</summary>
    private const string CiHash = "9a21207eb94c5d74910da3b12482176e0b0bcc2";

    [Theory]
    [InlineData("48217", "(1,\"" + CiHash + "\",\"2026-12-17 08:23:52.123456+00\")")] // 監査の行のハッシュの16進
    [InlineData("13", "{\"meta\":{\"lastUpdated\":\"2026-12-13T09:13:05.13+09:00\"}}")] // FHIR の日付・時刻（記号で区切られる）
    [InlineData("13", "{\"date\":\"2026-12-13\",\"time\":\"13:05\"}")]
    [InlineData("13", "(\"2026-11-13 13:13:13.13+00\")")] // PostgreSQL の timestamptz の文字の形
    [InlineData("13", "{\"traceId\":\"00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01\"}")] // traceId の16進
    [InlineData("13", "{\"id\":\"20261213-00013\"}")] // 日付から作る識別子（#703）
    [InlineData("7421", "{\"tenant\":\"" + Guid7421 + "\"}")] // GUID の1区切りと同じ値
    [InlineData("48217", "{\"name\":\"\\u4821\\u7e48217\"}")] // 逃がし書き（ToJsonString）の中
    public void Issue705_a_number_inside_dates_hashes_or_ids_is_not_shown(string value, string text)
    {
        Assert.False(IdentifierNoise.ContainsNumber(text, value));
        IdentifierNoise.AssertNumberNotShown(value, text);
    }

    [Theory]
    [InlineData("48217", "(1,\"" + CiHash + "\",48217,\"2026-12-17 08:23:52.123456+00\")")] // 監査の行の列として出た
    [InlineData("48217", "{\"billed\":{\"yen\":48217}}")]
    [InlineData("48217", "billed=48217")] // Plain の形
    [InlineData("13", "{\"date\":\"2026-12-13\",\"number\":\"13\"}")] // 日付の隣に値として出た
    [InlineData("13", "患者番号13を照会した")] // 日本語に挟まれていても出たと数える（\b では見落とす）
    [InlineData("13", "番号 13")]
    [InlineData("13", "{\"id\":\"" + Guid7421 + "\",\"n\":\"13\"}")]
    [InlineData("13", "_13_")]
    [InlineData("13", "(13)")]
    public void Issue705_a_number_shown_as_a_value_is_found(string value, string text)
    {
        Assert.True(IdentifierNoise.ContainsNumber(text, value));
        var thrown = Assert.Throws<Xunit.Sdk.XunitException>(() => IdentifierNoise.AssertNumberNotShown(value, text, "監査の行"));
        Assert.Equal($"監査の行に {value} が出ている", thrown.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12-13")]
    [InlineData("1.5")]
    [InlineData("１３")]
    public void Issue705_a_value_with_symbols_is_refused_so_that_stripping_cannot_hide_it(string value)
    {
        Assert.Throws<ArgumentException>(() => IdentifierNoise.ContainsNumber("2026-12-13 12-13 1.5", value));
    }
}
