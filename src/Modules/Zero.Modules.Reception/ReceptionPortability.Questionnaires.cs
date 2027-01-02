using System.Data;
using System.Security.Cryptography;
using Zero.ImageFiles;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Portability;
using Zero.Modules.Access;
using Zero.Modules.Reception.Questionnaires;

namespace Zero.Modules.Reception;

/// <summary>
/// 問診の書き出し・取り込み（#546、docs/specs/questionnaire-intake.md 11節、tenant-export.md 24節。形の版24）。
/// 11の表を NDJSON に、画像のバイト列を reception/questionnaire_image_content/ に1枚1ファイルで書く。questionnaire_state は書かず、変更の最大の番号から作り直す。
/// 取り込みは、何かを書く前に 11節の表の確かめを当て（画像の受け取りの確かめを含む）、変更の番号の順に入れる（DB のトリガーが結び付けの番号と確かめの時点を縛るため）。
/// 値は出さない（規則の符号と項目名だけ）。
/// </summary>
internal sealed partial class ReceptionPortableSection
{
    private const string ProfessionMismatchRule = "reception.questionnaire_profession_mismatch";

    private const int QuestionnaireSince = 24;
    private const int MaxImageBytes = 5 * 1024 * 1024;

    internal static readonly PortableItemType QuestionnaireItem = new("reception.questionnaire_item", "reception/questionnaire_item.ndjson",
        ["id", "code", "kind", "standardKind", "name", "displayOrder", "active", "revision"], QuestionnaireSince);

    internal static readonly PortableItemType QuestionnaireItemChange = new("reception.questionnaire_item_change", "reception/questionnaire_item_change.ndjson",
        ["id", "itemId", "kind", "name", "displayOrder", "active", "revision", "changedBy", "changedAt"], QuestionnaireSince);

    internal static readonly PortableItemType Questionnaire = new("reception.questionnaire", "reception/questionnaire.ndjson",
        ["id", "createdBy", "createdAt", "createRequestId"], QuestionnaireSince);

    internal static readonly PortableItemType QuestionnaireChange = new("reception.questionnaire_change", "reception/questionnaire_change.ndjson",
        ["questionnaireId", "changeNumber", "previousChangeNumber", "kind", "changedBy", "changedAt"], QuestionnaireSince);

    internal static readonly PortableItemType QuestionnaireLink = new("reception.questionnaire_link", "reception/questionnaire_link.ndjson",
        ["id", "questionnaireId", "linkNumber", "changeNumber", "encounterId", "patientId", "linkedBy", "linkedAt", "requestId"], QuestionnaireSince);

    internal static readonly PortableItemType QuestionnaireUnlink = new("reception.questionnaire_unlink", "reception/questionnaire_unlink.ndjson",
        ["id", "linkId", "questionnaireId", "encounterId", "patientId", "changeNumber", "reason", "disposition", "unlinkedBy", "unlinkedAt", "requestId"], QuestionnaireSince);

    internal static readonly PortableItemType QuestionnaireEntryVersion = new("reception.questionnaire_entry_version", "reception/questionnaire_entry_version.ndjson",
        ["id", "questionnaireId", "versionNumber", "previousVersionNumber", "changeNumber", "freeText", "correctionReason", "enteredBy", "enteredAt", "requestId"], QuestionnaireSince);

    internal static readonly PortableItemType QuestionnaireAnswer = new("reception.questionnaire_answer", "reception/questionnaire_answer.ndjson",
        ["id", "entryVersionId", "itemId", "itemKind", "itemName", "presence", "text"], QuestionnaireSince);

    internal static readonly PortableItemType QuestionnaireImage = new("reception.questionnaire_image", "reception/questionnaire_image.ndjson",
    [
        "id", "questionnaireId", "changeNumber", "kind", "mediaType", "byteSize", "width", "height", "orientation", "sha256", "originalSha256",
        "transferredFromImageId", "transferredFromReason", "attachedBy", "attachedAt", "requestId",
    ], QuestionnaireSince);

    internal static readonly PortableItemType QuestionnaireImageRemoval = new("reception.questionnaire_image_removal", "reception/questionnaire_image_removal.ndjson",
        ["id", "imageId", "questionnaireId", "imageSha256", "changeNumber", "reasonKind", "reason", "disposition", "removedBy", "removedAt", "requestId"], QuestionnaireSince);

    internal static readonly PortableItemType QuestionnaireConfirmation = new("reception.questionnaire_confirmation", "reception/questionnaire_confirmation.ndjson",
    [
        "id", "questionnaireId", "linkId", "encounterId", "patientId", "confirmedThroughChangeNumber", "confirmedProfession", "confirmedBy", "confirmedAt", "requestId",
    ], QuestionnaireSince);

