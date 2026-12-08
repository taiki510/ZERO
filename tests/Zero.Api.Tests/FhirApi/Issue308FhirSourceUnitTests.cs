using Zero.CareSupport.Core;
using Zero.CareSupport.Fhir;
using Zero.Contracts.FhirRead;
using Zero.Modules.FhirApi;

namespace Zero.Api.Tests.FhirApi;

/// <summary>
/// 連携元の読み（FhirRestClinicalSource）の続きのページの扱い（T-B3。fhir-read-api.md 10.1節）と、検索の値の逃がしと解きの往復（T-E1。10.2・6.6節、#326 の対策3）の単体の試験。
/// qa の受入テストの PR #411 が、設計メモに名前がないため書かなかった試験。実装で決めた名前（FhirSearchValues・FhirQueryParser）で書いた。DB は使わない。架空のデータだけ。
/// </summary>
[Trait("Issue", "308")]
public sealed class Issue308FhirSourceUnitTests
{
    private const string System = "https://zero-emr.invalid/fhir/sid/patient-number";

    /// <summary>決まった応答を返す、試験用の口。呼ばれた要求を残す。</summary>
    private sealed class CannedPort(int status, string json) : IFhirReadPort
    {
        public List<FhirReadRequest> Requests { get; } = [];

        public Task<FhirReadResponse> ReadAsync(FhirReadRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new FhirReadResponse(status, json));
        }

        // この単体の試験は1件の読みだけを使う（束の読みは #417 の試験）。
        public Task<FhirReadResponse> ReadBatchAsync(IReadOnlyList<FhirReadRequest> entries, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private const string AppointmentEntry = """
        {"resource":{"resourceType":"Appointment","id":"ap-1","identifier":[{"system":"https://zero-emr.invalid/fhir/sid/appointment","value":"ap-1"}],
         "status":"booked","start":"2026-12-20T10:00:00+09:00","participant":[{"actor":{"reference":"Patient/pt-1"},"status":"accepted"}]}}
        """;

    private static string SearchSet(string entries, string? next) =>
        "{\"resourceType\":\"Bundle\",\"type\":\"searchset\"" + (next is null ? "" : ",\"link\":[{\"relation\":\"next\",\"url\":\"" + next + "\"}]") + (entries.Length == 0 ? "" : ",\"entry\":[" + entries + "]") + "}"; // FHIR の JSON は空の配列を持たない

    [Fact]
    [Trait("Req", "T-B3")]
    public async Task AC2_T_B3_searchset_with_a_next_page_is_source_unavailable_and_the_first_page_is_not_used()
    {
        var withNext = new FhirRestClinicalSource(new CannedPort(200, SearchSet(AppointmentEntry, "https://example.invalid/fhir/Appointment?page=2")), System);
        await Assert.ThrowsAsync<ClinicalSourceUnavailableException>(() =>
            withNext.ReadAppointmentsAsync(new SourcePatientHandle("pt-1"), new DateOnly(2026, 1, 1), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ClinicalSourceUnavailableException>(() =>
            withNext.ReadEncountersAsync(new SourcePatientHandle("pt-1"), new DateOnly(2026, 1, 1), TestContext.Current.CancellationToken));

        // 続きのページがなければ読める（同じ1ページ目。試験が「何でも読めない」で通っていないことの確かめ）
        var single = new FhirRestClinicalSource(new CannedPort(200, SearchSet(AppointmentEntry, null)), System);
        var facts = await single.ReadAppointmentsAsync(new SourcePatientHandle("pt-1"), new DateOnly(2026, 1, 1), TestContext.Current.CancellationToken);
        Assert.Single(facts);
    }

    [Theory]
    [Trait("Req", "T-B3")]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(422)]
    [InlineData(503)]
    public async Task AC2_T_B3_non_200_responses_are_source_unavailable(int status)
    {
        var source = new FhirRestClinicalSource(new CannedPort(status, SearchSet(AppointmentEntry, null)), System);
        await Assert.ThrowsAsync<ClinicalSourceUnavailableException>(() =>
            source.ReadAppointmentsAsync(new SourcePatientHandle("pt-1"), new DateOnly(2026, 1, 1), TestContext.Current.CancellationToken));
    }

    [Theory]
    [Trait("Req", "T-E1")]
    [InlineData("https://example.invalid/sid", "12345")]
    [InlineData("urn:oid:1.2.3", "a,b")]
    [InlineData("https://example.invalid/a|b", "x|y")]
    [InlineData("https://example.invalid/$x", "$100")]
    [InlineData("https://example.invalid/back\\slash", "\\,\\|\\$\\\\")]
    public void AC6_T_E1_escaping_and_unescaping_round_trip_for_system_and_value(string system, string value)
    {
        var token = FhirSearchValues.Token(system, value);

        // 「どれか」の , では分かれない（1つの値のまま）。| で system と value のちょうど2つに分かれる
        var alternatives = FhirQueryParser.SplitUnescaped(token, ',');
        Assert.NotNull(alternatives);
        var single = Assert.Single(alternatives);
        var parts = FhirQueryParser.SplitUnescaped(single, '|');
        Assert.NotNull(parts);
        Assert.Equal(2, parts.Count);
        Assert.Equal(system, FhirQueryParser.Unescape(parts[0]));
        Assert.Equal(value, FhirQueryParser.Unescape(parts[1]));
        Assert.Equal(value, FhirQueryParser.Unescape(FhirSearchValues.Escape(value)));
    }

    [Theory]
    [Trait("Req", "T-E1")]
    [InlineData(System + "|1|8")] // 逃がしていない | が2つ
    [InlineData(System + "|18\\")] // 末尾の \
    [InlineData(System + "|1\\x8")] // 逃がせない文字の前の \
    [InlineData(System + "|18$")] // 逃がしていない $
    public void AC6_T_E1_unescaped_separators_or_bad_escapes_in_the_identifier_are_400(string identifier)
    {
        var routing = FhirQueryParser.Route(new FhirReadRequest("Patient", null, [new("identifier", identifier)]));

        Assert.NotNull(routing.Query);
        Assert.NotNull(routing.Query.Error); // 権限の確かめの後で 400（7.1 の5）
        Assert.Null(routing.Query.Number);
    }

    [Fact]
    [Trait("Req", "T-E1")]
    public async Task AC6_T_E1_the_source_sends_the_patient_key_escaped_once_and_the_body_side_reads_the_same_key_back()
    {
        var port = new CannedPort(200, SearchSet("", null));
        var source = new FhirRestClinicalSource(port, System);
        Assert.True(SourcePatientKey.TryCreate(System, "13", out var key)); // 本体 1 と検査用の数字 3（Damm）

        var lookup = await source.FindPatientAsync(key, TestContext.Current.CancellationToken);

        Assert.Equal(SourceState.NotFound, lookup.State);
        var request = Assert.Single(port.Requests);
        var routing = FhirQueryParser.Route(request);
        Assert.Null(routing.Query!.Error);
        Assert.Equal("13", routing.Query.Number?.ToString());
    }
}
