using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;

using Npgsql;

using Zero.Api.Tests.Auth;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計連携 BL-5：送った後に変わった印、中途データの削除と新しい世代の送り直し、「レセコンで直した」の記録、受付の取消（#431、リスクA）の受入試験の共通部分。
/// 実装より先に、実装者とは別に qa が書いた（実装の PR（#431）で Status=Pending を外した）。
/// 設計メモ：docs/specs/billing-link-m3.md 12節（試験の番号 M3B-17〜M3B-25 は 12.10 の表）、docs/specs/visit-flow.md 10.6、ADR-0035、ADR-0023。
/// 危険事象：HZ-111（主）、HZ-123、HZ-105〜HZ-108。
/// <para>
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、名前の合わせ込みはこのファイルだけで済むようにしてある。PR 本文にも挙げた）：
/// (1) 印 <c>changedAfterSubmission</c> は、GET …/billing-submissions の <c>state</c> と受付一覧の行の <c>billing</c> の下に、
///     <c>{parts: [...], lastChangedAt}</c> か null で置く（12.3 の4 の BillingLinkStatusView。<see cref="ChangedPartsAsync"/>）。
/// (2) 中途データの削除の状態 <c>medicalData.deletion</c> は、文字列か、<c>status</c> を持つ物のどちらか（<see cref="DeletionStatusOf"/>）。
/// (3) 削除の口 <c>POST /api/billing-submissions/{id}/deletions</c> の本文は {patientId, encounterId, idempotencyKey}（12.4）、受け付けたら 200。
///     「レセコンで直した」の口は 200 か 201。レセコンの受付の取消の口は 200（結果が rejected・unknown でも、送信を受け付けたので 200）。
/// (4) レセコンの受付の取消の 409 encounter-has-records の本文の <c>receiptVisitCancelled</c> は最上位（12.6 の最後の形）。
/// (5) receipt_system の取消の行の「レセコンで受付の取消が要る」は、受付一覧の行のどこかに文字列 <c>at_receipt_required</c> が出ることで確かめる（項目名を当てない）。
/// (6) 部品の結果は、模擬の相手の故障の値（12.7 で名前が決まっていない）に頼らず、部品の包み（<see cref="BillingLinkTestBase.AdapterBehavior"/>）で
///     口ごとに台本の結果を返して作る（<see cref="Respond"/>・<see cref="ForwardThenRespond"/>）。相手で済んだうえで不明（Unknown）を返す形は、本物に回してから Unknown を返す。
///     レセコンの受付の取消の結果の型は <c>ReceiptVisitCancelOutcome</c> の入れ子（Cancelled・NotFound・Rejected・AuthFailure・OtherTerminalInUse・NotDelivered・Unknown。12.7）。
/// (7) 送信中の取消・送信の中途データの送信・削除への 409 の符号は設計メモにない（#431 のコメントの推奨4）。試験は 409 と、何も書かず部品を呼ばないことだけを見る。
/// (8) receipt_system には来院の送信 V がない。12.3 の1 の「V がレセコンに中身がある」は、receipt_system ではレセコンの受付との結び付けがあることと読み替えた
///     （receipt_system でも送った後の訂正に印が付く。REQ-505 の1 は持ち主を問わない）。
/// (9) 処方の版の追加（REQ-405 の前）は、prescriptions.md 11.1 の H2 と同じく、管理用の接続で次の版を足して作る（<see cref="AddPrescriptionVersionAsync"/>）。
/// </para>
/// 架空の値：患者は「試験　n番」、レセコンの患者番号は R で始まる英数字、医師コード D0001、診療科 01。理由・メモは「架空の理由：…」。
/// </summary>
public abstract class Issue431Base : Issue430Base
{
    /// <summary>送信中を作る差し込み（<see cref="Hold"/>）が部品の上限で切れないよう、上限を延ばす（解き放つまで待つ）。</summary>
    protected override string AdapterTimeout => "00:00:20";

    // ---------- 部品の包み（台本・数・送信中） ----------

    private readonly ConcurrentDictionary<string, int> _calls = new();
    private readonly ConcurrentDictionary<string, ConcurrentQueue<Func<MethodInfo, object?[], object?, object?>>> _scripts = new();

