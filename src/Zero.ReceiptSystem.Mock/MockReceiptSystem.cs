using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Zero.Kernel.Identifiers;
using Zero.Modules.BillingLink;

namespace Zero.ReceiptSystem.Mock;

/// <summary>
/// 模擬の相手（docs/specs/visit-flow.md 7.5、billing-link.md 10節、billing-link-m3.md 5節・9節の BL-2）。同じプロセスの中の、記憶の中だけのレセコン。
/// アプリを起動し直すと消える（開発と試験の道具）。
/// <list type="bullet">
/// <item>記憶は医療機関ごと。受付の鍵は「患者番号・診療日・診療科」。会計前・同じ保険組合せの受付が同じ鍵にあれば、送信は二重登録の疑い
/// （<c>Unknown(DuplicateSuspected, "16")</c>。ORCA のエラー16 に倣う）。会計済み・保険組合せの違う受付は数えない（#275 の報告 2.4 の #4・d3）。</item>
/// <item>医師コード・診療科は、医療機関ごとに知るものだけを受け付ける（医師コードなし 03・知らない診療科 13・知らない医師 14。ORCA のエラーに倣う。
/// ADR-0035）。知る符号は <see cref="MockReceiptSystemControl"/> で入れる（試験の工場と開発の環境の組み立てから。HTTP の口にしない）。</item>
/// <item>相手の識別子は <c>yyyyMMdd-NNNNN</c>（診療日と、医療機関・診療日ごとの通し番号5桁）。</item>
/// <item>故障は患者番号の決まった値で起こす（制御用の API は作らない。10.2 の表）。「1回目」は医療機関・患者番号・操作の種類（送信か照会か）ごとに数える。
/// #428 の故障（別の内容の受付がすでにある、など）は <see cref="MockReceiptSystemControl.Arrange"/> が医療機関ごとに患者番号を割り当てて起こす。</item>
/// <item>取り消しの合図に従う（待つ振る舞いは合図で <see cref="OperationCanceledException"/> を投げる。合図の後に新しく受け付けない）。</item>
/// <item>入力と応答をログに出さない。例外の文言に患者番号・送った値を入れない（9節）。</item>
/// </list>
/// 試験のコードからだけ使う観察の口（<see cref="Received"/>・<see cref="PendingCalls"/>・<see cref="Reset"/>）を持つ。HTTP の API にしない。
/// 受付を作る・直す・取り消す、故障を用意する、知る符号を入れる手段は、この型（DI に登録される）に置かず、DI に登録しない <see cref="MockReceiptSystemControl"/> に置く
/// （口の処理が DI からこの型にたどり着いても、試験用の手段を呼べないようにする。#428 の受入条件8）。
/// 全体を空にする Reset() は作らない（並行に走るほかの試験の記憶と数を消すため。10.1）。
/// </summary>
public sealed partial class MockReceiptSystem : IReceiptSystemAdapter
{
    private readonly ConcurrentDictionary<TenantId, TenantMemory> _tenants = new();

    /// <summary>知る符号を入れていない医療機関が知る符号（開発の環境の組み立てだけが入れる。既定は空＝何も知らない）。</summary>
    private volatile KnownCodes _everyTenant = KnownCodes.None;

    /// <summary>どの医療機関でも、ある日に初めて触れられたときに置く受付（開発の環境の組み立てだけが入れる。既定は空。billing-link-m3.md 6.6）。</summary>
    private volatile IReadOnlyList<MockPlacedVisit> _placedForEveryTenant = [];

    /// <summary>
    /// どの医療機関でも、患者の台帳に置く患者（開発の環境の組み立てだけが入れる。既定は空。billing-link-m3.md 14.7）。
    /// その医療機関の台帳に同じ患者番号がなければ、照会のときに置く（試験の RegisterPatient で置いた値を上書きしない）。
    /// </summary>
    private volatile IReadOnlyList<MockRegisteredPatient> _patientsForEveryTenant = [];

    /// <summary>どの医療機関でも、患者の照会に「いない」と答える患者番号（開発の環境の組み立てだけが入れる。既定は空。#1636）。</summary>
    private volatile IReadOnlyList<ExternalPatientNumber> _missingForEveryTenant = [];

    private int _arranged;

    /// <summary>開発の環境だけ：照会のときに、伝票のない受付の会計を確定させる（<see cref="MockReceiptSystemControl.SettleOnInquiryForEveryTenant"/>。billing-link-m3.md 14.7）。</summary>
    private volatile bool _settleOnInquiry;

