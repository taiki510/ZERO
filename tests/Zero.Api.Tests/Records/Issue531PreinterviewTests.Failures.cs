using System.Net;
using System.Text.Json.Nodes;

namespace Zero.Api.Tests.Records;

/// <summary>
/// 予診（#531）の完了の定義（リスクA）の「途中で止まった」の試験（PR #593 のコードレビュー 22f4592 の必須2(a)）。
/// 監査を書けないときに、予診の作成・訂正・取消が 5xx になり、予診の行・版・測定値・取消・受付の遷移が何も残らないこと
/// （同じトランザクション。ADR-0012、preinterview.md 6.6）。形は Issue245RecordsAcceptanceTests の stopped_midway_… と同じ。出てくる値はすべて架空。
/// </summary>
public sealed partial class Issue531PreinterviewTests
{
    private async Task AdminSqlAsync(string sql)
    {
        await using var admin = new Npgsql.NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new Npgsql.NpgsqlCommand(sql, admin);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>予診の表と受付の遷移の行数（何も残らないことの確かめに使う）。</summary>
    private async Task<long[]> PreinterviewFingerprintAsync() =>
    [
        await CountAsync("SELECT count(*) FROM records.preinterview"),
        await CountAsync("SELECT count(*) FROM records.preinterview_version"),
        await CountAsync("SELECT count(*) FROM records.preinterview_measurement"),
        await CountAsync("SELECT count(*) FROM records.preinterview_voiding"),
        await CountAsync("SELECT count(*) FROM reception.encounter_status_change"),
        await CountAsync("SELECT count(*) FROM audit.audit_entry WHERE action LIKE 'preinterview.%'"),
    ];

    [Fact]
    [Trait("Req", "REQ-106")]
    [Trait("Req", "REQ-105")]
    public async Task DoD_stopped_midway_when_the_audit_cannot_be_written_preinterview_create_correct_and_void_are_5xx_and_leave_nothing()
    {
        var w = await WorldAsync();
        var created = await RecordOkAsync(w.Nurse, w.EncounterId, Case01Body(w));
        var id = (string)created["preinterviewId"]!;
        var patient2 = await RegisterOkAsync(w.S.Clerk, Person(3));
        var encounter2 = await CreateOkAsync(w.S.Clerk, CreateBody(patient2.Id, w.S));
        var at2 = (await GetEncounterAsync(w.S.Clerk, encounter2))["acceptedAt"]!.GetValue<DateTimeOffset>();
        var before = await PreinterviewFingerprintAsync();

        HttpResponseMessage create, correct, voiding;
        await AdminSqlAsync("REVOKE INSERT ON audit.audit_entry FROM zero_app");
        try
        {
            create = await RecordAsync(w.Nurse, encounter2, Body(patient2.Id, at2, "監査が書けない中の聞き取り", M(w.Item["pulse_rate"], "/min", 70)));
            correct = await w.Nurse.PostAsync($"{Pre}/{id}/corrections",
                CorrectBody(w, id, 1, "打ち間違い", Body(w.PatientId, w.AcceptedAt, "監査が書けない中の訂正", M(w.Item["body_weight"], "kg", JsonNode.Parse("57.4")!))));
            voiding = await w.Nurse.PostAsync($"{Pre}/{id}/void", VoidBody(w, 1, "監査が書けない中の取消"));
        }
        finally
        {
            await AdminSqlAsync("GRANT INSERT ON audit.audit_entry TO zero_app");
        }

        Assert.All(new[] { create, correct, voiding }, r => Assert.True((int)r.StatusCode >= 500, $"{(int)r.StatusCode}"));
        Assert.Equal(before, await PreinterviewFingerprintAsync());
        Assert.Equal("accepted", await StatusOfAsync(w.S.Clerk, encounter2)); // 予診だけ残って受付が受付済みのまま、にならない（遷移も残らない）
        Assert.Equal(0, await CountAsync($"SELECT count(*) FROM records.preinterview WHERE encounter_id = '{encounter2}'"));

        // 前の版はそのまま（訂正の版も取消も残らない）。監査が戻れば同じ予診を訂正できる。
        var (_, raw) = await ListAsync(w.Nurse, w.EncounterId, w.PatientId);
        var row = JsonNode.Parse(raw)!["preinterviews"]!.AsArray().Single()!;
        Assert.Equal(1, (int)row["versionNumber"]!);
        Assert.Equal(4, row["measurements"]!.AsArray().Count);
        Assert.Equal(HttpStatusCode.OK, (await w.Nurse.PostAsync($"{Pre}/{id}/corrections",
            CorrectBody(w, id, 1, "打ち間違い", Body(w.PatientId, w.AcceptedAt, "監査が戻った後の訂正", M(w.Item["body_weight"], "kg", JsonNode.Parse("57.4")!))))).StatusCode);
    }
}
