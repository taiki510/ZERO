using System.Collections.Concurrent;
using System.Net;
using System.Reflection;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// #1636 の A：送信・時間切れ（遅れて届く）・照会・送り直し・削除・取消・相手の側での患者の変更を、乱数（種を固定）の順に並べても成り立つべきこと（design-and-verification.md 3.5）。
/// 操作ごとに確かめること：
/// (1) 相手の患者が ZERO と違う間に、ZERO が来院・中途データを送らない（HZ-106）。
/// (2) 1つの受付に、相手の受付・中途データが2つできない。届いたか分からない送信が残っている間の次の送信も、2つ目として数える（HZ-107）。
/// (3) 相手に受付が残っている（遅れて届くものを含む）のに、取消が「取消済み」にならない（HZ-123）。
/// 先に、どの操作も1回は起きる決まった並びを流してから、乱数の並びを流す（起きない操作があるまま通らないように、終わりで回数も確かめる）。
/// </summary>
public sealed class Issue1636OrderTests : Issue1636Base
{
    private const int Steps = 90;

    protected override string InquiryHold => "00:01:00";

    private static readonly string[] Operations =
    [
        "送信", "送信（遅れて届く）", "照会", "送り直し", "送り直し（遅れて届く）", "中途の送信", "中途の送信（遅れて届く）", "中途の照会", "中途の送り直し", "中途の削除",
        "記録の取消", "取消", "取消（遅れて届く）", "取消の照会", "60秒たつ", "相手の患者が別人になる", "相手の患者が戻る",
    ];

    /// <summary>決まった並び（受付の番号, 操作）。遅れて届く送信の直後の照会と、別人の間の送信を必ず通る。</summary>
    private static readonly (int Who, string Op)[] Opening =
    [
        (0, "相手の患者が別人になる"), (0, "送信"), (0, "相手の患者が戻る"), (0, "送信（遅れて届く）"), (0, "照会"), (0, "送り直し"), (0, "60秒たつ"), (0, "照会"),
        (0, "中途の送信（遅れて届く）"), (0, "中途の照会"), (0, "中途の送り直し"), (0, "60秒たつ"), (0, "中途の照会"), (0, "相手の患者が別人になる"), (0, "中途の削除"),
        (0, "記録の取消"), (0, "取消（遅れて届く）"), (0, "取消の照会"), (0, "60秒たつ"), (0, "取消の照会"),
        (1, "送信"), (1, "相手の患者が別人になる"), (1, "中途の送信"), (1, "相手の患者が戻る"), (1, "中途の送信"), (1, "中途の削除"), (1, "記録の取消"), (1, "取消"),
    ];

    private sealed class Model(Ready431 r, int person)
    {
        public Ready431 R { get; } = r;
        public int Person { get; } = person;
        public bool Stranger { get; set; }
        /// <summary>記録を取り消した（記録のある受付は、レセコンの受付を取り消せない）。</summary>
        public bool Voided { get; set; }
        public int Visits { get; set; }
        public int MedicalData { get; set; }
        /// <summary>まだ相手に届いていない（60秒たつと届く）呼び出し。</summary>
        public List<(string Method, Func<Task<string>> Arrive)> Late { get; } = [];
    }

    private readonly ConcurrentQueue<string> _violations = new();
    private readonly Dictionary<string, int> _done = [];

    private void Count(string what) => _done[what] = _done.GetValueOrDefault(what) + 1;

    [Theory]
    [InlineData(1636)]
    [InlineData(20270102)]
    [Trait("Status", "Pending")]
    [Trait("Req", "REQ-501-1")]
    [Trait("Req", "REQ-503-3")]
    [Trait("Hazard", "HZ-106")]
    [Trait("Hazard", "HZ-107")]
    public async Task Any_order_of_sends_timeouts_inquiries_resends_deletions_cancellations_and_patient_changes_keeps_the_right_patient_and_one_visit(int seed)
    {
        var s = await SetUpReceptionAsync();
        var all = new List<Model>();
        for (var i = 1; i <= 5; i++) all.Add(new Model(await Ready431Async(setup: s, person: i, link: false), i));
        PatientInquiry = (m, _, _) =>
        {
            var number = AskedNumbers.Last()!;
            var who = all.Single(x => x.R.R.Number == number);
            return FoundTask(m, number, who.Stranger ? StrangerKana : KanaOf(who.Person), BirthOf(who.Person), "male");
        };
        var random = new Random(seed);
        var history = new List<string>();
        foreach (var (who, op) in Opening.Concat(Enumerable.Range(0, Steps).Select(_ => (random.Next(all.Count), Operations[random.Next(Operations.Length)]))))
        {
            history.Add($"{who}:{op}");
            await DoAsync(all[who], op);
            string Where() => $"種 {seed}、{history.Count} 番目：{string.Join(" → ", history)}";
            Assert.True(_violations.IsEmpty, $"{string.Join("／", _violations)}（{Where()}）");
            foreach (var m in all)
            {
                Assert.True(m.Visits <= 1 && m.MedicalData <= 1, $"受付{all.IndexOf(m)}に相手の受付 {m.Visits}・中途データ {m.MedicalData}（{Where()}）");
                if (await CancellationOfAsync(m.R.EncounterId) is { } cancellation && (await AttemptsOfAsync(cancellation)).Any(a => a.Outcome == "cancelled"))
                    Assert.True(m.Visits == 0 && m.Late.All(l => l.Method != "SubmitVisitAsync"), $"受付{all.IndexOf(m)}が相手に残るのに取消済み（{Where()}）");
            }
        }

        foreach (var what in new[] { "来院の受理", "中途の受理", "別人で断る", "早すぎる照会で断る", "照会した", "遅れて届いた", "削除した", "取消した" })
            Assert.True(_done.GetValueOrDefault(what) >= 1, $"「{what}」が1回も起きていない（試験が空振りになる）：{string.Join("、", _done)}");
    }