    public async Task<ReceiptSubmitOutcome> SubmitVisitAsync(ReceiptVisitSubmission submission, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(submission);
        cancellationToken.ThrowIfCancellationRequested(); // 合図の後に相手へ新しく送り始めない（10.3 の C9）
        var number = submission.Patient.Value ?? throw new ArgumentException("患者番号が検証を経ていません。", nameof(submission));
        var memory = For(submission.Tenant);
        memory.Place(submission.ServiceDate, _placedForEveryTenant);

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

        // 医師・診療科の符号（ORCA のエラー03「ドクターが未設定」・13（診療科）・14（ドクター）に倣う。#275 の報告 3節、ADR-0035）。
        if (submission.Physician.Value is not { } physician)
        {
            return new ReceiptSubmitOutcome.Rejected(Code("03"));
        }

        var known = memory.Known ?? _everyTenant;
        if (submission.Department.Value is not { } department || !known.Departments.Contains(department))
        {
            return new ReceiptSubmitOutcome.Rejected(Code("13"));
        }

        if (!known.Physicians.Contains(physician))
        {
            return new ReceiptSubmitOutcome.Rejected(Code("14"));
        }

        if (submission.FinalizedRecordCount <= 0)
        {
            return new ReceiptSubmitOutcome.Rejected(Code("E01")); // 確定した記録のない送信（ZERO の守りが外れたときに気づくため）
        }

        if (memory.Remember(submission) is not { } reference)
        {
            return new ReceiptSubmitOutcome.Unknown(UnknownCause.DuplicateSuspected, Code("16"));
        }

        // 来院の警告つき受理（billing-medical-data.md 5.2 の (e)。ORCA の acceptmodv2 01 の K2 の形）。
        return Medical(submission.Tenant).FaultOf(number) == MockReceiptFault.VisitAcceptedWithWarning
            ? new ReceiptSubmitOutcome.AcceptedWithWarning(reference, Code("K2"))
            : new ReceiptSubmitOutcome.Accepted(reference);
    }

    public async Task<ReceiptInquiryOutcome> FindVisitAsync(ReceiptVisitQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();
        var number = query.Patient.Value ?? throw new ArgumentException("患者番号が検証を経ていません。", nameof(query));
        var memory = For(query.Tenant);
        memory.Place(query.ServiceDate, _placedForEveryTenant);

        if (InRange(number, "9901"))
        {
            await memory.StallAsync(cancellationToken);
        }

        if (number == "99007" && memory.IsFirst(number, Operation.Find))
        {
            return new ReceiptInquiryOutcome.Unknown(UnknownCause.Timeout, null);
        }

        return memory.Find(number, query.ServiceDate, query.Department.Value, query.VisitTime, query.KnownRef?.Value);
    }

    public Task<ReceiptVisitListOutcome> ListVisitsAsync(ReceiptVisitListQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested(); // 合図の後に一覧を読まない（10.3 の C9）
        var memory = For(query.Tenant);
        memory.Place(query.ServiceDate, _placedForEveryTenant);
        if (memory.ListFailure(query.ServiceDate) is { } cause)
        {
            return Task.FromResult<ReceiptVisitListOutcome>(new ReceiptVisitListOutcome.Unknown(cause, null)); // 試験の故障（その医療機関・その日だけ）
        }

        return Task.FromResult<ReceiptVisitListOutcome>(new ReceiptVisitListOutcome.Listed(memory.List(query.ServiceDate)));
    }

    /// <summary>
    /// 会計の結果の照会（billing-link-m3.md 14.7。ORCA の収納情報の照会 incomeinfv2 に倣う）。患者番号・診療日で引き、受付の識別子を持たない。
    /// 相手にその患者がいなければ PatientNotFound。患者の識別情報は模擬の患者の台帳（レセコンの側の受付・置いた受付・<see cref="MockReceiptSystemControl.RegisterPatient"/>）から返し、
    /// なければ null。金額は置いた値をそのまま返す（欠けは null のまま。0 で埋めない）。別の医療機関の伝票は返さない。
    /// </summary>
    public Task<ReceiptSettlementOutcome> FindSettlementsAsync(ReceiptSettlementQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested(); // 合図の後に照会しない（10.3 の C9）
        var number = query.Patient.Value ?? throw new ArgumentException("患者番号が検証を経ていません。", nameof(query));
        var memory = For(query.Tenant);
        memory.Place(query.ServiceDate, _placedForEveryTenant);
        memory.RegisterIfAbsent(_patientsForEveryTenant);
        if (_settleOnInquiry)
        {
            memory.SettleSingleUnsettledVisit(number, query.ServiceDate);
        }

        return Task.FromResult(memory.Settlements(query.Patient, query.ServiceDate));
    }

