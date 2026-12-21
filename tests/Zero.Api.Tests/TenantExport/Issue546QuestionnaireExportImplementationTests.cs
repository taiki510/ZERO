using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Reception;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 問診の書き出し・取り込みの往復（#546、questionnaire-intake.md 11節）の実装者の確かめ。受入テスト（QI-19）はテスト担当が別に書く。
/// 画像の添付・確かめ・直した理由つきの入力・「別の患者のもの」の取り除きと移し・結び付けの取消を作り、書き出して別の DB に取り込み、
/// 11の表の行（医療機関の列を除く）と画像のバイト列が同じであること、画像のバイト列のファイルを1バイト変えると取り込みを丸ごと拒むことを確かめる。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "546")]
public sealed class Issue546QuestionnaireExportImplementationTests : TenantExportTestBase
{
    private static readonly string[] Tables =
    [
        "questionnaire_item", "questionnaire_item_change", "questionnaire", "questionnaire_change", "questionnaire_state", "questionnaire_link", "questionnaire_unlink",
        "questionnaire_entry_version", "questionnaire_answer", "questionnaire_image", "questionnaire_image_removal", "questionnaire_confirmation",
    ];

    private static async Task<JsonNode> OkJsonAsync(HttpResponseMessage r)
    {
        var raw = await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {raw}");
        return JsonNode.Parse(raw)!;
    }

