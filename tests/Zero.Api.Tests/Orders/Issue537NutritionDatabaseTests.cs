using System.Net;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 栄養指導の依頼の表（orders スキーマ。設計メモ 5.5・11.1 の NR-1、ADR-0042）の、DB での守りの受入試験（#537、リスクA）。実装より先に qa が書いた。
/// 受入条件：「受け付けは確定した版で、同じ患者のものだけにできる（複合の外部キー）」「受け付けは依頼ごとに1回（主キー）」「目的のない版は確定させない」
/// 「確定した依頼・受け付け・取消はアプリの接続から UPDATE・DELETE できない」「別の医療機関の接続から見えない・書けない」。
/// 設計メモが決めていなくて推測した点：SQLSTATE は標準の 23xxx・42501 を使い、トリガーの独自の符号は問わない（拒まれることだけ見る）。
/// 版の行は設計メモ 5.5 の列（supersedes_version_id・correction_reason は版1なので NULL）で直接入れる。
/// </summary>
public sealed class Issue537NutritionDatabaseTests : Issue537NutritionTestBase
{
    private const string Check = "23514";
    private const string ForeignKey = "23503";
    private const string Unique = "23505";
    private const string NotNull = "23502";
    private const string Privilege = "42501";

    private string App => Root.Database.ConnectionString;

    private sealed record Fx(NrCtx C, Guid Request1, Guid Version1, Guid Request2, Guid Version2, Guid DraftOnly);

    private async Task<Fx> FixtureAsync()
    {
        var c = await TwoNutritionPatientsAsync();
        var (r1, v1) = await FinalizedNrAsync(c.S.Physician, c.P1, c.E1);
        var (r2, v2) = await FinalizedNrAsync(c.S.Physician, c.P2, c.E2);
        var (draft, _) = await CreateNrOkAsync(c.S.Physician, c.E1, c.P1); // 下書きだけ（版なし）。版の行を直接入れる試験に使う
        return new Fx(c, Guid.Parse(r1), Guid.Parse(v1), Guid.Parse(r2), Guid.Parse(v2), Guid.Parse(draft));
    }

