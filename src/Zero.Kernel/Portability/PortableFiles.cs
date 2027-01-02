using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Zero.Kernel.Portability;

/// <summary>書いたファイル1つの目録の項目（5.2節の files）。</summary>
public sealed record PortableFileEntry(string Path, string ItemType, long Count, string Sha256);

/// <summary>
/// 書き出しのフォルダに、項目の種類ごとの NDJSON を書く（docs/specs/tenant-export.md 3.2節の決まりの共通部品）。
/// 同じ値からは同じバイト列が出る（書き出し直しての比較に使う。7.1節の (3)）。ファイルは所有者だけが読み書きできる権限で作る（3.1節）。
/// </summary>
public sealed class PortableFolderWriter : IPortableWriter
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly string _folder;
    private readonly List<PortableFileEntry> _files = [];
    private readonly Dictionary<string, JsonNode> _manifest = new(StringComparer.Ordinal);

    public PortableFolderWriter(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        _folder = folder;
    }

    public IReadOnlyList<PortableFileEntry> Files => _files;

    public IReadOnlyDictionary<string, JsonNode> ManifestEntries => _manifest;

    public void SetManifestEntry(string name, JsonNode value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _manifest[name] = value ?? throw new ArgumentNullException(nameof(value));
    }

    public async Task WriteAsync(PortableItemType itemType, DbDataReader rows, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(itemType);
        ArgumentNullException.ThrowIfNull(rows);
        if (_files.Any(f => f.ItemType == itemType.Name))
        {
            throw new InvalidOperationException($"項目の種類 {itemType.Name} はすでに書きました。");
        }

        if (rows.FieldCount != itemType.Fields.Count)
        {
            throw new InvalidOperationException($"項目の種類 {itemType.Name} の照会の列の数が、項目の数と合いません。");
        }

        var path = System.IO.Path.Combine(_folder, itemType.Path.Replace('/', System.IO.Path.DirectorySeparatorChar));
        CreateOwnerOnlyDirectory(System.IO.Path.GetDirectoryName(path)!);
        long count = 0;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var stream = CreateOwnerOnlyFile(path))
        {
            var line = new StringBuilder();
            while (await rows.ReadAsync(cancellationToken))
            {
                line.Clear();
                line.Append('{');
                for (var i = 0; i < itemType.Fields.Count; i++)
                {
                    if (i > 0)
                    {
                        line.Append(',');
                    }

                    PortableJson.AppendString(line, itemType.Fields[i]);
                    line.Append(':');
                    AppendValue(line, rows, i);
                }

                line.Append("}\n");
                var bytes = Utf8.GetBytes(line.ToString());
                sha.AppendData(bytes);
                await stream.WriteAsync(bytes, cancellationToken);
                count++;
            }
        }

        _files.Add(new PortableFileEntry(itemType.Path, itemType.Name, count, Convert.ToHexStringLower(sha.GetHashAndReset())));
    }

    public async Task WriteBlobAsync(PortableItemType itemType, Guid id, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(itemType);
        ArgumentNullException.ThrowIfNull(content);
        if (!itemType.Blob)
        {
            throw new InvalidOperationException($"項目の種類 {itemType.Name} はバイト列の種類ではありません。");
        }

        var relative = itemType.Path + id.ToString("D", CultureInfo.InvariantCulture);
        if (_files.Any(f => f.Path == relative))
        {
            throw new InvalidOperationException($"項目の種類 {itemType.Name} の同じ件をすでに書きました。");
        }

        var path = System.IO.Path.Combine(_folder, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
        CreateOwnerOnlyDirectory(System.IO.Path.GetDirectoryName(path)!);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long size = 0;
        var buffer = new byte[81920];
        await using (var stream = CreateOwnerOnlyFile(path))
        {
            int read;
            while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
            {
                sha.AppendData(buffer, 0, read);
                await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                size += read;
            }
        }

        _files.Add(new PortableFileEntry(relative, itemType.Name, size, Convert.ToHexStringLower(sha.GetHashAndReset())));
    }

    /// <summary>目録を書く（最後に書く。6.1節の3）。</summary>
    public async Task WriteManifestAsync(JsonObject manifest, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var options = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true, NewLine = "\n" };
        var bytes = Utf8.GetBytes(manifest.ToJsonString(options) + "\n");
        await using var stream = CreateOwnerOnlyFile(System.IO.Path.Combine(_folder, "manifest.json"));
        await stream.WriteAsync(bytes, cancellationToken);
    }

    /// <summary>所有者だけが読み書きできるフォルダ（0700）を作る。</summary>
    public static void CreateOwnerOnlyDirectory(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }

        Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); // umask に左右されない
    }

    private static FileStream CreateOwnerOnlyFile(string path)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(path, options);
    }

    private static void AppendValue(StringBuilder line, DbDataReader rows, int ordinal)
    {
        if (rows.IsDBNull(ordinal))
        {
            line.Append("null");
            return;
        }

        switch (rows.GetDataTypeName(ordinal))
        {
            case "uuid":
                PortableJson.AppendString(line, rows.GetFieldValue<Guid>(ordinal).ToString("D"));
                break;
            case "text":
            case "character varying":
                PortableJson.AppendString(line, rows.GetString(ordinal));
                break;
            case "timestamp with time zone":
                PortableJson.AppendString(line, PortableJson.Timestamp(rows.GetFieldValue<DateTime>(ordinal)));
                break;
            case "date":
                PortableJson.AppendString(line, rows.GetFieldValue<DateOnly>(ordinal).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                break;
            case "smallint":
            case "integer":
            case "bigint":
                line.Append(Convert.ToInt64(rows.GetValue(ordinal), CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                break;
            case "boolean":
                line.Append(rows.GetBoolean(ordinal) ? "true" : "false");
                break;
            case "text[]":
                line.Append('[');
                var items = rows.GetFieldValue<string[]>(ordinal);
                for (var i = 0; i < items.Length; i++)
                {
                    if (i > 0)
                    {
                        line.Append(',');
                    }

                    PortableJson.AppendString(line, items[i]);
                }

                line.Append(']');
                break;
            case "smallint[]":
            case "integer[]":
                // 整数の配列（例：処方の確定の acknowledged_note_lines。tenant-export.md 15.4）。保存の順のまま書く。
                line.Append('[');
                var numbers = (Array)rows.GetValue(ordinal);
                for (var i = 0; i < numbers.Length; i++)
                {
                    if (i > 0)
                    {
                        line.Append(',');
                    }

                    line.Append(Convert.ToInt64(numbers.GetValue(i), CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                }

                line.Append(']');
                break;
            case "bytea":
                PortableJson.AppendString(line, Convert.ToHexStringLower(rows.GetFieldValue<byte[]>(ordinal)));
                break;
            case "inet":
                PortableJson.AppendString(line, rows.GetFieldValue<IPAddress>(ordinal).ToString());
                break;
            default:
                throw new InvalidOperationException($"書き出しの形に決まりのない型の列です：{rows.GetDataTypeName(ordinal)}");
        }
    }
}

/// <summary>3.2節の決まりの値の書き方。</summary>
public static class PortableJson
{
    /// <summary>UTC の RFC 3339、秒の小数は6桁。</summary>
    public static string Timestamp(DateTime value) =>
        (value.Kind == DateTimeKind.Utc ? value : value.ToUniversalTime()).ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    /// <summary>UTC の RFC 3339、秒の小数は6桁。</summary>
    public static string Timestamp(DateTimeOffset value) => Timestamp(value.UtcDateTime);

    /// <summary>
    /// JSON の文字列。日本語などは \uXXXX に置き換えずにそのまま書き、制御文字と <c>"</c> <c>\</c> だけを JSON の決まりどおりに逃がす（3.2節）。
    /// </summary>
    public static void AppendString(StringBuilder builder, string value)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(value);
        builder.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                case '\t':
                    builder.Append("\\t");
                    break;
                case '\b':
                    builder.Append("\\b");
                    break;
                case '\f':
                    builder.Append("\\f");
                    break;
                default:
                    if (c < 0x20)
                    {
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        builder.Append('"');
    }
}

/// <summary>
/// 書き出したフォルダを読む（6.2節の1）。目録の形・版・ファイルの一覧・件数・ハッシュ値と、各行の項目の名前（5.4節）を、何かを書く前に確かめる。
/// 反していれば <see cref="PortableImportException"/>（値は出さない）。
/// </summary>
public sealed class PortableFolderReader : IPortableReader
{
    public const string Format = "zero.tenant-export";

    /// <summary>
    /// 書き出しが書く今の形の版（5.4節）。2：予約の表を足した（#345、docs/specs/appointments.md 5.3節）。
    /// 3：受付に予約への結び付き appointmentId を足した（#368、appointments.md 5.3節）。
    /// 4：会計連携の台帳（billing_link/*.ndjson）を足した（#433、tenant-export.md 14節）。
    /// 5：会計連携の自動の処理の行と主体の種類、受付の遷移の主体の種類を足した（#434、docs/specs/billing-automation.md 15.3）。
    /// 6：会計連携の送った病名の明細（billing_link/submission_disease_item.ndjson）を足した（#467、docs/specs/billing-medical-data.md 4.3）。
    /// 7：処方の6つの表（orders/prescription*.ndjson）とマスタの版の参照（orders/master_reference.ndjson）を足した（#447、tenant-export.md 15.6）。
    /// 8：会計連携の会計の結果の照会と会計済みの4つの表（billing_link/settlement_*.ndjson）を足した（#542、billing-link-m3.md 14.11）。
    /// 9：病名の4つの表（orders/disease*.ndjson）を足した（#554、tenant-export.md 16.6）。
    /// 10：予診と測定の項目の6つの表（records/measurement_item*.ndjson・records/preinterview*.ndjson）を足した（#531、preinterview.md 14節、tenant-export.md 18節）。
    /// 11：診療支援層の保存先の8つの表（care/*.ndjson）を足した（#560、tenant-export.md 17.6。care.setting は変更の記録から作り直す）。
    /// 12：処方の取消（orders/prescription_cancellation.ndjson）と、訂正の下書き・版の列を足した（#540、prescriptions.md 15.10）。
    /// 13：保険の4表（patients/insurance*.ndjson）と、それを指す組合せ番号の対応の3表（billing_link/insurance_combination_*.ndjson）を足した（#612、tenant-export.md 19.4）。
    /// 14：受付の保険の選択・選択の中身・受付の資格確認（reception/encounter_insurance_selection*.ndjson・reception/encounter_eligibility_check.ndjson）を足した（#530、reception-insurance.md 8節）。
    /// 15：記録の追記の3列（records/clinical_record.ndjson の addendumOfRecordId・addendumOfVersionId・addendumOfVersionNumber）を足した（#548、record-addenda.md 10節）。
    /// 16：検査の指示・検査のセット・検査結果の15の表（orders/lab_*.ndjson）と、栄養指導の依頼の5表（orders/nutrition_request*.ndjson）を足した（#733、tenant-export.md 20.6・20.11）。
    /// 17：病名の取消（orders/disease_cancellation.ndjson）を足した（#470、diseases.md 15.9）。
    /// 18：検査結果の訂正・医師の確認・既読・拒んだ訂正の6つの表（orders/lab_report_correction.ndjson など）と、値の行の correctionId・取り込みの行の
    /// correctedReportCount を足した（#534、lab-results-review.md 12節、tenant-export.md 20.12）。
    /// 19：次回の目安と版（orders/next_visit_guide.ndjson・orders/next_visit_guide_version.ndjson）を足した（#539、next-visit-guide.md 5.5、tenant-export.md 21節）。
    /// 20：医療機関の届け出た情報の版（access/facility_profile_version.ndjson）を足した（#910、prescription-slips.md 13節、tenant-export.md 22節）。
    /// 21：受付の遷移の requestId（手での戻しの二重送信の鍵）と、受付の設定の変更の記録（reception/setting_change.ndjson）を足した
    /// （#545、reception-list-remaining.md 10節）。
    /// 22：栄養指導の記録（records/clinical_record.ndjson の nutritionRequestId・nutritionRequestedBy、record_draft・record_version の guidanceMinutes・guidanceForm、
    /// records/nutrition_record_read.ndjson・records/nutrition_record_void_ack.ndjson・orders/nutrition_request_cancellation_ack.ndjson）を足した
    /// （#538、nutrition-records.md 10節、tenant-export.md 23節。はじめ版21で作ったが、#545 が先に版21を使ったので、その次）。
    /// 23：処方の行の投与総量（orders/prescription_line.ndjson の totalAmount・totalUnit・totalUnitDecimals）を足した（#911、prescription-slips.md 13節）。
    /// 24：問診の11の表（reception/questionnaire*.ndjson）と、画像のバイト列（reception/questionnaire_image_content/ の1枚1ファイル。目録の files に
    /// 1枚ごとの行）を足した（#546、questionnaire-intake.md 11節、tenant-export.md 24節。はじめ版22で作ったが、#538 が版22、#911 が版23を先に使ったので、その次）。
    /// 25：会計連携の送った検査・栄養指導の明細（billing_link/submission_lab_item.ndjson・submission_nutrition_item.ndjson）と、送信の labItemCount・
    /// nutritionItemCount、「直した」の記録の labOrderVersions・nutritionRecordVersions を足した（#543、billing-medical-data.md 12.10、tenant-export.md 25節。
    /// はじめ版23で作ったが、#911 が版23、#546 が版24を先に使ったので、その次）。
    /// 26：検査結果への対応の7つの表（orders/lab_followup_kind.ndjson・lab_followup.ndjson・lab_followup_action.ndjson・lab_followup_withdrawal.ndjson・
    /// lab_followup_correction_ack.ndjson・lab_followup_unlink_ack.ndjson・lab_followup_blocked_ack.ndjson）を足した（#949、lab-result-followups.md 12節、
    /// tenant-export.md 26節）。
    /// 27：処方箋の発行・交付・始末・出さないの記録（orders/prescription_slip*.ndjson の4つ）を足した（#541、prescription-slips.md 13節、tenant-export.md 27節）。
    /// 28：記録のひな形の3つの表（records/record_template*.ndjson）を足した（#547、record-templates.md 9節、tenant-export.md 28節）。
    /// 29：O欄への引用（records/record_draft_quotation.ndjson・records/record_version_quotation.ndjson）を足した（#535、record-quotations.md 9節、tenant-export.md 29節）。
    /// 30：検査漏れの列（care/extraction_run.ndjson の lab* の5つ、care/task.ndjson の labUncoveredCount・labReasonsResolved、care/enrollment.ndjson の
    /// stillMatchingClosedLabTaskId）を足し、care/task.ndjson の factFingerprint を NULL 可にした（#562、missed-lab-follow-up.md 6.1、tenant-export.md 17.13）。
    /// 31：患者の背景の5つの表（patients/background_entry.ndjson・allergy_entry_version.ndjson・medical_history_entry_version.ndjson・
    /// outside_medication_entry_version.ndjson・background_section_event.ndjson）を足した（#609、tenant-export.md 30節）。
    /// 32：台帳の登録の確かめの結び付け（care/enrollment.ndjson の confirmedLookupId、care/source_patient_lookup.ndjson の sameKanaCount・sameBirthDateCount・
    /// sameKanaAndBirthDateCount）と、主担当の履歴（care/enrollment_primary_staff_change.ndjson）を足した（#557、care-enrollment.md 8.4、tenant-export.md 17.14）。
    /// 33：次回の目安による抽出の列（care/extraction_run.ndjson の nextVisitOverdueDays、care/task.ndjson の visitOrBookingFound）と、care/task_trigger.ndjson の
    /// 条件 next_visit_unbooked・基準 next_visit_guide を足した（#561、next-visit-follow-up.md 6.2、tenant-export.md 17.15）。
    /// 34：文書の17の表（documents/ の様式5つと文書12）を足した（#550、documents.md 11節、tenant-export.md 31節）。
    /// 35：文書の印刷・交付・渡し方・設定の変更の記録（documents/document_print.ndjson・document_handover.ndjson・handover_method.ndjson・setting_change.ndjson）を足した
    /// （#550 の C、documents.md 11節、tenant-export.md 31節）。
    /// 36：利用者の利用状態と版番号（access/user.ndjson の usageStatus・usageRevision・credentialRevision・lastLoginAt）と、利用状態の変更の履歴
    /// （access/user_usage_change.ndjson）を足した（#84、staff-administration.md 14節、tenant-export.md 32節）。
    /// 37：記録の版の印刷の2つの表（records/record_version_print.ndjson・records/record_version_print_lab_link.ndjson）を足した（#550 の D、documents.md 7.4.4、
    /// tenant-export.md 33節）。
    /// 38：権限の変更の申請と決定（access/staff_change_request.ndjson・staff_change_decision.ndjson）と、職員の職種の版番号 rolesRevision、職種の変更の履歴の
    /// changeRequestId・approvedBy・approvalKind を足した（#84 の実装B、staff-administration.md 14節、tenant-export.md 34節）。
    /// 39：職員を登録した人（access/staff.ndjson の registeredBy）を足した（#84 の実装C、staff-administration.md 14節、tenant-export.md 35節）。
    /// 40：診療科の版番号（reception/department.ndjson の revision）と、診療科の変更の記録（reception/department_change.ndjson）を足した（#1635）。
    /// 41：検査の依頼番号と連番（orders/lab_order_number.ndjson・lab_order_number_counter.ndjson）を足した（#1629、specimen-collection.md 8節、tenant-export.md 37節）。
    /// </summary>
    public const int CurrentVersion = 41;

    /// <summary>読める形の版の一覧（5.4節）。古い版は、その版の後に足した項目の種類を0件として読む（<see cref="PortableItemType.SinceFormatVersion"/>）。</summary>
    public static readonly IReadOnlyList<int> ReadableVersions = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41];

    private const string ManifestPath = "manifest.json";
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly Dictionary<string, IReadOnlyList<PortableRow>> _rows;
    private readonly Dictionary<string, IReadOnlyList<PortableBlob>> _blobs;
    private readonly JsonObject _manifest;
    private readonly string _folder;

    private PortableFolderReader(string folder, JsonObject manifest, string manifestSha256, Dictionary<string, IReadOnlyList<PortableRow>> rows, Dictionary<string, IReadOnlyList<PortableBlob>> blobs)
    {
        _folder = folder;
        _manifest = manifest;
        ManifestSha256 = manifestSha256;
        _rows = rows;
        _blobs = blobs;
    }

    public JsonObject Manifest => _manifest;

    /// <summary>
    /// 目録のファイルの SHA-256（小文字の16進64桁）。目録はほかの全部のファイルのハッシュ値を持つので、どれか1つでも違えば変わる
    /// （取り込みの記録 tenancy.import_event。docs/specs/tenant-import-retry.md 6.1節）。
    /// </summary>
    public string ManifestSha256 { get; }

    public IReadOnlyList<PortableRow> Rows(PortableItemType itemType)
    {
        ArgumentNullException.ThrowIfNull(itemType);
        return _rows.TryGetValue(itemType.Name, out var rows) ? rows : throw new InvalidOperationException($"項目の種類 {itemType.Name} を読んでいません。");
    }

    public JsonNode? ManifestEntry(string name) => _manifest[name];

    /// <summary>フォルダを読み、確かめる。<paramref name="itemTypes"/> は、取り込める項目の種類のすべて（版1の定義）。</summary>
    public static async Task<PortableFolderReader> OpenAsync(string folder, IReadOnlyList<PortableItemType> itemTypes, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        ArgumentNullException.ThrowIfNull(itemTypes);
        var manifestFile = System.IO.Path.Combine(folder, ManifestPath);
        if (!File.Exists(manifestFile))
        {
            throw new PortableImportException(ManifestPath, null, null, "manifest.missing");
        }

        JsonObject manifest;
        var manifestBytes = await File.ReadAllBytesAsync(manifestFile, cancellationToken);
        try
        {
            manifest = JsonNode.Parse(StrictUtf8.GetString(manifestBytes))?.AsObject()
                       ?? throw new PortableImportException(ManifestPath, null, null, "manifest.not_object");
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or DecoderFallbackException)
        {
            throw new PortableImportException(ManifestPath, null, null, "manifest.not_json");
        }

        if (ManifestText(manifest, "format") != Format)
        {
            throw new PortableImportException(ManifestPath, null, "format", "manifest.unknown_format");
        }

        if (manifest["formatVersion"] is not JsonValue version || !version.TryGetValue<int>(out var formatVersion) || !ReadableVersions.Contains(formatVersion))
        {
            throw new PortableImportException(ManifestPath, null, "formatVersion", "manifest.unreadable_version");
        }

        if (manifest["tenant"] is not JsonObject)
        {
            throw new PortableImportException(ManifestPath, null, "tenant", "manifest.tenant_not_single");
        }

        if (manifest["files"] is not JsonArray files)
        {
            throw new PortableImportException(ManifestPath, null, "files", "manifest.files_missing");
        }

        // 目録の files と、知っている項目の種類（その版にあるもの）と、フォルダの中のファイルが、ちょうど同じであること（5.4節）。
        var expected = itemTypes.Where(t => t.SinceFormatVersion <= formatVersion).ToDictionary(t => t.Name, StringComparer.Ordinal);
        var listed = new Dictionary<string, (PortableItemType Type, long Count, string Sha256)>(StringComparer.Ordinal);
        var blobs = new Dictionary<string, List<PortableBlob>>(StringComparer.Ordinal);
        var blobPaths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (file is not JsonObject entry)
            {
                throw new PortableImportException(ManifestPath, null, "files", "manifest.file_entry_invalid");
            }

            var itemType = ManifestText(entry, "itemType");
            var path = ManifestText(entry, "path");
            if (itemType is null || !expected.TryGetValue(itemType, out var type))
            {
                throw new PortableImportException(ManifestPath, null, "files", "manifest.unknown_item_type");
            }

            if (entry["count"] is not JsonValue countValue || !countValue.TryGetValue<long>(out var count) || count < 0
                || ManifestText(entry, "sha256") is not { Length: 64 } sha256)
            {
                throw new PortableImportException(ManifestPath, null, "files", "manifest.file_entry_invalid");
            }

            if (type.Blob)
            {
                // 名前は小文字の UUID だけ（フォルダの外を指す名前・別の書き方の UUID を拒む）
                var name = path is not null && path.StartsWith(type.Path, StringComparison.Ordinal) ? path[type.Path.Length..] : null;
                if (name is null || !Guid.TryParseExact(name, "D", out var id) || id.ToString("D", CultureInfo.InvariantCulture) != name || !blobPaths.Add(path!))
                {
                    throw new PortableImportException(ManifestPath, null, "files", "manifest.file_path_mismatch");
                }

                if (!blobs.TryGetValue(type.Name, out var list))
                {
                    blobs[type.Name] = list = [];
                }

                list.Add(new PortableBlob(type.Name, path!, id, count, sha256));
                continue;
            }

            if (path != type.Path || listed.ContainsKey(itemType))
            {
                throw new PortableImportException(ManifestPath, null, "files", "manifest.file_path_mismatch");
            }

            listed[itemType] = (type, count, sha256);
        }

        if (expected.Values.Where(t => !t.Blob).Select(t => t.Name).FirstOrDefault(k => !listed.ContainsKey(k)) is { } missingType)
        {
            throw new PortableImportException(expected[missingType].Path, null, null, "manifest.item_type_missing");
        }

        var onDisk = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(f => System.IO.Path.GetRelativePath(folder, f).Replace('\\', '/'))
            .Where(p => p != ManifestPath)
            .ToHashSet(StringComparer.Ordinal);
        var allListed = listed.Values.Select(l => l.Type.Path).Concat(blobPaths).ToHashSet(StringComparer.Ordinal);
        if (onDisk.Count != allListed.Count || allListed.Any(p => !onDisk.Contains(p)))
        {
            var unexpected = onDisk.FirstOrDefault(p => !allListed.Contains(p));
            var absent = allListed.FirstOrDefault(p => !onDisk.Contains(p));
            throw unexpected is not null
                ? new PortableImportException("-", null, null, "folder.file_not_in_manifest")
                : new PortableImportException(absent ?? "-", null, null, "folder.file_missing");
        }

        var rows = new Dictionary<string, IReadOnlyList<PortableRow>>(StringComparer.Ordinal);
        foreach (var later in itemTypes.Where(t => t.SinceFormatVersion > formatVersion))
        {
            rows[later.Name] = []; // その版の後に足した種類：古い版の書き出しにはないので0件
        }

        foreach (var (type, count, sha256) in listed.Values.OrderBy(l => l.Type.Path, StringComparer.Ordinal))
        {
            var bytes = await File.ReadAllBytesAsync(System.IO.Path.Combine(folder, type.Path.Replace('/', System.IO.Path.DirectorySeparatorChar)), cancellationToken);
            if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), sha256, StringComparison.Ordinal))
            {
                throw new PortableImportException(type.Path, null, null, "file.hash_mismatch");
            }

            rows[type.Name] = ParseLines(type, bytes, count, formatVersion);
        }

        return new PortableFolderReader(folder, manifest, Convert.ToHexStringLower(SHA256.HashData(manifestBytes)), rows, blobs.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<PortableBlob>)kv.Value, StringComparer.Ordinal));
    }

    public IReadOnlyList<PortableBlob> Blobs(PortableItemType itemType)
    {
        ArgumentNullException.ThrowIfNull(itemType);
        return itemType.Blob ? _blobs.GetValueOrDefault(itemType.Name, []) : throw new InvalidOperationException($"項目の種類 {itemType.Name} はバイト列の種類ではありません。");
    }

    public async Task<byte[]> ReadBlobAsync(PortableBlob blob, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(blob);
        if (!_blobs.TryGetValue(blob.ItemType, out var known) || !known.Contains(blob))
        {
            throw new InvalidOperationException("目録にない件を読もうとしました。");
        }

        var path = System.IO.Path.Combine(_folder, blob.Path.Replace('/', System.IO.Path.DirectorySeparatorChar));
        // 目録の大きさより大きいファイルは読み切らない（大きさの食い違いとして拒む）
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length != blob.Size || blob.Size > int.MaxValue)
        {
            throw new PortableImportException(blob.Path, null, null, "file.hash_mismatch");
        }

        var bytes = new byte[blob.Size];
        await stream.ReadExactlyAsync(bytes, cancellationToken);
        if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(bytes)), blob.Sha256, StringComparison.Ordinal))
        {
            throw new PortableImportException(blob.Path, null, null, "file.hash_mismatch");
        }

        return bytes;
    }

    private static List<PortableRow> ParseLines(PortableItemType type, byte[] bytes, long expectedCount, int formatVersion)
    {
        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new PortableImportException(type.Path, null, null, "file.not_utf8");
        }

        if (text.Length > 0 && (text[0] == '﻿' || !text.EndsWith('\n')))
        {
            throw new PortableImportException(type.Path, null, null, "file.not_ndjson");
        }

        var lines = text.Length == 0 ? [] : text[..^1].Split('\n');
        if (lines.LongLength != expectedCount)
        {
            throw new PortableImportException(type.Path, null, null, "file.count_mismatch");
        }

        // その版の行にある項目（後の版で足した項目は、古い版の行にないので null として足す。5.4節）。
        var inVersion = type.FieldsIn(formatVersion);
        var fields = inVersion.ToHashSet(StringComparer.Ordinal);
        var later = type.Fields.Where(f => !fields.Contains(f)).ToList();
        var result = new List<PortableRow>(lines.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            JsonObject row;
            try
            {
                row = JsonNode.Parse(lines[i]) as JsonObject ?? throw new PortableImportException(type.Path, i + 1, null, "line.not_object");
                _ = row.Count; // 重なった項目名などは、ここで例外になる
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
            {
                throw new PortableImportException(type.Path, i + 1, null, "line.not_json");
            }

            // 知らない項目（名前は出さない。値を項目名に入れた細工でも、値を出力に出さないため）、足りない項目（5.4節）。
            if (row.Any(p => !fields.Contains(p.Key)))
            {
                throw new PortableImportException(type.Path, i + 1, null, "field.unknown");
            }

            if (inVersion.FirstOrDefault(f => !row.ContainsKey(f)) is { } missing)
            {
                throw new PortableImportException(type.Path, i + 1, missing, "field.missing");
            }

            foreach (var added in later)
            {
                row[added] = null;
            }

            result.Add(new PortableRow(type.Path, i + 1, row));
        }

        return result;
    }

    private static string? ManifestText(JsonObject node, string name) =>
        node[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}

