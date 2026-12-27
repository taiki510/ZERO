using System.Net.Http.Json;
using Zero.Api.Tests.Documents;

namespace Zero.Api.Tests.TenantIsolation;

// 文書と様式のエンドポイント（#550、docs/specs/documents.md 6節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 実在する別の医療機関の文書・版・受付・様式・渡し方を渡して「存在しない ID と同じ応答」になることと、一覧・書き出しに出ないことは
// Documents/Issue550RoleAuditTests.cs・Issue550PrintRoleAuditTests.cs（DOC26_NFR015_1_…）が、表の行単位の分離は TenantCatalogTests と Issue550DatabaseTests が確かめる。
// ResourceIds のキー（無ければ新しい ID）：encounter・patient・document・documentVersion・documentTemplate・documentHandoverMethod。

/// <summary>道の {…} を、別の医療機関の ID（または存在しない ID）に替えて送る共通の形。</summary>
internal abstract class DocumentIsolationCase(string method, string pattern) : ITenantIsolationCase
{
    public string Method => method;

    public string RoutePattern => pattern.Replace("}", ":guid}", StringComparison.Ordinal);

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        SendAsync(clientOfA, key => b.ResourceIds.TryGetValue(key, out var id) ? id : Guid.NewGuid(), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => SendAsync(clientOfA, _ => Guid.NewGuid(), ct);

    private Task<HttpResponseMessage> SendAsync(HttpClient client, Func<string, Guid> idOf, CancellationToken ct)
    {
        var path = pattern.Replace("{encounterId}", idOf("encounter").ToString(), StringComparison.Ordinal).Replace("{patientId}", idOf("patient").ToString(), StringComparison.Ordinal)
            .Replace("{versionId}", idOf("documentVersion").ToString(), StringComparison.Ordinal)
            .Replace("{id}", idOf(pattern.Contains("document-templates", StringComparison.Ordinal) ? "documentTemplate"
                : pattern.Contains("handover-methods", StringComparison.Ordinal) ? "documentHandoverMethod" : "document").ToString(), StringComparison.Ordinal);
        if (method == "GET")
        {
            // 文書を指す読みは、患者と受付のクエリが要る。付けないと 400 で止まり、分離を確かめたことにならない。
            return client.GetAsync(pattern.StartsWith("/api/documents/", StringComparison.Ordinal) ? $"{path}?patientId={idOf("patient")}&encounterId={idOf("encounter")}" : path, ct);
        }

        var body = BodyOf(pattern[(pattern.LastIndexOf('/') + 1)..], idOf);
        if (pattern.StartsWith("/api/documents/", StringComparison.Ordinal))
        {
            (body["patientId"], body["encounterId"]) = (idOf("patient"), idOf("encounter"));
        }

        return method switch
        {
            "PUT" => client.PutAsJsonAsync(path, body, ct),
            "PATCH" => client.PatchAsJsonAsync(path, body, ct),
            _ => client.PostAsJsonAsync(path, body, ct),
        };
    }

    /// <summary>口ごとに、受け付けられる形の本文（形の誤りの 400 で止まると、分離を確かめたことにならない。PR #1187 のセキュリティ R2）。</summary>
    private Dictionary<string, object?> BodyOf(string tail, Func<string, Guid> idOf)
    {
        var version = idOf("documentVersion");
        (string, object?)[] values = tail switch
        {
            "draft" => [("expectedRevision", 1), ("fields", Array.Empty<object>())],
            "copies" => [("expectedRevision", 1), ("sourceVersionId", version), ("fieldKeys", new[] { "goal" })],
            "discard" => [("requestId", Guid.NewGuid()), ("versionNumber", 1), ("attemptNumber", 1), ("reason", "架空の理由")],
            "finalize" => [("requestId", Guid.NewGuid()), ("expectedRevision", 1), ("acknowledged", Array.Empty<object>())],
            "corrections" => [("requestId", Guid.NewGuid()), ("baseVersionId", version)],
            "cancellation" => [("requestId", Guid.NewGuid()), ("versionId", version), ("reason", "架空の理由")],
            "acknowledgements" => [("requestId", Guid.NewGuid()), ("versionId", version), ("acknowledged", Array.Empty<object>())],
            "prints" => [("requestId", Guid.NewGuid()), ("versionId", version), ("printKind", "handout")],
            "handovers" => [("requestId", Guid.NewGuid()), ("versionId", version), ("methodId", idOf("documentHandoverMethod")), ("handoverEncounterId", idOf("encounter"))],
            "documents" => [("requestId", Guid.NewGuid()), ("patientId", idOf("patient")), ("templateId", idOf("documentTemplate"))],
            "versions" => [("requestId", Guid.NewGuid()), ("expectedVersion", 1), ("title", "架空の様式"), ("fields", new[] { new { fieldKey = "identity", kind = "patient_identity", label = "患者" } })],
            "{id}" => pattern.Contains("document-templates", StringComparison.Ordinal) ? [("expectedRevision", 1), ("active", true)] : [("active", true)],
            _ => throw new InvalidOperationException($"{tail} の本文がない"),
        };
        var body = values.ToDictionary(v => v.Item1, v => v.Item2);
        if (DocumentDraftNumbers.InBodies && (tail is "draft" or "copies" or "finalize")) (body["versionNumber"], body["attemptNumber"]) = (1, 1);
        return body;
    }
}

/// <summary>医療機関を入力に取らない口（今の医療機関の様式・検査の項目だけを返す・作る）。</summary>
internal abstract class DocumentTemplateCollectionCase(string method, string path) : ITenantIsolationCase
{
    public string Method => method;

