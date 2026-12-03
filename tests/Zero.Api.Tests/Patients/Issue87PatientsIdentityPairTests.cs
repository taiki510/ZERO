using System.Net;
using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Patients;

/// <summary>
/// #87 の受入試験のうち、「患者番号・ID と、氏名・カナ・生年月日・性別の組が、その患者のものか」を確かめる部分（臨床安全のレビューの必須1。REQ-203 の1・3、REQ-209 の2、REQ-202 の1）。
/// 氏名・カナ・生年月日・性別がすべて違う架空の患者 3人で、版の番号がずれた状態（訂正の回数が違う）と、みな版1の状態の両方を確かめる。
/// 版の番号は患者をまたいで重なる（多くの患者が版1）ので、患者で絞り忘れる・版の番号だけで結び付ける・相手と自分の識別情報を入れ替える実装を、ここで落とす。
/// 一覧の口（検索・確かめ待ち・有効な印の一覧）は、応答の形（配列の名前）が設計メモにないため、「患者ID と氏名を持つ JSON の部品」をすべて集めて確かめる。
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue87PatientsIdentityPairTests : PatientsTestBase
{
    private sealed record Expected(string Id, string Number, string Name, string NameKana, string BirthDate, string Sex);

    private static JsonObject Distinct(string name, string kana, string birthDate, string sex, string phone) => new()
    {
        ["name"] = name,
        ["nameKana"] = kana,
        ["birthDate"] = birthDate,
        ["sex"] = sex,
        ["postalCode"] = "1000001",
        ["address"] = "架空県架空市1-2-3",
        ["phone"] = phone,
        ["duplicateDecision"] = null,
    };

    private static void AssertSame(Expected e, JsonNode row, string where)
    {
        Assert.True(e.Number == (string)row["patientNumber"]!, $"{where}：患者番号");
        Assert.True(e.Name == (string)row["name"]!, $"{where}：氏名");
        Assert.True(e.NameKana == (string)row["nameKana"]!, $"{where}：カナ");
        Assert.True(e.BirthDate == (string)row["birthDate"]!, $"{where}：生年月日");
        Assert.True(e.Sex == (string)row["sex"]!, $"{where}：性別");
    }

    /// <summary>JSON の中の、患者ID と氏名を持つ部品をすべて集める（検索の行・確かめ待ちの行・印の二人・otherPatient など、形によらず）。</summary>
    private static List<JsonNode> IdentityParts(JsonNode? node)
    {
        var found = new List<JsonNode>();
        void Walk(JsonNode? n)
        {
            switch (n)
            {
                case JsonObject o:
                    if (o["patientId"] is not null && o["name"] is not null) found.Add(o);
                    foreach (var child in o) Walk(child.Value);
                    break;
                case JsonArray a:
                    foreach (var child in a) Walk(child);
                    break;
            }
        }

        Walk(node);
        return found;
    }

    private static void AssertEveryPartIsTheirs(JsonNode? body, IReadOnlyDictionary<string, Expected> byId, string where, params string[] mustSee)
    {
        var parts = IdentityParts(body);
        foreach (var part in parts)
        {
            var id = (string)part["patientId"]!;
            Assert.True(byId.TryGetValue(id, out var e), $"{where}：知らない患者 {id} が出ている");
            AssertSame(e!, part, $"{where}（{e!.Number}）");
        }

        var seen = parts.Select(p => (string)p["patientId"]!).ToHashSet();
        foreach (var id in mustSee) Assert.True(seen.Contains(id), $"{where}：{byId[id].Number} の行が出ていない");
    }

    [Theory]
    [InlineData(false)] // みな版1
    [InlineData(true)] // 版の番号がずれる（P1 は連絡先の訂正が2回で版3、P2 は識別情報の訂正で版2、P3 は版1）
    [Trait("Req", "REQ-203-1")]
    [Trait("Req", "REQ-203-3")]
    [Trait("Req", "REQ-209-2")]
    public async Task REQ203_1_every_surface_shows_each_patients_own_number_and_identity_in_all_four_fields(bool shiftVersions)
    {
        var (tenant, clerk) = await SetUpAsync();
        var clerk2 = await LoginAsync(tenant, "test-user-02", "架空 事務二", Role.Clerk);

        var bodies = new[]
        {
            Distinct("架空　太郎", "カクウ　タロウ", "1980-04-02", "male", "000-0000-0001"),
            Distinct("架空　花子", "カクウ　ハナコ", "1975-05-05", "female", "000-0000-0002"),
            Distinct("架空　桜", "カクウ　サクラ", "1990-09-09", "other", "000-0000-0003"),
        };
        var registered = new List<Registered>();
        foreach (var body in bodies) registered.Add(await RegisterOkAsync(clerk, body));
        var expected = registered.Select((r, i) => new Expected(r.Id, r.Number, (string)bodies[i]["name"]!, (string)bodies[i]["nameKana"]!,
            (string)bodies[i]["birthDate"]!, (string)bodies[i]["sex"]!)).ToList();

        if (shiftVersions)
        {
            var p1 = await OpenAsync(clerk2, expected[0].Id);
            Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(clerk2, expected[0].Id, p1, address: "架空県架空市4-4-4")).StatusCode);
            p1 = await OpenAsync(clerk2, expected[0].Id);
            Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(clerk2, expected[0].Id, p1, address: "架空県架空市5-5-5")).StatusCode);
            var p2 = await OpenAsync(clerk2, expected[1].Id);
            Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(clerk2, expected[1].Id, p2, name: "架空　花代", reason: "聞き間違い")).StatusCode);
            expected[1] = expected[1] with { Name = "架空　花代" };
        }

        // P1-P2 と P2-P3 に印を付ける（P2 が両方に絡む）
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(clerk2, expected[0].Id, expected[1].Id, "疑い（試験の理由）")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await LinkAsync(clerk2, expected[1].Id, expected[2].Id, "疑い（試験の理由）")).StatusCode);
        var byId = expected.ToDictionary(e => e.Id);

        // 詳細（5.4）：その患者の番号と4項目。otherPatient は相手のもの
        foreach (var e in expected)
        {
            var detail = await OpenAsync(clerk, e.Id);
            Assert.Equal(e.Id, (string)detail["patientId"]!);
            AssertSame(e, detail, $"詳細（{e.Number}）");
            foreach (var link in detail["identityLinks"]!.AsArray())
            {
                var other = link!["otherPatient"]!;
                var otherId = (string)other["patientId"]!;
                Assert.NotEqual(e.Id, otherId);
                AssertSame(byId[otherId], other, $"{e.Number} の印の相手");
            }
        }

        Assert.Single((await OpenAsync(clerk, expected[0].Id))["identityLinks"]!.AsArray());
        Assert.Single((await OpenAsync(clerk, expected[2].Id))["identityLinks"]!.AsArray());
        Assert.Equal(2, (await OpenAsync(clerk, expected[1].Id))["identityLinks"]!.AsArray().Count);

        // 検索の結果の行（5.3）：番号での検索は1行でその患者の組。カナの先頭での検索は3行でそれぞれ自分の組
        foreach (var e in expected)
        {
            var row = (await SearchOkAsync(clerk, new JsonObject { ["patientNumber"] = e.Number }))["results"]!.AsArray().Single()!;
            Assert.Equal(e.Id, (string)row["patientId"]!);
            AssertSame(e, row, $"番号の検索（{e.Number}）");
        }

        var byKana = await SearchOkAsync(clerk, new JsonObject { ["nameKanaPrefix"] = "カクウ" });
        Assert.Equal(3, byKana["results"]!.AsArray().Count);
        AssertEveryPartIsTheirs(byKana, byId, "カナの検索", expected.Select(e => e.Id).ToArray());

        // 有効な印の一覧（5.8）：二人とも、自分の組
        var links = await clerk.GetAsync($"{Api}/identity-links?offset=0&limit=100");
        Assert.Equal(HttpStatusCode.OK, links.StatusCode);
        var linksJson = JsonNode.Parse(await links.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal(2, (int)linksJson["total"]!);
        AssertEveryPartIsTheirs(linksJson, byId, "有効な印の一覧", expected.Select(e => e.Id).ToArray());

        // 確かめ待ちの一覧（5.7）：識別情報の訂正をした P2 の、訂正後の組
        if (shiftVersions)
        {
            var reviews = await clerk.GetAsync($"{Api}/correction-reviews");
            Assert.Equal(HttpStatusCode.OK, reviews.StatusCode);
            var reviewsJson = JsonNode.Parse(await reviews.Content.ReadAsStringAsync(Ct))!;
            AssertEveryPartIsTheirs(reviewsJson, byId, "確かめ待ちの一覧", expected[1].Id);
            Assert.DoesNotContain(IdentityParts(reviewsJson), p => (string)p["patientId"]! != expected[1].Id);
        }
    }

    [Theory]
    [InlineData(false)] // みな版1
    [InlineData(true)] // 版がずれる（P1 は連絡先の訂正のあと、氏名と性別の訂正で版3。P2 は版1）
    [Trait("Req", "REQ-202-1")]
    public async Task REQ202_1_duplicate_candidate_rows_carry_each_candidates_own_number_and_identity(bool shiftVersions)
    {
        var (tenant, clerk) = await SetUpAsync();
        var clerk2 = await LoginAsync(tenant, "test-user-02", "架空 事務二", Role.Clerk);

        // 同じ読みと生年月日で、氏名と性別が違う2人（2人目は「別人として登録」）
        var first = Distinct("架空　太郎", "カクウ　タロウ", "1980-04-02", "male", "000-0000-0001");
        var second = Distinct("仮空　太郎", "カクウ　タロウ", "1980-04-02", "female", "000-0000-0002");
        var p1 = await RegisterOkAsync(clerk, first);
        var p2 = await RegisterOkAsync(clerk, second, Decision(p1.Id));
        var expected = new List<Expected>
        {
            new(p1.Id, p1.Number, "架空　太郎", "カクウ　タロウ", "1980-04-02", "male"),
            new(p2.Id, p2.Number, "仮空　太郎", "カクウ　タロウ", "1980-04-02", "female"),
        };

        if (shiftVersions)
        {
            var opened = await OpenAsync(clerk2, p1.Id);
            Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(clerk2, p1.Id, opened, address: "架空県架空市4-4-4")).StatusCode);
            opened = await OpenAsync(clerk2, p1.Id);
            Assert.Equal(HttpStatusCode.Created, (await CorrectAsync(clerk2, p1.Id, opened, name: "架空　太朗", sex: "other", reason: "聞き間違い（試験の理由）")).StatusCode);
            expected[0] = expected[0] with { Name = "架空　太朗", Sex = "other" };
        }

        var response = await RegisterAsync(clerk, Distinct("架空　三郎", "カクウ　タロウ", "1980-04-02", "male", "000-0000-0003"));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = (await JsonOf(response))!;
        Assert.Equal("urn:zero:problem:duplicate-candidates", (string)body["type"]!);
        var rows = body["candidates"]!.AsArray();
        Assert.Equal(2, rows.Count);
        Assert.Equal(expected.Select(e => e.Id).Order(), rows.Select(r => (string)r!["patientId"]!).Order());
        foreach (var row in rows)
        {
            var e = expected.Single(x => x.Id == (string)row!["patientId"]!);
            AssertSame(e, row!, $"候補の行（{e.Number}）");
        }

        AssertEveryPartIsTheirs(body, expected.ToDictionary(e => e.Id), "重複の候補", expected.Select(e => e.Id).ToArray());
    }
}
