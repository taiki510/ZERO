using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Identifiers;
using Zero.Modules.Patients;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// PR #1100 の臨床安全レビューの推奨 R1（#713 の申し送り）：報告の詳細（7.7）と結び付ける前の確かめ（7.4）で、患者の表示がない不整合のときは、
/// 患者の欄を null にしたり、その結び付けだけを落としたりせず、応答全体を失敗にする。照合の画面は、この患者の表示で相手を確かめるため（docs/specs/lab-results-import.md 13.13 の A2・A3）。
/// 患者は消さないので本来は起きない不整合のため、Issue534MissingBannerTests と同じ形で、公開の口を包んで作る。qa が書いた。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "713")]
public sealed class Issue1092MissingBannerTests : Issue1092LabReadsTestBase
{
    private PatientId? _hidden;

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureTestServices(services =>
        {
            var original = services.Last(s => s.ServiceType == typeof(IPatientDirectory));
            services.Remove(original);
            services.AddScoped<IPatientDirectory>(sp => new HidingDirectory(
                (IPatientDirectory)(original.ImplementationInstance ?? original.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!)),
                () => _hidden));
        });
    }

    /// <summary>GetBannersAsync の結果から、指定の患者だけを落とす（ほかはそのまま渡す）。</summary>
    private sealed class HidingDirectory(IPatientDirectory inner, Func<PatientId?> hidden) : IPatientDirectory
    {
        public Task<bool> ExistsAsync(PatientId id, CancellationToken cancellationToken) => inner.ExistsAsync(id, cancellationToken);

        public Task<PatientBanner?> GetBannerAsync(PatientId id, CancellationToken cancellationToken) => inner.GetBannerAsync(id, cancellationToken);

        public async Task<IReadOnlyDictionary<PatientId, PatientBanner>> GetBannersAsync(IReadOnlyCollection<PatientId> ids, CancellationToken cancellationToken)
        {
            var all = await inner.GetBannersAsync(ids, cancellationToken);
            return hidden() is { } h ? all.Where(p => p.Key != h).ToDictionary(p => p.Key, p => p.Value) : all;
        }

        public Task<PatientDemographics?> GetDemographicsAsync(PatientId id, int version, CancellationToken cancellationToken) =>
            inner.GetDemographicsAsync(id, version, cancellationToken);

        public Task<int?> GetCurrentDemographicsVersionAsync(PatientId id, CancellationToken cancellationToken) => inner.GetCurrentDemographicsVersionAsync(id, cancellationToken);

        public Task<PatientIdentityKey?> GetIdentityKeyAsync(PatientId id, CancellationToken cancellationToken) => inner.GetIdentityKeyAsync(id, cancellationToken);

        public Task<IReadOnlyDictionary<PatientId, PatientIdentityKey>> GetIdentityKeysAsync(IReadOnlyCollection<PatientId> ids, CancellationToken cancellationToken) =>
            inner.GetIdentityKeysAsync(ids, cancellationToken);
    }

    [Fact]
    [Trait("Req", "REQ-602-2")]
    [Trait("Req", "REQ-602-4")]
    public async Task A2_A3_when_a_patients_banner_is_missing_the_detail_and_the_link_preview_fail_as_a_whole_and_no_link_is_shown_without_its_identity()
    {
        // 前の結び付けは P3、今の結び付けは P1。どちらの表示が欠けても、残りだけを返さない
        var w = await WorldAsync();
        var reportId = await NeverLinkedAsync(w, "ZQMB-1");
        await LinkToAsync(w, w.Clerk, reportId, w.P3, 1, w.O3);
        AssertSuccess(await UnlinkAsync(w.Clerk, reportId, 1, w.P3.Id));
        await LinkToAsync(w, w.Clerk, reportId, w.P1, 2);
        await OkRawAsync(DetailAsync(w.Clerk, reportId), "不整合のない間の詳細");

        foreach (var hidden in new[] { w.P1, w.P3 })
        {
            _hidden = PatientId.From(Guid.Parse(hidden.Id));
            foreach (var reader in new[] { w.Clerk, w.Nurse, w.DoctorA })
            {
                await FailsAsync(DetailAsync(reader, reportId));
            }

            _hidden = null;
        }

        var unlinked = await NeverLinkedAsync(w, "ZQMB-2");
        Task<HttpResponseMessage> Preview() => w.Clerk.GetAsync($"{Reports}/{unlinked}/link-preview?patientId={w.P1.Id}");
        await OkRawAsync(Preview(), "不整合のない間の並べ");
        _hidden = PatientId.From(Guid.Parse(w.P1.Id));
        await FailsAsync(Preview());
    }

    private static async Task FailsAsync(Task<HttpResponseMessage> send)
    {
        var response = await send;
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        foreach (var part in new[] { "\"links\"", "\"patient\"", "patientNumber", "birthDate", "\"differences\"", "花子", "カクウ" })
        {
            Assert.DoesNotContain(part, body, StringComparison.Ordinal);
        }
    }
}
