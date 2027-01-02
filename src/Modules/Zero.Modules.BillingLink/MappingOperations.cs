using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Npgsql;
using Zero.Kernel.Data;
using Zero.Kernel.Http;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>レセコンの受付の持ち主の値（ADR-0035 の決定2。送信の行の owner に写す）。</summary>
internal static class Owners
{
    public const string Zero = "zero";
    public const string ReceiptSystem = "receipt_system";
}

/// <summary>
/// 医師・診療科の対応表（docs/specs/billing-link-m3.md 4.1・6.1、ADR-0035 の決定4、#427）。来院の送信は、受付の担当医・診療科の対応がなければ送らない。
/// 判定の順は、認証 → 操作の権限（403。共通の認可の口で、拒否を記録する）→ 入力の検査（400）→ 業務の判断（409）。
/// 作るのは管理者の操作 <c>billing.mapping.manage</c>、読むのは <c>billing.operate.view</c>。患者の情報は扱わない。
/// 付け替えは理由つきで、記録（追記だけ）に前の記録を指す行を足し、いまの対応を書き換える。送信の行は送ったときの記録を指したまま残る。
/// </summary>
internal sealed class MappingOperations(
    SubmissionLedger ledger, IStaffDirectory staff, IDepartmentDirectory departments, IUnitOfWork unitOfWork, IAuditRecorder recorder, ICurrentUser user)
{
    /// <summary>付け替えの理由の長さの上限（受付の同じ日の理由と同じ。DB の CHECK も 200）。</summary>
    internal const int ReasonMaxLength = 200;

    private StaffId Staff => user.StaffId ?? throw new InvalidOperationException("職員でない利用者が対応表の操作を呼びました。");

    // ---- 対応づけの画面の一覧 ----

    /// <summary>
    /// 管理者の対応づけの画面（#1641）の一覧。対応のない診療科・医師も返す。診療科は使わないものも含み（表示の順）、医師は医師の職種を持つ職員の全部
    /// （利用停止・無効も含む。対応づけが通すのと同じ範囲）と、対応があるが職種を外れた職員。権限は対応づけと同じ <c>billing.mapping.manage</c>。
    /// </summary>
    public async Task<IResult> ListMappingsAsync(CancellationToken ct)
    {
        var departmentLinks = (await ledger.ListDepartmentLinksAsync(ct)).ToDictionary(r => r.Key);
        var physicianLinks = (await ledger.ListPhysicianLinksAsync(ct)).ToDictionary(r => r.Key);
        var allDepartments = await departments.ListAsync(ct);
        var physicians = await staff.ListPhysicianRoleStaffAsync([.. physicianLinks.Keys.Select(StaffId.From)], ct);
        var names = await staff.GetDisplayNamesAsync([.. departmentLinks.Values.Concat(physicianLinks.Values).Select(r => r.LinkedBy)], ct);
        await unitOfWork.RollbackAsync(ct);

        object? Link(CurrentMapping? row, Func<CurrentMapping, object> project) => row is null ? null : project(row);
        object By(CurrentMapping row) => new { staffId = row.LinkedBy.Value, displayName = names.TryGetValue(row.LinkedBy, out var name) ? name : null };
        return Results.Ok(new
        {
            departments = allDepartments.Select(d => new
            {
                departmentId = d.DepartmentId.Value,
                name = d.Name,
                active = d.Active,
                link = Link(departmentLinks.GetValueOrDefault(d.DepartmentId.Value), r => new { receiptDepartmentCode = r.ReceiptCode, linkedAt = r.LinkedAt, linkedBy = By(r) }),
            }).ToList(),
            physicians = physicians.Select(p => new
            {
                staffId = p.StaffId.Value,
                displayName = p.DisplayName,
                userId = p.UserId,
                usageStatus = p.UsageStatus,
                isPhysician = p.IsPhysician,
                link = Link(physicianLinks.GetValueOrDefault(p.StaffId.Value), r => new { receiptPhysicianCode = r.ReceiptCode, linkedAt = r.LinkedAt, linkedBy = By(r) }),
            }).ToList(),
        });
    }

    // ---- 医師 ----

    public async Task<IResult> ListPhysiciansAsync(CancellationToken ct)
    {
        var rows = await ledger.ListPhysicianLinksAsync(ct);
        var names = await staff.GetDisplayNamesAsync([.. rows.Select(r => StaffId.From(r.Key)), .. rows.Select(r => r.LinkedBy)], ct);
        var accounts = await staff.GetAccountsAsync([.. rows.Select(r => StaffId.From(r.Key))], ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new { items = rows.Select(r => PhysicianJson(r, names, accounts)).ToList() });
    }

    public Task<IResult> LinkPhysicianAsync(JsonElement body, CancellationToken ct) => LinkPhysicianCoreAsync(body, retried: false, ct);

    private async Task<IResult> LinkPhysicianCoreAsync(JsonElement body, bool retried, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "staffId", "receiptPhysicianCode", "reason", "expectedReceiptCode");
        StaffId? target = StaffId.TryParse(input.String("staffId", "職員の指定が正しくありません"), out var parsed) ? parsed : null;
        if (target is null)
        {
            input.Errors["staffId"] = ["職員の指定が正しくありません"];
        }

        if (!ReceiptPhysicianCode.TryParse(input.String("receiptPhysicianCode", "医師コードの形が正しくありません"), out var code))
        {
            input.Errors["receiptPhysicianCode"] = ["レセコンの医師コードは英数字1〜20文字で入れてください"];
        }

        var reasonText = input.String("reason", "理由は文字で入れてください");
        var expected = input.String("expectedReceiptCode", "今の医師コードの指定が正しくありません");
        if (input.ErrorResult() is { } invalid)
        {
            return await RollbackAsync(invalid, ct);
        }

        // いまの医療機関の、医師の職種を持つ職員であること（別の医療機関の職員・存在しない職員も同じ答え）。利用停止・無効の医師も通す：
        // 止める前に診た受付をレセコンへ送るには符号の対応が要り、その人が今ログインできるかとは関係がない（staff-administration.md 15節、#84）。
        await unitOfWork.BeginAsync(ct);
        if (!await staff.HasPhysicianRoleAsync(target!.Value, ct))
        {
            input.Errors["staffId"] = ["この医療機関の医師を選んでください"];
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        var current = await ledger.FindPhysicianLinkAsync(target.Value, forUpdate: true, ct);
        // 呼ぶ側が見ていた今のコード（対応なしは null。省いても null）と違えば、別の人が先に変えているので上書きしない（#1641、UI-6-7）。
        // 理由の確かめより前に置く：対応なしと見て理由を送らなかった人にも「先に変えられた」と答える。
        if (!string.Equals(current?.ReceiptCode, expected, StringComparison.Ordinal))
        {
            return await RollbackAsync(Problem("physician-link-changed", "この医師の対応は、ほかの変更が先に保存されています。読み直してください"), ct);
        }

        var reason = current is null ? null : NormalizeReason(reasonText, input.Errors);
        if (input.ErrorResult() is { } noReason)
        {
            return await RollbackAsync(noReason, ct);
        }

        if (current is not null && string.Equals(current.ReceiptCode, code.Value, StringComparison.Ordinal))
        {
            return await RollbackAsync(Problem("physician-link-unchanged", "この医師には既にこの医師コードが対応づけられています"), ct);
        }

        if (await ledger.PhysicianCodeInUseElsewhereAsync(code, target.Value, ct))
        {
            return await RollbackAsync(Problem("receipt-physician-code-in-use", "このレセコンの医師コードは既に別の職員に対応づけられています。符号を確かめてください"), ct);
        }

        Guid linkId;
        try
        {
            linkId = await ledger.InsertPhysicianLinkAsync(target.Value, code, Staff, current?.LinkId, reason, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && !retried)
        {
            // 同じ職員・同じ符号の対応づけが同時に来た（いまの対応の主キーか符号の一意）。やり直して 400・409 にする（エラーのログに出さない。visit-flow.md 6.0）。
            await unitOfWork.RollbackAsync(ct);
            return await LinkPhysicianCoreAsync(body, retried: true, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.BillingLinkPhysicianLinked, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.PhysicianLink, AuditTargetId.From(linkId)),
        });
        var row = await ledger.FindPhysicianLinkAsync(target.Value, forUpdate: false, ct) ?? throw new InvalidOperationException("足した対応が見えません。");
        var names = await staff.GetDisplayNamesAsync([target.Value, row.LinkedBy], ct);
        var accounts = await staff.GetAccountsAsync([target.Value], ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Json(PhysicianJson(row, names, accounts), statusCode: StatusCodes.Status201Created);
    }

    /// <summary>
    /// 対応の1行。同じ氏名の職員（登録し直した医師と古い職員など）を取り違えて符号を付け替えないよう、利用者ID と利用状態を添える（staff-administration.md 15・18節の (i)）。
    /// </summary>
    private static object PhysicianJson(CurrentMapping row, IReadOnlyDictionary<StaffId, string> names, IReadOnlyDictionary<StaffId, StaffAccount> accounts) => new
    {
        staffId = row.Key,
        displayName = names.TryGetValue(StaffId.From(row.Key), out var name) ? name : null,
        userId = accounts.TryGetValue(StaffId.From(row.Key), out var account) ? account.UserId : null,
        usageStatus = account?.UsageStatus,
        receiptPhysicianCode = row.ReceiptCode,
        linkedAt = row.LinkedAt,
        linkedBy = new { staffId = row.LinkedBy.Value, displayName = names.TryGetValue(row.LinkedBy, out var by) ? by : null },
    };

    // ---- 診療科 ----

    public async Task<IResult> ListDepartmentsAsync(CancellationToken ct)
    {
        var rows = await ledger.ListDepartmentLinksAsync(ct);
        var known = (await departments.ListAsync(ct)).ToDictionary(d => d.DepartmentId.Value);
        var names = await staff.GetDisplayNamesAsync([.. rows.Select(r => r.LinkedBy)], ct);
        await unitOfWork.RollbackAsync(ct);
        return Results.Ok(new { items = rows.Select(r => DepartmentJson(r, known.GetValueOrDefault(r.Key), names)).ToList() });
    }

    public Task<IResult> LinkDepartmentAsync(JsonElement body, CancellationToken ct) => LinkDepartmentCoreAsync(body, retried: false, ct);

    private async Task<IResult> LinkDepartmentCoreAsync(JsonElement body, bool retried, CancellationToken ct)
    {
        var input = RequestBody.Read(body, "departmentId", "receiptDepartmentCode", "reason", "expectedReceiptCode");
        DepartmentId? target = DepartmentId.TryParse(input.String("departmentId", "診療科の指定が正しくありません"), out var parsed) ? parsed : null;
        if (target is null)
        {
            input.Errors["departmentId"] = ["診療科の指定が正しくありません"];
        }

        if (!ReceiptDepartmentCode.TryParse(input.String("receiptDepartmentCode", "診療科コードの形が正しくありません"), out var code))
        {
            input.Errors["receiptDepartmentCode"] = ["レセコンの診療科コードは英数字1〜10文字で入れてください"];
        }

        var reasonText = input.String("reason", "理由は文字で入れてください");
        var expected = input.String("expectedReceiptCode", "今の診療科コードの指定が正しくありません");
        if (input.ErrorResult() is { } invalid)
        {
            return await RollbackAsync(invalid, ct);
        }

        // 診療科が実在すること（いまの医療機関の診療科。別の医療機関の診療科・存在しない診療科も同じ答え）。
        await unitOfWork.BeginAsync(ct);
        var facts = await departments.GetAsync(target!.Value, ct);
        if (facts is null)
        {
            input.Errors["departmentId"] = ["この医療機関の診療科を選んでください"];
            return await RollbackAsync(input.ErrorResult()!, ct);
        }

        var current = await ledger.FindDepartmentLinkAsync(target.Value, forUpdate: true, ct);
        if (!string.Equals(current?.ReceiptCode, expected, StringComparison.Ordinal))
        {
            return await RollbackAsync(Problem("department-link-changed", "この診療科の対応は、ほかの変更が先に保存されています。読み直してください"), ct);
        }

        var reason = current is null ? null : NormalizeReason(reasonText, input.Errors);
        if (input.ErrorResult() is { } noReason)
        {
            return await RollbackAsync(noReason, ct);
        }

        if (current is not null && string.Equals(current.ReceiptCode, code.Value, StringComparison.Ordinal))
        {
            return await RollbackAsync(Problem("department-link-unchanged", "この診療科には既にこの診療科コードが対応づけられています"), ct);
        }

        if (await ledger.DepartmentCodeInUseElsewhereAsync(code, target.Value, ct))
        {
            return await RollbackAsync(Problem("receipt-department-code-in-use", "このレセコンの診療科コードは既に別の診療科に対応づけられています。符号を確かめてください"), ct);
        }

        Guid linkId;
        try
        {
            linkId = await ledger.InsertDepartmentLinkAsync(target.Value, code, Staff, current?.LinkId, reason, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && !retried)
        {
            await unitOfWork.RollbackAsync(ct);
            return await LinkDepartmentCoreAsync(body, retried: true, ct);
        }

        recorder.Record(new AuditEvent(AuditAction.BillingLinkDepartmentLinked, AuditOutcome.Succeeded)
        {
            Target = new AuditTarget(AuditTargetType.DepartmentLink, AuditTargetId.From(linkId)),
        });
        var row = await ledger.FindDepartmentLinkAsync(target.Value, forUpdate: false, ct) ?? throw new InvalidOperationException("足した対応が見えません。");
        var names = await staff.GetDisplayNamesAsync([row.LinkedBy], ct);
        await unitOfWork.CommitAsync(ct);
        return Results.Json(DepartmentJson(row, facts, names), statusCode: StatusCodes.Status201Created);
    }

    private static object DepartmentJson(CurrentMapping row, DepartmentFacts? facts, IReadOnlyDictionary<StaffId, string> names) => new
    {
        departmentId = row.Key,
        departmentCode = facts?.Code,
        departmentName = facts?.Name,
        receiptDepartmentCode = row.ReceiptCode,
        linkedAt = row.LinkedAt,
        linkedBy = new { staffId = row.LinkedBy.Value, displayName = names.TryGetValue(row.LinkedBy, out var by) ? by : null },
    };

    // ---- 共通 ----

    /// <summary>
    /// 付け替えの理由を整える（前後の空白を除く）。無い・空白だけ・200文字を超える・制御文字（改行・NUL など）を含むものは誤り。
    /// 受付の同じ日の理由（Reception の NormalizeReason）と同じ決まりに、制御文字を断ることを足した（監査の対象の記録と画面に出る1行の文なので）。
    /// 誤りの文に入力の値を含めない。
    /// </summary>
    internal static string? NormalizeReason(string? text, Dictionary<string, string[]> errors)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            errors["reason"] = ["付け替えの理由を入れてください"];
            return null;
        }

        if (trimmed.Length > ReasonMaxLength || trimmed.Any(char.IsControl))
        {
            errors["reason"] = [$"理由は改行を含めず{ReasonMaxLength}文字以内で入れてください"];
            return null;
        }

        return trimmed;
    }

    private async Task<IResult> RollbackAsync(IResult result, CancellationToken ct)
    {
        await unitOfWork.RollbackAsync(ct);
        return result;
    }

    private static IResult Problem(string type, string title) =>
        Results.Json(
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "urn:zero:problem:" + type, ["title"] = title, ["status"] = StatusCodes.Status409Conflict },
            contentType: "application/problem+json",
            statusCode: StatusCodes.Status409Conflict);
}
