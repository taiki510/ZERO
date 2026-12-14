using System.Collections;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Reception;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 取消の前の読みの「付けられる受付」（#470、リスクA。REQ-406 の19 の5つ目、HZ-152）が、病名を付ける操作が受ける受付の状態と同じであること（diseases.md 15.4 の
/// IEncounterDirectory.ListAddableOfPatientAsync の行、15.12 の DZ-35 の最後）。実装より先に qa が書いた。
/// 口（Reception）と付ける操作の状態の確かめ（Orders の DiseasesEndpoints.StatusRefusal）は別のモジュールにあり、片方だけを変えると、取消の前の読みが
/// 「付け直せる受付がある」と示したのに付けられない（または逆）になる。両者を同じ患者の、取消を含む7つの状態の受付で照らす。
/// 口のメソッドはまだないので、IEncounterDirectory から名前で探して（リフレクションで）呼ぶ。引数は患者の ID の型（From(Guid) で作る）と CancellationToken、
/// 戻りは EncounterSummary の並び（15.4 の表のとおり）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue470DiseaseCancelAddableEncountersTests : Issue470DiseaseCancelBase
{
    private async Task<List<EncounterSummary>> ListAddableOfPatientAsync(Guid tenantId, string patientId)
    {
        var method = typeof(IEncounterDirectory).GetMethod("ListAddableOfPatientAsync")
            ?? throw new Xunit.Sdk.XunitException("IEncounterDirectory.ListAddableOfPatientAsync がない（diseases.md 15.4。#470 の実装で足す）");
        var parameterType = method.GetParameters()[0].ParameterType;
        var patient = parameterType.GetMethod("From", [typeof(Guid)])?.Invoke(null, [Guid.Parse(patientId)])
            ?? throw new Xunit.Sdk.XunitException($"{parameterType.Name} に From(Guid) がない");

        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ITenantContext>().SetAsync(new TenantId(tenantId), Ct);
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        await unitOfWork.BeginAsync(Ct);
        try
        {
            var directory = scope.ServiceProvider.GetRequiredService<IEncounterDirectory>();
            var task = (Task)method.Invoke(directory, [patient, Ct])!;
            await task;
            var result = (IEnumerable)task.GetType().GetProperty("Result")!.GetValue(task)!;
            return [.. result.Cast<EncounterSummary>()];
        }
        finally
        {
            await unitOfWork.RollbackAsync(Ct);
        }
    }

    [Fact]
    [Trait("Req", "REQ-406-19")]
    [Trait("Req", "REQ-406-7")]
    [Trait("Hazard", "HZ-152")]
    public async Task DZ35_REQ406_19_the_encounters_listed_as_addable_are_exactly_those_in_which_adding_a_disease_is_accepted()
    {
        var (s, m, p, accepted) = await OneDiseaseEncounterAsync();
        var byStatus = new Dictionary<string, string> { ["accepted"] = accepted };

        var preExamined = await NextEncounterAsync(s, p);
        await ForceStatusAsync(s, preExamined, "pre_examined");
        byStatus["pre_examined"] = preExamined;

        var inExamination = await NextEncounterAsync(s, p);
        Assert.Equal(HttpStatusCode.OK, (await StartAsync(s.Physician, inExamination, p)).StatusCode);
        byStatus["in_examination"] = inExamination;

        foreach (var status in new[] { "examination_finished", "awaiting_billing", "settled" })
        {
            var e = await NextEncounterAsync(s, p);
            await FinishExaminationAsync(s, p, e);
            if (status is "awaiting_billing" or "settled") await ForceStatusAsync(s, e, "awaiting_billing");
            if (status == "settled") await ForceStatusAsync(s, e, "settled");
            byStatus[status] = e;
        }

        var cancelled = await NextEncounterAsync(s, p);
        Assert.Equal(HttpStatusCode.OK, (await CancelAsync(s.Clerk, cancelled, p, "架空の理由：二重の受付")).StatusCode);
        byStatus["cancelled"] = cancelled;
        foreach (var (status, e) in byStatus)
            Assert.Equal(status, await StatusOfAsync(s.Clerk, e)); // 場面がそろったことを確かめる

        // 口が返す受付（付ける前に読む）
        var listed = await ListAddableOfPatientAsync(s.Tenant.Id, p);
        var listedIds = listed.Select(x => x.EncounterId.Value.ToString()).ToHashSet(StringComparer.Ordinal);
        Assert.All(listed, x => Assert.Equal(p, PatientGuid(x.PatientId)));
        Assert.Equal(listed.OrderBy(x => x.AcceptedAt).Select(x => x.EncounterId), listed.Select(x => x.EncounterId)); // 受付時刻の順

        // 付ける操作が受ける受付（状態ごとに、違う名前の未コード化の病名を付けてみる）
        var accepting = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (status, e) in byStatus)
        {
            var response = await AddDiseaseAsync(s.Physician, e, p, Disease(Uncoded($"架空の付け直す病名（{status}）")));
            if (response.StatusCode == HttpStatusCode.Created) accepting.Add(e);
            else Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }

        Assert.Equal(
            byStatus.Where(kv => accepting.Contains(kv.Value)).Select(kv => kv.Key).Order(StringComparer.Ordinal),
            byStatus.Where(kv => listedIds.Contains(kv.Value)).Select(kv => kv.Key).Order(StringComparer.Ordinal));
        Assert.Equal(["accepted", "in_examination", "pre_examined"], byStatus.Where(kv => listedIds.Contains(kv.Value)).Select(kv => kv.Key).Order(StringComparer.Ordinal));
    }

    /// <summary>患者の ID の型（Value を持つ）から Guid の文字列を取り出す。</summary>
    private static string PatientGuid(object patientId) =>
        patientId.GetType().GetProperty("Value")?.GetValue(patientId)?.ToString() ?? patientId.ToString()!;
}
