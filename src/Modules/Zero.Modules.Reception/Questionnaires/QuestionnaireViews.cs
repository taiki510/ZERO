using Npgsql;
using Zero.Kernel.Identifiers;
using Zero.Modules.Access;

namespace Zero.Modules.Reception.Questionnaires;

/// <summary>
/// 問診の読みの応答を組み立てる（docs/specs/questionnaire-intake.md 5.7・7.2）。今の状態（今の入力・今の画像・未入力の標準の項目・診察との前後・確かめの状態）は
/// DB に持たず、ここで照会から決める。画面が自分で組み立てないのは、「未入力」を「なし」と見せる誤りと、診察の後の変更の見落としを、サーバーの試験で縛るため（6.9）。
/// </summary>
internal sealed class QuestionnaireViews(QuestionnaireStore store, IStaffDirectory staffDirectory)
{
    public static readonly string[] StandardKinds = ["chief_complaint", "onset", "current_medications", "allergies"];

    /// <summary>確かめた時点の値を返す標準の種類（7.2 の confirmedStandardAnswers。いつもこの順で2つ）。</summary>
    private static readonly string[] ConfirmedStandardKinds = ["allergies", "current_medications"];

    private readonly Dictionary<Guid, string> _names = [];

    /// <summary>職員の表示名を前もってまとめて引く（{staffId, displayName} の形にするため）。</summary>
    public async Task LoadNamesAsync(IEnumerable<Guid> staff, CancellationToken ct)
    {
        var missing = staff.Distinct().Where(s => !_names.ContainsKey(s)).Select(StaffId.From).ToList();
        if (missing.Count == 0)
        {
            return;
        }

        var names = await staffDirectory.GetDisplayNamesAsync(missing, ct);
        foreach (var id in missing)
        {
            _names[id.Value] = names.TryGetValue(id, out var name) ? name : "";
        }
    }

    public Dictionary<string, object?> Staff(Guid id) =>
        new() { ["staffId"] = id, ["displayName"] = _names.TryGetValue(id, out var name) ? name : "" };

    // ---- 行 ----

    internal sealed record ChangeRow(int Number, string Kind, Guid By, DateTimeOffset At, bool Transferred);

    internal sealed record VersionRow(Guid Id, int Number, int ChangeNumber, string? FreeText, Guid EnteredBy, DateTimeOffset EnteredAt, string? CorrectionReason);

    internal sealed record AnswerRow(Guid VersionId, Guid ItemId, string ItemKind, string ItemName, string? StandardKind, string? Presence, string? Text);

    internal sealed record ImageRow(
        Guid Id, int ChangeNumber, string Kind, string MediaType, int ByteSize, int Width, int Height, int Orientation, Guid AttachedBy, DateTimeOffset AttachedAt,
        bool Transferred, string? RemovalKind, string? RemovalReason, string? Disposition, Guid? RemovedBy, DateTimeOffset? RemovedAt, int? RemovalChange, bool TransferredOut);

    internal sealed record ConfirmationRow(Guid Id, Guid LinkId, int Through, string Profession, Guid By, DateTimeOffset At);

    public Task<List<ChangeRow>> ChangesAsync(Guid q, CancellationToken ct) =>
        store.RowsAsync(new NpgsqlCommand("""
            SELECT c.change_number, c.kind, c.changed_by, c.changed_at,
                   EXISTS (SELECT 1 FROM reception.questionnaire_image i WHERE i.tenant_id = c.tenant_id AND i.questionnaire_id = c.questionnaire_id
                           AND i.change_number = c.change_number AND i.transferred_from_image_id IS NOT NULL)
            FROM reception.questionnaire_change c WHERE c.questionnaire_id = @q ORDER BY c.change_number
            """), r => new ChangeRow(r.GetInt32(0), r.GetString(1), r.GetGuid(2), r.GetFieldValue<DateTimeOffset>(3), r.GetBoolean(4)), ct, ("q", q));

