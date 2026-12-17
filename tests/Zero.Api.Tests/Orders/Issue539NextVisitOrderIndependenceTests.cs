using System.Globalization;
using System.Net;
using System.Text;
using Npgsql;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 次回の目安（#539、リスクA）の主な防御が、操作の順番を乱数（種を固定）で入れ替えても成り立つことの試験（docs/process/design-and-verification.md の 3.5）。
/// PR #887 の上でテスト担当が足した（受入テストの PR #880 では書けず、「実装の PR までに足す」としていたもの）。
/// 設計メモ docs/specs/next-visit-guide.md の 6.7（判定の規則と帰結の表）・6.1〜6.4・6.6・5.3。
///
/// ORDER_HZ202_…：「目安はあるが予約がない」の判定（6.7 の1〜4）を、試験の中に別に書いた規則（下の Expected。実装を読まずに 6.7 の文から書いた）と、
///   毎回の操作の後に一覧の全行で突き合わせる。目安の記録・取り除き（mixup・withdrawn）・受付の取消・予約・予約の取り消し・来院せずを、3人（同じ読みの2人と別の1人）に
///   乱数で振る。どの順番でも、載るか・区分・基にする目安の受付と日・最後に取り消した予約・目安の後の受診の日が規則と同じであること（HZ-202・HZ-216・HZ-010）。
///   同じ日の「記録」が2つで目安の日も同じときは、6.7 の1 の「記録した時刻が新しいもの」の時計が実装の側にあるので、行の受付はその2つのどちらかであることだけを見る。
/// ORDER_patient_check_…：目安の記録・取り除き・読み・目安から取る予約を、正しい患者・別の患者・古い版・使い回した requestId・別の医療機関の職員で乱数に並べ、毎回、
///   I1 目安と版の患者・基準の日は受付の患者・診療日と同じ（5.3 の1）、I2 拒むべき操作は 4xx で、どちらの医療機関の目安・版・予約も1行も増えない、
///   I3 一度書いた版の行は変わらない（追記だけ）、I4 版の番号は目安ごとに1から欠けずに続く（5.3 の3）、I5 予約の患者は予約を頼んだ患者（HZ-204）、
///   I6 別の医療機関（B）の行は始めから変わらない、I7 一覧の行の受付はその行の患者の受付で、B の患者は出ない、を確かめる。
/// 落ちたら種と操作の列（操作の種類・患者の符号・受付の番号・日のずれ・応答の番号。氏名などの値は出さない）を失敗の文に出す。架空のデータだけ。
/// </summary>
public sealed class Issue539NextVisitOrderIndependenceTests : Issue539NextVisitTestBase
{
    // ======================= 判定の規則（6.7）と一覧 =======================

    private sealed class EncModel(string id, int offset)
    {
        public string Id { get; } = id;
        public int Offset { get; } = offset;
        public bool Cancelled { get; set; }
        public string Guide { get; set; } = "none"; // none・set・mixup・withdrawn（今の版）
        public int? Target { get; set; }            // 今日からのずれ（set のとき）
    }

    private sealed class ApptModel(string id, int offset)
    {
        public string Id { get; } = id;
        public int Offset { get; } = offset;
        public string Status { get; set; } = "booked"; // booked・cancelled・noshow
        public int CancelSeq { get; set; }
    }

    private sealed class PatModel(string label, string id)
    {
        public string Label { get; } = label;
        public string Id { get; } = id;
        public List<EncModel> Encounters { get; } = [];
        public List<ApptModel> Appointments { get; } = [];
    }

    private enum ListOp { SetGuide, RemoveMixup, RemoveWithdrawn, CancelEncounter, Book, CancelAppointment, NoShow }

    // 受付の取消は戻せないので重みを軽くする（早く全部の受付が取り消されると、後の操作が空振りになる）
    private static readonly ListOp[] ListOps =
    [
        ListOp.SetGuide, ListOp.SetGuide, ListOp.SetGuide, ListOp.RemoveMixup, ListOp.RemoveWithdrawn, ListOp.CancelEncounter,
        ListOp.Book, ListOp.Book, ListOp.CancelAppointment, ListOp.CancelAppointment, ListOp.NoShow,
    ];

