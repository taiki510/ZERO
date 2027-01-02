using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.TenantIsolation;
using N = Zero.Api.Tests.Orders.Issue1629OrderNumbers;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1629（リスクA）の受入試験：検査会社が紙の依頼番号で返した結果の照合（SC-6。設計メモ 4.4.1・4.4.2）。番号の読み方、患者の取り違えの防止、
/// 別の医療機関宛てのファイル、手の結び付けの印、訂正のファイル。UUID で返る結果は今のまま。実装より先に qa が書いた。
/// 「結び付かない」の場面には、同じ試験の中で正しい番号が結び付く対照を置く（番号を読めないだけの実装で通らないように）。
/// </summary>
[Trait("Issue", "1629")]
[Trait("Hazard", "HZ-520")]
public sealed class Issue1629OrderNumberMatchingAcceptanceTests : Issue533LabResultTestBase
{
    private const string Mismatch = "demographics-mismatch";
    private const string OtherKana = "カクウ　ジロウ";

    private int _batch;

    private byte[] Batch(params string[] rows) => File(rows, batch: $"B-1629{Interlocked.Increment(ref _batch):D3}");

    private async Task<string> KAsync(string labOrderId) => await N.TextOfAsync(Root.Database, labOrderId);

    /// <summary>1件を取り込み、結び付かなければ理由の符号、結び付けば null。結び付いた先は、いつも指示とその患者で確かめる。</summary>
    private async Task<string?> ImportOneAsync(LrCtx c, string accession, string row, string? linkedOrder = null, string? linkedPatient = null)
    {
        var body = await ImportOkAsync(c.S.Clerk, Batch(row));
        var reason = await ReasonOfAsync(c, accession);
        var report = await ReportIdAsync(c, accession);
        Assert.Equal(linkedOrder is null ? (0, 1) : (1, 0), ((int)body["linkedCount"]!, (int)body["unmatchedCount"]!));
        Assert.Equal(linkedOrder is null ? 0 : 1, await LiveLinksAsync(c.S.Tenant, report));
        if (linkedOrder is not null)
        {
            Assert.Equal(1, await CountAsync("SELECT count(*) FROM orders.lab_result_link WHERE report_id = @r AND lab_order_id = @o AND patient_id = @p AND method = 'auto'",
                ("r", Guid.Parse(report)), ("o", Guid.Parse(linkedOrder)), ("p", Guid.Parse(linkedPatient!))));
        }

        return reason;
    }

    // ---------- 番号の読み方 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-602-1")]
    public async Task SC6_a_result_returned_with_the_order_number_and_the_patient_number_is_linked_to_that_order_of_that_patient_and_sending_it_again_adds_nothing()
    {
        var c = await LrSetupAsync();
        var rows = new[] { R("NO-1", await KAsync(c.O1), c.N1, c.Today), R("NO-2", await KAsync(c.O2), c.N2, c.Today, person: 2) };
        Assert.Null(await ImportOneAsync(c, "NO-1", rows[0], c.O1, c.P1));
        Assert.Null(await ImportOneAsync(c, "NO-2", rows[1], c.O2, c.P2));
        Assert.Equal("K0000013", await ScalarAdminAsync("SELECT order_ref_text FROM orders.lab_report WHERE accession_no = 'NO-1'")); // 届いた文字のまま残る
        Assert.Equal("resulted", await ProgressOfAsync(c.S.Physician, c.E1, c.O1));

        var before = await RowsAsync(c.S.Tenant);
        var again = await ImportOkAsync(c.S.Clerk, Batch(rows));
        Assert.Equal((2, 0), ((int)again["duplicateReportCount"]!, (int)again["newReportCount"]!));
        Assert.Equal(before with { Imports = before.Imports + 1 }, await RowsAsync(c.S.Tenant));
    }

