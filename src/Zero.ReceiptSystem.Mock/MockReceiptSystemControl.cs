using Zero.Kernel.Identifiers;
using Zero.Modules.BillingLink;

namespace Zero.ReceiptSystem.Mock;

/// <summary>
/// 模擬の相手の、試験のコードと開発の環境の組み立てからだけ使う手段（#428、billing-link-m3.md 9節の BL-2）。
/// 知る符号を入れる、故障の場面を用意する、同じ鍵に2つの受付を作る、レセコンの側で受付を作る・直す・取り消す。
/// <para>
/// <b>製品の HTTP の口にしない</b>（billing-link.md 10.2 の「制御用の API は作らない」。製品に入ると、認証済みの者がレセコンの受付を偽って作り、結び付けを誘える）。
/// この型は DI に登録しない（口の処理が DI から模擬の相手にたどり着いても、この手段は呼べない。受入条件8 の試験 <c>Issue428NoHttpSurfaceTests</c>）。
/// 製品のコードでこの型を使ってよいのは、開発の環境の組み立て（<c>ReceiptSystemAdapterRegistration</c> の、どの医療機関でも知る符号）だけ
/// （試験 <c>Issue428ControlUsageTests</c> が見る）。
/// </para>
/// </summary>
public sealed class MockReceiptSystemControl(MockReceiptSystem mock)
{
    /// <summary>故障で置く受付の医師コード（ZERO の試験と開発の対応表が使わない値。「別の医師」を返すため）。</summary>
    private const string FaultPhysician = "Z9428";

    /// <summary>
    /// 故障で置く受付の受付時刻（診療の時間の前。「別の受付時刻」を返すため）。送信・照会の受付時刻がこの分のときは、模擬が1分ずらす
    /// （<see cref="MockReceiptSystem.Entry.KeepsVisitTimeDifferent"/>。#1094）。
    /// </summary>
    private static readonly TimeOnly FaultVisitTime = new(7, 7, 0);

    /// <summary>故障で置く受付の患者の識別情報（架空）。</summary>
    private static readonly ReceiptPatientIdentity FaultIdentity = new("シケン ジュシン", new DateOnly(1960, 4, 1));

    /// <summary>規則に外れるカナの故障で返すカナ（半角カナ。架空）。</summary>
    private const string HalfWidthKana = "ｼｹﾝ ﾀﾛｳ";

    private readonly MockReceiptSystem _mock = mock ?? throw new ArgumentNullException(nameof(mock));

    /// <summary>その医療機関で模擬が知る医師コード・診療科コードを足す（試験の工場が使う。#428 の受入条件1）。</summary>
    public void Know(TenantId tenant, IEnumerable<ReceiptPhysicianCode> physicians, IEnumerable<ReceiptDepartmentCode> departments) =>
        _mock.Know(tenant, Codes(physicians, departments));

    /// <summary>
    /// 知る符号を入れていない医療機関が知る符号を決める（開発の環境の組み立てが、開発の初期データ <c>--seed-dev-data</c> の対応表と同じ符号を入れる。
    /// 初期データの命令は別のプロセスで、アプリの起動の後に走るため、医療機関ごとには入れられない）。<see cref="Know"/> で入れた医療機関には効かない。
    /// </summary>
    public void KnowForEveryTenant(IEnumerable<ReceiptPhysicianCode> physicians, IEnumerable<ReceiptDepartmentCode> departments) =>
        _mock.KnowForEveryTenant(Codes(physicians, departments));

    /// <summary>
    /// 知る符号と同じく、開発の環境の組み立てだけが使う：どの医療機関でも、ある日に初めて触れられたときに置くレセコンの側の受付を決める
    /// （開発の初期データの命令は別のプロセスで走るので、模擬に受付を足せないため。billing-link-m3.md 6.6）。受付の識別子は <c>dev-患者番号-yyyyMMdd</c>。
    /// </summary>
    public void PlaceForEveryTenant(IEnumerable<MockPlacedVisit> visits)
    {
        ArgumentNullException.ThrowIfNull(visits);
        _mock.PlaceForEveryTenant([.. visits]);
    }

    /// <summary>その医療機関・その日の一覧（ListVisitsAsync）だけを Unknown にする（送信・照会は変わらない。試験の工場からだけ使う。6.6）。</summary>
    public void FailVisitList(TenantId tenant, DateOnly serviceDate, UnknownCause cause) => _mock.For(tenant).FailList(serviceDate, cause);

    /// <summary><see cref="FailVisitList"/> を戻す。</summary>
    public void RestoreVisitList(TenantId tenant, DateOnly serviceDate) => _mock.For(tenant).RestoreList(serviceDate);

