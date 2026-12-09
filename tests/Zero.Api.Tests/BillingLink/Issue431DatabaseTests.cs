using System.Net;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #431（BL-5）の受入試験：DB の守り（設計メモ billing-link-m3.md 12.3 の record_change_count、12.4 の削除の送信の target_*・世代の previous_generation_id・結果の値と種類の組、
/// 12.5 の manual_resolution、12.6 の cancellation_reason、12.8 の書き換える制約。M3B-19・M3B-20 の DB の部分）。HZ-111・HZ-107。
/// #430 と同じく、実際の流れで作った行を管理用の接続で一時表に写し、1か所だけ変えて入れ直す（<see cref="Issue430Base.InsertCopyAsync"/>）。
/// どの試験も、変えない写し（基準）が通ることを確かめる（拒まれたのが変えた1か所のためだと言えるように）。トランザクションは必ず取り消す。
/// CHECK は、NULL になれる列を NULL にした行も当てる（lessons の「DBの CHECK は OR の片方が NULL で素通りする」。外部キーは MATCH SIMPLE で、列の1つでも NULL なら確かめない）。
/// PostgreSQL は NOT NULL・CHECK → 一意 → 外部キーの順に確かめるので、外部キーを当てる行は一意に当たらない受付（b）に写す。
/// 実装の PR（#431）で Status=Pending を外した。
/// </summary>
public sealed class Issue431DatabaseTests : Issue431Base
{
    private static void AssertRejected(Dictionary<string, string?> states, Dictionary<string, string[]> expected)
    {
        foreach (var (name, codes) in expected)
            Assert.True(codes.Contains(states[name]), $"{name}：期待 {string.Join("/", codes)}、実際 {states[name] ?? "通った"}");
    }

    private static readonly string[] Fk = [ForeignKeyViolation];
    private static readonly string[] Check = [CheckViolation];

    /// <summary>
    /// a：中途データを受理 → 削除（deleted）→ 新しい世代（受理）まで進めた受付。b：中途データを受理しただけの受付（削除も2つ目の世代もない）。
    /// </summary>
    private async Task<(Ready431 A, string A1, string ADeletion, string A2, Ready431 B, string B1)> TwoEncountersAsync()
    {
        var a = await Ready431Async();
        var a1 = await SendMdIdAsync(a);
        Assert.Equal(HttpStatusCode.OK, (await DeleteMdAsync(a, a1)).StatusCode);
        Assert.Equal("accepted", Status(await StateAsync(await ReplaceMdAsync(a, a1), HttpStatusCode.OK)));
        var a2 = (await MdGenerationsAsync(a.EncounterId))[1];
        var b = await Ready431Async(setup: a.S, masters: a.R.M, person: 2);
        var b1 = await SendMdIdAsync(b);
        return (a, a1, (await DeletionOfAsync(a1))!, a2, b, b1);
    }

    /// <summary>a の行を b の受付・結び付け・患者・鍵に合わせて写すときの代入（#430 の MD05 と同じ形）。changes で1か所だけ差し替える。</summary>
    private static string ToB(params (string Column, string Value)[] changes)
    {
        const string Link = "(SELECT {0} FROM billing_link.visit_link WHERE encounter_id = @eb)";
        static string L(string column) => string.Format(System.Globalization.CultureInfo.InvariantCulture, Link, column);
        var set = new Dictionary<string, string>
        {
            ["id"] = "gen_random_uuid()",
            ["idempotency_key"] = "gen_random_uuid()",
            ["encounter_id"] = "@eb",
            ["visit_link_id"] = L("id"),
            ["patient_id"] = L("patient_id"),
            ["patient_link_id"] = L("patient_link_id"),
            ["external_patient_number"] = L("external_patient_number"),
            ["service_date"] = L("service_date"),
            ["department_code"] = L("receipt_department_code"),
        };
        foreach (var (column, value) in changes) set[column] = value;
        return string.Join(", ", set.Select(x => $"{x.Key} = {x.Value}"));
    }

