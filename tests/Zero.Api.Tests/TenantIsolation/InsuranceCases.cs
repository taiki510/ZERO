using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// 保険の記録のエンドポイント（#90、docs/specs/insurance.md 5節・10.4節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の患者・件・版を指す読み書きが、存在しないIDと同じ 404 で、相手の行数が変わらない）は、
// Patients/Insurance/Issue90InsuranceTests.cs の ISO_ の試験が要求を送って確かめる。ResourceIds のキー：patient（Bの患者）。

internal abstract class InsuranceCase(string method, string path, string? body) : ITenantIsolationCase
{
    public string Method => method;

    public string RoutePattern => "/api/patients/{patientId}/insurances" + path;

    private static string Fill(string path) =>
        path.Replace("{insuranceId:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal)
            .Replace("{versionId:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal);

    private Task<HttpResponseMessage> SendAsync(HttpClient client, Guid patient, CancellationToken ct)
    {
        var url = $"/api/patients/{patient}/insurances{Fill(path)}";
        return method == "GET" ? client.GetAsync(url, ct) : client.PostAsJsonAsync(url, Body(patient), ct);
    }

    private object Body(Guid patient) => body switch
    {
        "create" => new { requestId = Guid.NewGuid(), patientId = patient, kind = "public_expense", payerNumber = "54000004" },
        "update" => new { patientId = patient, expectedVersionId = Guid.NewGuid(), payerNumber = "54000004" },
        "retract" => new { patientId = patient, expectedVersionId = Guid.NewGuid(), reason = "試験" },
        "verify" => new { patientId = patient, requestId = Guid.NewGuid(), verifiedOn = "2026-01-05", method = "other" },
        _ => (object)new { },
    };

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        SendAsync(clientOfA, b.ResourceIds["patient"], ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => SendAsync(clientOfA, Guid.NewGuid(), ct);
}

internal sealed class InsuranceReadCase() : InsuranceCase("GET", "", null);

internal sealed class InsuranceCreateCase() : InsuranceCase("POST", "", "create");

internal sealed class InsuranceUpdateCase() : InsuranceCase("POST", "/{insuranceId:guid}/versions", "update");

internal sealed class InsuranceRetractCase() : InsuranceCase("POST", "/{insuranceId:guid}/retraction", "retract");

internal sealed class InsuranceVerifyCase() : InsuranceCase("POST", "/{insuranceId:guid}/verifications", "verify");

internal sealed class InsuranceReviewAcknowledgeCase() : InsuranceCase("POST", "/{insuranceId:guid}/versions/{versionId:guid}/review-acknowledgement", "ack");
