using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Npgsql;
using Zero.Kernel.Identifiers;
using Zero.Modules.Audit;
using static Zero.Modules.Reception.Questionnaires.QuestionnaireDeps;

namespace Zero.Modules.Reception.Questionnaires;

/// <summary>
/// 問診の書き込みの口（docs/specs/questionnaire-intake.md 6.2〜6.7・6.10）。どれも1つのトランザクション。ロックの順は
/// 「受付の行 → 問診の状態の行 → 監査の連鎖（コミットの直前）」（ADR-0023 の決定5）。問診をパスに持つ操作は、本文の encounterId の受付をロックしてから、
/// 今の結び付けと照らす（6.0）。拒んだときは何も書かない。Patients の書き込みの口は呼ばない（REQ-102 の5）。
/// </summary>
internal static class QuestionnaireWriteEndpoints
{
    private static readonly string[] Dispositions = ["awaiting_relink", "set_aside"];
    private static readonly string[] RemovalKinds = ["wrong_patient", "unreadable", "duplicate", "other"];
    private static readonly string[] MisfiledDispositions = ["awaiting_transfer", "set_aside"];
    private static readonly string[] Presences = ["yes", "no", "unknown"];

    /// <summary>6.0 の手順の2〜4：本文の受付をロックし、状態の行をロックし、今の結び付けを読む。照合が通れば null の Error を返す。</summary>
    internal sealed record Locked(EncounterRow Encounter, string EncounterStatus, int ChangeNumber, LinkRow? Link);

    private static async Task<(Locked? Locked, IResult? Error)> LockAsync(QuestionnaireDeps d, Guid questionnaire, Guid encounter, Guid patient, bool matchLink, CancellationToken ct)
    {
        var target = Target(AuditTargetType.Questionnaire, questionnaire);
        var rows = await d.Encounters.LockRowsAsync(EncounterId.From(encounter), ct);
        if (rows is not { } r)
        {
            return (null, await d.MismatchAsync(patient, target));
        }

        var number = await d.Store.LockStateAsync(questionnaire, ct);
        if (number is null)
        {
            return (null, await d.NotFoundAsync());
        }

        var link = await d.Store.CurrentLinkAsync(questionnaire, ct);
        var locked = new Locked(r.Encounter, r.State.Status, number.Value, link);
        if (!matchLink)
        {
            return (locked, null);
        }

        if (link is null)
        {
            return (null, await d.UnlinkedAsync(patient, target));
        }

        if (link.EncounterId != encounter || link.PatientId != patient || r.Encounter.PatientId.Value != patient)
        {
            // 前に本文の受付・患者から取り消され、別の受付へ結び付け直された問診は、前の受付の画面からは「取り消された問診」と同じに答える（9節）
            return r.Encounter.PatientId.Value == patient && await d.Store.WasUnlinkedFromAsync(questionnaire, encounter, patient, ct)
                ? (null, await d.UnlinkedAsync(patient, target))
                : (null, await d.MismatchAsync(patient, target));
        }

        return (locked, null);
    }

    private static async Task<IResult?> CommitAsync(QuestionnaireDeps d, CancellationToken ct)
    {
        try
        {
            await d.Store.UnitOfWork.CommitAsync(ct);
            return null;
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return await d.RequestIdReusedAsync();
        }
    }

    // ---- 6.2 作成 ----