    /// <summary>ファイルの文字は、3.1 の書式のとおりでなければ読まない（人の入力と違い、直さない。4.4.1）。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-602-1")]
    public async Task SC6_a_number_with_a_wrong_check_digit_or_not_written_exactly_in_the_format_is_order_ref_invalid()
    {
        var c = await LrSetupAsync();
        Assert.Equal("K0000013", await KAsync(c.O1));
        Assert.Null(await ImportOneAsync(c, "OK-1", R("OK-1", "K0000013", c.N1, c.Today), c.O1, c.P1)); // 対照
        string[] malformed =
        [
            N.Text(N.WrongCheckDigit(13)), "K0000031", // 検査用の数字の誤り、隣り合う数字の入れ替え
            "0000013", "13", "k0000013", "Ｋ０００００１３", " K0000013", "K0000013 ", "K-0000013", "K 0000013", // K なし、小文字、全角、空白、ハイフン
            "K13", "K000013", "K00000013", "K0000000", "KK0000013", "K0000013K", "K00000131", // 桁の不足、余分な先頭の 0、0、余分な文字
        ];
        for (var i = 0; i < malformed.Length; i++)
        {
            var reason = await ImportOneAsync(c, $"NG-{i}", R($"NG-{i}", malformed[i], c.N1, c.Today));
            Assert.True(reason == "order-ref-invalid", $"{i} 番目「{malformed[i]}」の理由が {reason}");
        }
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-602-1")]
    [Trait("Req", "REQ-703")]
    public async Task SC6_a_number_that_was_never_issued_here_is_order_not_found_even_if_another_clinic_has_it_and_no_trace_of_that_clinic_is_shown()
    {
        var c = await LrSetupAsync();
        var other = await LrSetupAsync("kakuu-02", "架空第二クリニック");
        var (third, _) = await FinalizedLabAsync(other.S, other.M, other.P1, other.E1);
        var onlyThere = await KAsync(third);
        Assert.Equal(N.TextOfBody(3), onlyThere); // この医療機関には2件しかない
        var unknown = N.TextOfBody(77);

        Assert.Equal("order-not-found", await ImportOneAsync(c, "NF-1", R("NF-1", onlyThere, c.N1, c.Today)));
        Assert.Equal("order-not-found", await ImportOneAsync(c, "NF-2", R("NF-2", unknown, c.N1, c.Today)));
        Assert.Null(await ImportOneAsync(other, "NF-1", R("NF-1", onlyThere, other.N1, other.Today), third, other.P1)); // 対照：番号のある医療機関では結び付く

        var preview = await c.S.Clerk.GetAsync($"{Reports}/{await ReportIdAsync(c, "NF-1")}/link-preview?patientId={c.P1}");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var raw = await preview.Content.ReadAsStringAsync(Ct);
        foreach (var secret in new[] { third, other.P1, other.S.Tenant.Id.ToString() }) Assert.DoesNotContain(secret, raw, StringComparison.OrdinalIgnoreCase);
    }

    // ---------- 患者の取り違え ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-602-1")]
    [Trait("Hazard", "HZ-001")]
    public async Task SC6_an_order_number_with_another_patients_number_is_never_linked_to_either_of_them()
    {
        var c = await LrSetupAsync();
        // 番号は P1 の指示、患者番号と本人の情報は P2（同じカナ）。逆も。患者番号がないときも結び付けない
        Assert.Equal("patient-order-mismatch", await ImportOneAsync(c, "PM-1", R("PM-1", await KAsync(c.O1), c.N2, c.Today, person: 2)));
        Assert.Equal("patient-order-mismatch", await ImportOneAsync(c, "PM-2", R("PM-2", await KAsync(c.O2), c.N1, c.Today, person: 1)));
        Assert.Equal("patient-number-missing", await ImportOneAsync(c, "PM-3", R("PM-3", await KAsync(c.O1), "", c.Today)));
        Assert.Equal(0, await LiveLinksAsync(c.S.Tenant));
    }

    /// <summary>番号で返った結果だけ、カナも読みの鍵で比べる（4.4.2）。生年月日・性別は今までどおり。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-602-1")]
    public async Task SC6_a_result_returned_with_the_number_is_not_linked_when_only_the_kana_the_birth_date_or_the_sex_differs_or_the_kana_cannot_be_read()
    {
        var c = await LrSetupAsync();
        var k = await KAsync(c.O1);
        Assert.Equal(Mismatch, await ImportOneAsync(c, "KN-1", R("KN-1", k, c.N1, c.Today, kana: OtherKana)));
        Assert.Equal(Mismatch, await ImportOneAsync(c, "KN-2", R("KN-2", k, c.N1, c.Today, kana: "ｶｸｳ ﾀﾛｳ"))); // 読みの鍵が作れない
        Assert.Equal(Mismatch, await ImportOneAsync(c, "KN-3", R("KN-3", k, c.N1, c.Today, birth: "1980-04-03")));
        Assert.Equal(Mismatch, await ImportOneAsync(c, "KN-4", R("KN-4", k, c.N1, c.Today, sex: "F")));
        // 空白の有無だけの違いは同じ読み（手の結び付けと同じ鍵）。漢字の氏名は比べない
        Assert.Null(await ImportOneAsync(c, "KN-5", R("KN-5", k, c.N1, c.Today, kana: "カクウタロウ", name: "架空　別表記"), c.O1, c.P1));
    }

    /// <summary>UUID で返る結果はカナを比べない（今のまま）。今の実装でも通る回帰。</summary>
    [Fact]
    [Trait("Req", "REQ-602-1")]
    public async Task SC6_a_result_returned_with_the_uuid_is_linked_as_before_even_when_the_kana_differs_or_is_half_width()
    {
        var c = await LrSetupAsync();
        Assert.Null(await ImportOneAsync(c, "UU-1", R("UU-1", c.O1, c.N1, c.Today, kana: OtherKana), c.O1, c.P1));
        Assert.Null(await ImportOneAsync(c, "UU-2", R("UU-2", c.O1, c.N1, c.Today, kana: "ｶｸｳ ﾀﾛｳ"), c.O1, c.P1));
        Assert.Equal(Mismatch, await ImportOneAsync(c, "UU-3", R("UU-3", c.O1, c.N1, c.Today, birth: "1980-04-03")));
        Assert.Equal("patient-order-mismatch", await ImportOneAsync(c, "UU-4", R("UU-4", c.O1, c.N2, c.Today, person: 2)));
        Assert.Equal("order-not-found", await ImportOneAsync(c, "UU-5", R("UU-5", Guid.NewGuid().ToString(), c.N1, c.Today)));
    }

    /// <summary>
    /// 2つの医療機関で、指示の番号も患者番号も同じ組を作り、第一宛てのファイルを第二で取り込む。1つでも違えば結び付かない。
    /// 5つがすべて同じなら結び付く：設計メモ 4.4.2 と9節に書かれた残る危険で、ここで振る舞いを固定する（宛先の医療機関は確かめていない）。
    /// </summary>
    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-602-1")]
    [Trait("Req", "REQ-703")]
    [InlineData("birth", false)]
    [InlineData("sex", false)]
    [InlineData("kana", false)]
    [InlineData("nothing", true)]
    public async Task SC6_a_file_addressed_to_another_clinic_with_the_same_order_and_patient_numbers_is_not_linked_if_any_of_birth_sex_or_kana_differs(string differs, bool linked)
    {
        var here = await LrSetupAsync("kakuu-02", "架空第二クリニック");
        var first = await SetUpReceptionAsync();
        var master = await SeedLabMasterAsync(first.Tenant);
        var body = Person(1); // here の P1 と同じ人の情報から、1つだけ変える
        if (differs == "birth") body["birthDate"] = "1955-05-05";
        if (differs == "sex") body["sex"] = "female";
        if (differs == "kana") body["nameKana"] = OtherKana;
        var patient = await RegisterOkAsync(first.Clerk, body);
        var (order, _) = await FinalizedLabAsync(first, master, patient.Id, await CreateOkAsync(first.Clerk, CreateBody(patient.Id, first)));
        Assert.Equal((await KAsync(here.O1), here.N1), (await KAsync(order), patient.Number)); // 前提：番号の組が2つの医療機関で同じ

        var row = R("XC-1", await KAsync(order), patient.Number, here.Today, birth: differs == "birth" ? "1955-05-05" : null, sex: differs == "sex" ? "F" : "M",
            kana: differs == "kana" ? OtherKana : "カクウ　タロウ");
        if (linked) Assert.Null(await ImportOneAsync(here, "XC-1", row, here.O1, here.P1));
        else Assert.Equal(Mismatch, await ImportOneAsync(here, "XC-1", row));
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM orders.lab_report WHERE tenant_id = @t", ("t", first.Tenant.Id))); // 第一には何も入らない
    }

    // ---------- 指示の状態 ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-602-1")]
    public async Task SC6_a_number_of_a_cancelled_order_is_order_cancelled_and_a_specimen_collected_before_the_order_is_not_linked()
    {
        var c = await LrSetupAsync();
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(c.S.Physician, c.O1, c.P1, c.E1, c.V1)).StatusCode);
        Assert.Equal("order-cancelled", await ImportOneAsync(c, "ST-1", R("ST-1", await KAsync(c.O1), c.N1, c.Today)));
        Assert.Equal("collected-before-order", await ImportOneAsync(c, "ST-2", R("ST-2", await KAsync(c.O2), c.N2, c.Today, person: 2, collected: Iso(c.Today, -1))));
    }

    /// <summary>取り込みは、番号から引いた指示の受付もロックして読み直す（4.4.1 の「ロックする指示の洗い出し」）。受付の行を別の接続が持っている間は待ち、その間に決まった状態で照らす。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-602-1")]
    public async Task SC6_an_import_by_number_waits_for_the_encounter_lock_of_the_order()
    {
        var c = await LrSetupAsync();
        var k = await KAsync(c.O1);
        await using var holder = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await holder.OpenAsync(Ct);
        await using var tx = await holder.BeginTransactionAsync(Ct);
        await IsolationDb.ExecAsync(holder, "SELECT 1 FROM reception.encounter_state WHERE encounter_id = @e FOR UPDATE", tx, ("e", Guid.Parse(c.E1)));
        var import = ImportAsync(c.S.Clerk, Batch(R("LK-1", k, c.N1, c.Today)));
        var waiting = false;
        for (var i = 0; i < 400 && !waiting && !import.IsCompleted; i++)
        {
            waiting = await CountAsync("SELECT count(*) FROM pg_stat_activity a WHERE a.datname = current_database() AND @p = ANY(pg_blocking_pids(a.pid))", ("p", holder.ProcessID)) > 0;
            if (!waiting) await Task.Delay(10, Ct);
        }

        await tx.RollbackAsync(Ct);
        Assert.Equal(HttpStatusCode.Created, (await import).Status);
        Assert.True(waiting, "番号で返った結果の取り込みが、指示の受付のロックを待たなかった");
        Assert.Equal(1, await LiveLinksAsync(c.S.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-602-1")]
    public async Task SC6_cancelling_an_order_and_importing_its_result_by_number_at_the_same_time_never_leaves_a_live_result_on_a_cancelled_order()
    {
        var c = await LrSetupAsync();
        for (var i = 0; i < 4; i++)
        {
            var (order, version) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1);
            var k = await KAsync(order);
            var cancel = CancelLabAsync(c.S.Physician, order, c.P1, c.E1, version);
            var import = ImportAsync(c.S.Clerk, Batch(R($"RC-{i}", k, c.N1, c.Today, collected: c.Today)));
            await Task.WhenAll(cancel, import);
            Assert.Equal(HttpStatusCode.Created, (await import).Status);
            var linked = await LiveLinksAsync(c.S.Tenant, await ReportIdAsync(c, $"RC-{i}")) == 1;
            Assert.Equal((linked, linked ? null : "order-cancelled"), ((await cancel).StatusCode == HttpStatusCode.Conflict, await ReasonOfAsync(c, $"RC-{i}")));
        }
    }

    // ---------- 手の結び付けと訂正 ----------

    /// <summary>並べ（7.4）と手の結び付け（7.5）も同じ読み方で、番号が指す指示を「ファイルと同じ」とする。番号がほかの欄の違いを打ち消すことはない。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-602-2")]
    [Trait("Hazard", "HZ-521")]
    public async Task SC6_linking_by_hand_marks_the_order_of_the_number_as_the_same_and_still_asks_a_reason_for_another_order_or_a_different_kana()
    {
        var c = await LrSetupAsync();
        var (second, _) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1);
        async Task<JsonNode> PreviewAsync(string report)
        {
            var response = await c.S.Clerk.GetAsync($"{Reports}/{report}/link-preview?patientId={c.P1}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await JsonOf(response))!;
        }

        (bool, bool) MarksOf(JsonNode preview, string order)
        {
            var row = preview["orders"]!.AsArray().Single(o => (string)o!["labOrderId"]! == order)!;
            return ((bool)row["matchesFileOrderRef"]!, (bool)row["orderRefDiffers"]!);
        }

        // 患者番号がなくて手に回った結果：ほかに違う欄はない
        Assert.Equal("patient-number-missing", await ImportOneAsync(c, "MN-1", R("MN-1", await KAsync(c.O1), "", c.Today)));
        var plain = await ReportIdAsync(c, "MN-1");
        var preview = await PreviewAsync(plain);
        Assert.Equal(((true, false), (false, true)), (MarksOf(preview, c.O1), MarksOf(preview, second)));
        await AssertProblemAsync(await LinkOrderAsync(c, plain, c.P1, second), HttpStatusCode.BadRequest, "link-reason-required");
        await AssertProblemAsync(await LinkNoOrderAsync(c, plain, c.P1), HttpStatusCode.BadRequest, "link-reason-required");
        Assert.Equal(0, await LiveLinksAsync(c.S.Tenant, plain));
        AssertSuccess(await LinkOrderAsync(c, plain, c.P1, c.O1)); // 番号の指示なら理由は要らない

        // カナの違う結果：番号は同じでも、カナの違いの印と理由が要る
        Assert.Equal(Mismatch, await ImportOneAsync(c, "MN-2", R("MN-2", await KAsync(c.O1), c.N1, c.Today, kana: OtherKana)));
        var kana = await ReportIdAsync(c, "MN-2");
        preview = await PreviewAsync(kana);
        Assert.Equal((true, false), MarksOf(preview, c.O1));
        Assert.True((bool)preview["differences"]!["kana"]!);
        await AssertProblemAsync(await LinkOrderAsync(c, kana, c.P1, c.O1), HttpStatusCode.BadRequest, "link-reason-required");
        // 別の患者を選んで、番号の指示に結び付けることはできない
        await AssertProblemAsync(await LinkOrderAsync(c, kana, c.P2, c.O1, reason: "架空の理由"), HttpStatusCode.Conflict, "lab-result-context-mismatch");
        Assert.Equal(0, await LiveLinksAsync(c.S.Tenant, kana));
        AssertSuccess(await LinkOrderAsync(c, kana, c.P1, c.O1, reason: "検査会社の誤記と確かめた（試験）"));
    }

    /// <summary>訂正のファイルは、届いた文字のまま比べる（4.4.1 の「替えないもの」）。書き方が変われば、同じ指示でも拒む。</summary>
    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-601-3")]
    public async Task SC6_a_correction_with_the_same_number_is_accepted_and_one_that_switches_between_the_uuid_and_the_number_is_refused_as_a_whole()
    {
        var c = await LrSetupAsync();
        var k = await KAsync(c.O1);
        Assert.Null(await ImportOneAsync(c, "CR-N", R("CR-N", k, c.N1, c.Today), c.O1, c.P1));
        Assert.Null(await ImportOneAsync(c, "CR-U", R("CR-U", c.O1, c.N1, c.Today), c.O1, c.P1));
        AssertCreated(await ImportAsync(c.S.Clerk, Batch(R("CR-N", k, c.N1, c.Today, value: "7.60"))));
        Assert.Equal(2, await CountAsync("SELECT max(version_number) FROM orders.lab_result x JOIN orders.lab_report r ON r.id = x.report_id WHERE r.accession_no = 'CR-N'"));

        var before = await RowsAsync(c.S.Tenant);
        foreach (var (accession, orderRef) in new[] { ("CR-N", c.O1), ("CR-U", k) })
        {
            var refused = await ImportAsync(c.S.Clerk, Batch(R("CR-NEW", "", c.N1, c.Today), R(accession, orderRef, c.N1, c.Today, value: "8.10")));
            Assert.Equal("report-identity-changed", CodeOf(refused));
            Assert.Equal(before, await RowsAsync(c.S.Tenant));
        }
    }

    private static void AssertCreated(ImportResult result) => Assert.Equal(HttpStatusCode.Created, result.Status);
}
