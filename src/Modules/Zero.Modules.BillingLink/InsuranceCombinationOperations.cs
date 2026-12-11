using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Patients;

namespace Zero.Modules.BillingLink;

/// <summary>
/// 保険の組合せ番号とレセコンの番号の対応（docs/specs/insurance.md 9節、#611、REQ-207 の4、HZ-014）。
/// 職員がレセコンの画面で見た組合せ番号と、そのとき ZERO で見ていた保険の件と版の組を対応づける（verification = not_verified。9.4節）。
/// 対応の表は変えず、読むときに Patients の今の版と比べて「古くなった対応」（state = stale）を決める（9.3節）。
/// 判定の順は、認証（401）→ 操作の権限（403）→ パスの患者（404。別の医療機関の患者は存在しない患者と1バイトも違わない応答）→ 入力（400）
/// → patient-mismatch（409。拒んだことを監査に残す）→ 患者ごとの勧告ロック → レセコンの患者番号の対応（409）→ 件と版（400・409）→ 書き込み。
/// どの応答・ログ・監査にも、組合せ番号・保険者番号・記号・番号・受給者番号を入れない（応答の組合せ番号は、その患者を開いた読みの本文だけ）。
/// </summary>
internal sealed class InsuranceCombinationOperations(
    InsuranceCombinationStore store, SubmissionLedger ledger, IPatientDirectory patients, IPatientInsuranceDirectory insurances, IStaffDirectory staff,
    IAuthorizationDenialLog denials, IUnitOfWork unitOfWork, IAuditRecorder recorder, ICurrentUser user)
{
    /// <summary>組の中の件の数の上限（主保険1つと公費4つ。9.1節の位置 0〜4）。</summary>
    internal const int MaxMembers = 5;

    /// <summary>外す理由の長さの上限（DB の CHECK も 200）。</summary>
    internal const int ReasonMaxLength = 200;

    /// <summary>確かめ待ちの理由：対応のある件が、対応づけた後に直された・取り消された。</summary>
    internal const string LinkStale = "link-stale";

    /// <summary>確かめ待ちの理由：有効な件が、どの有効な対応にも入っていない（新しい保険をレセコンに入れたかの確かめ）。</summary>
    internal const string NotLinked = "not-linked";

    private static readonly TimeSpan DenialRecordTimeout = TimeSpan.FromSeconds(10);

    private StaffId Staff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者が組合せ番号の対応を操作しました。");

    // ---- 読む ----

    public async Task<IResult> ListAsync(PatientId patientId, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        if (!await patients.ExistsAsync(patientId, ct))
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var links = await store.ListEffectiveAsync(patientId, ct);
        var items = await LinksJsonAsync(patientId, links, ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new { items });
    }

    /// <summary>
    /// 確かめ待ちの一覧（9.3節）。行は件ごとに1つで、患者ID・件の ID・理由だけ（番号・氏名は返さない。見るにはその患者を開く）。
    /// link-stale：有効な対応の中の版が今の版でない、または件が取り消された。not-linked：レセコンの患者番号の対応がある患者の有効な件が、どの有効な対応にも入っていない。
    /// </summary>
    public async Task<IResult> ReviewsAsync(CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        var linkedPatients = (await store.ListPatientsWithReceiptLinkAsync(ct)).ToHashSet();
        var links = await store.ListAllEffectiveAsync(ct);
        var scope = linkedPatients.Concat(links.Select(l => l.Patient)).Distinct().ToList();
        var heads = await insurances.ListHeadsAsync(scope, ct);
        await unitOfWork.RollbackAsync(ct);

        var membersByInsurance = links
            .SelectMany(l => l.Members.Select(m => (l.Patient, Member: m)))
            .ToLookup(x => (x.Patient, x.Member.Insurance), x => x.Member.Version);
        var items = new List<object>();
        foreach (var head in heads)
        {
            var linkedVersions = membersByInsurance[(head.PatientId, head.InsuranceId)].ToList();
            string? reason = linkedVersions.Count > 0
                ? (head.Retracted || linkedVersions.Any(v => v != head.CurrentVersionId) ? LinkStale : null)
                : (!head.Retracted && linkedPatients.Contains(head.PatientId) ? NotLinked : null);
            if (reason is not null)
            {
                items.Add(new { patientId = head.PatientId.Value, insuranceId = head.InsuranceId.Value, reason });
            }
        }

        return Results.Ok(new { items, count = items.Count });
    }

    // ---- 対応づける（付け替えを含む） ----

    public async Task<IResult> LinkAsync(PatientId patientId, JsonElement body, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        if (!await patients.ExistsAsync(patientId, ct))
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        // 入力の検査（400）。誤りの文に入力の値を含めない。全角の数字・前後の空白は直さずに拒む。
        var input = RequestBody.Read(body, "patientId", "combinationNumber", "members");
        var bodyPatient = BillingOperations.ReadPatientId(input);
        if (!InsuranceCombinationNumber.TryParse(input.String("combinationNumber", NumberMessage), out var number))
        {
            input.Errors["combinationNumber"] = [NumberMessage];
        }

        var members = ReadMembers(input);
        if (input.ErrorResult() is { } invalid || bodyPatient is null || members is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        if (bodyPatient != patientId)
        {
            return await PatientMismatchAsync(patientId, ct);
        }

        await store.LockPatientAsync(patientId, ct);
        var patientLink = await ledger.FindCurrentLinkAsync(patientId, ct);
        if (patientLink is null)
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "patient-link-missing",
                "レセコンの患者番号が対応づけられていません。先に患者番号を対応づけてください"), ct);
        }

        // 9.2節：組の各版が、この患者の版で、件が合い、今の版で、取り消されておらず、位置と種類が合う。
        var checks = await insurances.CheckVersionsAsync(patientId, [.. members.Select(m => m.Version)], ct);
        foreach (var member in members)
        {
            if (!checks.TryGetValue(member.Version, out var check) || check.InsuranceId != member.Insurance)
            {
                return await RollbackAsync(NotFoundResults.ReferenceNotFound("members"), ct);
            }

            if (check.InsuranceRetracted)
            {
                return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "insurance-retracted",
                    "取り消された保険は対応づけられません。保険を読み直してください"), ct);
            }

            if (!check.IsCurrent)
            {
                return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "insurance-version-stale",
                    "保険がほかの操作で直されています。保険を読み直し、レセコンの画面と照らしてから対応づけてください"), ct);
            }

            if ((member.Position == 0) != (check.Kind == InsuranceKind.Medical))
            {
                return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "insurance-kind-position-mismatch",
                    "主保険は位置 0、公費は位置 1〜4 に置いてください"), ct);
            }
        }

        // 同じ患者の同じ組合せ番号の有効な対応は1つ（9.1節）。同じ中身なら何も足さない（二重送信）。違えば前の対応を指して付け替える。
        var existing = (await store.ListEffectiveAsync(patientId, ct)).Where(l => l.Number == number).ToList();
        if (existing.Count > 1)
        {
            throw new InvalidOperationException("同じ患者の同じ組合せ番号の有効な対応が2つあります。");
        }

        var previous = existing.SingleOrDefault();
        if (previous is not null && SameMembers(previous.Members, members))
        {
            var same = await LinksJsonAsync(patientId, [previous], ct);
            await unitOfWork.RollbackAsync(ct);
            return Results.Ok(same[0]);
        }

        var linkId = await store.InsertAsync(patientId, patientLink.LinkId, number, previous?.Id, members, Staff, ct);
        recorder.Record(new AuditEvent(AuditAction.BillingLinkInsuranceCombinationLinked, AuditOutcome.Succeeded)
        {
            Patient = patientId,
            Target = new AuditTarget(AuditTargetType.InsuranceCombinationLink, AuditTargetId.From(linkId)),
        });
        var written = await store.FindAsync(patientId, linkId, ct) ?? throw new InvalidOperationException("足した対応が見えません。");
        var json = await LinksJsonAsync(patientId, [written], ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Json(json[0], statusCode: StatusCodes.Status201Created);
    }

    // ---- 外す ----

    public async Task<IResult> RemoveAsync(PatientId patientId, string linkIdText, JsonElement body, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        if (!await patients.ExistsAsync(patientId, ct) || !Guid.TryParse(linkIdText, out var linkId) || linkId == Guid.Empty)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        var input = RequestBody.Read(body, "patientId", "reason");
        var bodyPatient = BillingOperations.ReadPatientId(input);
        var reason = input.String("reason", ReasonMessage)?.Trim();
        if (reason is null || !ValidReason(reason))
        {
            input.Errors["reason"] = [ReasonMessage];
        }

        if (input.ErrorResult() is { } invalid || bodyPatient is null)
        {
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        if (bodyPatient != patientId)
        {
            return await PatientMismatchAsync(patientId, ct);
        }

        await store.LockPatientAsync(patientId, ct);
        var link = await store.FindAsync(patientId, linkId, ct);
        if (link is null)
        {
            return await RollbackAsync(NotFoundResults.NotFound(), ct);
        }

        if (link.Replaced)
        {
            return await RollbackAsync(BillingOperations.Problem(StatusCodes.Status409Conflict, "combination-link-replaced",
                "この対応は既に付け替えられています。対応を読み直してください"), ct);
        }

        if (!link.Removed)
        {
            await store.InsertRemovalAsync(patientId, linkId, reason!, Staff, ct);
            recorder.Record(new AuditEvent(AuditAction.BillingLinkInsuranceCombinationRemoved, AuditOutcome.Succeeded)
            {
                Patient = patientId,
                Target = new AuditTarget(AuditTargetType.InsuranceCombinationLink, AuditTargetId.From(linkId)),
            });
        }

        // 既に外されていた（二重送信・別の職員が先に外した）ときは何も足さずに、外した記録を返す。
        var removal = await store.FindRemovalAsync(linkId, ct) ?? throw new InvalidOperationException("外した記録が見えません。");
        var names = await staff.GetDisplayNamesAsync([removal.RemovedBy], ct);
        var status = link.Removed ? StatusCodes.Status200OK : StatusCodes.Status201Created;
        await unitOfWork.CommitAsync(ct);
        return Results.Json(new
        {
            linkId,
            removedAt = removal.RemovedAt,
            removedBy = new { staffId = removal.RemovedBy.Value, displayName = names.TryGetValue(removal.RemovedBy, out var name) ? name : null },
        }, statusCode: status);
    }

    // ---- 共通 ----

    private const string NumberMessage = "組合せ番号は半角の数字4桁で入れてください";
    private const string MembersMessage = "組の中身（位置・保険・版）の形が正しくありません";
    private const string ReasonMessage = "外す理由を1〜200文字で入れてください";

    /// <summary>
    /// members を読む：1〜5件。各件は position（0〜4 の整数）・insuranceId・insuranceVersionId だけ。位置・件・版の重なりは不正。
    /// 位置 0（主保険）は任意（公費だけの組。生活保護の単独など）、公費は位置 1 から詰めて置く。誤りなら input に書いて null。
    /// </summary>
    private static List<InsuranceCombinationMember>? ReadMembers(RequestBody input)
    {
        if (input.Element("members") is not { ValueKind: JsonValueKind.Array } array || array.GetArrayLength() is 0 or > MaxMembers)
        {
            input.Errors["members"] = [MembersMessage];
            return null;
        }

        var result = new List<InsuranceCombinationMember>();
        foreach (var item in array.EnumerateArray())
        {
            var member = RequestBody.Read(item, "position", "insuranceId", "insuranceVersionId");
            var positionOk = member.Element("position") is { ValueKind: JsonValueKind.Number } p && p.TryGetInt32(out var position) && position is >= 0 and < MaxMembers;
            if (!positionOk
                || !InsuranceId.TryParse(member.String("insuranceId", MembersMessage), out var insurance)
                || !InsuranceVersionId.TryParse(member.String("insuranceVersionId", MembersMessage), out var version)
                || member.Errors.Count > 0)
            {
                input.Errors["members"] = [MembersMessage];
                return null;
            }

            result.Add(new InsuranceCombinationMember(member.Element("position")!.Value.GetInt32(), insurance, version));
        }

        var publicPositions = result.Where(m => m.Position > 0).Select(m => m.Position).Order().ToList();
        if (result.Select(m => m.Position).Distinct().Count() != result.Count
            || result.Select(m => m.Insurance).Distinct().Count() != result.Count
            || result.Select(m => m.Version).Distinct().Count() != result.Count
            || !publicPositions.SequenceEqual(Enumerable.Range(1, publicPositions.Count)))
        {
            input.Errors["members"] = [MembersMessage];
            return null;
        }

        return [.. result.OrderBy(m => m.Position)];
    }

    private static bool SameMembers(IReadOnlyList<InsuranceCombinationMember> a, List<InsuranceCombinationMember> b) =>
        a.Count == b.Count && a.OrderBy(m => m.Position).SequenceEqual(b.OrderBy(m => m.Position));

    /// <summary>理由：前後の空白を除いて1〜200文字。制御文字（改行を含む）・書式の文字・対になっていないサロゲートを拒む。</summary>
    private static bool ValidReason(string reason)
    {
        if (reason.Length is 0 or > ReasonMaxLength)
        {
            return false;
        }

        for (var i = 0; i < reason.Length; i++)
        {
            var c = reason[i];
            if (char.IsHighSurrogate(c) && i + 1 < reason.Length && char.IsLowSurrogate(reason[i + 1]))
            {
                i++;
                continue;
            }

            if (char.IsSurrogate(c) || char.IsControl(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.Format)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>対応の応答。組の各件に、今の版と比べた状態（current・updated・retracted）を付け、1件でも今の版でなければ対応は stale。</summary>
    private async Task<List<object>> LinksJsonAsync(PatientId patient, IReadOnlyList<InsuranceCombinationLinkRow> links, CancellationToken ct)
    {
        var checks = await insurances.CheckVersionsAsync(patient, [.. links.SelectMany(l => l.Members).Select(m => m.Version).Distinct()], ct);
        var names = await staff.GetDisplayNamesAsync([.. links.Select(l => l.RecordedBy).Distinct()], ct);
        return [.. links.Select(l =>
        {
            var members = l.Members.Select(m => new
            {
                position = m.Position,
                insuranceId = m.Insurance.Value,
                insuranceVersionId = m.Version.Value,
                state = !checks.TryGetValue(m.Version, out var c) || c.InsuranceRetracted ? "retracted" : c.IsCurrent ? "current" : "updated",
            }).ToList();
            return (object)new
            {
                linkId = l.Id,
                combinationNumber = l.Number.Value,
                state = members.All(m => m.state == "current") ? "current" : "stale",
                verification = l.Verification,
                replacesLinkId = l.ReplacesLinkId,
                recordedAt = l.RecordedAt,
                recordedBy = new { staffId = l.RecordedBy.Value, displayName = names.TryGetValue(l.RecordedBy, out var name) ? name : null },
                members,
            };
        })];
    }

    /// <summary>
    /// 本文の患者とパスの患者が違う：業務の作業の単位を取り消し、新しいトランザクションで拒否の記録と監査（結果「拒否」。患者はパスの患者）を残して 409。
    /// 監査・拒否の記録には要求の取り消しを渡さない（接続を切って記録を避けられないように。lessons）。
    /// </summary>
    private async Task<IResult> PatientMismatchAsync(PatientId pathPatient, CancellationToken ct)
    {
        _ = ct;
        using var timeout = new CancellationTokenSource(DenialRecordTimeout);
        await unitOfWork.RollbackAsync(timeout.Token);
        await unitOfWork.BeginAsync(timeout.Token);
        await denials.RecordAsync("billing_link.insurance_combination_patient_mismatch", timeout.Token);
        recorder.Record(new AuditEvent(AuditAction.BillingLinkInsuranceCombinationPatientMismatch, AuditOutcome.Denied) { Patient = pathPatient });
        await unitOfWork.CommitAsync(timeout.Token);
        return BillingOperations.Problem(StatusCodes.Status409Conflict, "patient-mismatch", "開いている患者と、対応づけようとした患者が違います。患者を開き直してください");
    }

    private async Task<IResult> RollbackAsync(IResult result, CancellationToken ct)
    {
        await unitOfWork.RollbackAsync(ct);
        return result;
    }
}