    /// <summary>
    /// 患者の照会（orca-adapter.md 4.1・4.5。#1636）。答える元は会計の照会と同じ患者の台帳。桁を埋めない番号でも引け、返す番号は台帳の番号（123 で引いて 0000123 を返す）。
    /// 台帳にない番号は既定で NotSupported（答えない）。<see cref="MockReceiptSystemControl.AnswerNotFoundForUnknownPatients"/> の後は NotFound。
    /// </summary>
    public Task<ReceiptPatientOutcome> FindPatientAsync(ReceiptPatientQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested(); // 合図の後に照会しない（10.3 の C9）
        if (query.Patient.Value is null)
        {
            throw new ArgumentException("患者番号が検証を経ていません。", nameof(query));
        }

        var memory = For(query.Tenant);
        memory.RegisterIfAbsent(_patientsForEveryTenant);
        var found = memory.FindPatient(query.Patient);
        return Task.FromResult(found is ReceiptPatientOutcome.NotSupported && _missingForEveryTenant.Any(n => n.IsSameNumberAs(query.Patient)) ? new ReceiptPatientOutcome.NotFound() : found);
    }

    /// <summary>省けること（4.5）。模擬の相手は、台帳にない患者の照会に答えない。医療機関の照会（#1636 の B）と保険の照らし（C）もまだ持たない。</summary>
    public ReceiptSystemTraits DescribeTraits() => new(PatientInquiryOptional: true, InstitutionInquiryOptional: true, InsuranceOptional: true);

    /// <summary>
    /// その医療機関で、ZERO の送信として受け付けた来院の写し（試験のコードからだけ使う）。レセコンの側で作った受付・故障で置いた受付は含めない
    /// （「模擬の相手に送信が届いたか」を数えるため。取り消した受付は、届いた記録として残す）。並びは診療日・通し番号の順。
    /// </summary>
    public IReadOnlyList<ReceivedVisit> Received(TenantId tenant) => For(tenant).Snapshot();

    /// <summary>その医療機関で、今、取り消しの合図を待って止まっている呼び出しの数（試験のコードからだけ使う）。</summary>
    public int PendingCalls(TenantId tenant) => For(tenant).Pending;

    /// <summary>
    /// その医療機関の記憶（受付・届いた来院・故障の場面）と「1回目」の数だけを空にする（試験のコードからだけ使う）。ほかの医療機関には触れない。
    /// 知る符号は残す（受付の記憶ではなく、相手の設定に当たるため）。
    /// </summary>
    public void Reset(TenantId tenant) => For(tenant).Clear();

    // ---- MockReceiptSystemControl から使う（同じアセンブリの中だけ） ----

    internal void KnowForEveryTenant(KnownCodes codes) => _everyTenant = codes;

    internal void PlaceForEveryTenant(IReadOnlyList<MockPlacedVisit> visits) => _placedForEveryTenant = visits;

    internal void SettleOnInquiryForEveryTenant() => _settleOnInquiry = true;

    internal void RegisterPatientsForEveryTenant(IReadOnlyList<MockRegisteredPatient> patients) => _patientsForEveryTenant = patients;

    internal void AnswerNotFoundForEveryTenant(IReadOnlyList<ExternalPatientNumber> numbers) => _missingForEveryTenant = numbers;

    internal void Know(TenantId tenant, KnownCodes codes) => For(tenant).Know(codes);

    internal string NextArrangedNumber(char kind) =>
        string.Create(CultureInfo.InvariantCulture, $"M{kind}{Interlocked.Increment(ref _arranged):D7}");

    internal TenantMemory For(TenantId tenant) => _tenants.GetOrAdd(tenant, _ => new TenantMemory());

    /// <summary>範囲の値（例：接頭 "9901" なら 99010〜99019）。</summary>
    private static bool InRange(string number, string prefix) =>
        number.Length == 5 && number.StartsWith(prefix, StringComparison.Ordinal) && char.IsAsciiDigit(number[4]);

    internal static ReceiptErrorCode Code(string text) =>
        ReceiptErrorCode.TryParse(text, out var code) ? code : throw new InvalidOperationException("模擬の相手の符号の形が誤っています。");

    internal enum Operation
    {
        Send,
        Find,
    }

    /// <summary>模擬が知る医師コード・診療科コード。</summary>
    internal sealed record KnownCodes(IReadOnlySet<string> Physicians, IReadOnlySet<string> Departments)
    {
        public static readonly KnownCodes None = new(new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
    }

