using System.Net;
using System.Text.Json.Nodes;
using Npgsql;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #611（INS-2）の防御の試験：医療機関の分離（REQ-703、NFR-015）、ログ・監査に患者情報を出さない（REQ-704 の2、NFR-016）、DB の守り（追記だけ・形の検査）、
/// 操作の順番を乱数（種を固定）で入れ替えても成り立つべきこと（design-and-verification.md の 3.5）。
/// 実装の PR で Status=Pending を外す。API の形は <see cref="Issue611Base"/> の推測を参照。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "611")]
public sealed class Issue611SafetyTests : Issue611Base
{
    private static readonly string[] Tables = ["insurance_combination_link", "insurance_combination_member"];

    // ======================= 医療機関の分離 =======================

    [Fact]
    [Trait("Req", "REQ-703")]
    [Trait("Req2", "NFR-015-1")]
    public async Task Issue611_REQ703_another_clinic_cannot_read_write_or_see_in_the_review_list_this_clinics_combination_links()
    {
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var pa = await LinkedPatientAsync(a, 1, "ZQ7731X");
        var medicalA = await RecordInsuranceAsync(a.Clerk, pa.Id, Medical());
        await LinkOkAsync(a.Clerk, pa.Id, CombinationNumber, medicalA);
        await CorrectAsync(a.Clerk, pa.Id, medicalA, Medical(number: "5678")); // A には確かめ待ちがある
        var beforeA = await CombinationCountsAsync(a.Tenant);
        var beforeB = await CombinationCountsAsync(b.Tenant);

        // B の医事職員が、A の患者のパスで読む・書く（A の件・版を指す）。存在しない患者と同じ 404 で、何も書かれない
        var read = await b.Clerk.GetAsync(LinkPath(pa.Id));
        var write = await PostLinkAsync(b.Clerk, pa.Id, Combination(pa.Id, OtherCombinationNumber, Member(0, medicalA.InsuranceId, medicalA.VersionId)));
        var ghost = await PostLinkAsync(b.Clerk, Guid.NewGuid().ToString(), Combination(Guid.NewGuid().ToString(), OtherCombinationNumber, Member(0, medicalA.InsuranceId, medicalA.VersionId)));

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, write.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, ghost.StatusCode);
        Assert.Equal(await ghost.Content.ReadAsStringAsync(Ct), await write.Content.ReadAsStringAsync(Ct)); // 本文も同じ（A の患者の実在が分からない）
        Assert.Equal(beforeA, await CombinationCountsAsync(a.Tenant));
        Assert.Equal(beforeB, await CombinationCountsAsync(b.Tenant));