    // ---------- 削除の送信の行（12.4。M3B-19） ----------

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-111")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B19_a_deletion_row_must_point_at_a_medical_data_row_of_the_same_encounter_and_generation_and_null_targets_do_not_slip_through()
    {
        var (a, a1, aDeletion, _, b, b1) = await TwoEncountersAsync();

        var states = await AsAdminAsync(a.S.Tenant.Id, async (c, tx) =>
        {
            var p = new (string, object?)[] { ("d", Guid.Parse(aDeletion)), ("eb", Guid.Parse(b.EncounterId)), ("b1", Guid.Parse(b1)), ("a1", Guid.Parse(a1)),
                ("bv", Guid.Parse(b.R.VisitSubmissionId!)), ("av", Guid.Parse(a.R.VisitSubmissionId!)) };
            const string Table = "billing_link.submission", Where = "id = @d";
            // 基準（b の中途データを指す削除）は最後に入れる（先に入れると残り、一意に当たる）
            return new Dictionary<string, string?>
            {
                ["other-encounter"] = await InsertCopyAsync(c, tx, Table, Where, ToB(("target_submission_id", "@a1")), p),
                ["points-at-visit"] = await InsertCopyAsync(c, tx, Table, Where, ToB(("target_submission_id", "@bv")), p),
                ["visit-kind-points-at-visit"] = await InsertCopyAsync(c, tx, Table, Where, ToB(("target_submission_id", "@bv"), ("target_kind", "'visit_registration'")), p),
                ["target-kind-null-at-other-visit"] = await InsertCopyAsync(c, tx, Table, Where, ToB(("target_submission_id", "@av"), ("target_kind", "NULL")), p),
                ["target-kind-null"] = await InsertCopyAsync(c, tx, Table, Where, ToB(("target_submission_id", "@b1"), ("target_kind", "NULL")), p),
                ["target-null"] = await InsertCopyAsync(c, tx, Table, Where, ToB(("target_submission_id", "NULL")), p),
                ["target-and-kind-null"] = await InsertCopyAsync(c, tx, Table, Where, ToB(("target_submission_id", "NULL"), ("target_kind", "NULL")), p),
                ["generation-2"] = await InsertCopyAsync(c, tx, Table, Where, ToB(("target_submission_id", "@b1"), ("generation", "2")), p),
                ["visit-link-null"] = await InsertCopyAsync(c, tx, Table, Where, ToB(("target_submission_id", "@b1"), ("visit_link_id", "NULL")), p),
                ["baseline"] = await InsertCopyAsync(c, tx, Table, Where, ToB(("target_submission_id", "@b1")), p),
            };
        });

        Assert.Null(states["baseline"]);
        AssertRejected(states, new Dictionary<string, string[]>
        {
            ["other-encounter"] = Fk,
            ["points-at-visit"] = Fk,
            ["visit-kind-points-at-visit"] = Check,
            ["target-kind-null-at-other-visit"] = Check,
            ["target-kind-null"] = Check,
            ["target-null"] = Check,
            ["target-and-kind-null"] = Check,
            ["generation-2"] = [ForeignKeyViolation, CheckViolation], // 世代の違う行は指せない（previous_generation の CHECK が先に当たってもよい）
            ["visit-link-null"] = Check,
        });
    }

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B19_visit_and_medical_data_rows_cannot_carry_a_target_and_a_second_deletion_of_the_same_generation_is_unique_violation()
    {
        var (a, a1, aDeletion, _, b, b1) = await TwoEncountersAsync();

        var states = await AsAdminAsync(a.S.Tenant.Id, async (c, tx) =>
        {
            var p = new (string, object?)[] { ("d", Guid.Parse(aDeletion)), ("a1", Guid.Parse(a1)), ("b1", Guid.Parse(b1)), ("av", Guid.Parse(a.R.VisitSubmissionId!)),
                ("eb", Guid.Parse(b.EncounterId)) };
            const string Table = "billing_link.submission";
            return new Dictionary<string, string?>
            {
                // 来院の送信に target_* を入れる（idempotency_key と id だけ変える。一意に当たらないよう日付をずらすと別の守りに当たるので、CHECK が先に当たることを使う）
                ["visit-with-target"] = await InsertCopyAsync(c, tx, Table, "id = @av",
                    "id = gen_random_uuid(), idempotency_key = gen_random_uuid(), target_submission_id = @a1, target_kind = 'medical_data'", p),
                ["visit-with-target-kind-only"] = await InsertCopyAsync(c, tx, Table, "id = @av",
                    "id = gen_random_uuid(), idempotency_key = gen_random_uuid(), target_kind = 'medical_data'", p),
                ["md-with-target"] = await InsertCopyAsync(c, tx, Table, "id = @b1",
                    "id = gen_random_uuid(), idempotency_key = gen_random_uuid(), target_submission_id = @a1, target_kind = 'medical_data'", p),
                // 基準：同じ写しで target_* を入れないと、CHECK ではなく一意（同じ受付・種類・世代）に当たる
                ["visit-copy"] = await InsertCopyAsync(c, tx, Table, "id = @av", "id = gen_random_uuid(), idempotency_key = gen_random_uuid()", p),
                ["md-copy"] = await InsertCopyAsync(c, tx, Table, "id = @b1", "id = gen_random_uuid(), idempotency_key = gen_random_uuid()", p),
                ["second-deletion-same-generation"] = await InsertCopyAsync(c, tx, Table, "id = @d", "id = gen_random_uuid(), idempotency_key = gen_random_uuid()", p),
            };
        });

        AssertRejected(states, new Dictionary<string, string[]>
        {
            ["visit-with-target"] = Check,
            ["visit-with-target-kind-only"] = Check,
            ["md-with-target"] = Check,
            ["visit-copy"] = [UniqueViolation],
            ["md-copy"] = [UniqueViolation],
            ["second-deletion-same-generation"] = [UniqueViolation], // 1つの中途データの世代に削除の送信は1つ（試し直しは試行で増やす）
        });
    }