    /// <summary>相手の側の受付1件。</summary>
    internal sealed class Entry
    {
        public required ExternalVisitRef Reference { get; init; }
        public required ExternalPatientNumber Patient { get; init; }
        public required DateOnly ServiceDate { get; init; }
        public required ReceiptDepartmentCode Department { get; init; }
        public ReceiptPhysicianCode Physician { get; set; }
        public TimeOnly VisitTime { get; set; }
        public ReceiptPatientIdentity? Identity { get; init; }

        /// <summary>
        /// 故障で置いた受付（「別の受付時刻」の受付）。送信・照会の受付時刻と同じ分になるときは、受付時刻を1分ずらす（#1094。
        /// ZERO の受付時刻は一日のどの分にもなるので、固定の時刻では重なる分が残る）。レセコンの側を直したら外す。
        /// </summary>
        public bool KeepsVisitTimeDifferent { get; set; }

        /// <summary>会計済み・保険組合せの違う受付（二重登録の確かめに数えない。ORCA は会計前・同じ保険組合せの受付だけを見る）。</summary>
        public bool NotCountedForDuplicates { get; init; }

        /// <summary>照会・一覧で医師・受付時刻を返さない（Found の項目が欠ける故障）。</summary>
        public bool FactsMissing { get; set; }

        /// <summary>一覧に出さない（「別の内容の受付がすでにある」故障で、最初の送信の前）。</summary>
        public bool HiddenFromList { get; set; }

        public bool Cancelled { get; set; }

        public bool Alive => !Cancelled;

        public bool OnKey(string number, DateOnly date, string? department) =>
            Patient.Value == number && ServiceDate == date && Department.Value == department;

        public ReceiptVisitFacts Facts() =>
            FactsMissing ? new ReceiptVisitFacts(null, Department, null) : new ReceiptVisitFacts(Physician, Department, VisitTime);
    }

    internal sealed class TenantMemory
    {
        private readonly Lock _gate = new();
        private readonly List<Entry> _entries = [];
        private readonly List<ReceivedVisit> _received = [];
        private readonly HashSet<(string Number, Operation Operation)> _seen = [];
        private readonly HashSet<string> _factsMissing = new(StringComparer.Ordinal);
        private readonly Dictionary<DateOnly, int> _serials = [];
        private readonly Dictionary<DateOnly, UnknownCause> _listFailures = [];
        private readonly HashSet<DateOnly> _placed = [];
        private readonly Dictionary<string, ReceiptPatientIdentity> _patients = new(StringComparer.Ordinal);

        /// <summary>
        /// 患者の照会に答える番号（患者の登録の手段で置いた患者だけ。orca-adapter.md 4.5）。受付を置いたときに覚えた識別情報は、会計の照会には使うが、患者の照会には答えない。
        /// </summary>
        private readonly HashSet<string> _inquirable = new(StringComparer.Ordinal);
        private bool _unknownPatientsNotFound;
        private readonly List<MockInvoice> _invoices = [];
        private KnownCodes? _known;
        private int _pending;

        public int Pending => Volatile.Read(ref _pending);

        /// <summary>入れた知る符号（入れていなければ null）。</summary>
        public KnownCodes? Known
        {
            get
            {
                lock (_gate)
                {
                    return _known;
                }
            }
        }

        public void Know(KnownCodes codes)
        {
            lock (_gate)
            {
                _known = _known is null
                    ? codes
                    : new KnownCodes(
                        new HashSet<string>(_known.Physicians.Concat(codes.Physicians), StringComparer.Ordinal),
                        new HashSet<string>(_known.Departments.Concat(codes.Departments), StringComparer.Ordinal));
            }
        }

        /// <summary>その日に初めて触れられたなら、決まった受付を置く（識別子は患者番号と日付から決まる。billing-link-m3.md 6.6）。</summary>
        public void Place(DateOnly date, IReadOnlyList<MockPlacedVisit> visits)
        {
            if (visits.Count == 0)
            {
                return;
            }

            lock (_gate)
            {
                if (!_placed.Add(date))
                {
                    return;
                }

                foreach (var visit in visits)
                {
                    var text = string.Create(CultureInfo.InvariantCulture, $"dev-{visit.Patient.Value}-{date:yyyyMMdd}");
                    var reference = ExternalVisitRef.TryParse(text, out var parsed) ? parsed : throw new InvalidOperationException("模擬の相手の識別子の形が誤っています。");
                    _entries.Add(new Entry
                    {
                        Reference = reference, Patient = visit.Patient, ServiceDate = date, Department = visit.Department, Physician = visit.Physician,
                        VisitTime = visit.VisitTime, Identity = visit.Identity,
                    });
                    if (visit.Identity is { } placedIdentity)
                    {
                        _patients.TryAdd(visit.Patient.Value, placedIdentity);
                    }
                }
            }
        }

