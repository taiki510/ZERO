using Zero.Modules.Orders;
using N = Zero.Api.Tests.Orders.Issue1629OrderNumbers;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 依頼番号の型（#1629、docs/specs/specimen-collection.md 3.1）と、ファイルの指示の識別子の読み方（4.4.1 の表）の単体試験。実装者が書いた。
/// 人の入力を読む口（<see cref="LabOrderNumber.TryParse"/>）は、番号で探す口（分け方の2つ目）が使う。口の 400 はその PR の試験で見る。
/// </summary>
[Trait("Issue", "1629")]
[Trait("Req", "REQ-411-2")]
public sealed class Issue1629LabOrderNumberUnitTests
{
    /// <summary>対でないサロゲートは属性の文字に書けないので、ここに置く（(char) で作る）。</summary>
    private static readonly string LoneHigh = ((char)0xD842).ToString();
    private static readonly string LoneLow = ((char)0xDFB7).ToString();
    private static readonly string NonCharacter = ((char)0xFFFE).ToString();

    private static LabOrderNumber Of(long body) => LabOrderNumber.FromBody(body);

    [Theory]
    [InlineData(1, "K0000013")]
    [InlineData(2, "K0000021")]
    [InlineData(3, "K0000037")]
    public void The_text_is_K_and_the_body_with_its_check_digit_in_at_least_seven_digits(long body, string text) => Assert.Equal(text, Of(body).ToString());

    [Fact]
    public void The_text_and_both_readings_agree_on_both_sides_of_seven_digits_and_at_the_ten_digit_limit_and_the_body_has_a_range()
    {
        foreach (var body in new[] { 1, N.LastSevenDigitBody, N.LastSevenDigitBody + 1, 99_999_999, 100_000_000, N.LastBody })
        {
            var number = Of(body);
            Assert.Equal((N.OfBody(body), N.TextOfBody(body), body), (number.Value, number.ToString(), number.Body));
            Assert.True(LabOrderNumber.TryParseExact(number.ToString(), out var exact) && exact == number);
            Assert.True(LabOrderNumber.TryParse(number.ToString(), out var typed) && typed == number);
            Assert.True(LabOrderNumber.TryFromValue(number.Value, out var value) && value == number);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => Of(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Of(N.LastBody + 1));
        foreach (var value in new[] { 0, -13, 12, N.OfBody(N.LastBody + 1), long.MaxValue, long.MinValue }) Assert.False(LabOrderNumber.TryFromValue(value, out _));
    }

    [Theory]
    [InlineData("K0000013")]
    [InlineData("k0000013")]
    [InlineData("Ｋ００００００１３")]
    [InlineData("ｋ0000013")]
    [InlineData(" K 000-0013 ")]
    [InlineData("K　0000013")]
    public void A_typed_number_is_read_through_width_case_spaces_and_hyphens(string text)
    {
        Assert.True(LabOrderNumber.TryParse(text, out var number));
        Assert.Equal(Of(1), number);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("K")]
    [InlineData("0000013")] // K がない（患者番号との打ち違い）
    [InlineData("K13")] // 桁が足りない
    [InlineData("K000013")]
    [InlineData("K00000013")] // 8桁で先頭が 0
    [InlineData("K0000014")] // 検査用の数字の誤り
    [InlineData("K0000000")]
    [InlineData("KK0000013")]
    [InlineData("K0000013A")]
    [InlineData("K0000013\n")]
    [InlineData("K٠٠٠٠٠١٣")] // ほかの文字の数字
    [InlineData("K99999999999")] // 11桁
    public void Anything_else_is_not_a_number(string? text)
    {
        Assert.False(LabOrderNumber.TryParse(text, out _));
        Assert.False(LabOrderNumber.TryParseExact(text, out _));
    }

    [Fact]
    public void Text_that_cannot_be_normalized_is_refused_without_an_exception()
    {
        foreach (var bad in new[] { LoneHigh, LoneLow, NonCharacter, LoneLow + LoneHigh })
            foreach (var text in new[] { bad, bad + "K0000013", "K00000" + bad + "13", "K0000013" + bad }) Assert.False(LabOrderNumber.TryParse(text, out _));
        Assert.False(LabOrderNumber.TryParse("K0000013\U00020BB7", out _)); // 対になったサロゲートは正規化できるが、番号ではない
    }

    /// <summary>職員の打ち違いで多い、1桁の誤りと隣り合う2桁の入れ替えは、すべて拒まれる（SC-3 のうち番号の読み方の部分）。</summary>
    [Fact]
    public void Every_single_digit_error_and_every_swap_of_neighbouring_digits_is_refused()
    {
        foreach (var body in new long[] { 1, 42, 1_234, 98_765, 104_729, N.LastSevenDigitBody, 1_000_003, 123_456_789 })
        {
            var text = Of(body).ToString();
            for (var i = 1; i < text.Length; i++)
            {
                for (var d = '0'; d <= '9'; d++)
                {
                    if (d != text[i]) Assert.False(LabOrderNumber.TryParse(text[..i] + d + text[(i + 1)..], out _), $"{text} の {i} 桁目を {d} に変えた番号が通った");
                }

                if (i + 1 < text.Length && text[i] != text[i + 1])
                    Assert.False(LabOrderNumber.TryParse(text[..i] + text[i + 1] + text[i] + text[(i + 2)..], out _), $"{text} の {i} 桁目と次を入れ替えた番号が通った");
            }
        }
    }

    // ---- ファイルの指示の識別子（4.4.1 の表） ----

    private static readonly LabOrderId Order = LabOrderId.From(Guid.Parse("10000000-0000-4000-8000-00000000000a"));

    private static LabFileOrderRef Read(string? text) => LabFileOrderRef.Read(text, n => n == Of(1) ? Order : null);

    [Fact]
    public void The_order_reference_of_a_file_is_read_as_an_id_or_an_issued_number_and_everything_else_is_invalid()
    {
        Assert.Equal(new LabFileOrderRef(LabFileOrderRefForm.None, null), Read(null));
        Assert.Equal(new LabFileOrderRef(LabFileOrderRefForm.None, null), Read(""));
        Assert.Equal(new LabFileOrderRef(LabFileOrderRefForm.OrderId, Order), Read(Order.ToString()));
        Assert.Equal(new LabFileOrderRef(LabFileOrderRefForm.OrderId, Order), Read(Order.ToString().ToUpperInvariant()));
        Assert.Equal(new LabFileOrderRef(LabFileOrderRefForm.Number, Order), Read("K0000013"));
        Assert.Equal(new LabFileOrderRef(LabFileOrderRefForm.Number, null), Read("K0000021")); // 付けていない番号
        foreach (var text in new[] { "0000013", "k0000013", " K0000013", "K0000013 ", "Ｋ0000013", "K0000014", "K13", "K00000013", Guid.Empty.ToString(), NonCharacter })
            Assert.Equal(new LabFileOrderRef(LabFileOrderRefForm.Invalid, null), Read(text));
    }
}
