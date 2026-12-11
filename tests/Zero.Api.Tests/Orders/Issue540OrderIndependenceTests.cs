using System.Globalization;
using System.Net;
using System.Text;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 処方の訂正・取消（#540、リスクA）の主な防御が、操作の順番を乱数（種を固定）で入れ替えても成り立つことの試験（docs/process/design-and-verification.md の 3.5、
/// docs/specs/prescriptions.md 15.15 の「順番を変えても成り立つか」）。実装より先に qa が書いた。実装前なので Status=Pending。
/// 同じ読みの患者 P1・P1'（Person(1)・Person(2)）の受付を2つ開き、それぞれに確定した処方を2つずつ置いて、訂正の作成・保存・確定・破棄・取消・写す、
/// と相手を名指しした操作（取り違え）、古い版を名指しした操作を、固定の種で並べて流す。毎回の操作の後に確かめる不変条件：
///  I1 今の確定版は処方ごとに高々1つ（次の版に置き換えられていなくて、取消されていない版）。
///  I2 取消した処方に、取消の後で版・下書きが増えない（行の数が取消した時点から変わらない）。
///  I3 相手を名指しした操作（患者・受付が違う）と古い版を名指しした操作は 4xx で、どの表の行も増えない。
///  I4 写した処方の元は、写した時点で今の確定版だった（取消・訂正済みの元から写せない。写す操作は半分を版1から行い、訂正済みの版から写す操作も入れる）。
///  I5 処方ごとに生きている下書きは高々1つ。
///  I6 一度確定した版の中身は変わらない。
/// 落ちたら種と操作の列を出す（種類と番号だけ。氏名・薬名は出さない）。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue540OrderIndependenceTests : Issue540Base
{
    private enum Op { Start, Save, Finalize, Discard, Cancel, CopyIntoOtherVisit, StartCross, CancelCross, StartStale, CancelStale, FinalizeCross }

    [Theory]
    [Trait("Req", "REQ-405-1")]
    [Trait("Req", "REQ-403-6")]
    [Trait("Hazard", "HZ-101")]
    [Trait("Hazard", "HZ-103")]
    [Trait("Hazard", "HZ-113")]
    [InlineData(540)]
    [InlineData(5401)]
    [InlineData(54011)]
    public async Task ORDER_corrections_and_cancellations_never_leave_two_current_versions_never_touch_cancelled_prescriptions_and_never_cross_patients_in_any_order(int seed)
    {
        var (s, m, p1, e1, p2, e2) = await TwoPatientsAsync();
        var patients = new[] { p1, p2 };
        var encounters = new[] { e1, e2 };
        var rxs = new List<(int Side, string Rx)>();
        var fingerprints = new Dictionary<string, string>();
        for (var side = 0; side < 2; side++)
            for (var n = 0; n < 2; n++)
            {
                var (rx, v) = await FinalizedRxAsync(s, m, patients[side], encounters[side], (n + 1).ToString(CultureInfo.InvariantCulture));
                rxs.Add((side, rx));
                fingerprints[v] = await VersionFingerprintAsync(v);
            }

        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var frozen = new Dictionary<string, long>(); // 取消した処方 → その時点の版・下書きの行の数
        var open = new Dictionary<string, Correction>();

        try
        {
            for (var step = 0; step < 60; step++)
            {
                var op = (Op)random.Next(Enum.GetValues<Op>().Length);
                var (side, rx) = rxs[random.Next(rxs.Count)];
                var other = 1 - side;
                var latest = await LatestVersionAsync(rx);
                log.AppendLine(CultureInfo.InvariantCulture, $"{step}: {op} 処方{rxs.FindIndex(r => r.Rx == rx)} 側{side}");
                var snapshot = await SnapshotAsync(s);
                var isCancelled = frozen.ContainsKey(rx);
                var cross = false;
                HttpResponseMessage? response = null;
                switch (op)
                {
                    case Op.Start:
                        response = await StartCorrectionAsync(s.Physician, rx, patients[side], encounters[side], latest);
                        if (response.StatusCode == HttpStatusCode.Created)
                        {
                            var j = (await JsonOf(response))!;
                            open[rx] = new Correction((int)j["versionNumber"]!, (int?)j["attemptNumber"] ?? 1, (int)j["revision"]!);
                        }

                        break;
                    case Op.Save when open.TryGetValue(rx, out var c):
                        response = await SaveRxAsync(s.Physician, rx, CorrectionSaveBody(patients[side], encounters[side], c.Revision, ReasonOk, StandardLine(m, 1, random.Next(1, 30).ToString(CultureInfo.InvariantCulture))));
                        if (response.StatusCode == HttpStatusCode.OK) open[rx] = c with { Revision = (int)(await JsonOf(response))!["revision"]! };
                        break;
                    case Op.Finalize when open.TryGetValue(rx, out var c):
                        response = await FinalizeRxAsync(s.Physician, rx, patients[side], encounters[side], c.Revision);
                        if (response.StatusCode == HttpStatusCode.OK)
                        {
                            open.Remove(rx);
                            var v = (string)(await JsonOf(response))!["versionId"]!;
                            fingerprints[v] = await VersionFingerprintAsync(v);
                        }

                        break;
                    case Op.Discard when open.TryGetValue(rx, out var c):
                        response = await DiscardCorrectionAsync(s.Physician, rx, patients[side], encounters[side], c);
                        if (response.StatusCode == HttpStatusCode.OK) open.Remove(rx);
                        break;
                    case Op.Cancel:
                        response = await CancelRxAsync(s.Physician, rx, patients[side], encounters[side], latest, random.Next(2) == 0 ? "mixup" : "other");
                        if (response.StatusCode == HttpStatusCode.OK && !isCancelled) frozen[rx] = await RowsOfPrescriptionAsync(rx);
                        break;
                    case Op.CopyIntoOtherVisit:
                        // 半分は最新の版から、半分は版1から写す（開いたままの古い画面・前回の処方から、訂正済みの版を写す操作。臨床安全レビュー M1）
                        var source = random.Next(2) == 0 ? latest : await FirstVersionAsync(rx);
                        var superseded = source != latest;
                        var target = await CreateOkAsync(s.Clerk, CreateBody(patients[side], s, s.Diabetes));
                        log.AppendLine(CultureInfo.InvariantCulture, $"   写す元 {(superseded ? "版1（訂正済み）" : "最新の版")}");
                        response = await CreateRxAsync(s.Physician, target, patients[side], copyFromVersionId: source);
                        if (response.StatusCode == HttpStatusCode.Created)
                        {
                            Assert.False(isCancelled, "取消した処方から写せてしまった（I4）");
                            Assert.False(superseded, "訂正済みの版から写せてしまった（I4）");
                        }
                        else
                        {
                            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                        }

                        break;
                    case Op.StartCross:
                        cross = true;
                        response = await StartCorrectionAsync(s.Physician, rx, patients[other], encounters[other], latest);
                        break;
                    case Op.CancelCross:
                        cross = true;
                        response = await CancelRxAsync(s.Physician, rx, patients[other], encounters[side], latest);
                        break;
                    case Op.FinalizeCross:
                        cross = true;
                        response = await FinalizeRxAsync(s.Physician, rx, patients[side], encounters[other], 1);
                        break;
                    case Op.StartStale:
                        response = await StartCorrectionAsync(s.Physician, rx, patients[side], encounters[side], await FirstVersionAsync(rx));
                        if (await VersionCountAsync(rx) > 1 || isCancelled) cross = true; // 最新でない版・取消した処方
                        break;
                    case Op.CancelStale:
                        response = await CancelRxAsync(s.Physician, rx, patients[side], encounters[side], await FirstVersionAsync(rx));
                        if (await VersionCountAsync(rx) > 1 || isCancelled) cross = true;
                        break;
                    default:
                        break; // 下書きがなくて保存・確定・破棄をしない列は何もしない
                }

                if (cross && response is not null)
                {
                    Assert.True((int)response.StatusCode is >= 400 and < 500, $"拒まれていない：{(int)response.StatusCode}");
                    Assert.Equal(snapshot, await SnapshotAsync(s)); // I3
                }

                await CheckAsync(s, rxs.Select(r => r.Rx).ToList(), frozen, fingerprints);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{log}\n{e}");
        }
    }

    private async Task<string> LatestVersionAsync(string rx) =>
        (string)(await ScalarAdminAsync("SELECT id::text FROM orders.prescription_version WHERE prescription_id = @r ORDER BY version_number DESC LIMIT 1", ("r", Guid.Parse(rx))))!;

    private async Task<string> FirstVersionAsync(string rx) =>
        (string)(await ScalarAdminAsync("SELECT id::text FROM orders.prescription_version WHERE prescription_id = @r AND version_number = 1", ("r", Guid.Parse(rx))))!;

    private Task<long> VersionCountAsync(string rx) => CountAsync("SELECT count(*) FROM orders.prescription_version WHERE prescription_id = @r", ("r", Guid.Parse(rx)));

    private async Task<long> RowsOfPrescriptionAsync(string rx) =>
        await CountAsync("SELECT (SELECT count(*) FROM orders.prescription_version WHERE prescription_id = @r) + (SELECT count(*) FROM orders.prescription_draft WHERE prescription_id = @r)", ("r", Guid.Parse(rx)));

    private async Task<string> SnapshotAsync(Setup s) =>
        string.Join("|", await CountPrescriptionsAsync(s.Tenant), await CountRxVersionsAsync(s.Tenant), await DraftRowsAsync(s.Tenant), await CancellationRowsAsync(s.Tenant),
            await CountRxContentsAsync(s.Tenant),
            await CountAsync("SELECT coalesce(sum(revision), 0) FROM orders.prescription_draft WHERE tenant_id = @t", ("t", s.Tenant.Id)));

    private async Task CheckAsync(Setup s, List<string> all, Dictionary<string, long> frozen, Dictionary<string, string> fingerprints)
    {
        foreach (var rx in all)
        {
            var current = await CountAsync("""
                SELECT count(*) FROM orders.prescription_version v
                WHERE v.prescription_id = @r
                  AND NOT EXISTS (SELECT 1 FROM orders.prescription_version n WHERE n.supersedes_version_id = v.id)
                  AND NOT EXISTS (SELECT 1 FROM orders.prescription_cancellation c WHERE c.prescription_id = v.prescription_id)
                """, ("r", Guid.Parse(rx)));
            Assert.True(current <= 1, "今の確定版が2つ以上ある（I1）");
            var live = await CountAsync("SELECT count(*) FROM orders.prescription_draft WHERE prescription_id = @r AND finalized_version_id IS NULL AND discarded_at IS NULL", ("r", Guid.Parse(rx)));
            Assert.True(live <= 1, "生きている下書きが2つ以上ある（I5）");
            if (frozen.TryGetValue(rx, out var rows)) Assert.Equal(rows, await RowsOfPrescriptionAsync(rx)); // I2
        }

        foreach (var (version, print) in fingerprints) Assert.Equal(print, await VersionFingerprintAsync(version)); // I6
        // 写した処方の元は、写した時点で今の確定版だった：取消の後に写した処方がない（取消した処方を元にした処方は、取消の前に作られている）
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.prescription pr
            JOIN orders.prescription_version src ON src.tenant_id = pr.tenant_id AND src.id = pr.copied_from_version_id
            JOIN orders.prescription_cancellation c ON c.tenant_id = src.tenant_id AND c.prescription_id = src.prescription_id
            WHERE pr.created_at > c.cancelled_at AND pr.tenant_id = @t
            """, ("t", s.Tenant.Id)));
        // 写した処方の元は、写した時点で次の版に置き換えられていなかった：元の版を置き換える版の確定の後に写した処方がない（I4。M1）
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.prescription pr
            JOIN orders.prescription_version src ON src.tenant_id = pr.tenant_id AND src.id = pr.copied_from_version_id
            JOIN orders.prescription_version n ON n.tenant_id = src.tenant_id AND n.supersedes_version_id = src.id
            WHERE pr.created_at > n.finalized_at AND pr.tenant_id = @t
            """, ("t", s.Tenant.Id)));
    }
}