        public void FailList(DateOnly date, UnknownCause cause)
        {
            lock (_gate)
            {
                _listFailures[date] = cause;
            }
        }

        public void RestoreList(DateOnly date)
        {
            lock (_gate)
            {
                _listFailures.Remove(date);
            }
        }

        public UnknownCause? ListFailure(DateOnly date)
        {
            lock (_gate)
            {
                return _listFailures.TryGetValue(date, out var cause) ? cause : null;
            }
        }

        /// <summary>この患者番号・操作の種類の1回目なら true（数えるのは「1回目」の値だけ。呼んだ時点で数える）。</summary>
        public bool IsFirst(string number, Operation operation)
        {
            lock (_gate)
            {
                return _seen.Add((number, operation));
            }
        }

        /// <summary>
        /// ZERO の送信を受付として残して相手の識別子を返す。同じ鍵に数える受付（取り消されていない、会計前・同じ保険組合せ）があれば何もせず null（二重登録の疑い）。
        /// 「別の内容の受付がすでにある」故障の受付は、このとき（最初の送信）から一覧に出す。
        /// </summary>
        public ExternalVisitRef? Remember(ReceiptVisitSubmission submission)
        {
            var number = submission.Patient.Value;
            lock (_gate)
            {
                KeepVisitTimesDifferent(number, submission.ServiceDate, submission.Department.Value, submission.VisitTime);
                var blocking = _entries.Where(e => e.Alive && !e.NotCountedForDuplicates && e.OnKey(number, submission.ServiceDate, submission.Department.Value)).ToList();
                if (blocking.Count > 0)
                {
                    foreach (var entry in blocking)
                    {
                        entry.HiddenFromList = false; // 一覧の後・送信の前にできた受付は、送信の後には一覧に出る（M3B-04）
                    }

                    return null;
                }

                var accepted = Add(submission.Patient, submission.ServiceDate, submission.Department, submission.Physician, submission.VisitTime, identity: null, notCounted: false);
                _received.Add(new ReceivedVisit(
                    submission.EncounterValue, submission.Patient, submission.ServiceDate, submission.VisitTime, submission.Department, submission.AttendingPhysician,
                    submission.Physician, submission.VisitKind, submission.FinalizedRecordCount, accepted.Reference));
                return accepted.Reference;
            }
        }

        /// <summary>受付を足す（鍵の確かめはしない。呼ぶ側が確かめる）。故障の印（項目が欠ける）は患者番号で付ける。</summary>
        public Entry Add(
            ExternalPatientNumber patient, DateOnly date, ReceiptDepartmentCode department, ReceiptPhysicianCode physician, TimeOnly time,
            ReceiptPatientIdentity? identity, bool notCounted, bool hiddenFromList = false)
        {
            lock (_gate)
            {
                var serial = _serials.TryGetValue(date, out var last) ? last + 1 : 1;
                _serials[date] = serial;
                var text = string.Create(CultureInfo.InvariantCulture, $"{date:yyyyMMdd}-{serial:D5}");
                var reference = ExternalVisitRef.TryParse(text, out var parsed) ? parsed : throw new InvalidOperationException("模擬の相手の識別子の形が誤っています。");
                var entry = new Entry
                {
                    Reference = reference,
                    Patient = patient,
                    ServiceDate = date,
                    Department = department,
                    Physician = physician,
                    VisitTime = time,
                    Identity = identity,
                    NotCountedForDuplicates = notCounted,
                    HiddenFromList = hiddenFromList,
                    FactsMissing = _factsMissing.Contains(patient.Value),
                };
                _entries.Add(entry);
                if (identity is not null)
                {
                    _patients.TryAdd(patient.Value, identity); // 患者の台帳：最初に知った識別情報（レセコンの患者登録に当たる）
                }

                return entry;
            }
        }

        /// <summary>同じ鍵・同じ受付時刻（分）に数える受付があるか（レセコンの受付画面の二度押し）。</summary>
        public bool HasCountedVisitAt(string number, DateOnly date, string department, TimeOnly time)
        {
            lock (_gate)
            {
                return _entries.Any(e => e.Alive && !e.NotCountedForDuplicates && e.OnKey(number, date, department) && Minute(e.VisitTime) == Minute(time));
            }
        }

