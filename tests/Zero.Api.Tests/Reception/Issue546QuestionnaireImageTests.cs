using System.Net;
using System.Net.Http.Headers;
using System.Text;
using static Zero.Api.Tests.Reception.Issue546ImageSamples;

namespace Zero.Api.Tests.Reception;

/// <summary>
/// 問診（#546）の受入試験のうち、外から来るファイル（画像）の受け取り・付帯の情報の落とし方・配信の見出し・監査とログ：QI-04・QI-06・QI-07・QI-15・QI-18。
/// 実装前の受入テスト（qa が実装より先に書いた）。設計メモ docs/specs/questionnaire-intake.md 3.3・6.3・7.3・8節・9節、ADR-0054 の決定3、NFR-036。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue546QuestionnaireImageTests : Issue546QuestionnaireTestBase
{
    // ---- QI-04：受けないファイル ----

    public static TheoryData<string, string, int, string> Rejected => new()
    {
        { "pdf", "application/octet-stream", 415, "questionnaire-image-format-unsupported" },
        { "gif", "application/octet-stream", 415, "questionnaire-image-format-unsupported" },
        { "heic", "application/octet-stream", 415, "questionnaire-image-format-unsupported" },
        { "truncated-jpeg", "image/jpeg", 422, "questionnaire-image-unreadable" },
        { "zip-after-eoi", "image/jpeg", 422, "questionnaire-image-unreadable" },
        { "bytes-after-iend", "image/png", 422, "questionnaire-image-unreadable" },
        { "bad-crc-png", "image/png", 422, "questionnaire-image-unreadable" },
        { "actl-png", "image/png", 422, "questionnaire-image-unreadable" },
        { "sof3-jpeg", "image/jpeg", 422, "questionnaire-image-unreadable" },
        { "height-0-jpeg", "image/jpeg", 422, "questionnaire-image-unreadable" },
        { "app14-length-12", "image/jpeg", 422, "questionnaire-image-unreadable" },
        { "trns-wrong-length", "image/png", 422, "questionnaire-image-unreadable" },
        { "trns-on-rgba", "image/png", 422, "questionnaire-image-unreadable" },
        { "png-10001-wide", "image/png", 422, "questionnaire-image-dimensions-too-large" },
        { "png-30000001-pixels", "image/png", 422, "questionnaire-image-dimensions-too-large" },
        { "jpeg-as-text", "text/plain", 415, "questionnaire-image-format-unsupported" },
        { "empty", "image/jpeg", 400, "questionnaire-image-empty" },
    };

    private static byte[] SampleOf(string name) => name switch
    {
        "pdf" => Pdf(),
        "gif" => Gif(),
        "heic" => Heic(),
        "truncated-jpeg" => Jpeg().AsSpan(0, Jpeg().Length / 2).ToArray(),
        "zip-after-eoi" => Jpeg(new() { Trailer = ZipTrailer() }),
        "bytes-after-iend" => Png(trailer: [0x00, 0x01, 0x02]),
        "bad-crc-png" => Png(corruptIdatCrc: true),
        "actl-png" => Png(beforeIdat: [("acTL", [0, 0, 0, 2, 0, 0, 0, 0])]),
        "sof3-jpeg" => Jpeg(new() { SofMarker = 0xC3 }),
        "height-0-jpeg" => Jpeg(new() { Height = 0 }),
        "app14-length-12" => Jpeg(new() { App14Length = 12 }),
        "trns-wrong-length" => Png(colorType: 2, beforeIdat: [("tRNS", [0, 1, 0, 2])]),
        "trns-on-rgba" => Png(colorType: 6, beforeIdat: [("tRNS", [0, 1, 0, 2, 0, 3])]),
        "png-10001-wide" => Png(width: 10_001, height: 1),
        "png-30000001-pixels" => Png(width: 6_000, height: 5_001),
        "jpeg-as-text" => Jpeg(),
        "empty" => [],
        _ => throw new InvalidOperationException(name),
    };

    [Theory]
    [MemberData(nameof(Rejected))]
    [Trait("Req", "NFR-036")]
    [Trait("Req", "REQ-102-1")]
    public async Task QI04_a_file_that_is_not_an_acceptable_image_is_refused_with_its_code_and_the_questionnaire_and_encounter_do_not_change(string sample, string contentType, int status, string code)
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var before = await FingerprintAsync(w.Tenant);
        var encounterStatus = await EncounterStatusAdminAsync(w.P1.EncounterId);
        var rejected = await AuditAnyOutcomeAsync(w.Tenant, "questionnaire.image_rejected");

        var r = await AttachAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, 1, SampleOf(sample), contentType: contentType);
        await AssertProblemAsync(r, (HttpStatusCode)status, code);
        Assert.Equal(before, await FingerprintAsync(w.Tenant));
        Assert.Equal(1, await ChangeNumberAsync(q));
        Assert.Equal(encounterStatus, await EncounterStatusAdminAsync(w.P1.EncounterId));
        if (sample != "jpeg-as-text") // 宣言の Content-Type で断るもの（本文を読まない）は、拒否の監査の対象か設計メモが決めていない
            Assert.Equal(rejected + 1, await AuditAnyOutcomeAsync(w.Tenant, "questionnaire.image_rejected"));
        // 拒否の監査に拒否の符号・患者IDを入れない（REQ-704 の2）
        Assert.Equal(0L, await CountAdminAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND action = 'questionnaire.image_rejected' AND patient_id IS NOT NULL", ("t", w.Tenant.Id)));
        Assert.False(await AuditRowsContainAsync(w.Tenant, code), "拒否の符号が監査に入っている");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Req", "NFR-036")]
    public async Task QI04_a_body_over_5_MiB_is_413_with_and_without_content_length_and_nothing_is_written(bool withContentLength)
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var big = new byte[5 * 1024 * 1024 + 1];
        Jpeg().AsSpan(0, 20).CopyTo(big);
        var before = await FingerprintAsync(w.Tenant);
        HttpContent content = withContentLength ? new ByteArrayContent(big) : new StreamContent(new NonSeekableStream(big));
        content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        if (!withContentLength) Assert.Null(content.Headers.ContentLength);
        var r = await w.Clerk.SendAsync(HttpMethod.Post,
            $"{QBase}/{q}/images?patientId={w.P1.PatientId}&encounterId={w.P1.EncounterId}&expectedChangeNumber=1&kind=questionnaire&requestId={Guid.NewGuid()}", content);
        await AssertProblemAsync(r, HttpStatusCode.RequestEntityTooLarge, "questionnaire-image-too-large");
        Assert.Equal(before, await FingerprintAsync(w.Tenant));
    }

    [Fact]
    [Trait("Req", "NFR-036")]
    public async Task QI04_an_image_of_exactly_5_MiB_and_10000_pixels_wide_is_accepted_and_the_eleventh_live_image_is_409()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        // ちょうど 5 MiB：IDAT を足して大きさを合わせた PNG（10,000 × 1 画素）
        var png = Png(width: 10_000, height: 1);
        var padded = new List<byte>(png.AsSpan(0, png.Length - 12).ToArray());
        var room = (5 * 1024 * 1024) - png.Length - 12;
        Chunk(padded, "IDAT", new byte[room]);
        Chunk(padded, "IEND", []);
        Assert.Equal(5 * 1024 * 1024, padded.Count);
        var (_, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1, [.. padded]);
        for (var i = 0; i < 9; i++) (_, n) = await AttachOkAsync(w.Clerk, q, w.P1, n, Jpeg(new() { Width = 20 + i }));
        await AssertProblemAsync(await AttachAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, Jpeg()), HttpStatusCode.Conflict, "questionnaire-image-limit");
        Assert.Equal(10L, await CountAdminAsync("SELECT count(*) FROM reception.questionnaire_image WHERE questionnaire_id = @q", ("q", Guid.Parse(q))));
    }

    // ---- QI-06：付帯の情報を落とす ----

    [Fact]
    [Trait("Req", "NFR-036")]
    public async Task QI06_exif_xmp_icc_com_jfxx_and_the_jfif_thumbnail_are_dropped_and_only_a_minimal_orientation_6_app1_follows_a_16_byte_app0()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var original = Jpeg(new() { JfifThumbnail = true, Jfxx = true, ExifOrientation = 6, Xmp = true, Icc = true, Comment = true, App14Length = 14 });
        var (image, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1, original);
        var stored = await StoredBytesAsync(image);
        foreach (var mark in AllMarks.Append(ThumbMark)) Assert.False(Contains(stored, mark), $"保存したバイト列に {mark} が残っている");
        var segments = JpegSegments(stored);
        Assert.Equal(0xE0, segments[0].Marker);
        Assert.Equal(14, segments[0].Payload.Length); // 長さ 16（長さの欄を含む）
        Assert.Equal(0, segments[0].Payload[12]); // 見本の画像の幅・高さが 0
        Assert.Equal(0, segments[0].Payload[13]);
        Assert.Equal(0xE1, segments[1].Marker);
        Assert.Equal(6, OrientationOf(segments[1].Payload));
        Assert.Single(segments, s => s.Marker == 0xE1);
        Assert.Single(segments, s => s.Marker == 0xE0);
        Assert.DoesNotContain(segments, s => s.Marker is 0xE2 or 0xFE);
        Assert.Single(segments, s => s.Marker == 0xEE); // 長さ 14 の APP14 は残る
        var (sha, originalSha) = await HashesAsync(image);
        Assert.Equal(Sha256(stored), sha);
        Assert.Equal(Sha256(original), originalSha);
        Assert.Equal(6, Convert.ToInt32(await ScalarAdminAsync("SELECT orientation FROM reception.questionnaire_image WHERE id = @i", ("i", Guid.Parse(image))), System.Globalization.CultureInfo.InvariantCulture));

        // 冪等：保存したバイト列をもう一度添付すると、落とす区画がなく、保存と受け取りのハッシュが同じ
        var (again, _) = await AttachOkAsync(w.Clerk, q, w.P1, n, stored);
        var (sha2, original2) = await HashesAsync(again);
        Assert.Equal(sha2, original2);
        Assert.Equal(stored, await StoredBytesAsync(again));
    }

    [Fact]
    [Trait("Req", "NFR-036")]
    public async Task QI06_without_app0_the_orientation_app1_comes_right_after_soi_and_orientation_1_adds_no_app1()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (image, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1, Jpeg(new() { Jfif = false, ExifOrientation = 6 }));
        var segments = JpegSegments(await StoredBytesAsync(image));
        Assert.Equal(0xE1, segments[0].Marker);
        Assert.Equal(6, OrientationOf(segments[0].Payload));
        Assert.DoesNotContain(segments, s => s.Marker == 0xE0); // 元に JFIF がなければ足さない

        var (upright, _) = await AttachOkAsync(w.Clerk, q, w.P1, n, Jpeg(new() { ExifOrientation = 1 }));
        Assert.DoesNotContain(JpegSegments(await StoredBytesAsync(upright)), s => s.Marker == 0xE1);
    }

    [Fact]
    [Trait("Req", "NFR-036")]
    public async Task QI06_png_text_iccp_and_exif_chunks_are_dropped_and_a_palette_trns_is_kept()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var original = Png(colorType: 3, beforeIdat:
        [
            ("tRNS", [0, 255]), ("pHYs", [0, 0, 11, 19, 0, 0, 11, 19, 1]), ("iCCP", [.. Encoding.ASCII.GetBytes("p\0\0"), .. Encoding.ASCII.GetBytes(IccMark)]),
            ("eXIf", [.. Encoding.ASCII.GetBytes("MM\0*"), .. Encoding.ASCII.GetBytes(ExifMark)]), TextChunk(),
        ]);
        var (image, _) = await AttachOkAsync(w.Clerk, q, w.P1, 1, original);
        var stored = await StoredBytesAsync(image);
        Assert.Equal(["IHDR", "PLTE", "tRNS", "pHYs", "IDAT", "IEND"], PngChunkTypes(stored));
        foreach (var mark in new[] { IccMark, ExifMark, PngTextMark }) Assert.False(Contains(stored, mark), $"保存した PNG に {mark} が残っている");
    }

    // ---- QI-07：一時ファイル ----

    [Fact]
    [Trait("Req", "NFR-036")]
    public void QI07_the_image_upload_entrance_does_not_use_IFormFile_ReadFormAsync_or_EnableBuffering_and_has_a_request_size_limit()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "CLAUDE.md"))) root = root.Parent;
        Assert.NotNull(root);
        var entrance = Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains("/images", StringComparison.Ordinal) && File.ReadAllText(f).Contains("questionnaire", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.NotEmpty(entrance);
        foreach (var file in entrance)
            foreach (var forbidden in new[] { "IFormFile", "ReadFormAsync", "EnableBuffering", "[FromForm]", "Request.Form", "FormOptions" })
                Assert.DoesNotContain(forbidden, File.ReadAllText(file), StringComparison.Ordinal);
        Assert.Contains(entrance, f => File.ReadAllText(f).Contains("RequestSizeLimit", StringComparison.Ordinal));
    }

    // ---- QI-15：配信の見出し ----

    [Fact]
    [Trait("Req", "NFR-036")]
    public async Task QI15_served_images_carry_fixed_headers_the_stored_media_type_regardless_of_accept_and_no_patient_data_in_the_file_name()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (jpeg, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1, Jpeg(), kind: "brought_document");
        // 宣言の Content-Type を偽っても、保存の media_type は中身で決まる
        var r = await AttachAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, Png(), contentType: "image/jpeg");
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var png = (string)(await JsonOf(r))!["imageId"]!;
        Assert.Equal("image/png", (string)(await JsonOf(r))!["mediaType"]!);

        var q2 = await CreateQOkAsync(w.Clerk, w.P2);
        var (misfiled, n2) = await AttachOkAsync(w.Clerk, q2, w.P2, 1);
        await RemoveOkAsync(w.Clerk, q2, misfiled, w.P2, n2, "wrong_patient");
        var q3 = await CreateQOkAsync(w.Clerk, w.P3);
        var (unlinkedImage, n3) = await AttachOkAsync(w.Clerk, q3, w.P3, 1);
        await UnlinkOkAsync(w.Clerk, q3, w.P3, n3);

        var served = new List<(HttpResponseMessage Response, string Type, string Ext)>
        {
            (await w.Physician.SendWithHeaderAsync(HttpMethod.Get, $"{QBase}/{q}/images/{jpeg}/content?patientId={w.P1.PatientId}&encounterId={w.P1.EncounterId}", null, "Accept", "text/html"), "image/jpeg", ".jpg"),
            (await ContentAsync(w.Physician, q, png, w.P1.PatientId, w.P1.EncounterId), "image/png", ".png"),
            (await UnlinkedContentAsync(w.Clerk, q3, unlinkedImage), "image/jpeg", ".jpg"),
            (await MisfiledContentAsync(w.Clerk, misfiled), "image/jpeg", ".jpg"),
        };
        foreach (var (response, type, ext) in served)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(type, response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("nosniff", string.Join(",", response.Headers.GetValues("X-Content-Type-Options")));
            var csp = string.Join(";", response.Headers.GetValues("Content-Security-Policy"));
            foreach (var part in new[] { "default-src 'none'", "sandbox", "frame-ancestors 'none'" }) Assert.Contains(part, csp, StringComparison.Ordinal);
            Assert.Equal("DENY", string.Join(",", response.Headers.GetValues("X-Frame-Options")));
            Assert.True(response.Headers.CacheControl?.NoStore, "Cache-Control: no-store がない");
            Assert.Equal("same-origin", string.Join(",", response.Headers.GetValues("Cross-Origin-Resource-Policy")));
            var disposition = response.Content.Headers.ContentDisposition;
            Assert.Equal("inline", disposition?.DispositionType);
            Assert.Equal($"questionnaire-image{ext}", disposition?.FileName?.Trim('"'));
        }
    }

    // ---- QI-18：監査とログ ----

    [Fact]
    [Trait("Req", "REQ-704")]
    public async Task QI18_each_operation_leaves_its_audit_with_the_right_patient_and_the_logs_hold_no_entry_text_reason_or_bytes()
    {
        var w = await WorldAsync();
        var q = await CreateQOkAsync(w.Clerk, w.P1);
        var (image, n) = await AttachOkAsync(w.Clerk, q, w.P1, 1, Jpeg(new() { Comment = true }));
        (_, n) = await EntryOkAsync(w.Clerk, q, w.P1, n, "架空の秘密の申告", Answer(w.Item["allergies"], presence: "yes", text: "架空の薬Z"));
        Assert.Equal(HttpStatusCode.Created, (await ConfirmAsync(w.Nurse, q, w.P1.PatientId, w.P1.EncounterId, n)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ContentAsync(w.Physician, q, image, w.P1.PatientId, w.P1.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await HistoryAsync(w.Physician, q, w.P1.PatientId, w.P1.EncounterId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PatientListAsync(w.Physician, w.P1.PatientId)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PatientListAsync(w.Physician, w.P3.PatientId)).StatusCode); // 応答が空でも残す
        (_, _) = await ReadOkAsync(w.Physician, w.P1);
        n = await RemoveOkAsync(w.Clerk, q, image, w.P1, n, "other", "架空の取り除きの理由");
        var unlinked = await UnlinkAsync(w.Clerk, q, w.P1.PatientId, w.P1.EncounterId, n, reason: "架空の取消の秘密の理由");
        Assert.Equal(HttpStatusCode.Created, unlinked.StatusCode);
        n = (int)(await JsonOf(unlinked))!["changeNumber"]!;
        await RelinkOkAsync(w.Clerk, w.P2, q, n);

        foreach (var (action, patient) in new[]
                 {
                     ("questionnaire.created", w.P1.PatientId), ("questionnaire.image_attached", w.P1.PatientId), ("questionnaire.entry_saved", w.P1.PatientId),
                     ("questionnaire.confirmed", w.P1.PatientId), ("questionnaire.image_viewed", w.P1.PatientId), ("questionnaire.image_removed", w.P1.PatientId),
                     ("questionnaire.unlinked", w.P1.PatientId), ("questionnaire.linked", w.P2.PatientId),
                 })
            Assert.True(await AuditAsync(w.Tenant, action, patient) >= 1, $"{action} が患者IDつきで残っていない");
        Assert.True(await ViewedAsync(w.Tenant, w.P1.PatientId, "questionnaire_history") >= 1, "履歴の閲覧が残っていない");
        Assert.True(await ViewedAsync(w.Tenant, w.P1.PatientId, "questionnaire_list") >= 1, "患者ごとの一覧の閲覧が残っていない");
        Assert.True(await ViewedAsync(w.Tenant, w.P3.PatientId, "questionnaire_list") >= 1, "空の患者ごとの一覧の閲覧が残っていない");
        foreach (var secret in new[] { "架空の秘密の申告", "架空の薬Z", "架空の取消の秘密の理由", "架空の取り除きの理由", ComMark })
            Assert.False(await AuditRowsContainAsync(w.Tenant, secret), $"監査に {secret} が入っている");
        AssertLogsDoNotContain("架空の秘密の申告", "架空の薬Z", "架空の取消の秘密の理由", "架空の取り除きの理由", ComMark, "架空　太郎", "カクウ");
    }

    /// <summary>長さを知らせない本文（Content-Length なしの分割の転送）を作るための、位置を動かせない流れ。</summary>
    private sealed class NonSeekableStream(byte[] data) : Stream
    {
        private readonly MemoryStream _inner = new(data);

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
