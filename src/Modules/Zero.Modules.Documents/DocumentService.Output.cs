using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Printing;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Reception;
using static Zero.Modules.Documents.DocumentHttp;

namespace Zero.Modules.Documents;

/// <summary>
/// 印刷と交付（documents.md 6.8・6.9）。渡してよいかは <see cref="DocumentState.Blocks"/> だけで決める。
/// 止めるときの応答は、職種によらず符号だけにする（欄・出所の状態・ID を入れない。窓口に、別の患者の値だったことを漏らさない）。
/// </summary>
internal sealed partial class DocumentService
{
    /// <summary>渡せない理由の応答（6.8 の表。符号と、決まった文だけ）。</summary>
    private static IResult Refuse(string block) => block switch
    {
        HandoutBlocks.Unreadable => Problem(StatusCodes.Status503ServiceUnavailable, block, "文書の元の値を読めませんでした。少し待ってからやり直してください"),
        HandoutBlocks.Cancelled => Conflict(block, "取消した文書です"),
        HandoutBlocks.NotLatest => Conflict(block, "最新の版ではありません。読み直してください"),
        HandoutBlocks.Correcting => Conflict(block, "医師が訂正しています"),
        HandoutBlocks.BirthDate => Conflict(block, "確定した後に、患者の生年月日の登録が直されました。医師の訂正が要ります"),
        HandoutBlocks.SourceChanged => Conflict(block, "確定した後に、文書の元の値が変わりました。医師の訂正が要ります"),
        HandoutBlocks.Unreviewed => Conflict(block, "検査結果を、医師がまだ確認していません"),
        _ => Conflict(block, "医師が確かめていない知らせがあります"),
    };

    private static IResult NameChanged() => Conflict("patient-demographics-changed", "確定した後に、患者の氏名の登録が変わりました。紙の氏名と渡す相手を確かめてください");

    /// <summary>
    /// 氏名の確かめ（6.8。印刷・その送り直し・交付が同じ関数を通す）。今の氏名が確定の時点と同じなら、行に残す番号は null。違えば、確かめた版の氏名と生年月日が
    /// どちらも今と同じときだけ、その版の番号を返す（途中の版を、今の登録を確かめた印にしない）。
    /// </summary>
    /// <param name="seen">確かめた基本情報の版（この患者の版から探したもの。見つからなければ null）。</param>
    private static (bool Ok, int? Version) CheckName(DocumentFacts f, VersionRow v, PatientMatchIdentity? seen) =>
        !f.DemographicsChanged(v).Contains("name") ? (true, null)
            : seen is not null && seen.Name == f.Current.Name && seen.BirthDate == f.Current.BirthDate ? (true, seen.Version)
            : (false, null);

    /// <summary>
    /// この患者の基本情報の版。今の基本情報は <see cref="DocumentFacts.Current"/>（1回の依頼で1回だけ読んだもの）を使い、ここで読み直すのは、書き換わらない前の版だけ。
    /// </summary>
    private async Task<PatientMatchIdentity?> SeenAsync(DocumentFacts f, Func<PatientMatchIdentity, bool> match, CancellationToken ct) =>
        match(f.Current) ? f.Current
            : (await identities.GetByVersionsAsync(Enumerable.Range(1, f.Current.Version - 1).Select(n => (f.Current.PatientId, n)).ToList(), ct)).Values.FirstOrDefault(match);

    // ---- 印刷（6.8） ----

