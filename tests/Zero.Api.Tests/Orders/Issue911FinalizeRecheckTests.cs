using System.Net;
using System.Text.Json.Nodes;
using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 確定で、保存のときの complete だけでなく、今読んだ行に <c>MasterIndex.IsComplete</c> を当て直すこと（#911、prescription-slips.md 3.4・7.6）。
/// 実装者（開発担当）が足した試験（PR #945 のコードレビュー M2・臨床安全 M1）。
/// <c>content_complete = true</c> のまま、投与総量の要る行に投与総量がない下書きは、#911 の移行の前に保存した下書きと、
/// 書き出しの取り込み（投与総量だけが欠ける中身は complete の食い違いを許す。OrdersPortability）で DB に入りうる。
/// 新しい実装の API の保存では作れないので、所有者の接続で入れる（受入試験の InsertLegacyInsulinVersionAsync と同じ道）。
/// 行は今の版のインスリンを指すので、確定の手順4の <c>content.Complete</c> も手順5の「今の版で使えるか」も通り、止めるのは当て直しだけになる。
/// 架空のデータだけを使う。
/// </summary>
[Trait("Issue", "911")]
public sealed class Issue911FinalizeRecheckTests : Issue911TotalQuantityTestBase
{
    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Req", "REQ-404-1")]
    [Trait("Hazard", "HZ-114")]
    [Trait("Hazard", "HZ-563")]
    [InlineData(true, "not-entered")]             // 今の版に投与総量の単位がある：医師が入れていない
    [InlineData(false, "master-update-required")] // 今の版に投与総量の単位がない：マスタの更新が要る
    public async Task PS16_a_draft_saved_complete_before_911_whose_current_insulin_line_has_no_total_is_400_on_finalize_and_no_version_is_made(bool withTotalUnits, string cause)
    {
        var (s, m, p, e) = await OneTotalEncounterAsync(withTotalUnits);
        var rx = await InsertCompleteDraftWithoutTotalAsync(s, m, p, e);
        Assert.True(await DraftContentCompleteAsync(rx), "前提：下書きの中身は complete = true");

        var response = await FinalizeRxAsync(s.Physician, rx.ToString(), p, e, 1);

        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync(Ct));
        var body = (await JsonOf(response))!;
        Assert.Equal("urn:zero:problem:prescription-incomplete", (string?)body["type"]);
        Assert.Equal(1, (int?)Assert.Single(body["lines"]!.AsArray()));
        var problem = Assert.Single(body["lineProblems"]!.AsArray())!;
        Assert.Equal(1, (int?)problem["lineNo"]);
        Assert.Contains("total-quantity-missing", problem["reasons"]!.AsArray().Select(r => (string?)r));
        Assert.DoesNotContain("incomplete", problem["reasons"]!.AsArray().Select(r => (string?)r)); // 量・用法は揃っている。欠けは投与総量だけ
        Assert.Equal(cause, (string?)problem["totalQuantityCause"]);

        // 版は増えず、下書きは確定されないまま（revision も変わらない）
        Assert.Equal(0, await CountRxVersionsAsync(s.Tenant));
        var draft = (await ListRxOkAsync(s.Physician, e))["myDrafts"]!.AsArray().Single(d => (string?)d!["prescriptionId"] == rx.ToString())!;
        Assert.Equal(1, (int)draft["revision"]!);
        Assert.Empty((await ListRxOkAsync(s.Physician, e))["finalized"]!.AsArray());
    }

    private async Task<bool> DraftContentCompleteAsync(Guid rx) =>
        (bool)(await ScalarAdminAsync("SELECT c.complete FROM orders.prescription_draft d JOIN orders.prescription_content c ON c.id = d.content_id WHERE d.prescription_id = @rx", ("rx", rx)))!;

    /// <summary>
    /// 今の版のインスリン（時点ごとの量 朝6・昼4・夕8単位、毎食直前、28日）の行を持ち、投与総量がなく、中身が complete = true の下書き（版1、revision 1）を、
    /// 所有者の接続で入れる。書き手は準備の医師。
    /// </summary>
    private async Task<Guid> InsertCompleteDraftWithoutTotalAsync(Setup s, MasterIds current, string patientId, string encounterId)
    {
        var (rx, content) = (Guid.NewGuid(), Guid.NewGuid());
        await using var connection = new NpgsqlConnection(Root.Database.OwnerConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", s.Tenant.Id.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        await using var insert = new NpgsqlCommand("""
            INSERT INTO orders.prescription (id, tenant_id, patient_id, encounter_id, author, create_request_id)
            VALUES (@rx, @t, @p, @e, @a, gen_random_uuid());
            INSERT INTO orders.prescription_content (id, tenant_id, prescription_id, patient_id, dispensing, complete, created_by)
            VALUES (@c, @t, @rx, @p, 'outside', true, @a);
            INSERT INTO orders.prescription_line (tenant_id, content_id, content_complete, line_no, drug_release_id, drug_code, drug_name,
                dose_mode, dose_amount, dose_unit, dose_substance, dose_unit_decimals, dose_per, usage_release_id, usage_code, duration_kind, duration_value, note)
            VALUES (@t, @c, true, 1, @dr, @drug, @name, 'per_timing', NULL, 'unit', 'product', 0, 'once', @ur, @usage, 'days', 28, '');
            INSERT INTO orders.prescription_line_timing_dose (tenant_id, content_id, line_no, line_dose_mode, unit_decimals, timing, amount)
            VALUES (@t, @c, 1, 'per_timing', 0, 'morning', 6), (@t, @c, 1, 'per_timing', 0, 'noon', 4), (@t, @c, 1, 'per_timing', 0, 'evening', 8);
            INSERT INTO orders.prescription_draft (tenant_id, prescription_id, version_number, patient_id, author, content_id, revision, last_drafted_at)
            VALUES (@t, @rx, 1, @p, @a, @c, 1, now());
            """, connection, tx);
        foreach (var (name, value) in new (string, object)[]
                 {
                     ("rx", rx), ("t", s.Tenant.Id), ("p", Guid.Parse(patientId)), ("e", Guid.Parse(encounterId)), ("a", s.PhysicianStaff.StaffId),
                     ("c", content), ("dr", current.DrugRelease), ("drug", Insulin), ("name", InsulinName), ("ur", current.UsageRelease), ("usage", BeforeMeals),
                 })
        {
            insert.Parameters.AddWithValue(name, value);
        }

        await insert.ExecuteNonQueryAsync(Ct);
        await tx.CommitAsync(Ct);
        return rx;
    }
}