    public Task<List<VersionRow>> VersionsAsync(Guid q, CancellationToken ct) =>
        store.RowsAsync(new NpgsqlCommand("""
            SELECT id, version_number, change_number, free_text, entered_by, entered_at, correction_reason FROM reception.questionnaire_entry_version
            WHERE questionnaire_id = @q ORDER BY version_number
            """), r => new VersionRow(r.GetGuid(0), r.GetInt32(1), r.GetInt32(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetGuid(4), r.GetFieldValue<DateTimeOffset>(5),
                r.IsDBNull(6) ? null : r.GetString(6)), ct, ("q", q));

    public Task<List<AnswerRow>> AnswersAsync(Guid q, CancellationToken ct) =>
        store.RowsAsync(new NpgsqlCommand("""
            SELECT a.entry_version_id, a.item_id, a.item_kind, a.item_name, it.standard_kind, a.presence, a.text
            FROM reception.questionnaire_answer a
            JOIN reception.questionnaire_entry_version v ON v.tenant_id = a.tenant_id AND v.id = a.entry_version_id
            JOIN reception.questionnaire_item it ON it.tenant_id = a.tenant_id AND it.id = a.item_id
            WHERE v.questionnaire_id = @q ORDER BY it.display_order, it.code
            """), r => new AnswerRow(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), N(r, 4), N(r, 5), N(r, 6)), ct, ("q", q));

    public Task<List<ImageRow>> ImagesAsync(Guid q, CancellationToken ct) =>
        store.RowsAsync(new NpgsqlCommand("""
            SELECT i.id, i.change_number, i.kind, i.media_type, i.byte_size, i.width, i.height, i.orientation, i.attached_by, i.attached_at,
                   i.transferred_from_image_id IS NOT NULL, r.reason_kind, r.reason, r.disposition, r.removed_by, r.removed_at, r.change_number,
                   EXISTS (SELECT 1 FROM reception.questionnaire_image t WHERE t.tenant_id = i.tenant_id AND t.transferred_from_image_id = i.id)
            FROM reception.questionnaire_image i
            LEFT JOIN reception.questionnaire_image_removal r ON r.tenant_id = i.tenant_id AND r.image_id = i.id
            WHERE i.questionnaire_id = @q ORDER BY i.change_number
            """), ReadImage, ct, ("q", q));