    /// <summary>
    /// 故障の場面を用意し、その場面を起こす患者番号を返す（呼ぶたびに別の番号。英数字で、billing-link.md 10.2 の故障の値と重ならない <c>M</c> で始まる値）。
    /// 一覧に前からある受付として出す必要があるもの（会計済み・保険組合せ違い・識別情報の故障）は、その日・その診療科にレセコンの側の受付を置いてから返す。
    /// </summary>
    public ExternalPatientNumber Arrange(TenantId tenant, MockReceiptFault fault, DateOnly serviceDate, ReceiptDepartmentCode department)
    {
        var memory = _mock.For(tenant);
        var number = Number(_mock.NextArrangedNumber(fault switch
        {
            MockReceiptFault.DifferentVisitAlreadyThere => 'D',
            MockReceiptFault.FoundFactsMissing => 'F',
            MockReceiptFault.BilledVisitAlreadyThere => 'B',
            MockReceiptFault.OtherInsuranceCombinationVisitAlreadyThere => 'I',
            MockReceiptFault.PatientIdentityMissing => 'N',
            MockReceiptFault.PatientKanaOutsideZeroRules => 'K',
            MockReceiptFault.MedicalDataStoredThenTimeout => 'S',
            MockReceiptFault.MedicalDataLostTimeout => 'L',
            MockReceiptFault.MedicalDataAcceptedWithWarning => 'W',
            MockReceiptFault.MedicalDataPartialDrugsOnly => 'P',
            MockReceiptFault.MedicalDataPartialDiseasesOnly => 'Q',
            MockReceiptFault.VisitAcceptedWithWarning => 'V',
            MockReceiptFault.AwaitingBillingMarkUnknown => 'A',
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null),
        }));
        var physician = Physician(FaultPhysician);
        switch (fault)
        {
            case MockReceiptFault.DifferentVisitAlreadyThere:
                // 一覧の後・送信の前にできた受付を模す：最初の送信（16）までは一覧に出さない。照会はいつもこの受付（別の医師・受付時刻）を返す。
                memory.Add(number, serviceDate, department, physician, FaultVisitTime, FaultIdentity, notCounted: false, hiddenFromList: true).KeepsVisitTimeDifferent = true;
                break;
            case MockReceiptFault.FoundFactsMissing:
                memory.MarkFactsMissing(number.Value); // この患者番号の受付は、照会・一覧で医師・受付時刻を返さない
                break;
            case MockReceiptFault.BilledVisitAlreadyThere:
            case MockReceiptFault.OtherInsuranceCombinationVisitAlreadyThere:
                // ORCA の二重登録の確かめは会計前・同じ保険組合せの受付しか見ない（#275 の報告 2.4 の #4・d3）ので、送信は16 にせず受理する。
                memory.Add(number, serviceDate, department, physician, FaultVisitTime, FaultIdentity, notCounted: true).KeepsVisitTimeDifferent = true;
                break;
            case MockReceiptFault.PatientIdentityMissing:
                memory.Add(number, serviceDate, department, physician, FaultVisitTime, identity: null, notCounted: false).KeepsVisitTimeDifferent = true;
                break;
            case MockReceiptFault.PatientKanaOutsideZeroRules:
                // 半角カナをそのまま返す（部品の境目の検証は BL-3 で BillingLink に置く。billing-link-m3.md 5節）。
                memory.Add(number, serviceDate, department, physician, FaultVisitTime, new ReceiptPatientIdentity(HalfWidthKana, new DateOnly(1960, 4, 1)), notCounted: false).KeepsVisitTimeDifferent = true;
                break;
            default:
                // 中途データ・来院の警告つき受理・「会計待ち」の印の故障（billing-medical-data.md 5.2 の (a)〜(f)）は、患者番号に故障の印を付けるだけ。
                _mock.Medical(tenant).Arrange(number.Value, fault);
                break;
        }

