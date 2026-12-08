using System.Reflection;
using Zero.Kernel.Identifiers;
using Zero.Modules.BillingLink;
using Zero.ReceiptSystem.Mock;

namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// #428（BL-2、リスクA）の受入試験の道具：M3 の部品の口（docs/specs/billing-link-m3.md 5節）を反射で呼ぶ包み。
/// 実装より先に qa が書いた。5節に書かれた名前と並び（<c>ReceiptVisitQuery</c> の <c>VisitTime</c>・<c>KnownRef</c>、<c>Found</c> の <c>Facts</c>、
/// <c>ListVisitsAsync</c>・<c>ReceiptVisitListQuery</c>・<c>ReceiptVisitListItem</c>・<c>ReceiptPatientIdentity</c>、<c>UnknownCause.AmbiguousMatch</c>）に合わせる。
/// 項目は既存の <see cref="BillingReflection"/> と同じく型で探す（項目名に頼らない）。
/// </summary>
public static class M3Port
{
    /// <summary>5節の並びで ReceiptVisitSubmission を作る。<paramref name="physicianCode"/> が null なら医師コードは <c>default</c>（検証を経ていない値＝医師コードのない送信）。</summary>
    public static object MakeSubmission(
        Guid tenant, string patient, DateOnly date, string department, TimeOnly visitTime, string? physicianCode,
        int attemptNumber = 1, int recordCount = 1, Guid? encounter = null)
    {
        var type = BillingReflection.Find("ReceiptVisitSubmission");
        var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p => p.ParameterType.Name switch
        {
            "TenantId" => (object)new TenantId(tenant),
            "BillingSubmissionId" => BillingReflection.MakeId(p.ParameterType, Guid.NewGuid()),
            "Int32" => p.Name?.Contains("Attempt", StringComparison.OrdinalIgnoreCase) == true ? attemptNumber : recordCount,
            "EncounterId" => BillingReflection.MakeId(p.ParameterType, encounter ?? Guid.NewGuid()),
            "ExternalPatientNumber" => BillingReflection.Make(p.ParameterType, patient),
            "DateOnly" => date,
            "TimeOnly" => visitTime,
            "ReceiptDepartmentCode" => BillingReflection.Make(p.ParameterType, department),
            "StaffId" => BillingReflection.MakeId(p.ParameterType, Guid.NewGuid()),
            "ReceiptPhysicianCode" => physicianCode is null ? Activator.CreateInstance(p.ParameterType)! : BillingReflection.Make(p.ParameterType, physicianCode),
            "ReceiptVisitKind" => Enum.Parse(p.ParameterType, "First"),
            _ => throw new Xunit.Sdk.XunitException($"ReceiptVisitSubmission の引数 {p.ParameterType.Name} を作れない（billing-link-m3.md 5節の並びと違う）。"),
        }).ToArray();
        return ctor.Invoke(args);
    }

    /// <summary>5節の並びで ReceiptVisitQuery を作る（Tenant, Patient, ServiceDate, Department, VisitTime, KnownRef?）。</summary>
    public static object MakeQuery(Guid tenant, string patient, DateOnly date, string department, TimeOnly visitTime, string? knownRef = null)
    {
        var type = BillingReflection.Find("ReceiptVisitQuery");
        var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p =>
        {
            var underlying = Nullable.GetUnderlyingType(p.ParameterType);
            if (underlying?.Name == "ExternalVisitRef") return knownRef is null ? null : BillingReflection.Make(underlying, knownRef);
            return p.ParameterType.Name switch
            {
                "TenantId" => (object?)new TenantId(tenant),
                "ExternalPatientNumber" => BillingReflection.Make(p.ParameterType, patient),
                "DateOnly" => date,
                "TimeOnly" => visitTime,
                "ReceiptDepartmentCode" => BillingReflection.Make(p.ParameterType, department),
                "ExternalVisitRef" => knownRef is null ? null : BillingReflection.Make(p.ParameterType, knownRef),
                _ => throw new Xunit.Sdk.XunitException($"ReceiptVisitQuery の引数 {p.ParameterType.Name} を作れない（billing-link-m3.md 5節の並びと違う）。"),
            };
        }).ToArray();
        return ctor.Invoke(args);
    }

    public static object MakeListQuery(Guid tenant, DateOnly date)
    {
        var type = BillingReflection.Find("ReceiptVisitListQuery");
        var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p => p.ParameterType.Name switch
        {
            "TenantId" => (object)new TenantId(tenant),
            "DateOnly" => date,
            _ => throw new Xunit.Sdk.XunitException($"ReceiptVisitListQuery の引数 {p.ParameterType.Name} を作れない（billing-link-m3.md 5節は Tenant と ServiceDate）。"),
        }).ToArray();
        return ctor.Invoke(args);
    }

    public static async Task<object> CallAsync(object adapter, string method, object argument, CancellationToken ct)
    {
        var info = adapter.GetType().GetMethod(method) ?? throw new Xunit.Sdk.XunitException($"部品に {method} がない（billing-link-m3.md 5節）。");
        Task task;
        try
        {
            task = (Task)info.Invoke(adapter, [argument, ct])!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }

        await task;
        return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }

    public static async Task<Outcome> SubmitAsync(object adapter, object submission, CancellationToken ct) =>
        Outcome.From(await CallAsync(adapter, "SubmitVisitAsync", submission, ct));

    public static async Task<FoundView> FindAsync(object adapter, object query, CancellationToken ct) =>
        FoundView.From(await CallAsync(adapter, "FindVisitAsync", query, ct));

    public static async Task<ListView> ListAsync(object adapter, Guid tenant, DateOnly date, CancellationToken ct) =>
        ListView.From(await CallAsync(adapter, "ListVisitsAsync", MakeListQuery(tenant, date), ct));

    internal static TimeOnly? FlatTime(object? value) => value switch
    {
        null => null,
        TimeOnly t => t,
        _ => null,
    };

    /// <summary>ReceiptVisitFacts（医師・診療科・受付時刻。5節）を開く。項目は型で探す。</summary>
    public static FactsView? Facts(object? facts)
    {
        if (facts is null) return null;
        string? physician = null, department = null;
        TimeOnly? time = null;
        foreach (var p in facts.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
        {
            var name = (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType).Name;
            var value = p.GetValue(facts);
            if (name == "ReceiptPhysicianCode") physician = BillingReflection.Flat(value);
            else if (name == "ReceiptDepartmentCode") department = BillingReflection.Flat(value);
            else if (name == "TimeOnly") time = FlatTime(value);
        }

        return new FactsView(physician, department, time);
    }

    public static object? PropertyOfType(object item, string typeName) =>
        item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0)
            .FirstOrDefault(p => (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType).Name == typeName)?.GetValue(item);
}