        public void MarkFactsMissing(string number)
        {
            lock (_gate)
            {
                _factsMissing.Add(number);
            }
        }

        /// <summary>
        /// 照会（billing-link-m3.md 5節・6.6）。識別子があり、この医療機関の取り消されていない受付で、照会の患者番号・診療日・診療科と合えばそれを返す。
        /// 別の患者・診療日の受付なら Unknown(AmbiguousMatch)。診療科だけが違う・ない（取り消された）ときは、識別子がないときと同じく鍵で探す。鍵の受付が1件ならそれ、複数なら受付時刻（分の単位。6.2.1）で1件に絞る。
        /// 絞れなければ Unknown(AmbiguousMatch)。
        /// </summary>
        public ReceiptInquiryOutcome Find(string number, DateOnly date, string? department, TimeOnly visitTime, string? knownRef)
        {
            lock (_gate)
            {
                KeepVisitTimesDifferent(number, date, department, visitTime);
                if (knownRef is not null && _entries.FirstOrDefault(e => e.Alive && e.Reference.Value == knownRef) is { } byRef)
                {
                    if (byRef.OnKey(number, date, department))
                    {
                        return new ReceiptInquiryOutcome.Found(byRef.Reference, byRef.Facts());
                    }

                    // 別の患者・診療日の受付の識別子なら、Found にせず Unknown（患者の取り違えは内容の比べでは気づけない。PR #457 の臨床安全の推奨1）。
                    // 同じ患者・診療日で診療科だけが違うなら、識別子がないときと同じく鍵で探す（6.6）。
                    if (byRef.Patient.Value != number || byRef.ServiceDate != date)
                    {
                        return new ReceiptInquiryOutcome.Unknown(UnknownCause.AmbiguousMatch, null);
                    }
                }

                var onKey = _entries.Where(e => e.Alive && e.OnKey(number, date, department)).ToList();
                if (onKey.Count == 0)
                {
                    return new ReceiptInquiryOutcome.NotFound();
                }

                var minute = Minute(visitTime);
                var chosen = onKey.Count == 1 ? onKey : onKey.Where(e => Minute(e.VisitTime) == minute).ToList();
                return chosen.Count == 1
                    ? new ReceiptInquiryOutcome.Found(chosen[0].Reference, chosen[0].Facts())
                    : new ReceiptInquiryOutcome.Unknown(UnknownCause.AmbiguousMatch, null);
            }
        }

        private static TimeOnly Minute(TimeOnly time) => new(time.Hour, time.Minute, 0);

        /// <summary>鍵の、故障で置いた受付の受付時刻が、送信・照会の受付時刻と同じ分なら1分ずらす（呼ぶ側が <c>_gate</c> を持つ）。</summary>
        private void KeepVisitTimesDifferent(string number, DateOnly date, string? department, TimeOnly time)
        {
            foreach (var entry in _entries.Where(e => e.KeepsVisitTimeDifferent && e.Alive && e.OnKey(number, date, department) && Minute(e.VisitTime) == Minute(time)))
            {
                entry.VisitTime = entry.VisitTime.AddMinutes(1);
            }
        }

        /// <summary>その日の取り消されていない受付（会計済みも含む。一覧に出さない故障の受付は除く）。並びは識別子の順（診療日・通し番号の順）。</summary>
        public IReadOnlyList<ReceiptVisitListItem> List(DateOnly date)
        {
            lock (_gate)
            {
                return
                [
                    .. _entries.Where(e => e.Alive && !e.HiddenFromList && e.ServiceDate == date)
                        .OrderBy(e => e.Reference.Value, StringComparer.Ordinal)
                        .Select(e => new ReceiptVisitListItem(e.Reference, e.Patient, e.ServiceDate, e.Department, e.Facts(), e.Identity)),
                ];
            }
        }

        /// <summary>鍵の、取り消されていない受付の医師・受付時刻を直す（1件だけのとき）。直した受付は項目が欠けない。</summary>
        public bool Fix(string number, DateOnly date, string department, ReceiptPhysicianCode physician, TimeOnly time)
        {
            lock (_gate)
            {
                var onKey = _entries.Where(e => e.Alive && e.OnKey(number, date, department)).ToList();
                if (onKey.Count != 1)
                {
                    return false;
                }

                onKey[0].Physician = physician;
                onKey[0].VisitTime = time;
                onKey[0].FactsMissing = false;
                onKey[0].KeepsVisitTimeDifferent = false; // 直した後は、送った時刻と同じ値を返せる
                return true;
            }
        }

