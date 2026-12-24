using System.Net;
using System.Text.Json.Nodes;
using Npgsql;
using Zero.Api.Tests.Auth;
using FhirResult = Zero.Api.Tests.FhirApi.Issue562ZeroTestBase.FhirResult;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 次回の目安の読み（#561、リスクA）の受入試験：NB-3（何を返すか・要求の形）、NB-4 のうち応答の要素、NB-5（認可・医療機関の分離・監査）。
/// 設計メモ docs/specs/next-visit-follow-up.md 4.1〜4.4。実装前の受入テスト。土台と推測は <see cref="Issue561ZeroTestBase"/>。
/// </summary>
[Trait("Issue", "561")]
[Trait("Status", "Pending")]
public sealed class Issue561GuideReadTests : Issue561ZeroTestBase
{
    private const string GuidesSearched = "fhir.follow_up_requests_searched";
    private const string OrdersSearched = "fhir.service_requests_searched";

    private static Task<FhirResult> SearchAsync(Browser browser, params (string, string)[] parameters) =>
        Issue562ZeroTestBase.FhirAsync(browser, "ServiceRequest", null, parameters);

    // ---------- NB-3：状態の対応 ----------

    [Fact]
    [Trait("Req", "NB-3")]
    [Trait("Hazard", "HZ-202")]
    public async Task NB3_each_state_of_a_guide_becomes_its_own_status_and_only_an_active_one_has_a_target_day()
    {
        var c = await ZeroAsync();
        var p = await PatAsync(c, 1, enroll: false);
        var set = await GuideAtAsync(c, p, -60, 30);
        var withdrawn = await GuideAtAsync(c, p, -50, 30);
        await RemoveGuideOkAsync(c.S.Physician, withdrawn, p.Id, "withdrawn");
        var mixup = await GuideAtAsync(c, p, -40, 30);
        await RemoveGuideOkAsync(c.S.Physician, mixup, p.Id, "mixup");
        var cancelledWithdrawn = await GuideAtAsync(c, p, -30, 30);
        await RemoveGuideOkAsync(c.S.Physician, cancelledWithdrawn, p.Id, "withdrawn");
        await CancelEncounterOkAsync(c.S, cancelledWithdrawn, p.Id);
        var cancelledMixup = await GuideAtAsync(c, p, -20, 30);
        await RemoveGuideOkAsync(c.S.Physician, cancelledMixup, p.Id, "mixup");
        await CancelEncounterOkAsync(c.S, cancelledMixup, p.Id);
        var changed = await GuideAtAsync(c, p, -10, 30);
        await SetDateGuideOkAsync(c.S.Physician, changed, p.Id, c.Day(45)); // 変更：今の版だけを返す
        await VisitAsync(c, p, -5); // 目安のない受付は何も返さない

        var result = await GuidesAsync(c.S.Clerk, p.Id);

        Assert.True(result.Status == 200, $"{result.Status}：{result.Json}");
        Assert.Equal(6, result.Resources.Count);
        foreach (var (encounter, day, status, target) in new (string, int, string, int?)[]
        {
            (set, -60, "active", 30), (withdrawn, -50, "revoked", null), (mixup, -40, "entered-in-error", null),
            (cancelledWithdrawn, -30, "entered-in-error", null), (cancelledMixup, -20, "entered-in-error", null), (changed, -10, "active", 45),
        })
        {
            var guide = result.ById(await GuideIdAsync(encounter));
            Assert.Equal((status, $"Encounter/{encounter}", $"Patient/{p.Id}"), ((string?)guide["status"], (string?)guide["encounter"]!["reference"], (string?)guide["subject"]!["reference"]));
            Assert.Equal(D(c.Day(day)), (string?)guide["authoredOn"]); // 記録した今日でなく、受付の診療日。日付だけ
            Assert.Equal(target is { } t ? D(c.Day(t)) : null, (string?)guide["occurrenceDateTime"]);
            Assert.Equal(target is not null, guide.AsObject().ContainsKey("occurrenceDateTime"));
            Assert.Equal("plan", (string?)guide["intent"]);
            Assert.Equal((GuideSystem, (string?)guide["id"]), ((string?)guide["identifier"]![0]!["system"], (string?)guide["identifier"]![0]!["value"]));
        }
    }

