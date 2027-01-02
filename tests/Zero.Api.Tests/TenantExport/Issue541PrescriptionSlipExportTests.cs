using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.TenantExport;

/// <summary>
/// 処方箋の発行・交付・始末・出さないの記録を書き出し・取り込みに入れる（#541、M3-12c、リスクA。docs/specs/prescription-slips.md 13節、12.1 の PS-45）の受入試験。
/// 実装より先に qa が、実装者とは独立に書いた。実装の型はまだないので、運用者の手順（--export-tenant / --import-tenant）・HTTP の API・DB の表・書き出しのファイルだけを使う。
///
/// 推測した点（実装で食い違えば、試験か設計メモのどちらかを直す）：
/// <list type="bullet">
/// <item>Y1 ファイルは orders/prescription_slip.ndjson・prescription_slip_handover.ndjson・prescription_slip_settlement.ndjson・prescription_slip_waiver.ndjson、項目名は列名のキャメルケース。</item>
/// <item>Y2 形の版：処方箋を入れる前の main の版は26（#949。この試験を書いた時点では25（#543）だったが、先に #949 が版26を使ったので、実装の PR で合わせた）。処方箋を入れた版は 26 + 1。</item>
/// <item>Y3 規則の符号は 13節の5つ（orders.slip_mismatch・orders.slip_content_digest_mismatch・orders.slip_content_invalid・orders.slip_content_mismatch・orders.slip_waiver_mismatch）。
///    13節が符号を決めていない拒否（発行の鎖・区分・理由の文字・刷った職員の権限・医療機関の情報の版）は、拒まれることと、どのファイルかが出ることだけを見る。</item>
/// <item>Y4 写しの文字の長さの上限の値は 6.8 に項目ごとの一覧がないので、どの項目の上限も明らかに超える長さ（5000字）で確かめる。</item>
/// </list>
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "541")]
public sealed class Issue541PrescriptionSlipExportTests : TenantExportTestBase
{
    /// <summary>処方箋を入れる前の main の書き出しの形の版（Y2）。</summary>
    private const int PreviousFormatVersion = 26;

    private const string SlipFile = "orders/prescription_slip.ndjson";
    private const string HandoverFile = "orders/prescription_slip_handover.ndjson";
    private const string SettlementFile = "orders/prescription_slip_settlement.ndjson";
    private const string WaiverFile = "orders/prescription_slip_waiver.ndjson";
    private static readonly string[] SlipFiles = [SlipFile, HandoverFile, SettlementFile, WaiverFile];
    private static readonly string[] Tables = ["prescription_slip", "prescription_slip_handover", "prescription_slip_settlement", "prescription_slip_waiver"];

    /// <summary>細工で写しに入れる文字。拒んだときの出力に出ないことを照らす。</summary>
    private const string TamperMark = "細工印ZQ9";

    private sealed record SlipScenario(Scenario S, string P1, string P2, string Number2, string Encounter, string FirstSlip, string SecondSlip, Guid Dietitian);

