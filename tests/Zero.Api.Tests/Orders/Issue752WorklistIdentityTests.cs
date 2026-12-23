using System.Text.Json.Nodes;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 管理栄養士の一覧の「同一人物の疑い」の印（hasActiveIdentityLink）が、開いた患者の今の結び付け（患者を開いた応答の identityLinks）と一致する（#752。14.10 の1、UI-3-10）。
/// 受入テスト NR13_request_and_appointment_rows_carry_the_same_identity_as_the_opened_patient は、開いた患者の応答にない項目名（hasActiveIdentityLink）と比べているため、
/// 実装によらず落ちる。受入テストは実装者が直さない決まりなので、同じ照らしを正しい項目名でここに置く。
/// </summary>
[Trait("Issue", "752")]
public sealed class Issue752WorklistIdentityTests : Issue537NutritionTestBase
{
    [Fact]
    [Trait("Req", "REQ-107-1")]
    [Trait("Hazard", "HZ-001")]
    public async Task Request_and_appointment_rows_carry_the_identity_and_the_link_mark_of_the_opened_patient_before_and_after_a_link_is_made()
    {
        var s = await SetUpReceptionAsync();
        var dietitian = (await StaffOfAsync(s.Tenant, Role.Dietitian, 60)).Browser;
        var today = await ServerTodayAsync(s.Clerk);
        static JsonObject Body(string name, string kana, string birth) => new()
        {
            ["name"] = name, ["nameKana"] = kana, ["birthDate"] = birth, ["sex"] = "female", ["duplicateDecision"] = null,
        };
        var linkedA = await RegisterOkAsync(s.Clerk, Body("架空　花子", "カクウ　ハナコ", "1962-03-03"));
        var linkedB = await RegisterOkAsync(s.Clerk, Body("架空　花江", "カクウ　ハナエ", "1962-03-04"));
        var alone = await RegisterOkAsync(s.Clerk, Body("架空　華子", "カクウ　ハナコ", "1990-10-10"));
        var owners = new Dictionary<string, string>();
        foreach (var p in new[] { alone, linkedA, linkedB })
        {
            var encounter = await CreateOkAsync(s.Clerk, CreateBody(p.Id, s));
            owners[(await FinalizedNrAsync(s.Physician, p.Id, encounter)).Id] = p.Id;
            owners[await SeedNutritionAppointmentAsync(s, p.Id, today, $"09:{owners.Count * 5:D2}")] = p.Id;
        }

        Assert.Equal(0, await CheckRowsAsync());
        Assert.True((await LinkAsync(s.Clerk, linkedA.Id, linkedB.Id, "架空の理由：電話番号が同じ")).IsSuccessStatusCode);
        Assert.Equal(4, await CheckRowsAsync()); // 結び付けた2人の、依頼の行と予約の行

        async Task<int> CheckRowsAsync()
        {
            var list = await WorklistOkAsync(dietitian);
            var rows = list["requests"]!.AsArray().Select(r => (Owner: owners[(string)r!["nutritionRequestId"]!], Patient: r["patient"]!))
                .Concat(list["appointments"]!.AsArray().Select(r => (Owner: owners[(string)r!["appointmentId"]!], Patient: r["patient"]!))).ToList();
            Assert.Equal(6, rows.Count);
            foreach (var (owner, patient) in rows)
            {
                var opened = await OpenAsync(s.Clerk, owner);
                foreach (var field in new[] { "patientId", "patientNumber", "name", "nameKana", "birthDate", "sex", "age", "hasSameKana" })
                    Assert.True(opened[field]!.ToString() == patient[field]?.ToString(), $"行の {field} が、開いた患者の値と違う");
                Assert.Equal(opened["identityLinks"]!.AsArray().Count > 0, (bool)patient["hasActiveIdentityLink"]!);
            }

            return rows.Count(r => (bool)r.Patient["hasActiveIdentityLink"]!);
        }
    }
}