    public static ImageRow ReadImage(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetInt32(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.GetInt16(7), r.GetGuid(8),
            r.GetFieldValue<DateTimeOffset>(9), r.GetBoolean(10), N(r, 11), N(r, 12), N(r, 13), r.IsDBNull(14) ? null : r.GetGuid(14),
            r.IsDBNull(15) ? null : r.GetFieldValue<DateTimeOffset>(15), r.IsDBNull(16) ? null : r.GetInt32(16), r.GetBoolean(17));

    public Task<List<ConfirmationRow>> ConfirmationsAsync(Guid q, CancellationToken ct) =>
        store.RowsAsync(new NpgsqlCommand("""
            SELECT id, link_id, confirmed_through_change_number, confirmed_profession, confirmed_by, confirmed_at FROM reception.questionnaire_confirmation
            WHERE questionnaire_id = @q ORDER BY confirmed_through_change_number, confirmed_at, id
            """), r => new ConfirmationRow(r.GetGuid(0), r.GetGuid(1), r.GetInt32(2), r.GetString(3), r.GetGuid(4), r.GetFieldValue<DateTimeOffset>(5)), ct, ("q", q));

    private static string? N(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    // ---- 組み立て ----

    public static string DisplayKind(ChangeRow c) => c.Kind == "image_attached" && c.Transferred ? "image_transferred" : c.Kind;

    public static List<string> Unanswered(IEnumerable<AnswerRow> answers)
    {
        var answered = answers.Select(a => a.StandardKind).Where(k => k is not null).ToHashSet(StringComparer.Ordinal);
        return StandardKinds.Where(k => !answered.Contains(k)).ToList();
    }

    public static List<Dictionary<string, object?>> AnswerJson(IEnumerable<AnswerRow> answers) =>
        answers.Select(a => new Dictionary<string, object?>
        {
            ["itemId"] = a.ItemId, ["itemName"] = a.ItemName, ["itemKind"] = a.ItemKind, ["standardKind"] = a.StandardKind, ["presence"] = a.Presence, ["text"] = a.Text,
        }).ToList();

    public static Dictionary<string, object?> ImageJson(ImageRow i, QuestionnaireViews views) => new()
    {
        ["imageId"] = i.Id, ["kind"] = i.Kind, ["mediaType"] = i.MediaType, ["byteSize"] = i.ByteSize, ["width"] = i.Width, ["height"] = i.Height,
        ["orientation"] = i.Orientation, ["attachedAt"] = i.AttachedAt, ["attachedBy"] = views.Staff(i.AttachedBy), ["transferredFromAnotherQuestionnaire"] = i.Transferred,
    };

    /// <summary>
    /// 読んだ変更の番号までの行だけを残す。READ COMMITTED では文ごとに見える行が違うので、番号を読んだ後に確定した変更が混ざると、
    /// 確かめていない新しい内容が「確認済み」で出うる（HZ-623。PR #933 のコード R1）。番号より後の行は、次の読み直しで番号と一緒に出る。
    /// 番号は、結び付け（結び付いていないこと）と同じ文で読んだものを渡す。その後に別の患者へ結び付け直されて書かれた版も、ここで落ちる。
    /// </summary>
    public static (List<ChangeRow> Changes, List<VersionRow> Versions, List<ImageRow> Images, List<ConfirmationRow> Confirmations) AsOf(
        int changeNumber, IEnumerable<ChangeRow> changes, IEnumerable<VersionRow> versions, IEnumerable<ImageRow> images, IEnumerable<ConfirmationRow> confirmations) =>
        (changes.Where(c => c.Number <= changeNumber).ToList(),
            versions.Where(v => v.ChangeNumber <= changeNumber).ToList(),
            images.Where(i => i.ChangeNumber <= changeNumber).Select(i => i.RemovalChange > changeNumber
                ? i with { RemovalKind = null, RemovalReason = null, Disposition = null, RemovedBy = null, RemovedAt = null, RemovalChange = null, TransferredOut = false }
                : i).ToList(),
            confirmations.Where(c => c.Through <= changeNumber).ToList());

    /// <summary>今の結び付けの問診の読み（7.2 の questionnaire）。</summary>
    public async Task<Dictionary<string, object?>> BuildAsync(LinkRow link, CancellationToken ct)
    {
        var q = link.QuestionnaireId;
        var changeNumber = link.LastChange; // 結び付けと同じ文で読んだ番号。ここで読み直さない（HZ-605・HZ-623）
        var changes = await ChangesAsync(q, ct);
        var versions = await VersionsAsync(q, ct);
        var answers = await AnswersAsync(q, ct);
        var images = await ImagesAsync(q, ct);
        var confirmations = (await ConfirmationsAsync(q, ct)).Where(c => c.LinkId == link.Id).ToList();
        (changes, versions, images, confirmations) = AsOf(changeNumber, changes, versions, images, confirmations);
        var latest = versions.LastOrDefault();
        var latestAnswers = latest is null ? [] : answers.Where(a => a.VersionId == latest.Id).ToList();

        // 診察との前後（5.7）：今の結び付けの後の変更のうち最後の時刻を、受付の最初の診察中・診察終了の遷移と比べる
        var last = changes.Where(c => c.Number >= link.ChangeNumber && c.Kind != "unlinked").MaxBy(c => c.Number)!;
        var transitions = await store.RowsAsync(new NpgsqlCommand("""
            SELECT min(changed_at) FILTER (WHERE to_status = 'in_examination'), min(changed_at) FILTER (WHERE to_status = 'examination_finished')
            FROM reception.encounter_status_change WHERE encounter_id = @e
            """), r => (Started: r.IsDBNull(0) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(0), Finished: r.IsDBNull(1) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(1)),
            ct, ("e", link.EncounterId));
        var (started, finished) = transitions.Single();
        var timing = finished is { } f && last.At > f ? "after-examination-finished" : started is { } s && last.At > s ? "after-examination-started" : "none";

        // 確かめ（5.7）：今の確かめ＝番号が最大、同じ番号なら時刻が最後、同じ時刻なら id の大きい行
        var current = confirmations.OrderBy(c => c.Through).ThenBy(c => c.At).ThenBy(c => c.Id).LastOrDefault();
        await LoadNamesAsync(
            [link.LinkedBy, .. versions.Select(v => v.EnteredBy), .. images.Select(i => i.AttachedBy), .. confirmations.Select(c => c.By)], ct);

        Dictionary<string, object?> confirmation;
        if (current is null)
        {
            confirmation = new()
            {
                ["state"] = "unconfirmed", ["confirmedAt"] = null, ["confirmedBy"] = null, ["confirmedProfession"] = null, ["confirmedThroughChangeNumber"] = null,
                ["confirmedEntryVersionNumber"] = null, ["confirmedEntryEnteredBy"] = null, ["confirmedByAlsoChanged"] = null, ["confirmedStandardAnswers"] = null,
            };
        }
        else
        {
            var previous = confirmations.Where(c => c.Through < current.Through).OrderBy(c => c.Through).ThenBy(c => c.At).ThenBy(c => c.Id).LastOrDefault();
            var from = previous?.Through ?? link.ChangeNumber;
            var confirmedVersion = versions.Where(v => v.ChangeNumber <= current.Through).MaxBy(v => v.Number);
            var alsoChanged = changes.Any(c => c.Number > from && c.Number <= current.Through && c.By == current.By
                && (c.Kind is "entry_saved" or "image_removed" || (c.Kind == "image_attached" && c.Transferred)));
            var confirmedAnswers = confirmedVersion is null ? [] : answers.Where(a => a.VersionId == confirmedVersion.Id).ToList();
            confirmation = new()
            {
                ["state"] = current.Through == changeNumber ? "confirmed" : "changed-after-confirmation",
                ["confirmedAt"] = current.At,
                ["confirmedBy"] = Staff(current.By),
                ["confirmedProfession"] = current.Profession,
                ["confirmedThroughChangeNumber"] = current.Through,
                ["confirmedEntryVersionNumber"] = confirmedVersion?.Number,
                ["confirmedEntryEnteredBy"] = confirmedVersion is null ? null : Staff(confirmedVersion.EnteredBy),
                ["confirmedByAlsoChanged"] = alsoChanged,
                ["confirmedStandardAnswers"] = ConfirmedStandardKinds.Select(kind =>
                {
                    var a = confirmedAnswers.FirstOrDefault(x => x.StandardKind == kind);
                    return new Dictionary<string, object?> { ["standardKind"] = kind, ["answered"] = a is not null, ["presence"] = a?.Presence, ["text"] = a?.Text };
                }).ToList(),
            };
        }

        return new Dictionary<string, object?>
        {
            ["questionnaireId"] = q,
            ["provenance"] = "patient-reported",
            ["changeNumber"] = changeNumber,
            ["linkNumber"] = link.LinkNumber,
            ["linkedAt"] = link.LinkedAt,
            ["linkedBy"] = Staff(link.LinkedBy),
            ["entry"] = latest is null ? null : new Dictionary<string, object?>
            {
                ["versionNumber"] = latest.Number, ["enteredAt"] = latest.EnteredAt, ["enteredBy"] = Staff(latest.EnteredBy), ["freeText"] = latest.FreeText,
                ["answers"] = AnswerJson(latestAnswers),
            },
            ["images"] = images.Where(i => i.RemovalKind is null).Select(i => ImageJson(i, this)).ToList(),
            ["removedImageCount"] = images.Count(i => i.RemovalKind is not null),
            ["misfiledImageCount"] = images.Count(i => i.RemovalKind == "wrong_patient"),
            ["unansweredStandardKinds"] = Unanswered(latestAnswers),
            ["changeTiming"] = timing,
            ["lastChangedAt"] = last.At,
            ["lastChangeKind"] = DisplayKind(last),
            ["confirmation"] = confirmation,
        };
    }
}