    private async Task DoAsync(Model m, string op)
    {
        var (s, r) = (m.R.S, m.R);
        var late = op.EndsWith("（遅れて届く）", StringComparison.Ordinal);
        foreach (var method in new[] { "SubmitVisitAsync", "SubmitMedicalDataAsync", "DeleteMedicalDataAsync", "CancelVisitAsync" }) Next(method, (mi, a, inner) => Call(m, late, mi, a, inner));
        try
        {
            var visit = await IdAsync(m, "visit_registration");
            var md = await IdAsync(m, "medical_data");
            var response = op switch
            {
                "送信" or "送信（遅れて届く）" => await SubmitAsync(s.Clerk, r.EncounterId, r.PatientId),
                "照会" when visit is not null => await InquireAsync(s.Clerk, visit, r.PatientId, r.EncounterId),
                "送り直し" or "送り直し（遅れて届く）" when visit is not null => await ResendAsync(s.Clerk, visit, r.PatientId, r.EncounterId),
                "中途の送信" or "中途の送信（遅れて届く）" => await SendMdAsync(r.R),
                "中途の照会" when md is not null => await InquireAsync(s.Clerk, md, r.PatientId, r.EncounterId),
                "中途の送り直し" when md is not null => await ResendAsync(s.Clerk, md, r.PatientId, r.EncounterId),
                "中途の削除" when md is not null => await DeleteMdAsync(r, md),
                "取消" or "取消（遅れて届く）" => await CancelReceiptVisitAsync(r),
                "取消の照会" when await CancellationOfAsync(r.EncounterId) is { } c => await InquireAsync(s.Clerk, c, r.PatientId, r.EncounterId),
                _ => null,
            };
            if (response is not null) await NoteAsync(response, op);
            if (op == "60秒たつ") await PassAsync(m);
            if (op == "記録の取消" && !m.Voided)
            {
                await VoidRecordAsync(r, r.RecordVersionId);
                m.Voided = true;
            }

            if (op == "相手の患者が別人になる") m.Stranger = true;
            if (op == "相手の患者が戻る") m.Stranger = false;
        }
        finally
        {
            ClearScripts();
        }
    }

    private async Task<string?> IdAsync(Model m, string kind)
    {
        var rows = (await SubmissionsOfAsync(m.R.EncounterId)).Where(x => x.Kind == kind).ToList();
        return rows.Count == 0 ? null : rows.OrderBy(x => x.Generation).Last().Id.ToString();
    }

    private async Task NoteAsync(HttpResponseMessage response, string op)
    {
        Assert.True((int)response.StatusCode < 500, $"{op} が {(int)response.StatusCode}");
        var text = await response.Content.ReadAsStringAsync(Ct);
        if (text.Contains("receipt-patient-identity-mismatch", StringComparison.Ordinal)) Count("別人で断る");
        if (text.Contains("inquiry-too-early", StringComparison.Ordinal)) Count("早すぎる照会で断る");
        if (response.StatusCode == HttpStatusCode.OK && op.Contains("照会", StringComparison.Ordinal)) Count("照会した");
    }

    /// <summary>60秒たつ：遅れていた呼び出しが相手に届き、その後で、その受付の試行が全部60秒前のものになる。</summary>
    private async Task PassAsync(Model m)
    {
        foreach (var (method, arrive) in m.Late.ToList())
        {
            m.Late.Remove((method, arrive));
            Arrived(m, method, await arrive());
            Count("遅れて届いた");
        }

        await ExecAdminAsync("UPDATE billing_link.submission_attempt a SET started_at = started_at - interval '60 seconds' FROM billing_link.submission s WHERE s.id = a.submission_id AND s.encounter_id = @e",
            ("e", Guid.Parse(m.R.EncounterId)));
    }

    private void Arrived(Model m, string method, string outcome)
    {
        switch (method, outcome)
        {
            case ("SubmitVisitAsync", "Accepted" or "AcceptedWithWarning"): m.Visits++; Count("来院の受理"); break;
            case ("SubmitMedicalDataAsync", "Accepted" or "AcceptedWithWarning"): m.MedicalData++; Count("中途の受理"); break;
            case ("DeleteMedicalDataAsync", "Deleted"): m.MedicalData = 0; Count("削除した"); break;
            case ("CancelVisitAsync", "Cancelled"): m.Visits = 0; Count("取消した"); break;
        }
    }

    private object Call(Model m, bool late, MethodInfo method, object?[] args, object? inner)
    {
        if (method.Name.StartsWith("Submit", StringComparison.Ordinal))
        {
            if (m.Stranger) _violations.Enqueue($"相手の患者が別人の間に {method.Name}");
            var already = (method.Name == "SubmitVisitAsync" ? m.Visits : m.MedicalData) + m.Late.Count(l => l.Method == method.Name);
            if (already > 0) _violations.Enqueue($"前の送信が済んだか分からないのに、2つ目の {method.Name}");
        }

        if (late)
        {
            var plain = args.Select(a => a is CancellationToken ? CancellationToken.None : a).ToArray();
            m.Late.Add((method.Name, async () =>
            {
                var task = (Task)Pass(method, plain, inner)!;
                await task;
                return task.GetType().GetProperty("Result")!.GetValue(task)!.GetType().Name;
            }));
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(null, [MakeOutcome(method, "Unknown", "Timeout", null)])!;
        }

        return Mapped(method, Pass(method, args, inner)!, outcome =>
        {
            Arrived(m, method.Name, outcome.GetType().Name);
            return outcome;
        });
    }
}
