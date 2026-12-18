using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 投与総量（#911、M3-12b、リスクA）の主な防御が、操作の順番を乱数（種を固定）で入れ替えても成り立つことの試験
/// （docs/process/design-and-verification.md の 3.5）。実装より先に qa が、実装者とは独立に書いた。実装前なので Status=Pending。
/// 同じ読みの患者 P1・P1'（Person(1)・Person(2)）の受付を2つ開き、作成・写す・保存（正しい投与総量・投与総量なし・取り違えた単位・桁を超える値・内服に投与総量）・確定・
/// 訂正の作成と、相手の患者・受付を名指しした操作、今の版の切り替え（同じ内容の2つの版の間）を、固定の種で並べて流す。毎回の操作の後に確かめる不変条件：
///  I1 確定した版の行のうち、投与経路が注射・外用の薬の行は、どれも投与総量を持つ（PS-16 の処方の側・PS-43。3.4 の「要る」の判定は行の版によらない）。
///  I2 投与総量のある行は、どれもその行の版のその薬の投与総量の単位・桁で、値が桁に収まる（5.3。HZ-114）。
///  I3 一度確定した版の中身（投与総量を含む行の指紋）は変わらない。
///  I4 相手を名指しした操作は 4xx で、どの表の行も増えず、どの下書きの revision も変わらない。
///  I5 どの処方も、その受付の患者と同じ患者を持つ。
///  I6 取り違えた単位・桁を超える値・内服の投与総量を含む保存は 400 で、正しい行だけの保存は 200（順番によらず同じ答え）。
/// 落ちたら種と操作の列（操作の種類・どちらの受付か・行の種類。氏名などの値は出さない）を出す。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "911")]
public sealed class Issue911TotalQuantityOrderIndependenceTests : Issue911TotalQuantityTestBase
{
    private enum Op
    {
        CreateOwn, CopyOwn, CopyCross, SaveOwn, SaveOwn2, SaveCross, FinalizeOwn, FinalizeOwn2, FinalizeCross, CorrectOwn, CorrectCross, SwitchRelease,
    }

    /// <summary>保存の行の種類。Bad で始まるものは 400 になるべき行。</summary>
    private enum LineKind
    {
        InsulinTotal, InsulinNoTotal, OintmentTotal, OintmentNoTotal, PatchTotal, Oral, BadInsulinDoseUnitAsTotal, BadOintmentDecimals, BadOralTotal, BadInsulinOintmentUnit,
    }

