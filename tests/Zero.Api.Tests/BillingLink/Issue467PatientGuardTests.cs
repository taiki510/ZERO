using System.Net;

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

using Zero.Kernel.Identifiers;
using Zero.Modules.Orders;
using Zero.Modules.Reception;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #467（BL-4b）の受入試験：病名の公開の読みが受付の患者と違う患者の版を返したら、送らずに 500 にする（diseases.md 4.3 の「患者の確かめ」。
/// 起きないはずの食い違いで、止める側に倒す。BL-4b の試験に入れると決めたもの）。HZ-106。
/// Orders の口を、患者の ID だけを別の患者に差し替える包みで置き換えて作る（設計メモが決めていない符号は問わない。推測 (P4)）。
/// </summary>
public sealed class Issue467PatientGuardTests : Issue467Base
{
    private volatile bool _swap;

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureServices(services =>
        {
            var original = services.Last(d => d.ServiceType == typeof(IEncounterDiseasesForBilling));
            services.Remove(original);
            services.AddScoped<IEncounterDiseasesForBilling>(sp =>
            {
                var inner = (IEncounterDiseasesForBilling)(original.ImplementationFactory?.Invoke(sp) ?? original.ImplementationInstance
                    ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!));
                return new SwappingPort(inner, () => _swap);
            });
        });
    }

    private sealed class SwappingPort(IEncounterDiseasesForBilling inner, Func<bool> swap) : IEncounterDiseasesForBilling
    {
        public async Task<IReadOnlyList<FinalizedDiseaseForBilling>> ListAsync(EncounterId encounter, CancellationToken cancellationToken)
        {
            var list = await inner.ListAsync(encounter, cancellationToken);
            if (!swap() || list.Count == 0) return list;
            // 2件目だけを別の患者（架空の ID）の版にする（1件でも違えば止めることを見る）
            return list.Select((x, i) => i == list.Count - 1 ? x with { PatientId = PatientId.From(Guid.NewGuid()) } : x).ToList();
        }

        // #470 で口に足した取消の読み（diseases.md 15.4）。この試験は差し替えない。
        public Task<EncounterDiseaseCancellations> CancellationsAsync(EncounterId encounter, CancellationToken cancellationToken) =>
            inner.CancellationsAsync(encounter, cancellationToken);
    }

    [Theory]
    [Trait("Req", "REQ-501-1")]
    [Trait("Hazard", "HZ-106")]
    [InlineData("zero")]
    [InlineData("receipt_system")]
    public async Task BL4b_a_disease_version_of_another_patient_from_the_port_stops_the_send_with_500_and_nothing_is_written_or_delivered(string owner)
    {
        var r = await Ready467Async(owner);
        var before = await MdWrittenAsync(r.S.Tenant);
        var status = (string?)(await GetEncounterAsync(r.S.Clerk, r.EncounterId))["status"];
        _swap = true;

        var response = await SendMdAsync(r.R);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(before, await MdWrittenAsync(r.S.Tenant));
        Assert.Equal(0, await DiseaseItemsAsync(r.S.Tenant));
        Assert.Equal(0, await MdSubmissionsAsync(r.S.Tenant));
        Assert.Equal(0, CallsOf("SubmitMedicalDataAsync"));
        Assert.Empty(Md().Received(r.S.Tenant.Id));
        Assert.Equal(status, (string?)(await GetEncounterAsync(r.S.Clerk, r.EncounterId))["status"]); // 「会計待ち」へ進めない

        // 下見も、別の患者の病名を出さない（500 か、送れない理由で止める）
        var preview = await PreviewAsync(r.S.Clerk, r.EncounterId);
        if (preview.StatusCode == HttpStatusCode.OK)
            Assert.DoesNotContain(HtnName, await preview.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        // 対照：食い違いがなければ送れる
        _swap = false;
        await SendMdIdAsync(r);
        Assert.Equal(2, await DiseaseItemsAsync(r.S.Tenant));
    }
}
