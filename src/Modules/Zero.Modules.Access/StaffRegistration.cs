using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;

namespace Zero.Modules.Access;

/// <summary>登録の1回の頼み（形を確かめ、整えた後の値）。</summary>
internal sealed record StaffRegistrationInput(LoginId LoginId, string DisplayName, string[] Roles, string Reason, Guid RequestId);

/// <summary>
/// 職員の登録の口 <c>POST /api/admin/staff</c>（#84 の実装C、docs/specs/staff-administration.md 6.2・6.3、NFR-007 の1、NFR-010 の1）。管理者だけが使える。
/// 氏名・利用者IDの決まりは、新しく登録するときだけの決まりで、ログインと取り込みでは見ない（前からいる人を締め出さず、正しい書き出しを戻せるように）。
/// </summary>
internal static class StaffRegistrationEndpoints
{
    /// <summary>氏名の長さの上限。Unicode の符号位置で数える（DB の char_length・取り込みの数え方と同じ。補助面の漢字も1文字）。</summary>
    internal const int NameMaxLength = 40;

    /// <summary>本文 <c>{ "userId", "displayName", "roles", "reason", "requestId" }</c>。すべて必須。</summary>
    internal static async Task<IResult> RegisterAsync(JsonElement body, HttpContext context, StaffRegistrationService service, CancellationToken cancellationToken)
    {
        var errors = RequestBody.Check(body, "{ userId, displayName, roles, reason, requestId }", "userId", "displayName", "roles", "reason", "requestId");
        if (!LoginId.TryParse(Text(body, "userId"), out var loginId))
        {
            errors["userId"] = ["利用者IDは、半角の英小文字・数字・点・下線・ハイフンで3〜64文字、先頭は英小文字か数字で入力してください。"];
        }
        else if (loginId.SuggestsSharing)
        {
            errors["userId"] = [LoginId.SharingError];
        }

        var name = Text(body, "displayName")?.Trim();
        if (!IsPersonName(name))
        {
            errors["displayName"] = [$"氏名を1〜{NameMaxLength}文字で入力してください（改行や、見えない文字・文字の向きを変える文字は使えません）。"];
        }

        var roles = StaffEndpoints.ReadRoles(body, errors);
        if (!StaffEndpoints.TryReadReason(body, out var reason))
        {
            errors["reason"] = [StaffEndpoints.ReasonError];
        }

        if (!Guid.TryParseExact(Text(body, "requestId"), "D", out var requestId) || requestId == Guid.Empty)
        {
            errors["requestId"] = ["送信ごとの番号（UUID）を指定してください。"];
        }

        return errors.Count > 0
            ? Results.ValidationProblem(errors)
            : await service.RegisterAsync(
                SessionClaims.Read(context.User)!.Value.User, new StaffRegistrationInput(loginId!, name!, StaffRoles.ToStored(roles), reason, requestId), cancellationToken);
    }

    private static string? Text(JsonElement body, string name) => RequestBody.Property(body, name) is { } value ? RequestBody.TextOf(value) : null;

    /// <summary>
    /// 氏名として登録できるか。制御文字（Cc）・見えない文字や向きを変える文字（Cf）・行と段落の区切り（Zl・Zp）を断る：見えない違いで別の職員に見せたり、
    /// 承認の画面の文字の並びを変えたりさせない。異体字の指定（Mn）と、姓と名の間の空白は通す。ただし、見えない文字と空白だけでできた氏名は断る：
    /// 一覧と CSV で、だれの行か分からない（#84 の実装E、21.6節）。
    /// </summary>
    internal static bool IsPersonName(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        var (length, visible) = (0, false);
        foreach (var rune in name.EnumerateRunes())
        {
            length++;
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                return false;
            }

            visible |= !Rune.IsWhiteSpace(rune) && !IsUnseen(rune);
        }

        return visible && length <= NameMaxLength;
    }

    /// <summary>
    /// 分類（Cc・Cf）では見つからない、見えない文字。docs/specs/preinterview.md の「比べる形」で除く文字と同じ一覧（Records の MeasurementItemNames）：
    /// 異体字の指定、ハングルの埋め草、点字の空白。加えて、文字でない符号位置（U+FFFE など。表示できない）。
    /// </summary>
    private static bool IsUnseen(Rune rune) => rune.Value is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF) or (>= 0x180B and <= 0x180D) or 0x180F
        or 0x034F or 0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x2800
        or (>= 0xFDD0 and <= 0xFDEF) || (rune.Value & 0xFFFE) == 0xFFFE;
}

