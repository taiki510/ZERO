using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Zero.Kernel.Identifiers;
using Zero.Modules.BillingLink;

namespace Zero.ReceiptSystem.Mock;

/// <summary>
/// 模擬の相手（docs/specs/visit-flow.md 7.5、billing-link.md 10節）。同じプロセスの中の、記憶の中だけのレセコン。アプリを起動し直すと消える（開発と試験の道具）。
/// <list type="bullet">
/// <item>記憶は医療機関ごと。キーは「患者番号・診療日・診療科」。同じキーの二つ目は二重登録の疑い（<c>Unknown(DuplicateSuspected, "16")</c>。ORCA のエラー16 に倣う）。</item>
/// <item>相手の識別子は <c>yyyyMMdd-NNNNN</c>（診療日と、医療機関・診療日ごとの通し番号5桁）。</item>
/// <item>故障は患者番号の決まった値で起こす（制御用の API は作らない。10.2 の表）。「1回目」は医療機関・患者番号・操作の種類（送信か照会か）ごとに数える。</item>
/// <item>取り消しの合図に従う（待つ振る舞いは合図で <see cref="OperationCanceledException"/> を投げる。合図の後に新しく受け付けない）。</item>
/// <item>入力と応答をログに出さない。例外の文言に患者番号・送った値を入れない（9節）。</item>
/// </list>
/// 試験のコードからだけ使う口（<see cref="Received"/>・<see cref="PendingCalls"/>・<see cref="Reset"/>）を持つ。HTTP の API にしない。
/// 全体を空にする Reset() は作らない（並行に走るほかの試験の記憶と数を消すため。10.1）。
/// </summary>
public sealed class MockReceiptSystem : IReceiptSystemAdapter
{
    private readonly ConcurrentDictionary<TenantId, TenantMemory> _tenants = new();

    public async Task<ReceiptSubmitOutcome> SubmitVisitAsync(ReceiptVisitSubmission submission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(submission);
        cancellationToken.ThrowIfCancellationRequested(); // 合図の後に相手へ新しく送り始めない（10.3 の C9）
        var number = submission.Patient.Value ?? throw new ArgumentException("患者番号が検証を経ていません。", nameof(submission));
        var memory = For(submission.Tenant);

        if (InRange(number, "9901"))
        {
            await memory.StallAsync(cancellationToken); // いつも：記憶に残さず、合図まで応答しない
        }

        if (InRange(number, "9902"))
        {
            return new ReceiptSubmitOutcome.NotDelivered(); // いつも：つながらない
        }

        switch (number)
        {
            case "99003":
                return new ReceiptSubmitOutcome.Rejected(Code("E99"));
            case "99009":
                return new ReceiptSubmitOutcome.Rejected(Code("E10")); // 相手にその患者番号の患者がいない
        }

        if (memory.IsFirst(number, Operation.Send))
        {
            switch (number)
            {
                case "99001":
                    memory.Remember(submission); // 届いたのに応答がない
                    await memory.StallAsync(cancellationToken);
                    break;
                case "99002":
                    await memory.StallAsync(cancellationToken); // 届いていない
                    break;
                case "99004":
                    return new ReceiptSubmitOutcome.NotDelivered();
                case "99005":
                    return new ReceiptSubmitOutcome.OtherTerminalInUse(Code("90"));
                case "99006":
                    throw new InvalidOperationException("模擬の相手の故障（試験の値。部品が例外を投げる）");
                case "99007":
                    memory.Remember(submission);
                    return new ReceiptSubmitOutcome.Unknown(UnknownCause.Timeout, null);
                case "99008":
                    return new ReceiptSubmitOutcome.AuthFailure(null);
            }
        }

        if (submission.FinalizedRecordCount <= 0)
        {
            return new ReceiptSubmitOutcome.Rejected(Code("E01")); // 確定した記録のない送信（ZERO の守りが外れたときに気づくため）
        }

        return memory.Remember(submission) is { } reference
            ? new ReceiptSubmitOutcome.Accepted(reference)
            : new ReceiptSubmitOutcome.Unknown(UnknownCause.DuplicateSuspected, Code("16"));
    }

    public async Task<ReceiptInquiryOutcome> FindVisitAsync(ReceiptVisitQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();
        var number = query.Patient.Value ?? throw new ArgumentException("患者番号が検証を経ていません。", nameof(query));
        var memory = For(query.Tenant);

        if (InRange(number, "9901"))
        {
            await memory.StallAsync(cancellationToken);
        }

        if (number == "99007" && memory.IsFirst(number, Operation.Find))
        {
            return new ReceiptInquiryOutcome.Unknown(UnknownCause.Timeout, null);
        }

        return memory.Find(number, query.ServiceDate, query.Department.Value) is { } reference
            ? new ReceiptInquiryOutcome.Found(reference)
            : new ReceiptInquiryOutcome.NotFound();
    }

    /// <summary>その医療機関で受け付けた来院の一覧の写し（試験のコードからだけ使う）。</summary>
    public IReadOnlyList<ReceivedVisit> Received(TenantId tenant) => For(tenant).Snapshot();

