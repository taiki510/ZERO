using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Zero.Modules.Access;

namespace Zero.Modules.Documents;

/// <summary>文書の口（documents.md 7.1）。</summary>
internal static class DocumentEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapPost("/encounters/{encounterId:guid}/documents", (Guid encounterId, JsonElement body, DocumentService s, CancellationToken ct) => s.CreateAsync(encounterId, body, ct))
            .RequireOperation(Operation.DocumentWrite);
        api.MapPut("/documents/{id:guid}/draft", (Guid id, JsonElement body, DocumentService s, CancellationToken ct) => s.SaveAsync(id, body, ct)).RequireOperation(Operation.DocumentWrite);
        api.MapPost("/documents/{id:guid}/draft/copies", (Guid id, JsonElement body, DocumentService s, CancellationToken ct) => s.CopyAsync(id, body, ct))
            .RequireOperation(Operation.DocumentWrite);
        api.MapPost("/documents/{id:guid}/draft/discard", (Guid id, JsonElement body, DocumentService s, CancellationToken ct) => s.DiscardAsync(id, body, ct))
            .RequireOperation(Operation.DocumentWrite);
        api.MapPost("/documents/{id:guid}/finalize", (Guid id, JsonElement body, DocumentService s, CancellationToken ct) => s.FinalizeAsync(id, body, ct))
            .RequireOperation(Operation.DocumentWrite);
        api.MapPost("/documents/{id:guid}/corrections", (Guid id, JsonElement body, DocumentService s, CancellationToken ct) => s.CorrectAsync(id, body, ct))
            .RequireOperation(Operation.DocumentWrite);
        api.MapPost("/documents/{id:guid}/cancellation", (Guid id, JsonElement body, DocumentService s, CancellationToken ct) => s.CancelAsync(id, body, ct))
            .RequireOperation(Operation.DocumentWrite);
        api.MapPost("/documents/{id:guid}/acknowledgements", (Guid id, JsonElement body, DocumentService s, CancellationToken ct) => s.AcknowledgeAsync(id, body, ct))
            .RequireOperation(Operation.DocumentWrite);

        api.MapGet("/documents/{id:guid}", (Guid id, HttpContext http, DocumentService s, CancellationToken ct) => s.ReadAsync(id, http, ct)).RequireOperation(Operation.DocumentPrintView);
        api.MapGet("/documents/{id:guid}/versions", (Guid id, HttpContext http, DocumentService s, CancellationToken ct) => s.VersionsAsync(id, http, ct))
            .RequireOperation(Operation.DocumentPrintView);
        api.MapGet("/documents/{id:guid}/versions/{versionId:guid}", (Guid id, Guid versionId, HttpContext http, DocumentService s, CancellationToken ct) => s.VersionAsync(id, versionId, http, ct))
            .RequireOperation(Operation.DocumentWriteView);
        api.MapGet("/documents/{id:guid}/source-candidates", (Guid id, HttpContext http, DocumentService s, CancellationToken ct) => s.CandidatesAsync(id, http, ct))
            .RequireOperation(Operation.DocumentWrite);
        api.MapGet("/documents/{id:guid}/copy-sources", (Guid id, HttpContext http, DocumentService s, CancellationToken ct) => s.CopySourcesAsync(id, http, ct))
            .RequireOperation(Operation.DocumentWrite);
        // 写し（copy）は、中身を読める医師だけ（DocumentService.PrintAsync が document.write.view も確かめる。8節）。
        api.MapPost("/documents/{id:guid}/prints", (Guid id, JsonElement body, HttpContext http, DocumentService s, CancellationToken ct) => s.PrintAsync(id, body, http, ct))
            .RequireOperation(Operation.DocumentPrint);
        api.MapPost("/documents/{id:guid}/handovers", (Guid id, JsonElement body, DocumentService s, CancellationToken ct) => s.HandOverAsync(id, body, ct))
            .RequireOperation(Operation.DocumentPrint);
        api.MapGet("/patients/{patientId:guid}/document-counts", (Guid patientId, HttpContext http, DocumentService s, CancellationToken ct) => s.CountsAsync(patientId, http, ct))
            .RequireOperation(Operation.DocumentPrintView);
        api.MapGet("/patients/{patientId:guid}/documents",(Guid patientId, HttpContext http, DocumentService s, CancellationToken ct) => s.ListAsync(patientId, http, ct))
            .RequireOperation(Operation.DocumentPrintView);
    }
}