    /// <summary>
    /// 7.3節の場面に 2026.12.4 と医療機関の情報を入れ、p1 の新しい受付（保険なし）で、処方1件を 刷る（第1回）→ 渡す → 再発行（第2回。other と理由）→ 訂正 →
    /// 第1回の紙の始末（補足つき）→ 医師が版2に出さないの記録（other と補足）まで進める。4つの表のどれにも行がある。
    /// </summary>
    private async Task<SlipScenario> SeedAsync()
    {
        var s = await SeedScenarioAsync("kakuu-01", "架空第一クリニック", "", 0);
        var release = await LoadCatalogMasterAsync(s.Tenant, CatalogTotalVersion);
        var (p1, p2) = (s.PatientIds[0], s.PatientIds[1]);
        await SendAsync(s.Admin1, "/api/facility-profile/versions", new JsonObject
        {
            ["expectedVersion"] = 0, ["name"] = "架空内科クリニック", ["address"] = "架空県架空市架空町1-1", ["phone"] = "000-0000-0000", ["prefectureCode"] = "13", ["institutionCode"] = "0000000",
        });
        var encounter = await CreateOkAsync(s.Setup.Clerk, CreateBody(p1, s.Setup, department: s.Setup.Diabetes, visitKind: "return", sameDayReason: "別の診療科の受診（試験）"));
        await SendAsync(s.Setup.Clerk, $"{Enc}/{encounter}/insurance-selections",
            new JsonObject { ["patientId"] = p1, ["expectedSelectionId"] = null, ["medical"] = null, ["publicExpenses"] = new JsonArray() });

        var insulin = CatalogLine(release, 1, CatalogInsulin, CatalogPerTiming(("morning", "6"), ("noon", "4"), ("evening", "8")), CatalogTid, "28");
        insulin["total"] = new JsonObject { ["amount"] = "3", ["unit"] = "kit" };
        JsonObject[] lines = [insulin, CatalogLine(release, 2, CatalogDrugA, CatalogUniform("1"))];
        var (rx, v1) = await FinalizedPrescriptionAsync(s.Setup.Physician, encounter, p1, [], lines);

        JsonObject At(params (string Key, JsonNode? Value)[] more)
        {
            var body = new JsonObject { ["patientId"] = p1, ["encounterId"] = encounter };
            foreach (var (key, value) in more) body[key] = value;
            return body;
        }

        // 発行の本文には、窓で見た中身の要約値（previewDigest）が要るようになる（#996）。8.1 が値を返すときだけ付ける
        async Task<JsonObject> IssueBodyAsync(params (string Key, JsonNode? Value)[] more)
        {
            var body = At(more);
            var list = await JsonOf(await s.Setup.Clerk.GetAsync($"{Enc}/{encounter}/prescription-slips"));
            if ((string?)list!["prescriptions"]!.AsArray().Single(x => (string?)x!["prescriptionId"] == rx)!["previewDigest"] is { } digest) body["previewDigest"] = digest;
            return body;
        }

        var first = (string)(await SendAsync(s.Setup.Clerk, $"/api/prescriptions/{rx}/slips", await IssueBodyAsync(("versionId", v1))))["slipId"]!;
        await SendAsync(s.Setup.Clerk, $"/api/prescription-slips/{first}/handover", At());
        var second = (string)(await SendAsync(s.Setup.Clerk, $"/api/prescriptions/{rx}/slips",
            await IssueBodyAsync(("versionId", v1), ("reissue", new JsonObject { ["cause"] = "other", ["reason"] = "架空の理由：窓口で濡れた" }))))["slipId"]!;

        var started = await SendAsync(s.Setup.Physician, $"/api/prescriptions/{rx}/corrections", At(("baseVersionId", v1)));
        var save = At(("expectedRevision", (int)started["revision"]!), ("dispensing", "outside"), ("correctionReason", "架空の理由：日数の誤り"),
            ("lines", new JsonArray([.. lines.Select(l => (JsonNode?)l.DeepClone())])));
        var saved = await s.Setup.Physician.SendAsync(HttpMethod.Put, $"/api/prescriptions/{rx}/draft", save);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var v2 = await FinalizePrescriptionAsync(s.Setup.Physician, rx, encounter, p1, (int)(await JsonOf(saved))!["revision"]!);
        await SendAsync(s.Setup.Clerk, $"/api/prescription-slips/{first}/settlement", At(("outcome", "pharmacy_notified"), ("note", "架空の補足：電話した")));
        await SendAsync(s.Setup.Physician, $"/api/prescriptions/{rx}/slip-waivers", At(("versionId", v2), ("reason", "other"), ("note", "架空の補足：渡さない")));

        var dietitian = await CreateStaffAsync(s.Tenant, "test-user-31", "架空 栄養一", Role.Dietitian);
        var number2 = (await TextsAsync(Root.Database, "SELECT patient_number::text FROM patients.patient WHERE id = @p", ("p", Guid.Parse(p2)))).Single();
        return new SlipScenario(s, p1, p2, number2, encounter, first, second, dietitian.StaffId);
    }

