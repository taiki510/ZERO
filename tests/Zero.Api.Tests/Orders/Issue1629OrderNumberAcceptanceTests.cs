using System.Net;
using Npgsql;
using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Api.Tests.TenantIsolation;
using N = Zero.Api.Tests.Orders.Issue1629OrderNumbers;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// #1629（リスクA）の受入試験：検査の依頼番号は、指示の確定と同じトランザクションで1つだけ付き、変わらず、使い回されず、医療機関ごとに分かれる（SC-4）。
/// 桁が増える境目は <see cref="Issue1629OrderNumberDatabaseTests"/>。推測した点は <see cref="Issue1629OrderNumbers"/> の頭。実装より先に qa が書いた。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "1629")]
[Trait("Req", "REQ-411-2")]
public sealed class Issue1629OrderNumberAcceptanceTests : Issue532LabTestBase
{
    private static async Task<(string Id, int Revision)> DraftAsync(LabCtx c, string patient, string encounter)
    {
        var (id, revision) = await CreateLabOkAsync(c.S.Physician, encounter, patient);
        return (id, await SaveLabOkAsync(c.S.Physician, id, LabSaveBody(patient, encounter, revision, "next_visit", "outside", null, LabItem(c.M, 1, Hba1c))));
    }

    [Fact]
    public async Task SC4_a_number_is_given_at_finalization_only_in_the_order_of_finalization_and_drafts_discards_and_refused_finalizations_use_none()
    {
        var c = await TwoLabPatientsAsync();
        var db = Root.Database;
        var (first, firstRevision) = await DraftAsync(c, c.P1, c.E1); // 先に作り、後から確定する
        var (second, secondRevision) = await DraftAsync(c, c.P2, c.E2);
        var (incomplete, incompleteRevision) = await CreateLabOkAsync(c.S.Physician, c.E1, c.P1);
        var (discarded, discardedRevision) = await DraftAsync(c, c.P1, c.E1);
        Assert.Equal(HttpStatusCode.OK, (await DiscardLabAsync(c.S.Physician, discarded, c.P1, c.E1, discardedRevision)).StatusCode);
        await N.AssertContiguousAsync(db, c.S.Tenant.Id, 0);

        // 断られる確定：版が古い、別の患者を名乗る、揃っていない、破棄した下書き、医師でない職員
        var (nurse, _) = await StaffOfAsync(c.S.Tenant, Role.Nurse);
        Assert.Equal(HttpStatusCode.Conflict, (await FinalizeLabAsync(c.S.Physician, first, c.P1, c.E1, firstRevision - 1)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await FinalizeLabAsync(c.S.Physician, first, c.P2, c.E2, firstRevision)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await FinalizeLabAsync(c.S.Physician, incomplete, c.P1, c.E1, incompleteRevision)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await FinalizeLabAsync(c.S.Physician, discarded, c.P1, c.E1, discardedRevision)).StatusCode);
        foreach (var browser in new[] { nurse, c.S.Clerk })
            Assert.Equal(HttpStatusCode.Forbidden, (await FinalizeLabAsync(browser, first, c.P1, c.E1, firstRevision)).StatusCode);
        await N.AssertContiguousAsync(db, c.S.Tenant.Id, 0);

        // 確定した順に、1から欠けずに付く
        await FinalizeLabOkAsync(c.S.Physician, second, c.P2, c.E2, secondRevision);
        Assert.Equal(("K0000013", null), (await N.TextOfAsync(db, second), await N.FindAsync(db, first)));
        await FinalizeLabOkAsync(c.S.Physician, first, c.P1, c.E1, firstRevision);
        Assert.Equal("K0000021", await N.TextOfAsync(db, first));
        await N.AssertContiguousAsync(db, c.S.Tenant.Id, 2);
        foreach (var id in new[] { incomplete, discarded }) Assert.Null(await N.FindAsync(db, id));
    }