    internal static async Task<IResult> CreateAsync(EncounterId encounterId, JsonElement json, QuestionnaireDeps d, CancellationToken ct)
    {
        var body = new QuestionnaireBody(json);
        var requestId = body.Guid("requestId");
        var patient = body.Guid("patientId");
        if (body.ErrorResult() is { } bad)
        {
            return bad;
        }

        var rows = await d.Encounters.LockRowsAsync(encounterId, ct);
        if (rows is not { } r)
        {
            return await d.NotFoundAsync();
        }

        if (r.Encounter.PatientId.Value != patient)
        {
            return await d.MismatchAsync(patient, Target(AuditTargetType.Encounter, encounterId.Value));
        }

        var me = d.Me;
        var existing = await d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT q.id, l.encounter_id, l.patient_id FROM reception.questionnaire q
            JOIN reception.questionnaire_link l ON l.tenant_id = q.tenant_id AND l.questionnaire_id = q.id AND l.link_number = 1
            WHERE q.created_by = @by AND q.create_request_id = @r
            """), x => (Id: x.GetGuid(0), Encounter: x.GetGuid(1), Patient: x.GetGuid(2)), ct, ("by", me), ("r", requestId));
        if (existing.Count > 0)
        {
            var e = existing[0];
            if (e.Encounter != encounterId.Value || e.Patient != patient)
            {
                return await d.RequestIdReusedAsync();
            }

            await d.Store.UnitOfWork.CommitAsync(ct);
            return Results.Ok(new Dictionary<string, object?> { ["questionnaireId"] = e.Id, ["changeNumber"] = 1 });
        }

        if (r.State.Status == EncounterStatusCodes.Cancelled)
        {
            return await d.EncounterCancelledAsync();
        }

        if (await d.Store.LiveLinkOnEncounterAsync(encounterId.Value, ct) is { } live)
        {
            return await EncounterHasQuestionnaireAsync(d, live);
        }

        Guid q;
        try
        {
            q = await InsertQuestionnaireAsync(d, encounterId.Value, patient, requestId, ct);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return await d.RequestIdReusedAsync();
        }

        if (await CommitAsync(d, ct) is { } failed)
        {
            return failed;
        }

        return Results.Json(new Dictionary<string, object?> { ["questionnaireId"] = q, ["changeNumber"] = 1 }, statusCode: StatusCodes.Status201Created);
    }

    internal static Task<IResult> EncounterHasQuestionnaireAsync(QuestionnaireDeps d, LinkRow live) =>
        d.RefuseAsync(StatusCodes.Status409Conflict, "encounter-has-questionnaire", "この受付には問診があります", new() { ["questionnaireId"] = live.QuestionnaireId });

    /// <summary>問診・変更1・結び付け1・状態の行を足し、監査の記録を積む（6.2 の4。6.2a も使う）。呼ぶ側が、受付の行のロックと照合を済ませている。</summary>
    internal static async Task<Guid> InsertQuestionnaireAsync(QuestionnaireDeps d, Guid encounter, Guid patient, Guid requestId, CancellationToken ct)
    {
        var me = d.Me;
        var q = Guid.CreateVersion7();
        await d.Store.ExecuteAsync(new NpgsqlCommand("INSERT INTO reception.questionnaire (id, tenant_id, created_by, create_request_id) VALUES (@q, @t, @by, @r)"), ct, ("q", q), ("by", me), ("r", requestId));
        await d.Store.AddChangeAsync(q, 1, "linked", me, ct);
        await d.Store.ExecuteAsync(new NpgsqlCommand("""
            INSERT INTO reception.questionnaire_link (id, tenant_id, questionnaire_id, link_number, change_number, change_kind, encounter_id, patient_id, linked_by, request_id)
            VALUES (@l, @t, @q, 1, 1, 'linked', @e, @p, @by, @r);
            INSERT INTO reception.questionnaire_state (tenant_id, questionnaire_id, last_change_number) VALUES (@t, @q, 1);
            """), ct, ("l", Guid.CreateVersion7()), ("q", q), ("e", encounter), ("p", patient), ("by", me), ("r", requestId));
        d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireCreated, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(patient), Target = Target(AuditTargetType.Questionnaire, q),
        });
        return q;
    }

    // ---- 6.4 入力 ----

    private sealed record AnswerInput(Guid ItemId, string? Presence, string? Text);

    internal static async Task<IResult> EntryAsync(Guid questionnaireId, JsonElement json, QuestionnaireDeps d, CancellationToken ct)
    {
        var body = new QuestionnaireBody(json);
        var requestId = body.Guid("requestId");
        var patient = body.Guid("patientId");
        var encounter = body.Guid("encounterId");
        var expected = body.Int("expectedChangeNumber");
        var freeText = body.String("freeText");
        var correctionReason = body.String("correctionReason");
        var answers = new List<AnswerInput>();
        var answerShapeOk = true;
        if (body.Element("answers") is { } array && array.ValueKind == JsonValueKind.Array && array.GetArrayLength() <= 100)
        {
            foreach (var a in array.EnumerateArray())
            {
                var one = new QuestionnaireBody(a);
                var item = one.Guid("itemId");
                var presence = one.String("presence");
                var text = one.String("text");
                if (one.Errors.Count > 0)
                {
                    answerShapeOk = false;
                }

                answers.Add(new AnswerInput(item, presence, text));
            }
        }
        else if (body.Has("answers"))
        {
            body.Errors["answers"] = ["答えの形が正しくありません"];
        }

        if (body.ErrorResult() is { } bad)
        {
            return bad;
        }

        if (!answerShapeOk)
        {
            return Problem(StatusCodes.Status400BadRequest, "questionnaire-answer-invalid", "答えの形が正しくありません");
        }

        if (freeText is not null && freeText.Trim().Length == 0)
        {
            freeText = null;
        }

        if (freeText is not null && (freeText.Length > 4000 || QuestionnaireBody.HasForbiddenControl(freeText)))
        {
            return Problem(StatusCodes.Status400BadRequest, "questionnaire-entry-invalid", "自由記述は4000文字以内で、使えない文字を含めないでください");
        }

        if (correctionReason is not null && !QuestionnaireBody.IsReason(correctionReason))
        {
            return Problem(StatusCodes.Status400BadRequest, "correction-reason-required", "直した理由は1〜200文字で、改行や使えない文字を含めないでください");
        }

        var (locked, error) = await LockAsync(d, questionnaireId, encounter, patient, matchLink: true, ct);
        if (error is not null)
        {
            return error;
        }

        var me = d.Me;
        var prior = await d.Store.RowAsync(new NpgsqlCommand("""
            SELECT v.id, v.questionnaire_id, v.version_number, v.change_number, v.free_text, v.correction_reason FROM reception.questionnaire_entry_version v
            WHERE v.entered_by = @by AND v.request_id = @r
            """), x => new PriorVersion(x.GetGuid(0), x.GetGuid(1), x.GetInt32(2), x.GetInt32(3), x.IsDBNull(4) ? null : x.GetString(4), x.IsDBNull(5) ? null : x.GetString(5)),
            ct, ("by", me), ("r", requestId));
        if (prior is not null)
        {
            var priorAnswers = await d.Store.RowsAsync(
                new NpgsqlCommand("SELECT item_id, presence, text FROM reception.questionnaire_answer WHERE entry_version_id = @v"),
                x => new AnswerInput(x.GetGuid(0), x.IsDBNull(1) ? null : x.GetString(1), x.IsDBNull(2) ? null : x.GetString(2)), ct, ("v", prior.Id));
            var same = prior.QuestionnaireId == questionnaireId && prior.FreeText == freeText && prior.CorrectionReason == correctionReason
                && priorAnswers.OrderBy(a => a.ItemId).SequenceEqual(answers.OrderBy(a => a.ItemId));
            if (!same)
            {
                return await d.RequestIdReusedAsync();
            }

            await d.Store.UnitOfWork.CommitAsync(ct);
            return Results.Ok(new Dictionary<string, object?> { ["versionNumber"] = prior.Number, ["changeNumber"] = prior.ChangeNumber });
        }

        if (locked!.ChangeNumber != expected)
        {
            return await d.ChangedAsync(locked.ChangeNumber);
        }

        if (locked.EncounterStatus == EncounterStatusCodes.Cancelled)
        {
            return await d.EncounterCancelledAsync();
        }

        // 確かめた後の直し（16節の9の1。6.4 の5）：今の結び付けに確かめがある問診への入力は、直した理由（1〜200文字）を求める。受付と状態の行をロックした下で数えるので、
        // 確かめと入力が同時に来ても、確かめの後の入力が理由なしで通ることはない。結び付け直した後は今の結び付けに確かめがないので、理由は要らない
        if (correctionReason is null
            && await d.Store.ScalarAsync<long>(new NpgsqlCommand("SELECT count(*) FROM reception.questionnaire_confirmation WHERE link_id = @l"), ct, ("l", locked.Link!.Id)) > 0)
        {
            return await d.RefuseAsync(StatusCodes.Status400BadRequest, "correction-reason-required", "確認済みの問診を直すときは、直した理由を入れてください");
        }

        // 入力の確かめ（6.4 の4）：項目が有効（今の版にある項目は無効の後も持ち越せる）、同じ項目が2回ない、答えの形が項目の形と合う、長さ・制御文字
        var items = await d.Store.RowsAsync(new NpgsqlCommand("SELECT id, kind, name, active, standard_kind FROM reception.questionnaire_item"),
            x => (Id: x.GetGuid(0), Kind: x.GetString(1), Name: x.GetString(2), Active: x.GetBoolean(3), Standard: x.IsDBNull(4) ? null : x.GetString(4)), ct);
        var carried = await d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT a.item_id FROM reception.questionnaire_answer a JOIN reception.questionnaire_entry_version v ON v.tenant_id = a.tenant_id AND v.id = a.entry_version_id
            WHERE v.questionnaire_id = @q AND v.version_number = (SELECT max(version_number) FROM reception.questionnaire_entry_version WHERE questionnaire_id = @q)
            """), x => x.GetGuid(0), ct, ("q", questionnaireId));
        var byId = items.ToDictionary(i => i.Id);
        var seen = new HashSet<Guid>();
        var seenStandard = new HashSet<string>(StringComparer.Ordinal);
        foreach (var a in answers)
        {
            // 同じ標準の種類（使わなくしたアレルギーの項目と、新しいアレルギーの項目など）の答えも、1つの版に1つだけ（片方の「あり」が画面に出ないことを防ぐ。HZ-624）
            var ok = seen.Add(a.ItemId) && byId.TryGetValue(a.ItemId, out var item) && (item.Active || carried.Contains(a.ItemId))
                && (item.Standard is null || seenStandard.Add(item.Standard))
                && (item.Kind == "text"
                    ? a.Presence is null && a.Text is not null
                    : a.Presence is not null && Presences.Contains(a.Presence))
                && (a.Text is null || (a.Text.Length <= 1000 && a.Text.Trim().Length > 0 && !QuestionnaireBody.HasForbiddenControl(a.Text)));
            if (!ok)
            {
                return await d.RefuseAsync(StatusCodes.Status400BadRequest, "questionnaire-answer-invalid", "答えの項目・形・長さが正しくありません");
            }
        }

        if (freeText is null && answers.Count == 0)
        {
            return await d.RefuseAsync(StatusCodes.Status400BadRequest, "questionnaire-entry-empty", "自由記述か答えを入れてください");
        }

        // 直した理由（16節の9の1）は版に持つ。確かめの前の直しでも、送られたら残す（任意）
        var next = locked.ChangeNumber + 1;
        var versionNumber = (await d.Store.ScalarAsync<int?>(new NpgsqlCommand("SELECT max(version_number) FROM reception.questionnaire_entry_version WHERE questionnaire_id = @q"), ct, ("q", questionnaireId)) ?? 0) + 1;
        var versionId = Guid.CreateVersion7();
        try
        {
            await d.Store.AddChangeAsync(questionnaireId, next, "entry_saved", me, ct);
            await d.Store.ExecuteAsync(new NpgsqlCommand("""
                INSERT INTO reception.questionnaire_entry_version (id, tenant_id, questionnaire_id, version_number, previous_version_number, change_number, change_kind, free_text,
                    correction_reason, entered_by, request_id)
                VALUES (@v, @t, @q, @n, @p, @c, 'entry_saved', @f, @reason, @by, @r)
                """), ct, ("v", versionId), ("q", questionnaireId), ("n", versionNumber), ("p", versionNumber == 1 ? null : versionNumber - 1), ("c", next), ("f", freeText),
                ("reason", correctionReason), ("by", me), ("r", requestId));
            foreach (var a in answers)
            {
                var item = byId[a.ItemId];
                await d.Store.ExecuteAsync(new NpgsqlCommand("""
                    INSERT INTO reception.questionnaire_answer (id, tenant_id, entry_version_id, item_id, item_kind, item_name, presence, text)
                    VALUES (@id, @t, @v, @i, @k, @name, @pr, @tx)
                    """), ct, ("id", Guid.CreateVersion7()), ("v", versionId), ("i", a.ItemId), ("k", item.Kind), ("name", item.Name), ("pr", a.Presence), ("tx", a.Text));
            }
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return await d.RequestIdReusedAsync();
        }

        d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireEntrySaved, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(locked.Link!.PatientId), Target = Target(AuditTargetType.QuestionnaireEntryVersion, versionId),
        });
        if (await CommitAsync(d, ct) is { } failed)
        {
            return failed;
        }

        return Results.Json(new Dictionary<string, object?> { ["versionNumber"] = versionNumber, ["changeNumber"] = next }, statusCode: StatusCodes.Status201Created);
    }

    private sealed record PriorVersion(Guid Id, Guid QuestionnaireId, int Number, int ChangeNumber, string? FreeText, string? CorrectionReason);

    // ---- 6.5 確かめ ----

    internal static async Task<IResult> ConfirmAsync(Guid questionnaireId, JsonElement json, QuestionnaireDeps d, CancellationToken ct)
    {
        var body = new QuestionnaireBody(json);
        var requestId = body.Guid("requestId");
        var patient = body.Guid("patientId");
        var encounter = body.Guid("encounterId");
        var expected = body.Int("expectedChangeNumber");
        if (body.ErrorResult() is { } bad)
        {
            return bad;
        }

        var (locked, error) = await LockAsync(d, questionnaireId, encounter, patient, matchLink: true, ct);
        if (error is not null)
        {
            return error;
        }

        var me = d.Me;
        var prior = await d.Store.RowsAsync(
            new NpgsqlCommand("SELECT questionnaire_id, confirmed_through_change_number FROM reception.questionnaire_confirmation WHERE confirmed_by = @by AND request_id = @r"),
            x => (Q: x.GetGuid(0), Through: x.GetInt32(1)), ct, ("by", me), ("r", requestId));
        if (prior.Count > 0)
        {
            if (prior[0].Q != questionnaireId || prior[0].Through != expected)
            {
                return await d.RequestIdReusedAsync();
            }

            await d.Store.UnitOfWork.CommitAsync(ct);
            return Results.Ok(new Dictionary<string, object?> { ["confirmedThroughChangeNumber"] = prior[0].Through, ["changeNumber"] = prior[0].Through });
        }

        if (locked!.ChangeNumber != expected)
        {
            return await d.ChangedAsync(locked.ChangeNumber);
        }

        var hasContent = await d.Store.LiveImageCountAsync(questionnaireId, ct) > 0
            || await d.Store.ScalarAsync<long>(new NpgsqlCommand("SELECT count(*) FROM reception.questionnaire_entry_version WHERE questionnaire_id = @q"), ct, ("q", questionnaireId)) > 0;
        if (!hasContent)
        {
            return await d.RefuseAsync(StatusCodes.Status409Conflict, "questionnaire-empty", "画像も入力もない問診は確認済みにできません");
        }

        var link = locked.Link!;
        var id = Guid.CreateVersion7();
        try
        {
            await d.Store.ExecuteAsync(new NpgsqlCommand("""
                INSERT INTO reception.questionnaire_confirmation (id, tenant_id, questionnaire_id, link_id, encounter_id, patient_id, confirmed_through_change_number, confirmed_profession, confirmed_by, request_id)
                VALUES (@id, @t, @q, @l, @e, @p, @n, @prof, @by, @r)
                """), ct, ("id", id), ("q", questionnaireId), ("l", link.Id), ("e", link.EncounterId), ("p", link.PatientId), ("n", expected), ("prof", await d.ProfessionAsync(ct)), ("by", me), ("r", requestId));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return await d.RequestIdReusedAsync();
        }

        d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireConfirmed, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(link.PatientId), Target = Target(AuditTargetType.QuestionnaireConfirmation, id),
        });
        if (await CommitAsync(d, ct) is { } failed)
        {
            return failed;
        }

        return Results.Json(new Dictionary<string, object?> { ["confirmedThroughChangeNumber"] = expected, ["changeNumber"] = expected }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 6.6 画像の取り除き ----

    internal static async Task<IResult> RemoveAsync(Guid questionnaireId, Guid imageId, JsonElement json, QuestionnaireDeps d, CancellationToken ct)
    {
        var body = new QuestionnaireBody(json);
        var requestId = body.Guid("requestId");
        var patient = body.Guid("patientId");
        var encounter = body.Guid("encounterId");
        var expected = body.Int("expectedChangeNumber");
        if (body.ErrorResult() is { } bad)
        {
            return bad;
        }

        var reasonKind = body.Has("reasonKind") && json.GetProperty("reasonKind").ValueKind == JsonValueKind.String ? json.GetProperty("reasonKind").GetString() : null;
        var reason = body.Has("reason") && json.GetProperty("reason").ValueKind == JsonValueKind.String ? json.GetProperty("reason").GetString() : null;
        var disposition = body.Has("disposition") && json.GetProperty("disposition").ValueKind == JsonValueKind.String ? json.GetProperty("disposition").GetString() : null;
        var reasonOk = reasonKind is not null && RemovalKinds.Contains(reasonKind)
            && (body.Has("reason") ? QuestionnaireBody.IsReason(reason) : reasonKind != "other")
            && (reasonKind == "wrong_patient" ? disposition is not null && MisfiledDispositions.Contains(disposition) : !body.Has("disposition"));
        if (!reasonOk)
        {
            return Problem(StatusCodes.Status400BadRequest, "removal-reason-required", "取り除く理由を選んでください");
        }

        var (locked, error) = await LockAsync(d, questionnaireId, encounter, patient, matchLink: true, ct);
        if (error is not null)
        {
            return error;
        }

        var image = await d.Store.RowsAsync(new NpgsqlCommand("SELECT sha256 FROM reception.questionnaire_image WHERE questionnaire_id = @q AND id = @i"), x => x.GetFieldValue<byte[]>(0), ct,
            ("q", questionnaireId), ("i", imageId));
        if (image.Count == 0)
        {
            return await d.NotFoundAsync();
        }

        var me = d.Me;
        var removed = await d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT removed_by, request_id, change_number, reason_kind, reason, disposition FROM reception.questionnaire_image_removal WHERE image_id = @i
            """), x => (By: x.GetGuid(0), Request: x.GetGuid(1), Change: x.GetInt32(2), Kind: x.GetString(3), Reason: x.IsDBNull(4) ? null : x.GetString(4),
                Disposition: x.IsDBNull(5) ? null : x.GetString(5)), ct, ("i", imageId));
        if (removed.Count > 0)
        {
            if (removed[0].By == me && removed[0].Request == requestId)
            {
                // 送り直しは、中身（理由の種類・文・扱い・番号）が1回目と同じときだけ 200。違えば 409 request-id-reused で何も書かない（6.6。取消の送り直し 6.7 の3 と同じ形）。
                // 理由を選び直した送り直しが、前の理由のまま成功に見えないため（PR #933 の臨床安全 M2）
                var r0 = removed[0];
                if (r0.Kind != reasonKind || r0.Reason != reason || r0.Disposition != disposition || r0.Change != expected + 1)
                {
                    return await d.RequestIdReusedAsync();
                }

                await d.Store.UnitOfWork.CommitAsync(ct);
                return Results.Ok(new Dictionary<string, object?> { ["changeNumber"] = r0.Change });
            }

            return await d.RefuseAsync(StatusCodes.Status409Conflict, "questionnaire-image-removed", "この画像は既に取り除かれています");
        }

        if (await d.Store.ScalarAsync<long>(new NpgsqlCommand("SELECT count(*) FROM reception.questionnaire_image_removal WHERE removed_by = @by AND request_id = @r"), ct, ("by", me), ("r", requestId)) > 0)
        {
            return await d.RequestIdReusedAsync();
        }

        if (locked!.ChangeNumber != expected)
        {
            return await d.ChangedAsync(locked.ChangeNumber);
        }

        var next = locked.ChangeNumber + 1;
        var id = Guid.CreateVersion7();
        try
        {
            await d.Store.AddChangeAsync(questionnaireId, next, "image_removed", me, ct);
            await d.Store.ExecuteAsync(new NpgsqlCommand("""
                INSERT INTO reception.questionnaire_image_removal (id, tenant_id, image_id, questionnaire_id, image_sha256, change_number, change_kind, reason_kind, reason, disposition, removed_by, request_id)
                VALUES (@id, @t, @i, @q, @sha, @n, 'image_removed', @rk, @reason, @disp, @by, @r)
                """), ct, ("id", id), ("i", imageId), ("q", questionnaireId), ("sha", image[0]), ("n", next), ("rk", reasonKind), ("reason", reason), ("disp", disposition), ("by", me), ("r", requestId));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return await d.RequestIdReusedAsync();
        }

        d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireImageRemoved, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(locked.Link!.PatientId), Target = Target(AuditTargetType.QuestionnaireImageRemoval, id),
        });
        if (await CommitAsync(d, ct) is { } failed)
        {
            return failed;
        }

        return Results.Json(new Dictionary<string, object?> { ["changeNumber"] = next }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 6.7 結び付けの取消 ----

    internal static async Task<IResult> UnlinkAsync(Guid questionnaireId, JsonElement json, QuestionnaireDeps d, CancellationToken ct)
    {
        var body = new QuestionnaireBody(json);
        var reason = body.Has("reason") && json.GetProperty("reason").ValueKind == JsonValueKind.String ? json.GetProperty("reason").GetString() : null;
        var disposition = body.Has("disposition") && json.GetProperty("disposition").ValueKind == JsonValueKind.String ? json.GetProperty("disposition").GetString() : null;
        if (!QuestionnaireBody.IsReason(reason) || disposition is null || !Dispositions.Contains(disposition))
        {
            return Problem(StatusCodes.Status400BadRequest, "unlink-reason-required", "取り消す理由と、取り消した後の扱いを選んでください");
        }

        var requestId = body.Guid("requestId");
        var patient = body.Guid("patientId");
        var encounter = body.Guid("encounterId");
        var expected = body.Int("expectedChangeNumber");
        if (body.ErrorResult() is { } bad)
        {
            return bad;
        }

        var (locked, error) = await LockAsync(d, questionnaireId, encounter, patient, matchLink: false, ct);
        if (error is not null)
        {
            return error;
        }

        // 冪等キーを照合と状態の確かめより先に確かめる（6.7 の3）。取消の行は患者・受付・理由を持つので、行と本文を比べることが照合を兼ねる
        var me = d.Me;
        var prior = await d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT questionnaire_id, encounter_id, patient_id, reason, disposition, change_number FROM reception.questionnaire_unlink WHERE unlinked_by = @by AND request_id = @r
            """), x => (Q: x.GetGuid(0), E: x.GetGuid(1), P: x.GetGuid(2), Reason: x.GetString(3), Disposition: x.GetString(4), Change: x.GetInt32(5)), ct, ("by", me), ("r", requestId));
        if (prior.Count > 0)
        {
            var p = prior[0];
            if (p.Q != questionnaireId || p.E != encounter || p.P != patient || p.Reason != reason || p.Disposition != disposition || p.Change != expected + 1)
            {
                return await d.RequestIdReusedAsync();
            }

            await d.Store.UnitOfWork.CommitAsync(ct);
            return Results.Ok(new Dictionary<string, object?> { ["changeNumber"] = p.Change });
        }

        var target = Target(AuditTargetType.Questionnaire, questionnaireId);
        var link = locked!.Link;
        if (link is null)
        {
            return await d.UnlinkedAsync(patient, target);
        }

        if (link.EncounterId != encounter || link.PatientId != patient)
        {
            // 前にこの受付・患者から取り消され、今は別の受付に結び付いている問診は、ほかの口と同じく「取り消された問診」と答える（9節。PR #933 のコード R3）
            return await d.Store.WasUnlinkedFromAsync(questionnaireId, encounter, patient, ct) ? await d.UnlinkedAsync(patient, target) : await d.MismatchAsync(patient, target);
        }

        if (locked.ChangeNumber != expected)
        {
            return await d.ChangedAsync(locked.ChangeNumber);
        }

        var next = locked.ChangeNumber + 1;
        var id = Guid.CreateVersion7();
        try
        {
            await d.Store.AddChangeAsync(questionnaireId, next, "unlinked", me, ct);
            await d.Store.ExecuteAsync(new NpgsqlCommand("""
                INSERT INTO reception.questionnaire_unlink (id, tenant_id, link_id, questionnaire_id, encounter_id, patient_id, change_number, change_kind, reason, disposition, unlinked_by, request_id)
                VALUES (@id, @t, @l, @q, @e, @p, @n, 'unlinked', @reason, @disp, @by, @r)
                """), ct, ("id", id), ("l", link.Id), ("q", questionnaireId), ("e", link.EncounterId), ("p", link.PatientId), ("n", next), ("reason", reason), ("disp", disposition), ("by", me), ("r", requestId));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return await d.RequestIdReusedAsync();
        }

        d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireUnlinked, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(link.PatientId), Target = Target(AuditTargetType.QuestionnaireUnlink, id),
        });
        if (await CommitAsync(d, ct) is { } failed)
        {
            return failed;
        }

        return Results.Json(new Dictionary<string, object?> { ["changeNumber"] = next }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 6.7 結び付け直し ----

    internal static async Task<IResult> RelinkAsync(EncounterId encounterId, JsonElement json, QuestionnaireDeps d, CancellationToken ct)
    {
        var body = new QuestionnaireBody(json);
        var requestId = body.Guid("requestId");
        var patient = body.Guid("patientId");
        var questionnaireId = body.Guid("questionnaireId");
        var expected = body.Int("expectedChangeNumber");
        if (body.ErrorResult() is { } bad)
        {
            return bad;
        }

        var rows = await d.Encounters.LockRowsAsync(encounterId, ct);
        if (rows is not { } r)
        {
            return await d.NotFoundAsync();
        }

        if (r.Encounter.PatientId.Value != patient)
        {
            return await d.MismatchAsync(patient, Target(AuditTargetType.Encounter, encounterId.Value));
        }

        var number = await d.Store.LockStateAsync(questionnaireId, ct);
        if (number is null)
        {
            return await d.NotFoundAsync();
        }

        var me = d.Me;
        var prior = await d.Store.RowsAsync(new NpgsqlCommand("SELECT questionnaire_id, encounter_id, patient_id, link_number, change_number FROM reception.questionnaire_link WHERE linked_by = @by AND request_id = @r"),
            x => (Q: x.GetGuid(0), E: x.GetGuid(1), P: x.GetGuid(2), Link: x.GetInt32(3), Change: x.GetInt32(4)), ct, ("by", me), ("r", requestId));
        if (prior.Count > 0)
        {
            var p = prior[0];
            if (p.Q != questionnaireId || p.E != encounterId.Value || p.P != patient)
            {
                return await d.RequestIdReusedAsync();
            }

            await d.Store.UnitOfWork.CommitAsync(ct);
            return Results.Ok(new Dictionary<string, object?> { ["linkNumber"] = p.Link, ["changeNumber"] = p.Change });
        }

        if (await d.Store.CurrentLinkAsync(questionnaireId, ct) is not null)
        {
            return await d.RefuseAsync(StatusCodes.Status409Conflict, "questionnaire-already-linked", "この問診はほかの受付に結び付いています。先に取り消してください");
        }

        if (number.Value != expected)
        {
            return await d.ChangedAsync(number.Value);
        }

        if (r.State.Status == EncounterStatusCodes.Cancelled)
        {
            return await d.EncounterCancelledAsync();
        }

        if (await d.Store.LiveLinkOnEncounterAsync(encounterId.Value, ct) is { } live)
        {
            return await d.RefuseAsync(StatusCodes.Status409Conflict, "encounter-has-questionnaire", "この受付には問診があります", new() { ["questionnaireId"] = live.QuestionnaireId });
        }

        var next = number.Value + 1;
        var linkNumber = (await d.Store.ScalarAsync<int?>(new NpgsqlCommand("SELECT max(link_number) FROM reception.questionnaire_link WHERE questionnaire_id = @q"), ct, ("q", questionnaireId)) ?? 0) + 1;
        var id = Guid.CreateVersion7();
        try
        {
            await d.Store.AddChangeAsync(questionnaireId, next, "linked", me, ct);
            await d.Store.ExecuteAsync(new NpgsqlCommand("""
                INSERT INTO reception.questionnaire_link (id, tenant_id, questionnaire_id, link_number, change_number, change_kind, encounter_id, patient_id, linked_by, request_id)
                VALUES (@id, @t, @q, @ln, @n, 'linked', @e, @p, @by, @r)
                """), ct, ("id", id), ("q", questionnaireId), ("ln", linkNumber), ("n", next), ("e", encounterId.Value), ("p", patient), ("by", me), ("r", requestId));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return await d.RequestIdReusedAsync();
        }

        d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireLinked, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(patient), Target = Target(AuditTargetType.QuestionnaireLink, id),
        });
        if (await CommitAsync(d, ct) is { } failed)
        {
            return failed;
        }

        return Results.Json(new Dictionary<string, object?> { ["linkNumber"] = linkNumber, ["changeNumber"] = next }, statusCode: StatusCodes.Status201Created);
    }

    // ---- 6.10 画像の移し ----

    internal static async Task<IResult> TransferAsync(Guid questionnaireId, JsonElement json, QuestionnaireDeps d, CancellationToken ct)
    {
        var body = new QuestionnaireBody(json);
        var requestId = body.Guid("requestId");
        var patient = body.Guid("patientId");
        var encounter = body.Guid("encounterId");
        var expected = body.Int("expectedChangeNumber");
        var source = body.Guid("sourceImageId");
        if (body.ErrorResult() is { } bad)
        {
            return bad;
        }

        var (locked, error) = await LockAsync(d, questionnaireId, encounter, patient, matchLink: true, ct);
        if (error is not null)
        {
            return error;
        }

        var me = d.Me;
        var prior = await d.Store.RowsAsync(new NpgsqlCommand("""
            SELECT id, questionnaire_id, transferred_from_image_id, change_number, width, height, media_type FROM reception.questionnaire_image WHERE attached_by = @by AND request_id = @r
            """), x => (Id: x.GetGuid(0), Q: x.GetGuid(1), From: x.IsDBNull(2) ? (Guid?)null : x.GetGuid(2), Change: x.GetInt32(3), W: x.GetInt32(4), H: x.GetInt32(5), Media: x.GetString(6)),
            ct, ("by", me), ("r", requestId));
        if (prior.Count > 0)
        {
            var p = prior[0];
            if (p.Q != questionnaireId || p.From != source)
            {
                return await d.RequestIdReusedAsync();
            }

            await d.Store.UnitOfWork.CommitAsync(ct);
            return Results.Ok(ImageCreated(p.Id, p.Change, p.W, p.H, p.Media));
        }

        var misfiled = await d.Store.ScalarAsync<long>(new NpgsqlCommand("SELECT count(*) FROM reception.questionnaire_image_removal WHERE image_id = @s AND reason_kind = 'wrong_patient'"), ct, ("s", source));
        if (misfiled == 0)
        {
            return await d.RefuseAsync(StatusCodes.Status404NotFound, "questionnaire-misfiled-image-not-found", "移せる画像が見つかりません");
        }

        if (await d.Store.ScalarAsync<long>(new NpgsqlCommand("SELECT count(*) FROM reception.questionnaire_image WHERE transferred_from_image_id = @s"), ct, ("s", source)) > 0)
        {
            return await AlreadyTransferredAsync(d);
        }

        if (locked!.ChangeNumber != expected)
        {
            return await d.ChangedAsync(locked.ChangeNumber);
        }

        if (locked.EncounterStatus == EncounterStatusCodes.Cancelled)
        {
            return await d.EncounterCancelledAsync();
        }

        if (await d.Store.LiveImageCountAsync(questionnaireId, ct) >= 10)
        {
            return await d.RefuseAsync(StatusCodes.Status409Conflict, "questionnaire-image-limit", "1つの問診に添付できる画像は10枚までです");
        }

        var next = locked.ChangeNumber + 1;
        var id = Guid.CreateVersion7();
        try
        {
            await d.Store.AddChangeAsync(questionnaireId, next, "image_attached", me, ct);
            await d.Store.ExecuteAsync(new NpgsqlCommand("""
                INSERT INTO reception.questionnaire_image (id, tenant_id, questionnaire_id, change_number, change_kind, kind, media_type, byte_size, width, height, orientation, sha256, original_sha256,
                    transferred_from_image_id, transferred_from_reason, attached_by, request_id)
                SELECT @id, @t, @q, @n, 'image_attached', s.kind, s.media_type, s.byte_size, s.width, s.height, s.orientation, s.sha256, s.original_sha256, s.id, 'wrong_patient', @by, @r
                FROM reception.questionnaire_image s WHERE s.id = @s;
                INSERT INTO reception.questionnaire_image_content (tenant_id, image_id, byte_size, sha256, content)
                SELECT @t, @id, c.byte_size, c.sha256, c.content FROM reception.questionnaire_image_content c WHERE c.image_id = @s;
                """), ct, ("id", id), ("q", questionnaireId), ("n", next), ("by", me), ("r", requestId), ("s", source));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return e.ConstraintName == "ux_questionnaire_image_transferred_from" ? await AlreadyTransferredAsync(d) : await d.RequestIdReusedAsync();
        }

        var created = await d.Store.RowsAsync(new NpgsqlCommand("SELECT width, height, media_type FROM reception.questionnaire_image WHERE id = @id"), x => (W: x.GetInt32(0), H: x.GetInt32(1), Media: x.GetString(2)), ct, ("id", id));
        d.Recorder.Record(new AuditEvent(AuditAction.QuestionnaireImageTransferred, AuditOutcome.Succeeded)
        {
            Patient = PatientId.From(locked.Link!.PatientId), Target = Target(AuditTargetType.QuestionnaireImage, id),
        });
        if (await CommitAsync(d, ct) is { } failed)
        {
            return failed;
        }

        return Results.Json(ImageCreated(id, next, created[0].W, created[0].H, created[0].Media), statusCode: StatusCodes.Status201Created);
    }

    private static Task<IResult> AlreadyTransferredAsync(QuestionnaireDeps d) =>
        d.RefuseAsync(StatusCodes.Status409Conflict, "questionnaire-image-already-transferred", "この画像は既に移しました");

    internal static Dictionary<string, object?> ImageCreated(Guid id, int change, int width, int height, string mediaType) => new()
    {
        ["imageId"] = id, ["changeNumber"] = change, ["width"] = width, ["height"] = height, ["mediaType"] = mediaType,
    };

    internal static Task<(Locked? Locked, IResult? Error)> LockForImageAsync(QuestionnaireDeps d, Guid questionnaire, Guid encounter, Guid patient, CancellationToken ct) =>
        LockAsync(d, questionnaire, encounter, patient, matchLink: true, ct);

    internal static Task<IResult?> CommitImageAsync(QuestionnaireDeps d, CancellationToken ct) => CommitAsync(d, ct);
}