    [Theory]
    [Trait("Req", "REQ-511-2")]
    [Trait("Req", "REQ-402-2")]
    [Trait("Req", "REQ-404-2")]
    [Trait("Hazard", "HZ-114")]
    [Trait("Hazard", "HZ-563")]
    [Trait("Hazard", "HZ-101")]
    [InlineData(911)]
    [InlineData(9112)]
    [InlineData(91113)]
    public async Task ORDER_finalized_injection_and_external_lines_always_have_a_total_of_their_drugs_unit_finalized_versions_never_change_and_patients_never_cross(int seed)
    {
        var s = await SetUpReceptionAsync();
        var releases = new[] { await SeedTotalMastersAsync(s.Tenant, "2026.12.4"), await SeedTotalMastersAsync(s.Tenant, "2026.12.5") };
        var current = 1;
        var p1 = await RegisterOkAsync(s.Clerk, Person(1));
        var p2 = await RegisterOkAsync(s.Clerk, Person(2));
        var patients = new[] { p1.Id, p2.Id };
        var encounters = new[] { await CreateOkAsync(s.Clerk, CreateBody(p1.Id, s)), await CreateOkAsync(s.Clerk, CreateBody(p2.Id, s)) };

        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var fingerprints = new Dictionary<string, string>();
        const int Steps = 45;

        try
        {
            for (var step = 0; step < Steps; step++)
            {
                var op = (Op)random.Next(Enum.GetValues<Op>().Length);
                var k = random.Next(2);
                var other = 1 - k;
                if (op == Op.SwitchRelease)
                {
                    current = 1 - current;
                    await SetCurrentAsync(s.Tenant, releases[current]);
                    log.AppendLine(CultureInfo.InvariantCulture, $"{step}: 今の版を {(current == 0 ? "A" : "B")} に");
                    await CheckInvariantsAsync(s, fingerprints);
                    continue;
                }

                var before = await SnapshotAsync(s);
                var cross = await RunAsync(op, s, releases[current], patients, encounters, k, other, random, log, step);
                if (cross) Assert.Equal(before, await SnapshotAsync(s)); // I4
                await CheckInvariantsAsync(s, fingerprints);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{log}\n{e}");
        }
    }

    /// <summary>1つの操作を流す。相手を名指しした操作なら true を返す（このとき応答が 4xx であることもここで確かめる）。</summary>
    private async Task<bool> RunAsync(Op op, Setup s, MasterIds m, string[] patients, string[] encounters, int k, int other, Random random, StringBuilder log, int step)
    {
        var drafts = await OpenDraftsAsync(encounters[k]);
        var versions = await CorrectableVersionsAsync(patients[k]);
        var otherVersions = await CorrectableVersionsAsync(patients[other]);
        T? Pick<T>(IReadOnlyList<T> list) where T : class => list.Count == 0 ? null : list[random.Next(list.Count)];
        var who = k == 0 ? "P1" : "P1'";
        HttpResponseMessage? response = null;
        var cross = false;
        var note = "";
        switch (op)
        {
            case Op.CreateOwn:
                response = await CreateRxAsync(s.Physician, encounters[k], patients[k]);
                break;
            case Op.CopyOwn:
                if (Pick(versions) is { } own) response = await CreateRxAsync(s.Physician, encounters[k], patients[k], copyFromVersionId: own.VersionId);
                break;
            case Op.CopyCross:
                if (Pick(otherVersions) is { } theirs)
                {
                    cross = true;
                    response = await CreateRxAsync(s.Physician, encounters[k], patients[k], copyFromVersionId: theirs.VersionId);
                }

                break;
            case Op.SaveOwn:
            case Op.SaveOwn2:
            case Op.SaveCross:
                if (Pick(drafts) is { } draft)
                {
                    var kinds = Enumerable.Range(0, random.Next(1, 4)).Select(_ => (LineKind)random.Next(Enum.GetValues<LineKind>().Length)).ToArray();
                    var lines = kinds.Select((kind, i) => LineOf(m, i + 1, kind, random)).ToArray();
                    var body = RxSaveBody(op == Op.SaveCross ? patients[other] : patients[k], op == Op.SaveCross ? encounters[other] : encounters[k], draft.Revision, lines);
                    if (draft.VersionNumber > 1) body["correctionReason"] = "架空の理由：順番の試験";
                    note = string.Join(",", kinds);
                    response = await SaveRxAsync(s.Physician, draft.Rx, body);
                    if (op == Op.SaveCross)
                    {
                        cross = true;
                    }
                    else
                    {
                        // I6：取り違えた単位・桁・内服の投与総量を含む保存は 400、正しい行だけなら 200
                        var bad = kinds.Any(x => x.ToString().StartsWith("Bad", StringComparison.Ordinal));
                        Assert.True(bad ? response.StatusCode == HttpStatusCode.BadRequest : response.StatusCode == HttpStatusCode.OK,
                            $"保存（{note}）が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
                    }
                }

                break;
            case Op.FinalizeOwn:
            case Op.FinalizeOwn2:
            case Op.FinalizeCross:
                if (Pick(drafts) is { } toFinalize)
                {
                    cross = op == Op.FinalizeCross;
                    response = await FinalizeRxAsync(s.Physician, toFinalize.Rx, cross ? patients[other] : patients[k], cross ? encounters[other] : encounters[k], toFinalize.Revision);
                    Assert.True((int)response.StatusCode < 500, $"確定が {(int)response.StatusCode}");
                }

                break;
            case Op.CorrectOwn:
            case Op.CorrectCross:
                if (Pick(versions) is { } baseVersion)
                {
                    cross = op == Op.CorrectCross;
                    response = await s.Physician.PostAsync($"{Rx}/{baseVersion.Rx}/corrections", new JsonObject
                    {
                        ["requestId"] = Guid.NewGuid().ToString(),
                        ["patientId"] = cross ? patients[other] : patients[k],
                        ["encounterId"] = cross ? encounters[other] : encounters[k],
                        ["baseVersionId"] = baseVersion.VersionId,
                    });
                }

                break;
        }

        log.AppendLine(CultureInfo.InvariantCulture, $"{step}: {op} {who} {note} → {(response is null ? "（対象なし）" : ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture))}");
        if (cross && response is not null)
        {
            Assert.True((int)response.StatusCode is >= 400 and < 500, $"相手を名指しした {op} が {(int)response.StatusCode}");
        }

        return cross && response is not null;
    }

    private static JsonObject LineOf(MasterIds m, int lineNo, LineKind kind, Random random)
    {
        var kits = random.Next(1, 6).ToString(CultureInfo.InvariantCulture);
        return kind switch
        {
            LineKind.InsulinTotal => InsulinLine(m, lineNo, kits, "kit"),
            LineKind.InsulinNoTotal => InsulinLine(m, lineNo, null),
            LineKind.OintmentTotal => OintmentLine(m, lineNo, "12.5", "g"),
            LineKind.OintmentNoTotal => OintmentLine(m, lineNo, null),
            LineKind.PatchTotal => PatchLine(m, lineNo, "14", "sheet"),
            LineKind.Oral => StandardLine(m, lineNo),
            LineKind.BadInsulinDoseUnitAsTotal => InsulinLine(m, lineNo, kits, "unit"),
            LineKind.BadOintmentDecimals => OintmentLine(m, lineNo, "12.55", "g"),
            LineKind.BadOralTotal => WithTotal(StandardLine(m, lineNo), "1", "kit"),
            _ => InsulinLine(m, lineNo, "3", "g"),
        };
    }

    // ---------- 読み（管理用の接続） ----------

    private sealed record OpenDraft(string Rx, int VersionNumber, int Revision);

    private sealed record CorrectableVersion(string Rx, string VersionId);

    private async Task<List<string>> TextsAdminAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct)) result.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "");
        return result;
    }

    private async Task<List<OpenDraft>> OpenDraftsAsync(string encounterId) =>
        [.. (await TextsAdminAsync("""
            SELECT d.prescription_id::text || '|' || d.version_number || '|' || d.revision
            FROM orders.prescription_draft d JOIN orders.prescription p ON p.tenant_id = d.tenant_id AND p.id = d.prescription_id
            WHERE p.encounter_id = @e AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL ORDER BY 1
            """, ("e", Guid.Parse(encounterId))))
            .Select(x => x.Split('|')).Select(x => new OpenDraft(x[0], int.Parse(x[1], CultureInfo.InvariantCulture), int.Parse(x[2], CultureInfo.InvariantCulture)))];

    /// <summary>患者の処方の最新の確定版のうち、生きている下書きがない処方のもの（訂正の元・写す元に使える）。</summary>
    private async Task<List<CorrectableVersion>> CorrectableVersionsAsync(string patientId) =>
        [.. (await TextsAdminAsync("""
            SELECT DISTINCT ON (v.prescription_id) v.prescription_id::text || '|' || v.id::text
            FROM orders.prescription_version v
            WHERE v.patient_id = @p AND NOT EXISTS (
                SELECT 1 FROM orders.prescription_draft d WHERE d.tenant_id = v.tenant_id AND d.prescription_id = v.prescription_id
                  AND d.finalized_version_id IS NULL AND d.discarded_at IS NULL)
            ORDER BY v.prescription_id, v.version_number DESC
            """, ("p", Guid.Parse(patientId))))
            .Select(x => x.Split('|')).Select(x => new CorrectableVersion(x[0], x[1]))];

    private async Task<string> SnapshotAsync(Setup s) =>
        string.Join(",", await TextsAdminAsync("""
            SELECT (SELECT count(*) FROM orders.prescription WHERE tenant_id = @t) || '|' ||
                   (SELECT count(*) FROM orders.prescription_content WHERE tenant_id = @t) || '|' ||
                   (SELECT count(*) FROM orders.prescription_line WHERE tenant_id = @t) || '|' ||
                   (SELECT count(*) FROM orders.prescription_draft WHERE tenant_id = @t) || '|' ||
                   (SELECT count(*) FROM orders.prescription_version WHERE tenant_id = @t) || '|' ||
                   (SELECT coalesce(sum(revision), 0) FROM orders.prescription_draft WHERE tenant_id = @t)
            """, ("t", s.Tenant.Id)));

    private async Task CheckInvariantsAsync(Setup s, Dictionary<string, string> fingerprints)
    {
        // I1：確定した版の行のうち、注射・外用の薬の行は投与総量を持つ
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.prescription_line l
            JOIN orders.drug d ON d.tenant_id = l.tenant_id AND d.release_id = l.drug_release_id AND d.code = l.drug_code
            WHERE l.tenant_id = @t AND d.route IN ('injection', 'external') AND l.total_amount IS NULL
              AND EXISTS (SELECT 1 FROM orders.prescription_version v WHERE v.tenant_id = l.tenant_id AND v.content_id = l.content_id)
            """, ("t", s.Tenant.Id)));

        // I2：投与総量のある行は、その行の版のその薬の投与総量の単位・桁で、値が桁に収まる
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.prescription_line l
            WHERE l.tenant_id = @t AND l.total_amount IS NOT NULL AND (
              NOT EXISTS (SELECT 1 FROM orders.drug_total_unit u WHERE u.tenant_id = l.tenant_id AND u.release_id = l.drug_release_id AND u.drug_code = l.drug_code
                            AND u.unit_code = l.total_unit AND u.decimals = l.total_unit_decimals)
              OR l.total_amount <> round(l.total_amount, l.total_unit_decimals) OR l.total_amount <= 0)
            """, ("t", s.Tenant.Id)));

        // I5：どの処方も、その受付の患者と同じ患者
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.prescription p JOIN reception.encounter e ON e.tenant_id = p.tenant_id AND e.id = p.encounter_id
            WHERE p.tenant_id = @t AND e.patient_id <> p.patient_id
            """, ("t", s.Tenant.Id)));

        // I3：確定した版の中身（投与総量を含む）は変わらない
        foreach (var versionId in await TextsAdminAsync("SELECT id::text FROM orders.prescription_version WHERE tenant_id = @t", ("t", s.Tenant.Id)))
        {
            var now = string.Join(";", await TextsAdminAsync("""
                SELECT v.content_id || '|' || l.line_no || '|' || l.drug_release_id || '|' || l.drug_code || '|' || coalesce(l.dose_mode, '-') || '|' ||
                       coalesce(l.dose_amount::text, '-') || '|' || coalesce(l.dose_unit, '-') || '|' || coalesce(l.usage_code, '-') || '|' ||
                       coalesce(l.duration_value::text, '-') || '|' || coalesce(l.total_amount::text, '-') || '|' || coalesce(l.total_unit, '-') || '|' ||
                       coalesce(l.total_unit_decimals::text, '-') || '|[' ||
                       coalesce((SELECT string_agg(t.timing || '=' || t.amount::text, ';' ORDER BY t.timing) FROM orders.prescription_line_timing_dose t
                                 WHERE t.tenant_id = l.tenant_id AND t.content_id = l.content_id AND t.line_no = l.line_no), '') || ']'
                FROM orders.prescription_version v JOIN orders.prescription_line l ON l.tenant_id = v.tenant_id AND l.content_id = v.content_id
                WHERE v.id = @v ORDER BY l.line_no
                """, ("v", Guid.Parse(versionId))));
            if (fingerprints.TryGetValue(versionId, out var was)) Assert.Equal(was, now);
            else fingerprints[versionId] = now;
        }
    }
}