        return number;
    }

    /// <summary>同じ鍵（患者番号・診療日・診療科）に、受付時刻の違う2つの受付を作り、それぞれの相手の識別子を返す（M3B-06 で使う）。患者の識別情報は持たない。</summary>
    public (ExternalVisitRef First, ExternalVisitRef Second) AddTwoVisitsOnSameKey(
        TenantId tenant, ExternalPatientNumber patient, DateOnly serviceDate, ReceiptDepartmentCode department, TimeOnly first, TimeOnly second, ReceiptPhysicianCode physician)
    {
        if (first == second)
        {
            throw new ArgumentException("2つの受付の受付時刻が同じです。", nameof(second));
        }

        var memory = _mock.For(tenant);
        var a = memory.Add(patient, serviceDate, department, physician, first, identity: null, notCounted: false);
        var b = memory.Add(patient, serviceDate, department, physician, second, identity: null, notCounted: false);
        return (a.Reference, b.Reference);
    }

    /// <summary>
    /// レセコンの側で受付を作り（持ち主が receipt_system の試験用。BL-3 で使う）、相手の識別子を返す。
    /// 同じ鍵に同じ受付時刻（分）の受付があれば作らずに例外（受付画面の二度押し）。受付時刻の違う2つ目は作れる（レセコンの受付画面では、
    /// 同じ日・同じ診療科の2回目の来院を受け付けられる。billing-link-m3.md 6.3 の「receipt_system では2つ目のレセコンの受付を2つ目の ZERO の受付に結び付ける」）。
    /// ZERO からの送信の二重登録の確かめ（16）は、今のとおり同じ鍵の受付を数える。
    /// </summary>
    public ExternalVisitRef CreateReceiptSideVisit(TenantId tenant, MockReceiptSideVisit visit)
    {
        ArgumentNullException.ThrowIfNull(visit);
        var memory = _mock.For(tenant);
        if (memory.HasCountedVisitAt(visit.Patient.Value, visit.ServiceDate, visit.Department.Value, visit.VisitTime))
        {
            throw new InvalidOperationException("同じ鍵・同じ受付時刻に受付があるので、レセコンの側の受付を作れません（二重登録）。");
        }

        return memory.Add(visit.Patient, visit.ServiceDate, visit.Department, visit.Physician, visit.VisitTime, visit.Identity, notCounted: false).Reference;
    }

    /// <summary>レセコンの側を直す：その鍵の取り消されていない受付（1件だけのとき）の医師・受付時刻を、指定の値にする（M3B-04）。1件でなければ例外。</summary>
    public void FixReceiptSide(TenantId tenant, ExternalPatientNumber patient, DateOnly serviceDate, ReceiptDepartmentCode department, TimeOnly visitTime, ReceiptPhysicianCode physician)
    {
        if (!_mock.For(tenant).Fix(patient.Value, serviceDate, department.Value, physician, visitTime))
        {
            throw new InvalidOperationException("直す受付がないか、同じ鍵に複数あります。");
        }
    }

    /// <summary>レセコンの側で受付を取り消す（この医療機関の受付を相手の識別子で指す）。取り消した受付は一覧・照会・二重登録の確かめに出ない。なければ例外。</summary>
    public void CancelReceiptSide(TenantId tenant, ExternalVisitRef visit)
    {
        if (visit.Value is not { } text || !_mock.For(tenant).Cancel(text))
        {
            throw new InvalidOperationException("取り消す受付がありません。");
        }
    }

    // ---- 会計の結果（billing-link-m3.md 14.7。#542。試験の工場と開発の環境の組み立てからだけ使う） ----

    /// <summary>
    /// レセコンの側で、受付（相手の識別子で指す）の会計を確定し、伝票を置く（伝票番号・まとめ伝票番号・金額を指定。金額の null は「相手が返さない」）。
    /// 伝票は患者番号・診療日・診療科で引かれ、受付の識別子を持たない（収納情報と同じ）。受付がなければ例外。
    /// </summary>
    public void SettleVisit(
        TenantId tenant, ExternalVisitRef visit, ReceiptInvoiceNumber invoice, ReceiptInvoiceNumber? groupInvoice, YenAmount? billed, YenAmount? paid, YenAmount? unpaid)
    {
        if (visit.Value is not { } text || invoice.Value is null || (groupInvoice is { } g && g.Value is null)
            || !_mock.For(tenant).Settle(text, invoice, groupInvoice, billed, paid, unpaid))
        {
            throw new InvalidOperationException("会計を確定する受付がありません。");
        }
    }

    /// <summary>伝票の入金を記録する（入金額・未収を置き換える）。伝票がなければ例外。</summary>
    public void RecordPayment(TenantId tenant, ReceiptInvoiceNumber invoice, YenAmount? paid, YenAmount? unpaid)
    {
        if (invoice.Value is null || !_mock.For(tenant).RecordPayment(invoice, paid, unpaid))
        {
            throw new InvalidOperationException("入金を記録する伝票がありません。");
        }
    }

    /// <summary>
    /// レセコンの患者の台帳に、患者番号の識別情報（氏名カナ・生年月日）を置く（レセコンでの患者登録を模す）。会計の結果の照会は、この識別情報を返す。
    /// レセコンの側の受付・置いた受付の識別情報は、作ったときに台帳に入る（最初の値）。ZERO から送った受付は識別情報を持たないので、この手段で置く。
    /// 患者の照会（対応づけ・送る前の照らし。#1636）に答えるのは、この手段で置いた患者だけ。受付から入った識別情報には「照会に答えない」のまま。
    /// </summary>
    public void RegisterPatient(TenantId tenant, ExternalPatientNumber patient, ReceiptPatientIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        _mock.For(tenant).RegisterPatient(patient.Value ?? throw new ArgumentException("患者番号が検証を経ていません。", nameof(patient)), identity);
    }

    /// <summary>その医療機関で、患者の台帳にない番号の照会に「その番号の患者はいない」と答える（既定は「照会に答えない」。orca-adapter.md 4.5）。</summary>
    public void AnswerNotFoundForUnknownPatients(TenantId tenant) => _mock.For(tenant).AnswerNotFoundForUnknownPatients();

    /// <summary>
    /// 開発の環境の組み立てだけが使う：会計の結果の照会のときに、その患者・その日に伝票のない受付がちょうど1つなら、架空の金額（請求 1230 円・入金 1230 円・未収 0 円）で
    /// 会計を確定させる（開発の初期データの命令は別のプロセスで、模擬の記憶に伝票を足せないため。HTTP の口にしない。billing-link-m3.md 14.7）。
    /// </summary>
    public void SettleOnInquiryForEveryTenant() => _mock.SettleOnInquiryForEveryTenant();

    /// <summary>
    /// 開発の環境の組み立てだけが使う：どの医療機関でも、レセコンの患者の台帳に置く患者（レセコンでの患者登録を模す）。ZERO から送った受付は識別情報を持たないので、
    /// 開発の環境・通し試験で ZERO が持ち主の受付の会計の結果を照会して見つける（found）には、その患者番号の識別情報が台帳に要る（billing-link-m3.md 14.7）。
    /// その医療機関の台帳に同じ番号があれば変えない。HTTP の口にしない。
    /// </summary>
    public void RegisterPatientsForEveryTenant(IEnumerable<MockRegisteredPatient> patients)
    {
        ArgumentNullException.ThrowIfNull(patients);
        _mock.RegisterPatientsForEveryTenant([.. patients]);
    }

    /// <summary>
    /// 開発の環境の組み立てだけが使う：どの医療機関でも、この患者番号の照会に「いない」と答える（ほかの台帳にない番号は、今までどおり答えない。#1636）。
    /// HTTP の口にしない。
    /// </summary>
    public void AnswerNotFoundForEveryTenant(IEnumerable<ExternalPatientNumber> numbers)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        _mock.AnswerNotFoundForEveryTenant([.. numbers]);
    }

    // ---- 中途データ（billing-medical-data.md 5.2。試験の工場からだけ使う） ----

    /// <summary>
    /// レセコンの職員が手で入れた中途データを置き、相手の識別子を返す（ZERO の送信として受け付けたものには数えない＝<see cref="MockReceiptSystem.ReceivedMedicalData"/> に出ない）。
    /// 照会（FindMedicalDataAsync）と、同じ鍵の2回目（エラー80）には数える。
    /// </summary>
    public ExternalMedicalDataRef PlaceMedicalData(
        TenantId tenant, ExternalPatientNumber patient, DateOnly serviceDate, ReceiptDepartmentCode department, ReceiptPhysicianCode physician, DateTimeOffset registeredAt) =>
        _mock.Medical(tenant).Place(patient, serviceDate, department, physician, registeredAt);

    /// <summary>中途データに会計済みの印を付ける（会計済みは削除できず、照会には出る）。なければ例外。</summary>
    public void MarkMedicalDataBilled(TenantId tenant, ExternalMedicalDataRef reference)
    {
        if (reference.Value is not { } text || !_mock.Medical(tenant).MarkBilled(text))
        {
            throw new InvalidOperationException("会計済みにする中途データがありません。");
        }
    }

    /// <summary>その鍵の FindMedicalDataAsync を Unknown にする（送信・削除は変わらない）。</summary>
    public void FailMedicalDataList(TenantId tenant, ExternalPatientNumber patient, DateOnly serviceDate, ReceiptDepartmentCode department, UnknownCause cause) =>
        _mock.Medical(tenant).FailList(patient.Value, serviceDate, department.Value, cause);

    /// <summary><see cref="FailMedicalDataList"/> を戻す。</summary>
    public void RestoreMedicalDataList(TenantId tenant, ExternalPatientNumber patient, DateOnly serviceDate, ReceiptDepartmentCode department) =>
        _mock.Medical(tenant).RestoreList(patient.Value, serviceDate, department.Value);

    private static MockReceiptSystem.KnownCodes Codes(IEnumerable<ReceiptPhysicianCode> physicians, IEnumerable<ReceiptDepartmentCode> departments)
    {
        ArgumentNullException.ThrowIfNull(physicians);
        ArgumentNullException.ThrowIfNull(departments);
        return new(
            new HashSet<string>(physicians.Select(p => p.Value ?? throw new ArgumentException("医師コードが検証を経ていません。", nameof(physicians))), StringComparer.Ordinal),
            new HashSet<string>(departments.Select(d => d.Value ?? throw new ArgumentException("診療科コードが検証を経ていません。", nameof(departments))), StringComparer.Ordinal));
    }

    private static ExternalPatientNumber Number(string text) =>
        ExternalPatientNumber.TryParse(text, out var value) ? value : throw new InvalidOperationException("模擬の相手の患者番号の形が誤っています。");

    private static ReceiptPhysicianCode Physician(string text) =>
        ReceiptPhysicianCode.TryParse(text, out var value) ? value : throw new InvalidOperationException("模擬の相手の医師コードの形が誤っています。");
}

