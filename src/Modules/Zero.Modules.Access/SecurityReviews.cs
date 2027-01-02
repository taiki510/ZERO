using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Settings;
using Zero.Modules.Audit;

namespace Zero.Modules.Access;

/// <summary>安全設定と職種の「前回確かめた時点との差」と、確かめた記録の口（#84 の実装F、docs/specs/staff-administration.md 11章。NFR-013 の2）。</summary>
internal static class SecurityReviewEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        // 設定と職員の両方の中身を返すので、両方を読める人だけ。
        api.MapGet("/settings/security-review/diff", DiffAsync).RequireOperation(Operation.SettingsRead).RequireOperation(Operation.StaffRead).AllowWhileReviewing();
        api.MapPost("/settings/security-review", ConfirmAsync).RequireOperation(Operation.SecurityReviewConfirm).AllowWhileReviewing()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16 * 1024));
    }

    private static Task<IResult> DiffAsync(SecurityReviewService service, CancellationToken cancellationToken) => service.DiffAsync(cancellationToken);

    /// <summary>本文 <c>{ "snapshotHash": "…" }</c>（差の一覧で受け取ったもの）。</summary>
    private static async Task<IResult> ConfirmAsync(JsonElement body, HttpContext context, SecurityReviewService service, CancellationToken cancellationToken)
    {
        var errors = RequestBody.Check(body, "{ snapshotHash }", "snapshotHash");
        var hash = RequestBody.Property(body, "snapshotHash") is { } value ? RequestBody.TextOf(value) : null;
        if (string.IsNullOrEmpty(hash))
        {
            errors["snapshotHash"] = ["差の一覧で受け取った snapshotHash を指定してください。"];
        }

        return errors.Count > 0 ? Results.ValidationProblem(errors) : await service.ConfirmAsync(SessionClaims.Read(context.User)!.Value.User, hash!, cancellationToken);
    }
}

/// <summary>
/// 確かめる値の写し（access.security_review の <c>snapshot</c>）。職員は ID だけで、氏名・利用者ID・理由は入れない（写しは消せない）。
/// 並びはキー・ID の順に固定し、同じ値からは同じ文字列・同じハッシュになる。形を変えるときは <see cref="Format"/> を上げ、前の形も読めるようにする。
/// </summary>
internal sealed record SecuritySnapshot(int Format, SecuritySnapshot.Policy SelfApproval, IReadOnlyList<SecuritySnapshot.Setting> Settings, IReadOnlyList<SecuritySnapshot.Person> Staff)
{
    public const int CurrentFormat = 1;

    /// <summary>兼務の値。</summary>
    public sealed record Policy(bool Value, int Revision);

    /// <summary>設定の有効な値・出どころ・版番号。</summary>
    public sealed record Setting(string Key, string Category, JsonElement? Value, string Source, long Revision);

    public sealed record Person(Guid Id, IReadOnlyList<string> Roles, string UsageStatus, int RolesRevision, int UsageRevision);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static SecuritySnapshot Parse(string json) =>
        JsonSerializer.Deserialize<SecuritySnapshot>(json, Options) is { Format: CurrentFormat } snapshot ? snapshot : throw new InvalidOperationException("知らない形の写しです（security_review）。");

    public static string HashOf(string json) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
}

/// <summary>差の種類（6.5）。並びは 11.2 のとおり。</summary>
internal static class DifferenceCategories
{
    /// <summary>保存値が読めない（読めないときの値で動いている）か、項目を返したモジュールの誤り。確かめても消えない。</summary>
    public const string Invalid = "invalid";

    /// <summary>変更の記録がない差。確かめても消えない。</summary>
    public const string Unrecorded = "unrecorded";

    /// <summary>兼務を認めている。認めている間は、確かめても消えない。</summary>
    public const string SelfApproval = "self_approval";

    /// <summary>医師の職種の付け外しと、医師の無効化・戻し。</summary>
    public const string Physician = "physician";

    public const string Changed = "changed";
    public const string Added = "added";
    public const string Removed = "removed";

    public static readonly string[] Order = [Invalid, Unrecorded, SelfApproval, Physician, Changed, Added, Removed];
}

/// <summary>差の1件。値は、項目に関わるものだけが入る。</summary>
/// <param name="SettingKey">設定のキー。職員・兼務・確かめた記録の差では null。</param>
/// <param name="UnrecordedReason"><see cref="UnrecordedReasons"/>（<see cref="DifferenceCategories.Unrecorded"/> だけ）。</param>
/// <param name="AuditDetail"><see cref="UnrecordedReasons.AuditMismatch"/> の細目（<see cref="AuditDetails"/>）。</param>
/// <param name="Changes">前回からの変更（記録がない差では、照らした行）。</param>
internal sealed record SecurityDifference(
    string Category, string? SettingKey, StaffChangeService.PersonView? Staff, StaffChangeService.ValuesView? Before, StaffChangeService.ValuesView? After, string? UnrecordedReason,
    string? AuditDetail, IReadOnlyList<SecurityDifference.Change> Changes)
{
    /// <param name="RequestedBy">申請した人（承認の要らない変更では、変えた人）。運用者のコマンドなら null。</param>
    public sealed record Change(StaffChangeService.PersonView? RequestedBy, StaffChangeService.PersonView? ApprovedBy, DateTimeOffset At, string? Reason);
}

