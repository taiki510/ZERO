using System.Net;
using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方の訂正・取消（#540、リスクA）の、DB での守りの受入試験（docs/specs/prescriptions.md 15.5・15.15 の「DB」）。実装より先に qa が書いた。実装前なので Status=Pending。
/// 実行用の接続（zero_app_login）で直接 INSERT・UPDATE・DELETE を流し、アプリの手順をすり抜けても DB が拒むことを確かめる。拒む SQLSTATE は、
/// 制約（23xxx）・権限（42501）・所有者のトリガー（ZR004。15.5 は「実装で ZR004 を使う」）のどれか。トリガーの符号は推測なので、拒まれたことを主に見る。
/// 取消の表は orders.prescription_cancellation（15.5 の列名）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue540DatabaseTests : Issue540Base
{
    private string App => Root.Database.ConnectionString;

    private static readonly string[] Rejection = ["23502", "23503", "23505", "23514", "42501", "ZR004", "ZR001", "ZR003"];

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

    private Task AssertRejectedAsync(Guid tenant, string sql, params (string Name, object? Value)[] parameters) =>
        AssertRejectedOnAsync(App, tenant, sql, parameters);

    /// <summary>拒まれたこと、かつ拒んだのが制約・権限・トリガーであること（列の名前・型の誤り 42703 などで「拒まれた」と数えない）。</summary>
    private static async Task AssertRejectedOnAsync(string connectionString, Guid tenant, string sql, params (string Name, object? Value)[] parameters)
    {
        var error = await TryAsync(connectionString, tenant, sql, parameters);
        Assert.True(error is not null, $"拒まれなかった：{sql}");
        Assert.True(Rejection.Contains(error!.SqlState), $"拒んだ理由が制約・権限・トリガーでない（{error.SqlState}: {error.MessageText}）");
    }

    /// <summary>対照：正しい形が通る（拒否の試験が、列の名前などの誤りで通っていないことを確かめる）。</summary>
    private static async Task AssertAcceptedOnAsync(string connectionString, Guid tenant, string sql, params (string Name, object? Value)[] parameters)
    {
        var error = await TryAsync(connectionString, tenant, sql, parameters);
        Assert.True(error is null, $"正しい形が拒まれた（{error?.SqlState}: {error?.MessageText}）：{sql}");
    }

    private const string InsertCancellation = """
        INSERT INTO orders.prescription_cancellation
            (tenant_id, prescription_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason, cancelled_by, cancelled_at, cancel_request_id)
        SELECT p.tenant_id, p.id, @patient, @author, v.id, @vn, @cause, @reason, @by, now(), gen_random_uuid()
        FROM orders.prescription p JOIN orders.prescription_version v ON v.tenant_id = p.tenant_id AND v.prescription_id = p.id AND v.version_number = @vsel
        WHERE p.id = @rx
        """;

    private sealed record Fx(Setup S, MasterIds M, string P1, string E1, string P2, string Rx1, string V1, Guid Author);

    private async Task<Fx> FixtureAsync()
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var (rx, v1) = await FinalizedRxAsync(s, m, p1, e1);
        return new Fx(s, m, p1, e1, p2, rx, v1, s.PhysicianStaff.StaffId);
    }

    private static (string, object?)[] CancelParams(Fx f, string patient, Guid author, Guid by, int vn = 1, int vsel = 1, string cause = "other", string reason = "架空の理由") =>
        [("patient", Guid.Parse(patient)), ("author", author), ("vn", vn), ("vsel", vsel), ("cause", cause), ("reason", reason), ("by", by), ("rx", Guid.Parse(f.Rx1))];

    private async Task<PostgresException?> CancelAsync540(Fx f, string? patient = null, Guid? author = null, Guid? by = null, int vn = 1, int vsel = 1, string cause = "other", string reason = "架空の理由") =>
        await TryAsync(App, f.S.Tenant.Id, InsertCancellation, CancelParams(f, patient ?? f.P1, author ?? f.Author, by ?? f.Author, vn, vsel, cause, reason));

    [Fact]
    [Trait("Req", "REQ-405-1")]
    public async Task D1_a_well_formed_cancellation_is_accepted_by_the_application_role_so_the_rejections_below_are_for_the_right_reason()
    {
        var f = await FixtureAsync();
        Assert.Null(await CancelAsync540(f));
    }

    [Theory]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-103")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("　　")]
    public async Task D2_a_cancellation_with_an_empty_or_whitespace_only_reason_is_rejected(string reason)
    {
        var f = await FixtureAsync();
        Assert.NotNull(await CancelAsync540(f, reason: reason));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    public async Task D3_a_cancellation_with_a_501_character_reason_or_an_unknown_cause_is_rejected()
    {
        var f = await FixtureAsync();
        Assert.NotNull(await CancelAsync540(f, reason: new string('あ', 501)));
        Assert.NotNull(await CancelAsync540(f, cause: "whatever"));
        Assert.Null(await CancelAsync540(f, reason: new string('あ', 500), cause: "mixup"));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-101")]
    public async Task D4_a_cancellation_by_someone_who_is_not_the_author_or_for_another_patient_is_rejected()
    {
        var f = await FixtureAsync();
        Assert.NotNull(await CancelAsync540(f, by: Guid.NewGuid()));
        Assert.NotNull(await CancelAsync540(f, author: Guid.NewGuid(), by: Guid.NewGuid()));
        Assert.NotNull(await CancelAsync540(f, patient: f.P2));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    public async Task D5_a_cancellation_of_a_version_that_is_not_the_latest_or_that_has_an_open_correction_draft_or_a_second_cancellation_is_rejected()
    {
        var f = await FixtureAsync();
        // 版の番号と版の ID が食い違う
        Assert.NotNull(await CancelAsync540(f, vn: 2));
        // 版2を確定したあとに、版1を取り消す（最新でない）
        var v2 = await CorrectOkAsync(f.S, f.M, f.Rx1, f.P1, f.E1, f.V1, "3");
        Assert.NotNull(await CancelAsync540(f, vn: 1, vsel: 1));
        Assert.Null(await CancelAsync540(f, vn: 2, vsel: 2));
        // 生きている訂正の下書きがあるとき
        await StartCorrectionOkAsync(f.S.Physician, f.Rx1, f.P1, f.E1, v2);
        Assert.NotNull(await CancelAsync540(f, vn: 2, vsel: 2));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    public async Task D6_a_second_cancellation_of_the_same_prescription_is_rejected_and_the_cancellation_cannot_be_updated_or_deleted()
    {
        var f = await FixtureAsync();
        await CancelRxOkAsync(f.S.Physician, f.Rx1, f.P1, f.E1, f.V1);

        Assert.NotNull(await CancelAsync540(f));
        await AssertRejectedAsync(f.S.Tenant.Id, "UPDATE orders.prescription_cancellation SET reason = '架空の別の理由'");
        await AssertRejectedAsync(f.S.Tenant.Id, "UPDATE orders.prescription_cancellation SET cancelled_by = gen_random_uuid()");
        await AssertRejectedAsync(f.S.Tenant.Id, "DELETE FROM orders.prescription_cancellation");
        await AssertRejectedAsync(f.S.Tenant.Id, "TRUNCATE orders.prescription_cancellation");
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task D7_after_a_cancellation_a_new_version_or_a_new_correction_draft_cannot_be_inserted_even_by_a_direct_insert()
    {
        var f = await FixtureAsync();
        const string insertVersion = """
            INSERT INTO orders.prescription_version (id, tenant_id, prescription_id, patient_id, version_number, supersedes_version_id, supersedes_version_number, correction_reason,
                content_id, content_complete, author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version, acknowledged_note_lines)
            SELECT gen_random_uuid(), tenant_id, prescription_id, patient_id, version_number + 1, id, version_number, '架空の理由：試験', content_id, content_complete, author, finalized_by, now(),
                finalized_from_revision, gen_random_uuid(), patient_demographics_version, acknowledged_note_lines
            FROM orders.prescription_version WHERE id = @v
            """;
        const string insertDraft = """
            INSERT INTO orders.prescription_draft (tenant_id, prescription_id, version_number, attempt_number, patient_id, author, base_version_id, base_version_number,
                content_id, revision, create_request_id, created_at)
            SELECT v.tenant_id, v.prescription_id, 2, 1, v.patient_id, v.author, v.id, 1, v.content_id, 1, gen_random_uuid(), now()
            FROM orders.prescription_version v WHERE v.id = @v
            """;

        // 対照（臨床安全レビュー M5）：取消の前なら同じ文が通る（どちらもトランザクションを戻すので行は残らない）
        await AssertAcceptedOnAsync(Root.Database.AdminConnectionString, f.S.Tenant.Id, insertVersion, ("v", Guid.Parse(f.V1)));
        await AssertAcceptedOnAsync(App, f.S.Tenant.Id, insertDraft, ("v", Guid.Parse(f.V1)));

        await CancelRxOkAsync(f.S.Physician, f.Rx1, f.P1, f.E1, f.V1);

        await AssertRejectedOnAsync(Root.Database.AdminConnectionString, f.S.Tenant.Id, insertVersion, ("v", Guid.Parse(f.V1)));
        Assert.Equal(1, await CountRxVersionsAsync(f.S.Tenant));
        await AssertRejectedOnAsync(App, f.S.Tenant.Id, insertDraft, ("v", Guid.Parse(f.V1)));
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    public async Task D8_only_one_live_draft_per_prescription_and_a_correction_draft_must_be_based_on_the_previous_version_of_the_same_prescription()
    {
        var f = await FixtureAsync();
        var (other, otherV) = await FinalizedRxAsync(f.S, f.M, f.P1, f.E1, "2");
        await StartCorrectionOkAsync(f.S.Physician, f.Rx1, f.P1, f.E1, f.V1);

        const string insert = """
            INSERT INTO orders.prescription_draft (tenant_id, prescription_id, version_number, attempt_number, patient_id, author, base_version_id, base_version_number,
                content_id, revision, create_request_id, created_at)
            SELECT v.tenant_id, @rx, @vn, @at, v.patient_id, v.author, @base, @bn, v.content_id, 1, gen_random_uuid(), now()
            FROM orders.prescription_version v WHERE v.id = @v
            """;
        // 生きている下書きの2つ目（同じ処方）
        Assert.NotNull(await TryAsync(App, f.S.Tenant.Id, insert, ("rx", Guid.Parse(f.Rx1)), ("vn", 2), ("at", (short)2), ("base", Guid.Parse(f.V1)), ("bn", 1), ("v", Guid.Parse(f.V1))));
        // 別の処方の版を元にした下書き（別の処方 other に、版1の ID を元と名乗る）
        Assert.NotNull(await TryAsync(App, f.S.Tenant.Id, insert, ("rx", Guid.Parse(other)), ("vn", 2), ("at", (short)1), ("base", Guid.Parse(f.V1)), ("bn", 1), ("v", Guid.Parse(otherV))));
        // 元の版の番号が一つ前でない
        Assert.NotNull(await TryAsync(App, f.S.Tenant.Id, insert, ("rx", Guid.Parse(other)), ("vn", 3), ("at", (short)1), ("base", Guid.Parse(otherV)), ("bn", 1), ("v", Guid.Parse(otherV))));
        // 正しい形（別の処方 other の版2の下書き）は通る
        Assert.Null(await TryAsync(App, f.S.Tenant.Id, insert, ("rx", Guid.Parse(other)), ("vn", 2), ("at", (short)1), ("base", Guid.Parse(otherV)), ("bn", 1), ("v", Guid.Parse(otherV))));
    }

    [Theory]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-103")]
    [InlineData("UPDATE orders.prescription_draft SET discarded_at = NULL, discarded_by = NULL")]
    [InlineData("UPDATE orders.prescription_draft SET discarded_at = now() - interval '1 day'")]
    [InlineData("UPDATE orders.prescription_draft SET discarded_by = gen_random_uuid()")]
    [InlineData("UPDATE orders.prescription_draft SET finalized_version_id = NULL")]
    [InlineData("UPDATE orders.prescription_draft SET version_number = version_number + 1")]
    [InlineData("UPDATE orders.prescription_draft SET attempt_number = attempt_number + 1")]
    [InlineData("UPDATE orders.prescription_draft SET author = gen_random_uuid()")]
    [InlineData("UPDATE orders.prescription_draft SET patient_id = gen_random_uuid()")]
    [InlineData("UPDATE orders.prescription_draft SET content_id = gen_random_uuid()")]
    [InlineData("UPDATE orders.prescription_draft SET correction_reason = '架空の書き換え'")]
    [InlineData("UPDATE orders.prescription_draft SET create_request_id = gen_random_uuid()")]
    [InlineData("DELETE FROM orders.prescription_draft")]
    public async Task D9_a_finalized_or_discarded_draft_cannot_be_rewritten_or_deleted_by_the_application_role(string sql)
    {
        var f = await FixtureAsync(); // 版1の下書きは確定済み
        var c = await StartAndSaveCorrectionAsync(f.S, f.M, f.Rx1, f.P1, f.E1, f.V1, "3");
        Assert.Equal(HttpStatusCode.OK, (await DiscardCorrectionAsync(f.S.Physician, f.Rx1, f.P1, f.E1, c)).StatusCode); // 版2の下書きは破棄済み
        await AssertRejectedAsync(f.S.Tenant.Id, sql);
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-103")]
    public async Task D10_a_correction_version_with_a_blank_reason_a_previous_version_that_is_not_one_before_or_an_author_who_is_not_the_prescriptions_author_is_rejected()
    {
        var f = await FixtureAsync();
        var c = await StartAndSaveCorrectionAsync(f.S, f.M, f.Rx1, f.P1, f.E1, f.V1, "3");
        var contentId = await DraftContentIdAsync(f.Rx1);

        const string insert = """
            INSERT INTO orders.prescription_version (id, tenant_id, prescription_id, patient_id, version_number, supersedes_version_id, supersedes_version_number, correction_reason,
                content_id, content_complete, author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version, acknowledged_note_lines)
            SELECT gen_random_uuid(), tenant_id, prescription_id, patient_id, @vn, id, @sn, @reason, @content, content_complete, @author, @author, now(),
                1, gen_random_uuid(), patient_demographics_version, acknowledged_note_lines
            FROM orders.prescription_version WHERE id = @v
            """;
        (string, object?)[] P(int vn, int sn, string reason, Guid author) =>
            [("vn", vn), ("sn", sn), ("reason", reason), ("content", contentId), ("author", author), ("v", Guid.Parse(f.V1))];
        await AssertRejectedAsync(f.S.Tenant.Id, insert, P(2, 1, "　　", f.Author));
        await AssertRejectedAsync(f.S.Tenant.Id, insert, P(2, 1, "", f.Author));
        await AssertRejectedAsync(f.S.Tenant.Id, insert, P(3, 1, "架空の理由", f.Author)); // 一つ前でない
        await AssertRejectedAsync(f.S.Tenant.Id, insert, P(2, 1, "架空の理由", Guid.NewGuid())); // 書き手でない
        // 対照（臨床安全レビュー M5）：版2・一つ前の版・理由あり・書き手の形は通る（トランザクションを戻すので行は残らない）
        await AssertAcceptedOnAsync(App, f.S.Tenant.Id, insert, P(2, 1, "架空の理由", f.Author));
        Assert.Equal(1, await CountRxVersionsAsync(f.S.Tenant));
        Assert.Equal(2, c.VersionNumber);
    }

    [Fact]
    [Trait("Req", "REQ-405-1")]
    [Trait("Hazard", "HZ-011")]
    public async Task D11_another_clinic_sees_no_cancellation_rows_and_cannot_insert_one_for_this_clinics_prescription()
    {
        var f = await FixtureAsync();
        await CancelRxOkAsync(f.S.Physician, f.Rx1, f.P1, f.E1, f.V1);
        var other = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");

        Assert.Equal(0, await ScalarAs540(other.Tenant.Id, "SELECT count(*) FROM orders.prescription_cancellation"));

        // 臨床安全レビュー M4：INSERT … SELECT は別の医療機関からは処方が見えず0行で終わり、拒否を確かめられない。
        // この医療機関の値を VALUES で直接入れ、行単位のセキュリティ（WITH CHECK）で拒まれることを見る。
        // 取消の行はすでにあるので、対照には同じ医療機関の別の処方（取消していない）を使う。
        var (rx2, v2) = await FinalizedRxAsync(f.S, f.M, f.P1, f.E1, "2");
        const string insertValues = """
            INSERT INTO orders.prescription_cancellation
                (tenant_id, prescription_id, patient_id, author, cancelled_version_id, cancelled_version_number, cause, reason, cancelled_by, cancelled_at, cancel_request_id)
            VALUES (@tenant, @rx, @patient, @author, @version, 1, 'other', '架空の理由', @author, now(), gen_random_uuid())
            """;
        (string, object?)[] values =
            [("tenant", f.S.Tenant.Id), ("rx", Guid.Parse(rx2)), ("patient", Guid.Parse(f.P1)), ("author", f.Author), ("version", Guid.Parse(v2))];
        await AssertRejectedOnAsync(App, other.Tenant.Id, insertValues, values);
        // 対照：この医療機関の設定なら同じ文が通る（上の拒否が、列の名前の誤りや値の誤りによるものでないことを確かめる）
        await AssertAcceptedOnAsync(App, f.S.Tenant.Id, insertValues, values);
        Assert.Equal(1, await CancellationRowsAsync(f.S.Tenant));
    }

    private async Task<long> ScalarAs540(Guid tenant, string sql)
    {
        await using var connection = new NpgsqlConnection(App);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand("SELECT set_config('zero.tenant_id', @t, true)", connection, tx))
        {
            set.Parameters.AddWithValue("t", tenant.ToString());
            await set.ExecuteScalarAsync(Ct);
        }

        await using var command = new NpgsqlCommand(sql, connection, tx);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }
}
