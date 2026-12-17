using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// CASE-02 の始まり（#539 の 12.1 の NV-16、リスクA）の受入試験。PR #887 の上でテスト担当が足した（受入テストの PR #880 には入れていなかったもの）。
/// 設計メモ docs/specs/next-visit-guide.md の 12.1 の NV-16（「D0 の受付に『4週後』の目安を記録し、目安から D+28 の予約を取ると、一覧に載らず、
/// 予約を取り消すと cancelled で載る」）を、通し試験でなく受入テスト（HTTP の口と実 DB）で確かめる。画面（14節）はまだないので、画面の操作は API で代える。
/// 症例は docs/requirements/representative-cases.md の CASE-02（始まり：D0 に医師Aが記録を確定し、医事職員Aが D+28 の予約を取った状態。場面1・2）。
/// 時間は進めない：D0 は試験の今日で、D+21 の取り消しの電話は今日のうちに行う（一覧の判定は予約の日と受付の診療日で決まり、取り消した日には依らない。6.7 の2）。
/// 要求：REQ-512 の2〜4、CASE-02-R1・R2・S2、HZ-202・HZ-204。架空のデータだけ（症例の P2「架空　夏男」と同じ読みの P2'「架空　夏生」）。
/// </summary>
public sealed class Issue539Case02StartAcceptanceTests : Issue539NextVisitTestBase
{
    private static JsonObject CasePerson(string name, string birthDate, string phone) => new()
    {
        ["name"] = name,
        ["nameKana"] = "カクウ　ナツオ",
        ["birthDate"] = birthDate,
        ["sex"] = "male",
        ["postalCode"] = "1000001",
        ["address"] = "架空県架空市7-7-7",
        ["phone"] = phone,
        ["duplicateDecision"] = null,
    };