/// <summary>
/// 各モジュールの書き出し・取り込みの口が、作業の単位の接続とトランザクションで自分の表を読み書きするための補助。
/// 医療機関は <see cref="Tenancy.ITenantContext"/> から決める（@tenant の値）。
/// </summary>
public static class PortableSql
{
    /// <summary>照会の結果を、その項目の種類のファイルに書く。照会は @tenant を使ってよい。</summary>
    public static async Task WriteAsync(Data.IUnitOfWork unitOfWork, Tenancy.ITenantContext tenantContext, IPortableWriter writer, PortableItemType itemType, string sql, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(writer);
        await using var command = Command(unitOfWork, tenantContext, sql);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await writer.WriteAsync(itemType, reader, cancellationToken);
    }

    /// <summary>1つの文を実行する。@tenant には、いまの医療機関が入る。null の値は DB の NULL。文字列の配列は text[]。</summary>
    public static async Task ExecuteAsync(Data.IUnitOfWork unitOfWork, Tenancy.ITenantContext tenantContext, string sql, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        await using var command = Command(unitOfWork, tenantContext, sql);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.Add(value switch
            {
                null => new Npgsql.NpgsqlParameter(name, DBNull.Value),
                string[] array => new Npgsql.NpgsqlParameter(name, NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text) { Value = array },
                _ => new Npgsql.NpgsqlParameter(name, value),
            });
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>作業の単位の接続とトランザクションの照会（@tenant に、いまの医療機関を入れる）。</summary>
    public static Npgsql.NpgsqlCommand Command(Data.IUnitOfWork unitOfWork, Tenancy.ITenantContext tenantContext, string sql)
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);
        ArgumentNullException.ThrowIfNull(tenantContext);
        // CA2100 抑制の理由：sql の呼び出し元は各モジュールの書き出し・取り込みの固定の文字列だけ（grep で確認）。例外は1つで、会計連携の書き出しの
        // CountLegacySubmissionsAsync は、DB のカタログから読んだ CHECK 制約の式を補間して渡す。式は DB の所有者が移行で付けた定義で、外からの入力ではない
        // （書き換えられる者はすでに DB の所有者）。どちらも外からの入力は入らない。値は @tenant などのパラメータで渡す。
#pragma warning disable CA2100
        var command = new Npgsql.NpgsqlCommand(sql, (Npgsql.NpgsqlConnection)unitOfWork.Connection, (Npgsql.NpgsqlTransaction)unitOfWork.Transaction);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("tenant", tenantContext.Required.Value);
        return command;
    }
}