    public async Task<IResult> PrintAsync(Guid id, JsonElement json, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var body = RequestBody.Read(json, "requestId", "patientId", "encounterId", "versionId", "printKind", "purpose", "acknowledgedDemographicsVersionId", "acknowledgedUnlinkedSourceIds",
            "accessReason");
        var (requestId, versionId) = (body.RequiredId("requestId"), body.RequiredId("versionId"));
        var kind = body.String("printKind", "印刷の種類が正しくありません");
        if (kind is not (PrintKinds.Handout or PrintKinds.Copy))
        {
            body.Errors.TryAdd("printKind", ["印刷の種類が正しくありません"]);
        }

        // 写しは、古い版・取消した版の中身と、別の患者の値だったことを含むので、中身を読める医師だけ（8節）。
        await unitOfWork.BeginAsync(ct);
        if (kind == PrintKinds.Copy && !await CanReadContentAsync(ct))
        {
            return await ForbidAsync(Operation.DocumentWriteView);
        }

        var purposeCode = body.String("purpose", "目的が正しくありません");
        OutputPurpose? purpose = null;
        if (kind == PrintKinds.Copy ? !OutputPurpose.TryParse(purposeCode, out purpose) : body.Has("purpose"))
        {
            body.Errors.TryAdd("purpose", [kind == PrintKinds.Copy ? "写しの目的を選んでください" : "渡すための印刷には付けられません"]);
        }

        var demographics = body.OptionalId("acknowledgedDemographicsVersionId");
        var unlinked = body.Codes("acknowledgedUnlinkedSourceIds", required: false).Select(ParseId).ToList();
        if (unlinked.Contains(null))
        {
            body.Errors["acknowledgedUnlinkedSourceIds"] = ["ID の一覧が正しくありません"];
        }

        foreach (var name in kind == PrintKinds.Copy ? ["acknowledgedDemographicsVersionId"] : new[] { "acknowledgedUnlinkedSourceIds" })
        {
            if (body.Has(name))
            {
                body.Errors.TryAdd(name, ["この種類の印刷には付けられません"]);
            }
        }

        var reason = body.String("accessReason", "開く理由の指定が正しくありません");
        return await WriteAsync(id, body, async (document, _) =>
        {
            // 紙は患者の情報なので、送り直しも含めて、開く理由と閲覧の記録を通す（9.1）。
            if (await OpenAsync(reason, document.PatientId, new AuditTarget(AuditTargetType.Document, AuditTargetId.From(id)), ct) is { } closed)
            {
                return closed;
            }

            var earlier = await store.PrintByRequestAsync(requestId, ct);
            if (earlier is not null && (earlier.DocumentId != id || earlier.VersionId != versionId || earlier.Kind != kind || earlier.Purpose != purpose?.Code))
            {
                return RequestReused();
            }

            var facts = (await reader.LoadAsync(new PatientId(document.PatientId), null, ct))!;
            if (facts.All.Version(versionId) is not { } version || version.DocumentId != id)
            {
                return Results.NotFound();
            }

            int? seenVersion = null;
            var unlinkedRows = new HashSet<Guid>();
            if (kind == PrintKinds.Handout)
            {
                if (facts.HandoutBlock(version) is { } block)
                {
                    return Refuse(block);
                }

                // 送り直しは、行に残した版で見る（行を書き換えられないので、本文の印を受けると、確かめた事実が残らない）。
                (var ok, seenVersion) = CheckName(facts, version, earlier is null
                    ? demographics is null ? null : await SeenAsync(facts, i => i.VersionId.Value == demographics, ct)
                    : earlier.AcknowledgedDemographicsVersion is { } kept ? await SeenAsync(facts, i => i.Version == kept, ct) : null);
                if (!ok)
                {
                    return NameChanged();
                }
            }
            else
            {
                var blocks = DocumentState.Blocks(facts.All, version, facts.States, false);
                if (new[] { HandoutBlocks.Unreadable, HandoutBlocks.Unreviewed }.FirstOrDefault(blocks.Contains) is { } block)
                {
                    return Refuse(block);
                }

                unlinkedRows = facts.All.VersionContents[versionId].LiveSources.Where(s => facts.States[s.Copy.Ref].Code == SourceStateCodes.Unlinked).Select(s => s.Id).ToHashSet();
                if (!unlinkedRows.SetEquals(unlinked.OfType<Guid>()))
                {
                    return Conflict("copy-unlinked-unacknowledged", "この版の中身を、もう一度確かめてください");
                }
            }

            var paper = await reader.PaperAsync(facts, version, kind == PrintKinds.Copy ? DocumentReader.CopyOf(facts, version) : null, ct);
            if (earlier is not null)
            {
                var again = paper.Issued(id, earlier.Number, earlier.PrintedAt);
                return kind == PrintKinds.Copy && !again.Hash().AsSpan().SequenceEqual(earlier.ComposedSha256)
                    ? Conflict("print-content-changed", "最初の印刷の後に、写しの中身が変わりました。もう一度、新しく印刷してください")
                    : await OkAsync(PrintBody(earlier, again), ct);
            }

            var number = facts.All.Versions[id].SelectMany(v => facts.All.Prints[v.Id]).Select(p => p.Number).DefaultIfEmpty(0).Max() + 1;
            var at = await store.NowAsync(ct);
            var issued = paper.Issued(id, number, at);
            var row = new PrintRow(Guid.CreateVersion7(), versionId, id, number, kind!, purpose?.Code, issued.LayoutVersion, issued.PageCount, issued.Hash(), at, store.CurrentStaff.Value,
                requestId, seenVersion, unlinkedRows.Count > 0);
            await store.InsertPrintAsync(row, version, ct);
            audit.Record(new AuditEvent(purpose is null ? AuditAction.DocumentPrinted : AuditAction.OutputPrinted, AuditOutcome.Succeeded)
            {
                Patient = new PatientId(document.PatientId), Target = new AuditTarget(AuditTargetType.DocumentPrint, AuditTargetId.From(row.Id)), Purpose = purpose,
            });
            return await OkAsync(PrintBody(row, issued), ct, StatusCodes.Status201Created);
        }, ct);
    }