    private static async Task<(string ImageId, int Change)> AttachAsync(Browser b, string q, string patient, string encounter, int expected, byte[] bytes, string mediaType)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        var json = await OkJsonAsync(await b.SendAsync(HttpMethod.Post,
            $"/api/questionnaires/{q}/images?patientId={patient}&encounterId={encounter}&expectedChangeNumber={expected}&kind=questionnaire&requestId={Guid.NewGuid()}", content));
        return ((string)json["imageId"]!, (int)json["changeNumber"]!);
    }

    private static Task<List<string>> RowsAsync(TestDatabase db, string table, Guid tenant) =>
        TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM reception.{table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenant));

    [Fact]
    [Trait("Req", "REQ-102")]
    public async Task Questionnaires_with_images_confirmations_transfers_and_unlinks_round_trip_and_a_changed_image_file_is_refused()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var b = s.Admin1; // 管理者と医師の職種を持つ（項目の管理と問診の操作の両方ができる）
        await OkJsonAsync(await b.PostAsync("/api/admin/questionnaire-items/standard", new JsonObject()));
        var items = (await OkJsonAsync(await b.GetAsync("/api/questionnaire-items")))["items"]!.AsArray();
        var allergies = (string)items.First(i => (string?)i!["standardKind"] == "allergies")!["itemId"]!;

        // 場面の受付：[0] 診察終了（p1）、[3] 受付済み（p2）、[5] 診察中（p4）。取消の受付（[4]）は使わない
        string e1 = s.EncounterIds[0], e2 = s.EncounterIds[3], e3 = s.EncounterIds[5];
        string p1 = s.PatientIds[0], p2 = s.PatientIds[1], p3 = s.PatientIds[3];

        // 問診1：画像2枚・入力・確かめ・直した理由つきの入力・1枚を「別の患者のもの」で取り除く
        var q1 = (string)(await OkJsonAsync(await b.PostAsync($"/api/encounters/{e1}/questionnaires", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p1 })))["questionnaireId"]!;
        var (_, n) = await AttachAsync(b, q1, p1, e1, 1, Issue546ImageSamples.Jpeg(), "image/jpeg");
        var (misfiled, n2) = await AttachAsync(b, q1, p1, e1, n, Issue546ImageSamples.Png(), "image/png");
        n = n2;
        JsonObject Entry(int expected, string? reason)
        {
            var body = new JsonObject
            {
                ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p1, ["encounterId"] = e1, ["expectedChangeNumber"] = expected, ["freeText"] = "架空の自由記述\n二行目",
                ["answers"] = new JsonArray(new JsonObject { ["itemId"] = allergies, ["presence"] = "yes", ["text"] = "架空の薬A" }),
            };
            if (reason is not null) body["correctionReason"] = reason;
            return body;
        }

        n = (int)(await OkJsonAsync(await b.PostAsync($"/api/questionnaires/{q1}/entries", Entry(n, null))))["changeNumber"]!;
        await OkJsonAsync(await b.PostAsync($"/api/questionnaires/{q1}/confirmations",
            new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p1, ["encounterId"] = e1, ["expectedChangeNumber"] = n }));
        n = (int)(await OkJsonAsync(await b.PostAsync($"/api/questionnaires/{q1}/entries", Entry(n, "架空の書き写しの誤り"))))["changeNumber"]!;
        await OkJsonAsync(await b.PostAsync($"/api/questionnaires/{q1}/images/{misfiled}/removal", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p1, ["encounterId"] = e1, ["expectedChangeNumber"] = n,
            ["reasonKind"] = "wrong_patient", ["disposition"] = "awaiting_transfer",
        }));

        // 問診2：取り除いた画像を移す
        var q2 = (string)(await OkJsonAsync(await b.PostAsync($"/api/encounters/{e2}/questionnaires", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p2 })))["questionnaireId"]!;
        await OkJsonAsync(await b.PostAsync($"/api/questionnaires/{q2}/image-transfers", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p2, ["encounterId"] = e2, ["expectedChangeNumber"] = 1, ["sourceImageId"] = misfiled,
        }));

        // 問診3：画像1枚を添付して、結び付けを取り消す（結び付け直しを待つ）
        var q3 = (string)(await OkJsonAsync(await b.PostAsync($"/api/encounters/{e3}/questionnaires", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p3 })))["questionnaireId"]!;
        var (_, n3) = await AttachAsync(b, q3, p3, e3, 1, Issue546ImageSamples.Jpeg(), "image/jpeg");
        await OkJsonAsync(await b.PostAsync($"/api/questionnaires/{q3}/unlink", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p3, ["encounterId"] = e3, ["expectedChangeNumber"] = n3, ["reason"] = "架空の取り違え", ["disposition"] = "awaiting_relink",
        }));

        var folder = await ExportOkAsync(s.Tenant);
        var imageFiles = Directory.GetFiles(Path.Combine(folder, "reception", "questionnaire_image_content"));
        Assert.Equal(4, imageFiles.Length); // 添付3枚と移した1枚（同じバイト列でも画像ごとに1ファイル）

        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        foreach (var table in Tables)
        {
            var before = await RowsAsync(Root.Database, table, s.Tenant.Id);
            Assert.NotEmpty(before);
            Assert.Equal(before, await RowsAsync(target.Database, table, s.Tenant.Id));
        }

        const string Content = "SELECT image_id::text || ':' || encode(sha256(content), 'hex') FROM reception.questionnaire_image_content WHERE tenant_id = @t ORDER BY 1";
        Assert.Equal(await TextsAsync(Root.Database, Content, ("t", s.Tenant.Id)), await TextsAsync(target.Database, Content, ("t", s.Tenant.Id)));

        // 画像のファイルを1バイト変えた書き出しは、丸ごと拒む（目録の SHA-256 と合わない）
        var tampered = Clone(folder);
        var file = Directory.GetFiles(Path.Combine(tampered, "reception", "questionnaire_image_content"))[0];
        var bytes = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);
        bytes[^3] ^= 0x01;
        await File.WriteAllBytesAsync(file, bytes, TestContext.Current.CancellationToken);
        var refused = await NewTargetAsync();
        var (exit, output) = await ImportAsync(refused, tampered);
        Assert.True(exit != 0, output);
        Assert.Contains("questionnaire_image_content", output, StringComparison.Ordinal);
        Assert.Equal(0, await CountAsync(refused.Database, "SELECT count(*) FROM reception.questionnaire WHERE tenant_id = @t", ("t", s.Tenant.Id)));
    }
}
