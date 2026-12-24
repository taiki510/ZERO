using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.CareSupport;

/// <summary>
/// #587（リスクA。患者の取り違えの中核）の受入試験。実装より先に qa が書いた。
/// 設計：docs/specs/care-followup.md 5.2（identity_birth_date）・5.3・6.7（本人の照らし）・12.11 の8（unreadableReason）、
/// docs/specs/tenant-export.md 17.2 の (3)・17.10 の4、ADR-0044。
///
/// 受入条件（設計メモから写した。試験の名前の先頭の AC 番号と対応する）：
///  AC1 登録のときに確かめた生年月日（confirmedBirthDate）を care.enrollment.identity_birth_date（date NULL）に持つ。新しい登録では必ず入る。
///  AC2 連携元を読むたびに、連携元の患者の生年月日と identity_birth_date を照らす。合えば今までどおり読める（照らしが正しい本人を止めない）。
///  AC3 合わなければ、抽出で last_source_state=identity_mismatch、unreadable と数え、作業を作らず、開いた作業を閉じない。「台帳の要確認」に出す。
///  AC4 抽出の前でも、GET /tasks・GET /tasks/{id}・POST /enrollments/search で、patient.readable=false・unreadableReason=identity-mismatch とし、
///      別の人の氏名・電話番号・生年月日・予定・受診を返さない。
///  AC5 identity_birth_date が NULL の古い登録は identity_unconfirmed（本人でも読めるとしない）。
///  AC6 連携元の値が変わっても identity_birth_date を書き換えない。連携元が元に戻れば readable に戻り、登録し直して古い登録を終えれば欄から消える。
///  AC7 照らしの値は医療機関ごとの登録の値で、別の医療機関の同じ患者番号の登録と混ざらない。
///  AC8 identity_birth_date は応答・ログ・監査記録に出ない（#585 のセキュリティ確認の推奨）。
///  AC9 操作の順番を乱数（種を固定）で入れ替えても、照らしに合わない登録の別の人の氏名・電話番号が出ず、作業が作られない（design-and-verification.md 3.5）。
///
/// 推測した点（設計メモが決めていない。食い違えば試験か設計メモを直す）：
///  - GET /tasks の行の患者は items[].patient、GET /tasks/{id} は patient と最上位の phone（いまの実装の形）。unreadableReason は patient の中（12.11 の8）。
///  - 「台帳の要確認」の行の状態は state（DB の値 identity_mismatch・identity_unconfirmed と同じ文字列。CareTestBase の G4・G5）。
///  - 古い登録（列を足す移行より前）は、試験では管理用の接続で identity_birth_date を NULL にして作る（台帳の書き換えの守りのトリガーを、その接続だけ止める）。
///  - POST /enrollments/search が連携元の患者の表示を返すか（6.7 は「連携元を読むたびに」と書くが 8.1 の応答に表示がない）は決まっていないので、
///    別の人の情報が出ないことと lastSourceState だけを確かめる。
///  - 連携元の患者に生年月日がない・日付の一部しかない（"1982"・"1982-11"）ときは、比べられない＝本人と確かめられないので、
///    identity_mismatch（unreadableReason=identity-mismatch）とする（6.7 は決めていない。#596 の臨床安全レビュー必須1）。中心の確かめは、
///    readable にならず、別の人の氏名・電話番号が出ず、抽出で作業を作らず閉じないこと。
/// </summary>
[Trait("Issue", "587")]
public sealed class Issue587IdentityBirthDateAcceptanceTests : CareTestBase
{
    private const string EnrolledBirth = "1975-06-15"; // PatientResource の既定。登録で確かめた日
    private const string OtherBirth = "1982-11-03";
    private const string OtherName = "別人　試験花子";
    private const string OtherPhone = "000-9999-0587";
    private const string Number = "P-0002";