    // ---------- 世代の結び付け（12.4。M3B-20） ----------

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Hazard", "HZ-107")]
    public async Task M3B20_a_new_generation_must_point_at_the_immediately_previous_generation_of_the_same_encounter_and_generation_1_has_none()
    {
        var (a, a1, _, a2, b, b1) = await TwoEncountersAsync();

        var states = await AsAdminAsync(a.S.Tenant.Id, async (c, tx) =>
        {
            var p = new (string, object?)[] { ("a1", Guid.Parse(a1)), ("a2", Guid.Parse(a2)), ("b1", Guid.Parse(b1)), ("eb", Guid.Parse(b.EncounterId)) };
            const string Table = "billing_link.submission", Where = "id = @a2";
            const string Fresh = "id = gen_random_uuid(), idempotency_key = gen_random_uuid()";
            return new Dictionary<string, string?>
            {
                ["two-back"] = await InsertCopyAsync(c, tx, Table, Where, Fresh + ", generation = 3, previous_generation_id = @a1", p),
                ["other-encounter"] = await InsertCopyAsync(c, tx, Table, Where, ToB(("generation", "2"), ("previous_generation_id", "@a1")), p),
                ["generation-2-without-previous"] = await InsertCopyAsync(c, tx, Table, Where, Fresh + ", generation = 3, previous_generation_id = NULL", p),
                ["generation-1-with-previous"] = await InsertCopyAsync(c, tx, Table, "id = @b1", ToB(("generation", "1"), ("previous_generation_id", "@b1")), p),
                ["baseline-other"] = await InsertCopyAsync(c, tx, Table, Where, ToB(("generation", "2"), ("previous_generation_id", "@b1")), p),
                ["baseline"] = await InsertCopyAsync(c, tx, Table, Where, Fresh + ", generation = 3, previous_generation_id = @a2", p),
            };
        });

        Assert.Null(states["baseline"]);
        Assert.Null(states["baseline-other"]);
        AssertRejected(states, new Dictionary<string, string[]>
        {
            ["two-back"] = Fk,
            ["other-encounter"] = Fk,
            ["generation-2-without-previous"] = Check,
            ["generation-1-with-previous"] = Check,
        });
    }

    // ---------- 結果の値と種類の組（12.8） ----------

