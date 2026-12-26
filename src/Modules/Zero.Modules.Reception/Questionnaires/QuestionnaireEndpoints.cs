using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Npgsql;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using static Zero.Modules.Reception.Questionnaires.QuestionnaireDeps;

namespace Zero.Modules.Reception.Questionnaires;

/// <summary>
/// 問診の取り込みと確認の API（docs/specs/questionnaire-intake.md 7節）。入口は書き込みが questionnaire.import、読みが questionnaire.import.view（7.4）。
/// 項目の管理は settings.update・settings.read。読みの応答は「患者の申告」（provenance: patient-reported）で、確定した記録と別の口で返す（3.6）。
/// </summary>
internal static class QuestionnaireEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        var write = Operation.QuestionnaireImport;
        var read = Operation.QuestionnaireImportView;

        api.MapGet("/questionnaire-items", ListItemsAsync).RequireAnyOperation(read, Operation.SettingsRead);
        api.MapPost("/admin/questionnaire-items", CreateItemAsync).RequireOperation(Operation.SettingsUpdate);
        api.MapPost("/admin/questionnaire-items/standard", AddStandardItemsAsync).RequireOperation(Operation.SettingsUpdate);
        api.MapPut("/admin/questionnaire-items/{itemId:guid}", UpdateItemAsync).RequireOperation(Operation.SettingsUpdate);

        api.MapPost("/encounters/{encounterId}/questionnaires", QuestionnaireWriteEndpoints.CreateAsync).RequireOperation(write);
        api.MapPost("/encounters/{encounterId}/questionnaire-links", QuestionnaireWriteEndpoints.RelinkAsync).RequireOperation(write);
        api.MapGet("/encounters/{encounterId}/questionnaire", (EncounterId encounterId, Guid? patientId, string? accessReason, HttpContext http, QuestionnaireDeps d) =>
            ReadAsync(encounterId, patientId, accessReason, refresh: false, http, d)).RequireOperation(read);
        api.MapGet("/encounters/{encounterId}/questionnaire/refresh", (EncounterId encounterId, Guid? patientId, string? accessReason, HttpContext http, QuestionnaireDeps d) =>
            ReadAsync(encounterId, patientId, accessReason, refresh: true, http, d)).RequireOperation(read).WithMetadata(DoesNotExtendSessionMetadata.Instance);
        api.MapGet("/patients/{patientId:guid}/questionnaires", PatientListAsync).RequireOperation(read);

        // 画像の受け取りは本文をそのまま読む（multipart・フォームを使わない。一時ファイルを作らない。3.3）。上限は 5 MiB（QuestionnaireImageEndpoints.MaxBytes）。
        api.MapPost("/encounters/{encounterId}/questionnaires/images", QuestionnaireImageEndpoints.CreateWithImageAsync).RequireOperation(write)
            .WithMetadata(new RequestSizeLimitAttribute(QuestionnaireImageEndpoints.MaxRequestBytes));
        api.MapPost("/questionnaires/{questionnaireId:guid}/images", QuestionnaireImageEndpoints.AttachAsync).RequireOperation(write)
            .WithMetadata(new RequestSizeLimitAttribute(QuestionnaireImageEndpoints.MaxRequestBytes));
        api.MapGet("/questionnaires/{questionnaireId:guid}/images/{imageId:guid}/content", QuestionnaireImageEndpoints.ContentOfLinkedAsync).RequireOperation(read);
        api.MapPost("/questionnaires/{questionnaireId:guid}/images/{imageId:guid}/removal", QuestionnaireWriteEndpoints.RemoveAsync).RequireOperation(write);
        api.MapPost("/questionnaires/{questionnaireId:guid}/image-transfers", QuestionnaireWriteEndpoints.TransferAsync).RequireOperation(write);
        api.MapPost("/questionnaires/{questionnaireId:guid}/entries", QuestionnaireWriteEndpoints.EntryAsync).RequireOperation(write);
        api.MapPost("/questionnaires/{questionnaireId:guid}/confirmations", QuestionnaireWriteEndpoints.ConfirmAsync).RequireOperation(write);
        api.MapPost("/questionnaires/{questionnaireId:guid}/unlink", QuestionnaireWriteEndpoints.UnlinkAsync).RequireOperation(write);
        api.MapGet("/questionnaires/{questionnaireId:guid}/history", HistoryAsync).RequireOperation(read);

        api.MapGet("/unlinked-questionnaires", UnlinkedListAsync).RequireOperation(write);
        api.MapGet("/unlinked-questionnaires/{questionnaireId:guid}", UnlinkedDetailAsync).RequireOperation(write);
        api.MapGet("/unlinked-questionnaires/{questionnaireId:guid}/images/{imageId:guid}/content", QuestionnaireImageEndpoints.ContentOfUnlinkedAsync).RequireOperation(write);
        api.MapGet("/misfiled-questionnaire-images", MisfiledListAsync).RequireOperation(write);
        api.MapGet("/misfiled-questionnaire-images/{imageId:guid}/content", QuestionnaireImageEndpoints.ContentOfMisfiledAsync).RequireOperation(write);
    }

    // ---- 7.2 受付ごとの読み・自動の読み直し ----

    private static async Task<IResult> ReadAsync(EncounterId encounterId, Guid? patientId, string? accessReason, bool refresh, HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        if (patientId is not { } patient)
        {
            return Problem(StatusCodes.Status400BadRequest, "questionnaire-query-invalid", "患者を指定してください");
        }

        if (refresh && !d.OpenToken.IsValid(http.Request.Headers[QuestionnaireOpenToken.Header].ToString(), patient, encounterId.Value))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await d.Recorder.RecordFailureAsync(
                new AuditEvent(AuditAction.AuthorizationDenied, AuditOutcome.Denied) { Target = Target(AuditTargetType.Encounter, encounterId.Value) }, timeout.Token);
            return Problem(StatusCodes.Status403Forbidden, "refresh-not-opened", "この受付を開き直してください");
        }

        await d.Store.UnitOfWork.BeginAsync(ct);
        var encounter = await d.Store.EncounterAsync(encounterId.Value, ct);
        if (encounter is null)
        {
            return await d.NotFoundAsync();
        }

        if (encounter.PatientId != patient)
        {
            return await d.MismatchAsync(patient, Target(AuditTargetType.Encounter, encounterId.Value));
        }

        // 患者の情報を読む前に、閲覧の記録を共通の確かめに通す（受付が今日でなければ受付のない閲覧。理由の設定もここで効く。6.9）
        var viewed = Target(refresh ? AuditTargetType.QuestionnaireRefresh : AuditTargetType.Encounter, encounterId.Value);
        if (await d.OpenAsync(patient, await d.IsTodayAsync(encounter, ct), accessReason, viewed, ct) is { } denied)
        {
            return denied;
        }

        var link = await d.Store.LiveLinkOnEncounterAsync(encounterId.Value, ct);
        var questionnaire = link is null ? null : await d.Views.BuildAsync(link, ct);
        var unlinked = await d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT questionnaire_id, unlinked_at, unlinked_by, reason FROM reception.questionnaire_unlink WHERE encounter_id = @e ORDER BY unlinked_at, id
            """), x => (Q: x.GetGuid(0), At: x.GetFieldValue<DateTimeOffset>(1), By: x.GetGuid(2), Reason: x.GetString(3)), ct, ("e", encounterId.Value));
        await d.Views.LoadNamesAsync(unlinked.Select(u => u.By), ct);
        await d.Store.UnitOfWork.CommitAsync(ct); // 閲覧の記録を書いてから患者の情報を返す
        return Results.Json(new Dictionary<string, object?>
        {
            ["patientId"] = patient,
            ["encounterId"] = encounterId.Value,
            ["questionnaire"] = questionnaire,
            ["unlinkedFromThisEncounter"] = unlinked.Select(u => new Dictionary<string, object?>
            {
                ["questionnaireId"] = u.Q, ["unlinkedAt"] = u.At, ["unlinkedBy"] = d.Views.Staff(u.By), ["reason"] = u.Reason,
            }).ToList(),
            ["openToken"] = refresh ? null : d.OpenToken.Issue(patient, encounterId.Value),
        });
    }

    // ---- 7.2 患者ごとの一覧 ----

    private static async Task<IResult> PatientListAsync(Guid patientId, string? accessReason, HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        await d.Store.UnitOfWork.BeginAsync(ct);

        // 応答が空でも閲覧に数える（どの受付に問診があるかを読んだことになるため。8節の表）。今日の受付の有無は患者で決める（患者ごとの読み。検査結果の表と同じ）
        var hasVisitToday = await d.Encounters.HasVisitTodayAsync(PatientId.From(patientId), ct);
        if (await d.OpenAsync(patientId, hasVisitToday, accessReason, Target(AuditTargetType.QuestionnaireList, patientId), ct) is { } denied)
        {
            return denied;
        }

        var rows = await d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT l.questionnaire_id, l.encounter_id, e.service_date, s.last_change_number,
                   (SELECT max(c.confirmed_through_change_number) FROM reception.questionnaire_confirmation c WHERE c.tenant_id = l.tenant_id AND c.link_id = l.id),
                   (SELECT count(*) FROM reception.questionnaire_image i WHERE i.tenant_id = l.tenant_id AND i.questionnaire_id = l.questionnaire_id
                      AND NOT EXISTS (SELECT 1 FROM reception.questionnaire_image_removal r WHERE r.tenant_id = i.tenant_id AND r.image_id = i.id)),
                   EXISTS (SELECT 1 FROM reception.questionnaire_entry_version v WHERE v.tenant_id = l.tenant_id AND v.questionnaire_id = l.questionnaire_id)
            FROM reception.questionnaire_link l
            JOIN reception.encounter e ON e.tenant_id = l.tenant_id AND e.id = l.encounter_id
            JOIN reception.questionnaire_state s ON s.tenant_id = l.tenant_id AND s.questionnaire_id = l.questionnaire_id
            WHERE l.patient_id = @p AND NOT EXISTS (SELECT 1 FROM reception.questionnaire_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
            ORDER BY e.service_date DESC, l.linked_at DESC
            """), x => new Dictionary<string, object?>
        {
            ["questionnaireId"] = x.GetGuid(0),
            ["encounterId"] = x.GetGuid(1),
            ["serviceDate"] = x.GetFieldValue<DateOnly>(2),
            ["confirmationState"] = x.IsDBNull(4) ? "unconfirmed" : x.GetInt32(4) == x.GetInt32(3) ? "confirmed" : "changed-after-confirmation",
            ["imageCount"] = x.GetInt64(5),
            ["hasEntry"] = x.GetBoolean(6),
        }, ct, ("p", patientId));

        await d.Store.UnitOfWork.CommitAsync(ct);
        return Results.Json(new Dictionary<string, object?> { ["patientId"] = patientId, ["items"] = rows });
    }

    // ---- 7.2 履歴 ----

    private static async Task<IResult> HistoryAsync(Guid questionnaireId, Guid? patientId, Guid? encounterId, string? accessReason, HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        if (patientId is not { } patient || encounterId is not { } encounter)
        {
            return Problem(StatusCodes.Status400BadRequest, "questionnaire-query-invalid", "患者と受付を指定してください");
        }

        await d.Store.UnitOfWork.BeginAsync(ct);
        var link = await d.Store.CurrentLinkAsync(questionnaireId, ct);
        var target = Target(AuditTargetType.Questionnaire, questionnaireId);
        if (link is null)
        {
            return await d.Store.ChangeNumberAsync(questionnaireId, ct) is null ? await d.NotFoundAsync() : await d.UnlinkedAsync(patient, target);
        }

        if (link.PatientId != patient || link.EncounterId != encounter)
        {
            return await d.MismatchAsync(patient, target);
        }

        var linkedEncounter = await d.Store.EncounterAsync(link.EncounterId, ct) ?? throw new InvalidOperationException("結び付けの受付が見えません。");
        if (await d.OpenAsync(link.PatientId, await d.IsTodayAsync(linkedEncounter, ct), accessReason, Target(AuditTargetType.QuestionnaireHistory, questionnaireId), ct) is { } denied)
        {
            return denied;
        }

        var views = d.Views;
        var changes = await views.ChangesAsync(questionnaireId, ct);
        var versions = await views.VersionsAsync(questionnaireId, ct);
        var answers = await views.AnswersAsync(questionnaireId, ct);
        var images = await views.ImagesAsync(questionnaireId, ct);
        var confirmations = (await views.ConfirmationsAsync(questionnaireId, ct)).Where(c => c.LinkId == link.Id).ToList();
        var changeNumber = link.LastChange;
        (changes, versions, images, confirmations) = QuestionnaireViews.AsOf(changeNumber, changes, versions, images, confirmations);
        var links = await d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT l.link_number, l.linked_at, l.linked_by, l.patient_id = @p, u.unlinked_at, u.unlinked_by, u.reason
            FROM reception.questionnaire_link l
            LEFT JOIN reception.questionnaire_unlink u ON u.tenant_id = l.tenant_id AND u.link_id = l.id AND u.change_number <= @n
            WHERE l.questionnaire_id = @q AND l.change_number <= @n ORDER BY l.link_number
            """), x => (Number: x.GetInt32(0), LinkedAt: x.GetFieldValue<DateTimeOffset>(1), LinkedBy: x.GetGuid(2), Same: x.GetBoolean(3),
                UnlinkedAt: x.IsDBNull(4) ? (DateTimeOffset?)null : x.GetFieldValue<DateTimeOffset>(4), UnlinkedBy: x.IsDBNull(5) ? (Guid?)null : x.GetGuid(5), Reason: x.IsDBNull(6) ? null : x.GetString(6)),
            ct, ("q", questionnaireId), ("p", link.PatientId), ("n", changeNumber));
        await views.LoadNamesAsync(
            [.. changes.Select(c => c.By), .. versions.Select(v => v.EnteredBy), .. images.Select(i => i.AttachedBy), .. images.Where(i => i.RemovedBy is not null).Select(i => i.RemovedBy!.Value),
             .. confirmations.Select(c => c.By), .. links.Select(l => l.LinkedBy), .. links.Where(l => l.UnlinkedBy is not null).Select(l => l.UnlinkedBy!.Value)], ct);

        await d.Store.UnitOfWork.CommitAsync(ct);
        return Results.Json(new Dictionary<string, object?>
        {
            ["questionnaireId"] = questionnaireId,
            ["changeNumber"] = changeNumber,
            ["changes"] = changes.Select(c => new Dictionary<string, object?>
            {
                ["changeNumber"] = c.Number, ["kind"] = QuestionnaireViews.DisplayKind(c), ["at"] = c.At, ["by"] = views.Staff(c.By),
            }).ToList(),
            ["confirmations"] = confirmations.Select(c => new Dictionary<string, object?>
            {
                ["confirmedThroughChangeNumber"] = c.Through, ["confirmedAt"] = c.At, ["confirmedBy"] = views.Staff(c.By), ["confirmedProfession"] = c.Profession,
            }).ToList(),
            ["links"] = links.Select(l => new Dictionary<string, object?>
            {
                ["linkNumber"] = l.Number, ["linkedAt"] = l.LinkedAt, ["linkedBy"] = views.Staff(l.LinkedBy), ["samePatient"] = l.Same,
                ["unlinkedAt"] = l.UnlinkedAt, ["unlinkedBy"] = l.UnlinkedBy is { } u ? views.Staff(u) : null, ["reason"] = l.Reason,
            }).ToList(),
            ["entries"] = versions.Select(v =>
            {
                var own = answers.Where(a => a.VersionId == v.Id).ToList();
                return new Dictionary<string, object?>
                {
                    ["versionNumber"] = v.Number, ["changeNumber"] = v.ChangeNumber, ["enteredAt"] = v.EnteredAt, ["enteredBy"] = views.Staff(v.EnteredBy),
                    ["freeText"] = v.FreeText, ["answers"] = QuestionnaireViews.AnswerJson(own), ["unansweredStandardKinds"] = QuestionnaireViews.Unanswered(own),
                    ["correctionReason"] = v.CorrectionReason,
                };
            }).ToList(),
            ["images"] = images.Select(i =>
            {
                var json = QuestionnaireViews.ImageJson(i, views);
                json["removal"] = i.RemovalKind is null ? null : new Dictionary<string, object?>
                {
                    ["reasonKind"] = i.RemovalKind, ["reason"] = i.RemovalReason, ["disposition"] = i.Disposition, ["removedAt"] = i.RemovedAt,
                    ["removedBy"] = i.RemovedBy is { } r ? views.Staff(r) : null, ["changeNumber"] = i.RemovalChange,
                };
                json["transferred"] = i.TransferredOut;
                json["changeNumber"] = i.ChangeNumber; // 確認済みのあとに加わった画像かを、時刻でなく変更の番号で決めるため（17.6）
                return json;
            }).ToList(),
        });
    }

    // ---- 7.5 結び付いていない問診 ----

    private static async Task<IResult> UnlinkedListAsync(bool? includeSetAside, HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        await d.Store.UnitOfWork.BeginAsync(ct);
        var rows = await d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT u.questionnaire_id, u.unlinked_at, u.unlinked_by, u.reason, u.disposition,
                   (SELECT count(*) FROM reception.questionnaire_image i WHERE i.tenant_id = u.tenant_id AND i.questionnaire_id = u.questionnaire_id
                      AND NOT EXISTS (SELECT 1 FROM reception.questionnaire_image_removal r WHERE r.tenant_id = i.tenant_id AND r.image_id = i.id)),
                   EXISTS (SELECT 1 FROM reception.questionnaire_entry_version v WHERE v.tenant_id = u.tenant_id AND v.questionnaire_id = u.questionnaire_id),
                   s.last_change_number
            FROM reception.questionnaire_unlink u
            JOIN reception.questionnaire_state s ON s.tenant_id = u.tenant_id AND s.questionnaire_id = u.questionnaire_id AND s.last_change_number = u.change_number
            WHERE (@all OR u.disposition = 'awaiting_relink')
            ORDER BY u.unlinked_at DESC, u.id
            """), x => (Q: x.GetGuid(0), At: x.GetFieldValue<DateTimeOffset>(1), By: x.GetGuid(2), Reason: x.GetString(3), Disposition: x.GetString(4), Images: x.GetInt64(5), Entry: x.GetBoolean(6), Change: x.GetInt32(7)),
            ct, ("all", includeSetAside == true));
        await d.Views.LoadNamesAsync(rows.Select(r => r.By), ct);
        // 一覧も持ち主のない申告（取消の理由・入力の有無）を読むことなので、出した問診ごとに閲覧を残す（7.5。患者IDなし、対象は問診）
        foreach (var r in rows)
        {
            d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireUnlinkedViewed, AuditOutcome.Succeeded) { Target = Target(AuditTargetType.Questionnaire, r.Q) });
        }

        await d.Store.UnitOfWork.CommitAsync(ct);
        return Results.Json(new Dictionary<string, object?>
        {
            ["items"] = rows.Select(r => new Dictionary<string, object?>
            {
                ["questionnaireId"] = r.Q, ["unlinkedAt"] = r.At, ["unlinkedBy"] = d.Views.Staff(r.By), ["reason"] = r.Reason, ["disposition"] = r.Disposition,
                ["imageCount"] = r.Images, ["hasEntry"] = r.Entry, ["changeNumber"] = r.Change,
            }).ToList(),
        });
    }

    private static async Task<IResult> UnlinkedDetailAsync(Guid questionnaireId, HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        await d.Store.UnitOfWork.BeginAsync(ct);
        if (await d.Store.UnlinkedChangeNumberAsync(questionnaireId, ct) is not { } change)
        {
            return await d.NotFoundAsync();
        }

        var views = d.Views;
        var versions = await views.VersionsAsync(questionnaireId, ct);
        var answers = await views.AnswersAsync(questionnaireId, ct);
        var images = await views.ImagesAsync(questionnaireId, ct);
        // 番号を読んだ後に患者へ結び付け直されて書かれた版・画像は、持ち主のない申告として出さない
        (_, versions, images, _) = QuestionnaireViews.AsOf(change, [], versions, images, []);
        var last = await d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT unlinked_at, unlinked_by, reason, disposition FROM reception.questionnaire_unlink WHERE questionnaire_id = @q AND change_number <= @n ORDER BY change_number DESC LIMIT 1
            """), x => (At: x.GetFieldValue<DateTimeOffset>(0), By: x.GetGuid(1), Reason: x.GetString(2), Disposition: x.GetString(3)), ct, ("q", questionnaireId), ("n", change));
        var latest = versions.LastOrDefault();
        await views.LoadNamesAsync([.. versions.Select(v => v.EnteredBy), .. images.Select(i => i.AttachedBy), .. last.Select(l => l.By)], ct);
        d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireUnlinkedViewed, AuditOutcome.Succeeded) { Target = Target(AuditTargetType.Questionnaire, questionnaireId) });
        await d.Store.UnitOfWork.CommitAsync(ct);
        var own = latest is null ? [] : answers.Where(a => a.VersionId == latest.Id).ToList();
        return Results.Json(new Dictionary<string, object?>
        {
            ["questionnaireId"] = questionnaireId,
            ["provenance"] = "patient-reported",
            ["changeNumber"] = change,
            ["unlinkedAt"] = last.Count > 0 ? last[0].At : null,
            ["unlinkedBy"] = last.Count > 0 ? views.Staff(last[0].By) : null,
            ["reason"] = last.Count > 0 ? last[0].Reason : null,
            ["disposition"] = last.Count > 0 ? last[0].Disposition : null,
            ["entry"] = latest is null ? null : new Dictionary<string, object?>
            {
                ["versionNumber"] = latest.Number, ["enteredAt"] = latest.EnteredAt, ["enteredBy"] = views.Staff(latest.EnteredBy), ["freeText"] = latest.FreeText,
                ["answers"] = QuestionnaireViews.AnswerJson(own),
            },
            ["images"] = images.Where(i => i.RemovalKind is null).Select(i => QuestionnaireViews.ImageJson(i, views)).ToList(),
            ["unansweredStandardKinds"] = QuestionnaireViews.Unanswered(own),
        });
    }

    // ---- 7.6 移す先を待つ画像 ----

    private static async Task<IResult> MisfiledListAsync(bool? includeSetAside, HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        await d.Store.UnitOfWork.BeginAsync(ct);
        var rows = await d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT i.id, i.kind, i.media_type, i.width, i.height, r.removed_at, r.removed_by, r.reason, r.disposition
            FROM reception.questionnaire_image_removal r JOIN reception.questionnaire_image i ON i.tenant_id = r.tenant_id AND i.id = r.image_id
            WHERE r.reason_kind = 'wrong_patient' AND (@all OR r.disposition = 'awaiting_transfer')
              AND NOT EXISTS (SELECT 1 FROM reception.questionnaire_image t WHERE t.tenant_id = r.tenant_id AND t.transferred_from_image_id = r.image_id)
            ORDER BY r.removed_at DESC, r.id
            """), x => (Id: x.GetGuid(0), Kind: x.GetString(1), Media: x.GetString(2), W: x.GetInt32(3), H: x.GetInt32(4), At: x.GetFieldValue<DateTimeOffset>(5), By: x.GetGuid(6),
                Reason: x.IsDBNull(7) ? null : x.GetString(7), Disposition: x.GetString(8)), ct, ("all", includeSetAside == true));
        await d.Views.LoadNamesAsync(rows.Select(r => r.By), ct);
        // 一覧も、別の患者を名指ししうる取り除きの理由を読むことなので、7.5 の一覧と同じく、出した画像ごとに閲覧を残す（7.6。PR #933 のセキュリティ R2）
        foreach (var r in rows)
        {
            d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireMisfiledImageViewed, AuditOutcome.Succeeded) { Target = Target(AuditTargetType.QuestionnaireImage, r.Id) });
        }

        await d.Store.UnitOfWork.CommitAsync(ct);
        return Results.Json(new Dictionary<string, object?>
        {
            ["items"] = rows.Select(r => new Dictionary<string, object?>
            {
                ["imageId"] = r.Id, ["kind"] = r.Kind, ["mediaType"] = r.Media, ["width"] = r.W, ["height"] = r.H, ["removedAt"] = r.At, ["removedBy"] = d.Views.Staff(r.By),
                ["reason"] = r.Reason, ["disposition"] = r.Disposition,
            }).ToList(),
        });
    }

    // ---- 7.1 問診の項目 ----

    private static readonly (string Kind, string Name, string AnswerKind, int Order)[] StandardItems =
    [
        ("chief_complaint", "主訴", "text", 1), ("onset", "症状が始まった時期", "text", 2), ("current_medications", "服用中の薬", "presence", 3), ("allergies", "アレルギー", "presence", 4),
    ];

    private sealed record ItemRow(Guid Id, string Code, string Kind, string? StandardKind, string Name, int Order, bool Active, int Revision);

    private static Task<List<ItemRow>> ItemsAsync(QuestionnaireDeps d, CancellationToken ct) =>
        d.Store.RowsAsync(new NpgsqlCommand("SELECT id, code, kind, standard_kind, name, display_order, active, revision FROM reception.questionnaire_item ORDER BY display_order, code"),
            x => new ItemRow(x.GetGuid(0), x.GetString(1), x.GetString(2), x.IsDBNull(3) ? null : x.GetString(3), x.GetString(4), x.GetInt32(5), x.GetBoolean(6), x.GetInt32(7)), ct);

    private static Dictionary<string, object?> ItemJson(ItemRow i) => new()
    {
        ["itemId"] = i.Id, ["code"] = i.Code, ["kind"] = i.Kind, ["standardKind"] = i.StandardKind, ["name"] = i.Name, ["displayOrder"] = i.Order, ["active"] = i.Active, ["revision"] = i.Revision,
    };

    private static async Task<IResult> ListItemsAsync(bool? includeInactive, HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        await d.Store.UnitOfWork.BeginAsync(ct);
        var items = await ItemsAsync(d, ct);
        await d.Store.UnitOfWork.CommitAsync(ct);
        return Results.Json(new Dictionary<string, object?> { ["items"] = items.Where(i => includeInactive == true || i.Active).Select(ItemJson).ToList() });
    }

    private static async Task InsertItemAsync(QuestionnaireDeps d, Guid id, string code, string kind, string? standard, string name, int order, CancellationToken ct)
    {
        await d.Store.ExecuteAsync(new NpgsqlCommand("""
            INSERT INTO reception.questionnaire_item (id, tenant_id, code, kind, standard_kind, name, display_order) VALUES (@id, @t, @code, @kind, @std, @name, @order)
            """), ct, ("id", id), ("code", code), ("kind", kind), ("std", standard), ("name", name), ("order", order));
        await ItemChangedAsync(d, id, "created", name, order, true, 1, ct);
    }

    private static async Task ItemChangedAsync(QuestionnaireDeps d, Guid item, string kind, string name, int order, bool active, int revision, CancellationToken ct)
    {
        var change = Guid.CreateVersion7();
        await d.Store.ExecuteAsync(new NpgsqlCommand("""
            INSERT INTO reception.questionnaire_item_change (id, tenant_id, item_id, kind, name, display_order, active, revision, changed_by)
            VALUES (@id, @t, @i, @k, @name, @order, @active, @rev, @by)
            """), ct, ("id", change), ("i", item), ("k", kind), ("name", name), ("order", order), ("active", active), ("rev", revision), ("by", d.Me));
        d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireItemChanged, AuditOutcome.Succeeded) { Target = Target(AuditTargetType.QuestionnaireItemChange, change) });
    }

    private static async Task<IResult> AddStandardItemsAsync(HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        await d.Store.UnitOfWork.BeginAsync(ct);
        await d.Store.ExecuteAsync(new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtextextended('reception.questionnaire_item:' || @t::text, 0))"), ct);
        var items = await ItemsAsync(d, ct);
        var added = 0;
        foreach (var (kind, name, answerKind, order) in StandardItems)
        {
            if (items.Any(i => i.Active && i.StandardKind == kind))
            {
                continue;
            }

            var code = kind;
            for (var n = 2; items.Any(i => i.Code == code); n++)
            {
                code = $"{kind}_{n}";
            }

            await InsertItemAsync(d, Guid.CreateVersion7(), code, answerKind, kind, name, order, ct);
            added++;
        }

        await d.Store.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new Dictionary<string, object?> { ["added"] = added });
    }

    private static async Task<IResult> CreateItemAsync(JsonElement json, HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        var body = new QuestionnaireBody(json);
        var code = body.String("code");
        var name = body.String("name");
        var kind = body.String("kind");
        var standard = body.String("standardKind");
        var order = body.Element("displayOrder") is { ValueKind: JsonValueKind.Number } o && o.TryGetInt32(out var v) ? v : (int?)null;
        var pairOk = standard is null || (standard is "chief_complaint" or "onset" && kind == "text") || (standard is "current_medications" or "allergies" && kind == "presence");
        if (body.ErrorResult() is { } bad)
        {
            return bad;
        }

        if (code is null || !System.Text.RegularExpressions.Regex.IsMatch(code, "^[a-z0-9_]{1,40}\\z", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1))
            || kind is not ("text" or "presence") || !pairOk || order is null || name is null || name.Length is < 1 or > 40 || name.Any(char.IsControl))
        {
            return Problem(StatusCodes.Status400BadRequest, "questionnaire-item-invalid", "項目の符号・名前・答えの形・標準の種類が正しくありません");
        }

        await d.Store.UnitOfWork.BeginAsync(ct);
        var id = Guid.CreateVersion7();
        try
        {
            await InsertItemAsync(d, id, code, kind, standard, name, order.Value, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return await d.RefuseAsync(StatusCodes.Status409Conflict, "questionnaire-item-conflict", "同じ符号か、同じ標準の種類の項目があります");
        }

        await d.Store.UnitOfWork.CommitAsync(ct);
        return Results.Json(new Dictionary<string, object?> { ["itemId"] = id, ["revision"] = 1 }, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> UpdateItemAsync(Guid itemId, JsonElement json, HttpContext http, QuestionnaireDeps d)
    {
        var ct = http.RequestAborted;
        var body = new QuestionnaireBody(json);
        if (body.IsObject && (json.TryGetProperty("kind", out _) || json.TryGetProperty("code", out _) || json.TryGetProperty("standardKind", out _)))
        {
            return Problem(StatusCodes.Status400BadRequest, "questionnaire-item-immutable-field", "答えの形・符号・標準の種類は変えられません。新しい項目を作ってください");
        }

        var name = body.String("name");
        var order = body.Element("displayOrder") is { ValueKind: JsonValueKind.Number } o && o.TryGetInt32(out var v) ? v : (int?)null;
        var active = body.Element("active") is { } a && a.ValueKind is JsonValueKind.True or JsonValueKind.False ? a.GetBoolean() : (bool?)null;
        var expected = body.Int("expectedRevision");
        if (body.ErrorResult() is { } bad)
        {
            return bad;
        }

        if (name is null || name.Length is < 1 or > 40 || name.Any(char.IsControl) || order is null || active is null)
        {
            return Problem(StatusCodes.Status400BadRequest, "questionnaire-item-invalid", "項目の名前・順・使うかが正しくありません");
        }

        await d.Store.UnitOfWork.BeginAsync(ct);
        var current = await d.Store.ScalarAsync<int?>(new NpgsqlCommand("SELECT revision FROM reception.questionnaire_item WHERE id = @i FOR UPDATE"), ct, ("i", itemId));
        if (current is null)
        {
            return await d.NotFoundAsync();
        }

        if (current.Value != expected)
        {
            return await d.RefuseAsync(StatusCodes.Status409Conflict, "questionnaire-item-changed", "項目がほかの操作で変わりました。読み直してください", new() { ["revision"] = current.Value });
        }

        try
        {
            await d.Store.ExecuteAsync(new NpgsqlCommand("UPDATE reception.questionnaire_item SET name = @name, display_order = @order, active = @active, revision = revision + 1 WHERE id = @i"), ct,
                ("i", itemId), ("name", name), ("order", order.Value), ("active", active.Value));
            await ItemChangedAsync(d, itemId, "updated", name, order.Value, active.Value, current.Value + 1, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return await d.RefuseAsync(StatusCodes.Status409Conflict, "questionnaire-item-conflict", "同じ標準の種類の項目が使われています");
        }

        await d.Store.UnitOfWork.CommitAsync(ct);
        return Results.Ok(new Dictionary<string, object?> { ["itemId"] = itemId, ["revision"] = current.Value + 1 });
    }
}
