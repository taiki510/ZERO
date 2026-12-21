using System.Collections.Concurrent;
using System.Text;
using Zero.Kernel.Identifiers;
using Zero.Modules.BillingLink;

namespace Zero.ReceiptSystem.Mock;

/// <summary>
/// 模擬の相手の中途データ（docs/specs/billing-medical-data.md 5.2）。医療機関ごとに「受け付けた中途データ」を記憶に持つ。
/// <list type="bullet">
/// <item>同じ患者番号・診療日・診療科の中途データ（削除済みを除く。会計済み・手で入れたものも含む）があれば <c>Unknown(DuplicateSuspected, "80")</c>（エラー80）。</item>
/// <item>明細（薬・病名・検査・栄養指導）がどれも空の送信は <c>Rejected("E02")</c>（ZERO が空の中途データを送らないことの守りが外れたら気づくため）。
/// 病名だけ（BL-4b）・検査か栄養指導だけ（#543 の C18）の送信は受け付ける。</item>
/// <item>明細は量の型のまま記憶する（基準・単位を変えない。組C の C15）。模擬はどの明細も表せる。</item>
/// <item>故障は患者番号で起こす（<see cref="MockReceiptSystemControl.Arrange"/> の (a)〜(f)）。「1回目」は医療機関・患者番号・操作ごとに数える。</item>
/// </list>
/// </summary>
public sealed partial class MockReceiptSystem
{
    private readonly ConcurrentDictionary<TenantId, MedicalMemory> _medical = new();

    internal MedicalMemory Medical(TenantId tenant) => _medical.GetOrAdd(tenant, _ => new MedicalMemory());

    public Task<ReceiptMedicalDataOutcome> SubmitMedicalDataAsync(ReceiptMedicalDataSubmission submission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(submission);
        cancellationToken.ThrowIfCancellationRequested(); // 合図の後に相手へ新しく送り始めない（10.3 の C9）
        var number = submission.Patient.Value ?? throw new ArgumentException("患者番号が検証を経ていません。", nameof(submission));
        var memory = Medical(submission.Tenant);
        var fault = memory.FaultOf(number);

        // 薬・病名・検査・栄養指導のどれもない送信だけを拒む（検査か栄養指導だけの中途データは受け付ける。組C の C18、#543 の 12.9）。
        if ((submission.Drugs is null || submission.Drugs.Count == 0) && (submission.Diseases is null || submission.Diseases.Count == 0)
            && (submission.Labs is null || submission.Labs.Count == 0) && (submission.Nutrition is null || submission.Nutrition.Count == 0))
        {
            return Task.FromResult<ReceiptMedicalDataOutcome>(new ReceiptMedicalDataOutcome.Rejected(Code("E02")));
        }

        if (submission.Physician.Value is not { } physician)
        {
            return Task.FromResult<ReceiptMedicalDataOutcome>(new ReceiptMedicalDataOutcome.Rejected(Code("03")));
        }

        var known = For(submission.Tenant).Known ?? _everyTenant;
        if (submission.Department.Value is not { } department || !known.Departments.Contains(department))
        {
            return Task.FromResult<ReceiptMedicalDataOutcome>(new ReceiptMedicalDataOutcome.Rejected(Code("13")));
        }

        if (!known.Physicians.Contains(physician))
        {
            return Task.FromResult<ReceiptMedicalDataOutcome>(new ReceiptMedicalDataOutcome.Rejected(Code("14")));
        }

        var first = memory.IsFirst(number, "send");
        if (first && fault == MockReceiptFault.MedicalDataLostTimeout)
        {
            return Task.FromResult<ReceiptMedicalDataOutcome>(new ReceiptMedicalDataOutcome.Unknown(UnknownCause.Timeout, null)); // 届いていない
        }

        if (memory.Remember(submission) is not { } reference)
        {
            return Task.FromResult<ReceiptMedicalDataOutcome>(new ReceiptMedicalDataOutcome.Unknown(UnknownCause.DuplicateSuspected, Code("80")));
        }

        ReceiptMedicalDataOutcome outcome = (first, fault) switch
        {
            (true, MockReceiptFault.MedicalDataStoredThenTimeout) => new ReceiptMedicalDataOutcome.Unknown(UnknownCause.Timeout, null), // 届いたのに応答がない
            (_, MockReceiptFault.MedicalDataAcceptedWithWarning) => new ReceiptMedicalDataOutcome.AcceptedWithWarning(reference, Code("W01")),
            (_, MockReceiptFault.MedicalDataPartialDrugsOnly) => new ReceiptMedicalDataOutcome.Partial(reference, MedicalDataPart.Drugs),
            (_, MockReceiptFault.MedicalDataPartialDiseasesOnly) => new ReceiptMedicalDataOutcome.Partial(reference, MedicalDataPart.Diseases),
            _ => new ReceiptMedicalDataOutcome.Accepted(reference),
        };
        return Task.FromResult(outcome);
    }