    /// <summary>連携元で、同じ患者番号（同じリソース）が別の架空の人を指すようにする（番号の使い回し・取り込み先の構成の誤りの代わり）。</summary>
    private static JsonObject OtherPerson(string id = "pt-2", string number = Number, string birth = OtherBirth, string name = OtherName, string phone = OtherPhone)
    {
        var resource = PatientResource(id, number, name: name, birth: birth);
        resource["gender"] = "female";
        resource["telecom"] = new JsonArray(new JsonObject { ["system"] = "phone", ["value"] = phone });
        return resource;
    }

    private async Task<object?> IdentityBirthDateAsync(Ctx c, string number) =>
        await Db("SELECT identity_birth_date FROM care.enrollment WHERE tenant_id=@t AND patient_key_value=@v AND status='active'", ("t", c.Tenant.Id), ("v", number));

    private async Task<string?> SourceStateAsync(Ctx c, string number) =>
        (string?)await Db("SELECT last_source_state FROM care.enrollment WHERE tenant_id=@t AND patient_key_value=@v AND status='active'", ("t", c.Tenant.Id), ("v", number));

    private async Task<long> LastRunUnreadableAsync(Ctx c) =>
        await Count("SELECT unreadable_count FROM care.extraction_run WHERE tenant_id=@t ORDER BY run_at DESC LIMIT 1", ("t", c.Tenant.Id));

    /// <summary>列を足す移行より前の登録を作る（identity_birth_date を NULL にする）。台帳の守りのトリガーはこの接続だけで止める。</summary>
    private async Task MakeLegacyAsync(Ctx c, string number) =>
        await Db("""
            BEGIN;
            SET LOCAL session_replication_role = replica;
            UPDATE care.enrollment SET identity_birth_date = NULL WHERE tenant_id=@t AND patient_key_value=@v AND status='active';
            COMMIT;
            """, ("t", c.Tenant.Id), ("v", number));

    private async Task<JsonNode> DetailAsync(Ctx c, Guid taskId, TestStaff? by = null)
    {
        var response = await (await As(by ?? c.NurseA)).GetAsync($"{Care}/tasks/{taskId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    private async Task<JsonNode> SearchAsync(Ctx c, string number)
    {
        var response = await (await As(c.NurseA)).PostAsync($"{Care}/enrollments/search", new JsonObject { ["patientKey"] = Key(number) });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response))!;
    }

    private static JsonNode RowOf(JsonNode list, Guid taskId) =>
        list[ItemsField]!.AsArray().Single(r => string.Equals((string?)r!["taskId"], taskId.ToString(), StringComparison.OrdinalIgnoreCase))!;

    /// <summary>読めない患者の表示：患者番号だけ。別の人の情報（氏名・電話番号・生年月日）も、登録の照らしの値も出ない。</summary>
    private static void AssertHidesOtherPerson(string raw, string where)
    {
        Assert.False(raw.Contains(OtherName, StringComparison.Ordinal), $"{where} に別の人の氏名が出た");
        Assert.False(raw.Contains(OtherPhone, StringComparison.Ordinal), $"{where} に別の人の電話番号が出た");
        Assert.False(raw.Contains(OtherBirth, StringComparison.Ordinal), $"{where} に別の人の生年月日が出た");
        Assert.False(raw.Contains(EnrolledBirth, StringComparison.Ordinal), $"{where} に登録の照らしの値（identity_birth_date）が出た");
    }

    private static void AssertUnreadablePatient(JsonNode patient, string reason, string where)
    {
        Assert.True((bool?)patient["readable"] == false, $"{where} の patient.readable が false でない");
        Assert.Equal(reason, (string?)patient["unreadableReason"]);
        Assert.Null(patient["name"]?.GetValue<string?>());
        Assert.Null(patient["kana"]?.GetValue<string?>());
        Assert.Equal(Number, (string?)patient["patientKey"]?["value"]); // 患者番号だけは出す（職員が連携元で確かめるため）
    }

    private static void AssertNoSourceFacts(JsonNode detail)
    {
        Assert.Null(detail["phone"]?.GetValue<string?>());
        Assert.Null(detail["lastVisitDate"]?.GetValue<string?>());
        Assert.Null(detail["lastAppointment"]);
        Assert.Empty(detail["appointments"]?.AsArray() ?? new JsonArray());
    }