    private static readonly int[] BookOffsets = [-40, -30, -20, -10, -1, 10, 30, 60];

    /// <summary>6.7 から書いた期待（載らなければ null）。Encounters は「基にする目安の受付になりうる受付」の ID の集まり（同じ日の同じ目安の日の「記録」が2つのときは2つ）。</summary>
    private sealed record ExpectedRow(string Category, HashSet<string> Encounters, int Target, int BaseOffset, string? CancelledAppointment, int? LatestVisitAfter);

    private static ExpectedRow? Expected(PatModel p)
    {
        // 6.7 の1：mixup と取り消した受付の目安を、日を選ぶ前に除く
        var candidates = p.Encounters.Where(e => !e.Cancelled && (e.Guide == "set" || e.Guide == "withdrawn")).ToList();
        if (candidates.Count == 0) return null;
        var day = candidates.Max(e => e.Offset);
        var sets = candidates.Where(e => e.Offset == day && e.Guide == "set").ToList();
        if (sets.Count == 0) return null; // その日はすべて withdrawn：載らない（前の日に戻らない）
        var target = sets.Min(e => e.Target!.Value);
        var chosen = sets.Where(e => e.Target == target).Select(e => e.Id).ToHashSet();

        // 6.7 の2：基準の日より後の予約。予約済み・来院せずがあれば載らない
        var after = p.Appointments.Where(a => a.Offset > day).ToList();
        if (after.Any(a => a.Status is "booked" or "noshow")) return null;
        var cancelled = after.Where(a => a.Status == "cancelled").OrderByDescending(a => a.CancelSeq).FirstOrDefault();

        // 6.7 の4：基準の日より後の、取り消していない受付の最新の診療日
        var visits = p.Encounters.Where(e => !e.Cancelled && e.Offset > day).Select(e => (int?)e.Offset).ToList();
        return new ExpectedRow(cancelled is null ? "not_booked" : "cancelled", chosen, target, day, cancelled?.Id, visits.Count == 0 ? null : visits.Max());
    }