    private static async Task<PostgresException?> TryAsync(string connectionString, Guid tenant, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", tenant.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        try
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(Ct);
            return null;
        }
        catch (PostgresException e)
        {
            return e;
        }
        finally
        {
            await tx.RollbackAsync(Ct); // どの試験も行を残さない
        }
    }

    private async Task AssertRejectedAsync(Fx f, string sql, string[] allowed, params (string Name, object? Value)[] parameters)
    {
        var error = await TryAsync(App, f.C.S.Tenant.Id, sql, parameters);
        Assert.True(error is not null, $"拒まれなかった：{sql}");
        if (allowed.Length > 0) Assert.Contains(error!.SqlState, allowed);
    }

    private async Task AssertAcceptedAsync(Fx f, string sql, params (string Name, object? Value)[] parameters)
    {
        var error = await TryAsync(App, f.C.S.Tenant.Id, sql, parameters);
        Assert.True(error is null, $"拒まれた（{error?.SqlState} {error?.MessageText}）：{sql}");
    }

    private const string InsertAcceptance = """
        INSERT INTO orders.nutrition_request_acceptance (tenant_id, nutrition_request_id, patient_id, accepted_version_id, accepted_by, accepted_at, accept_request_id)
        VALUES (@t, @r, @p, @v, @by, now(), gen_random_uuid())
        """;

    private static (string, object?)[] AcceptArgs(Fx f, Guid request, Guid? patient, Guid? version, Guid? by = null) =>
        [("t", f.C.S.Tenant.Id), ("r", request), ("p", patient), ("v", version), ("by", by ?? f.C.S.PhysicianStaff.StaffId)];

    private const string InsertVersion = """
        INSERT INTO orders.nutrition_request_version
          (id, tenant_id, nutrition_request_id, patient_id, version_number, supersedes_version_id, correction_reason, purpose, requested_guidance, cautions,
           author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version)
        VALUES (gen_random_uuid(), @t, @r, @p, 1, NULL, NULL, @purpose, @guidance, @cautions, @author, @finalizer, now(), 1, gen_random_uuid(), 1)
        """;

    private static (string, object?)[] VersionArgs(Fx f, string purpose = "目的", string guidance = "", string cautions = "", Guid? patient = null, Guid? finalizer = null) =>
    [
        ("t", f.C.S.Tenant.Id), ("r", f.DraftOnly), ("p", patient ?? Guid.Parse(f.C.P1)), ("purpose", purpose), ("guidance", guidance), ("cautions", cautions),
        ("author", f.C.S.PhysicianStaff.StaffId), ("finalizer", finalizer ?? f.C.S.PhysicianStaff.StaffId),
    ];

    // ---------- NR-1：受け付けの守り ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-2")]
    [Trait("Hazard", "HZ-101")]
    public async Task NR1_an_acceptance_is_accepted_for_the_same_patients_finalized_version_and_refused_for_another_patients_version_or_another_requests_version_or_a_missing_key_column()
    {
        var f = await FixtureAsync();
        var p1 = Guid.Parse(f.C.P1);
        var p2 = Guid.Parse(f.C.P2);

        await AssertAcceptedAsync(f, InsertAcceptance, AcceptArgs(f, f.Request1, p1, f.Version1));
        // 依頼の患者と違う患者・別の患者の版を指す受け付けは拒まれる（複合の外部キー）
        await AssertRejectedAsync(f, InsertAcceptance, [ForeignKey], AcceptArgs(f, f.Request1, p2, f.Version1));
        await AssertRejectedAsync(f, InsertAcceptance, [ForeignKey], AcceptArgs(f, f.Request1, p1, f.Version2));
        await AssertRejectedAsync(f, InsertAcceptance, [ForeignKey], AcceptArgs(f, f.Request2, p1, f.Version2));
        // 依頼と版の組が違う（同じ患者でも別の依頼の版）も拒まれる。ここでは P2 の依頼に P2 の別の版を指す形はないので、依頼だけ入れ替える
        await AssertRejectedAsync(f, InsertAcceptance, [ForeignKey], AcceptArgs(f, f.Request2, p2, f.Version1));
        // 存在しない版・下書きだけの依頼
        await AssertRejectedAsync(f, InsertAcceptance, [ForeignKey], AcceptArgs(f, f.Request1, p1, Guid.NewGuid()));
        await AssertRejectedAsync(f, InsertAcceptance, [ForeignKey], AcceptArgs(f, f.DraftOnly, p1, f.Version1));
        // 複合の外部キーの列が NULL の行は拒まれる（MATCH SIMPLE の穴を塞ぐ）
        await AssertRejectedAsync(f, InsertAcceptance, [NotNull, Check], AcceptArgs(f, f.Request1, null, f.Version1));
        await AssertRejectedAsync(f, InsertAcceptance, [NotNull, Check], AcceptArgs(f, f.Request1, p1, null));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-2")]
    public async Task NR1_a_second_acceptance_for_the_same_request_is_refused_by_the_primary_key_and_the_same_request_id_by_the_same_staff_is_refused_by_the_unique_key()
    {
        var f = await FixtureAsync();
        var by = f.C.S.PhysicianStaff.StaffId;
        await AssertRejectedAsync(f, InsertAcceptance + "; " + InsertAcceptance, [Unique], AcceptArgs(f, f.Request1, Guid.Parse(f.C.P1), f.Version1));
        // 受け付けの行を実際に1つ入れた後の二度目（コミットした状態）も拒まれる
        var dietitian = (await StaffOfAsync(f.C.S.Tenant, Role.Dietitian, 70)).Staff;
        Assert.Equal(HttpStatusCode.OK, (await AcceptNrAsync((await StaffOfAsync(f.C.S.Tenant, Role.Dietitian, 71)).Browser, f.Request1.ToString(), f.C.P1, f.Version1.ToString())).StatusCode);
        await AssertRejectedAsync(f, InsertAcceptance, [Unique], AcceptArgs(f, f.Request1, Guid.Parse(f.C.P1), f.Version1, dietitian.StaffId));
        _ = by;
        Assert.Equal(1, await CountNrAcceptancesAsync(f.C.S.Tenant));
    }

    // ---------- NR-1：版の守り ----------

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("　")]
    [InlineData(" 　 ")]
    public async Task NR1_a_version_with_a_blank_purpose_is_refused_and_a_filled_one_is_accepted(string blank)
    {
        var f = await FixtureAsync();
        await AssertRejectedAsync(f, InsertVersion, [Check], VersionArgs(f, purpose: blank, guidance: "指導", cautions: "注意"));
        await AssertAcceptedAsync(f, InsertVersion, VersionArgs(f, purpose: "目的あり"));
        await AssertAcceptedAsync(f, InsertVersion, VersionArgs(f, purpose: "目的あり", guidance: "", cautions: "")); // 指導・注意は空でよい
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    public async Task NR1_a_version_refuses_text_over_1000_characters_another_patient_and_a_finalizer_who_is_not_the_author()
    {
        var f = await FixtureAsync();
        var long1001 = new string('あ', 1001);
        await AssertAcceptedAsync(f, InsertVersion, VersionArgs(f, purpose: new string('あ', 1000), guidance: new string('い', 1000), cautions: new string('う', 1000)));
        await AssertRejectedAsync(f, InsertVersion, [Check], VersionArgs(f, purpose: long1001));
        await AssertRejectedAsync(f, InsertVersion, [Check], VersionArgs(f, guidance: long1001));
        await AssertRejectedAsync(f, InsertVersion, [Check], VersionArgs(f, cautions: long1001));
        // 依頼の患者と違う患者を持つ版は拒まれる（依頼への複合の外部キー）
        await AssertRejectedAsync(f, InsertVersion, [ForeignKey], VersionArgs(f, patient: Guid.Parse(f.C.P2)));
        // 確定した人は書き手と同じでなければならない
        await AssertRejectedAsync(f, InsertVersion, [Check], VersionArgs(f, finalizer: Guid.NewGuid()));
    }

    // ---------- 確定した行は書き換えない・消さない ----------

    [Theory]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    [InlineData("UPDATE orders.nutrition_request_version SET purpose = '書き換え'")]
    [InlineData("UPDATE orders.nutrition_request_version SET cautions = '書き換え'")]
    [InlineData("UPDATE orders.nutrition_request_version SET finalized_by = author")]
    [InlineData("DELETE FROM orders.nutrition_request_version")]
    [InlineData("TRUNCATE orders.nutrition_request_version")]
    [InlineData("UPDATE orders.nutrition_request SET patient_id = patient_id")]
    [InlineData("UPDATE orders.nutrition_request SET encounter_id = encounter_id")]
    [InlineData("DELETE FROM orders.nutrition_request")]
    [InlineData("TRUNCATE orders.nutrition_request")]
    [InlineData("UPDATE orders.nutrition_request_acceptance SET accepted_by = accepted_by")]
    [InlineData("DELETE FROM orders.nutrition_request_acceptance")]
    [InlineData("TRUNCATE orders.nutrition_request_acceptance")]
    [InlineData("UPDATE orders.nutrition_request_cancellation SET reason = reason")]
    [InlineData("DELETE FROM orders.nutrition_request_cancellation")]
    [InlineData("TRUNCATE orders.nutrition_request_cancellation")]
    public async Task NR1_the_application_role_cannot_update_delete_or_truncate_finalized_request_acceptance_or_cancellation_rows(string sql)
    {
        var f = await FixtureAsync();
        // 受け付けと取消の行を1つずつ作ってから試す（空の表への UPDATE が「0行」で通ってしまわないように）
        var dietitian = (await StaffOfAsync(f.C.S.Tenant, Role.Dietitian, 72)).Browser;
        Assert.Equal(HttpStatusCode.OK, (await AcceptNrAsync(dietitian, f.Request1.ToString(), f.C.P1, f.Version1.ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CancelNrAsync(f.C.S.Physician, f.Request2.ToString(), f.C.P2, f.C.E2, f.Version2.ToString())).StatusCode);
        await AssertRejectedAsync(f, sql, [Privilege]);
        Assert.Equal(2, await CountNrVersionsAsync(f.C.S.Tenant));
        Assert.Equal(1, await CountNrAcceptancesAsync(f.C.S.Tenant));
        Assert.Equal(1, await CountNrCancellationsAsync(f.C.S.Tenant));
    }

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-412-1")]
    public async Task NR1_a_draft_row_keeps_its_identity_columns_and_the_version_number_is_one_and_a_finalized_draft_cannot_be_changed()
    {
        var f = await FixtureAsync();
        // 書き手・患者・依頼は変えられない
        await AssertRejectedAsync(f, "UPDATE orders.nutrition_request_draft SET patient_id = @p WHERE nutrition_request_id = @r", [], ("p", Guid.Parse(f.C.P2)), ("r", f.DraftOnly));
        await AssertRejectedAsync(f, "UPDATE orders.nutrition_request_draft SET author = @a WHERE nutrition_request_id = @r", [], ("a", Guid.NewGuid()), ("r", f.DraftOnly));
        await AssertRejectedAsync(f, "UPDATE orders.nutrition_request_draft SET purpose = repeat('あ', 1001) WHERE nutrition_request_id = @r", [Check], ("r", f.DraftOnly));
        // 文字の欄は書き換えられる（下書き）
        await AssertAcceptedAsync(f, "UPDATE orders.nutrition_request_draft SET purpose = '下書きの書き換え', revision = revision + 1 WHERE nutrition_request_id = @r", ("r", f.DraftOnly));
        // 確定した下書きの中身は変えられない
        await AssertRejectedAsync(f, "UPDATE orders.nutrition_request_draft SET purpose = '確定後の書き換え' WHERE nutrition_request_id = @r", [], ("r", f.Request1));
        await AssertRejectedAsync(f, "UPDATE orders.nutrition_request_draft SET discarded_at = now(), discarded_by = author WHERE nutrition_request_id = @r", [], ("r", f.Request1));
    }

    // ---------- 医療機関の分離（HZ-011） ----------

    [Fact]
    [Trait("Status", "Pending")]
    [Trait("Req", "NFR-027")]
    [Trait("Hazard", "HZ-011")]
    public async Task NR_another_medical_institution_connection_sees_no_nutrition_rows_and_cannot_write_rows_for_this_one()
    {
        var f = await FixtureAsync();
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        foreach (var table in new[] { "nutrition_request", "nutrition_request_draft", "nutrition_request_version", "nutrition_request_cancellation", "nutrition_request_acceptance" })
        {
            await using var connection = new NpgsqlConnection(App);
            await connection.OpenAsync(Ct);
            await using var tx = await connection.BeginTransactionAsync(Ct);
            await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
            {
                set.Parameters.AddWithValue("t", other.Tenant.Id.ToString());
                await set.ExecuteScalarAsync(Ct);
            }

            await using var count = new NpgsqlCommand($"SELECT count(*) FROM orders.{table}", connection, tx);
            Assert.Equal(0L, Convert.ToInt64(await count.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture));
            await tx.RollbackAsync(Ct);
        }

        // 別の医療機関の接続で、この医療機関の依頼・患者を指す行を入れられない
        var error = await TryAsync(App, other.Tenant.Id, InsertAcceptance, AcceptArgs(f, f.Request1, Guid.Parse(f.C.P1), f.Version1));
        Assert.NotNull(error);
        Assert.Equal(0L, await CountNrAsync(other.Tenant));
        Assert.Equal(3L, await CountNrAsync(f.C.S.Tenant));
    }
}
