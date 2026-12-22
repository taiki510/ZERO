using Zero.Modules.Orders;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方箋の写しを作る関数（docs/specs/prescription-slips.md 6節・17.7・18節）の、API からは作りにくい境目（元号・年齢・ページの上限・刷れない文字）の単体の試験。
/// 紙に出る中身と止める理由の主な受入条件は、API を通す Issue541SlipContentTests が確かめる。
/// </summary>
[Trait("Req", "REQ-511-2")]
public sealed class Issue541SlipComposerUnitTests
{
    private static DateOnly D(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static SlipLineInput Line(int no, string note = "", string drug = "架空錠")
    {
        Assert.True(DoseUnitCode.TryParse("tablet", out var unit));
        var amount = DoseAmount.Parse("1", 0).Amount ?? throw new InvalidOperationException("量を読めない");
        return new SlipLineInput(no, drug, "oral", new UniformDose(new DoseQuantity(amount, unit, DosePer.Once, DoseSubstance.Product)), 0, "錠", null, "", "1日3回 毎食後", 3, "days", 28, note);
    }

    private static SlipInput Input(IReadOnlyList<SlipLineInput> lines, string name = "架空　太郎", string birthDate = "1958-04-05", string address = "架空県架空市1-1") => new(
        1, D("2026-12-17"), null, new SlipPatientInput("13", name, D(birthDate), "male", null), null,
        new SlipFacilityText("架空内科", address, "000-000-0000", "99", "1", "0000000"), new SlipPrescriberText("架空 一郎", "seal"), lines, []);

    private static string[] Codes(SlipDraft draft) => [.. draft.Blockers.Select(b => $"{b.Code}:{b.LineNo}")];

    [Theory]
    [InlineData("2019-05-01", "令和元年5月1日")]
    [InlineData("2019-04-30", "平成31年4月30日")]
    [InlineData("1989-01-08", "平成元年1月8日")]
    [InlineData("1989-01-07", "昭和64年1月7日")]
    [InlineData("1926-12-25", "昭和元年12月25日")]
    [InlineData("1926-12-24", "大正15年12月24日")]
    [InlineData("1912-07-30", "大正元年7月30日")]
    [InlineData("1912-07-29", "明治45年7月29日")]
    [InlineData("1873-01-01", "明治6年1月1日")]
    [InlineData("1872-12-31", "1872年12月31日")] // 太陽暦になる前の日は、元号の日付を作らない
    public void The_era_changes_on_its_first_day_and_the_first_year_is_written_gannen(string date, string expected) =>
        Assert.Equal(expected, PrescriptionSlipComposer.JapaneseDate(D(date)));

    [Theory]
    [InlineData("1958-04-05", "2026-04-04", 67)]
    [InlineData("1958-04-05", "2026-04-05", 68)]
    [InlineData("2004-02-29", "2026-02-28", 21)]
    [InlineData("2004-02-29", "2026-03-01", 22)]
    [InlineData("2004-02-29", "2028-02-29", 24)]
    [InlineData("2026-12-17", "2026-12-17", 0)]
    public void The_age_increases_on_the_birthday(string birthDate, string slipDate, int expected) =>
        Assert.Equal(expected, PrescriptionSlipComposer.AgeOn(D(birthDate), D(slipDate)));

    [Fact]
    [Trait("Hazard", "HZ-563")]
    public void A_line_break_or_a_tab_in_a_note_becomes_one_wide_space_and_other_characters_stay()
    {
        var draft = PrescriptionSlipComposer.Compose(Input([Line(1, "朝は食後\r\n昼は\t食前  に")]));
        Assert.Empty(draft.Blockers);
        Assert.Equal("朝は食後　昼は　食前  に", Assert.Single(Assert.Single(draft.Pages).Lines).NoteText);
    }

    [Theory]
    [Trait("Hazard", "HZ-563")]
    [InlineData("架空\u202e")] // 文字の向きを変える書式の文字
    [InlineData("架空\u200b")]
    [InlineData("架空\u0007")]
    public void A_text_that_cannot_be_printed_stops_the_line_or_the_whole_slip(string text)
    {
        Assert.Equal([$"{SlipBlockers.TextNotPrintable}:2"], Codes(PrescriptionSlipComposer.Compose(Input([Line(1), Line(2, text)]))));
        Assert.Equal([$"{SlipBlockers.TextNotPrintable}:"], Codes(PrescriptionSlipComposer.Compose(Input([Line(1)], name: text))));
    }

    [Fact]
    [Trait("Hazard", "HZ-563")]
    public void Twenty_pages_print_and_the_twenty_first_page_stops_the_slip()
    {
        // 補足の全角347字：（694 + 10）÷ 64 で11段。薬名と用法の2段を足して13段（どのページにも入る行の上限）なので、1ページに1行ずつになる
        var note = new string('補', 347);
        SlipDraft Of(int count) => PrescriptionSlipComposer.Compose(Input([.. Enumerable.Range(1, count).Select(n => Line(n, note))]));
        var twenty = Of(PrescriptionSlipComposer.MaxPages);
        Assert.Equal((PrescriptionSlipComposer.MaxPages, 0), (twenty.Pages.Count, twenty.Blockers.Count));
        Assert.Equal([$"{SlipBlockers.TooManyPages}:"], Codes(Of(PrescriptionSlipComposer.MaxPages + 1)));
    }

    [Fact]
    [Trait("Hazard", "HZ-565")]
    public void A_document_is_never_made_while_a_reason_to_stop_remains()
    {
        var stopped = PrescriptionSlipComposer.Compose(Input([Line(1, "架空\u202e")]));
        Assert.Throws<InvalidOperationException>(() => stopped.ToDocument(Guid.NewGuid(), 1));
    }

    [Fact]
    [Trait("Hazard", "HZ-565")]
    public void The_stored_text_is_read_back_to_the_same_document_and_the_import_rules_accept_what_is_printed()
    {
        var document = PrescriptionSlipComposer.Compose(Input([Line(1, "朝は食後"), Line(2)])).ToDocument(Guid.NewGuid(), 1);
        var text = SlipDocumentJson.Serialize(document);
        Assert.Equal(text, SlipDocumentJson.Serialize(SlipDocumentJson.Deserialize(text)));
        Assert.NotNull(SlipDocumentRules.TryRead(text)); // 発行した写しは、書き出しの取り込みでも受ける（取り込みだけが厳しいと復元が止まる）
    }
}