    /// <summary>部品の口が呼ばれた回数（台本で答えた分も数える）。</summary>
    protected int CallsOf(string method) => _calls.TryGetValue(method, out var n) ? n : 0;

    protected override Func<MethodInfo, object?[], object?, object?>? AdapterBehavior => (method, args, inner) =>
    {
        _calls.AddOrUpdate(method.Name, 1, (_, n) => n + 1);
        if (_scripts.TryGetValue(method.Name, out var queue) && queue.TryDequeue(out var script)) return script(method, args, inner);
        return Forward(method, args, inner);
    };

    private static object? Forward(MethodInfo method, object?[] args, object? inner)
    {
        try
        {
            return method.Invoke(inner, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    /// <summary>口 <paramref name="method"/> の次の1回を、台本 <paramref name="script"/> で答える。</summary>
    protected void Next(string method, Func<MethodInfo, object?[], object?, object?> script) =>
        _scripts.GetOrAdd(method, _ => new ConcurrentQueue<Func<MethodInfo, object?[], object?, object?>>()).Enqueue(script);

    /// <summary>使われずに残った台本を捨てる（以後は本物の模擬の相手に回す）。</summary>
    protected void ClearScripts() => _scripts.Clear();

    /// <summary>次の1回を、相手に届けずに、結果の型の入れ子 <paramref name="caseName"/>（引数つき）で答える（推測 (6)）。</summary>
    protected void Respond(string method, string caseName, params object?[] values) =>
        Next(method, (m, _, _) => Completed(m, MakeOutcome(m, caseName, values)));

    /// <summary>次の1回を、本物の模擬の相手に回して（相手では済む）から、結果 <paramref name="caseName"/> で答える（応答が届かなかった形）。</summary>
    protected void ForwardThenRespond(string method, string caseName, params object?[] values) =>
        Next(method, (m, a, inner) => Then(m, Forward(m, a, inner)!, () => MakeOutcome(m, caseName, values)));

    /// <summary>送信中を作る：次の1回は、<see cref="Held.Release"/> まで相手に届けずに待つ（解いた後は本物に回す）。</summary>
    protected Held Hold(string method)
    {
        var held = new Held();
        Next(method, (m, a, inner) => typeof(Issue431Base).GetMethod(nameof(HeldAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(m.ReturnType.GetGenericArguments()[0]).Invoke(null, [m, a, inner, held])!);
        return held;
    }

    protected sealed class Held
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// 部品の口に入るまで待つ（＝トランザクション1がコミットされた後。ADR-0023 決定6）。
        /// 頼みが部品に入る前に終わったら（口がない・先の確かめで止まった）、その応答を出して落とす（上限の 60 秒まで待たない）。
        /// </summary>
        public async Task EnteredAsync(Task<HttpResponseMessage> request)
        {
            var first = await Task.WhenAny(Entered.Task, request).WaitAsync(TimeSpan.FromSeconds(60), Ct);
            if (first == request)
            {
                var response = await request;
                Assert.Fail($"部品に入る前に応答が返った（{(int)response.StatusCode}）：{await response.Content.ReadAsStringAsync(Ct)}");
            }
        }

        public void Release() => Released.TrySetResult();
    }

    private static async Task<T> HeldAsync<T>(MethodInfo method, object?[] args, object? inner, Held held)
    {
        held.Entered.TrySetResult();
        await held.Released.Task.WaitAsync(TimeSpan.FromSeconds(60));
        var plain = args.Select(a => a is CancellationToken ? CancellationToken.None : a).ToArray();
        return await (Task<T>)Forward(method, plain, inner)!;
    }

    private static object Completed(MethodInfo method, object value) =>
        typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(null, [value])!;

    private static object Then(MethodInfo method, object task, Func<object> after) =>
        typeof(Issue431Base).GetMethod(nameof(ThenAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(null, [task, after])!;

    private static async Task<T> ThenAsync<T>(Task<T> task, Func<object> after)
    {
        await task;
        return (T)after();
    }

    /// <summary>口の結果の型（Task&lt;T&gt; の T）の入れ子 caseName を、値を型で合わせて作る。文字列は値の型（ReceiptErrorCode など）か列挙（UnknownCause）にする。</summary>
    protected static object MakeOutcome(MethodInfo method, string caseName, params object?[] values)
    {
        var baseType = method.ReturnType.GetGenericArguments()[0];
        var type = baseType.GetNestedType(caseName, BindingFlags.Public)
            ?? baseType.Assembly.GetTypes().FirstOrDefault(t => t.Name == caseName && t.IsSubclassOf(baseType))
            ?? throw new Xunit.Sdk.XunitException($"{baseType.Name} に {caseName} がない（設計メモ 12.4・12.7。推測 (6)）。");
        var ctor = type.GetConstructors().FirstOrDefault(c => c.GetParameters().Length == values.Length)
            ?? throw new Xunit.Sdk.XunitException($"{baseType.Name}.{caseName} に引数 {values.Length} 個の構築子がない。");
        var args = ctor.GetParameters().Select((p, i) =>
        {
            var target = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
            return values[i] switch
            {
                null => null,
                string text when target.IsEnum => Enum.Parse(target, text),
                string text when target != typeof(string) => BillingReflection.Make(target, text),
                var v => v,
            };
        }).ToArray();
        return ctor.Invoke(args);
    }

    // ---------- 受付・処方・記録・結び付けの準備 ----------

    private readonly ConcurrentDictionary<Guid, Masters> _masters = new();

    /// <summary>BL-4 の Ready に、医師の記録（ID と確定した版）と、受付を作った予約（あれば）を足したもの。</summary>
    protected sealed record Ready431(Ready R, string RecordId, string RecordVersionId, string? AppointmentId)
    {
        public Setup S => R.S;

        public string PatientId => R.PatientId;

        public string EncounterId => R.EncounterId;

        public Visit AsVisit => new(R.S, R.PatientId, R.ZeroNumber, R.EncounterId, R.Number, RecordId, 0);
    }

    /// <summary>
    /// <see cref="Issue430Base.ReadyAsync"/> と同じ準備（処方を確定 → 記録を確定 → zero なら来院を送って受理、receipt_system ならレセコンの受付を結び付ける）に、
    /// 記録の版の ID を覚える。<paramref name="withAppointment"/> なら、今日の予約から受付を作る（取消で予約が予約済みに戻ることを見る）。
    /// prescriptions の既定は処方1件（1行）。処方のない受付は <c>_ =&gt; []</c>。
    /// </summary>
    protected async Task<Ready431> Ready431Async(string owner = ZeroOwner, Func<Masters, JsonObject[][]>? prescriptions = null, Setup? setup = null, Masters? masters = null,
        int person = 1, string? number = null, bool link = true, bool withAppointment = false, Func<Setup, string, string, Task>? beforeFinalize = null)
    {
        var s = setup ?? await SetUpReceptionAsync();
        var m = masters ?? (setup is not null && _masters.TryGetValue(s.Tenant.Id, out var seeded) ? seeded : await SeedMastersAsync(s.Tenant));
        _masters[s.Tenant.Id] = m; // 同じ医療機関で2回目の準備がマスタを入れ直さないように（入れ直すと一意に当たる。試験の手立ての直し）
        if (setup is null && owner == ReceiptSystemOwner) await SetOwnerAsync(s, ReceiptSystemOwner);
        number ??= NewNumber();
        var p = await PatientAsync(s, person, number);
        var today = await DbTodayAsync();
        string? appointment = null;
        var body = CreateBody(p.PatientId, s);
        if (withAppointment)
        {
            appointment = await SeedBookedAsync(s, p.PatientId, today, "00:00");
            body["appointmentId"] = appointment;
        }

        var e = await CreateOkAsync(s.Clerk, body);
        var (recordId, revision) = await CreateDraftOkAsync(s.Physician, e, p.PatientId);
        revision = await SaveOkAsync(s.Physician, recordId, p.PatientId, e, revision, "咳が続く", "胸部に雑音なし", "架空の評価", "架空の計画");
        var rxs = new List<Rx430>();
        foreach (var lines in (prescriptions ?? (mm => [[OnceLine(mm)]]))(m))
            rxs.Add(await FinalizedRxAsync(s, e, p.PatientId, lines));
        if (beforeFinalize is not null) await beforeFinalize(s, e, p.PatientId); // 記録の確定の前に受付の上で行う操作（病名を付けるなど。#467）
        var finalized = await FinalizeAsync(s.Physician, recordId, p.PatientId, e, revision);
        Assert.True(finalized.StatusCode == HttpStatusCode.OK, $"記録の確定が {(int)finalized.StatusCode}: {await finalized.Content.ReadAsStringAsync(Ct)}");
        var versionId = (string)(await JsonOf(finalized))!["versionId"]!;

        string? visitSubmission = null;
        if (link && owner == ZeroOwner)
        {
            var state = await StateAsync(await SubmitAsync(s.Clerk, e, p.PatientId), HttpStatusCode.OK);
            Assert.True(Status(state) is "accepted" or "accepted_with_warning", $"来院の送信が受理にならない：{state.ToJsonString()}");
            visitSubmission = SubmissionIdOf(state);
        }
        else if (link)
        {
            var visitRef = ReceiptSide(s.Tenant.Id, number, today, p.NameKana, p.BirthDate, "01");
            await AssertStatusAsync(await LinkVisitAsync(s.Clerk, e, p.PatientId, today, visitRef), HttpStatusCode.OK);
        }

        return new Ready431(new Ready(s, m, p.PatientId, p.ZeroNumber, number, today, e, rxs, owner, visitSubmission), recordId, versionId, appointment);
    }

    /// <summary>中途データを送り、受理（など、期待の状態）を確かめて送信の ID を返す。</summary>
    protected static async Task<string> SendMdIdAsync(Ready431 r, params string[] expected)
    {
        var state = await SendMdOkAsync(r.R);
        var wanted = expected.Length == 0 ? ["accepted"] : expected;
        Assert.True(wanted.Contains(Status(state)), $"中途データの送信の状態：期待 {string.Join("/", wanted)}、実際 {state.ToJsonString()}");
        return SubmissionIdOf(state);
    }

    // ---------- 記録の訂正・取消・2件目（record-corrections.md の口。Issue422TestBase と同じ本文） ----------

    /// <summary>記録を訂正して確定し、新しい版の ID を返す（版が1つ増える）。前にやめた訂正があれば attemptNumber を渡す（#1183）。</summary>
    protected async Task<string> CorrectRecordAsync(Ready431 r, string baseVersionId, string text = "訂正した訴え", int attemptNumber = 1)
    {
        var started = await r.S.Physician.PostAsync($"{Rec}/{r.RecordId}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = r.PatientId,
            ["encounterId"] = r.EncounterId,
            ["baseVersionId"] = baseVersionId,
        });
        Assert.True(started.StatusCode == HttpStatusCode.Created, $"訂正の作成が {(int)started.StatusCode}: {await started.Content.ReadAsStringAsync(Ct)}");
        var draft = (await JsonOf(started))!;
        var (revision, versionNumber) = ((int)draft["revision"]!, (int)draft["versionNumber"]!);
        var body = SaveBody(r.PatientId, r.EncounterId, revision, text, "架空の所見", "架空の評価", "架空の計画", await AcceptedAtAsync(r.EncounterId), versionNumber, attemptNumber);
        body["correctionReason"] = "架空の理由：数値の誤記";
        var saved = await SaveAsync(r.S.Physician, r.RecordId, body);
        Assert.True(saved.StatusCode == HttpStatusCode.OK, $"訂正の保存が {(int)saved.StatusCode}: {await saved.Content.ReadAsStringAsync(Ct)}");
        var finalized = await FinalizeAsync(r.S.Physician, r.RecordId, r.PatientId, r.EncounterId, (int)(await JsonOf(saved))!["revision"]!, versionNumber: versionNumber, attemptNumber: attemptNumber);
        Assert.True(finalized.StatusCode == HttpStatusCode.OK, $"訂正の確定が {(int)finalized.StatusCode}: {await finalized.Content.ReadAsStringAsync(Ct)}");
        return (string)(await JsonOf(finalized))!["versionId"]!;
    }

    /// <summary>訂正の下書きを作って保存し、破棄する（確定しない。版も取消も増えない）。</summary>
    protected async Task DraftThenDiscardCorrectionAsync(Ready431 r, string baseVersionId)
    {
        var started = await r.S.Physician.PostAsync($"{Rec}/{r.RecordId}/corrections", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = r.PatientId,
            ["encounterId"] = r.EncounterId,
            ["baseVersionId"] = baseVersionId,
        });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var json = (await JsonOf(started))!;
        var body = SaveBody(r.PatientId, r.EncounterId, (int)json["revision"]!, "保存だけの訂正", "架空の所見", "架空の評価", "架空の計画", await AcceptedAtAsync(r.EncounterId),
            (int)json["versionNumber"]!, (int?)json["attemptNumber"] ?? 1);
        body["correctionReason"] = "架空の理由：書きかけ";
        var saved = await SaveAsync(r.S.Physician, r.RecordId, body);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var discarded = await r.S.Physician.PostAsync($"{Rec}/{r.RecordId}/discard", new JsonObject
        {
            ["patientId"] = r.PatientId,
            ["encounterId"] = r.EncounterId,
            ["versionNumber"] = (int)json["versionNumber"]!,
            ["attemptNumber"] = (int?)json["attemptNumber"] ?? 1,
            ["expectedRevision"] = (int)(await JsonOf(saved))!["revision"]!,
            ["reason"] = "架空の理由：書きかけを捨てる",
        });
        Assert.True(discarded.StatusCode == HttpStatusCode.OK, $"破棄が {(int)discarded.StatusCode}: {await discarded.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>記録の版 versionId を取消する（取消の行が1つ増える）。</summary>
    protected static async Task VoidRecordAsync(Ready431 r, string versionId, string? recordId = null)
    {
        var response = await r.S.Physician.PostAsync($"{Rec}/{recordId ?? r.RecordId}/void", new JsonObject
        {
            ["requestId"] = Guid.NewGuid().ToString(),
            ["patientId"] = r.PatientId,
            ["encounterId"] = r.EncounterId,
            ["versionId"] = versionId,
            ["reason"] = "架空の理由：別の患者の受付に書いた",
        });
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"取消が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    /// <summary>同じ受付に2件目の記録を書いて確定する（確定した版が1つ増える）。(記録の ID, 版の ID) を返す。</summary>
    protected static async Task<(string RecordId, string VersionId)> SecondRecordAsync(Ready431 r)
    {
        var (recordId, revision) = await CreateDraftOkAsync(r.S.Physician, r.EncounterId, r.PatientId);
        revision = await SaveOkAsync(r.S.Physician, recordId, r.PatientId, r.EncounterId, revision, "追加の訴え", "架空の所見", "架空の評価", "架空の計画");
        var response = await FinalizeAsync(r.S.Physician, recordId, r.PatientId, r.EncounterId, revision);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"2件目の記録の確定が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (recordId, (string)(await JsonOf(response))!["versionId"]!);
    }

    protected async Task<DateTimeOffset> AcceptedAtAsync(string encounterId) =>
        (DateTimeOffset)(DateTime)(await ScalarAdminAsync("SELECT accepted_at FROM reception.encounter WHERE id = @i", ("i", Guid.Parse(encounterId))))!;

    /// <summary>
    /// 処方の版 versionId の次の版を、管理用の接続で足す（REQ-405 の訂正はまだないので、prescriptions.md 11.1 の H2 と同じ作り方。推測 (9)）。
    /// 今の確定版の集まり（CurrentVersions）が変わる。新しい版の ID を返す。
    /// </summary>
    protected async Task<string> AddPrescriptionVersionAsync(string versionId)
    {
        var id = Guid.NewGuid();
        await using var admin = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await admin.OpenAsync(Ct);
        await using var insert = new NpgsqlCommand("""
            INSERT INTO orders.prescription_version (id, tenant_id, prescription_id, patient_id, version_number, supersedes_version_id, correction_reason,
                content_id, content_complete, author, finalized_by, finalized_at, finalized_from_revision, finalize_request_id, patient_demographics_version, acknowledged_note_lines)
            SELECT @n, tenant_id, prescription_id, patient_id, version_number + 1, id, '架空の理由：試験の訂正', content_id, content_complete, author, finalized_by, now(),
                finalized_from_revision, gen_random_uuid(), patient_demographics_version, acknowledged_note_lines
            FROM orders.prescription_version WHERE id = @v
            """, admin);
        insert.Parameters.AddWithValue("n", id);
        insert.Parameters.AddWithValue("v", Guid.Parse(versionId));
        Assert.Equal(1, await insert.ExecuteNonQueryAsync(Ct));
        return id.ToString();
    }

    /// <summary>その受付の、今の確定版の処方の版の ID（版に次の版がないもの。取消の表は REQ-405 の後）。</summary>
    protected async Task<IReadOnlyList<Guid>> CurrentPrescriptionVersionsAsync(string encounterId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("""
            SELECT v.id FROM orders.prescription_version v JOIN orders.prescription p ON p.tenant_id = v.tenant_id AND p.id = v.prescription_id
            WHERE p.encounter_id = @e AND NOT EXISTS (SELECT 1 FROM orders.prescription_version s WHERE s.tenant_id = v.tenant_id AND s.supersedes_version_id = v.id)
            ORDER BY v.id
            """, connection);
        command.Parameters.AddWithValue("e", Guid.Parse(encounterId));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var ids = new List<Guid>();
        while (await reader.ReadAsync(Ct)) ids.Add(reader.GetGuid(0));
        return ids;
    }

    // ---------- 口（12.4〜12.6） ----------

    protected static Task<HttpResponseMessage> DeleteMdAsync(Browser browser, string submissionId, string patientId, string encounterId, Guid? key = null) =>
        browser.PostAsync($"{Billing}/{submissionId}/deletions", new JsonObject
        {
            ["patientId"] = patientId,
            ["encounterId"] = encounterId,
            ["idempotencyKey"] = (key ?? Guid.NewGuid()).ToString(),
        });

    protected static Task<HttpResponseMessage> DeleteMdAsync(Ready431 r, string submissionId, Guid? key = null) =>
        DeleteMdAsync(r.S.Clerk, submissionId, r.PatientId, r.EncounterId, key);

    /// <summary>新しい世代の送り直し（今の送信の口に replacesSubmissionId を足す。12.4）。</summary>
    protected static async Task<HttpResponseMessage> ReplaceMdAsync(Browser browser, string encounterId, string patientId, string replaces, Guid? key = null) =>
        await browser.PostAsync(MdPath(encounterId), new JsonObject
        {
            ["patientId"] = patientId,
            ["idempotencyKey"] = (key ?? Guid.NewGuid()).ToString(),
            ["replacesSubmissionId"] = replaces,
            ["expectedContentsVersion"] = await CurrentContentsVersionAsync(browser, encounterId), // 新しい世代でも必須（#543。14.5）
        });

    protected static Task<HttpResponseMessage> ReplaceMdAsync(Ready431 r, string replaces, Guid? key = null) =>
        ReplaceMdAsync(r.S.Clerk, r.EncounterId, r.PatientId, replaces, key);

    /// <summary>「直した」の本文に付ける、見た内容の印の項目の名前（#1327。設計担当の答えの2節）。</summary>
    protected const string ExpectedCorrectionVersion = "expectedCorrectionContentsVersion";

    /// <summary>台帳の応答の一番外側の、見た内容の印の項目の名前（#1327）。</summary>
    protected const string CorrectionVersion = "correctionContentsVersion";

    /// <summary>
    /// 「直した」の記録（12.5）。<c>fixed_at_receipt</c> では、送る直前に台帳を読み、その印を付ける（#1327。<see cref="CurrentCorrectionVersionAsync"/>）。
    /// 「見た後に変わった」ことを確かめる試験は、この補助を使わず印を自分で渡す（Issue1327CorrectionContentsVersionTests）。
    /// </summary>
    protected static async Task<HttpResponseMessage> ResolveAsync(Browser browser, string encounterId, string patientId, string kind, string? submissionId, string? note = null, Guid? key = null)
    {
        var body = new JsonObject
        {
            ["patientId"] = patientId,
            ["kind"] = kind,
            ["submissionId"] = submissionId,
            ["note"] = note,
            ["idempotencyKey"] = (key ?? Guid.NewGuid()).ToString(),
        };
        if (kind == "fixed_at_receipt" && await CurrentCorrectionVersionAsync(browser, encounterId) is { } version) body[ExpectedCorrectionVersion] = version;
        return await browser.PostAsync($"{Enc}/{encounterId}/billing-manual-resolutions", body);
    }

    /// <summary>
    /// 台帳の応答の印（#1327）。台帳を読めない（401・403・404 など）・応答に項目がない（#1327 の実装の前。今の口は知らない項目を 400 で断る）なら null（本文に付けない）。
    /// 印が <c>null</c>（記録の基準の送信がない）なら <see cref="ShapeOnlyContentsVersion"/>。
    /// </summary>
    protected static async Task<string?> CurrentCorrectionVersionAsync(Browser browser, string encounterId)
    {
        var ledger = await GetBillingAsync(browser, encounterId);
        if (ledger.StatusCode != HttpStatusCode.OK) return null;
        return (await JsonOf(ledger))!.AsObject().TryGetPropertyValue(CorrectionVersion, out var version) ? (string?)version ?? ShapeOnlyContentsVersion : null;
    }

    protected static Task<HttpResponseMessage> FixedAtReceiptAsync(Ready431 r, string submissionId, string? note = null) =>
        ResolveAsync(r.S.Clerk, r.EncounterId, r.PatientId, "fixed_at_receipt", submissionId, note);

    protected static async Task FixedAtReceiptOkAsync(Ready431 r, string submissionId, string? note = null)
    {
        var response = await FixedAtReceiptAsync(r, submissionId, note);
        Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created, $"「レセコンで直した」の記録が {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    protected static Task<HttpResponseMessage> CancelReceiptVisitAsync(Browser browser, string encounterId, string patientId, string? reason = "架空の理由：別の患者で受け付けた", Guid? key = null) =>
        browser.PostAsync($"{Enc}/{encounterId}/receipt-visit-cancellations", new JsonObject
        {
            ["patientId"] = patientId,
            ["reason"] = reason,
            ["idempotencyKey"] = (key ?? Guid.NewGuid()).ToString(),
        });

    protected static Task<HttpResponseMessage> CancelReceiptVisitAsync(Ready431 r, Guid? key = null) =>
        CancelReceiptVisitAsync(r.S.Clerk, r.EncounterId, r.PatientId, key: key);

    // ---------- 印と状態の読み方（推測 (1)・(2)） ----------

    /// <summary>
    /// 印の部分（records・prescriptions・diseases を並べ替えたもの。印がなければ null）。GET の state と受付一覧の行の billing が同じ値であることも確かめる。
    /// </summary>
    protected static async Task<string[]?> ChangedPartsAsync(Browser browser, string encounterId)
    {
        var state = (await GetBillingOkAsync(browser, encounterId))["state"];
        var row = RowOf(await ListAsync(browser), encounterId) ?? throw new Xunit.Sdk.XunitException("受付一覧に受付がない");
        var fromState = Parts(state?["changedAfterSubmission"]);
        var fromList = Parts(row["billing"]?["changedAfterSubmission"]);
        Assert.True(Same(fromState, fromList), $"受付一覧の印 {Show(fromList)} と画面B の印 {Show(fromState)} が違う");
        if (state is not null && state["changedAfterSubmission"] is JsonObject changed)
            Assert.True(changed["lastChangedAt"] is not null, "印に lastChangedAt がない（12.3 の4）");
        return fromState;
    }

    protected static Task<string[]?> ChangedPartsAsync(Ready431 r) => ChangedPartsAsync(r.S.Clerk, r.EncounterId);

    private static string[]? Parts(JsonNode? changed) =>
        changed is JsonObject o ? (o["parts"]?.AsArray().Select(x => (string)x!).Order(StringComparer.Ordinal).ToArray() ?? []) : null;

    private static bool Same(string[]? a, string[]? b) => a is null ? b is null : b is not null && a.SequenceEqual(b);

    protected static string Show(string[]? parts) => parts is null ? "（印なし）" : $"[{string.Join(",", parts)}]";

    protected static void AssertParts(string[]? actual, string what, params string[] expected)
    {
        if (expected.Length == 0)
        {
            Assert.True(actual is null, $"{what}：印が出ないはずが {Show(actual)}");
            return;
        }

        Assert.True(actual is not null && actual.SequenceEqual(expected.Order(StringComparer.Ordinal)), $"{what}：期待 {Show(expected)}、実際 {Show(actual)}");
    }

    /// <summary>中途データの状態の削除の状態（推測 (2)）。削除がなければ null。</summary>
    protected static string? DeletionStatusOf(JsonNode? medicalData) => medicalData?["deletion"] switch
    {
        null => null,
        JsonValue v => (string?)v,
        JsonObject o => (string?)o["status"],
        _ => null,
    };

    protected static async Task<string?> DeletionStatusAsync(Ready431 r) => DeletionStatusOf(await ScreenMdStateAsync(r.S.Clerk, r.EncounterId));

    // ---------- 台帳（管理用の接続） ----------

    /// <summary>その受付の中途データの送信の ID（世代の順）。</summary>
    protected async Task<IReadOnlyList<string>> MdGenerationsAsync(string encounterId)
    {
        await using var connection = new NpgsqlConnection(Root.Database.AdminConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT id::text FROM billing_link.submission WHERE encounter_id = @e AND kind = 'medical_data' ORDER BY generation", connection);
        command.Parameters.AddWithValue("e", Guid.Parse(encounterId));
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var ids = new List<string>();
        while (await reader.ReadAsync(Ct)) ids.Add(reader.GetString(0));
        return ids;
    }

    /// <summary>中途データの送信 target を消す削除の送信の ID（なければ null）。</summary>
    protected async Task<string?> DeletionOfAsync(string target) =>
        (string?)await ScalarAdminAsync("SELECT id::text FROM billing_link.submission WHERE kind = 'medical_data_deletion' AND target_submission_id = @s", ("s", Guid.Parse(target)));

    /// <summary>その受付のレセコンの受付の取消の送信の ID（なければ null）。</summary>
    protected async Task<string?> CancellationOfAsync(string encounterId) =>
        (string?)await ScalarAdminAsync("SELECT id::text FROM billing_link.submission WHERE kind = 'visit_cancellation' AND encounter_id = @e", ("e", Guid.Parse(encounterId)));

    protected Task<long> KindCountAsync(TestTenant tenant, string kind) =>
        AdminCountAsync("SELECT count(*) FROM billing_link.submission WHERE tenant_id = @t AND kind = @k", ("t", tenant.Id), ("k", kind));

    protected Task<long> ManualResolutionsAsync(TestTenant tenant) =>
        AdminCountAsync("SELECT count(*) FROM billing_link.manual_resolution WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>最後の試行の (mode, outcome)（結果がなければ outcome は null）。</summary>
    protected async Task<(string Mode, string? Outcome)> LastAttemptAsync(string submissionId)
    {
        var ledger = await MdLedgerAsync(submissionId);
        Assert.NotEmpty(ledger);
        return (ledger[^1].Mode, ledger[^1].Outcome);
    }

    /// <summary>何も書かれていないことの確かめ：BL-4 の数に、削除・取消の送信の数と「直した」の記録の数、受付の状態を足したもの。</summary>
    protected async Task<string> Written431Async(TestTenant tenant) =>
        string.Join(",", await MdWrittenAsync(tenant)) + "|" + await KindCountAsync(tenant, "medical_data_deletion") + "|" + await KindCountAsync(tenant, "visit_cancellation")
        + "|" + await ManualResolutionsAsync(tenant)
        + "|" + await ScalarAdminAsync("SELECT string_agg(encounter_id::text || '=' || status, ';' ORDER BY encounter_id) FROM reception.encounter_state WHERE tenant_id = @t", ("t", tenant.Id));

    protected async Task<string?> EncounterStatusAsync(string encounterId) =>
        (string?)await ScalarAdminAsync("SELECT status FROM reception.encounter_state WHERE encounter_id = @i", ("i", Guid.Parse(encounterId)));

    /// <summary>模擬の相手に、その受付のレセコンの受付がまだあるか（鍵で照会。部品の包みを通さない）。</summary>
    protected async Task<bool> ReceiptVisitAliveAsync(Ready431 r) =>
        (await new MockHandle(MockObject()).Adapter.FindAsync(r.S.Tenant.Id, r.R.Number, r.R.Today, "01", Ct)).IsFound;
}