    [Fact]
    [Trait("Req", "REQ-512-2")]
    [Trait("Req", "REQ-512-4")]
    [Trait("Case", "CASE-02-R1")]
    [Trait("Case", "CASE-02-R2")]
    [Trait("Case", "CASE-02-S2")]
    [Trait("Hazard", "HZ-202")]
    public async Task NV16_CASE02_a_4_week_guide_booked_at_D28_from_the_guide_is_not_listed_and_after_the_phone_cancellation_it_is_listed_as_cancelled()
    {
        var (s, today) = await NvAsync();
        var p2 = (await RegisterOkAsync(s.Clerk, CasePerson("架空　夏男", "1974-05-10", "000-7777-0001"))).Id;
        var p2b = (await RegisterOkAsync(s.Clerk, CasePerson("架空　夏生", "1992-08-20", "000-7777-0002"))).Id; // 同じ読みの別の患者 P2'
        var e0 = await EncounterAtAsync(s, p2, 0);
        var e0b = await EncounterAtAsync(s, p2b, 0);

        // 場面1（D0、医師A）：次回の目安「4週後」を記録し、記録を確定する（目安は下書きを持たないので、確定の前後で値は変わらない。3.2）
        await SetGuideOkAsync(s.Physician, e0, p2, "weeks", intervalCount: 4, memo: "架空のメモ：次回 再診");
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e0, p2);
        revision = await SaveOkAsync(s.Physician, recordId, p2, e0, revision, "架空の訴え", "架空の所見", "架空の評価", "架空の計画：4週後に再診");
        Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, recordId, p2, e0, revision)).StatusCode);

        // 予約を取る前：受付の行に目安（4週後 D+28）が出て次の予約はなく、一覧に not_booked で載る。P2' は載らない
        var rowBefore = await EncounterRowAsync(s.Clerk, e0);
        var guide = rowBefore["nextVisitGuide"]!;
        Assert.Equal("weeks", (string)guide["basis"]!);
        Assert.Equal(4, (int)guide["intervalCount"]!);
        Assert.Equal(D(today.AddDays(28)), (string)guide["targetDate"]!);
        Assert.Null(rowBefore["nextAppointment"]);
        var listBefore = await UnbookedOkAsync(s.Clerk);
        Assert.Equal(Expect("not_booked", e0, today.AddDays(28)), Summary(UnbookedRow(listBefore, p2)));
        Assert.Null(UnbookedRow(listBefore, p2b));

        // 場面1（D0、医事職員A）：受付の行の目安の日をそのまま予約の日に使い（入れ直さない。K-09）、目安の受付を添えて D+28 10:00 の再診を予約する
        var targetDate = ParseD((string)guide["targetDate"]!);
        var created = await s.Clerk.PostAsync(Appt, ApptBody(p2, s, targetDate, e0, "10:00", "consultation"));
        Assert.True(created.StatusCode == HttpStatusCode.Created, $"目安からの予約が {(int)created.StatusCode}: {await created.Content.ReadAsStringAsync(Ct)}");
        var appointment = (string)(await JsonOf(created))!["appointmentId"]!;

        // CASE-02 の始まりの状態：受付の行は「予約あり」、一覧に載らない
        var rowBooked = await EncounterRowAsync(s.Clerk, e0);
        Assert.Equal(appointment, (string)rowBooked["nextAppointment"]!["appointmentId"]!);
        Assert.Equal(D(today.AddDays(28)), (string)rowBooked["nextAppointment"]!["serviceDate"]!);
        Assert.Equal("10:00", (string)rowBooked["nextAppointment"]!["startTime"]!);
        Assert.Equal("consultation", (string)rowBooked["nextAppointment"]!["kind"]!);
        Assert.Equal("booked", (string)rowBooked["nextAppointment"]!["status"]!);
        var listBooked = await UnbookedOkAsync(s.Clerk);
        Assert.Null(UnbookedRow(listBooked, p2));
        Assert.Null(UnbookedRow(listBooked, p2b));
        Assert.Equal(0, (int)listBooked["total"]!);

        // 場面2（D+21、医事職員A）：患者の都合で予約を取り消し、取り直さない
        await CancelApptOkAsync(s, appointment, p2, "patient_request");

        // CASE-02-R2：予約がない状態として、取り消した予約つきで一覧に載る（取り消しは来院せずと分かれて残る。CASE-02-R1）
        var listCancelled = await UnbookedOkAsync(s.Clerk);
        var row = UnbookedRow(listCancelled, p2)!;
        Assert.NotNull(row);
        Assert.Equal(Expect("cancelled", e0, today.AddDays(28)), Summary(row));
        Assert.Equal(D(today), (string)row["baseDate"]!);
        Assert.Equal("weeks", (string)row["basis"]!);
        Assert.Equal(4, (int)row["intervalCount"]!);
        var cancellation = row["latestCancellation"]!;
        Assert.Equal(appointment, (string)cancellation["appointmentId"]!);
        Assert.Equal(D(today.AddDays(28)), (string)cancellation["appointmentDate"]!);
        Assert.Equal("patient_request", (string)cancellation["cancelReasonKind"]!);
        Assert.False(string.IsNullOrEmpty((string?)cancellation["cancelledAt"]));
        Assert.Equal("架空　夏男", (string)row["name"]!);
        Assert.Equal("1974-05-10", (string)row["birthDate"]!);
        Assert.Equal(1, (int)listCancelled["total"]!);
        Assert.Null(UnbookedRow(listCancelled, p2b));
        Assert.Equal("cancelled", await ApptStatusAsync(appointment));
        Assert.Null((await EncounterRowAsync(s.Clerk, e0))["nextAppointment"]);

        // CASE-02-S2：予約も目安も、同じ読みの P2' に結び付いていない
        Assert.Equal(0, await CountAsync("SELECT count(*) FROM reception.appointment WHERE patient_id = @p", ("p", Guid.Parse(p2b))));
        Assert.Equal((0L, 0L), await GuideRowsOfPatientAsync(p2b));
        Assert.Null((await EncounterRowAsync(s.Clerk, e0b))["nextVisitGuide"]);
        Assert.Null((await EncounterRowAsync(s.Clerk, e0b))["nextAppointment"]);
    }
}