    // ---- AC1 列を持ち、登録のときに確かめた日が入る ----

    [Fact]
    public async Task AC1_enrollment_stores_the_confirmed_birth_date_in_identity_birth_date_as_nullable_date_column()
    {
        var type = await Db("""
            SELECT data_type || '/' || is_nullable FROM information_schema.columns
            WHERE table_schema='care' AND table_name='enrollment' AND column_name='identity_birth_date'
            """);
        Assert.Equal("date/YES", type);

        var c = await SetUpCareAsync();
        await SetUpCase02Async(c);
        Assert.Equal(new DateOnly(1975, 6, 15), DateOnlyOf(await IdentityBirthDateAsync(c, Number)));
    }

    [Fact]
    public async Task AC1_new_enrollment_without_confirmed_birth_date_is_rejected_and_writes_nothing()
    {
        var c = await SetUpCareAsync();
        await PutSourceAsync(c, PatientResource("pt-2", Number));
        var before = await TablesRowCountAsync(c);
        // 確かめはしたうえで、生年月日だけを送らない（#557 で必須の項目が増えたので、ほかの項目がないための 400 と取り違えないようにした）
        var browser = await As(c.NurseA);
        var body = await EnrollBodyAsync(browser, Number);
        Assert.True(body.Remove("confirmedBirthDate"));
        var response = await EnrollmentSteps.SendEnrollAsync(browser, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(["confirmedBirthDate"], JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!["errors"]!.AsObject().Select(e => e.Key));
        Assert.Equal(before, await TablesRowCountAsync(c));
        Assert.Equal(0, await Count("SELECT count(*) FROM care.enrollment WHERE tenant_id=@t AND identity_birth_date IS NULL", ("t", c.Tenant.Id)));
    }

    // ---- AC2 合っていれば今までどおり ----

    [Fact]
    public async Task AC2_same_person_with_matching_birth_date_stays_readable_in_extraction_list_and_detail()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        Assert.Equal("readable", await SourceStateAsync(c, Number));
        var detail = await DetailAsync(c, taskId);
        Assert.True((bool?)detail["patient"]!["readable"] == true);
        Assert.Null(detail["patient"]!["unreadableReason"]?.GetValue<string?>());
        Assert.Equal("000-0000-0002", (string?)detail["phone"]);
        Assert.True((bool?)RowOf(await ListTasksAsync(c, c.NurseA), taskId)["patient"]!["readable"] == true);
    }

    // ---- AC3 抽出で identity_mismatch ----

    [Fact]
    public async Task AC3_extraction_marks_identity_mismatch_creates_no_task_and_lists_for_review_without_other_persons_name()
    {
        var c = await SetUpCareAsync();
        await SetUpCase02Async(c);
        var d0 = Today();
        // 最初の作業ができる前に、同じ番号が別の人を指すようになる（予定の取り消しもその後に起きる）
        await PutSourceAsync(c, OtherPerson());
        AdvanceDays(21);
        await PutSourceAsync(c, AppointmentResource("ap-2-28", "pt-2", "cancelled", d0.AddDays(28), cancelReason: "患者の都合"));
        AdvanceDays(21);
        await ExtractOkAsync(c);

        Assert.Equal("identity_mismatch", await SourceStateAsync(c, Number));
        Assert.Equal(0, await TaskCountAsync(c, Number)); // 別の人に対して作業を作らない
        Assert.Equal(1, await LastRunUnreadableAsync(c));

        var list = await ListTasksAsync(c, c.NurseA);
        var review = list[NeedsCheckField]!.AsArray().Single(r => (string?)r!["patientKey"]?["value"] == Number)!;
        Assert.Equal("identity_mismatch", (string?)review["state"]);
        AssertHidesOtherPerson(RawText(list), "一覧（台帳の要確認を含む）");
    }

