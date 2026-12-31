using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Printing;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.Records;

/// <summary>
/// 記録の版の印刷（#550 の D、docs/specs/documents.md 7.4、REQ-324 の3・5）。医師だけ。確かめる順は 7.4.1 のとおりで、途中で止まれば、印刷の行も「刷った」監査も残さず、
/// 紙の中身を返さない。止めた応答は符号だけ（未確認の検査結果だけは、当たる引用の ID も返す）。
/// </summary>
internal static partial class RecordsEndpoints
{
    /// <summary>
    /// 記録の版を院外へ出せる形にする操作（医師だけ）。REQ-701 の表の「確定した記録の版の印刷・出力」の行（documents.md 7.4・8節）。
    /// </summary>
    private static readonly Operation PrintOperation = Operation.RecordVersionPrint;

    // 印刷の操作を先に求める。両方とも足りない職種（医事職員・管理者）を断ったとき、拒否の記録には先に求めた方の名前が残る（REQ-701 の5）。
    private static void MapPrints(IEndpointRouteBuilder api) =>
        api.MapPost("/records/{recordId}/versions/{versionId}/prints", PrintVersionAsync)
            .RequireOperation(PrintOperation).RequireOperation(Operation.RecordHistoryReadView);

    private static async Task<IResult> PrintVersionAsync(
        RecordId recordId, RecordVersionId versionId, JsonElement body, HttpContext context, RecordStore store, QuotationStore quotations, IPatientVisitInfo visit,
        IPatientIdentityMatching identities, IStaffDirectory staffDirectory, IPatientAccessAudit access, IUnitOfWork unitOfWork, IAuditRecorder recorder, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";

        // 1の2. 本文の形。患者・受付の照らしより前に見る（その拒否の記録が目的を必ず持つため）。
        var input = RequestBody.Read(body, "patientId", "encounterId", "purpose", "acknowledgedUnlinkedQuotationIds", "accessReason");
        var patient = ReadPatientId(input);
        var encounter = ReadEncounterId(input);
        if (!OutputPurpose.TryParse(input.String("purpose", "目的が正しくありません"), out var purpose))
        {
            input.Errors.TryAdd("purpose", ["印刷の目的を選んでください"]);
        }

        var acknowledged = ReadQuotationIds(input);
        var accessReason = input.String("accessReason", "開く理由の指定が正しくありません");
        if (input.ErrorResult() is { } invalid)
        {
            return invalid;
        }

        // 2. 記録と版。別の記録の版・別の医療機関・見つからない ID・下書きだけの記録は、どれも同じ 404。
        var now = await store.NowAsync(ct);
        var record = await store.Db.Records.AsNoTracking().SingleOrDefaultAsync(r => r.Id == recordId, ct);
        var versions = record is null ? [] : await store.Db.Versions.AsNoTracking().Where(v => v.RecordId == recordId).ToListAsync(ct);
        if (record is null || versions.SingleOrDefault(v => v.Id == versionId) is not { } version)
        {
            await unitOfWork.RollbackAsync(ct);
            return NotFoundResults.NotFound();
        }

        // 3. 画面で開いている患者・受付の記録か（HZ-583）。違えば何も書かず、拒否を記録に残す。
        if (record.PatientId != patient || record.EncounterId != encounter)
        {
            using var timeout = new CancellationTokenSource(DenialRecordTimeout);
            await recorder.RecordFailureAsync(
                new AuditEvent(AuditAction.OutputPrinted, AuditOutcome.Denied)
                {
                    Patient = record.PatientId, Target = new AuditTarget(AuditTargetType.ClinicalRecord, AuditTargetId.From(record.Id.Value)), Purpose = purpose,
                },
                timeout.Token);
            return ContextMismatch();
        }

        // 4. 開く理由と、閲覧の記録（紙は患者の情報）。
        var target = new AuditTarget(AuditTargetType.RecordVersion, AuditTargetId.From(version.Id.Value));
        switch (await access.OpenAsync(record.PatientId, await visit.HasVisitTodayAsync(record.PatientId, ct), accessReason, target, ct))
        {
            case PatientOpenDecision.ReasonRequired:
                return Problem(StatusCodes.Status403Forbidden, "access-reason-required", "開く理由を選んでください");
            case PatientOpenDecision.InvalidReason:
                await unitOfWork.RollbackAsync(ct);
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["accessReason"] = ["開く理由の指定が正しくありません"] });
        }

        // 5〜7. 引用の今の状態（7.4.2）。状態は1回だけ読み、確かめ・紙・残す結び付けのすべてに使う。
        var quoted = (await quotations.ViewAsync(record.PatientId, [version.Id], [], ct)).PrintedOf(version.Id);
        if (RefusePrint(quoted, acknowledged) is { } refused)
        {
            await unitOfWork.RollbackAsync(ct);
            return refused;
        }

        // 紙（7.4.3）。今の基本情報は1回だけ読む。
        var current = (await identities.GetCurrentAsync([record.PatientId], ct))[record.PatientId];
        var then = await IdentityOfVersionAsync(identities, record.PatientId, version, current, ct);
        var voiding = await store.VoidingOfAsync(record.Id, ct);
        var latest = versions.Max(v => v.VersionNumber);
        var changed = ChangedDemographics(then, current);
        var head = new PaperHead(
            PaperTitle(record.RecordType), version.VersionNumber, then.Name, then.BirthDate,
            PaperTexts.CopyStatus(version.VersionNumber == latest ? null : latest, voiding?.VoidedAt),
            PaperTexts.RegistrationChange(changed.Contains(NameChanged), changed.Contains(BirthDateChanged)), CorrectionText: null);
        var original = record.AddendumOfVersionId is { } of ? await store.Db.Versions.AsNoTracking().SingleAsync(v => v.Id == of, ct) : null;
        var addenda = await store.Db.Records.AsNoTracking().CountAsync(a => a.AddendumOfRecordId == record.Id
            && store.Db.Versions.Any(v => v.RecordId == a.Id) && !store.Db.Voidings.Any(x => x.RecordId == a.Id), ct);
        var finalizedBy = (await staffDirectory.GetDisplayNamesAsync([version.FinalizedBy], ct))[version.FinalizedBy];
        var paper = PaperSheet.Compose(head, PaperFields(version, finalizedBy, original, addenda, quoted)).Issued($"患者番号 {current.PatientNumber.ToString()!.PadLeft(7, '0')}", now);

        // 刷った事実（7.4.4）と監査を、同じトランザクションで残してから、中身を返す。
        var print = new RecordVersionPrintRow
        {
            Id = Guid.CreateVersion7(),
            VersionId = version.Id,
            RecordId = record.Id,
            PatientId = record.PatientId,
            Purpose = purpose.Code,
            LayoutVersion = paper.LayoutVersion,
            PageCount = paper.PageCount,
            PrintedAt = now,
            PrintedBy = store.CurrentStaff,
        };
        store.Db.Prints.Add(print);
        store.Db.PrintLabLinks.AddRange(LiveLinksOf(quoted).Select(l => new RecordVersionPrintLabLinkRow
        {
            PrintId = print.Id, PatientId = record.PatientId, LabReportId = l.Report, LabLinkId = l.Link,
        }));
        await store.Db.SaveChangesAsync(ct);
        recorder.Record(new AuditEvent(AuditAction.OutputPrinted, AuditOutcome.Succeeded) { Patient = record.PatientId, Target = target, Purpose = purpose });
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new { printId = print.Id, printedAt = print.PrintedAt, paper }, statusCode: StatusCodes.Status201Created);
    }

    /// <summary>医師が確かめた、別の患者の値だった引用の ID の一覧（ない・null は空）。</summary>
    private static HashSet<QuotationId> ReadQuotationIds(RequestBody input)
    {
        const string Name = "acknowledgedUnlinkedQuotationIds";
        var result = new HashSet<QuotationId>();
        if (input.Element(Name) is not { } list)
        {
            return result;
        }

        if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > QuotationCodes.MaxQuotations)
        {
            input.Errors[Name] = ["ID の一覧が正しくありません"];
            return result;
        }

        foreach (var item in list.EnumerateArray())
        {
            // GUID は ASCII だけなので、UTF-8 として読めない文字列（読み出すと例外。#221）は、文字列を作らない読み方で断る。
            if (item.ValueKind != JsonValueKind.String || !item.TryGetGuid(out var id) || id == Guid.Empty)
            {
                input.Errors[Name] = ["ID の一覧が正しくありません"];
                return result;
            }

            result.Add(QuotationId.From(id));
        }

        return result;
    }

    /// <summary>引用の状態で止めるか（7.4.1 の5〜7、7.4.2 の表）。止めなければ null。</summary>
    internal static IResult? RefusePrint(IReadOnlyList<PrintedQuotation> quoted, IReadOnlySet<QuotationId> acknowledged)
    {
        // 5. 元を読めない値を、状態の印なしで刷らない。予診の「分からない」は起きないはず（DB の外部キー）だが、起きても刷らない。
        if (quoted.Any(q => q.State.State is not (QuotationCodes.Current or QuotationCodes.Superseded or QuotationCodes.Withdrawn)))
        {
            return Problem(StatusCodes.Status503ServiceUnavailable, "quotation-source-unreadable", "引用した検査結果の元を読めないため、この版を印刷できません");
        }

        // 6. 取消で疑いが出た後に、まだ確認されていない検査結果。結び付け直しただけ・同じ検体の別の報告が残っているだけでは、疑いは解けていない。
        var unreviewed = quoted.Where(q => q.IsLab && q.State.State != QuotationCodes.Withdrawn && (q.State.LastUnlinkedAt is not null || q.State.SameSpecimenUnlinkExists)
            && !q.State.ReviewedOnLiveLink).Select(q => q.Row.Id.Value).ToList();
        if (unreviewed.Count > 0)
        {
            return Problem(StatusCodes.Status409Conflict, "lab-result-unreviewed", "引用した検査結果を、医師がまだ確認していません", new() { ["quotationIds"] = unreviewed });
        }

        // 7. 別の患者の値だった引用を、1つずつ、ちょうど確かめたか。
        return quoted.Where(q => q.IsLab && q.State.State == QuotationCodes.Withdrawn).Select(q => q.Row.Id).ToHashSet().SetEquals(acknowledged)
            ? null
            : Problem(StatusCodes.Status409Conflict, "copy-unlinked-unacknowledged", "この版の中身を、もう一度確かめてください");
    }

    /// <summary>
    /// 引用した検査結果の報告ごとに、いま生きている結び付け（取り消さないと次を作れないので、番号の最も大きいもの）。取り消されている報告は入らない。
    /// </summary>
    internal static IReadOnlyList<(LabReportRef Report, LabResultLinkRef Link)> LiveLinksOf(IReadOnlyList<PrintedQuotation> quoted) =>
        quoted.Where(q => q.IsLab && q.State.State != QuotationCodes.Withdrawn)
            .Select(q => (Report: q.Row.LabReportId!.Value, Link: q.State.LinkNumbers!.MaxBy(l => l.Value).Key))
            .Distinct().ToList();

    /// <summary>紙の題：種類と、書いた職種（職種は記録の種類で決める。書いた職員の今の職種は後で変わりうる）。</summary>
    private static string PaperTitle(string recordType) => recordType switch
    {
        RecordCodes.PhysicianSoap => "診察の記録（医師）",
        RecordCodes.PhysicianAddendum => "診察の記録の追記（医師）",
        RecordCodes.NutritionGuidance => "栄養指導の記録（管理栄養士）",
        _ => throw new InvalidOperationException("紙の題のない種類の記録です。"),
    };

    /// <summary>紙の本文（7.4.3 の順）。空の欄は空のまま。訂正・取消の理由の文と、追記の文は刷らない（別の患者のことを書きうる・この版の中身でない）。</summary>
    private static IEnumerable<PaperField> PaperFields(
        RecordVersionRow version, string finalizedBy, RecordVersionRow? original, int addenda, IReadOnlyList<PrintedQuotation> quoted)
    {
        static PaperField One(string label, string text) => new(label, [new PaperText(text, false)]);
        static PaperField Body(string label, string text) => One(label, PaperTexts.ManyLines(text.Replace("\r\n", "\n", StringComparison.Ordinal)));

        yield return One("診療日時", PaperTexts.SlashTime(version.ClinicalAt));
        yield return One("確定", $"{PaperTexts.OneLine(finalizedBy)}　{PaperTexts.SlashTime(version.FinalizedAt)}");
        if (version.CorrectionReason is not null)
        {
            yield return One(string.Empty, "訂正の理由あり（この紙には入っていません）");
        }

        if (original is not null)
        {
            yield return One("追記した元の記録", string.Create(CultureInfo.InvariantCulture, $"{PaperTexts.Slash(RecordStore.ServiceDateOf(original.ClinicalAt))}　第{original.VersionNumber}版"));
        }

        if (version.GuidanceMinutes is { } minutes)
        {
            yield return One("指導の時間", string.Create(CultureInfo.InvariantCulture, $"{minutes}分"));
        }

        if (version.GuidanceForm is { } form)
        {
            yield return One("指導の形", form switch { "individual" => "個別", "group" => "集団", _ => throw new InvalidOperationException("知らない指導の形です。") });
        }

        if (addenda > 0)
        {
            yield return One(string.Empty, string.Create(CultureInfo.InvariantCulture, $"追記 {addenda}件あり（この紙には入っていません）"));
        }

        yield return Body("S", version.Subjective);
        yield return Body("O", version.Objective);
        if (quoted.Count > 0)
        {
            yield return new PaperField("O の引用", quoted.SelectMany(TextsOf).ToList());
        }

        yield return Body("A", version.Assessment);
        yield return Body("P", version.Plan);
    }

    /// <summary>引用1件の段：確定した時点の値と日付、その下に状態。今の値は刷らない。</summary>
    private static IEnumerable<PaperText> TextsOf(PrintedQuotation quotation)
    {
        var row = quotation.Row;
        var date = row.MeasuredAt is { } measured ? PaperTexts.Measured(measured) : PaperTexts.Collected(row.CollectedOn!.Value);
        yield return new PaperText(PaperTexts.OneLine($"{row.ItemName} {PaperTexts.WithUnit(row.ValueText, row.Unit)}{date}"), false);
        if (quotation.State.State == QuotationCodes.Superseded)
        {
            yield return new PaperText(PaperTexts.SourceCorrected, true);
        }
        else if (quotation.State.State == QuotationCodes.Withdrawn)
        {
            // 検査結果は結び付けの取消（別の患者の値だった）、予診は同じ患者の予診の取消。
            yield return new PaperText(quotation.IsLab ? PaperTexts.SourceOfAnotherPatient : PaperTexts.SourceVoided, true);
        }

        if (quotation.State.BlockedCorrection && quotation.State.State != QuotationCodes.Withdrawn)
        {
            yield return new PaperText(PaperTexts.BlockedCorrection, true);
        }
    }

    // ---- 確定した後に変わった登録（紙と、1つの版の読み） ----

    private const string NameChanged = "name";
    private const string BirthDateChanged = "birth_date";

    /// <summary>確定した時点の識別情報。今の版で確定していれば、もう一度読まない。</summary>
    private static async Task<PatientMatchIdentity> IdentityOfVersionAsync(
        IPatientIdentityMatching identities, PatientId patient, RecordVersionRow version, PatientMatchIdentity current, CancellationToken ct)
    {
        var key = (patient, version.PatientDemographicsVersion);
        return current.Version == version.PatientDemographicsVersion ? current : (await identities.GetByVersionsAsync([key], ct))[key];
    }

    /// <summary>確定した後に変わった登録の項目の符号（値は入れない）。</summary>
    private static List<string> ChangedDemographics(PatientMatchIdentity then, PatientMatchIdentity current)
    {
        var changed = new List<string>();
        if (then.Name != current.Name)
        {
            changed.Add(NameChanged);
        }

        if (then.BirthDate != current.BirthDate)
        {
            changed.Add(BirthDateChanged);
        }

        return changed;
    }

    /// <summary>1つの版の読みに足す、刷る前の窓の材料（20.18 の6）。</summary>
    private static async Task<List<string>> DemographicsChangedAsync(IPatientIdentityMatching identities, RecordVersionRow version, CancellationToken ct)
    {
        var current = (await identities.GetCurrentAsync([version.PatientId], ct))[version.PatientId];
        return ChangedDemographics(await IdentityOfVersionAsync(identities, version.PatientId, version, current, ct), current);
    }

    /// <summary>記録の版を刷れる職員か（医師。7.4）。刷る前の窓の材料は、この職員にだけ返す。</summary>
    private static Task<bool> CanPrintAsync(IStaffDirectory staff, StaffId reader, CancellationToken ct) => staff.CanStaffPerformAsync(reader, PrintOperation, ct);
}

/// <summary>紙に刷る引用1件：確定した版の行（値の写し）と、出所の今の状態。</summary>
internal sealed record PrintedQuotation(RecordVersionQuotationRow Row, QuotationSourceState State)
{
    public bool IsLab => Row.SourceKind == QuotationCodes.LabResult;

    /// <summary>ログに値を出さない。</summary>
    public override string ToString() => nameof(PrintedQuotation);
}