/// <summary>
/// 職員を登録する（要求の範囲ごとに1つ）。利用者（未発行）・職員（職種なし）・最初の職種の申請・監査を1つのトランザクションで作る。
/// 職種は、申請が承認されて初めて付く。パスワードと2つ目の要素は、登録の後に2人の管理者が出す（8.2）。
/// </summary>
internal sealed class StaffRegistrationService(
    AccessDbContext db, IUnitOfWork unitOfWork, ITenantContext tenantContext, AdminOperationGuard guard, StaffChangeService changes, TimeProvider clock, IAuditRecorder audit)
{
    /// <summary>
    /// 判定の順は 6.3・6.4：操作した人の読み直し 403 → 同じ要求の番号（同じ人・同じ中身なら 200、違えば 409）→ 使われている利用者ID 409。
    /// どの確かめも、医療機関ごとのロックの後に読むので、二重に送られても、同じ利用者IDを同時に登録されても、1人しか作らない。
    /// </summary>
    public async Task<IResult> RegisterAsync(UserId admin, StaffRegistrationInput input, CancellationToken cancellationToken)
    {
        await guard.BeginAsync(cancellationToken);
        await AdminOperationGuard.LockNewUsersAsync(unitOfWork, tenantContext.Required, cancellationToken);
        if (!await guard.LockUsersAsync(admin, admin, cancellationToken))
        {
            await guard.DenyAsync(Operation.StaffManage, admin);
            return StaffProblems.NotAllowed();
        }

        if (await db.Staff.AsNoTracking().SingleOrDefaultAsync(s => s.RegisterRequestId == input.RequestId, cancellationToken) is { } earlier)
        {
            return await RefuseAsync(await ResentAsync(admin, input, earlier, cancellationToken), cancellationToken);
        }

        if (await db.Users.AsNoTracking().AnyAsync(u => u.LoginId == input.LoginId, cancellationToken))
        {
            return await RefuseAsync(StaffProblems.LoginIdTaken(), cancellationToken);
        }

        var now = clock.GetUtcNow(); // ロックの後に読む。職員の登録日時と、最初の申請の日時を同じ値にする
        var user = new UserAccount { Id = UserId.New(), LoginId = input.LoginId, DisplayName = input.DisplayName, CredentialStatus = CredentialStatuses.NotIssued, CreatedAt = now };
        var staff = new StaffRecord { Id = StaffId.New(), UserId = user.Id, RegisteredBy = admin, RegisterRequestId = input.RequestId, CreatedAt = now };
        db.Users.Add(user);
        db.Staff.Add(staff);
        await db.SaveChangesAsync(cancellationToken);
        audit.Record(new AuditEvent(AuditAction.StaffRegistered, AuditOutcome.Succeeded) { Actor = admin, Target = AuditTarget.OfStaff(staff.Id) });

        var first = await changes.SubmitFirstRolesAsync(admin, staff, input.Roles, input.Reason, now, cancellationToken);
        await unitOfWork.CommitAsync(cancellationToken);
        return Reply(staff.Id, first, StatusCodes.Status201Created);
    }

    /// <summary>
    /// 応答が届かずに送り直したとき：同じ人の同じ中身なら、前と同じ職員と、その申請の今の状態を返す。1つでも違えば 409（別の登録が通ったと思わせない）。
    /// 比べるのは整えた後の値で、職種は並びを問わない。理由も比べる（21.3節）。
    /// </summary>
    private async Task<IResult> ResentAsync(UserId admin, StaffRegistrationInput input, StaffRecord earlier, CancellationToken cancellationToken)
    {
        if (earlier.RegisteredBy != admin)
        {
            return StaffProblems.RequestIdReused();
        }

        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == earlier.UserId, cancellationToken);
        var (request, first) = await changes.ReadFirstRolesAsync(admin, earlier, cancellationToken);
        var same = user.LoginId == input.LoginId && user.DisplayName == input.DisplayName && request.Reason == input.Reason
                   && request.RequestedRoles!.ToHashSet(StringComparer.Ordinal).SetEquals(input.Roles);
        return same ? Reply(earlier.Id, first, StatusCodes.Status200OK) : StaffProblems.RequestIdReused();
    }

    private static IResult Reply(StaffId staff, StaffChangeService.FirstRoles first, int status) => Results.Json(
        new { staffId = staff, change = first.Change, approversAvailable = first.ApproversAvailable, selfApproval = first.Change.SelfApproval }, statusCode: status);

    private async Task<IResult> RefuseAsync(IResult reply, CancellationToken cancellationToken)
    {
        await unitOfWork.RollbackAsync(cancellationToken);
        return reply;
    }
}