    [Fact]
    [Trait("Req", "NB-3")]
    [Trait("Hazard", "HZ-226")]
    public async Task NB3_guides_and_lab_orders_never_appear_in_the_search_of_the_other()
    {
        var c = await ZeroAsync();
        var m = await SeedLabMasterAsync(c.S.Tenant);
        var p = await PatAsync(c, 1, enroll: false);
        var encounter = await GuideAtAsync(c, p, 0, 30);
        var (order, _) = await FinalizedLabAsync(c.S, m, p.Id, encounter, "same_day");

        Assert.Equal([await GuideIdAsync(encounter)], (await GuidesAsync(c.S.Clerk, p.Id)).Ids);
        Assert.Equal([order], (await SearchAsync(c.S.Clerk, P("patient", p.Id), P("category", LabCategory))).Ids);
        var batch = await Issue562ZeroTestBase.BatchAsync(c.S.Clerk, ("ServiceRequest", GuideParams(p.Id)), ("ServiceRequest", [P("patient", p.Id), P("category", LabCategory)]));
        Assert.Equal([await GuideIdAsync(encounter)], batch[0].Result.Ids); // 同じ束でも混ざらない
        Assert.Equal([order], batch[1].Result.Ids);
    }

    [Fact]
    [Trait("Req", "NB-3")]
    public async Task NB3_authored_searches_by_the_day_of_the_visit_not_by_the_day_the_guide_was_recorded()
    {
        var c = await ZeroAsync();
        var p = await PatAsync(c, 1, enroll: false);
        var old = await GuideIdAsync(await GuideAtAsync(c, p, -60, 30));
        var latest = await GuideIdAsync(await GuideAtAsync(c, p, -10, 30));

        async Task<string[]> Since(int offset)
        {
            var result = await GuidesAsync(c.S.Clerk, p.Id, P("authored", "ge" + D(c.Day(offset))));
            Assert.True(result.Status == 200, $"{result.Status}：{result.Json}");
            return result.Ids;
        }

        Assert.Equal(new[] { old, latest }.Order(StringComparer.Ordinal), await Since(-60));
        Assert.Equal([latest], await Since(-59));
        Assert.Equal([latest], await Since(-10));
        Assert.Empty(await Since(-9)); // どちらも今日記録したが、受付の日で引く
    }