    /// <summary>画像のバイト列（1枚1ファイル。名前は画像の ID）。</summary>
    internal static readonly PortableItemType QuestionnaireImageContent =
        PortableItemType.BlobFolder("reception.questionnaire_image_content", "reception/questionnaire_image_content/", QuestionnaireSince);

    private static readonly IReadOnlyList<PortableItemType> QuestionnaireItemTypes =
    [
        QuestionnaireItem, QuestionnaireItemChange, Questionnaire, QuestionnaireChange, QuestionnaireLink, QuestionnaireUnlink, QuestionnaireEntryVersion,
        QuestionnaireAnswer, QuestionnaireImage, QuestionnaireImageRemoval, QuestionnaireConfirmation, QuestionnaireImageContent,
    ];

    private async Task ExportQuestionnairesAsync(IPortableWriter writer, CancellationToken ct)
    {
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, QuestionnaireItem,
            "SELECT id, code, kind, standard_kind, name, display_order, active, revision FROM reception.questionnaire_item WHERE tenant_id = @tenant ORDER BY id", ct);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, QuestionnaireItemChange, """
            SELECT id, item_id, kind, name, display_order, active, revision, changed_by, changed_at
            FROM reception.questionnaire_item_change WHERE tenant_id = @tenant ORDER BY item_id, revision
            """, ct);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, Questionnaire,
            "SELECT id, created_by, created_at, create_request_id FROM reception.questionnaire WHERE tenant_id = @tenant ORDER BY id", ct);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, QuestionnaireChange, """
            SELECT questionnaire_id, change_number, previous_change_number, kind, changed_by, changed_at
            FROM reception.questionnaire_change WHERE tenant_id = @tenant ORDER BY questionnaire_id, change_number
            """, ct);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, QuestionnaireLink, """
            SELECT id, questionnaire_id, link_number, change_number, encounter_id, patient_id, linked_by, linked_at, request_id
            FROM reception.questionnaire_link WHERE tenant_id = @tenant ORDER BY questionnaire_id, link_number
            """, ct);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, QuestionnaireUnlink, """
            SELECT id, link_id, questionnaire_id, encounter_id, patient_id, change_number, reason, disposition, unlinked_by, unlinked_at, request_id
            FROM reception.questionnaire_unlink WHERE tenant_id = @tenant ORDER BY questionnaire_id, change_number
            """, ct);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, QuestionnaireEntryVersion, """
            SELECT id, questionnaire_id, version_number, previous_version_number, change_number, free_text, correction_reason, entered_by, entered_at, request_id
            FROM reception.questionnaire_entry_version WHERE tenant_id = @tenant ORDER BY questionnaire_id, version_number
            """, ct);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, QuestionnaireAnswer, """
            SELECT id, entry_version_id, item_id, item_kind, item_name, presence, text
            FROM reception.questionnaire_answer WHERE tenant_id = @tenant ORDER BY entry_version_id, item_id
            """, ct);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, QuestionnaireImage, """
            SELECT id, questionnaire_id, change_number, kind, media_type, byte_size, width, height, orientation, sha256, original_sha256,
                   transferred_from_image_id, transferred_from_reason, attached_by, attached_at, request_id
            FROM reception.questionnaire_image WHERE tenant_id = @tenant ORDER BY questionnaire_id, change_number
            """, ct);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, QuestionnaireImageRemoval, """
            SELECT id, image_id, questionnaire_id, image_sha256, change_number, reason_kind, reason, disposition, removed_by, removed_at, request_id
            FROM reception.questionnaire_image_removal WHERE tenant_id = @tenant ORDER BY questionnaire_id, change_number
            """, ct);
        await PortableSql.WriteAsync(unitOfWork, tenantContext, writer, QuestionnaireConfirmation, """
            SELECT id, questionnaire_id, link_id, encounter_id, patient_id, confirmed_through_change_number, confirmed_profession, confirmed_by, confirmed_at, request_id
            FROM reception.questionnaire_confirmation WHERE tenant_id = @tenant ORDER BY questionnaire_id, confirmed_at, id
            """, ct);

        // バイト列は1枚ずつ流して書く（全部を記憶に読まない）
        await using var command = PortableSql.Command(unitOfWork, tenantContext,
            "SELECT image_id, content FROM reception.questionnaire_image_content WHERE tenant_id = @tenant ORDER BY image_id");
        await using var rows = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, ct);
        while (await rows.ReadAsync(ct))
        {
            var id = rows.GetGuid(0);
            await using var content = rows.GetStream(1);
            await writer.WriteBlobAsync(QuestionnaireImageContent, id, content, ct);
        }
    }

    // ---- 取り込み ----

    private sealed record QImageIn(PortableRow Row, Guid Id, Guid Questionnaire, int Change, byte[] Sha256, Guid? TransferredFrom);

    private sealed record QRemovalIn(PortableRow Row, Guid Image, Guid Questionnaire, int Change, string ReasonKind);

    private async Task ImportQuestionnairesAsync(
        IPortableReader reader, Dictionary<EncounterId, (PortableRow Row, PatientId Patient, DateOnly ServiceDate, AppointmentId? Appointment)> encounters, CancellationToken ct)
    {
        var items = reader.Rows(QuestionnaireItem);
        var itemChanges = reader.Rows(QuestionnaireItemChange);
        var questionnaires = reader.Rows(Questionnaire);
        var changes = reader.Rows(QuestionnaireChange);
        var links = reader.Rows(QuestionnaireLink);
        var unlinks = reader.Rows(QuestionnaireUnlink);
        var versions = reader.Rows(QuestionnaireEntryVersion);
        var answers = reader.Rows(QuestionnaireAnswer);
        var images = reader.Rows(QuestionnaireImage);
        var removals = reader.Rows(QuestionnaireImageRemoval);
        var confirmations = reader.Rows(QuestionnaireConfirmation);
        var blobs = reader.Blobs(QuestionnaireImageContent);
        if (questionnaires.Count == 0 && items.Count == 0 && blobs.Count == 0 && changes.Count == 0)
        {
            return;
        }

        // ---- 書式（API の境界と同じ検査。DB の CHECK が長さしか見ない列にも当てる） ----
        foreach (var row in items)
        {
            RequireName(row, "name", 40);
        }

        foreach (var row in itemChanges)
        {
            RequireName(row, "name", 40);
        }

        foreach (var row in answers)
        {
            RequireName(row, "itemName", 40);
            if (row.NullableText("text") is { } text && (text.Length is < 1 or > 1000 || QuestionnaireBody.HasForbiddenControl(text)))
            {
                throw row.Violation("text", "value.invalid");
            }
        }

        foreach (var row in versions)
        {
            if (row.NullableText("freeText") is { } text && (text.Length is < 1 or > 4000 || QuestionnaireBody.HasForbiddenControl(text)))
            {
                throw row.Violation("freeText", "value.invalid");
            }
        }

        foreach (var row in versions.Where(r => r.NullableText("correctionReason") is { } reason && !QuestionnaireBody.IsReason(reason)))
        {
            throw row.Violation("correctionReason", "value.invalid");
        }

        foreach (var row in unlinks.Where(r => !QuestionnaireBody.IsReason(r.Text("reason"))))
        {
            throw row.Violation("reason", "value.invalid");
        }

        foreach (var row in removals.Where(r => r.NullableText("reason") is { } reason && !QuestionnaireBody.IsReason(reason)))
        {
            throw row.Violation("reason", "value.invalid");
        }

        // ---- 変更の番号：問診ごとに1から飛びなく続き、中身の行がちょうど1つ・種類が合う ----
        var questionnaireIds = questionnaires.Select(q => q.Uuid("id")).ToHashSet();
        var changeKinds = new Dictionary<(Guid Q, int N), (string Kind, PortableRow Row)>();
        foreach (var row in changes)
        {
            var q = row.Uuid("questionnaireId");
            if (!questionnaireIds.Contains(q) || !changeKinds.TryAdd((q, row.Number32("changeNumber")), (row.Text("kind"), row)))
            {
                throw row.Violation("changeNumber", "reception.questionnaire_change_chain_broken");
            }
        }

        foreach (var q in questionnaireIds)
        {
            var numbers = changeKinds.Keys.Where(k => k.Q == q).Select(k => k.N).Order().ToList();
            if (numbers.Count == 0 || numbers.Where((n, i) => n != i + 1).Any())
            {
                throw questionnaires.First(r => r.Uuid("id") == q).Violation("id", "reception.questionnaire_change_chain_broken");
            }
        }

        var contentOf = new Dictionary<(Guid Q, int N), PortableRow>();
        void Content(PortableRow row, string questionnaireField, string kind)
        {
            var key = (row.Uuid(questionnaireField), row.Number32("changeNumber"));
            if (!changeKinds.TryGetValue(key, out var change) || change.Kind != kind || !contentOf.TryAdd(key, row))
            {
                throw row.Violation("changeNumber", "reception.questionnaire_change_chain_broken");
            }
        }

        foreach (var row in links)
        {
            Content(row, "questionnaireId", "linked");
        }

        foreach (var row in unlinks)
        {
            Content(row, "questionnaireId", "unlinked");
        }

        foreach (var row in versions)
        {
            Content(row, "questionnaireId", "entry_saved");
        }

        foreach (var row in images)
        {
            Content(row, "questionnaireId", "image_attached");
        }

        foreach (var row in removals)
        {
            Content(row, "questionnaireId", "image_removed");
        }

        if (changeKinds.FirstOrDefault(c => !contentOf.ContainsKey(c.Key)) is { Value.Row: { } orphan })
        {
            throw orphan.Violation("changeNumber", "reception.questionnaire_change_chain_broken");
        }

        // ---- 結び付けの患者が受付の患者と同じ（11節。DB の複合の外部キーも拒むが、規則の符号と行の番号で先に拒む。tenant-export.md 20節・24節）。
        // 取消・確かめの受付と患者は、指す結び付けと同じ ----
        var linkRows = links.ToDictionary(l => l.Uuid("id"));
        foreach (var row in links)
        {
            if (!encounters.TryGetValue(row.Id<EncounterId>("encounterId"), out var encounter))
            {
                throw row.Violation("encounterId", "reference.missing");
            }

            if (encounter.Patient != row.Id<PatientId>("patientId"))
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }
        }

        foreach (var row in unlinks.Concat(confirmations))
        {
            if (!linkRows.TryGetValue(row.Uuid("linkId"), out var link) || link.Uuid("questionnaireId") != row.Uuid("questionnaireId"))
            {
                throw row.Violation("linkId", "reference.missing");
            }

            if (link.Uuid("encounterId") != row.Uuid("encounterId") || link.Uuid("patientId") != row.Uuid("patientId"))
            {
                throw row.Violation("patientId", "reference.patient_mismatch");
            }
        }

        // ---- 確かめ：取り消した結び付けを指していない（取消より前の番号）・結び付けより前の番号を指していない・問診の最後の変更の番号を超えない ----
        var unlinkOfLink = unlinks.ToDictionary(u => u.Uuid("linkId"));
        var lastChangeOf = changeKinds.Keys.GroupBy(k => k.Q).ToDictionary(g => g.Key, g => g.Max(k => k.N));
        foreach (var row in confirmations)
        {
            var through = row.Number32("confirmedThroughChangeNumber");
            var link = linkRows[row.Uuid("linkId")];
            if (through < link.Number32("changeNumber") || through > lastChangeOf[link.Uuid("questionnaireId")]
                || (unlinkOfLink.TryGetValue(link.Uuid("id"), out var unlink) && through >= unlink.Number32("changeNumber")))
            {
                throw row.Violation("confirmedThroughChangeNumber", "reception.questionnaire_confirmation_invalid");
            }
        }

        // ---- 画像：行ごとにちょうど1つのファイル、大きさと SHA-256、受け取りの確かめ（落とす区画がない）、移した画像 ----
        var blobOf = new Dictionary<Guid, PortableBlob>();
        foreach (var blob in blobs)
        {
            blobOf[blob.Id] = blob;
        }

        var imageRows = new Dictionary<Guid, QImageIn>();
        foreach (var row in images)
        {
            var id = row.Uuid("id");
            imageRows[id] = new QImageIn(row, id, row.Uuid("questionnaireId"), row.Number32("changeNumber"), row.Hex("sha256"), row.NullableUuid("transferredFromImageId"));
            var size = row.Number32("byteSize");
            if (!blobOf.TryGetValue(id, out var blob) || size is < 1 or > MaxImageBytes || blob.Size != size
                || !string.Equals(blob.Sha256, Convert.ToHexStringLower(row.Hex("sha256")), StringComparison.Ordinal))
            {
                throw row.Violation("sha256", "reception.questionnaire_image_mismatch");
            }

            var bytes = await reader.ReadBlobAsync(blob, ct);
            var inspected = ImageFileInspector.Inspect(bytes, ImageLimits.Default);
            var mediaType = row.Text("mediaType");
            if (inspected is not InspectedImage image || !image.SanitizedBytes.AsSpan().SequenceEqual(bytes)
                || (image.Format == ImageFormat.Jpeg ? "image/jpeg" : "image/png") != mediaType
                || image.Width != row.Number32("width") || image.Height != row.Number32("height") || image.Orientation != row.Number32("orientation"))
            {
                throw row.Violation("id", "reception.questionnaire_image_not_sanitized");
            }

            if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(row.Hex("sha256")))
            {
                throw row.Violation("sha256", "reception.questionnaire_image_mismatch");
            }
        }

        if (blobs.FirstOrDefault(b => !imageRows.ContainsKey(b.Id)) is { } stray)
        {
            throw new PortableImportException(stray.Path, null, null, "reception.questionnaire_image_mismatch");
        }

        var removalRows = removals.ToDictionary(r => r.Uuid("imageId"), r => new QRemovalIn(r, r.Uuid("imageId"), r.Uuid("questionnaireId"), r.Number32("changeNumber"), r.Text("reasonKind")));
        var transferredSources = new HashSet<Guid>();
        foreach (var image in imageRows.Values.Where(i => i.TransferredFrom is not null))
        {
            var row = image.Row;
            if (!removalRows.TryGetValue(image.TransferredFrom!.Value, out var removal) || removal.ReasonKind != "wrong_patient"
                || row.NullableText("transferredFromReason") != "wrong_patient" || !transferredSources.Add(removal.Image)
                || !imageRows.TryGetValue(removal.Image, out var source))
            {
                throw row.Violation("transferredFromImageId", "reception.questionnaire_image_transfer_invalid");
            }

            var s = source.Row;
            if (!image.Sha256.AsSpan().SequenceEqual(source.Sha256) || !row.Hex("originalSha256").AsSpan().SequenceEqual(s.Hex("originalSha256"))
                || row.Text("mediaType") != s.Text("mediaType") || row.Number32("byteSize") != s.Number32("byteSize") || row.Number32("width") != s.Number32("width")
                || row.Number32("height") != s.Number32("height") || row.Number32("orientation") != s.Number32("orientation"))
            {
                throw row.Violation("transferredFromImageId", "reception.questionnaire_image_transfer_invalid");
            }
        }

        // ---- 書いた職員の実在と時点の職種（questionnaire.import。項目の変更は settings.update）、確かめた職種 ----
        var staffUses = new List<(PortableRow Row, string Field, PortableStaffUse Use)>();
        void Uses(IEnumerable<PortableRow> rows, string by, string at, Operation operation)
        {
            foreach (var row in rows)
            {
                staffUses.Add((row, by, new PortableStaffUse(row.Id<StaffId>(by), new DateTimeOffset(row.Timestamp(at), TimeSpan.Zero), operation)));
            }
        }

        Uses(itemChanges, "changedBy", "changedAt", Operation.SettingsUpdate);
        Uses(questionnaires, "createdBy", "createdAt", Operation.QuestionnaireImport);
        Uses(changes, "changedBy", "changedAt", Operation.QuestionnaireImport);
        Uses(links, "linkedBy", "linkedAt", Operation.QuestionnaireImport);
        Uses(unlinks, "unlinkedBy", "unlinkedAt", Operation.QuestionnaireImport);
        Uses(versions, "enteredBy", "enteredAt", Operation.QuestionnaireImport);
        Uses(images, "attachedBy", "attachedAt", Operation.QuestionnaireImport);
        Uses(removals, "removedBy", "removedAt", Operation.QuestionnaireImport);
        Uses(confirmations, "confirmedBy", "confirmedAt", Operation.QuestionnaireImport);
        await staffCheck.RequireAllAsync(staffUses, ct);

        if (confirmations.Count > 0)
        {
            // 確かめた職種は、看護師 → 医事職員 → 医師の順に決まる。時計のずれの幅の中の職種の組を1つずつ見て、確かめる操作を許す組だけから決める
            // （tenant-import-retry.md 7.2節。絞らないと、管理者だけの組が最後の「医師」に落ちる）。
            var matches = await staffCheck.AnyRoleSetAsync([.. confirmations.Select(c => new PortableRoleSetUse(
                c.Id<StaffId>("confirmedBy"), new DateTimeOffset(c.Timestamp("confirmedAt"), TimeSpan.Zero), c.Source("confirmedProfession", ProfessionMismatchRule),
                set => set.Allows(Operation.QuestionnaireImport) && c.Text("confirmedProfession") == ProfessionOf(set)))], ct);
            for (var i = 0; i < confirmations.Count; i++)
            {
                if (!matches[i])
                {
                    throw confirmations[i].Violation("confirmedProfession", ProfessionMismatchRule);
                }
            }

            static string ProfessionOf(PortableRoleSet set) =>
                set.Allows(Operation.NursingRecordWrite) ? "nurse" : set.Allows(Operation.InsuranceRecord) ? "clerk" : "physician";
        }

        // ---- 入れる ----
        foreach (var row in items)
        {
            await Exec("""
                INSERT INTO reception.questionnaire_item (id, tenant_id, code, kind, standard_kind, name, display_order, active, revision)
                VALUES (@id, @tenant, @code, @kind, @standard, @name, @order, @active, @revision)
                """, ct, ("id", row.Uuid("id")), ("code", row.Text("code")), ("kind", row.Text("kind")), ("standard", row.NullableText("standardKind")),
                ("name", row.Text("name")), ("order", row.Number32("displayOrder")), ("active", row.Bool("active")), ("revision", row.Number32("revision")));
        }

        foreach (var row in itemChanges)
        {
            await Exec("""
                INSERT INTO reception.questionnaire_item_change (id, tenant_id, item_id, kind, name, display_order, active, revision, changed_by, changed_at)
                VALUES (@id, @tenant, @item, @kind, @name, @order, @active, @revision, @by, @at)
                """, ct, ("id", row.Uuid("id")), ("item", row.Uuid("itemId")), ("kind", row.Text("kind")), ("name", row.Text("name")),
                ("order", row.Number32("displayOrder")), ("active", row.Bool("active")), ("revision", row.Number32("revision")),
                ("by", row.Uuid("changedBy")), ("at", row.Timestamp("changedAt")));
        }

        foreach (var row in questionnaires)
        {
            await Exec("INSERT INTO reception.questionnaire (id, tenant_id, created_by, created_at, create_request_id) VALUES (@id, @tenant, @by, @at, @request)",
                ct, ("id", row.Uuid("id")), ("by", row.Uuid("createdBy")), ("at", row.Timestamp("createdAt")), ("request", row.Uuid("createRequestId")));
        }

        foreach (var row in changes.OrderBy(c => c.Uuid("questionnaireId")).ThenBy(c => c.Number32("changeNumber")))
        {
            await Exec("""
                INSERT INTO reception.questionnaire_change (tenant_id, questionnaire_id, change_number, previous_change_number, kind, changed_by, changed_at)
                VALUES (@tenant, @q, @n, @previous, @kind, @by, @at)
                """, ct, ("q", row.Uuid("questionnaireId")), ("n", row.Number32("changeNumber")), ("previous", row.NullableNumber("previousChangeNumber") is { } p ? (int)p : null),
                ("kind", row.Text("kind")), ("by", row.Uuid("changedBy")), ("at", row.Timestamp("changedAt")));
        }

        foreach (var q in questionnaireIds)
        {
            await Exec("INSERT INTO reception.questionnaire_state (tenant_id, questionnaire_id, last_change_number) VALUES (@tenant, @q, @n)",
                ct, ("q", q), ("n", changeKinds.Keys.Where(k => k.Q == q).Max(k => k.N)));
        }

        // 中身の行は、問診ごとに変更の番号の順に入れる。移した画像は、移す元の取り除きを入れた後に入れる（ほかの問診の番号を待つ）。
        // 確かめは、その結び付けの取消の前（取消のトリガーより先）に入れる。
        var confirmationsOfLink = confirmations.GroupBy(c => c.Uuid("linkId")).ToDictionary(g => g.Key, g => g.ToList());
        var insertedConfirmations = new HashSet<Guid>();
        var insertedRemovals = new HashSet<Guid>();
        var queues = questionnaireIds.Order().ToDictionary(q => q, q => new Queue<int>(changeKinds.Keys.Where(k => k.Q == q).Select(k => k.N).Order()));
        while (queues.Values.Any(queue => queue.Count > 0))
        {
            var progressed = false;
            foreach (var (q, queue) in queues)
            {
                while (queue.Count > 0)
                {
                    var row = contentOf[(q, queue.Peek())];
                    var kind = changeKinds[(q, queue.Peek())].Kind;
                    if (kind == "image_attached" && row.NullableUuid("transferredFromImageId") is { } source && !insertedRemovals.Contains(source))
                    {
                        break;
                    }

                    await InsertQuestionnaireContentAsync(reader, kind, row, answers, confirmationsOfLink, insertedConfirmations, blobOf, ct);
                    if (kind == "image_removed")
                    {
                        insertedRemovals.Add(row.Uuid("imageId"));
                    }

                    queue.Dequeue();
                    progressed = true;
                }
            }

            if (!progressed)
            {
                var blocked = queues.First(kv => kv.Value.Count > 0);
                throw contentOf[(blocked.Key, blocked.Value.Peek())].Violation("transferredFromImageId", "reception.questionnaire_image_transfer_invalid");
            }
        }

        foreach (var row in confirmations.Where(c => !insertedConfirmations.Contains(c.Uuid("id"))))
        {
            await InsertConfirmationAsync(row, ct);
        }

        // ---- 1つの受付に生きている問診が2つない、取り消した受付に生きている問診がない（入れた後に DB で数える） ----
        if (await ScalarAsync("""
                SELECT count(*) FROM (
                    SELECT l.encounter_id FROM reception.questionnaire_link l
                    WHERE l.tenant_id = @tenant AND NOT EXISTS (SELECT 1 FROM reception.questionnaire_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
                    GROUP BY l.encounter_id HAVING count(*) > 1) d
                """, ct) > 0)
        {
            throw new PortableImportException(QuestionnaireLink.Path, null, "encounterId", "reception.questionnaire_duplicate_live");
        }

        if (await ScalarAsync("""
                SELECT count(*) FROM reception.questionnaire_link l JOIN reception.encounter_state s ON s.tenant_id = l.tenant_id AND s.encounter_id = l.encounter_id
                WHERE l.tenant_id = @tenant AND s.status = 'cancelled'
                  AND NOT EXISTS (SELECT 1 FROM reception.questionnaire_unlink u WHERE u.tenant_id = l.tenant_id AND u.link_id = l.id)
                """, ct) > 0)
        {
            throw new PortableImportException(QuestionnaireLink.Path, null, "encounterId", "reception.questionnaire_on_cancelled_encounter");
        }
    }

    private async Task InsertQuestionnaireContentAsync(
        IPortableReader reader, string kind, PortableRow row, IReadOnlyList<PortableRow> answers, Dictionary<Guid, List<PortableRow>> confirmationsOfLink,
        HashSet<Guid> insertedConfirmations, Dictionary<Guid, PortableBlob> blobOf, CancellationToken ct)
    {
        switch (kind)
        {
            case "linked":
                await Exec("""
                    INSERT INTO reception.questionnaire_link (id, tenant_id, questionnaire_id, link_number, change_number, change_kind, encounter_id, patient_id, linked_by, linked_at, request_id)
                    VALUES (@id, @tenant, @q, @number, @n, 'linked', @encounter, @patient, @by, @at, @request)
                    """, ct, ("id", row.Uuid("id")), ("q", row.Uuid("questionnaireId")), ("number", row.Number32("linkNumber")), ("n", row.Number32("changeNumber")),
                    ("encounter", row.Uuid("encounterId")), ("patient", row.Uuid("patientId")), ("by", row.Uuid("linkedBy")), ("at", row.Timestamp("linkedAt")),
                    ("request", row.Uuid("requestId")));
                break;
            case "unlinked":
                foreach (var confirmation in confirmationsOfLink.GetValueOrDefault(row.Uuid("linkId"), []))
                {
                    await InsertConfirmationAsync(confirmation, ct);
                    insertedConfirmations.Add(confirmation.Uuid("id"));
                }

                await Exec("""
                    INSERT INTO reception.questionnaire_unlink (id, tenant_id, link_id, questionnaire_id, encounter_id, patient_id, change_number, change_kind, reason, disposition, unlinked_by, unlinked_at, request_id)
                    VALUES (@id, @tenant, @link, @q, @encounter, @patient, @n, 'unlinked', @reason, @disposition, @by, @at, @request)
                    """, ct, ("id", row.Uuid("id")), ("link", row.Uuid("linkId")), ("q", row.Uuid("questionnaireId")), ("encounter", row.Uuid("encounterId")),
                    ("patient", row.Uuid("patientId")), ("n", row.Number32("changeNumber")), ("reason", row.Text("reason")), ("disposition", row.Text("disposition")),
                    ("by", row.Uuid("unlinkedBy")), ("at", row.Timestamp("unlinkedAt")), ("request", row.Uuid("requestId")));
                break;
            case "entry_saved":
                await Exec("""
                    INSERT INTO reception.questionnaire_entry_version (id, tenant_id, questionnaire_id, version_number, previous_version_number, change_number, change_kind, free_text,
                        correction_reason, entered_by, entered_at, request_id)
                    VALUES (@id, @tenant, @q, @version, @previous, @n, 'entry_saved', @free, @reason, @by, @at, @request)
                    """, ct, ("id", row.Uuid("id")), ("q", row.Uuid("questionnaireId")), ("version", row.Number32("versionNumber")),
                    ("previous", row.NullableNumber("previousVersionNumber") is { } p ? (int)p : null), ("n", row.Number32("changeNumber")),
                    ("free", row.NullableText("freeText")), ("reason", row.NullableText("correctionReason")), ("by", row.Uuid("enteredBy")), ("at", row.Timestamp("enteredAt")), ("request", row.Uuid("requestId")));
                foreach (var answer in answers.Where(a => a.Uuid("entryVersionId") == row.Uuid("id")))
                {
                    await Exec("""
                        INSERT INTO reception.questionnaire_answer (id, tenant_id, entry_version_id, item_id, item_kind, item_name, presence, text)
                        VALUES (@id, @tenant, @version, @item, @kind, @name, @presence, @text)
                        """, ct, ("id", answer.Uuid("id")), ("version", answer.Uuid("entryVersionId")), ("item", answer.Uuid("itemId")), ("kind", answer.Text("itemKind")),
                        ("name", answer.Text("itemName")), ("presence", answer.NullableText("presence")), ("text", answer.NullableText("text")));
                }

                break;
            case "image_attached":
                var id = row.Uuid("id");
                await Exec("""
                    INSERT INTO reception.questionnaire_image (id, tenant_id, questionnaire_id, change_number, change_kind, kind, media_type, byte_size, width, height, orientation,
                        sha256, original_sha256, transferred_from_image_id, transferred_from_reason, attached_by, attached_at, request_id)
                    VALUES (@id, @tenant, @q, @n, 'image_attached', @kind, @media, @size, @width, @height, @orientation, @sha, @original, @from, @fromReason, @by, @at, @request)
                    """, ct, ("id", id), ("q", row.Uuid("questionnaireId")), ("n", row.Number32("changeNumber")), ("kind", row.Text("kind")), ("media", row.Text("mediaType")),
                    ("size", row.Number32("byteSize")), ("width", row.Number32("width")), ("height", row.Number32("height")), ("orientation", row.Number16("orientation")),
                    ("sha", row.Hex("sha256")), ("original", row.Hex("originalSha256")), ("from", row.NullableUuid("transferredFromImageId")),
                    ("fromReason", row.NullableText("transferredFromReason")), ("by", row.Uuid("attachedBy")), ("at", row.Timestamp("attachedAt")), ("request", row.Uuid("requestId")));
                await Exec("INSERT INTO reception.questionnaire_image_content (tenant_id, image_id, byte_size, sha256, content) VALUES (@tenant, @id, @size, @sha, @content)",
                    ct, ("id", id), ("size", row.Number32("byteSize")), ("sha", row.Hex("sha256")), ("content", await reader.ReadBlobAsync(blobOf[id], ct)));
                break;
            default: // image_removed
                await Exec("""
                    INSERT INTO reception.questionnaire_image_removal (id, tenant_id, image_id, questionnaire_id, image_sha256, change_number, change_kind, reason_kind, reason, disposition, removed_by, removed_at, request_id)
                    VALUES (@id, @tenant, @image, @q, @sha, @n, 'image_removed', @reasonKind, @reason, @disposition, @by, @at, @request)
                    """, ct, ("id", row.Uuid("id")), ("image", row.Uuid("imageId")), ("q", row.Uuid("questionnaireId")), ("sha", row.Hex("imageSha256")),
                    ("n", row.Number32("changeNumber")), ("reasonKind", row.Text("reasonKind")), ("reason", row.NullableText("reason")),
                    ("disposition", row.NullableText("disposition")), ("by", row.Uuid("removedBy")), ("at", row.Timestamp("removedAt")), ("request", row.Uuid("requestId")));
                break;
        }
    }

    private Task InsertConfirmationAsync(PortableRow row, CancellationToken ct) =>
        Exec("""
            INSERT INTO reception.questionnaire_confirmation (id, tenant_id, questionnaire_id, link_id, encounter_id, patient_id, confirmed_through_change_number,
                confirmed_profession, confirmed_by, confirmed_at, request_id)
            VALUES (@id, @tenant, @q, @link, @encounter, @patient, @through, @profession, @by, @at, @request)
            """, ct, ("id", row.Uuid("id")), ("q", row.Uuid("questionnaireId")), ("link", row.Uuid("linkId")), ("encounter", row.Uuid("encounterId")),
            ("patient", row.Uuid("patientId")), ("through", row.Number32("confirmedThroughChangeNumber")), ("profession", row.Text("confirmedProfession")),
            ("by", row.Uuid("confirmedBy")), ("at", row.Timestamp("confirmedAt")), ("request", row.Uuid("requestId")));

    private static void RequireName(PortableRow row, string field, int max)
    {
        var text = row.Text(field);
        if (text.Length < 1 || text.Length > max || text.Any(char.IsControl))
        {
            throw row.Violation(field, "value.invalid");
        }
    }

    // CA2100：呼び出し元は、このファイルの中の固定の SQL（符号の定数を埋めたもの）だけ
    private async Task<long> ScalarAsync(string sql, CancellationToken ct)
    {
        await using var command = PortableSql.Command(unitOfWork, tenantContext, sql);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
    }
}
