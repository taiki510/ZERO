using System.Net;
using Npgsql;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 受付のモジュールの、EF Core の読みで行をロックする口（<c>FromSql … FOR UPDATE</c>）の、ロック待ちの時間切れ（#1515）。
/// 共通の処理の直し（包まれた 55P03）が、栄養指導の口のほかでも効くことを確かめる。
/// </summary>
[Trait("Issue", "1515")]
public sealed class Issue1515ReceptionLockTimeoutTests : ReceptionTestBase
{
    [Fact]
    public async Task DB503_when_the_encounter_row_stays_locked_start_and_cancel_are_503_temporarily_unavailable_and_write_nothing()
    {
        var s = await SetUpReceptionAsync();
        var patient = await RegisterOkAsync(s.Clerk, Person(1));
        var encounter = await CreateOkAsync(s.Clerk, CreateBody(patient.Id, s));
        var before = (await GetEncounterAsync(s.Clerk, encounter)).ToJsonString();

        await using (var holder = new NpgsqlConnection(Root.Database.AdminConnectionString))
        {
            await holder.OpenAsync(Ct);
            await using var tx = await holder.BeginTransactionAsync(Ct);
            await using (var command = new NpgsqlCommand("SELECT 1 FROM reception.encounter_state WHERE encounter_id = @e FOR UPDATE", holder, tx))
            {
                command.Parameters.AddWithValue("e", Guid.Parse(encounter));
                Assert.Equal(1, await command.ExecuteScalarAsync(Ct));
            }

            foreach (var response in new[]
            {
                await StartAsync(s.Physician, encounter, patient.Id),
                await CancelAsync(s.Clerk, encounter, patient.Id, "架空の理由"),
            })
            {
                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                Assert.Equal("urn:zero:problem:temporarily-unavailable", await ProblemTypeAsync(response));
            }

            await tx.RollbackAsync(Ct);
        }

        Assert.Equal(before, (await GetEncounterAsync(s.Clerk, encounter)).ToJsonString());
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, encounter, patient.Id)).StatusCode);
    }
}