    [Fact]
    [Trait("Req", "NB-3")]
    public async Task NB3_requests_without_one_known_category_or_with_an_occurrence_or_an_upper_bound_are_400_and_a_single_read_is_refused()
    {
        var c = await ZeroAsync();
        var p = await PatAsync(c, 1, enroll: false);
        var other = await PatAsync(c, 2, enroll: false);
        var id = await GuideIdAsync(await GuideAtAsync(c, p, -10, 30));
        var patient = P("patient", p.Id);
        var category = P("category", FollowUpCategory);
        var ge = "ge" + D(c.Day(-30));
        foreach (var (label, parameters) in new (string, (string, string)[])[]
        {
            ("category がない", [patient]),
            ("category が2つ（同じもの）", [patient, category, category]),
            ("category が2つ（LAB と FOLLOWUP）", [patient, category, P("category", LabCategory)]),
            ("知らない category", [patient, P("category", "http://terminology.hl7.org/CodeSystem/v2-0276|ROUTINE")]),
            ("別の体系の FOLLOWUP", [patient, P("category", "http://terminology.hl7.org/CodeSystem/v2-0074|FOLLOWUP")]),
            ("別の体系の LAB", [patient, P("category", "http://terminology.hl7.org/CodeSystem/v2-0276|LAB")]),
            ("体系のない FOLLOWUP", [patient, P("category", "FOLLOWUP")]),
            ("コンマでつないだ category", [patient, P("category", $"{LabCategory},{FollowUpCategory}")]),
            ("patient がない", [category]),
            ("patient が2つ", [patient, P("patient", other.Id), category]),
            ("occurrence", [patient, category, P("occurrence", ge)]),
            ("authored と occurrence", [patient, category, P("authored", ge), P("occurrence", ge)]),
            ("authored の上限 le", [patient, category, P("authored", "le" + D(c.Today))]),
            ("authored の上限 lt", [patient, category, P("authored", "lt" + D(c.Today))]),
            ("authored の下限と上限", [patient, category, P("authored", ge), P("authored", "le" + D(c.Today))]),
            ("知らない引数", [patient, category, P("code", "x")]),
        })
        {
            var result = await SearchAsync(c.S.Clerk, parameters);
            Assert.True(result.Status == 400, $"{label}：{result.Status}（400 でない）");
            Assert.DoesNotContain(id, result.Json, StringComparison.Ordinal);
        }

        Assert.Equal([id], (await GuidesAsync(c.S.Clerk, p.Id, P("authored", ge))).Ids); // 対照
        var single = await Issue562ZeroTestBase.FhirAsync(c.S.Clerk, "ServiceRequest", id);
        Assert.InRange(single.Status, 400, 499);
        Assert.DoesNotContain(p.Id, single.Json, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "NB-3")]
    [Trait("Req", "NB-5")]
    public async Task NB3_500_guides_are_returned_and_the_501st_makes_the_search_422_with_a_failed_audit_of_its_own_kind()
    {
        var c = await ZeroAsync();
        var p = await PatAsync(c, 1, enroll: false);
        var other = await PatAsync(c, 2, enroll: false);
        await GuideAtAsync(c, other, -10, 30);
        var encounter = await GuideAtAsync(c, p, -10, 30);
        await CopyGuidesAsync(encounter, 499);
        var full = await GuidesAsync(c.S.Clerk, p.Id);
        Assert.True(full.Status == 200, $"500件：{full.Status}");
        Assert.Equal(500, full.Resources.Count);
        Assert.All(full.Resources, r => Assert.Equal("active", (string?)r["status"]));

        await CopyGuidesAsync(encounter, 1);
        var over = await GuidesAsync(c.S.Clerk, p.Id);
        Assert.Equal((422, "too-costly"), (over.Status, over.IssueCode));
        Assert.Empty(over.Resources); // 一部だけを「全部」に見せない
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, GuidesSearched, p.Id, "failed"));
        Assert.Single((await GuidesAsync(c.S.Clerk, other.Id)).Resources); // 別の患者の検索は影響を受けない
    }

    /// <summary>受付と目安の行を写して、同じ患者の目安を count 件足す（件数の上限の試験。業務の道では時間がかかるため。追記だけの表も書くので、この接続だけトリガーを止める）。</summary>
    private async Task CopyGuidesAsync(string encounter, int count)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        async Task Exec(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            if (sql.Contains("@e", StringComparison.Ordinal)) command.Parameters.AddWithValue("e", Guid.Parse(encounter));
            if (sql.Contains("@n", StringComparison.Ordinal)) command.Parameters.AddWithValue("n", count);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await Exec("SET LOCAL session_replication_role = replica");
        await Exec("CREATE TEMP TABLE copied ON COMMIT DROP AS SELECT gen_random_uuid() AS eid, gen_random_uuid() AS gid FROM generate_series(1, @n)");
        foreach (var (table, where, change) in new[]
        {
            ("reception.encounter", "x.id = @e", "'id', k.eid, 'create_request_id', gen_random_uuid()"),
            ("reception.encounter_status_change", "x.encounter_id = @e", "'id', gen_random_uuid(), 'encounter_id', k.eid"),
            ("reception.encounter_state", "x.encounter_id = @e", "'encounter_id', k.eid"),
            ("orders.next_visit_guide", "x.encounter_id = @e", "'id', k.gid, 'encounter_id', k.eid"),
            ("orders.next_visit_guide_version", "x.guide_id = (SELECT id FROM orders.next_visit_guide WHERE encounter_id = @e)", "'id', gen_random_uuid(), 'guide_id', k.gid, 'request_id', gen_random_uuid()"),
        })
        {
            await Exec($"INSERT INTO {table} SELECT r.* FROM {table} x, copied k, LATERAL jsonb_populate_record(NULL::{table}, to_jsonb(x) || jsonb_build_object({change})) r WHERE {where}");
        }

        await tx.CommitAsync(Ct);
    }

    // ---------- NB-4：応答の要素 ----------

    private static readonly string[] GuidePaths =
    [
        "authoredOn", "category.coding.code", "category.coding.system", "encounter.reference", "id", "identifier.system", "identifier.value",
        "intent", "occurrenceDateTime", "resourceType", "status", "subject.reference",
    ];

    private static IEnumerable<string> LeafPaths(JsonNode? node, string prefix = "") => node switch
    {
        JsonObject o => o.SelectMany(p => LeafPaths(p.Value, prefix.Length == 0 ? p.Key : $"{prefix}.{p.Key}")),
        JsonArray a => a.SelectMany(x => LeafPaths(x, prefix)),
        _ => [prefix],
    };

    [Fact]
    [Trait("Req", "NB-4")]
    [Trait("Req", "REQ-813")]
    public async Task NB4_the_json_elements_of_a_guide_are_exactly_the_listed_paths_including_nested_ones()
    {
        var c = await ZeroAsync();
        var p = await PatAsync(c, 1, enroll: false);
        var weeks = await VisitAsync(c, p, -20);
        await SetGuideOkAsync(c.S.Physician, weeks, p.Id, "weeks", intervalCount: 4, memo: "架空のメモ：次回は栄養指導");
        var withdrawn = await GuideAtAsync(c, p, -10, 30, memo: "架空のメモ：経過良好");
        await RemoveGuideOkAsync(c.S.Physician, withdrawn, p.Id, "withdrawn", "架空の理由：転院");

        var result = await GuidesAsync(c.S.Clerk, p.Id);

        Assert.Equal(2, result.Resources.Count);
        Assert.Equal(GuidePaths, LeafPaths(result.ById(await GuideIdAsync(weeks))).Order(StringComparer.Ordinal)); // 値の数も1つずつ
        Assert.Equal(GuidePaths.Except(["occurrenceDateTime"]), LeafPaths(result.ById(await GuideIdAsync(withdrawn))).Order(StringComparer.Ordinal));
    }

    // ---------- NB-5：認可・分離・監査 ----------

    [Fact]
    [Trait("Req", "NB-5")]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-302")]
    public async Task NB5_guides_of_another_tenant_are_never_returned_and_look_like_an_unknown_patient()
    {
        SyncClock();
        var (bs, bToday) = await NvAsync("kakuu-02", "架空第二クリニック");
        var bp = await PatientAsync(bs, 0);
        var be = await EncounterAtAsync(bs, bp, 0);
        await SetDateGuideOkAsync(bs.Physician, be, bp, bToday.AddDays(30));
        var bGuide = await GuideIdAsync(be);
        var a = await ZeroAsync();
        var ap = await PatAsync(a, 1, enroll: false);
        var aGuide = await GuideIdAsync(await GuideAtAsync(a, ap, -10, 30));
        Assert.Equal([bGuide], (await GuidesAsync(bs.Clerk, bp)).Ids); // 対照：B の職員には見える
        var bAudit = await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action LIKE 'fhir.%'", ("t", bs.Tenant.Id));

        var foreign = await GuidesAsync(a.S.Clerk, bp);
        var unknown = await GuidesAsync(a.S.Clerk, Guid.NewGuid().ToString());
        var batch = await Issue562ZeroTestBase.BatchAsync(a.S.Clerk, ("ServiceRequest", GuideParams(bp)), ("ServiceRequest", GuideParams(ap.Id)));

        foreach (var result in new[] { foreign, unknown, batch[0].Result })
        {
            Assert.True(result.Status == 200 && result.Resources.Count == 0, $"{result.Status}：{result.Json}");
            foreach (var id in new[] { bp, be, bGuide }) Assert.DoesNotContain(id, result.Json, StringComparison.Ordinal);
        }

        Assert.Equal([aGuide], batch[1].Result.Ids);
        Assert.False(await AuditRowsContainAsync(a.S.Tenant, bp), "A の監査に B の患者が出ている");
        Assert.Equal(bAudit, await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action LIKE 'fhir.%'", ("t", bs.Tenant.Id)));
    }

    private Task<long> DenialRowsAsync(Zc c) => CountAsync("SELECT count(*) FROM access.authorization_denial WHERE tenant_id = @t", ("t", c.S.Tenant.Id));

    [Fact]
    [Trait("Req", "NB-5")]
    [Trait("Req", "REQ-704")]
    public async Task NB5_a_client_without_the_search_scope_and_staff_without_the_operation_get_403_with_a_denied_audit_of_the_guide_search()
    {
        var c = await ZeroAsync();
        var p = await PatAsync(c, 1, enroll: false);
        var id = await GuideIdAsync(await GuideAtAsync(c, p, -10, 30));
        var before = await DenialRowsAsync(c);
        var denied = 0;
        foreach (var (label, read) in new (string, Func<Task<FhirResult>>)[]
        {
            ("範囲のないクライアント", () => Issue562ZeroTestBase.LimitedAsync(c.S.Clerk, ["system/Patient.rs", "system/Encounter.s", "system/Appointment.s"], "ServiceRequest", GuideParams(p.Id))),
            ("1件の読みの範囲だけのクライアント", () => Issue562ZeroTestBase.LimitedAsync(c.S.Clerk, ["system/ServiceRequest.r"], "ServiceRequest", GuideParams(p.Id))),
            ("操作のない職員（管理者）", () => GuidesAsync(c.Admin, p.Id)),
        })
        {
            var result = await read();
            Assert.True(result.Status == 403, $"{label}：{result.Status}（403 でない）");
            Assert.DoesNotContain(id, result.Json, StringComparison.Ordinal);
            denied++;
            Assert.True(await DenialRowsAsync(c) == before + denied, $"{label}：拒否の記録が1件増えていない");
            Assert.True(await CountAuditAsync(c.S.Tenant, GuidesSearched, p.Id, "denied") == denied, $"{label}：目安の検索の拒否として残っていない");
        }

        Assert.Equal(0, await CountAuditAsync(c.S.Tenant, OrdersSearched, null)); // 検査の指示を読んだとは残らない
        Assert.Equal(200, (await Issue562ZeroTestBase.LimitedAsync(c.S.Clerk, ["system/ServiceRequest.s"], "ServiceRequest", GuideParams(p.Id))).Status); // 対照
    }

    /// <summary>
    /// 拒否の種類は、ほかの引数の誤りに左右されない（4.4。設計のレビューのセキュリティ R7）。範囲の拒否は引数の確かめ（400）より先なので、どれも 403。
    /// category がちょうど1つで FOLLOWUP と読めたときだけ目安の検索、ほかは検査の指示の検索として残る。
    /// </summary>
    [Fact]
    [Trait("Req", "NB-5")]
    [Trait("Req", "REQ-704")]
    public async Task NB5_a_denied_guide_search_is_recorded_as_such_even_when_its_other_parameters_are_wrong()
    {
        var c = await ZeroAsync();
        var p = await PatAsync(c, 1, enroll: false);
        var category = P("category", FollowUpCategory);
        var patient = P("patient", p.Id);
        foreach (var (label, action, parameters) in new (string, string, (string, string)[])[]
        {
            ("patient がない", GuidesSearched, [category]),
            ("patient の形が違う", GuidesSearched, [P("patient", "not-a-patient"), category]),
            ("patient が2つ", GuidesSearched, [patient, patient, category]),
            ("知らない引数が先にある", GuidesSearched, [P("code", "x"), patient, category]),
            ("occurrence", GuidesSearched, [patient, P("occurrence", "ge" + D(c.Today)), category]),
            ("authored の上限", GuidesSearched, [patient, category, P("authored", "le" + D(c.Today))]),
            ("category がない", OrdersSearched, [patient]),
            ("知らない category", OrdersSearched, [patient, P("category", "http://terminology.hl7.org/CodeSystem/v2-0276|ROUTINE")]),
            ("LAB", OrdersSearched, [patient, P("category", LabCategory)]),
            ("category が2つ", OrdersSearched, [patient, category, P("category", LabCategory)]),
        })
        {
            var (guides, orders) = (await CountAuditAsync(c.S.Tenant, GuidesSearched, null, "denied"), await CountAuditAsync(c.S.Tenant, OrdersSearched, null, "denied"));
            var result = await Issue562ZeroTestBase.LimitedAsync(c.S.Clerk, ["system/Patient.rs"], "ServiceRequest", parameters);
            Assert.True(result.Status == 403, $"{label}：{result.Status}（403 でない）");
            var added = (await CountAuditAsync(c.S.Tenant, GuidesSearched, null, "denied") - guides, await CountAuditAsync(c.S.Tenant, OrdersSearched, null, "denied") - orders);
            Assert.True(added == (action == GuidesSearched ? (1, 0) : (0, 1)), $"{label}：拒否の記録の増え方が（目安 {added.Item1}、検査の指示 {added.Item2}）");
        }
    }

    [Fact]
    [Trait("Req", "NB-5")]
    [Trait("Req", "REQ-704")]
    public async Task NB5_every_guide_search_leaves_one_audit_of_its_own_kind_with_the_patient_even_when_nothing_is_found()
    {
        var c = await ZeroAsync();
        var p = await PatAsync(c, 1, enroll: false);
        var none = await PatAsync(c, 2, enroll: false);
        await GuideAtAsync(c, p, -10, 30);

        await GuidesAsync(c.S.Clerk, p.Id);
        await GuidesAsync(c.S.Clerk, none.Id); // 0件
        await Issue562ZeroTestBase.BatchAsync(c.S.Clerk, ("ServiceRequest", GuideParams(p.Id)), ("ServiceRequest", [P("patient", p.Id), P("category", LabCategory)]));

        Assert.Equal(2, await CountAuditAsync(c.S.Tenant, GuidesSearched, p.Id, "succeeded"));
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, GuidesSearched, none.Id, "succeeded"));
        Assert.Equal(1, await CountAuditAsync(c.S.Tenant, OrdersSearched, null)); // 束の中の検査の検索だけ
    }
}