    private static object PrintBody(PrintRow row, Paper paper) => new { printId = row.Id, printNumber = row.Number, printedAt = row.PrintedAt, paper };

    // ---- 交付（6.9） ----

    public Task<IResult> HandOverAsync(Guid id, JsonElement json, CancellationToken ct)
    {
        var body = RequestBody.Read(json, "requestId", "patientId", "encounterId", "versionId", "methodId", "handoverEncounterId", "notPrintedAcknowledged", "acknowledgedDemographicsVersionId");
        var (requestId, versionId, methodId) = (body.RequiredId("requestId"), body.RequiredId("versionId"), body.RequiredId("methodId"));
        var encounterId = body.OptionalId("handoverEncounterId");
        var notPrinted = body.Bool("notPrintedAcknowledged", "真偽で指定してください");
        var demographics = body.OptionalId("acknowledgedDemographicsVersionId");
        return WriteAsync(id, body, async (document, _) =>
        {
            if (await store.HandoverByRequestAsync(requestId, ct) is { } earlier)
            {
                // 記録できた事実を答える（今も渡してよい、という意味ではない。画面は文書を読み直す）。
                return earlier.DocumentId == id && earlier.VersionId == versionId && earlier.MethodId == methodId && earlier.EncounterId == encounterId
                    ? Results.Ok(new { handoverId = earlier.Id, handedAt = earlier.HandedAt }) : RequestReused();
            }

            var patient = new PatientId(document.PatientId);
            var facts = (await reader.LoadAsync(patient, null, ct))!;
            if (facts.All.Version(versionId) is not { } version || version.DocumentId != id)
            {
                return Results.NotFound();
            }

            if (facts.HandoutBlock(version) is { } block)
            {
                return Refuse(block);
            }

            // 印刷で確かめた印は引き継がない（渡す相手と照らすのは、渡すとき）。
            var (ok, seenVersion) = CheckName(facts, version, demographics is null ? null : await SeenAsync(facts, i => i.VersionId.Value == demographics, ct));
            if (!ok)
            {
                return NameChanged();
            }

            if (encounterId is { } target)
            {
                if (await encounters.GetAsync(new EncounterId(target), ct) is not { } visit || visit.PatientId != patient)
                {
                    return await DenyAsync(document, ContextMismatch());
                }

                if (visit.Status == EncounterStatus.Cancelled || visit.ServiceDate != Today)
                {
                    return Conflict("handover-encounter-invalid", "今日の受付ではないか、取消した受付です");
                }
            }
            else if ((await encounters.ListOfPatientsOnDateAsync([patient], Today, ct)).Count > 0)
            {
                return Conflict("handover-encounter-required", "今日の受付があります。渡す受付を選んでください");
            }

            bool IsPrinted(VersionRow v) => facts.All.Prints[v.Id].Any(p => p.Kind == PrintKinds.Handout);
            var printed = IsPrinted(version);
            if (!printed && !notPrinted)
            {
                return Conflict("version-not-printed", "この版を、渡すために印刷した記録がありません",
                    ("lastPrintedVersionNumber", facts.All.Versions[id].Where(IsPrinted).Select(v => (int?)v.Number).Max()));
            }

            // 見つからない・別の医療機関・使わないにした渡し方は、どれも同じ答え。
            if (!await store.HandoverMethodForShareAsync(methodId, ct))
            {
                return Conflict("handover-method-unavailable", "この渡し方は使えません。選び直してください");
            }

            var row = new HandoverRow(Guid.CreateVersion7(), versionId, id, encounterId, methodId, default, store.CurrentStaff.Value, requestId, seenVersion, !printed);
            var at = await store.InsertHandoverAsync(row, version, ct);
            Record(AuditAction.DocumentHandedOver, document);
            return await OkAsync(new { handoverId = row.Id, handedAt = at }, ct, StatusCodes.Status201Created);
        }, ct);
    }

    // ---- 件数だけの読み（7.1） ----

    public Task<IResult> CountsAsync(Guid patientId, HttpContext http, CancellationToken ct) => ReadPatientAsync(patientId, http, AuditTargetType.PatientDocumentCounts,
        async (facts, patient, physician) => await reader.CountsBodyAsync(facts, patient, Today, physician, ct), ct);
}