    private static async Task<JsonNode> SendAsync(Browser browser, string path, JsonObject body)
    {
        body["requestId"] = Guid.NewGuid().ToString();
        var response = await browser.PostAsync(path, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.IsSuccessStatusCode, $"{path}：{(int)response.StatusCode} {text}");
        return JsonNode.Parse(text)!;
    }

    private static async Task<List<string>> SlipRowsAsync(TestDatabase db, Guid tenant)
    {
        var rows = new List<string>();
        foreach (var table in Tables) rows.AddRange(await TextsAsync(db, $"SELECT '{table}|' || to_jsonb(x)::text FROM orders.{table} x WHERE tenant_id = @t ORDER BY 1", ("t", tenant)));
        return rows;
    }

    private static string Digest(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    // ======================= 往復と形の版 =======================

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Req", "#274-8.1")]
    [Trait("Hazard", "HZ-565")]
    public async Task PS45_slips_handovers_settlements_and_waivers_round_trip_and_the_stored_text_and_its_digest_do_not_change()
    {
        var x = await SeedAsync();
        var before = await SlipRowsAsync(Root.Database, x.S.Tenant.Id);
        foreach (var table in Tables) Assert.Contains(before, r => r.StartsWith(table + "|", StringComparison.Ordinal)); // 場面の作り方の誤りを先に落とす

        var (target, folder) = await RoundTripAsync(x.S.Tenant);
        Assert.Equal(before, await SlipRowsAsync(target.Database, x.S.Tenant.Id));
        Assert.Equal(PreviousFormatVersion + 15, (int?)ManifestOf(folder)["formatVersion"]); // 処方箋で版27、その後 #547（記録のひな形）が版28に、#535（O欄への引用）が版29に、#562（検査漏れの列）が版30に、#609（患者の背景）が版31に、#557（台帳の登録の確かめと主担当の履歴）が版32に、#561（次回の目安による抽出の列）が版33に、#550（文書と様式）が版34に、#550 の C（印刷・交付・渡し方・設定）が版35に、#84（利用状態と変更の履歴）が版36に、#550 の D（記録の版の印刷）が版37に、#84 の実装B（権限の変更の申請と承認）が版38に、#84 の実装C（職員を登録した人）が版39に、#1635（診療科の版番号と変更の記録）が版40に、#1629（検査の依頼番号）が版41に上げた（#547・#535・#562 の PR で合わせた）

        var contents = await TextsAsync(target.Database, "SELECT content_sha256 || '|' || content FROM orders.prescription_slip WHERE tenant_id = @t ORDER BY issue_number", ("t", x.S.Tenant.Id));
        Assert.Equal(2, contents.Count);
        Assert.All(contents, c => Assert.Equal(c[..64], Digest(c[65..])));

        // 書き出しのファイルでは、写しは JSON の文字列の値のまま（オブジェクトとして埋め込まない）
        foreach (var row in RowsOf(folder, SlipFile))
        {
            Assert.Equal(JsonValueKind.String, row["content"]!.GetValueKind());
            Assert.Equal((string)row["contentSha256"]!, Digest((string)row["content"]!));
        }
    }

    /// <summary>今の書き出しを、処方箋の表がない版26の形に直す。</summary>
    private static void MakeVersion26(string folder)
    {
        Issue345FormatVersionTests.MakeVersion27(folder); // 版28で足した記録のひな形（#547）と、版29で足したO欄への引用（#535）を先に除く
        foreach (var file in SlipFiles) File.Delete(Path.Combine(folder, file));
        RewriteManifest(folder, m =>
        {
            m["formatVersion"] = PreviousFormatVersion;
            var files = m["files"]!.AsArray();
            foreach (var entry in files.Where(f => SlipFiles.Contains((string?)f!["path"])).ToList()) files.Remove(entry);
        });
    }

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-310")]
    public async Task PS45_an_export_of_the_previous_format_version_is_imported_as_having_no_slips()
    {
        var x = await SeedAsync();
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        MakeVersion26(folder);
        var target = await NewTargetAsync();
        await ImportOkAsync(target, folder);
        Assert.Empty(await SlipRowsAsync(target.Database, x.S.Tenant.Id));
        Assert.True(await CountAsync(target.Database, "SELECT count(*) FROM orders.prescription_version WHERE tenant_id = @t", ("t", x.S.Tenant.Id)) > 0);
    }

    [Fact]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-310")]
    public async Task PS45_an_old_format_version_that_carries_slip_files_is_refused()
    {
        var x = await SeedAsync();
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        Issue345FormatVersionTests.MakeVersion27(folder); // 拒む理由が処方箋のファイルだけになるようにする（#547・#535）
        RewriteManifest(folder, m => m["formatVersion"] = PreviousFormatVersion);
        await AssertRefusedAsync(x, folder, "古い版を名乗る", null);
    }

    // ======================= 細工の拒否（件数とファイルのハッシュ値は書き直して、目録の確かめを通す） =======================

    private async Task AssertRefusedAsync(SlipScenario x, string folder, string why, string? expected)
    {
        var target = await NewTargetAsync();
        var (exit, output) = await ImportAsync(target, folder);
        Assert.True(exit != 0, $"細工した書き出しを受け入れた（{why}）：{output}");
        if (expected is not null) Assert.Contains(expected, output, StringComparison.Ordinal);
        foreach (var secret in new[] { "架空　太郎", TamperMark, x.FirstSlip, x.SecondSlip, x.P1, x.P2, x.Dietitian.ToString(), "架空の補足", "\u202e" })
            Assert.DoesNotContain(secret, output, StringComparison.OrdinalIgnoreCase); // 出力に値・ID を出さない
        Assert.Equal(0, await CountAsync(target.Database, "SELECT count(*) FROM orders.prescription WHERE tenant_id = @t", ("t", x.S.Tenant.Id))); // 何も残らない
    }

    private static void EditRow(string folder, string file, Func<JsonObject, bool> which, Action<JsonObject> edit) =>
        Rewrite(folder, file, rows =>
        {
            edit(Assert.Single(rows, r => which(r)));
            return rows;
        });

    private static bool IsFirst(JsonObject r) => (int)r["issueNumber"]! == 1;

    private static bool IsSecond(JsonObject r) => (int)r["issueNumber"]! == 2;

    /// <summary>写しを書き換え、要約値も作り直す（要約値の一致だけでは止まらない細工）。</summary>
    private static void EditContent(JsonObject row, Action<JsonObject> edit)
    {
        var content = JsonNode.Parse((string)row["content"]!)!.AsObject();
        edit(content);
        var text = content.ToJsonString(LineOptions);
        row["content"] = text;
        row["contentSha256"] = Digest(text);
    }

    [Theory]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-565")]
    [InlineData("content")]
    [InlineData("digest")]
    public async Task PS45_a_stored_text_that_does_not_match_its_digest_is_refused(string which)
    {
        var x = await SeedAsync();
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        EditRow(folder, SlipFile, IsFirst, r =>
        {
            if (which == "content") r["content"] = ((string)r["content"]!).Replace("28日分", "29日分", StringComparison.Ordinal); // 1字だけ
            else r["contentSha256"] = new string('0', 64);
        });
        await AssertRefusedAsync(x, folder, which, "orders.slip_content_digest_mismatch");
    }

    [Theory]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-562")]
    [InlineData("unknown-item")]
    [InlineData("missing-item")]
    [InlineData("number-instead-of-text")]
    [InlineData("text-too-long")]
    [InlineData("page-count-item")]
    [InlineData("one-page-more")]
    [InlineData("row-page-count")]
    [InlineData("bidi-in-name")]
    [InlineData("control-in-drug-name")]
    public async Task PS45_a_document_of_a_wrong_shape_or_with_forbidden_characters_is_refused_even_with_a_recomputed_digest(string tamper)
    {
        var x = await SeedAsync();
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        EditRow(folder, SlipFile, IsFirst, r =>
        {
            if (tamper == "row-page-count") { r["pageCount"] = 2; return; }
            EditContent(r, c =>
            {
                var pages = c["pages"]!.AsArray();
                switch (tamper)
                {
                    case "unknown-item": c["memo"] = TamperMark; break;
                    case "missing-item": c.Remove("facility"); break;
                    case "number-instead-of-text": c["patient"]!["name"] = 1; break;
                    case "text-too-long": c["patient"]!["name"] = new string('長', 5000); break;
                    case "page-count-item": pages[0]!["pageCount"] = 2; break;
                    case "one-page-more": pages.Add(pages[0]!.DeepClone()); break;
                    case "bidi-in-name": c["patient"]!["name"] = TamperMark + "\u202e"; break;
                    case "control-in-drug-name": pages[0]!["lines"]![0]!["drugName"] = TamperMark + "\u0007"; break;
                }
            });
        });
        await AssertRefusedAsync(x, folder, tamper, "orders.slip_content_invalid");
    }

    [Theory]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-562")]
    [InlineData("issue-number")]
    [InlineData("slip-date")]
    [InlineData("label-issue-number")]
    [InlineData("label-slip-id")]
    [InlineData("signature-mode")]
    [InlineData("another-patient")]
    public async Task PS45_a_document_that_disagrees_with_its_row_is_refused_even_with_a_recomputed_digest(string tamper)
    {
        var x = await SeedAsync();
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        EditRow(folder, SlipFile, IsFirst, r => EditContent(r, c =>
        {
            var label = (string)c["slipLabel"]!;
            switch (tamper)
            {
                case "issue-number": c["issueNumber"] = 3; break;
                case "slip-date": c["slipDate"] = "2026-01-01"; break;
                case "label-issue-number": c["slipLabel"] = label[..8] + "-3"; break;
                case "label-slip-id": c["slipLabel"] = (label[0] == '0' ? '1' : '0') + label[1..]; break;
                case "signature-mode": c["prescriber"]!["signatureMode"] = "signature"; break;
                case "another-patient": // P1 の発行の行に、P2 の氏名・患者番号の写し（13節の例）
                    c["patient"]!["patientNumber"] = x.Number2;
                    c["patient"]!["name"] = TamperMark;
                    break;
            }
        }));
        await AssertRefusedAsync(x, folder, tamper, "orders.slip_content_mismatch");
    }

    [Fact]
    [Trait("Req", "REQ-511-3")]
    public async Task PS45_a_document_of_another_form_edition_than_its_row_is_refused()
    {
        // 様式の版は今は1つだけなので、違う値は形の誤り（知らない様式の版）としても行との食い違いとしても拒まれうる。どちらの符号でもよい
        var x = await SeedAsync();
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        EditRow(folder, SlipFile, IsFirst, r => EditContent(r, c => c["formEdition"] = "2027-03-01"));
        await AssertRefusedAsync(x, folder, "form-edition", "orders.slip_content_");
    }

    [Theory]
    [Trait("Req", "REQ-511-3")]
    [Trait("Hazard", "HZ-561")]
    [Trait("Hazard", "HZ-562")]
    [InlineData("slip-of-another-patient", "orders.slip_mismatch")]
    [InlineData("issued-by-a-dietitian", "prescription_slip")]
    [InlineData("unknown-facility-version", "prescription_slip")]
    [InlineData("same-version-new-date", "prescription_slip")]
    [InlineData("same-version-as-correction", "prescription_slip")]
    [InlineData("other-without-reason", "prescription_slip")]
    [InlineData("reason-with-bidi", "prescription_slip")]
    [InlineData("second-public-expense-only", "prescription_slip")]
    [InlineData("first-slip-missing", "prescription_slip")]
    [InlineData("handover-by-a-dietitian", "prescription_slip_handover")]
    [InlineData("handover-of-another-patient", "prescription_slip_handover")]
    [InlineData("settlement-by-a-dietitian", "prescription_slip_settlement")]
    [InlineData("settlement-note-with-bidi", "prescription_slip_settlement")]
    [InlineData("waiver-by-a-clerk", "orders.slip_waiver_mismatch")]
    [InlineData("waiver-of-another-patient", "orders.slip_waiver_mismatch")]
    [InlineData("waiver-other-without-note", "prescription_slip_waiver")]
    [InlineData("waiver-note-with-bidi", "prescription_slip_waiver")]
    public async Task PS45_rows_the_api_would_not_have_written_are_refused_on_import(string tamper, string expected)
    {
        var x = await SeedAsync();
        var folder = Clone(await ExportOkAsync(x.S.Tenant));
        void Slip(Func<JsonObject, bool> which, Action<JsonObject> edit) => EditRow(folder, SlipFile, which, edit);
        void Only(string file, Action<JsonObject> edit) => EditRow(folder, file, _ => true, edit);
        switch (tamper)
        {
            case "slip-of-another-patient": Slip(IsSecond, r => r["patientId"] = x.P2); break; // 交付・始末のない第2回の行で、患者だけを差し替える
            case "issued-by-a-dietitian": Slip(IsSecond, r => r["issuedBy"] = x.Dietitian.ToString()); break;
            case "unknown-facility-version": Slip(IsSecond, r => r["facilityProfileVersionId"] = Guid.NewGuid().ToString()); break;
            case "same-version-new-date":
                Slip(IsSecond, r =>
                {
                    r["slipDate"] = "2099-01-01";
                    EditContent(r, c => c["slipDate"] = "2099-01-01"); // 行と写しは一致させ、鎖の規則だけに当てる
                });
                break;
            case "same-version-as-correction":
                Slip(IsSecond, r =>
                {
                    r["reissueCause"] = "correction";
                    EditContent(r, c => c["reissue"]!["cause"] = "correction");
                });
                break;
            case "other-without-reason": Slip(IsSecond, r => r["reissueReason"] = null); break;
            case "reason-with-bidi": Slip(IsSecond, r => r["reissueReason"] = TamperMark + "\u202e"); break;
            case "second-public-expense-only": Slip(IsSecond, r => r["publicExpense2VersionId"] = Guid.NewGuid().ToString()); break;
            case "first-slip-missing":
                Rewrite(folder, SlipFile, rows => [.. rows.Where(IsSecond)]);
                Rewrite(folder, HandoverFile, _ => []);
                Rewrite(folder, SettlementFile, _ => []);
                break;
            case "handover-by-a-dietitian": Only(HandoverFile, r => r["handedBy"] = x.Dietitian.ToString()); break;
            case "handover-of-another-patient": Only(HandoverFile, r => r["patientId"] = x.P2); break;
            case "settlement-by-a-dietitian": Only(SettlementFile, r => r["settledBy"] = x.Dietitian.ToString()); break;
            case "settlement-note-with-bidi": Only(SettlementFile, r => r["note"] = TamperMark + "\u202e"); break;
            case "waiver-by-a-clerk": Only(WaiverFile, r => r["recordedBy"] = x.S.Setup.ClerkStaffId.ToString()); break;
            case "waiver-of-another-patient": Only(WaiverFile, r => r["patientId"] = x.P2); break;
            case "waiver-other-without-note": Only(WaiverFile, r => r["note"] = null); break;
            case "waiver-note-with-bidi": Only(WaiverFile, r => r["note"] = TamperMark + "\u202e"); break;
            default: throw new ArgumentOutOfRangeException(nameof(tamper), tamper, "知らない細工");
        }

        await AssertRefusedAsync(x, folder, tamper, expected);
    }
}