        /// <summary>この医療機関に、取り消されていない受付がその識別子であるか。</summary>
        public bool IsAlive(string? visitRef)
        {
            lock (_gate)
            {
                return visitRef is not null && _entries.Any(e => e.Alive && e.Reference.Value == visitRef);
            }
        }

        /// <summary>この医療機関の、取り消されていない受付を識別子で取り消す。なければ false。</summary>
        public bool Cancel(string visitRef)
        {
            lock (_gate)
            {
                var entry = _entries.FirstOrDefault(e => e.Alive && e.Reference.Value == visitRef);
                if (entry is null)
                {
                    return false;
                }

                entry.Cancelled = true;
                return true;
            }
        }

        /// <summary>患者の台帳に、まだない患者番号の識別情報だけを置く（どの医療機関でも置く患者。既にある値は変えない）。</summary>
        public void RegisterIfAbsent(IReadOnlyList<MockRegisteredPatient> patients)
        {
            if (patients.Count == 0)
            {
                return;
            }

            lock (_gate)
            {
                foreach (var patient in patients)
                {
                    var number = patient.Patient.Value ?? throw new InvalidOperationException("患者番号が検証を経ていません。");
                    _patients.TryAdd(number, patient.Identity);
                    _inquirable.Add(number);
                }
            }
        }

        /// <summary>台帳にない番号の照会に「いない」と答えるか（既定は「答えない」）。</summary>
        public void AnswerNotFoundForUnknownPatients()
        {
            lock (_gate)
            {
                _unknownPatientsNotFound = true;
            }
        }

        /// <summary>患者を台帳から引く。文字の同じ番号を先に、なければ書き方の違う同じ番号を見る。</summary>
        public ReceiptPatientOutcome FindPatient(ExternalPatientNumber asked)
        {
            lock (_gate)
            {
                var number = _inquirable.Contains(asked.Value)
                    ? asked.Value
                    : _inquirable.Order(StringComparer.Ordinal).FirstOrDefault(k => ExternalPatientNumber.TryParse(k, out var known) && known.IsSameNumberAs(asked));
                if (number is null)
                {
                    return _unknownPatientsNotFound ? new ReceiptPatientOutcome.NotFound() : new ReceiptPatientOutcome.NotSupported();
                }

                _ = ExternalPatientNumber.TryParse(number, out var registered);
                return new ReceiptPatientOutcome.Found(new ReceiptPatientRecord(registered, _patients[number]));
            }
        }

        /// <summary>患者の台帳に識別情報を置く（同じ患者番号があれば置き換える。レセコンの患者登録を模す）。</summary>
        public void RegisterPatient(string number, ReceiptPatientIdentity identity)
        {
            lock (_gate)
            {
                _patients[number] = identity;
                _inquirable.Add(number);
            }
        }

        /// <summary>取り消されていない受付の会計を確定し、伝票を置く。受付がなければ false。同じ医療機関に同じ伝票番号があれば例外（試験の誤り）。</summary>
        public bool Settle(string visitRef, ReceiptInvoiceNumber invoice, ReceiptInvoiceNumber? group, YenAmount? billed, YenAmount? paid, YenAmount? unpaid)
        {
            lock (_gate)
            {
                var entry = _entries.FirstOrDefault(e => e.Alive && e.Reference.Value == visitRef);
                if (entry is null)
                {
                    return false;
                }

                if (_invoices.Any(i => i.Number.Value == invoice.Value))
                {
                    throw new InvalidOperationException("同じ伝票番号の伝票がすでにあります。");
                }

                _invoices.Add(new MockInvoice(invoice, group, entry.Patient.Value, entry.ServiceDate, entry.Department) { Billed = billed, Paid = paid, Unpaid = unpaid });
                return true;
            }
        }

        /// <summary>伝票の入金額・未収を書き換える（入金を記録する）。伝票がなければ false。</summary>
        public bool RecordPayment(ReceiptInvoiceNumber invoice, YenAmount? paid, YenAmount? unpaid)
        {
            lock (_gate)
            {
                var found = _invoices.FirstOrDefault(i => i.Number.Value == invoice.Value);
                if (found is null)
                {
                    return false;
                }

                found.Paid = paid;
                found.Unpaid = unpaid;
                return true;
            }
        }