/// <summary>前回から変わっていない項目と、今の値。</summary>
internal sealed record UnchangedItem(string? SettingKey, StaffChangeService.PersonView? Staff, StaffChangeService.ValuesView After);

/// <summary>差の一覧を作り、確かめた記録を残す（要求の範囲ごとに1つ。11.2）。</summary>
internal sealed class SecurityReviewService(
    AccessDbContext db, IUnitOfWork unitOfWork, AdminOperationGuard guard, IEnumerable<ITenantSettingListing> listings, IEnumerable<ISecurityReviewContributor> contributors,
    IAuditTrailLookup trail, TimeProvider clock, IAuditRecorder audit)
{
    /// <summary>記録に残すアプリの版（組み立てたときの版とコミット）。</summary>
    private static readonly string AppVersion =
        typeof(SecurityReviewService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion is { Length: > 0 and <= 200 } version ? version : "unknown";

    private static readonly string PhysicianName = StaffRoles.Name(StaffRole.Physician);

    private const string FailSafe = "failSafe";

    /// <summary>モジュールが返した項目のうち、写しに入れられないもの（識別子の誤り）と、最後の変更。</summary>
    private sealed record Current(SecuritySnapshot Snapshot, IReadOnlyList<string> RefusedKeys, IReadOnlyDictionary<string, ReviewItemChange> LastChanges)
    {
        public string Json { get; } = Snapshot.ToJson();
    }

    /// <summary>
    /// 差を読む。変更は履歴と監査を1つのトランザクションで書くので、同じ勧告ロック（7.1 の1）を取ってから読み、途中の片方だけを見ない。
    /// </summary>
    public async Task<IResult> DiffAsync(CancellationToken cancellationToken)
    {
        await guard.BeginAsync(cancellationToken);
        var asOf = clock.GetUtcNow();
        var current = await ReadCurrentAsync(cancellationToken);
        var last = await db.SecurityReviews.AsNoTracking().OrderByDescending(r => r.ReviewedAt).ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellationToken);
        var history = await SecurityHistory.LoadAsync(db, trail, cancellationToken);
        await unitOfWork.RollbackAsync(cancellationToken);

        var (differences, unchanged) = Compare(last is null ? null : SecuritySnapshot.Parse(last.Snapshot), current, history);
        return Results.Ok(new
        {
            asOf,
            snapshotHash = SecuritySnapshot.HashOf(current.Json),
            previous = last is null ? null : new { reviewedAt = last.ReviewedAt, reviewedBy = history.Person(last.ReviewedBy) },
            differences,
            unchanged,
        });
    }

    /// <summary>確かめたと残す。写しを作り直し、画面が見た写しと違えば 409（見ていない変更を「確かめた」にしない）。</summary>
    public async Task<IResult> ConfirmAsync(UserId admin, string snapshotHash, CancellationToken cancellationToken)
    {
        await guard.BeginAsync(cancellationToken);
        if (!await guard.LockUsersAsync(admin, admin, cancellationToken))
        {
            await guard.DenyAsync(Operation.SecurityReviewConfirm, admin);
            return StaffProblems.NotAllowed();
        }

        var json = (await ReadCurrentAsync(cancellationToken)).Json;
        var hash = SecuritySnapshot.HashOf(json);
        if (!string.Equals(hash, snapshotHash, StringComparison.Ordinal))
        {
            await unitOfWork.RollbackAsync(cancellationToken);
            return StaffProblems.SnapshotChanged();
        }

        var review = new SecurityReview { Id = Guid.CreateVersion7(), Snapshot = json, SnapshotHash = hash, AppVersion = AppVersion, ReviewedBy = admin, ReviewedAt = clock.GetUtcNow() };
        db.SecurityReviews.Add(review);
        await db.SaveChangesAsync(cancellationToken);
        audit.Record(new AuditEvent(AuditAction.SecurityReviewed, AuditOutcome.Succeeded) { Actor = admin, Target = new AuditTarget(AuditTargetType.SecurityReview, AuditTargetId.From(review.Id)) });
        await unitOfWork.CommitAsync(cancellationToken);
        return Results.Ok(new { reviewedAt = review.ReviewedAt, snapshotHash = hash });
    }

    // ---- 今の値 ----

    private async Task<Current> ReadCurrentAsync(CancellationToken cancellationToken)
    {
        var settings = new Dictionary<string, SecuritySnapshot.Setting>(StringComparer.Ordinal);
        var stored = await db.PermissionSettingValues.AsNoTracking().ToDictionaryAsync(s => s.Key, StringComparer.Ordinal, cancellationToken);
        foreach (var definition in PermissionSettings.All)
        {
            var row = stored.GetValueOrDefault(definition.Key);
            var effective = PermissionSettings.ReadStored(definition, row?.Value);
            settings.Add(definition.Key, new SecuritySnapshot.Setting(definition.Key, "permission",
                JsonSerializer.SerializeToElement((effective ?? new HashSet<StaffRole>()).Select(StaffRoles.Name).Order(StringComparer.Ordinal)),
                row?.Value is null ? "default" : effective is null ? FailSafe : "stored", row?.Revision ?? 0));
        }

        foreach (var listing in listings)
        {
            foreach (var item in await listing.ListAsync(cancellationToken))
            {
                settings.Add(item.Key, new SecuritySnapshot.Setting(item.Key, item.Category, item.Value, item.Source, item.Revision));
            }
        }

        // 項目を持つモジュールの誤りで、ほかのモジュールの行を上書き・隠すことがないようにする（tenant-settings.md 5.4）。
        var refused = new SortedSet<string>(StringComparer.Ordinal);
        var lastChanges = new Dictionary<string, ReviewItemChange>(StringComparer.Ordinal);
        foreach (var contributor in contributors)
        {
            var prefix = KeyPrefixOf(contributor.GetType());
            foreach (var item in await contributor.GetReviewItemsAsync(cancellationToken))
            {
                if (!item.Key.StartsWith(prefix, StringComparison.Ordinal) || !settings.TryAdd(item.Key, new SecuritySnapshot.Setting(item.Key, item.Category, item.Value, "stored", item.Revision)))
                {
                    refused.Add(item.Key);
                }
                else if (item.LastChange is { } change)
                {
                    lastChanges.Add(item.Key, change);
                }
            }
        }

        var policy = await db.ApprovalPolicies.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var staff = await db.Staff.AsNoTracking()
            .Join(db.Users.AsNoTracking(), s => s.UserId, u => u.Id, (s, u) => new { s.Id, s.Roles, u.UsageStatus, s.RolesRevision, u.UsageRevision }).ToListAsync(cancellationToken);
        var snapshot = new SecuritySnapshot(
            SecuritySnapshot.CurrentFormat, new SecuritySnapshot.Policy(policy?.SelfApproval ?? false, policy?.Revision ?? 0), [.. settings.Values.OrderBy(s => s.Key, StringComparer.Ordinal)],
            [.. staff.OrderBy(s => s.Id.Value).Select(s => new SecuritySnapshot.Person(s.Id.Value, [.. s.Roles.Order(StringComparer.Ordinal)], s.UsageStatus, s.RolesRevision, s.UsageRevision))]);
        return new Current(snapshot, [.. refused], lastChanges);
    }

    /// <summary>そのモジュールの項目の識別子の先頭（<c>Zero.Modules.Records</c> なら <c>records.</c>）。</summary>
    internal static string KeyPrefixOf(Type contributor) => contributor.Assembly.GetName().Name!.Split('.')[^1].ToLowerInvariant() + ".";

    // ---- 差 ----

    private static (IReadOnlyList<SecurityDifference> Differences, IReadOnlyList<UnchangedItem> Unchanged) Compare(SecuritySnapshot? previous, Current current, SecurityHistory history)
    {
        var differences = new List<SecurityDifference>();
        var unchanged = new List<UnchangedItem>();
        void Add(string category, string? key, StaffChangeService.PersonView? staff, StaffChangeService.ValuesView? before, StaffChangeService.ValuesView? after, IEnumerable<SecurityDifference.Change> changes) =>
            differences.Add(new SecurityDifference(category, key, staff, before, after, null, null, [.. changes]));

        foreach (var key in current.RefusedKeys)
        {
            Add(DifferenceCategories.Invalid, key, null, null, null, []);
        }

        differences.AddRange(history.FindUnrecorded(current.Snapshot));

        // 兼務は、認めている間はいつも出す（1人で通る変更があることを、確かめるたびに思い出せるように）。
        var (policyBefore, policyAfter) = (previous?.SelfApproval, current.Snapshot.SelfApproval);
        if (policyAfter.Value || policyBefore != policyAfter)
        {
            Add(policyAfter.Value ? DifferenceCategories.SelfApproval : policyBefore is null ? DifferenceCategories.Added : DifferenceCategories.Changed, null, null,
                policyBefore is null ? null : Values(policyBefore), Values(policyAfter), history.PolicyChangesAfter(policyBefore?.Revision ?? 0));
        }
        else
        {
            unchanged.Add(new UnchangedItem(null, null, Values(policyAfter)));
        }

        var settingsBefore = previous?.Settings.ToDictionary(s => s.Key, StringComparer.Ordinal);
        foreach (var after in current.Snapshot.Settings)
        {
            var before = settingsBefore?.GetValueOrDefault(after.Key);
            if (after.Source != FailSafe && before is not null && Same(before, after))
            {
                unchanged.Add(new UnchangedItem(after.Key, null, Values(after)));
                continue;
            }

            Add(after.Source == FailSafe ? DifferenceCategories.Invalid : before is null ? DifferenceCategories.Added : DifferenceCategories.Changed, after.Key, null,
                before is null ? null : Values(before), Values(after),
                current.LastChanges.TryGetValue(after.Key, out var last) ? [history.ChangeOf(last)] : history.SettingChangesAfter(after.Key, before?.Revision ?? 0));
        }

        var keys = current.Snapshot.Settings.Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var before in (previous?.Settings ?? []).Where(s => !keys.Contains(s.Key)))
        {
            Add(DifferenceCategories.Removed, before.Key, null, Values(before), null, history.SettingChangesAfter(before.Key, before.Revision));
        }

        // 職員は消えない（無効にするだけ）ので、「使われなくなった」はない。
        var staffBefore = previous?.Staff.ToDictionary(s => s.Id);
        foreach (var after in current.Snapshot.Staff)
        {
            var (before, id) = (staffBefore?.GetValueOrDefault(after.Id), new StaffId(after.Id));
            if (before is not null && before.RolesRevision == after.RolesRevision && before.UsageRevision == after.UsageRevision && before.UsageStatus == after.UsageStatus && before.Roles.SequenceEqual(after.Roles))
            {
                unchanged.Add(new UnchangedItem(null, history.PersonOf(id), Values(after)));
                continue;
            }

            var category = previous is not null && ConcernsPhysician(before, after, history) ? DifferenceCategories.Physician : before is null ? DifferenceCategories.Added : DifferenceCategories.Changed;
            Add(category, null, history.PersonOf(id), before is null ? null : Values(before), Values(after), history.StaffChangesAfter(id, before?.RolesRevision ?? 0, before?.UsageRevision ?? 0));
        }

        return ([.. differences.Select((d, i) => (d, i)).OrderBy(x => Array.IndexOf(DifferenceCategories.Order, x.d.Category)).ThenBy(x => x.i).Select(x => x.d)], unchanged);
    }

    /// <summary>
    /// 値・出どころ・版番号のどれも同じか。値が同じでも、間に変えて戻していれば版番号が違うので差に出る（緩めてから戻す間に行われたことを見落とさない）。
    /// </summary>
    private static bool Same(SecuritySnapshot.Setting before, SecuritySnapshot.Setting after) =>
        before.Revision == after.Revision && before.Source == after.Source && before.Category == after.Category
        && (before.Value is { } b && after.Value is { } a ? JsonElement.DeepEquals(b, a) : before.Value is null && after.Value is null);

    /// <summary>医師の職種の付け外し（間に付けて外したものも含む）か、医師の利用状態が無効になった・無効から戻った。</summary>
    private static bool ConcernsPhysician(SecuritySnapshot.Person? before, SecuritySnapshot.Person after, SecurityHistory history)
    {
        var id = new StaffId(after.Id);
        static bool Physician(IEnumerable<string>? roles) => roles?.Contains(PhysicianName, StringComparer.Ordinal) == true;
        var roles = history.RoleChangesAfter(id, before?.RolesRevision ?? 0);
        if (Physician(before?.Roles) != Physician(after.Roles) || roles.Any(c => Physician(c.RolesBefore) != Physician(c.RolesAfter)))
        {
            return true;
        }

        return Physician(after.Roles)
            && ((before is not null && (before.UsageStatus == UsageStatuses.Disabled) != (after.UsageStatus == UsageStatuses.Disabled))
                || history.UsageChangesAfter(id, before?.UsageRevision ?? 0).Any(c => c.StatusBefore == UsageStatuses.Disabled || c.StatusAfter == UsageStatuses.Disabled));
    }

    private static StaffChangeService.ValuesView Values(SecuritySnapshot.Policy policy) => new(null, null, policy.Value, null);

    private static StaffChangeService.ValuesView Values(SecuritySnapshot.Setting setting) => new(null, null, null, setting.Value);

    private static StaffChangeService.ValuesView Values(SecuritySnapshot.Person person) => new(person.Roles, person.UsageStatus, null, null);
}