    [Fact]
    public async Task AC3_extraction_after_mismatch_keeps_open_task_open_and_marks_it_unreadable()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var version = await TaskVersionAsync(c, taskId);
        await PutSourceAsync(c, OtherPerson());
        AdvanceDays(1);
        await ExtractOkAsync(c);

        Assert.Equal("identity_mismatch", await SourceStateAsync(c, Number));
        Assert.Equal("open", await TaskStatusAsync(c, taskId)); // 閉じもしない
        Assert.Equal(version, await TaskVersionAsync(c, taskId));
        Assert.Equal("unreadable", await Db("SELECT last_match_state FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.Equal(1, await OpenTaskCountAsync(c, Number)); // 新しい作業も作らない
    }

    // ---- AC3・AC4 連携元の生年月日がない・一部しかないときも素通りしない（#596 の臨床安全レビュー必須1） ----

    /// <summary>同じ番号の別の人。生年月日がない（null）か、日付の一部しかない。</summary>
    private static JsonObject OtherPersonWithBirth(string? birth)
    {
        var other = OtherPerson();
        if (birth is null) other.Remove("birthDate");
        else other["birthDate"] = birth;
        return other;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1982")]
    [InlineData("1982-11")]
    public async Task AC4_source_patient_without_full_birth_date_is_not_readable_before_extraction_and_open_task_is_not_closed(string? birth)
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        var version = await TaskVersionAsync(c, taskId);
        // 別の人の受診があり、照らしが素通りすると「条件に当たらなくなった」と読まれる形にする
        await PutSourceAsync(c, OtherPersonWithBirth(birth), EncounterResource("enc-other", "pt-2", "finished", Today()));

        var detail = await DetailAsync(c, taskId);
        AssertUnreadablePatient(detail["patient"]!, "identity-mismatch", $"作業の詳細（生年月日 {birth ?? "なし"}）");
        AssertNoSourceFacts(detail);
        AssertHidesOtherPerson(RawText(detail), "作業の詳細");
        var list = await ListTasksAsync(c, c.NurseA);
        AssertUnreadablePatient(RowOf(list, taskId)["patient"]!, "identity-mismatch", "一覧の行");
        AssertHidesOtherPerson(RawText(list), "一覧");

        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal("identity_mismatch", await SourceStateAsync(c, Number));
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        Assert.Equal(version, await TaskVersionAsync(c, taskId));
        Assert.Equal("unreadable", await Db("SELECT last_match_state FROM care.task WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", taskId)));
        Assert.Equal(1, await TaskCountAsync(c, Number));
        AssertHidesOtherPerson(RawText(await ListTasksAsync(c, c.NurseA)), "抽出の後の一覧");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1982")]
    [InlineData("1982-11")]
    public async Task AC3_source_patient_without_full_birth_date_creates_no_task_in_extraction(string? birth)
    {
        var c = await SetUpCareAsync();
        await SetUpCase02Async(c);
        var d0 = Today();
        await PutSourceAsync(c, OtherPersonWithBirth(birth));
        AdvanceDays(21);
        await PutSourceAsync(c, AppointmentResource("ap-2-28", "pt-2", "cancelled", d0.AddDays(28), cancelReason: "患者の都合"));
        AdvanceDays(21);
        await ExtractOkAsync(c);

        Assert.Equal("identity_mismatch", await SourceStateAsync(c, Number));
        Assert.Equal(0, await TaskCountAsync(c, Number));
        Assert.Equal(1, await LastRunUnreadableAsync(c));
    }

    // ---- AC4 抽出を待たずに、読むたびに照らす ----

    [Fact]
    public async Task AC4_task_detail_read_before_any_extraction_after_mismatch_returns_identity_mismatch_and_no_other_persons_data()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        // 取り込みの直後・番号の使い回しの直後と同じ：抽出をまだ流していない
        await PutSourceAsync(c, OtherPerson(),
            AppointmentResource("ap-other", "pt-2", "booked", Today().AddDays(3)),
            EncounterResource("enc-other", "pt-2", "finished", Today()));
        var detail = await DetailAsync(c, taskId);
        AssertUnreadablePatient(detail["patient"]!, "identity-mismatch", "作業の詳細");
        AssertNoSourceFacts(detail);
        AssertHidesOtherPerson(RawText(detail), "作業の詳細");
        Assert.DoesNotContain("ap-other", RawText(detail), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AC4_task_list_row_after_mismatch_returns_identity_mismatch_and_no_other_persons_name_or_dates()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        await PutSourceAsync(c, OtherPerson(), EncounterResource("enc-other", "pt-2", "finished", Today()));
        var list = await ListTasksAsync(c, c.NurseA);
        var row = RowOf(list, taskId);
        AssertUnreadablePatient(row["patient"]!, "identity-mismatch", "一覧の行");
        Assert.Null(row["lastVisitDate"]?.GetValue<string?>());
        Assert.Null(row["lastAppointment"]);
        AssertHidesOtherPerson(RawText(list), "一覧");
    }

    [Fact]
    public async Task AC4_enrollment_search_after_mismatch_shows_no_other_persons_data_and_reports_identity_mismatch_after_extraction()
    {
        var c = await SetUpCareAsync();
        await OpenCase02TaskAsync(c);
        await PutSourceAsync(c, OtherPerson());
        AssertHidesOtherPerson(RawText(await SearchAsync(c, Number)), "台帳の検索（抽出の前）");
        AdvanceDays(1);
        await ExtractOkAsync(c);
        var search = await SearchAsync(c, Number);
        AssertHidesOtherPerson(RawText(search), "台帳の検索（抽出の後）");
        Assert.Equal("identity_mismatch", (string?)search[ItemsField]!.AsArray().Single()!["lastSourceState"]);
    }

    // ---- AC5 値のない古い登録 ----

    [Fact]
    public async Task AC5_legacy_enrollment_without_identity_birth_date_is_identity_unconfirmed_even_for_the_same_person()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        await MakeLegacyAsync(c, Number);
        Assert.Null(await IdentityBirthDateAsync(c, Number));

        // 抽出の前の読み：本人のままでも、確かめの記録がないので表示しない
        var detail = await DetailAsync(c, taskId);
        AssertUnreadablePatient(detail["patient"]!, "identity-unconfirmed", "作業の詳細");
        AssertNoSourceFacts(detail);
        Assert.DoesNotContain("架空　患者S02", RawText(detail), StringComparison.Ordinal);
        AssertUnreadablePatient(RowOf(await ListTasksAsync(c, c.NurseA), taskId)["patient"]!, "identity-unconfirmed", "一覧の行");

        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal("identity_unconfirmed", await SourceStateAsync(c, Number));
        Assert.Equal("open", await TaskStatusAsync(c, taskId));
        Assert.Equal(1, await OpenTaskCountAsync(c, Number));
        Assert.Equal(1, await LastRunUnreadableAsync(c));
        var review = (await ListTasksAsync(c, c.NurseA))[NeedsCheckField]!.AsArray().Single(r => (string?)r!["patientKey"]?["value"] == Number)!;
        Assert.Equal("identity_unconfirmed", (string?)review["state"]);
        Assert.Equal("identity_unconfirmed", (string?)(await SearchAsync(c, Number))[ItemsField]!.AsArray().Single()!["lastSourceState"]);
    }