    public Task<ReceiptMedicalDataListOutcome> FindMedicalDataAsync(ReceiptMedicalDataQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();
        var memory = Medical(query.Tenant);
        if (memory.ListFailure(query.Patient.Value, query.ServiceDate, query.Department.Value) is { } cause)
        {
            return Task.FromResult<ReceiptMedicalDataListOutcome>(new ReceiptMedicalDataListOutcome.Unknown(cause, null));
        }

        return Task.FromResult<ReceiptMedicalDataListOutcome>(new ReceiptMedicalDataListOutcome.Listed(memory.List(query.Patient.Value, query.ServiceDate, query.Department.Value)));
    }

    public Task<ReceiptMedicalDataDeleteOutcome> DeleteMedicalDataAsync(ReceiptMedicalDataDeletion deletion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(deletion);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Medical(deletion.Tenant).Delete(deletion.Reference.Value, deletion.Patient.Value, deletion.ServiceDate, deletion.Department.Value));
    }

    public Task<ReceiptMarkOutcome> MarkAwaitingBillingAsync(ReceiptVisitMark mark, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mark);
        cancellationToken.ThrowIfCancellationRequested();
        var number = mark.Patient.Value ?? throw new ArgumentException("患者番号が検証を経ていません。", nameof(mark));
        var memory = Medical(mark.Tenant);
        if (memory.FaultOf(number) == MockReceiptFault.AwaitingBillingMarkUnknown && memory.IsFirst(number, "mark"))
        {
            return Task.FromResult<ReceiptMarkOutcome>(new ReceiptMarkOutcome.Unknown(UnknownCause.Timeout, null));
        }

        memory.Mark(mark);
        return Task.FromResult<ReceiptMarkOutcome>(new ReceiptMarkOutcome.Marked());
    }

    /// <summary>
    /// レセコンの受付の取消（billing-link-m3.md 12.7 の組C の C16）。この医療機関の取り消されていない受付を識別子で取り消す。なければ NotFound。
    /// その受付の鍵（患者番号・診療日・診療科）に削除していない中途データがあれば Rejected("E41")（ORCA の振る舞いは【要確認】。12.7）。
    /// </summary>
    public Task<ReceiptVisitCancelOutcome> CancelVisitAsync(ReceiptVisitCancellation cancellation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cancellation);
        cancellationToken.ThrowIfCancellationRequested();
        var memory = For(cancellation.Tenant);
        if (!memory.IsAlive(cancellation.Ref.Value))
        {
            return Task.FromResult<ReceiptVisitCancelOutcome>(new ReceiptVisitCancelOutcome.NotFound());
        }

        if (Medical(cancellation.Tenant).List(cancellation.Patient.Value, cancellation.ServiceDate, cancellation.Department.Value).Count > 0)
        {
            return Task.FromResult<ReceiptVisitCancelOutcome>(new ReceiptVisitCancelOutcome.Rejected(Code("E41")));
        }

        return Task.FromResult<ReceiptVisitCancelOutcome>(memory.Cancel(cancellation.Ref.Value ?? "")
            ? new ReceiptVisitCancelOutcome.Cancelled()
            : new ReceiptVisitCancelOutcome.NotFound());
    }

    /// <summary>その医療機関で、ZERO の送信として受け付けた中途データ（手で置いたものは含めない。削除したものは削除済みの印つきで残す。試験のコードからだけ使う）。</summary>
    public IReadOnlyList<ReceivedMedicalData> ReceivedMedicalData(TenantId tenant) => Medical(tenant).Snapshot(fromZeroOnly: true);

    /// <summary>その医療機関で付けた「会計待ち」の印（付けられたものだけ。試験のコードからだけ使う）。</summary>
    public IReadOnlyList<MockAwaitingBillingMark> AwaitingBillingMarks(TenantId tenant) => Medical(tenant).Marks();

    internal sealed class MedicalMemory
    {
        private readonly Lock _gate = new();
        private readonly List<ReceivedMedicalData> _entries = [];
        private readonly List<MockAwaitingBillingMark> _marks = [];
        private readonly Dictionary<string, MockReceiptFault> _faults = new(StringComparer.Ordinal);
        private readonly HashSet<(string Number, string Operation)> _seen = [];
        private readonly Dictionary<(string Number, DateOnly Date, string Department), UnknownCause> _listFailures = [];

        public void Arrange(string number, MockReceiptFault fault)
        {
            lock (_gate)
            {
                _faults[number] = fault;
            }
        }

        public MockReceiptFault? FaultOf(string? number)
        {
            lock (_gate)
            {
                return number is not null && _faults.TryGetValue(number, out var fault) ? fault : null;
            }
        }

        public bool IsFirst(string number, string operation)
        {
            lock (_gate)
            {
                return _seen.Add((number, operation));
            }
        }

        /// <summary>ZERO の送信を記憶する。同じ鍵に削除されていない中途データがあれば何もせず null（エラー80）。</summary>
        public ExternalMedicalDataRef? Remember(ReceiptMedicalDataSubmission submission)
        {
            lock (_gate)
            {
                if (_entries.Any(e => !e.Deleted && e.OnKey(submission.Patient.Value, submission.ServiceDate, submission.Department.Value)))
                {
                    return null;
                }

                var reference = NewReference();
                _entries.Add(new ReceivedMedicalData(
                    submission.EncounterValue, submission.SubmissionId, submission.AttemptNumber, submission.Patient, submission.ServiceDate, submission.Department,
                    submission.Physician, submission.Visit, [.. submission.Drugs ?? []], [.. submission.Diseases ?? []], reference, DateTimeOffset.UtcNow)
                { FromZero = true, Labs = [.. submission.Labs ?? []], Nutrition = [.. submission.Nutrition ?? []] });
                return reference;
            }
        }

        public ExternalMedicalDataRef Place(ExternalPatientNumber patient, DateOnly date, ReceiptDepartmentCode department, ReceiptPhysicianCode physician, DateTimeOffset registeredAt)
        {
            lock (_gate)
            {
                var reference = NewReference();
                _entries.Add(new ReceivedMedicalData(Guid.Empty, null, 0, patient, date, department, physician, null, [], [], reference, registeredAt));
                return reference;
            }
        }

        public bool MarkBilled(string reference)
        {
            lock (_gate)
            {
                var index = _entries.FindIndex(e => !e.Deleted && e.Reference.Value == reference);
                if (index < 0)
                {
                    return false;
                }

                _entries[index] = _entries[index] with { BillingFinalized = true };
                return true;
            }
        }

        public ReceiptMedicalDataDeleteOutcome Delete(string? reference, string? number, DateOnly date, string? department)
        {
            lock (_gate)
            {
                var index = _entries.FindIndex(e => !e.Deleted && e.Reference.Value == reference && e.OnKey(number, date, department));
                if (index < 0)
                {
                    return new ReceiptMedicalDataDeleteOutcome.NotFound();
                }

                if (_entries[index].BillingFinalized)
                {
                    return new ReceiptMedicalDataDeleteOutcome.Rejected(Code("E31")); // 会計済みは消せない
                }

                _entries[index] = _entries[index] with { Deleted = true };
                return new ReceiptMedicalDataDeleteOutcome.Deleted();
            }
        }

        public void FailList(string? number, DateOnly date, string? department, UnknownCause cause)
        {
            lock (_gate)
            {
                _listFailures[(number ?? "", date, department ?? "")] = cause;
            }
        }

        public void RestoreList(string? number, DateOnly date, string? department)
        {
            lock (_gate)
            {
                _listFailures.Remove((number ?? "", date, department ?? ""));
            }
        }

        public UnknownCause? ListFailure(string? number, DateOnly date, string? department)
        {
            lock (_gate)
            {
                return _listFailures.TryGetValue((number ?? "", date, department ?? ""), out var cause) ? cause : null;
            }
        }

        /// <summary>鍵の、削除されていない中途データ（会計済み・手で置いたものも含む）。</summary>
        public IReadOnlyList<ReceiptMedicalDataEntry> List(string? number, DateOnly date, string? department)
        {
            lock (_gate)
            {
                return
                [
                    .. _entries.Where(e => !e.Deleted && e.OnKey(number, date, department))
                        .Select(e => new ReceiptMedicalDataEntry(e.Reference, e.Physician, e.Department, e.RegisteredAt, e.BillingFinalized)),
                ];
            }
        }

        public void Mark(ReceiptVisitMark mark)
        {
            lock (_gate)
            {
                _marks.Add(new MockAwaitingBillingMark(mark.Patient, mark.ServiceDate, mark.Visit));
            }
        }

        public IReadOnlyList<MockAwaitingBillingMark> Marks()
        {
            lock (_gate)
            {
                return [.. _marks];
            }
        }

        public IReadOnlyList<ReceivedMedicalData> Snapshot(bool fromZeroOnly)
        {
            lock (_gate)
            {
                return [.. _entries.Where(e => !fromZeroOnly || e.FromZero)];
            }
        }

        private static ExternalMedicalDataRef NewReference() =>
            ExternalMedicalDataRef.TryParse(Guid.NewGuid().ToString("D"), out var reference) ? reference : throw new InvalidOperationException("模擬の相手の識別子の形が誤っています。");
    }
}

