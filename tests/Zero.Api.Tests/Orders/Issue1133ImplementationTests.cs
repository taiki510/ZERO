using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>#1133 の実装のPRで足した試験（開発担当）。受入試験（Issue1133*AcceptanceTests ほか）が照らしていない、入力の境界と DB の制約。</summary>
[Trait("Issue", "1133")]
public sealed class Issue1133ImplementationTests : Issue1133SpecimenResendTestBase
{
    [Fact]
    [Trait("Req", "REQ-602-2")]
    public async Task An_id_that_is_not_utf8_or_is_the_empty_guid_is_400_not_500_and_nothing_is_written()
    {
        var x = await SrSetupAsync();
        var report = await ImportOneAsync(x, "SP-X", P1Row(x, "SP-X", orderRef: ""), linked: false);
        var before = await WrittenAsync(x);

        Assert.Equal(HttpStatusCode.BadRequest, (await LinkSentAsync(x, report, x.P1, "試験", [Guid.Empty.ToString()])).StatusCode);

        // 識別子の文字を、UTF-8 として読めない並び（1バイト）に置き換える
        var bytes = Encoding.UTF8.GetBytes((await LinkBodyAsync(x, x.P1, "reason", ["~"])).ToJsonString());
        bytes[Array.IndexOf(bytes, (byte)'~')] = 0x89;
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await x.S.Clerk.SendAsync(HttpMethod.Post, $"{Reports}/{report}/links", content)).StatusCode);
        Assert.Equal(before, await WrittenAsync(x));
    }

    /// <summary>移行で制約を置き換えた後も、知らない理由は DB が拒む（置き換えで緩んでいない）。同じ形で previously-unlinked は入る。</summary>
    [Fact]
    [Trait("Req", "REQ-601-3")]
    public async Task The_replaced_check_accepts_previously_unlinked_and_still_refuses_an_unknown_reason()
    {
        var x = await SrSetupAsync();
        var report = await ImportOneAsync(x, "SP-X", P1Row(x, "SP-X", orderRef: ""), linked: false);
        Task<object?> CopyAsync(string accession, string reason) => ScalarAdminAsync("""
            INSERT INTO orders.lab_report (tenant_id, id, source_id, accession_no, import_id, order_ref_text, patient_number_text, subject_name, subject_name_kana,
                subject_birth_date, subject_sex, collected_on, reported_on, content_sha256, initial_outcome, unmatched_reason)
            SELECT tenant_id, gen_random_uuid(), source_id, @a, import_id, order_ref_text, patient_number_text, subject_name, subject_name_kana,
                subject_birth_date, subject_sex, collected_on, reported_on, content_sha256, 'unmatched', @reason
            FROM orders.lab_report WHERE id = @r RETURNING unmatched_reason
            """, ("a", accession), ("reason", reason), ("r", Guid.Parse(report)));

        Assert.Equal(PreviouslyUnlinked, await CopyAsync("SP-C1", PreviouslyUnlinked));
        var refused = await Assert.ThrowsAsync<PostgresException>(() => CopyAsync("SP-C2", "previously-unlinked-x"));
        Assert.Equal((PostgresErrorCodes.CheckViolation, "ck_lab_report_unmatched_reason"), (refused.SqlState, refused.ConstraintName));
    }
}