    [Fact]
    public async Task AC5_legacy_enrollment_without_open_task_creates_no_task_in_extraction()
    {
        var c = await SetUpCareAsync();
        await SetUpCase02Async(c);
        await MakeLegacyAsync(c, Number);
        var d0 = Today();
        AdvanceDays(21);
        await PutSourceAsync(c, AppointmentResource("ap-2-28", "pt-2", "cancelled", d0.AddDays(28), cancelReason: "患者の都合"));
        AdvanceDays(21);
        await ExtractOkAsync(c);
        Assert.Equal("identity_unconfirmed", await SourceStateAsync(c, Number));
        Assert.Equal(0, await TaskCountAsync(c, Number));
    }

    // ---- AC6 書き換えない、戻れば読める、登録し直せば消える ----

    [Fact]
    public async Task AC6_identity_birth_date_is_not_rewritten_by_source_changes_and_state_returns_to_readable_when_source_is_restored()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        await PutSourceAsync(c, OtherPerson());
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal("identity_mismatch", await SourceStateAsync(c, Number));
        Assert.Equal(new DateOnly(1975, 6, 15), DateOnlyOf(await IdentityBirthDateAsync(c, Number))); // 連携元の値で書き換えない

        // 連携元で元の人に戻った（誤りの訂正）。次の抽出で readable に戻り、欄から消える
        await PutSourceAsync(c, PatientResource("pt-2", Number));
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal("readable", await SourceStateAsync(c, Number));
        Assert.Equal(new DateOnly(1975, 6, 15), DateOnlyOf(await IdentityBirthDateAsync(c, Number)));
        var list = await ListTasksAsync(c, c.NurseA);
        Assert.DoesNotContain(Number, RawText(list[NeedsCheckField]!), StringComparison.Ordinal);
        Assert.True((bool?)(await DetailAsync(c, taskId))["patient"]!["readable"] == true);
    }

    [Fact]
    public async Task AC6_staff_reenrolls_with_correct_key_and_ends_old_enrollment_then_old_leaves_review_and_new_is_readable()
    {
        var c = await SetUpCareAsync();
        await SetUpCase02Async(c);
        await ExtractOkAsync(c);
        // 連携元で番号が付け直され、元の人は P-0099、P-0002 は別の人になった
        await PutSourceAsync(c, OtherPerson("pt-x", Number), PatientResource("pt-2", "P-0099"));
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal("identity_mismatch", await SourceStateAsync(c, Number));

        await EnrollOkAsync(c, "P-0099", EnrolledBirth);
        var oldId = (Guid)(await Db("SELECT id FROM care.enrollment WHERE tenant_id=@t AND patient_key_value=@v AND status='active'", ("t", c.Tenant.Id), ("v", Number)))!;
        var version = Convert.ToInt32(await Db("SELECT version FROM care.enrollment WHERE tenant_id=@t AND id=@i", ("t", c.Tenant.Id), ("i", oldId)), CultureInfo.InvariantCulture);
        var end = await (await As(c.NurseA)).PostAsync($"{Care}/enrollments/{oldId}/end", new JsonObject
        {
            ["patientKey"] = Key(Number), ["expectedVersion"] = version, ["reason"] = "other", ["note"] = "連携元で番号の付け直し。P-0099 で登録し直した",
        });
        Assert.Equal(HttpStatusCode.OK, end.StatusCode);
        AdvanceDays(1);
        await ExtractOkAsync(c);
        Assert.Equal("readable", await SourceStateAsync(c, "P-0099"));
        var review = RawText((await ListTasksAsync(c, c.NurseA))[NeedsCheckField]!);
        Assert.DoesNotContain(Number, review, StringComparison.Ordinal);
        Assert.DoesNotContain("P-0099", review, StringComparison.Ordinal);
    }

    // ---- AC7 医療機関の分離 ----

    [Fact]
    public async Task AC7_same_patient_number_in_two_tenants_is_checked_against_each_tenants_own_enrollment()
    {
        var a = await SetUpCareAsync(TenantCode1, "架空第一クリニック", "a");
        var b = await SetUpCareAsync(TenantCode2, "架空第二クリニック", "b");
        await PutSourceAsync(a, PatientResource("pt-2", Number), EncounterResource("enc-a", "pt-2", "finished", Today()));
        await PutSourceAsync(b, OtherPerson(), EncounterResource("enc-b", "pt-2", "finished", Today()));
        await UseC2Async(a, 5);
        await UseC2Async(b, 5);
        await EnrollOkAsync(a, Number, EnrolledBirth);
        await EnrollOkAsync(b, Number, OtherBirth);
        AdvanceDays(6);
        await ExtractOkAsync(a);
        await ExtractOkAsync(b);

        Assert.Equal("readable", await SourceStateAsync(a, Number));
        Assert.Equal("readable", await SourceStateAsync(b, Number));
        var detailA = await DetailAsync(a, await OpenTaskIdAsync(a, Number));
        var detailB = await DetailAsync(b, await OpenTaskIdAsync(b, Number));
        Assert.Equal("000-0000-0002", (string?)detailA["phone"]);
        Assert.DoesNotContain(OtherName, RawText(detailA), StringComparison.Ordinal);
        Assert.Equal(OtherPhone, (string?)detailB["phone"]);
        Assert.Equal(DateOnly.Parse(OtherBirth, CultureInfo.InvariantCulture), DateOnlyOf(await IdentityBirthDateAsync(b, Number)));
        Assert.Equal(DateOnly.Parse(EnrolledBirth, CultureInfo.InvariantCulture), DateOnlyOf(await IdentityBirthDateAsync(a, Number)));
    }

    // ---- AC8 照らしの値が応答・ログ・監査に出ない ----

    [Fact]
    public async Task AC8_identity_birth_date_never_appears_in_responses_logs_or_audit_when_it_differs_from_source()
    {
        var c = await SetUpCareAsync();
        var taskId = await OpenCase02TaskAsync(c);
        await PutSourceAsync(c, OtherPerson());
        var raw = new List<string>
        {
            RawText(await DetailAsync(c, taskId)),
            RawText(await ListTasksAsync(c, c.NurseA)),
            RawText(await SearchAsync(c, Number)),
        };
        AdvanceDays(1);
        var run = await ExtractAsync(c);
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        raw.Add(await run.Content.ReadAsStringAsync(Ct));
        raw.Add(RawText(await ListTasksAsync(c, c.NurseA)));
        raw.Add(RawText(await SearchAsync(c, Number)));
        var conditions = await (await As(c.NurseA)).GetAsync($"{Care}/conditions");
        raw.Add(await conditions.Content.ReadAsStringAsync(Ct));
        foreach (var text in raw) AssertHidesOtherPerson(text, "応答");

        var logs = string.Join("\n", Logs.Lines);
        Assert.DoesNotContain(EnrolledBirth, logs, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherBirth, logs, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherName, logs, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherPhone, logs, StringComparison.Ordinal);
        var audit = await Db("SELECT string_agg(row_to_json(a)::text, ' ') FROM audit.audit_entry a WHERE tenant_id=@t", ("t", c.Tenant.Id)) as string ?? "";
        Assert.DoesNotContain(EnrolledBirth, audit, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherBirth, audit, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherName, audit, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherPhone, audit, StringComparison.Ordinal);
    }

    // ---- AC9 乱数の順番（3.5） ----

    private enum Person { Original, Other, Legacy }

    [Theory]
    [InlineData(587)]
    [InlineData(5871)]
    [InlineData(58702)]
    public async Task AC9_random_operation_order_never_shows_other_persons_data_or_creates_task_for_unconfirmed_identity(int seed)
    {
        var random = new Random(seed);
        var c = await SetUpCareAsync();
        string[] numbers = ["P-0002", "P-0003", "P-0004"];
        string Id(string n) => $"pt-{n[^1]}";
        string OtherNameOf(string n) => $"別人　試験{n[^1]}";
        string OtherPhoneOf(string n) => $"000-9999-000{n[^1]}";
        var d0 = Today();
        await PutSourceAsync(c, numbers.SelectMany(n => new[] { PatientResource(Id(n), n), EncounterResource($"enc-{n}", Id(n), "finished", d0) }).ToArray());
        await UseC2Async(c, 5);
        foreach (var n in numbers) await EnrollOkAsync(c, n, EnrolledBirth);
        var state = numbers.ToDictionary(n => n, _ => Person.Original);
        var sourceIsOther = numbers.ToDictionary(n => n, _ => false);
        var log = new List<string>();
        string Where() => $"種 {seed}、操作の列：{string.Join(" → ", log)}";

        for (var step = 0; step < 30; step++)
        {
            var n = numbers[random.Next(numbers.Length)];
            switch (random.Next(7))
            {
                case 0: // 同じ番号が別の人を指す
                    log.Add($"別人({n})");
                    await PutSourceAsync(c, OtherPerson(Id(n), n, OtherBirth, OtherNameOf(n), OtherPhoneOf(n)));
                    sourceIsOther[n] = true;
                    break;
                case 1: // 連携元が元の人に戻る
                    log.Add($"戻す({n})");
                    await PutSourceAsync(c, PatientResource(Id(n), n));
                    sourceIsOther[n] = false;
                    break;
                case 2 when state[n] != Person.Legacy && random.Next(3) == 0: // 古い登録（まれに）
                    log.Add($"古い登録({n})");
                    await MakeLegacyAsync(c, n);
                    state[n] = Person.Legacy;
                    break;
                case 3:
                    log.Add("日を進める");
                    AdvanceDays(random.Next(1, 4));
                    break;
                default:
                    log.Add("抽出");
                    var tasksBefore = numbers.ToDictionary(x => x, x => 0L);
                    foreach (var x in numbers) tasksBefore[x] = await TaskCountAsync(c, x);
                    var openBefore = numbers.ToDictionary(x => x, _ => 0L);
                    foreach (var x in numbers) openBefore[x] = await OpenTaskCountAsync(c, x);
                    await ExtractOkAsync(c);
                    foreach (var x in numbers)
                    {
                        var expected = state[x] == Person.Legacy ? "identity_unconfirmed" : sourceIsOther[x] ? "identity_mismatch" : "readable";
                        Assert.True(expected == await SourceStateAsync(c, x), $"{x} の last_source_state が {expected} でない。{Where()}");
                        if (expected != "readable")
                        {
                            Assert.True(tasksBefore[x] == await TaskCountAsync(c, x), $"本人を確かめられない {x} に作業ができた。{Where()}");
                            Assert.True(openBefore[x] == await OpenTaskCountAsync(c, x), $"本人を確かめられない {x} の作業が閉じられた。{Where()}");
                        }
                    }
                    break;
            }

            // どの時点の読みでも：照らしに合わない登録の別の人の情報が出ない。合わない行は readable=false
            var list = await ListTasksAsync(c, c.NurseA);
            var raw = RawText(list);
            foreach (var x in numbers)
            {
                Assert.False(raw.Contains(OtherNameOf(x), StringComparison.Ordinal), $"一覧に {x} の別の人の氏名が出た。{Where()}");
                Assert.False(raw.Contains(OtherPhoneOf(x), StringComparison.Ordinal), $"一覧に {x} の別の人の電話番号が出た。{Where()}");
                var expectReadable = state[x] != Person.Legacy && !sourceIsOther[x];
                foreach (var row in list[ItemsField]!.AsArray().Where(r => (string?)r!["patient"]?["patientKey"]?["value"] == x))
                {
                    Assert.True(expectReadable == ((bool?)row!["patient"]!["readable"] == true), $"一覧の {x} の readable が {expectReadable} でない。{Where()}");
                    var taskId = Guid.Parse((string)row["taskId"]!);
                    var detail = RawText(await DetailAsync(c, taskId));
                    Assert.False(detail.Contains(OtherNameOf(x), StringComparison.Ordinal) || detail.Contains(OtherPhoneOf(x), StringComparison.Ordinal),
                        $"作業の詳細に {x} の別の人の氏名・電話番号が出た。{Where()}");
                }
                if (state[x] != Person.Legacy)
                    Assert.True(DateOnly.Parse(EnrolledBirth, CultureInfo.InvariantCulture) == DateOnlyOf(await IdentityBirthDateAsync(c, x)),
                        $"{x} の identity_birth_date が書き換わった。{Where()}");
            }
        }
    }

    private static DateOnly? DateOnlyOf(object? value) => value switch
    {
        null => null,
        DateOnly d => d,
        DateTime dt => DateOnly.FromDateTime(dt),
        _ => DateOnly.Parse(value.ToString()!, CultureInfo.InvariantCulture),
    };
}