/// <summary>
/// 模擬の相手が記憶する中途データ（ZERO の送信として受け付けたものと、試験が手で置いたもの）。明細は量の型のまま、病名は送った型のまま持つ（組C の C15）。
/// ToString は受付のIDだけを出す（患者番号・薬・量・病名をログに出さない）。
/// </summary>
/// <param name="Visit">結び付けたレセコンの受付（手で置いたものは null）。</param>
public sealed record ReceivedMedicalData(
    Guid Encounter, BillingSubmissionId? SubmissionId, int AttemptNumber, ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department,
    ReceiptPhysicianCode Physician, ExternalVisitRef? Visit, IReadOnlyList<MedicalDataDrugItem> Drugs, IReadOnlyList<MedicalDataDiseaseItem> Diseases,
    ExternalMedicalDataRef Reference, DateTimeOffset RegisteredAt)
{
    /// <summary>送った検査の明細（送った型のまま。組C の C15 を検査に広げた。#543 の 12.9）。手で置いたものは空。</summary>
    public IReadOnlyList<MedicalDataLabItem> Labs { get; init; } = [];

    /// <summary>送った栄養指導の明細（実施の事実だけ。算定の項目・記録の中身はない。12.9）。手で置いたものは空。</summary>
    public IReadOnlyList<MedicalDataNutritionItem> Nutrition { get; init; } = [];

    /// <summary>削除済み（DeleteMedicalDataAsync の後）。</summary>
    public bool Deleted { get; init; }

    /// <summary>会計まで済んだ（削除できない）。</summary>
    public bool BillingFinalized { get; init; }

    internal bool FromZero { get; init; }

    internal bool OnKey(string? number, DateOnly date, string? department) =>
        Patient.Value == number && ServiceDate == date && Department.Value == department;

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Encounter = ").Append(Encounter);
        return true;
    }
}

/// <summary>模擬の相手が付けた「会計待ち」の印。ToString は値を出さない。</summary>
public sealed record MockAwaitingBillingMark(ExternalPatientNumber Patient, DateOnly ServiceDate, ExternalVisitRef Visit)
{
    public override string ToString() => "MockAwaitingBillingMark(***)";
}
