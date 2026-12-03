using System.Net;
using System.Net.Http.Headers;

namespace Zero.Api.Tests.Patients;

/// <summary>
/// #221（#219 のレビューの推奨）：UTF-8 でない本文を患者の書き込み・検索の口に送ったとき、500 でなく 400 にそろえる。
/// 何も登録せず、応答に入力の値を返さない（docs/specs/patients.md 5.2節）。
/// </summary>
public sealed class Issue221PatientsBodyTests : PatientsTestBase
{
    // {"name":"<Shift_JIS の「架空」>"} のように、UTF-8 として読めない並びを含む本文。
    private static ByteArrayContent NotUtf8()
    {
        var content = new ByteArrayContent([0x7B, 0x22, 0x6E, 0x61, 0x6D, 0x65, 0x22, 0x3A, 0x22, 0x89, 0xCB, 0x8B, 0xF3, 0xFF, 0x22, 0x7D]);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return content;
    }

    [Theory]
    [InlineData(Api)]
    [InlineData(Api + "/search")]
    public async Task Issue221_a_body_that_is_not_utf8_gets_400_and_registers_nothing(string path)
    {
        var (tenant, clerk) = await SetUpAsync();

        var response = await clerk.SendAsync(HttpMethod.Post, path, NotUtf8());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await CountRowsAsync("patients.patient", tenant));
    }
}