/// <summary>照会の事実（5節の ReceiptVisitFacts）。項目がないときは null（相手の応答にない）。</summary>
public sealed record FactsView(string? Physician, string? Department, TimeOnly? VisitTime);

/// <summary>照会の結果を、種類・相手の識別子・不明の原因・事実に開いたもの。</summary>
public sealed record FoundView(string Kind, string? VisitRef, string? Cause, FactsView? Facts, string ToStringText)
{
    public bool IsFound => Kind == "Found";

    public static FoundView From(object outcome)
    {
        var basic = Outcome.From(outcome);
        var facts = M3Port.Facts(M3Port.PropertyOfType(outcome, "ReceiptVisitFacts"));
        return new FoundView(basic.Kind, basic.VisitRef, basic.Cause, facts, basic.ToStringText);
    }

    public override string ToString() => $"{Kind}(ref={VisitRef}, cause={Cause}, facts={Facts})";
}

/// <summary>一覧の1行（5節の ReceiptVisitListItem）。</summary>
public sealed record ListItemView(string Ref, string Patient, DateOnly ServiceDate, string Department, FactsView? Facts, bool HasIdentity, string? NameKana, DateOnly? BirthDate);

/// <summary>一覧の結果（Listed か Unknown）。</summary>
public sealed record ListView(string Kind, IReadOnlyList<ListItemView> Items)
{
    public bool IsListed => Kind == "Listed";

