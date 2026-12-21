using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.Reception;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 問診の書き出し・取り込み（#546 の QI-19。設計メモ docs/specs/questionnaire-intake.md 11節・12.1 の QI-19、tenant-export.md 24節）の受入試験。
/// QI-19 は #902 の受入テストに入っていなかったので、実装の PR #933 の上でテスト担当が実装者とは独立に書いた
/// （実装者の往復の試験 Issue546QuestionnaireExportImplementationTests とは別。中身はそちらを写していない）。
///
/// 場面（1つの医療機関。架空のデータだけ）：
/// qA（P1 の受付 e1）：画像 img1（JPEG 8×8）・img2（JPEG 12×10）を添付、版1（アレルギー「あり」・服用中の薬「なし」）、看護師が確かめ（番号4）、
///   版2（アレルギー「なし」）で確かめた後に変わった、img2 を「別の患者のもの」で取り除き、img3（PNG）を添付して「読めない」で取り除いた（変更 1〜8）。
/// qB（P2 の受付 e2）：img2 を移し（変更2）、看護師が確かめた。
/// qC（P3 の受付 e3）：版1を保存して看護師が確かめ（取消の前の、取り消した結び付けへの正しい確かめ）、取消して P4 の受付 e4 へ結び付け直し、看護師が確かめた。
///
/// 細工（q-a〜q-i）は、件数とハッシュ値を書き直して目録の確かめを通した上で当て、取り込みが何も書かずに拒むことと、拒む理由の規則の符号
/// （tenant-export.md 24節の表）を見る。拒んだときの出力に規則の符号がそのまま出る形は、ほかの書き出しの受入テスト（Issue539 など）と同じと推測した。
/// </summary>
[Trait("Issue", "546")]
public sealed class Issue546QuestionnaireExportTests : TenantExportTestBase
{
    private const string ImageDir = "reception/questionnaire_image_content";
    private const string LinkFile = "reception/questionnaire_link.ndjson";
    private const string ChangeFile = "reception/questionnaire_change.ndjson";
    private const string ImageFile = "reception/questionnaire_image.ndjson";
    private const string RemovalFile = "reception/questionnaire_image_removal.ndjson";
    private const string ConfirmationFile = "reception/questionnaire_confirmation.ndjson";

    /// <summary>問診の表（questionnaire_state を含む13表。中身の表は別に照らす）。</summary>
    private static readonly string[] Tables =
    [
        "questionnaire_item", "questionnaire_item_change", "questionnaire", "questionnaire_change", "questionnaire_state", "questionnaire_link", "questionnaire_unlink",
        "questionnaire_entry_version", "questionnaire_answer", "questionnaire_image", "questionnaire_image_removal", "questionnaire_confirmation",
        "questionnaire_image_content",
    ];

    private sealed record QScenario(
        TestTenant Tenant, Guid DietitianId,
        string P1, string P2, string P3, string P4, string E1, string E2, string E3, string E4,
        string QA, string QB, string QC, string Img1, string Img2, string Img3, string Transferred);

    // ---- 問診の操作（HTTP。設計メモ 7.2 の形） ----