    [Fact]
    [Trait("Req", "REQ-505-2")]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-107")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B19_result_values_are_bound_to_the_submission_kind_deleted_and_cancelled_cannot_be_written_on_sends_and_accepted_cannot_be_written_on_deletions()
    {
        var (a, a1, aDeletion, _, _, _) = await TwoEncountersAsync();

        var states = await AsAdminAsync(a.S.Tenant.Id, async (c, tx) =>
        {
            var p = new (string, object?)[] { ("d", Guid.Parse(aDeletion)), ("a1", Guid.Parse(a1)), ("av", Guid.Parse(a.R.VisitSubmissionId!)) };
            const string Table = "billing_link.submission_attempt_result";
            // 各送信の最初の試行の結果を、その場で（管理用の接続で）書き換えて CHECK に当てる（同じトランザクションで取り消す）。
            // 実装の PR で直した試験の手立て：はじめは結果の行を消してから写していたが、来院の送信の結果は結び付け（visit_link.source_attempt_id。#430 の
            // ON DELETE RESTRICT の外部キー）が指しているので、消す段で外部キーに当たり（23503）、確かめたい CHECK まで届かなかった。確かめる中身は変えていない。
            async Task<string?> Swap(string submission, string set) =>
                await SqlStateOfAsync(c, tx, $"""
                    UPDATE {Table} SET {set}
                    WHERE (tenant_id, attempt_id) IN (SELECT t.tenant_id, t.id FROM billing_link.submission_attempt t WHERE t.submission_id = {submission} AND t.attempt_number = 1);
                    """, p);
            return new Dictionary<string, string?>
            {
                ["deletion-baseline"] = await Swap("@d", "outcome = 'deleted'"),
                ["deletion-accepted"] = await Swap("@d", "outcome = 'accepted'"),
                ["deletion-found"] = await Swap("@d", "outcome = 'found'"),
                ["deletion-cancelled"] = await Swap("@d", "outcome = 'cancelled'"),
                ["deletion-with-data-ref"] = await Swap("@d", "outcome = 'deleted', external_data_ref = 'QA431REF'"),
                ["md-deleted"] = await Swap("@a1", "outcome = 'deleted'"),
                ["md-cancelled"] = await Swap("@a1", "outcome = 'cancelled'"),
                ["md-still-present"] = await Swap("@a1", "outcome = 'still_present'"),
                ["visit-deleted"] = await Swap("@av", "outcome = 'deleted'"),
                ["visit-cancelled"] = await Swap("@av", "outcome = 'cancelled'"),
                ["outcome-null"] = await Swap("@d", "outcome = NULL"),
            };
        });

        Assert.Null(states["deletion-baseline"]);
        AssertRejected(states, new Dictionary<string, string[]>
        {
            ["deletion-accepted"] = Check,
            ["deletion-found"] = Check,
            ["deletion-cancelled"] = Check,
            ["deletion-with-data-ref"] = Check, // 削除・取消の結果は相手の識別子を持たない（ck_attempt_result_ref）
            ["md-deleted"] = Check,
            ["md-cancelled"] = Check,
            ["md-still-present"] = Check,
            ["visit-deleted"] = Check,
            ["visit-cancelled"] = Check,
            ["outcome-null"] = [CheckViolation, NotNullViolation],
        });
    }

    // ---------- 記録の数の写し（12.3） ----------

