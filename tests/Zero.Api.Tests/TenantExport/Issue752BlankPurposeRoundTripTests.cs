using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// NR-12 の取り込みの側（#752。docs/specs/lab-orders-and-nutrition-requests.md 6.7 の「空」の判定・11.1）。実装より先に qa が書いた。
/// 入口（確定・取消）の判定を厳しくしても、取り込みと DB の CHECK は今のままにする。前から DB にある、ノーブレークスペースだけの目的・取消の理由を含む医療機関の書き出しが、
/// 拒まれずに元のまま戻ることを見る（厳しい判定を取り込みにも当てる誤りで落ちる）。今の main でも通るので Status=Pending を付けない。
/// </summary>
[Trait("Issue", "752")]
public sealed class Issue752BlankPurposeRoundTripTests : TenantExportTestBase
{
    private const string Invisible = "\u00A0\u200B";

    private static async Task<JsonNode> OkAsync(HttpResponseMessage response)
    {
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
            return JsonNode.Parse(text)!;
        }
    }

    [Fact]
    [Trait("Req", "REQ-412-1")]
    [Trait("Hazard", "HZ-302")]
    public async Task NR12_a_purpose_and_a_cancel_reason_finalized_before_the_stricter_check_survive_export_and_import_unchanged()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var doctor = s.Setup.Physician;
        var patient = s.PatientIds[0];
        var encounter = await CreateOkAsync(s.Setup.Clerk, CreateBody(patient, s.Setup, department: s.Setup.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）"));
        JsonObject Own(params (string Key, JsonNode Value)[] more)
        {
            var body = new JsonObject { ["patientId"] = patient, ["encounterId"] = encounter };
            foreach (var (key, value) in more) body[key] = value;
            return body;
        }

        var created = await OkAsync(await doctor.PostAsync($"{Enc}/{encounter}/nutrition-requests", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = patient }));
        var id = (string)created["nutritionRequestId"]!;
        var saved = await OkAsync(await doctor.SendAsync(HttpMethod.Put, $"/api/nutrition-requests/{id}/draft",
            Own(("expectedRevision", (int)created["revision"]!), ("purpose", "架空の目的"), ("requestedGuidance", ""), ("cautions", ""))));
        var version = (string)(await OkAsync(await doctor.PostAsync($"/api/nutrition-requests/{id}/finalize",
            Own(("requestId", Guid.NewGuid().ToString()), ("expectedRevision", (int)saved["revision"]!)))))["versionId"]!;
        await OkAsync(await doctor.PostAsync($"/api/nutrition-requests/{id}/cancel",
            Own(("requestId", Guid.NewGuid().ToString()), ("expectedVersionId", version), ("cause", "other"), ("reason", "架空の理由"))));

        // 厳しい判定の前に確定できていた値を、この試験だけの使い捨ての DB に直に入れる（入口はもう通さない。確定した行の書き換えを拒むトリガーは、この接続だけで外す）
        foreach (var (table, column) in new[] { ("nutrition_request_draft", "purpose"), ("nutrition_request_version", "purpose"), ("nutrition_request_cancellation", "reason") })
            Assert.Equal(1, await ExecAsync(Root.Database, $"SET session_replication_role = replica; UPDATE orders.{table} SET {column} = @x WHERE nutrition_request_id = @n", ("x", Invisible), ("n", Guid.Parse(id))));

        var (target, _) = await RoundTripAsync(s.Tenant); // 取り込みが拒めばここで落ちる
        Assert.Equal(Invisible, Assert.Single(await TextsAsync(target.Database, "SELECT purpose FROM orders.nutrition_request_version WHERE nutrition_request_id = @n", ("n", Guid.Parse(id)))));
        Assert.Equal(Invisible, Assert.Single(await TextsAsync(target.Database, "SELECT reason FROM orders.nutrition_request_cancellation WHERE nutrition_request_id = @n", ("n", Guid.Parse(id)))));
    }
}