    public static ListView From(object outcome)
    {
        var kind = outcome.GetType().Name;
        var items = new List<ListItemView>();
        var list = outcome.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(p => p.PropertyType != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(p.PropertyType))?.GetValue(outcome);
        if (list is System.Collections.IEnumerable rows)
        {
            foreach (var row in rows)
            {
                var identity = M3Port.PropertyOfType(row, "ReceiptPatientIdentity");
                string? kana = null;
                DateOnly? birth = null;
                if (identity is not null)
                {
                    foreach (var p in identity.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
                    {
                        var value = p.GetValue(identity);
                        if (value is string s) kana = s;
                        else if (value is DateOnly d) birth = d;
                    }
                }

                items.Add(new ListItemView(
                    BillingReflection.Flat(M3Port.PropertyOfType(row, "ExternalVisitRef"))!,
                    BillingReflection.Flat(M3Port.PropertyOfType(row, "ExternalPatientNumber"))!,
                    (DateOnly)M3Port.PropertyOfType(row, "DateOnly")!,
                    BillingReflection.Flat(M3Port.PropertyOfType(row, "ReceiptDepartmentCode"))!,
                    M3Port.Facts(M3Port.PropertyOfType(row, "ReceiptVisitFacts")),
                    identity is not null, kana, birth));
            }
        }

        return new ListView(kind, items);
    }
}

/// <summary>#428 の故障の値・試験用の手段で起こす場面。</summary>
public enum Issue428Fault
{
    /// <summary>相手に別の内容の受付がすでにある（一覧の後・送信の前にできた受付を模す）。送信は16、照会はいつも別の医師・受付時刻の受付。一覧には、最初の送信（16）の前は出さず、最初の送信から以後は出す（設計メモ 7.1 の M3B-04「その受付は以後の一覧に出る」）。</summary>
    DifferentVisitAlreadyThere,

    /// <summary>照会の Found の項目（医師・受付時刻）が欠ける。送信はふつうに受理。</summary>
    FoundFactsMissing,

    /// <summary>同じ患者・日・診療科の会計済みの受付がある。送信は16 にせず受理。一覧には相手の受付として出す。</summary>
    BilledVisitAlreadyThere,

    /// <summary>保険組合せの違う受付がある。送信は16 にせず受理。一覧には相手の受付として出す。</summary>
    OtherInsuranceCombinationVisitAlreadyThere,

    /// <summary>レセコンの側の受付の患者の識別情報（氏名カナ・生年月日）が欠ける。</summary>
    PatientIdentityMissing,

    /// <summary>レセコンの側の受付の氏名カナが ZERO の規則に外れる（半角カナなど）。</summary>
    PatientKanaOutsideZeroRules,
}

/// <summary>レセコンの側で作る受付（receipt_system の試験用）。架空の値だけ。</summary>
public sealed record ReceiptSideVisit(string Patient, DateOnly ServiceDate, string Department, TimeOnly VisitTime, string Physician, string? NameKana, DateOnly? BirthDate);

/// <summary>
/// 模擬の相手の、試験のコードと開発の初期データからだけ使う手段（#428 の受入条件。製品の HTTP の口にしない）への結び口。
/// <para>
/// 設計メモ（billing-link-m3.md 5節・9節の BL-2、billing-link.md 10節）は、この手段の名前・引数の形も、故障を起こす患者番号の値も決めていないので、
/// 受入試験（qa）は意味だけを決め、実装の PR（#428）で、各メソッドを模擬の相手の手段 <see cref="MockReceiptSystemControl"/>（DI に登録しない型）に1対1で結んだ。
/// 故障を起こす患者番号は <see cref="MockReceiptSystemControl.Arrange"/> が医療機関ごとに割り当てる。
/// </para>
/// </summary>
public sealed class MockTestMeans(object mock)
{
    public object Mock { get; } = mock;

    private MockReceiptSystemControl Control => new((MockReceiptSystem)Mock);

    private static ExternalPatientNumber Number(string text) => ExternalPatientNumber.TryParse(text, out var v) ? v : throw new Xunit.Sdk.XunitException($"患者番号 '{text}' の形が誤っている。");

    private static ReceiptDepartmentCode Department(string text) => ReceiptDepartmentCode.TryParse(text, out var v) ? v : throw new Xunit.Sdk.XunitException($"診療科コード '{text}' の形が誤っている。");

    private static ReceiptPhysicianCode Physician(string text) => ReceiptPhysicianCode.TryParse(text, out var v) ? v : throw new Xunit.Sdk.XunitException($"医師コード '{text}' の形が誤っている。");

    private static ExternalVisitRef VisitRef(string text) => ExternalVisitRef.TryParse(text, out var v) ? v : throw new Xunit.Sdk.XunitException($"識別子 '{text}' の形が誤っている。");