    private static async Task<JsonNode> CreatedAsync(HttpResponseMessage r, string what)
    {
        var raw = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == HttpStatusCode.Created, $"{what} が {(int)r.StatusCode}: {raw}");
        return JsonNode.Parse(raw)!;
    }

    private static async Task<string> CreateQAsync(Browser b, string e, string p) =>
        (string)(await CreatedAsync(await b.PostAsync($"{Enc}/{e}/questionnaires", new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p }), "問診の作成"))["questionnaireId"]!;

    private static async Task<(string ImageId, int N)> AttachAsync(Browser b, string q, string e, string p, int expected, byte[] bytes, string mediaType)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
        var json = await CreatedAsync(await b.SendAsync(HttpMethod.Post,
            $"/api/questionnaires/{q}/images?patientId={p}&encounterId={e}&expectedChangeNumber={expected}&kind=questionnaire&requestId={Guid.NewGuid()}", content), "画像の添付");
        return ((string)json["imageId"]!, (int)json["changeNumber"]!);
    }

    private static JsonObject Body(string e, string p, int expected) => new()
    {
        ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p, ["encounterId"] = e, ["expectedChangeNumber"] = expected,
    };

    private static async Task<int> PostOkAsync(Browser b, string path, JsonObject body, string what) =>
        (int)(await CreatedAsync(await b.PostAsync(path, body), what))["changeNumber"]!;

    private static Task<int> EntryAsync(Browser b, string q, string e, string p, int expected, params JsonObject[] answers)
    {
        var body = Body(e, p, expected);
        body["answers"] = new JsonArray([.. answers]);
        return PostOkAsync(b, $"/api/questionnaires/{q}/entries", body, "入力");
    }

    /// <summary>確かめた後の直し（理由が要る。questionnaire-intake.md 6.4 の5）。理由は書き出しの版の correctionReason として往復する。</summary>
    private static Task<int> CorrectAsync(Browser b, string q, string e, string p, int expected, params JsonObject[] answers)
    {
        var body = Body(e, p, expected);
        body["answers"] = new JsonArray([.. answers]);
        body["correctionReason"] = "架空の書き写しの誤りを直した";
        return PostOkAsync(b, $"/api/questionnaires/{q}/entries", body, "確かめた後の入力");
    }

    private static async Task ConfirmAsync(Browser b, string q, string e, string p, int expected) =>
        await CreatedAsync(await b.PostAsync($"/api/questionnaires/{q}/confirmations", Body(e, p, expected)), "確かめ");

    private static Task<int> RemoveAsync(Browser b, string q, string image, string e, string p, int expected, string reasonKind)
    {
        var body = Body(e, p, expected);
        body["reasonKind"] = reasonKind;
        if (reasonKind == "wrong_patient") body["disposition"] = "awaiting_transfer";
        return PostOkAsync(b, $"/api/questionnaires/{q}/images/{image}/removal", body, "取り除き");
    }

    private static JsonObject Answer(string item, string? presence, string? text = null)
    {
        var a = new JsonObject { ["itemId"] = item };
        if (presence is not null) a["presence"] = presence;
        if (text is not null) a["text"] = text;
        return a;
    }

    private async Task<QScenario> SeedAsync()
    {
        var s = await SetUpReceptionAsync("kakuu-01", "架空第一クリニック");
        // 取り込みは管理者のいない医療機関を拒む（access.no_admin）。管理者は問診の項目の管理（settings.update）もする
        var (admin, _) = await LoginStaffAsync(s.Tenant, "test-admin-01", "試験 管理者一", Role.Admin);
        var (nurse, _) = await LoginStaffAsync(s.Tenant, "test-user-21", "架空 看護一", Role.Nurse);
        var dietitian = await CreateStaffAsync(s.Tenant, "test-user-31", "架空 栄養一", Role.Dietitian);
        var standard = await admin.PostAsync("/api/admin/questionnaire-items/standard", new JsonObject());
        Assert.True(standard.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"標準の項目を足せない：{(int)standard.StatusCode}");
        var item = (await JsonOf(await admin.GetAsync("/api/questionnaire-items")))!["items"]!.AsArray()
            .Where(i => i!["standardKind"] is not null).ToDictionary(i => (string)i!["standardKind"]!, i => (string)i!["itemId"]!);

        var p = new string[4];
        var e = new string[4];
        for (var i = 0; i < 4; i++)
        {
            p[i] = (await RegisterOkAsync(s.Clerk, Person(i + 1))).Id;
            e[i] = await CreateOkAsync(s.Clerk, CreateBody(p[i], s));
        }

        var c = s.Clerk;

        // qA（P1）
        var qa = await CreateQAsync(c, e[0], p[0]);
        var (img1, n) = await AttachAsync(c, qa, e[0], p[0], 1, Issue546ImageSamples.Jpeg(), "image/jpeg");
        (var img2, n) = await AttachAsync(c, qa, e[0], p[0], n, Issue546ImageSamples.Jpeg(new() { Width = 12, Height = 10 }), "image/jpeg");
        n = await EntryAsync(c, qa, e[0], p[0], n, Answer(item["allergies"], "yes", "架空の薬A"), Answer(item["current_medications"], "no"));
        await ConfirmAsync(nurse, qa, e[0], p[0], n);
        n = await CorrectAsync(c, qa, e[0], p[0], n, Answer(item["allergies"], "no"));
        n = await RemoveAsync(c, qa, img2, e[0], p[0], n, "wrong_patient");
        (var img3, n) = await AttachAsync(c, qa, e[0], p[0], n, Issue546ImageSamples.Png(), "image/png");
        n = await RemoveAsync(c, qa, img3, e[0], p[0], n, "unreadable");
        Assert.Equal(8, n);

        // qB（P2）：img2 を移す
        var qb = await CreateQAsync(c, e[1], p[1]);
        var transferBody = Body(e[1], p[1], 1);
        transferBody["sourceImageId"] = img2;
        var transferred = await CreatedAsync(await c.PostAsync($"/api/questionnaires/{qb}/image-transfers", transferBody), "画像の移し");
        await ConfirmAsync(nurse, qb, e[1], p[1], (int)transferred["changeNumber"]!);

        // qC（P3 → P4 へ結び付け直し）
        var qc = await CreateQAsync(c, e[2], p[2]);
        n = await EntryAsync(c, qc, e[2], p[2], 1, Answer(item["chief_complaint"], null, "架空の主訴"));
        await ConfirmAsync(nurse, qc, e[2], p[2], n);
        var unlink = Body(e[2], p[2], n);
        unlink["reason"] = "架空の取り違え";
        unlink["disposition"] = "awaiting_relink";
        n = await PostOkAsync(c, $"/api/questionnaires/{qc}/unlink", unlink, "取消");
        n = await PostOkAsync(c, $"{Enc}/{e[3]}/questionnaire-links", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = p[3], ["questionnaireId"] = qc, ["expectedChangeNumber"] = n,
        }, "結び付け直し");
        await ConfirmAsync(nurse, qc, e[3], p[3], n);

        return new QScenario(s.Tenant, dietitian.StaffId, p[0], p[1], p[2], p[3], e[0], e[1], e[2], e[3], qa, qb, qc, img1, img2, img3, (string)transferred["imageId"]!);
    }

    private static Task<List<string>> RowsAsync(TestDatabase db, string table, Guid tenant) => table == "questionnaire_image_content"
        ? TextsAsync(db, "SELECT image_id::text || ':' || byte_size || ':' || encode(sha256(content), 'hex') FROM reception.questionnaire_image_content WHERE tenant_id = @t ORDER BY 1", ("t", tenant))
        : TextsAsync(db, $"SELECT (to_jsonb(t) - 'tenant_id')::text FROM reception.{table} t WHERE t.tenant_id = @t ORDER BY 1", ("t", tenant));

    // ======================= 往復 =======================

    [Fact]
    [Trait("Req", "QI-19")]
    [Trait("Req", "REQ-102")]
    public async Task QI19_relinked_removed_and_changed_after_confirmation_questionnaires_round_trip_and_image_bytes_return_with_the_same_sha256()
    {
        var sc = await SeedAsync();
        var t = sc.Tenant.Id;
        // 場面の作り方の誤りを先に落とす：結び付け直し・取り除き（2種）・移し・確かめた後の変更・取り消した結び付けへの確かめがある
        Assert.Equal(2L, await CountAsync(Root.Database, "SELECT count(*) FROM reception.questionnaire_link WHERE tenant_id = @t AND questionnaire_id = @q", ("t", t), ("q", Guid.Parse(sc.QC))));
        Assert.Equal(2L, await CountAsync(Root.Database, "SELECT count(*) FROM reception.questionnaire_image_removal WHERE tenant_id = @t", ("t", t)));
        Assert.Equal(1L, await CountAsync(Root.Database, "SELECT count(*) FROM reception.questionnaire_image WHERE tenant_id = @t AND transferred_from_image_id IS NOT NULL", ("t", t)));
        Assert.Equal(1L, await CountAsync(Root.Database, """
            SELECT count(*) FROM reception.questionnaire_confirmation c JOIN reception.questionnaire_state s ON s.tenant_id = c.tenant_id AND s.questionnaire_id = c.questionnaire_id
            WHERE c.tenant_id = @t AND c.questionnaire_id = @q AND c.confirmed_through_change_number < s.last_change_number
            """, ("t", t), ("q", Guid.Parse(sc.QA))));
        Assert.Equal(1L, await CountAsync(Root.Database, """
            SELECT count(*) FROM reception.questionnaire_confirmation c JOIN reception.questionnaire_unlink u ON u.tenant_id = c.tenant_id AND u.link_id = c.link_id
            WHERE c.tenant_id = @t
            """, ("t", t)));

        var (target, folder) = await RoundTripAsync(sc.Tenant);

        foreach (var table in Tables)
        {
            var before = await RowsAsync(Root.Database, table, t);
            Assert.NotEmpty(before);
            var after = await RowsAsync(target.Database, table, t);
            Assert.True(before.SequenceEqual(after), $"表 reception.{table} の行が元と違う（元 {before.Count} 行、取り込み先 {after.Count} 行）");
        }

        // 書き出しの画像のファイル：1枚1ファイルで、目録の行の大きさ・SHA-256 がファイルと DB の sha256 と同じ
        var images = RowsOf(folder, ImageFile);
        Assert.Equal(4, images.Count); // img1・img2・img3・移した画像
        var files = Directory.GetFiles(Path.Combine(folder, ImageDir)).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(images.Select(r => (string)r["id"]!).Order(StringComparer.Ordinal), files);
        var manifest = ManifestOf(folder)["files"]!.AsArray();
        foreach (var row in images)
        {
            var id = (string)row["id"]!;
            var bytes = await File.ReadAllBytesAsync(Path.Combine(folder, ImageDir, id), Ct);
            var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var entry = manifest.Single(f => (string?)f!["path"] == $"{ImageDir}/{id}")!;
            Assert.Equal(bytes.Length, (int)entry["count"]!);
            Assert.Equal(sha, (string?)entry["sha256"]);
            Assert.Equal(sha, (string?)row["sha256"]);
            Assert.Equal(bytes.Length, (int)row["byteSize"]!);
        }
    }

    // ======================= 細工の拒否（q-a〜q-i。件数とハッシュ値を書き直して目録の確かめを通す） =======================

    private static void Edit(string folder, string file, Func<JsonObject, bool> where, Action<JsonObject> edit) =>
        Rewrite(folder, file, rows =>
        {
            var hit = rows.Where(where).ToList();
            Assert.NotEmpty(hit); // 細工が空振りしていない
            foreach (var row in hit) edit(row);
            return rows;
        });

    /// <summary>画像のファイルを差し替え、目録の行（大きさ・SHA-256）と画像の行（byteSize・sha256）を合わせる。</summary>
    private static void ReplaceImage(string folder, string imageId, byte[] bytes, Action<JsonObject>? alsoRow = null)
    {
        var relative = $"{ImageDir}/{imageId}";
        Assert.True(File.Exists(Path.Combine(folder, relative)), "差し替える画像のファイルがない");
        File.WriteAllBytes(Path.Combine(folder, relative), bytes);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        RewriteManifest(folder, m =>
        {
            var entry = m["files"]!.AsArray().Single(f => (string?)f!["path"] == relative)!;
            entry["count"] = bytes.Length;
            entry["sha256"] = sha;
        });
        Edit(folder, ImageFile, r => (string?)r["id"] == imageId, r =>
        {
            r["byteSize"] = bytes.Length;
            r["sha256"] = sha;
            alsoRow?.Invoke(r);
        });
    }

    private static string LinkIdOf(string folder, string q, int linkNumber) =>
        (string)RowsOf(folder, LinkFile).Single(r => (string?)r["questionnaireId"] == q && (int)r["linkNumber"]! == linkNumber)["id"]!;

    private async Task AssertRefusedAsync(QScenario sc, string folder, params string[] rules)
    {
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit != 0, $"細工した書き出しを受け入れた（規則 {string.Join("・", rules)}）");
        Assert.True(rules.Any(rule => output.Contains(rule, StringComparison.Ordinal)), $"拒んだ理由が規則 {string.Join("・", rules)} でない：{output}");
        // 細工はどれも目録の確かめを通すので、取り込みのトランザクションの中で拒まれる。医療機関の行は無効のまま残り、データは0行（tenant-export.md 10節）
        Assert.Equal(0L, await CountAsync(target.Database, "SELECT count(*) FROM tenancy.tenant WHERE id = @t AND status = 'active'", ("t", sc.Tenant.Id)));
        Assert.Equal(0L, await CountAsync(target.Database, "SELECT count(*) FROM patients.patient WHERE tenant_id = @t", ("t", sc.Tenant.Id)));
        Assert.Equal(0L, await CountAsync(target.Database, "SELECT count(*) FROM reception.encounter WHERE tenant_id = @t", ("t", sc.Tenant.Id)));
        foreach (var table in Tables)
        {
            Assert.Equal(0L, await CountAsync(target.Database, $"SELECT count(*) FROM reception.{table} WHERE tenant_id = @t", ("t", sc.Tenant.Id)));
        }
    }

    [Theory]
    [Trait("Req", "QI-19")]
    [Trait("Req", "REQ-102")]
    [InlineData("q-a_image_file_replaced_with_a_jpeg_carrying_exif")]
    [InlineData("q-b_image_file_replaced_with_a_pdf")]
    [InlineData("q-c_link_patient_changed_to_another_patient_of_the_same_clinic")]
    [InlineData("q-d_a_change_number_skipped")]
    [InlineData("q-e_confirmation_pointed_at_the_unlinked_link")]
    [InlineData("q-f_confirmer_changed_to_a_staff_who_is_not_nurse_clerk_or_physician_at_that_time")]
    [InlineData("q-f_confirmed_profession_changed_from_nurse_to_clerk")]
    [InlineData("q-g_two_live_questionnaires_on_one_encounter")]
    [InlineData("q-h_transferred_image_pointed_at_an_image_removed_as_unreadable")]
    [InlineData("q-i_transferred_image_bytes_replaced_with_another_valid_image")]
    public async Task QI19_a_tampered_export_is_refused_whole_without_writing_anything(string tamper)
    {
        var sc = await SeedAsync();
        var folder = Clone(await ExportOkAsync(sc.Tenant));
        string[] rules;
        switch (tamper[..3])
        {
            case "q-a":
                // EXIF（GPS の印つきの説明と向き）を持つ JPEG。幅・高さ・形式は img1 と同じ
                ReplaceImage(folder, sc.Img1, Issue546ImageSamples.Jpeg(new() { ExifOrientation = 1 }));
                rules = ["reception.questionnaire_image_not_sanitized"];
                break;
            case "q-b":
                ReplaceImage(folder, sc.Img1, Issue546ImageSamples.Pdf());
                rules = ["reception.questionnaire_image_not_sanitized"];
                break;
            case "q-c":
                // qA の結び付け（と、その結び付けを組で指す確かめ）の患者を P2 にする。受付 e1 の患者は P1 のまま
                Edit(folder, LinkFile, r => (string?)r["questionnaireId"] == sc.QA, r => r["patientId"] = sc.P2);
                Edit(folder, ConfirmationFile, r => (string?)r["questionnaireId"] == sc.QA, r => r["patientId"] = sc.P2);
                // questionnaire-intake.md 11節・tenant-export.md 24節：結び付けの患者が受付の患者と違えば、アプリが何かを書く前に reference.patient_mismatch で拒む
                // （DB の複合の外部キー fk_questionnaire_link_encounter も拒むが、それに任せない。PR #933 のコードレビュー M1 で符号を1つに絞った）
                rules = ["reference.patient_mismatch"];
                break;
            case "q-d":
                // qA の最後の変更（8：img3 の取り除き）を 9 にし、中身の行も 9 を指す（8 が抜ける）
                Edit(folder, ChangeFile, r => (string?)r["questionnaireId"] == sc.QA && (int)r["changeNumber"]! == 8, r =>
                {
                    r["changeNumber"] = 9;
                    r["previousChangeNumber"] = 8;
                });
                Edit(folder, RemovalFile, r => (string?)r["imageId"] == sc.Img3, r => r["changeNumber"] = 9);
                rules = ["reception.questionnaire_change_chain_broken"];
                break;
            case "q-e":
            {
                // qC の今の結び付け（2）への確かめ（番号4）を、取り消した結び付け（1。取消は番号3）に向ける
                var link1 = LinkIdOf(folder, sc.QC, 1);
                var link2 = LinkIdOf(folder, sc.QC, 2);
                Edit(folder, ConfirmationFile, r => (string?)r["linkId"] == link2, r =>
                {
                    r["linkId"] = link1;
                    r["encounterId"] = sc.E3;
                    r["patientId"] = sc.P3;
                });
                rules = ["reception.questionnaire_confirmation_invalid"];
                break;
            }

            case "q-f" when tamper.Contains("confirmer", StringComparison.Ordinal):
                // qB の確かめの職員を管理栄養士（questionnaire.import は閲覧だけ。看護師・医事職員・医師のどれでもない）にする。
                // questionnaire.import を持つのは看護師・医事職員・医師だけなので、tenant-export.md 24節の「書いた職員がその時点で questionnaire.import を持つ」で先に拒まれる
                Edit(folder, ConfirmationFile, r => (string?)r["questionnaireId"] == sc.QB, r => r["confirmedBy"] = sc.DietitianId.ToString());
                rules = ["role.not_held_at_time"];
                break;
            case "q-f":
                // 看護師の確かめの職種を医事職員にする（職員は看護師のまま）
                Edit(folder, ConfirmationFile, r => (string?)r["questionnaireId"] == sc.QB, r =>
                {
                    Assert.Equal("nurse", (string?)r["confirmedProfession"]);
                    r["confirmedProfession"] = "clerk";
                });
                rules = ["reception.questionnaire_profession_mismatch"];
                break;
            case "q-g":
            {
                // qC の今の結び付け（2）を、qB が生きている P2 の受付 e2 に向ける（その結び付けへの確かめも組で合わせる）
                var link2 = LinkIdOf(folder, sc.QC, 2);
                Edit(folder, LinkFile, r => (string?)r["id"] == link2, r =>
                {
                    r["encounterId"] = sc.E2;
                    r["patientId"] = sc.P2;
                });
                Edit(folder, ConfirmationFile, r => (string?)r["linkId"] == link2, r =>
                {
                    r["encounterId"] = sc.E2;
                    r["patientId"] = sc.P2;
                });
                rules = ["reception.questionnaire_duplicate_live"];
                break;
            }

            case "q-h":
                Edit(folder, ImageFile, r => (string?)r["id"] == sc.Transferred, r => r["transferredFromImageId"] = sc.Img3);
                rules = ["reception.questionnaire_image_transfer_invalid"];
                break;
            case "q-i":
            {
                // 移した画像のバイト列を、img1 の（確かめを通る）バイト列に差し替え、行の大きさ・ハッシュ・画素も img1 に合わせる
                var img1Row = RowsOf(folder, ImageFile).Single(r => (string?)r["id"] == sc.Img1);
                var img1Bytes = await File.ReadAllBytesAsync(Path.Combine(folder, ImageDir, sc.Img1), Ct);
                ReplaceImage(folder, sc.Transferred, img1Bytes, r =>
                {
                    r["width"] = img1Row["width"]!.DeepClone();
                    r["height"] = img1Row["height"]!.DeepClone();
                    r["orientation"] = img1Row["orientation"]!.DeepClone();
                    r["mediaType"] = img1Row["mediaType"]!.DeepClone();
                });
                rules = ["reception.questionnaire_image_transfer_invalid"];
                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(tamper), tamper, "知らない細工");
        }

        await AssertRefusedAsync(sc, folder, rules);
    }
}
