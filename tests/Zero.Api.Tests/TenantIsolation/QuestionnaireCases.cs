using System.Net.Http.Json;
using Zero.Api.Tests.Reception;

namespace Zero.Api.Tests.TenantIsolation;

// 問診の取り込みと確認のエンドポイント（#546、docs/specs/questionnaire-intake.md 7節）の分離の事例。ApiIsolationHarnessTests がエンドポイントの一覧と照らす。
// 分離そのものの確かめ（別の医療機関の受付・患者・問診・画像が、存在しない ID と同じ応答。一覧に出ない）は、
// Reception/Issue546QuestionnaireStateTests.cs（QI-17）と Issue546QuestionnaireIdentityTests.cs（別の医療機関の画像）の試験が、表の行単位の分離は TenantCatalogTests が確かめる。
// ResourceIds のキー（無ければ新しい ID）：encounter・patient・questionnaire・image・item。#546 の PR で足した。

internal static class QuestionnaireCaseIds
{
    public static Guid Of(OtherTenantData b, string key) => b.ResourceIds.TryGetValue(key, out var id) ? id : Guid.NewGuid();

    public static object Body(Guid patient, Guid encounter) =>
        new { requestId = Guid.NewGuid(), patientId = patient, encounterId = encounter, expectedChangeNumber = 1 };
}

/// <summary>
/// 問診の口の事例の共通の形。<paramref name="path"/> は路を組み立てる関数（ID のキーから値を引く関数を受け取る）。
/// <paramref name="withoutId"/> が真の口（一覧など、路に ID を取らないもの）は、存在しない ID での要求を作らない。
/// </summary>
internal abstract class QuestionnaireCase(string method, string routePattern, Func<Func<string, Guid>, string> path, bool withoutId = false) : ITenantIsolationCase
{
    public string Method => method;

    public string RoutePattern => routePattern;

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        SendAsync(clientOfA, key => QuestionnaireCaseIds.Of(b, key), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) =>
        withoutId ? null : SendAsync(clientOfA, _ => Guid.NewGuid(), ct);

    private Task<HttpResponseMessage> SendAsync(HttpClient client, Func<string, Guid> id, CancellationToken ct)
    {
        var url = path(id);
        return method switch
        {
            "GET" => client.GetAsync(url, ct),
            "PUT" => client.PutAsJsonAsync(url, QuestionnaireCaseIds.Body(id("patient"), id("encounter")), ct),
            _ => client.PostAsJsonAsync(url, QuestionnaireCaseIds.Body(id("patient"), id("encounter")), ct),
        };
    }
}

// ---- 項目の管理（7.6。医療機関の設定。路に医療機関を取らない）----

internal sealed class ListQuestionnaireItemsCase() : QuestionnaireCase("GET", "/api/questionnaire-items", _ => "/api/questionnaire-items", withoutId: true);

internal sealed class CreateQuestionnaireItemCase() : QuestionnaireCase("POST", "/api/admin/questionnaire-items", _ => "/api/admin/questionnaire-items", withoutId: true);

internal sealed class AddStandardQuestionnaireItemsCase()
    : QuestionnaireCase("POST", "/api/admin/questionnaire-items/standard", _ => "/api/admin/questionnaire-items/standard", withoutId: true);

internal sealed class UpdateQuestionnaireItemCase()
    : QuestionnaireCase("PUT", "/api/admin/questionnaire-items/{itemId:guid}", id => $"/api/admin/questionnaire-items/{id("item")}");

// ---- 受付・患者ごと（7.1・7.2）----

internal sealed class CreateQuestionnaireCase()
    : QuestionnaireCase("POST", "/api/encounters/{encounterId}/questionnaires", id => $"/api/encounters/{id("encounter")}/questionnaires");

/// <summary>問診のない受付への最初の画像の添付（6.2a）。受付の照合は画像の確かめの後にあるので、本物の画像を送って、そこまで進める。</summary>
internal sealed class CreateQuestionnaireWithImageCase : ITenantIsolationCase
{
    public string Method => "POST";

    public string RoutePattern => "/api/encounters/{encounterId}/questionnaires/images";

    public Task<HttpResponseMessage> SendTargetingOtherTenantAsync(HttpClient clientOfA, OtherTenantData b, CancellationToken ct) =>
        SendAsync(clientOfA, QuestionnaireCaseIds.Of(b, "encounter"), QuestionnaireCaseIds.Of(b, "patient"), ct);