    /// <summary>その医療機関で模擬が知る医師コード・診療科コードを入れる（試験の工場と開発の初期データが使う。#428 の受入条件1）。</summary>
    public void Know(Guid tenant, IReadOnlyCollection<string> physicianCodes, IReadOnlyCollection<string> departmentCodes) =>
        Control.Know(new TenantId(tenant), physicianCodes.Select(Physician), departmentCodes.Select(Department));

    /// <summary>
    /// 故障の場面を用意し、その場面を起こす患者番号を返す。患者番号の決まった値で起こすもの（billing-link.md 10.2 の流儀）はその値を返すだけでよい。
    /// 一覧に前からある受付として出す必要があるもの（会計済み・保険組合せ違い・識別情報の故障）は、その日・その診療科にレセコンの側の受付を置いてから返す。
    /// 返す番号は、同じ医療機関で呼ぶたびに別の患者になること（並べて使うため）。
    /// <see cref="Issue428Fault.DifferentVisitAlreadyThere"/> の受付は、送る前の確かめの一覧（最初の送信の前）には出さず、
    /// その患者番号の最初の送信（16 を返したとき）から以後の一覧に出す（一覧の後・送信の前にできた受付を模すため。M3B-04 の「以後の一覧に出る」）。
    /// 送らずに照会だけしたときに一覧に出すかは決めない。
    /// </summary>
    public string Arrange(Guid tenant, Issue428Fault fault, DateOnly date, string department) =>
        Control.Arrange(new TenantId(tenant), fault switch
        {
            Issue428Fault.DifferentVisitAlreadyThere => MockReceiptFault.DifferentVisitAlreadyThere,
            Issue428Fault.FoundFactsMissing => MockReceiptFault.FoundFactsMissing,
            Issue428Fault.BilledVisitAlreadyThere => MockReceiptFault.BilledVisitAlreadyThere,
            Issue428Fault.OtherInsuranceCombinationVisitAlreadyThere => MockReceiptFault.OtherInsuranceCombinationVisitAlreadyThere,
            Issue428Fault.PatientIdentityMissing => MockReceiptFault.PatientIdentityMissing,
            Issue428Fault.PatientKanaOutsideZeroRules => MockReceiptFault.PatientKanaOutsideZeroRules,
            _ => throw new ArgumentOutOfRangeException(nameof(fault), fault, null),
        }, date, Department(department)).Value;

    /// <summary>同じ鍵（患者番号・診療日・診療科）に、受付時刻の違う2つの受付を作り、それぞれの相手の識別子を返す（M3B-06 で使う）。</summary>
    public (string First, string Second) AddTwoVisitsOnSameKey(Guid tenant, string patient, DateOnly date, string department, TimeOnly first, TimeOnly second, string physician)
    {
        var (a, b) = Control.AddTwoVisitsOnSameKey(new TenantId(tenant), Number(patient), date, Department(department), first, second, Physician(physician));
        return (a.Value, b.Value);
    }

    /// <summary>レセコンの側で受付を作り（持ち主が receipt_system の試験用）、相手の識別子を返す（BL-3 で使う）。</summary>
    public string CreateReceiptSideVisit(Guid tenant, ReceiptSideVisit visit) =>
        Control.CreateReceiptSideVisit(new TenantId(tenant), new MockReceiptSideVisit(
            Number(visit.Patient), visit.ServiceDate, Department(visit.Department), visit.VisitTime, Physician(visit.Physician),
            visit.NameKana is null && visit.BirthDate is null ? null : new ReceiptPatientIdentity(visit.NameKana, visit.BirthDate))).Value;

    /// <summary>レセコンの側を直す：その鍵の受付の医師・受付時刻を、指定の値にする（M3B-04 の「レセコンの側を直した後の照会で受理」）。</summary>
    public void FixReceiptSide(Guid tenant, string patient, DateOnly date, string department, TimeOnly visitTime, string physician) =>
        Control.FixReceiptSide(new TenantId(tenant), Number(patient), date, Department(department), visitTime, Physician(physician));

    /// <summary>レセコンの側で受付を取り消す（相手の識別子で指す）。取り消した受付は一覧に出ない。</summary>
    public void CancelReceiptSide(Guid tenant, string visitRef) =>
        Control.CancelReceiptSide(new TenantId(tenant), VisitRef(visitRef));
}