/// <summary>#428 の故障の場面（<see cref="MockReceiptSystemControl.Arrange"/>。billing-link-m3.md 9節の BL-2、7.1 の M3B-04・05・11・12）。</summary>
public enum MockReceiptFault
{
    /// <summary>相手に別の内容の受付がすでにある（一覧の後・送信の前にできた受付を模す）。送信は16、照会はいつも別の医師・受付時刻の受付。一覧には最初の送信から出す。</summary>
    DifferentVisitAlreadyThere,

    /// <summary>照会・一覧で、受付の医師・受付時刻が欠ける。送信はふつうに受理。</summary>
    FoundFactsMissing,

    /// <summary>同じ患者・日・診療科の会計済みの受付がある。送信は16 にせず受理。一覧には相手の受付として出す。</summary>
    BilledVisitAlreadyThere,

    /// <summary>保険組合せの違う受付がある。送信は16 にせず受理。一覧には相手の受付として出す。</summary>
    OtherInsuranceCombinationVisitAlreadyThere,

    /// <summary>レセコンの側の受付の患者の識別情報（氏名カナ・生年月日）が欠ける。</summary>
    PatientIdentityMissing,

    /// <summary>レセコンの側の受付の氏名カナが ZERO の規則に外れる（半角カナ）。生年月日はある。</summary>
    PatientKanaOutsideZeroRules,

