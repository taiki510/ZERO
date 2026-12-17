using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Identifiers;
using Zero.Modules.Patients;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// PR #854 の臨床安全レビューの推奨（LV-22）：未確認の一覧（7.3）の行・知らせの患者の表示がない不整合では、欠けた行を出したり識別の欄を null にしたりせず、
/// 応答全体を失敗にする（設計メモ 7.3 の組み立ての (3)。architect の答え issuecomment-7749495265 の3）。患者は消さないので本来は起きない不整合のため、
/// ConfigureTestServices で Patients の公開の口 IPatientDirectory を、指定の患者の表示だけを返さないものに包んで作る（前例：Issue530RaceTests の口の差し替え）。
/// 実装の PR（開発担当）が書いた。架空のデータだけを使う。
/// </summary>
[Trait("Issue", "534")]
public sealed class Issue534MissingBannerTests : Issue534LabReviewTestBase
{
    private PatientId? _hidden;

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureTestServices(services =>
        {
            var original = services.Last(s => s.ServiceType == typeof(IPatientDirectory));
            services.Remove(original);
            services.AddScoped<IPatientDirectory>(sp => new HidingDirectory(Create(original, sp), () => _hidden));
        });
    }

    private static IPatientDirectory Create(ServiceDescriptor d, IServiceProvider sp) =>
        (IPatientDirectory)(d.ImplementationInstance ?? d.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, d.ImplementationType!));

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
    [Trait("Req", "REQ-604-1")]
    [Trait("Hazard", "HZ-010")]
    public async Task LV22_when_a_row_patients_banner_is_missing_the_whole_pending_list_fails_and_no_row_is_shown_without_its_identity()
    {
        var v = await LvSetupAsync();
        await LinkedReportAsync(v, "MB-1");
        var hiddenReport = await LinkedReportAsync(v, "MB-2", person: 2);
        Assert.Equal(2, Items(await PendingOkAsync(v.DoctorA)).Length); // 不整合のない間は2行

        _hidden = PatientId.From(Guid.Parse(v.C.P2));
        var before = await AuditCountAsync(v.S.Tenant, "lab_reviews.pending_viewed");
        foreach (var scope in new[] { "mine", "all" })
        {
            var response = await PendingRawAsync(v.DoctorA, scope);
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync(Ct);
            Assert.DoesNotContain(hiddenReport, body, StringComparison.Ordinal); // 欠けた行を出さない
            Assert.DoesNotContain("\"items\"", body, StringComparison.Ordinal); // ほかの行だけを出すこともしない
            Assert.DoesNotContain("patientNumber", body, StringComparison.Ordinal);
        }

        Assert.Equal(before, await AuditCountAsync(v.S.Tenant, "lab_reviews.pending_viewed")); // 失敗した読みは「読んだ」と残さない
        _hidden = null;
        Assert.Equal(2, Items(await PendingOkAsync(v.DoctorA)).Length);
    }
}