    public string RoutePattern => path;

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        method == "GET" ? clientOfA.GetAsync(path, ct) : clientOfA.PostAsJsonAsync(path, new { requestId = Guid.NewGuid() }, ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => null;
}

internal sealed class SaveDocumentCase() : DocumentIsolationCase("PUT", "/api/documents/{id}/draft");

internal sealed class CopyDocumentCase() : DocumentIsolationCase("POST", "/api/documents/{id}/draft/copies");

internal sealed class DiscardDocumentCase() : DocumentIsolationCase("POST", "/api/documents/{id}/draft/discard");

internal sealed class FinalizeDocumentCase() : DocumentIsolationCase("POST", "/api/documents/{id}/finalize");

internal sealed class CorrectDocumentCase() : DocumentIsolationCase("POST", "/api/documents/{id}/corrections");

internal sealed class CancelDocumentCase() : DocumentIsolationCase("POST", "/api/documents/{id}/cancellation");

internal sealed class AcknowledgeDocumentCase() : DocumentIsolationCase("POST", "/api/documents/{id}/acknowledgements");

internal sealed class ReadDocumentCase() : DocumentIsolationCase("GET", "/api/documents/{id}");

internal sealed class ListDocumentVersionsCase() : DocumentIsolationCase("GET", "/api/documents/{id}/versions");

internal sealed class ReadDocumentVersionCase() : DocumentIsolationCase("GET", "/api/documents/{id}/versions/{versionId}");

internal sealed class DocumentSourceCandidatesCase() : DocumentIsolationCase("GET", "/api/documents/{id}/source-candidates");

internal sealed class DocumentCopySourcesCase() : DocumentIsolationCase("GET", "/api/documents/{id}/copy-sources");

internal sealed class CreateDocumentCase() : DocumentIsolationCase("POST", "/api/encounters/{encounterId}/documents");

internal sealed class ListPatientDocumentsCase() : DocumentIsolationCase("GET", "/api/patients/{patientId}/documents");

internal sealed class PrintDocumentCase() : DocumentIsolationCase("POST", "/api/documents/{id}/prints");

internal sealed class HandOverDocumentCase() : DocumentIsolationCase("POST", "/api/documents/{id}/handovers");

internal sealed class CountPatientDocumentsCase() : DocumentIsolationCase("GET", "/api/patients/{patientId}/document-counts");

internal sealed class ListDocumentHandoverMethodsCase() : DocumentTemplateCollectionCase("GET", "/api/document-handover-methods/");

internal sealed class CreateDocumentHandoverMethodCase() : DocumentTemplateCollectionCase("POST", "/api/document-handover-methods/");

internal sealed class UpdateDocumentHandoverMethodCase() : DocumentIsolationCase("PATCH", "/api/document-handover-methods/{id}");

internal sealed class AddDocumentTemplateVersionCase() : DocumentIsolationCase("POST", "/api/document-templates/{id}/versions");

internal sealed class ListDocumentTemplatesCase() : DocumentTemplateCollectionCase("GET", "/api/document-templates/");

internal sealed class ListDocumentTemplateLabItemsCase() : DocumentTemplateCollectionCase("GET", "/api/document-templates/lab-items");

internal sealed class CreateDocumentTemplateCase() : DocumentTemplateCollectionCase("POST", "/api/document-templates/");

internal sealed class UpdateDocumentTemplateCase() : DocumentIsolationCase("PATCH", "/api/document-templates/{id}");