    /// <summary>(a) 中途データの1回目の送信を記憶に残してから Unknown(Timeout)（照会すると見つかり、登録の時刻は試行の中）。</summary>
    MedicalDataStoredThenTimeout,

    /// <summary>(b) 中途データの1回目の送信を記憶に残さず Unknown(Timeout)（照会では見つからず、送り直すと受理）。</summary>
    MedicalDataLostTimeout,

    /// <summary>(c) 中途データを警告つきで受理（AcceptedWithWarning。符号 W01）。</summary>
    MedicalDataAcceptedWithWarning,

    /// <summary>(d) 中途データの一部（薬）だけが登録される（Partial(Drugs)。ORCA の結果 21 の形）。</summary>
    MedicalDataPartialDrugsOnly,

    /// <summary>(d) 中途データの一部（病名）だけが登録される（Partial(Diseases)。ORCA の結果 20 の形。BL-4b）。</summary>
    MedicalDataPartialDiseasesOnly,

    /// <summary>(e) 来院の送信を警告つきで受理（AcceptedWithWarning。ORCA の acceptmodv2 01 の K2 の形）。</summary>
    VisitAcceptedWithWarning,

    /// <summary>(f) 「会計待ち」の印の1回目が Unknown(Timeout)（付け直すと付く）。</summary>
    AwaitingBillingMarkUnknown,
}

/// <summary>レセコンの側で作る受付（<see cref="MockReceiptSystemControl.CreateReceiptSideVisit"/>）。架空の値だけ。<see cref="ToString"/> は値を出さない。</summary>
public sealed record MockReceiptSideVisit(
    ExternalPatientNumber Patient, DateOnly ServiceDate, ReceiptDepartmentCode Department, TimeOnly VisitTime, ReceiptPhysicianCode Physician, ReceiptPatientIdentity? Identity)
{
    public override string ToString() => "MockReceiptSideVisit(***)";
}