    /// <summary>その医療機関で、今、取り消しの合図を待って止まっている呼び出しの数（試験のコードからだけ使う）。</summary>
    public int PendingCalls(TenantId tenant) => For(tenant).Pending;

    /// <summary>その医療機関の記憶と「1回目」の数だけを空にする（試験のコードからだけ使う）。ほかの医療機関には触れない。</summary>
    public void Reset(TenantId tenant) => For(tenant).Clear();

    private TenantMemory For(TenantId tenant) => _tenants.GetOrAdd(tenant, _ => new TenantMemory());

    /// <summary>範囲の値（例：接頭 "9901" なら 99010〜99019）。</summary>
    private static bool InRange(string number, string prefix) =>
        number.Length == 5 && number.StartsWith(prefix, StringComparison.Ordinal) && char.IsAsciiDigit(number[4]);

    private static ReceiptErrorCode Code(string text) =>
        ReceiptErrorCode.TryParse(text, out var code) ? code : throw new InvalidOperationException("模擬の相手の符号の形が誤っています。");

    private enum Operation
    {
        Send,
        Find,
    }

    private sealed class TenantMemory
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<(string Number, DateOnly Date, string Department), ReceivedVisit> _visits = [];
        private readonly HashSet<(string Number, Operation Operation)> _seen = [];
        private readonly Dictionary<DateOnly, int> _serials = [];
        private int _pending;

        public int Pending => Volatile.Read(ref _pending);

        /// <summary>この患者番号・操作の種類の1回目なら true（数えるのは「1回目」の値だけ。呼んだ時点で数える）。</summary>
        public bool IsFirst(string number, Operation operation)
        {
            lock (_gate)
            {
                return _seen.Add((number, operation));
            }
        }

        /// <summary>来院を記憶に残して相手の識別子を返す。同じキーが既にあれば何もせず null（二重登録の疑い）。</summary>
        public ExternalVisitRef? Remember(ReceiptVisitSubmission submission)
        {
            var key = (submission.Patient.Value, submission.ServiceDate, submission.Department.Value);
            lock (_gate)
            {
                if (_visits.ContainsKey(key))
                {
                    return null;
                }

                var serial = _serials.TryGetValue(submission.ServiceDate, out var last) ? last + 1 : 1;
                _serials[submission.ServiceDate] = serial;
                var text = string.Create(CultureInfo.InvariantCulture, $"{submission.ServiceDate:yyyyMMdd}-{serial:D5}");
                var reference = ExternalVisitRef.TryParse(text, out var parsed) ? parsed : throw new InvalidOperationException("模擬の相手の識別子の形が誤っています。");
                _visits[key] = new ReceivedVisit(
                    submission.EncounterValue, submission.Patient, submission.ServiceDate, submission.VisitTime, submission.Department, submission.AttendingPhysician,
                    submission.Physician, submission.VisitKind, submission.FinalizedRecordCount, reference);
                return reference;
            }
        }

        public ExternalVisitRef? Find(string number, DateOnly date, string department)
        {
            lock (_gate)
            {
                return _visits.TryGetValue((number, date, department), out var visit) ? visit.Reference : null;
            }
        }

        public IReadOnlyList<ReceivedVisit> Snapshot()
        {
            lock (_gate)
            {
                // 受け取った順に返す（相手の識別子は「診療日-通し番号」なので、その文字の順が受け取った順。辞書の並びに頼らない）。
                return [.. _visits.Values.OrderBy(v => v.Reference.Value, StringComparer.Ordinal)];
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _visits.Clear();
                _seen.Clear();
            }
        }

        /// <summary>取り消しの合図まで応答しない（止まっている間は数える）。合図で <see cref="OperationCanceledException"/>。</summary>
        public async Task StallAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _pending);
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref _pending);
            }
        }
    }
}

/// <summary>
/// 模擬の相手が受け付けた来院（試験が、送った値が受付・対応の値と一致することを確かめるため。visit-flow.md 7.5）。
/// ToString は受付のIDだけを出す（患者番号をログに出さない。billing-link.md 9節）。
/// </summary>
/// <param name="Encounter">ZERO の受付IDの中身（模擬の相手は Reception の型を参照しない。visit-flow.md 4.1）。</param>
/// <param name="VisitTime">受け取った受付時刻（billing-link-m3.md 5節）。</param>
/// <param name="Physician">受け取った医師コード（billing-link-m3.md 5節）。</param>
public sealed record ReceivedVisit(
    Guid Encounter, ExternalPatientNumber Patient, DateOnly ServiceDate, TimeOnly VisitTime, ReceiptDepartmentCode Department, StaffId AttendingPhysician,
    ReceiptPhysicianCode Physician, ReceiptVisitKind VisitKind, int FinalizedRecordCount, ExternalVisitRef Reference)
{
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Encounter = ").Append(Encounter); // 受付のIDだけ（患者番号・診療日・受付時刻・診療科・医師コード・相手の識別子は出さない）
        return true;
    }
}