        /// <summary>開発の環境だけ：その患者・その日に、伝票のない取り消されていない受付がちょうど1つなら、架空の金額で会計を確定する。</summary>
        public void SettleSingleUnsettledVisit(string number, DateOnly date)
        {
            lock (_gate)
            {
                var visits = _entries.Where(e => e.Alive && e.Patient.Value == number && e.ServiceDate == date).ToList();
                if (visits.Count != 1 || _invoices.Any(i => i.Patient == number && i.Date == date))
                {
                    return;
                }

                var text = string.Create(CultureInfo.InvariantCulture, $"DEV{date:yyyyMMdd}{_invoices.Count + 1:D5}");
                var invoice = ReceiptInvoiceNumber.TryParse(text, out var parsed) ? parsed : throw new InvalidOperationException("模擬の相手の伝票番号の形が誤っています。");
                _invoices.Add(new MockInvoice(invoice, null, number, date, visits[0].Department)
                {
                    Billed = YenAmount.From(1230), Paid = YenAmount.From(1230), Unpaid = YenAmount.From(0),
                });
            }
        }

        /// <summary>患者番号・診療日の伝票（受付の識別子を持たない）。患者を知らなければ PatientNotFound。</summary>
        public ReceiptSettlementOutcome Settlements(ExternalPatientNumber patient, DateOnly date)
        {
            lock (_gate)
            {
                var number = patient.Value;
                var known = _patients.TryGetValue(number, out var identity);
                if (!known && !_entries.Any(e => e.Patient.Value == number) && !_invoices.Any(i => i.Patient == number))
                {
                    return new ReceiptSettlementOutcome.PatientNotFound();
                }

                var invoices = _invoices.Where(i => i.Patient == number && i.Date == date)
                    .Select(i => new ReceiptInvoice(i.Number, i.Group, i.Date, true, i.Department, i.Billed, i.Paid, i.Unpaid))
                    .ToList();
                return new ReceiptSettlementOutcome.Listed(new ReceiptSettlementList(patient, identity, invoices, IncomeTruncated: false));
            }
        }

        public IReadOnlyList<ReceivedVisit> Snapshot()
        {
            lock (_gate)
            {
                // 診療日・通し番号の順に返す（相手の識別子は「診療日-通し番号」なので、その文字の順。辞書の並びに頼らない）。
                return [.. _received.OrderBy(v => v.Reference.Value, StringComparer.Ordinal)];
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _entries.Clear();
                _received.Clear();
                _seen.Clear();
                _factsMissing.Clear();
                _listFailures.Clear();
                _patients.Clear();
                _inquirable.Clear();
                _invoices.Clear();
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

/// <summary>模擬の相手の伝票1件（会計を確定した受付から作る。受付の識別子は持たない＝収納情報と同じ）。</summary>
internal sealed class MockInvoice(ReceiptInvoiceNumber number, ReceiptInvoiceNumber? group, string patient, DateOnly date, ReceiptDepartmentCode department)
{
    public ReceiptInvoiceNumber Number { get; } = number;

    public ReceiptInvoiceNumber? Group { get; } = group;

    public string Patient { get; } = patient;

    public DateOnly Date { get; } = date;

    public ReceiptDepartmentCode Department { get; } = department;

    public YenAmount? Billed { get; init; }

    public YenAmount? Paid { get; set; }

    public YenAmount? Unpaid { get; set; }
}

/// <summary>開発の環境で、どの医療機関にも置くレセコンの側の受付（<see cref="MockReceiptSystemControl.PlaceForEveryTenant"/>）。架空の値だけ。</summary>
public sealed record MockPlacedVisit(
    ExternalPatientNumber Patient, ReceiptDepartmentCode Department, TimeOnly VisitTime, ReceiptPhysicianCode Physician, ReceiptPatientIdentity? Identity)
{
    public override string ToString() => "MockPlacedVisit(***)";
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
    /// <summary>受け取った受付時刻の分までの文字（HH:mm。送る受付時刻は分の単位。billing-link-m3.md 6.2.1）。試験が時刻の型に頼らずに照らすため。</summary>
    public string VisitMinuteText => VisitTime.ToString("HH:mm", CultureInfo.InvariantCulture);

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append("Encounter = ").Append(Encounter); // 受付のIDだけ（患者番号・診療日・受付時刻・診療科・医師コード・相手の識別子は出さない）
        return true;
    }
}

/// <summary>開発の環境で、どの医療機関でもレセコンの患者の台帳に置く患者（<see cref="MockReceiptSystemControl.RegisterPatientsForEveryTenant"/>）。架空の値だけ。</summary>
public sealed record MockRegisteredPatient(ExternalPatientNumber Patient, ReceiptPatientIdentity Identity)
{
    public override string ToString() => "MockRegisteredPatient(***)";
}