        // B の一覧に A の保険・患者が出ない。B の中身は空
        var reviewsB = await ReviewsAsync(b.Clerk);
        Assert.DoesNotContain(reviewsB.OfType<JsonObject>(), r => (string?)r["patientId"] == pa.Id || (string?)r["insuranceId"] == medicalA.InsuranceId);
        // A の一覧には変わらず出る
        Assert.Equal("link-stale", ReasonFor(await ReviewsAsync(a.Clerk), medicalA.InsuranceId));
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task Issue611_REQ703_a_clinic_cannot_link_its_own_patient_to_the_insurance_version_of_another_clinic()
    {
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var pa = await LinkedPatientAsync(a, 1, "ZQ7731X");
        var pb = await LinkedPatientAsync(b, 1, "ZQ7731X");
        var medicalA = await RecordInsuranceAsync(a.Clerk, pa.Id, Medical());
        var medicalB = await RecordInsuranceAsync(b.Clerk, pb.Id, Medical());

        var r = await PostLinkAsync(b.Clerk, pb.Id, Combination(pb.Id, CombinationNumber, Member(0, medicalA.InsuranceId, medicalA.VersionId)));
        var mixed = await PostLinkAsync(b.Clerk, pb.Id, Combination(pb.Id, CombinationNumber, Member(0, medicalB.InsuranceId, medicalA.VersionId)));

        Assert.Contains(r.StatusCode, Refusals);
        Assert.Contains(mixed.StatusCode, Refusals);
        await AssertCountsAsync(a.Tenant, 0, 0);
        await AssertCountsAsync(b.Tenant, 0, 0);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task Issue611_REQ703_the_database_hides_the_rows_of_another_clinic_from_the_application_role()
    {
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var pa = await LinkedPatientAsync(a, 1, "ZQ7731X");
        var medicalA = await RecordInsuranceAsync(a.Clerk, pa.Id, Medical());
        await LinkOkAsync(a.Clerk, pa.Id, CombinationNumber, medicalA);

        foreach (var table in Tables)
        {
            Assert.True(await AdminScalarAsync<bool>("SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = @t::regclass", ("t", $"billing_link.{table}")), $"{table} の行単位のセキュリティ");
            Assert.True(await AdminScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'billing_link' AND table_name = @n AND column_name = 'tenant_id' AND is_nullable = 'NO')", ("n", table)), $"{table} の tenant_id");
            Assert.Equal(1L, await SeenByAppRoleAsync(a.Tenant.Id, table));
            Assert.Equal(0L, await SeenByAppRoleAsync(b.Tenant.Id, table));
        }
    }

    private async Task<long> SeenByAppRoleAsync(Guid tenant, string table)
    {
        await using var connection = new NpgsqlConnection(Root.Database.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", tenant.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        await using var count = new NpgsqlCommand($"SELECT count(*) FROM billing_link.{table}", connection, tx);
        return Convert.ToInt64(await count.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    // ======================= DB の守り =======================

    [Fact]
    [Trait("Req", "REQ-207-5")]
    public async Task Issue611_REQ207_5_the_application_role_can_only_select_and_insert_the_combination_tables()
    {
        foreach (var table in Tables)
        {
            var name = $"billing_link.{table}";
            Assert.True(await AdminScalarAsync<bool>("SELECT has_table_privilege('zero_app', @t, 'SELECT')", ("t", name)), $"{table} の SELECT");
            Assert.True(await AdminScalarAsync<bool>("SELECT has_table_privilege('zero_app', @t, 'INSERT')", ("t", name)), $"{table} の INSERT");
            Assert.False(await AdminScalarAsync<bool>("SELECT has_table_privilege('zero_app', @t, 'UPDATE')", ("t", name)), $"{table} の UPDATE があってはならない");
            Assert.False(await AdminScalarAsync<bool>("SELECT has_table_privilege('zero_app', @t, 'DELETE')", ("t", name)), $"{table} の DELETE があってはならない");
            Assert.False(await AdminScalarAsync<bool>("SELECT has_table_privilege('zero_app', @t, 'TRUNCATE')", ("t", name)), $"{table} の TRUNCATE があってはならない");
        }
    }

    [Theory]
    [Trait("Req", "REQ-207-4")]
    [InlineData("123")]
    [InlineData("12345")]
    [InlineData("12a4")]
    [InlineData("１２３４")]
    [InlineData("1234\n")] // 行末の改行は $ で通ってしまう（lessons）。\z で止まる
    public async Task Issue611_REQ207_4_the_database_refuses_a_combination_number_that_is_not_four_ascii_digits_even_when_the_application_is_bypassed(string number)
    {
        var s = await SetUpReceptionAsync();
        var ex = await TryAdminInsertLinkAsync(s.Tenant.Id, number);

        Assert.NotNull(ex);
        Assert.Equal("23514", ex!.SqlState); // CHECK 違反（外部キーより先に当たる）
    }

    [Theory]
    [Trait("Req", "REQ-207-4")]
    [InlineData(-1)]
    [InlineData(5)]
    public async Task Issue611_REQ207_4_the_database_refuses_a_member_position_outside_0_to_4(int position)
    {
        var s = await SetUpReceptionAsync();
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "INSERT INTO billing_link.insurance_combination_member (tenant_id, link_id, patient_id, position, insurance_id, insurance_version_id) VALUES (@t, @l, @p, @pos, @i, @v)", connection);
        command.Parameters.AddWithValue("t", s.Tenant.Id);
        command.Parameters.AddWithValue("l", Guid.NewGuid());
        command.Parameters.AddWithValue("p", Guid.NewGuid());
        command.Parameters.AddWithValue("pos", (short)position);
        command.Parameters.AddWithValue("i", Guid.NewGuid());
        command.Parameters.AddWithValue("v", Guid.NewGuid());
        var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
        Assert.Equal("23514", ex.SqlState);
    }

    [Fact]
    [Trait("Req", "NFR-014-1")]
    public async Task Issue611_NFR014_1_the_database_refuses_a_link_that_points_to_a_receipt_patient_link_of_none()
    {
        var s = await SetUpReceptionAsync();
        var ex = await TryAdminInsertLinkAsync(s.Tenant.Id, CombinationNumber, Guid.NewGuid(), Guid.NewGuid()); // 実在しない患者番号の対応を指す

        Assert.NotNull(ex);
        Assert.Equal("23503", ex!.SqlState);
    }

    [Fact]
    [Trait("Req", "NFR-014-1")]
    public async Task Issue611_NFR014_1_the_database_refuses_a_link_whose_patient_is_not_the_patient_of_the_receipt_patient_link()
    {
        var s = await SetUpReceptionAsync();
        var a = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var b = await LinkedPatientAsync(s, 2, "ZQ7732X");
        var linkOfB = await ScalarAdminAsync("SELECT id FROM billing_link.patient_link WHERE tenant_id = @t AND patient_id = @p", ("t", s.Tenant.Id), ("p", Guid.Parse(b.Id)));
        Assert.NotNull(linkOfB);
        var before = await LinkRowsAsync(s.Tenant);

        // 対照：患者 B 自身の対応なら入る（外部キー以外の理由で落ちていないことを示す）
        Assert.Null(await TryAdminInsertLinkAsync(s.Tenant.Id, OtherCombinationNumber, Guid.Parse(b.Id), (Guid)linkOfB!));
        Assert.Equal(before + 1, await LinkRowsAsync(s.Tenant));

        // 患者 A の patient_id に、患者 B のレセコンの患者番号の対応を組み合わせる
        var ex = await TryAdminInsertLinkAsync(s.Tenant.Id, CombinationNumber, Guid.Parse(a.Id), (Guid)linkOfB!);

        Assert.NotNull(ex);
        Assert.Equal("23503", ex!.SqlState);
        Assert.Equal(before + 1, await LinkRowsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "NFR-014-1")]
    public async Task Issue611_NFR014_1_the_database_refuses_a_member_row_of_another_patient_added_to_a_combination()
    {
        var s = await SetUpReceptionAsync();
        var a = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var b = await LinkedPatientAsync(s, 2, "ZQ7732X");
        var medicalA = await RecordInsuranceAsync(s.Clerk, a.Id, Medical());
        var pubA = await RecordInsuranceAsync(s.Clerk, a.Id, PublicExpense());
        await LinkOkAsync(s.Clerk, a.Id, CombinationNumber, medicalA);
        var linkId = await ScalarAdminAsync("SELECT id FROM billing_link.insurance_combination_link WHERE tenant_id = @t AND patient_id = @p", ("t", s.Tenant.Id), ("p", Guid.Parse(a.Id)));
        Assert.NotNull(linkId);
        var before = await MemberRowsAsync(s.Tenant);

        // 対照：同じ患者 A の組なら中身の行が足せる
        Assert.Null(await TryAdminInsertMemberAsync(s.Tenant.Id, (Guid)linkId!, Guid.Parse(a.Id), 1, pubA));
        Assert.Equal(before + 1, await MemberRowsAsync(s.Tenant));

        // 患者 A の組に、患者 B の patient_id の中身の行を足す
        var ex = await TryAdminInsertMemberAsync(s.Tenant.Id, (Guid)linkId!, Guid.Parse(b.Id), 2, new Ins(Guid.NewGuid().ToString(), Guid.NewGuid().ToString()));

        Assert.NotNull(ex);
        Assert.Equal("23503", ex!.SqlState);
        Assert.Equal(before + 1, await MemberRowsAsync(s.Tenant));
    }

    private async Task<PostgresException?> TryAdminInsertMemberAsync(Guid tenant, Guid linkId, Guid patientId, int position, Ins ins)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "INSERT INTO billing_link.insurance_combination_member (tenant_id, link_id, patient_id, position, insurance_id, insurance_version_id) VALUES (@t, @l, @p, @pos, @i, @v)", connection);
        command.Parameters.AddWithValue("t", tenant);
        command.Parameters.AddWithValue("l", linkId);
        command.Parameters.AddWithValue("p", patientId);
        command.Parameters.AddWithValue("pos", (short)position);
        command.Parameters.AddWithValue("i", Guid.Parse(ins.InsuranceId));
        command.Parameters.AddWithValue("v", Guid.Parse(ins.VersionId));
        try
        {
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException ex)
        {
            return ex;
        }
    }

    private async Task<PostgresException?> TryAdminInsertLinkAsync(Guid tenant, string number, Guid? patientId = null, Guid? patientLinkId = null)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "INSERT INTO billing_link.insurance_combination_link (id, tenant_id, patient_id, patient_link_id, combination_number, verification, recorded_by) VALUES (@id, @t, @p, @pl, @n, 'not_verified', @by)", connection);
        command.Parameters.AddWithValue("id", Guid.NewGuid());
        command.Parameters.AddWithValue("t", tenant);
        command.Parameters.AddWithValue("p", patientId ?? Guid.NewGuid());
        command.Parameters.AddWithValue("pl", patientLinkId ?? Guid.NewGuid());
        command.Parameters.AddWithValue("n", number);
        command.Parameters.AddWithValue("by", Guid.NewGuid());
        try
        {
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException ex)
        {
            return ex;
        }
    }

    // ======================= ログ・監査に患者情報を出さない =======================

    [Fact]
    [Trait("Req", "REQ-704")]
    [Trait("Req2", "NFR-016")]
    public async Task Issue611_REQ704_2_neither_the_logs_nor_the_audit_log_nor_error_bodies_carry_insurance_numbers_or_the_combination_number()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        var pub = await RecordInsuranceAsync(s.Clerk, p.Id, PublicExpense());
        await LinkOkAsync(s.Clerk, p.Id, CombinationNumber, medical, pub);
        await CorrectAsync(s.Clerk, p.Id, medical, Medical(number: "5678"));
        await RetractAsync(s.Clerk, p.Id, pub.InsuranceId, pub.VersionId);
        _ = await LinksAsync(s.Clerk, p.Id);
        _ = await ReviewsAsync(s.Clerk);
        // 失敗の応答（不正な番号、別の患者）も、入力の値を写さない
        var bad = await PostLinkAsync(s.Clerk, p.Id, Combination(p.Id, "99X9", Member(0, medical.InsuranceId, medical.VersionId)));
        var other = await RegisterOkAsync(s.Clerk, Distinct(2));
        var mismatch = await PostLinkAsync(s.Clerk, p.Id, Combination(other.Id, OtherCombinationNumber, Member(0, medical.InsuranceId, medical.VersionId)));
        var errorText = await bad.Content.ReadAsStringAsync(Ct) + await mismatch.Content.ReadAsStringAsync(Ct);

        string[] secrets = [CombinationNumber, OtherCombinationNumber, "99X9", InsurerNumber(), PayerNumber(), "カクウ１", "1234", "5678", "0000001"];
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, errorText, StringComparison.Ordinal);
            Assert.False(await AuditRowsContainAsync(s.Tenant, secret), $"監査ログに {secret} が入っている");
        }

        AssertNoWordInLogs(secrets);
        AssertLogsDoNotContain("太郎", "ZQ7731X");
        // 記録のされ方：書き込みごとに監査が1件
        Assert.Equal(1, await CountAuditAsync(s.Tenant, "billing_link.insurance_combination_linked", p.Id));
    }

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task Issue611_REQ704_the_review_list_names_patients_by_id_and_does_not_return_numbers_or_names()
    {
        var s = await SetUpReceptionAsync();
        var p = await LinkedPatientAsync(s, 1, "ZQ7731X");
        var medical = await RecordInsuranceAsync(s.Clerk, p.Id, Medical());
        await LinkOkAsync(s.Clerk, p.Id, CombinationNumber, medical);
        await CorrectAsync(s.Clerk, p.Id, medical, Medical(number: "5678"));

        var text = await (await s.Clerk.GetAsync(Reviews)).Content.ReadAsStringAsync(Ct);

        // 一覧は患者を選ぶための入口で、保険者番号・記号・番号は返さない（見るにはその患者を開く）
        foreach (var forbidden in new[] { InsurerNumber(), "カクウ", "1234", "5678", "太郎" }) Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
    }

    // ======================= 操作の順番を入れ替えても成り立つ（3.5） =======================

    private enum Op { Record, Link, Correct, Retract, Relink, ForeignAttempt }

    /// <summary>
    /// 守るもの：(1) 古い版を指す対応が「current」と読まれない（HZ-014）、(2) 保険の訂正・取消は、対応のある件なら link-stale、ない件なら not-linked に出る、
    /// (3) 別の患者・別の医療機関の件・版を混ぜた要求は、どの順番でも行を増やさない。種は 611・6110・61100。
    /// </summary>
    [Theory]
    [Trait("Req", "REQ-207-4")]
    [Trait("Hazard", "HZ-014")]
    [InlineData(611)]
    [InlineData(6110)]
    [InlineData(61100)]
    public async Task Issue611_HZ014_in_any_order_of_recording_linking_correcting_and_retracting_the_review_list_matches_what_the_receipt_side_would_miss(int seed)
    {
        var random = new Random(seed);
        var a = await SetUpReceptionAsync();
        var b = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var pa = await LinkedPatientAsync(a, 1, "ZQ7731X");
        var pa2 = await LinkedPatientAsync(a, 2, "ZQ8842Z");
        var pb = await LinkedPatientAsync(b, 1, "ZQ7731X");
        var foreign = await RecordInsuranceAsync(b.Clerk, pb.Id, Medical());
        var foreign2 = await RecordInsuranceAsync(a.Clerk, pa2.Id, Medical(9, "4321"));

        // 模型：件ごとに、今の版・取り消し済みか・対応づけた版（なければ null）
        var model = new List<(Ins Ins, string Current, bool Retracted, string? LinkedVersion)>();
        var trail = new List<string>();

        for (var step = 0; step < 30; step++)
        {
            var op = (Op)random.Next(Enum.GetValues<Op>().Length);
            var live = model.Select((m, i) => (m, i)).Where(x => !x.m.Retracted).Select(x => x.i).ToList();
            trail.Add(op.ToString());
            var where = $"種 {seed}、{step} 手目、これまでの並び：{string.Join(" → ", trail)}";
            switch (op)
            {
                case Op.Record when model.Count < 4:
                {
                    var ins = await RecordInsuranceAsync(a.Clerk, pa.Id, Medical(20 + model.Count, $"{1000 + model.Count}"));
                    model.Add((ins, ins.VersionId, false, null));
                    break;
                }

                case Op.Link when live.Count > 0:
                {
                    var i = live[random.Next(live.Count)];
                    var m = model[i];
                    await LinkOkAsync(a.Clerk, pa.Id, $"{7000 + i}", new Ins(m.Ins.InsuranceId, m.Current));
                    model[i] = m with { LinkedVersion = m.Current };
                    break;
                }

                case Op.Relink when live.Count > 0:
                {
                    var i = live[random.Next(live.Count)];
                    var m = model[i];
                    if (m.LinkedVersion is null) break;
                    await LinkOkAsync(a.Clerk, pa.Id, $"{7000 + i}", new Ins(m.Ins.InsuranceId, m.Current));
                    model[i] = m with { LinkedVersion = m.Current };
                    break;
                }

                case Op.Correct when live.Count > 0:
                {
                    var i = live[random.Next(live.Count)];
                    var m = model[i];
                    var next = await CorrectAsync(a.Clerk, pa.Id, m.Ins, Medical(20 + i, $"{2000 + step}"), m.Current);
                    model[i] = m with { Current = next };
                    break;
                }

                case Op.Retract when live.Count > 0:
                {
                    var i = live[random.Next(live.Count)];
                    var m = model[i];
                    await RetractAsync(a.Clerk, pa.Id, m.Ins.InsuranceId, m.Current);
                    model[i] = m with { Retracted = true };
                    break;
                }

                case Op.ForeignAttempt:
                {
                    var before = await LinkRowsAsync(a.Tenant) + await LinkRowsAsync(b.Tenant);
                    var r1 = await PostLinkAsync(a.Clerk, pa.Id, Combination(pa.Id, "7999", Member(0, foreign.InsuranceId, foreign.VersionId))); // 別の医療機関の件
                    var r2 = await PostLinkAsync(a.Clerk, pa.Id, Combination(pa.Id, "7998", Member(0, foreign2.InsuranceId, foreign2.VersionId))); // 別の患者の件
                    Assert.Contains(r1.StatusCode, Refusals);
                    Assert.Contains(r2.StatusCode, Refusals);
                    Assert.True(before == await LinkRowsAsync(a.Tenant) + await LinkRowsAsync(b.Tenant), $"{where}：別の患者・医療機関の件で行が増えた");
                    break;
                }
            }

            // 不変の条件：一覧は模型と同じ
            var reviews = await ReviewsAsync(a.Clerk);
            var links = await LinksAsync(a.Clerk, pa.Id);
            for (var i = 0; i < model.Count; i++)
            {
                var m = model[i];
                var reason = ReasonFor(reviews, m.Ins.InsuranceId);
                string? expected = m.LinkedVersion is null
                    ? (m.Retracted ? null : "not-linked")
                    : (m.LinkedVersion == m.Current && !m.Retracted ? null : "link-stale");
                Assert.True(expected == reason, $"{where}：件 {i} の確かめ待ちが {reason ?? "なし"}（期待 {expected ?? "なし"}）");
                if (m.LinkedVersion is not null)
                {
                    var state = StateOfNumber(links, $"{7000 + i}");
                    Assert.True((m.LinkedVersion == m.Current && !m.Retracted ? "current" : "stale") == state, $"{where}：件 {i} の対応の状態が {state}");
                }
            }

            Assert.Null(ReasonFor(await ReviewsAsync(b.Clerk), foreign2.InsuranceId)); // 別の医療機関に漏れない
        }

    }
}
