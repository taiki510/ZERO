using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #543（M3-14、リスクA）の受入試験 LN-16：二重送信と途中で止まる（billing-medical-data.md 12.6・12.13）。
/// 同じ鍵の送り直しと違う鍵の同時の送信の守りは既存の MD-12 の試験が確かめているので、ここでは検査・栄養指導の明細が二重にならないことを足す。
/// 明細の書き込みの失敗は、所有者（管理用）の接続で表に INSERT を断るトリガーを置いて起こす（Issue434AutoSendOnFinalizeTests と同じ形）。
/// 実装より先に qa が書いた。
/// </summary>
public sealed class Issue543DuplicateAndFailureTests : Issue543Base
{
    private async Task<long> ItemRowsAsync(Guid tenant, string table) =>
        Convert.ToInt64(await ScalarAdminAsync($"SELECT count(*) FROM billing_link.{table} WHERE tenant_id = @t", ("t", tenant)), System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN16_a_resend_with_the_same_key_returns_the_current_state_and_adds_no_lab_or_nutrition_item_rows()
    {
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c, Fpg)]);
        await FinalizedNgAsync(r);
        var key = Guid.NewGuid();
        var first = await SendMdOkAsync(r.R, key);
        var md = SubmissionIdOf(first);
        var labs = await ItemRowsAsync(r.S.Tenant.Id, "submission_lab_item");
        var nutrition = await ItemRowsAsync(r.S.Tenant.Id, "submission_nutrition_item");
        Assert.Equal((2L, 1L), (labs, nutrition));

        var again = await SendMdOkAsync(r.R, key);

        Assert.Equal(md, SubmissionIdOf(again));
        Assert.Equal((labs, nutrition), (await ItemRowsAsync(r.S.Tenant.Id, "submission_lab_item"), await ItemRowsAsync(r.S.Tenant.Id, "submission_nutrition_item")));
        Assert.Single(ReceivedRaw(r.S.Tenant.Id));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task LN16_four_sends_at_the_same_time_with_different_keys_make_one_submission_with_one_set_of_lab_and_nutrition_items()
    {
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c, Fpg)]);
        await FinalizedNgAsync(r);

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SendMdAsync(r.R, Guid.NewGuid())));

        Assert.Equal(1, responses.Count(x => x.StatusCode == HttpStatusCode.OK));
        Assert.All(responses.Where(x => x.StatusCode != HttpStatusCode.OK), x => Assert.Equal(HttpStatusCode.Conflict, x.StatusCode));
        var md = Assert.Single(await MdGenerationsAsync(r.EncounterId));
        Assert.Equal(2, (await LabItemsAsync(md)).Count);
        Assert.Single(await NutritionItemsAsync(md));
        Assert.Equal((2L, 1L), (await ItemRowsAsync(r.S.Tenant.Id, "submission_lab_item"), await ItemRowsAsync(r.S.Tenant.Id, "submission_nutrition_item")));
        Assert.Single(ReceivedRaw(r.S.Tenant.Id));
    }

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-106")]
    [InlineData("submission_lab_item")]
    [InlineData("submission_nutrition_item")]
    public async Task LN16_when_writing_the_lab_or_nutrition_items_fails_nothing_is_left_and_nothing_reaches_the_mock(string table)
    {
        var r = await Ready543Async(labs: [Lab(SameDay, Hba1c)]);
        await FinalizedNgAsync(r);
        var before = await Written543Async(r.S.Tenant);
        var status = await EncounterStatusAsync(r.EncounterId);
        var calls = CallsOf("SubmitMedicalDataAsync");
        await ExecAdminAsync($"""
            CREATE OR REPLACE FUNCTION public.qa543_block() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'qa543: insert blocked'; END $$;
            CREATE TRIGGER qa543_block BEFORE INSERT ON billing_link.{table} FOR EACH ROW EXECUTE FUNCTION public.qa543_block();
            """);
        try
        {
            var response = await SendMdAsync(r.R);
            Assert.True(response.StatusCode is HttpStatusCode.InternalServerError or HttpStatusCode.ServiceUnavailable,
                $"明細の書き込みの失敗が {(int)response.StatusCode} で返った：{await response.Content.ReadAsStringAsync(Ct)}");
        }
        finally
        {
            await ExecAdminAsync($"DROP TRIGGER IF EXISTS qa543_block ON billing_link.{table}");
        }

        Assert.Equal(before, await Written543Async(r.S.Tenant)); // 送信の行・処方・病名・検査・栄養指導の明細・監査のどれも残らない
        Assert.Equal(status, await EncounterStatusAsync(r.EncounterId)); // 受付の遷移も残らない
        Assert.Equal(calls, CallsOf("SubmitMedicalDataAsync"));
        Assert.Empty(ReceivedRaw(r.S.Tenant.Id));

        // 失敗の後は、同じ受付をそのまま送れる（何も残っていないので止まらない）
        var md = await SendMdIdAsync(r.X);
        Assert.Single(await LabItemsAsync(md));
        Assert.Single(await NutritionItemsAsync(md));
    }
}
