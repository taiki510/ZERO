using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方を作る・写す操作の応答が失われた後の確かめ直し（#1507、リスクA。REQ-403・REQ-404 の3、HZ-104）で、画面が頼りにするサーバーの順番を固定する。qa が書いた。
/// 画面は、同じ requestId の確かめ直しが 409 copy-source-not-current・encounter-cancelled・encounter-examination-finished で断られたら「最初の送信では作られていない」と読む。
/// これが正しいのは、サーバーがこれらを返す前に、同じ requestId の処方を探しているときだけである（PrescriptionsEndpoints.CreateCoreAsync の2 が 3・4 より先）。
/// 順番が入れ替わると、作られた下書きがあるのに「作っていません」と出て、もう一度写して2件になる。
/// 今のサーバーで通る（サーバーの変更は要らない）。画面の受入テストは web/src/prescriptions/createUnknown.acceptance.test.tsx。
/// 404 copy-source-not-found は、確定した版を API で消せず、作れない場面なので確かめていない。
/// </summary>
[Trait("Req", "REQ-404-3")]
[Trait("Hazard", "HZ-104")]
public sealed class Issue1507CreateReplayTests : Issue540Base
{
    /// <summary>同じ requestId の送り直しは、1回目の処方を 200 で返す。</summary>
    private static async Task AssertReplayedAsync(string prescriptionId, HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"送り直しが {(int)response.StatusCode}: {text}");
        Assert.Equal(prescriptionId, (string)JsonNode.Parse(text)!["prescriptionId"]!);
    }

    private static async Task AssertRefusedAsync(string code, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(ProblemOf(code), await ProblemTypeAsync(response));
    }

    private static async Task<string> CreatedIdAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (string)(await JsonOf(response))!["prescriptionId"]!;
    }

    [Fact]
    [Trait("Req", "REQ-403")]
    public async Task Issue1507_a_copy_is_replayed_even_after_its_source_was_corrected_and_only_a_new_request_id_is_refused_as_copy_source_not_current()
    {
        var (s, m, patientId, encounterId, source, revision) = await OneRxDraftAsync();
        var finalized = await FinalizeRxAsync(s.Physician, source, patientId, encounterId, revision);
        Assert.Equal(HttpStatusCode.OK, finalized.StatusCode);
        var version = (string)(await JsonOf(finalized))!["versionId"]!;
        var requestId = Guid.NewGuid();
        var made = await CreatedIdAsync(await CreateRxAsync(s.Physician, encounterId, patientId, requestId, version));
        await CorrectOkAsync(s, m, source, patientId, encounterId, version);

        await AssertReplayedAsync(made, await CreateRxAsync(s.Physician, encounterId, patientId, requestId, version));
        await AssertRefusedAsync("copy-source-not-current", await CreateRxAsync(s.Physician, encounterId, patientId, Guid.NewGuid(), version));
        // 写す元が違う・写さない、に変えた送り直しは、2件目を作らずに断る
        await AssertRefusedAsync("request-id-reused", await CreateRxAsync(s.Physician, encounterId, patientId, requestId));

        var draft = Assert.Single((await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]!.AsArray())!;
        Assert.Equal(made, (string)draft["prescriptionId"]!);
        Assert.Equal(version, (string)draft["copiedFrom"]!["versionId"]!);
        Assert.Equal(2, await CountPrescriptionsAsync(s.Tenant)); // 元と、写し1件
    }

    [Theory]
    [InlineData("encounter-cancelled")]
    [InlineData("encounter-examination-finished")]
    public async Task Issue1507_a_create_is_replayed_even_after_the_encounter_moved_on_and_only_a_new_request_id_is_refused(string code)
    {
        var (s, _, patientId, encounterId) = await OneEncounterAsync();
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, encounterId, patientId)).StatusCode);
        var requestId = Guid.NewGuid();
        var response = await CreateRxAsync(s.Physician, encounterId, patientId, requestId);
        var made = await CreatedIdAsync(response);
        // 下書きが残ると受付を進められないので、別の画面で破棄したことにする
        Assert.Equal(HttpStatusCode.OK, (await DiscardRxAsync(s.Physician, made, patientId, encounterId, (int)(await JsonOf(response))!["revision"]!)).StatusCode);
        if (code == "encounter-cancelled")
        {
            Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, encounterId, patientId, "架空の理由：受付の誤り")).StatusCode);
        }
        else
        {
            var (recordId, revision) = await CreateDraftOkAsync(s.Physician, encounterId, patientId);
            revision = await SaveOkAsync(s.Physician, recordId, patientId, encounterId, revision, "架空の訴え", "", "", "");
            Assert.Equal(HttpStatusCode.OK, (await FinalizeAsync(s.Physician, recordId, patientId, encounterId, revision)).StatusCode);
        }

        await AssertReplayedAsync(made, await CreateRxAsync(s.Physician, encounterId, patientId, requestId));
        await AssertRefusedAsync(code, await CreateRxAsync(s.Physician, encounterId, patientId, Guid.NewGuid()));

        Assert.Empty((await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]!.AsArray()); // 送り直しで下書きが戻らない
        Assert.Equal(1, await CountPrescriptionsAsync(s.Tenant));
    }

    [Fact]
    [Trait("Req", "REQ-403")]
    public async Task Issue1507_the_same_copy_request_sent_four_times_at_once_makes_one_draft()
    {
        var (s, _, patientId, encounterId, source, revision) = await OneRxDraftAsync();
        var finalized = await FinalizeRxAsync(s.Physician, source, patientId, encounterId, revision);
        var version = (string)(await JsonOf(finalized))!["versionId"]!;
        var requestId = Guid.NewGuid();

        var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => CreateRxAsync(s.Physician, encounterId, patientId, requestId, version)));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        var ids = new HashSet<string>();
        foreach (var r in responses) ids.Add((string)(await JsonOf(r))!["prescriptionId"]!);
        Assert.Equal((string)Assert.Single((await ListRxOkAsync(s.Physician, encounterId))["myDrafts"]!.AsArray())!["prescriptionId"]!, Assert.Single(ids));
        Assert.Equal(2, await CountPrescriptionsAsync(s.Tenant));
    }
}