    public Task<HttpResponseMessage>? SendWithNonexistentIdAsync(HttpClient clientOfA, CancellationToken ct) => SendAsync(clientOfA, Guid.NewGuid(), Guid.NewGuid(), ct);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, Guid encounter, Guid patient, CancellationToken ct)
    {
        using var content = new ByteArrayContent(Issue546ImageSamples.Jpeg());
        content.Headers.ContentType = new("image/jpeg");
        return await client.PostAsync($"/api/encounters/{encounter}/questionnaires/images?patientId={patient}&kind=questionnaire&requestId={Guid.NewGuid()}", content, ct);
    }
}

internal sealed class RelinkQuestionnaireCase()
    : QuestionnaireCase("POST", "/api/encounters/{encounterId}/questionnaire-links", id => $"/api/encounters/{id("encounter")}/questionnaire-links");

internal sealed class ReadQuestionnaireCase()
    : QuestionnaireCase("GET", "/api/encounters/{encounterId}/questionnaire", id => $"/api/encounters/{id("encounter")}/questionnaire?patientId={id("patient")}");

internal sealed class RefreshQuestionnaireCase()
    : QuestionnaireCase("GET", "/api/encounters/{encounterId}/questionnaire/refresh", id => $"/api/encounters/{id("encounter")}/questionnaire/refresh?patientId={id("patient")}");

internal sealed class PatientQuestionnairesCase()
    : QuestionnaireCase("GET", "/api/patients/{patientId:guid}/questionnaires", id => $"/api/patients/{id("patient")}/questionnaires");

// ---- 問診ごと（7.1・7.3）----

internal sealed class AttachQuestionnaireImageCase()
    : QuestionnaireCase("POST", "/api/questionnaires/{questionnaireId:guid}/images", id => $"/api/questionnaires/{id("questionnaire")}/images");

internal sealed class QuestionnaireImageContentCase()
    : QuestionnaireCase("GET", "/api/questionnaires/{questionnaireId:guid}/images/{imageId:guid}/content",
        id => $"/api/questionnaires/{id("questionnaire")}/images/{id("image")}/content?encounterId={id("encounter")}&patientId={id("patient")}");

internal sealed class RemoveQuestionnaireImageCase()
    : QuestionnaireCase("POST", "/api/questionnaires/{questionnaireId:guid}/images/{imageId:guid}/removal",
        id => $"/api/questionnaires/{id("questionnaire")}/images/{id("image")}/removal");

internal sealed class TransferQuestionnaireImageCase()
    : QuestionnaireCase("POST", "/api/questionnaires/{questionnaireId:guid}/image-transfers", id => $"/api/questionnaires/{id("questionnaire")}/image-transfers");

internal sealed class EnterQuestionnaireCase()
    : QuestionnaireCase("POST", "/api/questionnaires/{questionnaireId:guid}/entries", id => $"/api/questionnaires/{id("questionnaire")}/entries");

internal sealed class ConfirmQuestionnaireCase()
    : QuestionnaireCase("POST", "/api/questionnaires/{questionnaireId:guid}/confirmations", id => $"/api/questionnaires/{id("questionnaire")}/confirmations");

internal sealed class UnlinkQuestionnaireCase()
    : QuestionnaireCase("POST", "/api/questionnaires/{questionnaireId:guid}/unlink", id => $"/api/questionnaires/{id("questionnaire")}/unlink");

internal sealed class QuestionnaireHistoryCase()
    : QuestionnaireCase("GET", "/api/questionnaires/{questionnaireId:guid}/history",
        id => $"/api/questionnaires/{id("questionnaire")}/history?encounterId={id("encounter")}&patientId={id("patient")}");

// ---- 結び付いていない問診・別の患者の画像（7.5）----

internal sealed class UnlinkedQuestionnairesCase() : QuestionnaireCase("GET", "/api/unlinked-questionnaires", _ => "/api/unlinked-questionnaires", withoutId: true);

internal sealed class UnlinkedQuestionnaireCase()
    : QuestionnaireCase("GET", "/api/unlinked-questionnaires/{questionnaireId:guid}", id => $"/api/unlinked-questionnaires/{id("questionnaire")}");

internal sealed class UnlinkedQuestionnaireImageContentCase()
    : QuestionnaireCase("GET", "/api/unlinked-questionnaires/{questionnaireId:guid}/images/{imageId:guid}/content",
        id => $"/api/unlinked-questionnaires/{id("questionnaire")}/images/{id("image")}/content");

internal sealed class MisfiledQuestionnaireImagesCase()
    : QuestionnaireCase("GET", "/api/misfiled-questionnaire-images", _ => "/api/misfiled-questionnaire-images", withoutId: true);

internal sealed class MisfiledQuestionnaireImageContentCase()
    : QuestionnaireCase("GET", "/api/misfiled-questionnaire-images/{imageId:guid}/content", id => $"/api/misfiled-questionnaire-images/{id("image")}/content");