    [Theory]
    [Trait("Req", "REQ-512-4")]
    [Trait("Hazard", "HZ-202")]
    [Trait("Hazard", "HZ-216")]
    [Trait("Hazard", "HZ-010")]
    [InlineData(539)]
    [InlineData(5391)]
    [InlineData(53911)]
    public async Task ORDER_HZ202_the_unbooked_list_matches_the_6_7_rules_after_every_step_whatever_the_order_of_guides_removals_encounter_cancels_bookings_and_cancellations(int seed)
    {
        var (s, today) = await NvAsync();
        var patients = new[]
        {
            new PatModel("P", (await RegisterOkAsync(s.Clerk, Person(1))).Id),
            new PatModel("P'", (await RegisterOkAsync(s.Clerk, Person(2))).Id), // 同じ読み
            new PatModel("Q", await PatientAsync(s, 3)),                         // 4項目がすべて違う人
        };
        foreach (var p in patients)
        {
            p.Encounters.Add(new EncModel(await EncounterAtAsync(s, p.Id, -40), -40));
            p.Encounters.Add(new EncModel(await EncounterAtAsync(s, p.Id, -20), -20));
            p.Encounters.Add(new EncModel(await EncounterAtAsync(s, p.Id, -20, s.Internal), -20)); // 同じ日の別の受付
        }

        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var cancelSeq = 0;
        const int Steps = 36;
        try
        {
            await CheckListAsync(s, today, patients);
            for (var step = 0; step < Steps; step++)
            {
                var op = ListOps[random.Next(ListOps.Length)];
                var p = patients[random.Next(patients.Length)];
                var j = random.Next(p.Encounters.Count);
                var e = p.Encounters[j];
                log.Append(CultureInfo.InvariantCulture, $"{step}: {op} {p.Label} 受付{j}({e.Offset}) ");
                string result;
                switch (op)
                {
                    case ListOp.SetGuide:
                    {
                        var target = e.Offset + 1 + random.Next(90);
                        var response = await PutGuideAsync(s.Physician, e.Id, GuideBody(p.Id, await CurrentVersionAsync(e.Id), "date", today.AddDays(target)));
                        if (e.Cancelled)
                        {
                            await AssertProblemAsync(response, HttpStatusCode.Conflict, "encounter-cancelled");
                        }
                        else
                        {
                            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                            e.Guide = "set";
                            e.Target = target;
                        }

                        result = $"目安 {target} → {(int)response.StatusCode}";
                        break;
                    }

                    case ListOp.RemoveMixup:
                    case ListOp.RemoveWithdrawn:
                    {
                        var cause = op == ListOp.RemoveMixup ? "mixup" : "withdrawn";
                        var response = await RemoveGuideAsync(s.Physician, e.Id, p.Id, await CurrentVersionAsync(e.Id), cause);
                        if (e.Guide == "set")
                        {
                            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                            e.Guide = cause;
                            e.Target = null;
                        }
                        else
                        {
                            await AssertProblemAsync(response, HttpStatusCode.Conflict, "next-visit-guide-not-set");
                        }

                        result = $"{cause} → {(int)response.StatusCode}";
                        break;
                    }

                    case ListOp.CancelEncounter:
                    {
                        if (e.Cancelled)
                        {
                            result = "（取消済み）";
                            break;
                        }

                        var response = await CancelAsync(s.Clerk, e.Id, p.Id, "架空の理由：受付の取り違え");
                        if (e.Guide == "set")
                        {
                            await AssertProblemAsync(response, HttpStatusCode.Conflict, "encounter-has-records");
                        }
                        else
                        {
                            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                            e.Cancelled = true;
                        }

                        result = $"受付の取消 → {(int)response.StatusCode}";
                        break;
                    }

                    case ListOp.Book:
                    {
                        var free = BookOffsets.Where(o => p.Appointments.All(x => x.Offset != o)).ToList();
                        if (free.Count == 0)
                        {
                            result = "（空きなし）";
                            break;
                        }

                        var offset = free[random.Next(free.Count)];
                        p.Appointments.Add(new ApptModel(await SeedBookedAsync(s, p.Id, today.AddDays(offset), "09:00", random.Next(2) == 0 ? "consultation" : "nutrition_guidance"), offset));
                        result = $"予約 {offset}";
                        break;
                    }

                    case ListOp.CancelAppointment:
                    case ListOp.NoShow:
                    {
                        var booked = p.Appointments.Where(x => x.Status == "booked" && (op == ListOp.CancelAppointment || x.Offset < 0)).ToList();
                        if (booked.Count == 0)
                        {
                            result = "（対象なし）";
                            break;
                        }

                        var a = booked[random.Next(booked.Count)];
                        if (op == ListOp.CancelAppointment)
                        {
                            await CancelApptOkAsync(s, a.Id, p.Id, random.Next(2) == 0 ? "patient_request" : "clinic");
                            a.Status = "cancelled";
                            a.CancelSeq = ++cancelSeq;
                        }
                        else
                        {
                            await NoShowOkAsync(s, a.Id, p.Id);
                            a.Status = "noshow";
                        }

                        result = $"予約 {a.Offset} を {a.Status}";
                        break;
                    }

                    default:
                        throw new InvalidOperationException("未知の操作");
                }

                log.AppendLine(result);
                await CheckListAsync(s, today, patients);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{log}\n{ex}");
        }
    }

    private static async Task CheckListAsync(Setup s, DateOnly today, PatModel[] patients)
    {
        var list = await UnbookedOkAsync(s.Clerk);
        var listed = 0;
        foreach (var p in patients)
        {
            var expected = Expected(p);
            var row = UnbookedRow(list, p.Id);
            if (expected is null)
            {
                Assert.True(row is null, $"{p.Label} は載らないはずが載った（{Summary(row)}）");
                continue;
            }

            listed++;
            Assert.True(row is not null, $"{p.Label} は {expected.Category} で載るはずが載っていない");
            Assert.Equal(expected.Category, (string)row["category"]!);
            Assert.Equal(D(today.AddDays(expected.Target)), (string)row["targetDate"]!);
            Assert.Equal(D(today.AddDays(expected.BaseOffset)), (string)row["baseDate"]!);
            Assert.Contains((string)row["encounterId"]!, expected.Encounters);
            Assert.Equal(expected.CancelledAppointment, (string?)row["latestCancellation"]?["appointmentId"]);
            Assert.Equal(expected.LatestVisitAfter is null ? null : D(today.AddDays(expected.LatestVisitAfter.Value)), (string?)row["latestVisitAfterGuide"]);
            Assert.Equal(p.Id, (string)row["patientId"]!);
        }

        Assert.Equal(listed, (int)list["total"]!);
        Assert.Equal(listed, RowsOf(list).Count);
    }

    // ======================= 患者の照合・医療機関の分離・版の追記だけ =======================

    private enum CheckOp { SetOwn, SetCross, SetStale, ReuseRequestId, RemoveOwn, RemoveCross, ReadCross, BookOwn, BookCross, OtherClinicWrite, OtherClinicRead }

    [Theory]
    [Trait("Req", "REQ-512-1")]
    [Trait("Req", "REQ-703")]
    [Trait("Hazard", "HZ-204")]
    [Trait("Hazard", "HZ-010")]
    [InlineData(887)]
    [InlineData(8871)]
    [InlineData(88711)]
    public async Task ORDER_patient_check_guides_and_bookings_never_cross_patients_or_clinics_and_versions_are_append_only_in_any_order(int seed)
    {
        var (s, today) = await NvAsync();
        var p1 = (await RegisterOkAsync(s.Clerk, Person(1))).Id;
        var p2 = (await RegisterOkAsync(s.Clerk, Person(2))).Id; // 同じ読み
        var patients = new[] { p1, p2 };
        var encounters = new[]
        {
            new[] { await EncounterAtAsync(s, p1, -30), await EncounterAtAsync(s, p1, 0) },
            new[] { await EncounterAtAsync(s, p2, -30), await EncounterAtAsync(s, p2, 0) },
        };
        var encounterPatient = new Dictionary<string, string>();
        for (var k = 0; k < 2; k++)
        {
            foreach (var e in encounters[k]) encounterPatient[e] = patients[k];
        }

        var b = await NvAsync("kakuu-02", "架空第二クリニック");
        var pb = await PatientAsync(b.S, 4);
        var eb = await EncounterAtAsync(b.S, pb, -10);
        await SetDateGuideOkAsync(b.S.Physician, eb, pb, b.Today.AddDays(20), "架空のメモ：第二の目安");
        var bPhysician = b.S.Physician;
        var bSnapshot = await TenantRowsAsync(b.S.Tenant.Id);

        var random = new Random(seed);
        var log = new StringBuilder().AppendLine(CultureInfo.InvariantCulture, $"種 {seed}");
        var fingerprints = new Dictionary<string, string>();
        var booked = new Dictionary<string, string>(); // 予約 ID → 頼んだ患者
        var lastSet = new Dictionary<string, (Guid RequestId, int Target)>(); // 受付 → 最後に通った記録の requestId と目安の日
        var nextBookingDay = 40;
        const int Steps = 40;
        try
        {
            for (var step = 0; step < Steps; step++)
            {
                var op = (CheckOp)random.Next(Enum.GetValues<CheckOp>().Length);
                var k = random.Next(2);
                var other = 1 - k;
                var j = random.Next(2);
                var e = encounters[k][j];
                var baseOffset = j == 0 ? -30 : 0;
                var target = baseOffset + 1 + random.Next(120);
                var before = await TenantRowsAsync(s.Tenant.Id);
                var current = await CurrentVersionAsync(e);
                log.Append(CultureInfo.InvariantCulture, $"{step}: {op} k={k} 受付{j}({baseOffset}) 目安 {target} 版 {current?.ToString(CultureInfo.InvariantCulture) ?? "-"} ");
                var rejected = true;
                HttpResponseMessage response;
                switch (op)
                {
                    case CheckOp.SetOwn:
                    {
                        var requestId = Guid.NewGuid();
                        response = await PutGuideAsync(s.Physician, e, GuideBody(patients[k], current, "date", today.AddDays(target), memo: $"架空のメモ：受付{k}{j}", requestId: requestId));
                        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                        lastSet[e] = (requestId, target);
                        rejected = false;
                        break;
                    }

                    case CheckOp.SetCross:
                        response = await PutGuideAsync(s.Physician, e, GuideBody(patients[other], current, "date", today.AddDays(target)));
                        await AssertProblemAsync(response, HttpStatusCode.Conflict, "next-visit-guide-context-mismatch");
                        break;
                    case CheckOp.SetStale:
                    {
                        // 読んだ後に別の画面で保存された形：今の番号と違う番号（目安がないのに 1、版1 のときは null（まだない）、それ以降は1つ前）
                        int? stale = current switch { null => 1, 1 => null, _ => current - 1 };
                        response = await PutGuideAsync(s.Physician, e, GuideBody(patients[k], stale, "date", today.AddDays(target)));
                        await AssertProblemAsync(response, HttpStatusCode.Conflict, "next-visit-guide-changed");
                        break;
                    }
                    case CheckOp.ReuseRequestId:
                    {
                        if (!lastSet.TryGetValue(e, out var last))
                        {
                            log.AppendLine("（使い回す requestId なし）");
                            continue;
                        }

                        // 同じ requestId を、中身を変えて（または相手の受付・相手の患者で）送り直す：409 request-id-reused
                        var crossTarget = random.Next(2) == 0;
                        var re = crossTarget ? encounters[other][j] : e;
                        var rePatient = crossTarget ? patients[other] : patients[k];
                        var reTarget = last.Target == target ? target + 1 : target;
                        response = await PutGuideAsync(s.Physician, re, GuideBody(rePatient, await CurrentVersionAsync(re), "date", today.AddDays(reTarget), requestId: last.RequestId));
                        await AssertProblemAsync(response, HttpStatusCode.Conflict, "request-id-reused");
                        break;
                    }

                    case CheckOp.RemoveOwn:
                    {
                        response = await RemoveGuideAsync(s.Physician, e, patients[k], current, random.Next(2) == 0 ? "mixup" : "withdrawn");
                        var kind = await CurrentKindAsync(e);
                        if (response.StatusCode == HttpStatusCode.OK)
                        {
                            rejected = false;
                            Assert.StartsWith("removed", kind);
                        }
                        else
                        {
                            await AssertProblemAsync(response, HttpStatusCode.Conflict, "next-visit-guide-not-set");
                        }

                        break;
                    }

                    case CheckOp.RemoveCross:
                        response = await RemoveGuideAsync(s.Physician, e, patients[other], current, random.Next(2) == 0 ? "mixup" : "withdrawn");
                        await AssertProblemAsync(response, HttpStatusCode.Conflict, "next-visit-guide-context-mismatch");
                        break;
                    case CheckOp.ReadCross:
                    {
                        response = await ReadGuideAsync(s.Clerk, e, patients[other]);
                        await AssertProblemAsync(response, HttpStatusCode.Conflict, "next-visit-guide-context-mismatch");
                        var raw = await response.Content.ReadAsStringAsync(Ct);
                        Assert.DoesNotContain("架空のメモ", raw);
                        Assert.DoesNotContain("priorGuide", raw);
                        break;
                    }

                    case CheckOp.BookOwn:
                    {
                        response = await s.Clerk.PostAsync(Appt, ApptBody(patients[k], s, today.AddDays(nextBookingDay++), e));
                        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                        booked[(string)(await JsonOf(response))!["appointmentId"]!] = patients[k];
                        rejected = false;
                        break;
                    }

                    case CheckOp.BookCross:
                        response = await s.Clerk.PostAsync(Appt, ApptBody(patients[other], s, today.AddDays(nextBookingDay++), e));
                        await AssertProblemAsync(response, HttpStatusCode.Conflict, "appointment-source-patient-mismatch");
                        break;
                    case CheckOp.OtherClinicWrite:
                    {
                        // B の医師が A の受付に書く・A の医師が B の受付に書く：どちらも実在しない受付と同じ 404
                        response = random.Next(2) == 0
                            ? await PutGuideAsync(bPhysician, e, GuideBody(patients[k], current, "date", today.AddDays(target)))
                            : await RemoveGuideAsync(s.Physician, eb, pb, 1, "mixup");
                        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                        break;
                    }

                    case CheckOp.OtherClinicRead:
                    {
                        response = await ReadGuideAsync(s.Clerk, eb, pb);
                        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                        Assert.DoesNotContain("架空のメモ", await response.Content.ReadAsStringAsync(Ct));
                        break;
                    }

                    default:
                        throw new InvalidOperationException("未知の操作");
                }

                log.AppendLine(CultureInfo.InvariantCulture, $"→ {(int)response.StatusCode}");
                if (rejected) Assert.Equal(before, await TenantRowsAsync(s.Tenant.Id)); // I2
                await CheckGuardsAsync(s, fingerprints, booked, encounterPatient);
                Assert.Equal(bSnapshot, await TenantRowsAsync(b.S.Tenant.Id)); // I6
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new Xunit.Sdk.XunitException($"{log}\n{ex}");
        }
    }

    /// <summary>その医療機関の目安・版・予約の行（全列。行の増減と中身の変化を見る）。</summary>
    private async Task<string> TenantRowsAsync(Guid tenantId)
    {
        var rows = await PairsAsync("""
            SELECT 'g', (to_jsonb(g) - 'tenant_id')::text FROM orders.next_visit_guide g WHERE g.tenant_id = @t
            UNION ALL SELECT 'v', (to_jsonb(v) - 'tenant_id')::text FROM orders.next_visit_guide_version v WHERE v.tenant_id = @t
            UNION ALL SELECT 'a', a.id::text || ':' || a.patient_id::text FROM reception.appointment a WHERE a.tenant_id = @t
            ORDER BY 1, 2
            """, tenantId);
        return string.Join("\n", rows.Select(r => r.Key + r.Value));
    }

    private async Task CheckGuardsAsync(Setup s, Dictionary<string, string> fingerprints, Dictionary<string, string> booked, Dictionary<string, string> encounterPatient)
    {
        var t = ("t", (object)s.Tenant.Id);
        // I1
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.next_visit_guide g JOIN reception.encounter e ON e.tenant_id = g.tenant_id AND e.id = g.encounter_id
            WHERE g.tenant_id = @t AND (g.patient_id <> e.patient_id OR g.service_date <> e.service_date)
            """, t));
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM orders.next_visit_guide_version v JOIN orders.next_visit_guide g ON g.tenant_id = v.tenant_id AND g.id = v.guide_id
            WHERE v.tenant_id = @t AND (v.patient_id <> g.patient_id OR v.base_date <> g.service_date)
            """, t));

        // I3
        foreach (var (id, row) in await PairsAsync("SELECT id::text, (to_jsonb(v) - 'tenant_id')::text FROM orders.next_visit_guide_version v WHERE v.tenant_id = @t", s.Tenant.Id))
        {
            if (fingerprints.TryGetValue(id, out var seen)) Assert.Equal(seen, row);
            else fingerprints[id] = row;
        }

        // I4
        Assert.Equal(0, await CountAsync("""
            SELECT count(*) FROM (SELECT guide_id FROM orders.next_visit_guide_version WHERE tenant_id = @t GROUP BY guide_id
                                  HAVING min(version_number) <> 1 OR max(version_number) <> count(*)) x
            """, t));

        // I5
        foreach (var (id, patient) in await PairsAsync("SELECT id::text, patient_id::text FROM reception.appointment WHERE tenant_id = @t", s.Tenant.Id))
        {
            Assert.True(booked.TryGetValue(id, out var asked), $"頼んでいない予約 {id} がある");
            Assert.Equal(asked, patient);
        }

        // I7
        foreach (var row in RowsOf(await UnbookedOkAsync(s.Clerk)))
        {
            var encounter = (string)row!["encounterId"]!;
            Assert.True(encounterPatient.TryGetValue(encounter, out var owner), "一覧の行の受付が、この医療機関の試験の受付でない");
            Assert.Equal(owner, (string)row["patientId"]!);
        }
    }

    private async Task<List<KeyValuePair<string, string>>> PairsAsync(string sql, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("t", tenantId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var list = new List<KeyValuePair<string, string>>();
        while (await reader.ReadAsync(Ct)) list.Add(new(reader.GetString(0), reader.GetString(1)));
        return list;
    }
}