    [Fact]
    public async Task SC4_double_clicks_and_resends_of_a_finalization_give_one_number_that_never_changes()
    {
        var c = await TwoLabPatientsAsync();
        var (id, revision) = await DraftAsync(c, c.P1, c.E1);
        var request = Guid.NewGuid();
        var sent = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => FinalizeLabAsync(c.S.Physician, id, c.P1, c.E1, revision, request)));
        Assert.All(sent, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        var row = await N.RowAsync(Root.Database, id);
        Assert.NotNull(row);

        Assert.Equal(HttpStatusCode.OK, (await FinalizeLabAsync(c.S.Physician, id, c.P1, c.E1, revision, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await FinalizeLabAsync(c.S.Physician, id, c.P1, c.E1, revision)).StatusCode); // 別の要求として
        Assert.Equal(row, await N.RowAsync(Root.Database, id));
        await N.AssertContiguousAsync(Root.Database, c.S.Tenant.Id, 1);
    }

    [Fact]
    public async Task SC4_orders_finalized_at_the_same_time_get_different_numbers_without_a_gap()
    {
        var c = await TwoLabPatientsAsync();
        var (other, _) = await StaffOfAsync(c.S.Tenant, Role.Physician, 31);
        var drafts = new List<(string Id, int Revision, string Patient, string Encounter, Browser Doctor)>();
        for (var i = 0; i < 6; i++)
        {
            var (patient, encounter) = i % 2 == 0 ? (c.P1, c.E1) : (c.P2, c.E2);
            var doctor = i < 3 ? c.S.Physician : other;
            var (id, revision) = await CreateLabOkAsync(doctor, encounter, patient);
            revision = await SaveLabOkAsync(doctor, id, LabSaveBody(patient, encounter, revision, "next_visit", "outside", null, LabItem(c.M, 1, Hba1c)));
            drafts.Add((id, revision, patient, encounter, doctor));
        }

        var sent = await Task.WhenAll(drafts.Select(d => FinalizeLabAsync(d.Doctor, d.Id, d.Patient, d.Encounter, d.Revision)));
        Assert.All(sent, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        await N.AssertContiguousAsync(Root.Database, c.S.Tenant.Id, 6);
    }

    [Fact]
    public async Task SC4_cancelling_an_order_keeps_its_number_and_the_number_is_not_given_to_another_order()
    {
        var c = await TwoLabPatientsAsync();
        var db = Root.Database;
        var (cancelled, version) = await FinalizedLabAsync(c.S, c.M, c.P1, c.E1);
        var row = await N.RowAsync(db, cancelled);
        Assert.Equal(HttpStatusCode.OK, (await CancelLabAsync(c.S.Physician, cancelled, c.P1, c.E1, version)).StatusCode);
        Assert.Equal(row, await N.RowAsync(db, cancelled));

        var (next, _) = await FinalizedLabAsync(c.S, c.M, c.P2, c.E2);
        Assert.Equal(("K0000013", "K0000021"), (await N.TextOfAsync(db, cancelled), await N.TextOfAsync(db, next)));
        await N.AssertContiguousAsync(db, c.S.Tenant.Id, 2);
    }

    [Fact]
    [Trait("Req", "REQ-703")]
    public async Task SC4_two_clinics_have_the_same_numbers_side_by_side_and_neither_can_see_the_others()
    {
        var a = await TwoLabPatientsAsync();
        var (ofA, _) = await FinalizedLabAsync(a.S, a.M, a.P1, a.E1);
        await FinalizedLabAsync(a.S, a.M, a.P2, a.E2);
        var s = await SetUpReceptionAsync("kakuu-02", "架空第二クリニック");
        var patient = await RegisterOkAsync(s.Clerk, Person(3));
        var (ofB, _) = await FinalizedLabAsync(s, await SeedLabMasterAsync(s.Tenant), patient.Id, await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s)));
        Assert.Equal(("K0000013", "K0000013"), (await N.TextOfAsync(Root.Database, ofA), await N.TextOfAsync(Root.Database, ofB)));
        await N.AssertContiguousAsync(Root.Database, a.S.Tenant.Id, 2);
        await N.AssertContiguousAsync(Root.Database, s.Tenant.Id, 1);

        // 実行用の接続で番号から引くと、その医療機関の指示だけが返る。医療機関を決めていなければ何も見えない
        await using var connection = new NpgsqlConnection(Root.Database.ConnectionString);
        await connection.OpenAsync(Ct);
        foreach (var (tenant, expected, rows) in new[] { (a.S.Tenant.Id.ToString(), ofA, 2L), (s.Tenant.Id.ToString(), ofB, 1L), ((string?)null, (string?)null, 0L) })
        {
            await using var tx = await IsolationDb.BeginForAsync(connection, tenant);
            Assert.Equal(expected, await IsolationDb.ScalarAsync(connection, "SELECT string_agg(lab_order_id::text, ',') FROM orders.lab_order_number WHERE number = 13", tx) as string);
            Assert.Equal(rows, await IsolationDb.ScalarAsync(connection, "SELECT count(*) FROM orders.lab_order_number", tx));
            Assert.Equal(tenant is null ? 0L : 1L, await IsolationDb.ScalarAsync(connection, "SELECT count(*) FROM orders.lab_order_number_counter", tx));
            await tx.RollbackAsync(Ct);
        }
    }

    /// <summary>
    /// 途中で失敗した確定は、版・番号・連番のどれも残さない（同じトランザクション。3.1）。番号の書き込みで失敗する場合と、
    /// 版・番号・連番を書いた後（コミットのとき）に失敗する場合を、試験用のトリガーで起こす。応答の形は問わない（N3）。
    /// </summary>
    [Theory]
    [InlineData("when-the-number-is-written")]
    [InlineData("when-everything-is-committed")]
    public async Task SC4_a_finalization_that_fails_on_the_way_leaves_neither_a_version_nor_a_number_and_does_not_skip_one(string when)
    {
        var c = await TwoLabPatientsAsync();
        var (id, revision) = await DraftAsync(c, c.P1, c.E1);
        await ScalarAdminAsync("CREATE FUNCTION public.issue1629_fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'issue1629'; END $$");
        await ScalarAdminAsync(when == "when-the-number-is-written"
            ? "CREATE TRIGGER issue1629_fail BEFORE INSERT ON orders.lab_order_number FOR EACH ROW EXECUTE FUNCTION public.issue1629_fail()"
            : "CREATE CONSTRAINT TRIGGER issue1629_fail AFTER INSERT ON orders.lab_order_number DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION public.issue1629_fail()");
        HttpStatusCode? status = null;
        try
        {
            status = (await FinalizeLabAsync(c.S.Physician, id, c.P1, c.E1, revision)).StatusCode;
        }
        catch (Exception e) when (e is not Xunit.Sdk.XunitException)
        {
            // 試験用のサーバーは、受けられていない例外をそのまま呼び手に投げる
        }

        Assert.NotEqual(HttpStatusCode.OK, status);
        Assert.Equal(0, await CountLabVersionsAsync(c.S.Tenant));
        await N.AssertContiguousAsync(Root.Database, c.S.Tenant.Id, 0);

        await ScalarAdminAsync("DROP TRIGGER issue1629_fail ON orders.lab_order_number");
        await FinalizeLabOkAsync(c.S.Physician, id, c.P1, c.E1, revision); // 同じ下書きをそのまま確定できる
        Assert.Equal("K0000013", await N.TextOfAsync(Root.Database, id));
        await N.AssertContiguousAsync(Root.Database, c.S.Tenant.Id, 1);
    }
}