    [Fact]
    [Trait("Req", "REQ-505-1")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B17_new_visit_and_medical_data_rows_must_carry_a_record_change_count_of_at_least_1()
    {
        var (a, a1, aDeletion, _, b, _) = await TwoEncountersAsync();
        Assert.True((int?)await ScalarAdminAsync("SELECT record_change_count FROM billing_link.submission WHERE id = @s", ("s", Guid.Parse(a1))) >= 1);
        Assert.True((int?)await ScalarAdminAsync("SELECT record_change_count FROM billing_link.submission WHERE id = @s", ("s", Guid.Parse(a.R.VisitSubmissionId!))) >= 1);

        var states = await AsAdminAsync(a.S.Tenant.Id, async (c, tx) =>
        {
            var p = new (string, object?)[] { ("a1", Guid.Parse(a1)), ("eb", Guid.Parse(b.EncounterId)), ("d", Guid.Parse(aDeletion)) };
            const string Table = "billing_link.submission";
            // 世代は変えない（変えると世代の CHECK に当たる）。CHECK は一意より先に確かめるので、基準（1）は一意に当たり、0・NULL は CHECK に当たる
            const string Fresh = "id = gen_random_uuid(), idempotency_key = gen_random_uuid()";
            return new Dictionary<string, string?>
            {
                ["md-one"] = await InsertCopyAsync(c, tx, Table, "id = @a1", Fresh + ", record_change_count = 1", p),
                ["md-null"] = await InsertCopyAsync(c, tx, Table, "id = @a1", Fresh + ", record_change_count = NULL", p),
                ["md-zero"] = await InsertCopyAsync(c, tx, Table, "id = @a1", Fresh + ", record_change_count = 0", p),
                ["md-negative"] = await InsertCopyAsync(c, tx, Table, "id = @a1", Fresh + ", record_change_count = -1", p),
            };
        });

        AssertRejected(states, new Dictionary<string, string[]>
        {
            ["md-one"] = [UniqueViolation],
            ["md-null"] = Check,
            ["md-zero"] = Check,
            ["md-negative"] = Check,
        });
    }

    // ---------- 取消の送信（12.6） ----------

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B21_a_visit_cancellation_row_must_carry_a_reason_and_the_visit_link_of_its_encounter()
    {
        var r = await Ready431Async(prescriptions: _ => [], withAppointment: true);
        await VoidRecordAsync(r, r.RecordVersionId);
        Respond("CancelVisitAsync", "Rejected", "90"); // 受付を残す（行だけが要る）
        Assert.Equal(HttpStatusCode.OK, (await CancelReceiptVisitAsync(r)).StatusCode);
        var cancellation = (await CancellationOfAsync(r.EncounterId))!;
        var other = await Ready431Async(setup: r.S, masters: r.R.M, prescriptions: _ => [], person: 2);

        var states = await AsAdminAsync(r.S.Tenant.Id, async (c, tx) =>
        {
            var p = new (string, object?)[] { ("cx", Guid.Parse(cancellation)), ("eb", Guid.Parse(other.EncounterId)) };
            const string Table = "billing_link.submission";
            return new Dictionary<string, string?>
            {
                ["reason-null"] = await InsertCopyAsync(c, tx, Table, "id = @cx", ToB(("cancellation_reason", "NULL")), p),
                ["reason-blank"] = await InsertCopyAsync(c, tx, Table, "id = @cx", ToB(("cancellation_reason", "'　'")), p),
                ["visit-link-null"] = await InsertCopyAsync(c, tx, Table, "id = @cx", ToB(("visit_link_id", "NULL")), p),
                ["other-patient"] = await InsertCopyAsync(c, tx, Table, "id = @cx", ToB(("patient_id", $"'{r.PatientId}'::uuid")), p),
                ["generation-2"] = await InsertCopyAsync(c, tx, Table, "id = @cx", ToB(("generation", "2")), p),
                ["baseline"] = await InsertCopyAsync(c, tx, Table, "id = @cx", ToB(), p),
            };
        });

        Assert.Null(states["baseline"]);
        AssertRejected(states, new Dictionary<string, string[]>
        {
            ["reason-null"] = Check,
            ["reason-blank"] = Check,
            ["visit-link-null"] = Check,
            ["other-patient"] = Fk,
            ["generation-2"] = [CheckViolation, ForeignKeyViolation],
        });
    }

    [Fact]
    [Trait("Req", "REQ-505-4")]
    [Trait("Hazard", "HZ-123")]
    public async Task M3B21_rows_other_than_visit_cancellations_cannot_carry_a_cancellation_reason()
    {
        // 実装の PR で足した（PR #476 のセキュリティの推奨。取消以外の行に理由（患者の事情を含みうる文）を残さない）
        var (a, a1, aDeletion, _, _, _) = await TwoEncountersAsync();
        var states = await AsAdminAsync(a.S.Tenant.Id, async (c, tx) =>
        {
            var p = new (string, object?)[] { ("a1", Guid.Parse(a1)), ("d", Guid.Parse(aDeletion)), ("av", Guid.Parse(a.R.VisitSubmissionId!)) };
            const string Table = "billing_link.submission";
            const string Fresh = "id = gen_random_uuid(), idempotency_key = gen_random_uuid()";
            return new Dictionary<string, string?>
            {
                ["md-baseline"] = await InsertCopyAsync(c, tx, Table, "id = @a1", Fresh, p),
                ["md-with-reason"] = await InsertCopyAsync(c, tx, Table, "id = @a1", Fresh + ", cancellation_reason = '架空の理由'", p),
                ["deletion-with-reason"] = await InsertCopyAsync(c, tx, Table, "id = @d", Fresh + ", cancellation_reason = '架空の理由'", p),
                ["visit-with-reason"] = await InsertCopyAsync(c, tx, Table, "id = @av", Fresh + ", cancellation_reason = '架空の理由'", p),
            };
        });

        AssertRejected(states, new Dictionary<string, string[]>
        {
            ["md-baseline"] = [UniqueViolation], // 理由を入れなければ CHECK でなく一意に当たる（基準）
            ["md-with-reason"] = Check,
            ["deletion-with-reason"] = Check,
            ["visit-with-reason"] = Check,
        });
    }

    // ---------- 「レセコンで直した」の記録（12.5） ----------

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B18_a_manual_resolution_row_binds_kind_submission_and_visit_link_and_null_combinations_do_not_slip_through()
    {
        var (a, a1, _, a2, b, b1) = await TwoEncountersAsync();
        await CorrectRecordAsync(a, a.RecordVersionId);
        await FixedAtReceiptOkAsync(a, a2);
        var resolution = (string)(await ScalarAdminAsync("SELECT id::text FROM billing_link.manual_resolution WHERE encounter_id = @e", ("e", Guid.Parse(a.EncounterId))))!;

        var states = await AsAdminAsync(a.S.Tenant.Id, async (c, tx) =>
        {
            var p = new (string, object?)[] { ("m", Guid.Parse(resolution)), ("a1", Guid.Parse(a1)), ("b1", Guid.Parse(b1)), ("eb", Guid.Parse(b.EncounterId)) };
            const string Table = "billing_link.manual_resolution", Where = "id = @m";
            const string Fresh = "id = gen_random_uuid()";
            return new Dictionary<string, string?>
            {
                ["baseline"] = await InsertCopyAsync(c, tx, Table, Where, Fresh, p),
                ["submission-null"] = await InsertCopyAsync(c, tx, Table, Where, Fresh + ", submission_id = NULL", p),
                ["kind-null"] = await InsertCopyAsync(c, tx, Table, Where, Fresh + ", kind = NULL", p),
                ["kind-unknown"] = await InsertCopyAsync(c, tx, Table, Where, Fresh + ", kind = 'made_up'", p),
                ["cancelled-kind-with-submission"] = await InsertCopyAsync(c, tx, Table, Where, Fresh + ", kind = 'receipt_visit_cancelled_at_receipt'", p),
                ["cancelled-kind-without-link"] = await InsertCopyAsync(c, tx, Table, Where, Fresh + ", kind = 'receipt_visit_cancelled_at_receipt', submission_id = NULL, visit_link_id = NULL", p),
                ["fixed-with-visit-link"] = await InsertCopyAsync(c, tx, Table, Where,
                    Fresh + ", visit_link_id = (SELECT v.id FROM billing_link.visit_link v WHERE v.encounter_id = qa430_copy.encounter_id)", p),
                ["other-encounter-submission"] = await InsertCopyAsync(c, tx, Table, Where, Fresh + ", submission_id = @b1", p),
                ["record-count-null"] = await InsertCopyAsync(c, tx, Table, Where, Fresh + ", record_change_count = NULL", p),
                ["prescriptions-null"] = await InsertCopyAsync(c, tx, Table, Where, Fresh + ", prescription_versions = NULL", p),
                ["note-201"] = await InsertCopyAsync(c, tx, Table, Where, Fresh + ", note = repeat('架', 201)", p),
                ["note-control"] = await InsertCopyAsync(c, tx, Table, Where, Fresh + ", note = 'a' || chr(7)", p),
            };
        });

        Assert.Null(states["baseline"]);
        AssertRejected(states, new Dictionary<string, string[]>
        {
            ["submission-null"] = Check,
            ["kind-null"] = [CheckViolation, NotNullViolation],
            ["kind-unknown"] = Check,
            ["cancelled-kind-with-submission"] = Check,
            ["cancelled-kind-without-link"] = Check,
            ["fixed-with-visit-link"] = Check,
            ["other-encounter-submission"] = Fk,
            ["record-count-null"] = Check,
            ["prescriptions-null"] = Check,
            ["note-201"] = Check,
            ["note-control"] = Check,
        });
    }

    // ---------- 表の性格と権限 ----------

    [Fact]
    [Trait("Req", "REQ-505-3")]
    [Trait("Hazard", "HZ-111")]
    public async Task M3B18_the_manual_resolution_table_is_append_only_for_the_app_with_row_level_security_forced()
    {
        _ = await SetUpReceptionAsync();
        Assert.Equal(true, await ScalarAdminAsync("SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'billing_link.manual_resolution'::regclass"));
        foreach (var privilege in new[] { "UPDATE", "DELETE", "TRUNCATE" })
            Assert.Equal(false, await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', 'billing_link.manual_resolution', '{privilege}')"));
        Assert.Equal(false, await ScalarAdminAsync("SELECT has_any_column_privilege('zero_app', 'billing_link.manual_resolution', 'UPDATE')"));
        foreach (var privilege in new[] { "SELECT", "INSERT" })
            Assert.Equal(true, await ScalarAdminAsync($"SELECT has_table_privilege('zero_app', 'billing_link.manual_resolution', '{privilege}')"));
        Assert.Contains("billing_link.manual_resolution", Zero.Modules.BillingLink.BillingLinkModule.AppendOnlyTables); // 起動時の確かめに載せる
    }
}
