using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Zero.Kernel.Identifiers;
using Zero.Modules.Patients;

namespace Zero.Api.Tests.Reception.Insurance;

/// <summary>
/// 資格確認の途中で止まったとき（設計メモ 6.2節の7、9.1節）の受入試験（#530、リスクA）。実装より先に qa が書いた。実装前なので Status=Pending。
/// 「試験の差し込み口」の代わりに、ConfigureTestServices で Patients の確かめの記録の口（IPatientInsuranceVerificationRecorder）を、
/// 指定の結果を返すものに差し替える（前例：FhirApi の口の差し替え）。6 の GetAsync と 7 の口の呼び出しの間に別の端末で取り消された状況を、
/// 口が InsuranceRetracted を返すことで作る。
/// </summary>
[Trait("Issue", "530")]
[Trait("Status", "Pending")]
public sealed class Issue530RaceTests : Issue530Base
{
    private InsuranceVerificationOutcome _outcome = InsuranceVerificationOutcome.Recorded;

    protected override void ConfigureHost(IWebHostBuilder builder)
    {
        base.ConfigureHost(builder);
        builder.ConfigureTestServices(services =>
        {
            foreach (var d in services.Where(s => s.ServiceType == typeof(IPatientInsuranceVerificationRecorder)).ToList()) services.Remove(d);
            services.AddSingleton<IPatientInsuranceVerificationRecorder>(new Stub(() => _outcome));
        });
    }

    private sealed class Stub(Func<InsuranceVerificationOutcome> outcome) : IPatientInsuranceVerificationRecorder
    {
        public Task<InsuranceVerificationResult> RecordAsync(PatientId patient, InsuranceId insurance, DateOnly verifiedOn, InsuranceVerificationMethod method, Guid requestId, CancellationToken cancellationToken) =>
            Task.FromResult(new InsuranceVerificationResult(outcome(), null));
    }

    [Fact]
    [Trait("Hazard", "HZ-144")]
    public async Task Issue530_確かめの途中で件が取り消されたら409_insurance_retractedで受付の行もPatientsの行も監査も残らない()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        _outcome = InsuranceVerificationOutcome.InsuranceRetracted;
        var before = await WrittenAsync(c);
        var denials = await DenialRowsAsync(c);

        var r = await CheckAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId));
        await AssertProblemIsAsync(r, HttpStatusCode.Conflict, "insurance-retracted");

        Assert.Equal(before, await WrittenAsync(c)); // 受付の行・Patients の行・監査（資格確認・確かめ）が前と同じ
        Assert.Equal(denials, await DenialRowsAsync(c));
        Assert.Equal("none", (string)(await GetEncounterAsync(c.S.Clerk, c.EncounterId))["eligibility"]!); // 「確認済み」が残っていない
    }

    [Theory]
    [InlineData(InsuranceVerificationOutcome.NotFound)]
    [InlineData(InsuranceVerificationOutcome.FutureDate)]
    [InlineData(InsuranceVerificationOutcome.RequestIdReused)]
    public async Task Issue530_Patientsの口が思わない結果を返したら500で受付の行も残らない(InsuranceVerificationOutcome outcome)
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        _outcome = outcome;
        var before = await WrittenAsync(c);

        var r = await CheckAsync(c.S.Clerk, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId));
        Assert.Equal(HttpStatusCode.InternalServerError, r.StatusCode);
        Assert.Equal(before, await WrittenAsync(c));
    }

    [Fact]
    [Trait("Req", "REQ-207-3")]
    public async Task Issue530_看護師の確認済みは口を呼ばないので口が取り消しを返しても201で受付の行が残る()
    {
        var c = await NewCtxAsync();
        var m = await RecordInsAsync(c.S.Clerk, c.PatientId, MedicalBody(3));
        _outcome = InsuranceVerificationOutcome.InsuranceRetracted; // 呼ばれたらここで 409 になる
        var j = await CheckOkAsync(c.Nurse, c, ChkBody(c.PatientId, "verified", "online_qualification", m.InsuranceId));
        Assert.False((bool)j["insuranceVerificationRecorded"]!);
        Assert.Equal(1, await ChecksAsync(c));
    }
}
