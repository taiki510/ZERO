using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 受付一覧の、中途データを削除した後に送り直すものがあるか（<c>billing.medicalData.resendRequired</c>。billing-link-m3-ui.md 14.7。実装者が書いた。PR #1067 の画面の確認 M2）。
/// 一覧にないと「削除したまま送り直していない」受付が「受理」と同じに見え、処方・検査が会計から漏れる（HZ-171・HZ-168）。画面B の台帳と同じ値であることも見る。
/// </summary>
public sealed class Issue543ListResendTests : Issue543Base
{
    [Theory]
    [Trait("Issue", "543")]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-171")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_reception_list_tells_whether_deleted_medical_data_still_has_to_be_resent(bool somethingLeft)
    {
        // 検査2件だけを送り、1件か全部を取消す。残りがあれば送り直しが要り、なければ送り直すものがない（12.8）
        var r = await Ready543Async(prescriptions: _ => [], labs: [Lab(SameDay, Hba1c), Lab(SameDay, Fpg)]);
        var md = await SendMdIdAsync(r.X);
        await CancelLabOkAsync(r, r.LabOf(Fpg));
        if (!somethingLeft) await CancelLabOkAsync(r, r.LabOf(Hba1c));
        Assert.Null(await ResendRequiredAsync(r)); // 削除の前は値を持たない

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.X, md)).StatusCode);

        Assert.Equal(somethingLeft, await ResendRequiredAsync(r));
        if (!somethingLeft) return;
        await StateAsync(await ReplaceMdAsync(r.X, md), HttpStatusCode.OK);
        Assert.Null(await ResendRequiredAsync(r)); // 新しい世代を送れば、送り直しの示しは消える
    }

    /// <summary>受付一覧の行の値。画面B の台帳と同じ値であることも確かめる。</summary>
    private static async Task<bool?> ResendRequiredAsync(Ready543 r)
    {
        var row = RowOf(await ListAsync(r.S.Clerk), r.EncounterId) ?? throw new Xunit.Sdk.XunitException("受付一覧に受付がない");
        var listed = MedicalDataOf(row)!.AsObject();
        Assert.True(listed.ContainsKey("resendRequired"), "受付一覧の中途データの状態に resendRequired がない");
        var value = (bool?)listed["resendRequired"];
        JsonNode screen = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal((bool?)screen["resendRequired"], value);
        return value;
    }
}
