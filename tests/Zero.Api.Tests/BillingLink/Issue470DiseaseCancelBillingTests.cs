using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 病名の取消（#470、リスクA。REQ-406 の13〜15）の会計連携側の受入試験。実装より先に qa が書いた。
/// 設計は docs/specs/diseases.md 15.7、ADR-0048 の決定4（ADR-0041 の決定3 を病名に広げる）、15.12 の DZ-40・DZ-42。危険事象：HZ-127・HZ-138・HZ-156・HZ-306。
/// 設計メモが決めていなくて推測した点：
/// E1 中途データの状態（GET …/billing-submissions の medicalData）に cancelledDiseaseCount（整数）が並ぶ（15.7 の4。resendRequired と同じ所）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue470DiseaseCancelBillingTests : Issue467Base
{
    private static async Task CancelDiseaseApiAsync(Ready467 r, string diseaseId, string versionId, string? encounterId = null)
    {
        var response = await r.S.Physician.PostAsync($"/api/diseases/{diseaseId}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = encounterId ?? r.EncounterId, ["versionId"] = versionId,
            ["cause"] = "mixup", ["reason"] = "架空の理由：同じ読みの別の患者の受付に付けた",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"病名の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        var json = (await JsonOf(response))!;
        Assert.DoesNotContain(T2dmName, json.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-406-13")]
    [Trait("Req", "REQ-406-15")]
    [Trait("Hazard", "HZ-156")]
    [Trait("Hazard", "HZ-127")]
    public async Task DZ40_REQ406_13_15_cancelling_a_sent_disease_marks_diseases_blocks_the_same_generation_counts_it_and_a_new_generation_drops_it()
    {
        var r = await Ready467Async();
        var md = await SendMdIdAsync(r);
        var (cancelled, cancelledVersion) = r.Diseases[0];
        var kept = r.Diseases[1];
        AssertParts(await ChangedPartsAsync(r.R4), "送った直後");

        await CancelDiseaseApiAsync(r, cancelled, cancelledVersion);

        AssertParts(await ChangedPartsAsync(r.R4), "送った後の病名の取消", "diseases");
        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal(1, (int)medicalData!["cancelledDiseaseCount"]!);
        Assert.DoesNotContain(T2dmName, medicalData.ToJsonString(), StringComparison.Ordinal);

        var sameGeneration = await SendMdAsync(r.R);
        Assert.Equal(HttpStatusCode.Conflict, sameGeneration.StatusCode);
        Assert.Equal("urn:zero:problem:source-changed-since-submission", await ProblemTypeAsync(sameGeneration));

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.R4, md)).StatusCode); // 処方と病名が残るので「送り直すものなし」ではない
        var state = await StateAsync(await ReplaceMdAsync(r.R4, md), HttpStatusCode.OK);
        var g2 = Guid.Parse(SubmissionIdOf(state));
        Assert.Equal(0L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_version_id = @v",
            ("s", g2), ("v", Guid.Parse(cancelledVersion))));
        Assert.Equal(1L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_version_id = @v",
            ("s", g2), ("v", Guid.Parse(kept.VersionId))));
        AssertParts(await ChangedPartsAsync(r.R4), "新しい世代の受理の後");
    }

    [Fact]
    [Trait("Req", "REQ-406-14")]
    [Trait("Hazard", "HZ-138")]
    [Trait("Hazard", "HZ-306")]
    public async Task DZ42a_REQ406_14_when_every_sent_disease_of_a_disease_only_generation_is_cancelled_the_medical_data_can_be_deleted_with_nothing_to_resend()
    {
        var r = await Ready467Async(prescriptions: _ => []);
        var md = await SendMdIdAsync(r);
        foreach (var (d, v) in r.Diseases) await CancelDiseaseApiAsync(r, d, v);

        var deletion = await DeleteMdAsync(r.R4, md);
        Assert.True(deletion.StatusCode == HttpStatusCode.OK, $"送った病名がすべて取消なのに削除が {(int)deletion.StatusCode}: {await deletion.Content.ReadAsStringAsync(Ct)}");
        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal("deleted", DeletionStatusOf(medicalData));
        Assert.False((bool)medicalData!["resendRequired"]!);
        var replace = await ReplaceMdAsync(r.R4, md);
        Assert.Equal(HttpStatusCode.Conflict, replace.StatusCode);
        Assert.Equal("urn:zero:problem:medical-data-empty", await ProblemTypeAsync(replace));
        var cancel = await CancelReceiptVisitAsync(r.R4);
        Assert.DoesNotContain("medical-data", await ProblemTypeAsync(cancel), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-406-14")]
    [Trait("Hazard", "HZ-138")]
    public async Task DZ42c_REQ406_14_when_only_some_sent_diseases_are_cancelled_deletion_still_requires_a_resend()
    {
        var r = await Ready467Async(prescriptions: _ => []);
        var md = await SendMdIdAsync(r);
        var (d, v) = r.Diseases[0];
        await CancelDiseaseApiAsync(r, d, v);

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.R4, md)).StatusCode);
        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.True((bool)medicalData!["resendRequired"]!);
    }

    [Fact]
    [Trait("Req", "REQ-406-14")]
    [Trait("Req", "REQ-406-15")]
    [Trait("Hazard", "HZ-156")]
    public async Task DZ42e_REQ406_15_on_a_settled_encounter_the_api_still_accepts_the_nothing_to_resend_deletion()
    {
        var r = await Ready467Async(prescriptions: _ => []);
        var md = await SendMdIdAsync(r);
        foreach (var (d, v) in r.Diseases) await CancelDiseaseApiAsync(r, d, v);
        await ForceSettledAsync(r);

        var deletion = await DeleteMdAsync(r.R4, md);
        Assert.True(deletion.StatusCode == HttpStatusCode.OK, $"会計済みで削除が {(int)deletion.StatusCode}: {await deletion.Content.ReadAsStringAsync(Ct)}");
    }

    // ---------- DZ-42 (b)：処方と病名をどちらもすべて取消した世代（15.7 の3） ----------

    private static async Task CancelRxApiAsync(Ready467 r, string rx, string version)
    {
        var response = await r.S.Physician.PostAsync($"/api/prescriptions/{rx}/cancel", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(), ["patientId"] = r.PatientId, ["encounterId"] = r.EncounterId, ["versionId"] = version,
            ["cause"] = "mixup", ["reason"] = "架空の理由：別の患者の受付に確定した",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"処方の取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    [Fact]
    [Trait("Req", "REQ-406-14")]
    [Trait("Hazard", "HZ-138")]
    [Trait("Hazard", "HZ-306")]
    [Trait("Hazard", "HZ-156")]
    public async Task DZ42b_REQ406_14_when_every_sent_prescription_and_every_sent_disease_are_cancelled_the_medical_data_can_be_deleted_with_nothing_to_resend()
    {
        var r = await Ready467Async(); // 処方1つと病名2つを送る世代
        var md = await SendMdIdAsync(r);
        Assert.NotEmpty(r.R.Prescriptions);
        foreach (var rx in r.R.Prescriptions) await CancelRxApiAsync(r, rx.PrescriptionId, rx.VersionId);
        foreach (var (d, v) in r.Diseases) await CancelDiseaseApiAsync(r, d, v);
        AssertParts(await ChangedPartsAsync(r.R4), "処方と病名をすべて取消した後", "diseases", "prescriptions");

        var deletion = await DeleteMdAsync(r.R4, md);
        Assert.True(deletion.StatusCode == HttpStatusCode.OK, $"送った処方と病名がすべて取消なのに削除が {(int)deletion.StatusCode}: {await deletion.Content.ReadAsStringAsync(Ct)}");
        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.Equal("deleted", DeletionStatusOf(medicalData));
        Assert.False((bool)medicalData!["resendRequired"]!);
        Assert.Equal(2, (int)medicalData["cancelledDiseaseCount"]!);
        var replace = await ReplaceMdAsync(r.R4, md);
        Assert.Equal(HttpStatusCode.Conflict, replace.StatusCode);
        Assert.Equal("urn:zero:problem:medical-data-empty", await ProblemTypeAsync(replace));
        await FixedAtReceiptOkAsync(r.R4, md, "架空のメモ：レセコンで病名と処方を消した"); // 同じ1つの判定で「送り直すものなし」なので受ける（15.7 の3）
        var cancel = await CancelReceiptVisitAsync(r.R4);
        Assert.DoesNotContain("medical-data", await ProblemTypeAsync(cancel), StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "REQ-406-14")]
    [Trait("Hazard", "HZ-138")]
    public async Task DZ42b_REQ406_14_when_every_prescription_is_cancelled_but_a_sent_disease_remains_deletion_still_requires_a_resend()
    {
        // 境目：処方はすべて取消でも、送った病名が1つ残れば「送り直すものなし」でない（取消の前の「病名の明細が0件」の条件を置き換えた後も、残る病名は送り直す）
        var r = await Ready467Async();
        var md = await SendMdIdAsync(r);
        foreach (var rx in r.R.Prescriptions) await CancelRxApiAsync(r, rx.PrescriptionId, rx.VersionId);
        var (d, v) = r.Diseases[0];
        await CancelDiseaseApiAsync(r, d, v);

        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(r.R4, md)).StatusCode);
        var medicalData = await ScreenMdStateAsync(r.S.Clerk, r.EncounterId);
        Assert.True((bool)medicalData!["resendRequired"]!);
        Assert.Equal(1, (int)medicalData["cancelledDiseaseCount"]!);
        var fixedAtReceipt = await FixedAtReceiptAsync(r.R4, md);
        Assert.Equal(HttpStatusCode.Conflict, fixedAtReceipt.StatusCode);
        Assert.Equal("urn:zero:problem:resend-required", await ProblemTypeAsync(fixedAtReceipt));
    }

    // ---------- DZ-41：取消と中途データの送信が同時（15.2 の受付のロック、REQ-406 の13） ----------

    /// <summary>
    /// 送った世代の明細と印を照らす：取消した病名の版が送った明細にあれば印 diseases が付き、なければ送った明細に取消した版がない（どちらの順でも、印のないまま
    /// 取消した病名の版が送られた状態にならない）。
    /// </summary>
    private async Task AssertNoUnmarkedCancelledVersionAsync(Ready467 r, string submissionId, string cancelledVersion, string label)
    {
        var sent = await AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_version_id = @v",
            ("s", Guid.Parse(submissionId)), ("v", Guid.Parse(cancelledVersion)));
        var parts = await ChangedPartsAsync(r.R4);
        if (sent > 0)
            Assert.True(parts is not null && parts.Contains("diseases"), $"{label}：取消した病名の版が送られたのに印 diseases がない（印：{(parts is null ? "なし" : string.Join(",", parts))}）");
        else
            Assert.True(parts is null || !parts.Contains("diseases"), $"{label}：取消した病名の版を送っていないのに印 diseases が付いた");
        Assert.Equal(1L, await AdminCountAsync("SELECT count(*) FROM orders.disease_cancellation WHERE cancelled_version_id = @v", ("v", Guid.Parse(cancelledVersion))));
    }

    private static async Task<string> SendAcceptedAsync(Ready467 r)
    {
        var state = await StateAsync(await SendMdAsync(r.R), HttpStatusCode.OK);
        Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"中途データの送信が受理にならない：{state.ToJsonString()}");
        return SubmissionIdOf(state);
    }

    [Fact]
    [Trait("Req", "REQ-406-13")]
    [Trait("Hazard", "HZ-127")]
    [Trait("Hazard", "HZ-156")]
    public async Task DZ41_REQ406_13_cancelling_before_sending_sends_no_cancelled_version_and_leaves_no_mark()
    {
        // 決まった順の1つ目：取消が確定してから送る（取消した版は送られず、印も付かない）。送った後に取消す順は DZ40 が確かめる
        var r = await Ready467Async();
        var (d, v) = r.Diseases[0];
        await CancelDiseaseApiAsync(r, d, v);

        var submission = await SendAcceptedAsync(r);

        Assert.Equal(0L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_version_id = @v",
            ("s", Guid.Parse(submission)), ("v", Guid.Parse(v))));
        Assert.Equal(1L, await AdminCountAsync("SELECT count(*) FROM billing_link.submission_disease_item WHERE submission_id = @s AND disease_version_id = @v",
            ("s", Guid.Parse(submission)), ("v", Guid.Parse(r.Diseases[1].VersionId))));
        await AssertNoUnmarkedCancelledVersionAsync(r, submission, v, "取消の後に送った");
    }

    [Fact]
    [Trait("Req", "REQ-406-13")]
    [Trait("Hazard", "HZ-127")]
    [Trait("Hazard", "HZ-156")]
    public async Task DZ41_REQ406_13_a_send_that_runs_while_a_cancellation_is_stopped_before_its_commit_still_leaves_no_unmarked_cancelled_version()
    {
        // 決まった順の2つ目（#761 の臨床安全のレビューの推奨1）：取消を患者の病名の勧告ロック（6.0 の鍵）の手前で止め、その間に送る。
        // 送信が取消の前の状態を読めば取消した版が明細に入り、取消の確定の後の比べで印が付く。送信が受付のロックで待つ実装なら、取消の後の状態を読む。どちらでも成り立つべきこと（15.2）を見る
        var r = await Ready467Async();
        var (d, v) = r.Diseases[0];
        await using var holder = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await holder.OpenAsync(Ct);
        var tx = await holder.BeginTransactionAsync(Ct);
        await using (var hold = new Npgsql.NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('orders.patient-diseases:' || @t || ':' || @p, 0))", holder, tx))
        {
            hold.Parameters.AddWithValue("t", r.S.Tenant.Id.ToString());
            hold.Parameters.AddWithValue("p", r.PatientId);
            await hold.ExecuteScalarAsync(Ct);
        }

        var cancelling = CancelDiseaseApiAsync(r, d, v);
        await Task.Delay(500, Ct);
        Assert.False(cancelling.IsCompleted, "取消が患者の病名の勧告ロックで待たない（6.0 の鍵と違う鍵を使っている）");
        var sending = SendMdAsync(r.R);
        await Task.WhenAny(sending, Task.Delay(3000, Ct));
        await tx.RollbackAsync(Ct); // 止めていた取消を進める
        await cancelling;
        var state = await StateAsync(await sending, HttpStatusCode.OK);
        Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"中途データの送信が受理にならない：{state.ToJsonString()}");

        await AssertNoUnmarkedCancelledVersionAsync(r, SubmissionIdOf(state), v, "取消を止めている間に送った");
    }

    [Theory]
    [Trait("Req", "REQ-406-13")]
    [Trait("Hazard", "HZ-127")]
    [Trait("Hazard", "HZ-156")]
    [InlineData(4711)]
    [InlineData(4712)]
    public async Task DZ41_REQ406_13_a_cancellation_and_a_send_in_parallel_never_leave_a_cancelled_version_sent_without_a_mark(int seed)
    {
        // 取消と中途データの送信を並行に送る（多数回。どちらを先に出すかと、遅らせる時間を種で決める）
        var random = new Random(seed);
        for (var round = 0; round < 6; round++)
        {
            var s = await SetUpReceptionAsync($"kakuu-{seed % 100:D2}{round}", $"架空第{round + 1}並行クリニック");
            var r = await Ready467Async(setup: s);
            var (d, v) = r.Diseases[random.Next(r.Diseases.Count)];
            var cancelFirst = random.Next(2) == 0;
            var delay = random.Next(0, 30);
            var label = $"種 {seed}、{round + 1} 回目、{(cancelFirst ? "取消" : "送信")}を {delay} ミリ秒先に出した";

            Task cancelling;
            Task<HttpResponseMessage> sending;
            if (cancelFirst)
            {
                cancelling = CancelDiseaseApiAsync(r, d, v);
                await Task.Delay(delay, Ct);
                sending = SendMdAsync(r.R);
            }
            else
            {
                sending = SendMdAsync(r.R);
                await Task.Delay(delay, Ct);
                cancelling = CancelDiseaseApiAsync(r, d, v);
            }

            await Task.WhenAll(cancelling, sending);
            var state = await StateAsync(await sending, HttpStatusCode.OK);
            Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"{label}：中途データの送信が受理にならない：{state.ToJsonString()}");
            await AssertNoUnmarkedCancelledVersionAsync(r, SubmissionIdOf(state), v, label);
        }
    }

    private async Task ForceSettledAsync(Ready467 r)
    {
        await using var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand("""
            WITH last AS (SELECT sequence, to_status FROM reception.encounter_status_change WHERE tenant_id = @t AND encounter_id = @e ORDER BY sequence DESC LIMIT 1),
            ins AS (
              INSERT INTO reception.encounter_status_change (id, tenant_id, encounter_id, sequence, from_status, to_status, cause, reason, source_id, changed_at, changed_by)
              SELECT gen_random_uuid(), @t, @e, sequence + 1, to_status, 'settled', 'settlement_confirmed', NULL, gen_random_uuid(), now(), @by FROM last
              RETURNING sequence, changed_at)
            UPDATE reception.encounter_state st SET status = 'settled', last_sequence = ins.sequence, updated_at = ins.changed_at
            FROM ins WHERE st.tenant_id = @t AND st.encounter_id = @e
            """, admin);
        command.Parameters.AddWithValue("t", r.S.Tenant.Id);
        command.Parameters.AddWithValue("e", Guid.Parse(r.EncounterId));
        command.Parameters.AddWithValue("by", r.S.ClerkStaffId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
    }
}
