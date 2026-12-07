using System.Net.Http.Json;

namespace Zero.Api.Tests.TenantIsolation;

// アレルギー・既往歴・他院の処方薬のエンドポイント（#89、docs/specs/patient-background.md 6・7節・10.4節）の分離の事例。ApiIsolationHarnessTests が
// エンドポイントの一覧と照らす。分離そのものの確かめ（別の医療機関の患者・件・台帳の行を指す読み書きが、存在しないIDと同じ 404 で、目印が本文に
// 出ず、相手の行数が変わらない）は、Patients/Background/Issue89BackgroundSafetyAcceptanceTests.cs の ISO_ の試験と、順番を変える試験（種 89004）が
// 要求を送って確かめる。ResourceIds のキー：patient（Bの患者）。件の ID は B の患者の下の存在しない ID（パスの患者が先に 404 になる）。

internal abstract class BackgroundCase(string method, string path, string? body) : ITenantIsolationCase
{
    public string Method => method;

    public string RoutePattern => "/api/patients/{patientId}/" + path;

    private static string Fill(string path) =>
        path.Replace("{entryId:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal)
            .Replace("{category}", "drug", StringComparison.Ordinal)
            .Replace("{section}", "medical-history", StringComparison.Ordinal);

    private Task<HttpResponseMessage> SendAsync(HttpClient client, Guid patient, CancellationToken ct)
    {
        var url = $"/api/patients/{patient}/{Fill(path)}";
        return method == "GET" ? client.GetAsync(url, ct) : client.PostAsJsonAsync(url, Body(patient), ct);
    }

    private object Body(Guid patient) => body switch
    {
        "create_allergy" => new { requestId = Guid.NewGuid(), patientId = patient, category = "drug", cause = "カクウビーヤク", symptom = (string?)null },
        "correct_allergy" => new { patientId = patient, expectedVersionId = Guid.NewGuid(), category = "drug", cause = "カクウビーヤク", symptom = (string?)null },
        "create_history" => new { requestId = Guid.NewGuid(), patientId = patient, conditionName = "架空病", source = "self_report" },
        "create_outside" => new { requestId = Guid.NewGuid(), patientId = patient, drugName = "架空薬", prescriber = new { kind = "otc_supplement" }, source = "self_report" },
        "correct_history" => new { patientId = patient, expectedVersionId = Guid.NewGuid(), section = "medical_history", conditionName = "架空病", source = "self_report" },
        "retract" => new { patientId = patient, expectedVersionId = Guid.NewGuid(), reason = "試験" },
        "discontinue" => new { patientId = patient, expectedVersionId = Guid.NewGuid() },
        "reconfirm" => new { patientId = patient, expectedVersionId = Guid.NewGuid() },
        "none" => new { patientId = patient, expectedStateEventId = (Guid?)null, source = "self_report" },
        _ => (object)new { patientId = patient, expectedStateEventId = (Guid?)null },
    };

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        SendAsync(clientOfA, b.ResourceIds["patient"], ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => SendAsync(clientOfA, Guid.NewGuid(), ct);
}

internal sealed class BackgroundAllergiesReadCase() : BackgroundCase("GET", "allergies", null);

internal sealed class BackgroundAllergiesRefreshCase() : BackgroundCase("GET", "allergies/refresh", null);

internal sealed class BackgroundAllergyEntryReadCase() : BackgroundCase("GET", "allergies/entries/{entryId:guid}", null);

internal sealed class BackgroundAllergyCreateCase() : BackgroundCase("POST", "allergies/entries", "create_allergy");

internal sealed class BackgroundAllergyCorrectCase() : BackgroundCase("POST", "allergies/entries/{entryId:guid}/versions", "correct_allergy");

internal sealed class BackgroundAllergyRetractCase() : BackgroundCase("POST", "allergies/entries/{entryId:guid}/retraction", "retract");

internal sealed class BackgroundAllergyNoneCase() : BackgroundCase("POST", "allergies/categories/{category}/none-confirmations", "none");

internal sealed class BackgroundMedicalReadCase() : BackgroundCase("GET", "medical-background", null);

internal sealed class BackgroundMedicalRefreshCase() : BackgroundCase("GET", "medical-background/refresh", null);

internal sealed class BackgroundMedicalEntryReadCase() : BackgroundCase("GET", "medical-background/entries/{entryId:guid}", null);

internal sealed class BackgroundHistoryCreateCase() : BackgroundCase("POST", "medical-background/medical-history/entries", "create_history");

internal sealed class BackgroundOutsideCreateCase() : BackgroundCase("POST", "medical-background/outside-medications/entries", "create_outside");

internal sealed class BackgroundMedicalCorrectCase() : BackgroundCase("POST", "medical-background/entries/{entryId:guid}/versions", "correct_history");

internal sealed class BackgroundMedicalRetractCase() : BackgroundCase("POST", "medical-background/entries/{entryId:guid}/retraction", "retract");

internal sealed class BackgroundMedicalDiscontinueCase() : BackgroundCase("POST", "medical-background/entries/{entryId:guid}/discontinuation", "discontinue");

internal sealed class BackgroundMedicalReconfirmCase() : BackgroundCase("POST", "medical-background/entries/{entryId:guid}/reconfirmation", "reconfirm");

internal sealed class BackgroundMedicalNoneCase() : BackgroundCase("POST", "medical-background/sections/{section}/none-confirmations", "none");

internal sealed class BackgroundMedicalNoneReconfirmCase() : BackgroundCase("POST", "medical-background/sections/{section}/none-reconfirmations", "none_reconfirm");
