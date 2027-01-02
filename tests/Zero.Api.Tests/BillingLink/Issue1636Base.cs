using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;

using Npgsql;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計連携 M4-10 の A：レセコンの患者の照会と照らし、早すぎる照会（#1636、リスクA）の受入試験の共通部分。
/// 実装より先に、実装者とは別に qa が書いた（実装前なので Status=Pending の試験は落ちる）。
/// 設計メモ：docs/specs/orca-adapter.md 4節・5節（試験の番号 OR-01〜11・OR-29 は 9.3 の表）。危険事象：HZ-106・HZ-107・HZ-108・HZ-001・HZ-003。
/// <para>
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、このファイルだけを直す。PR 本文にも挙げた）：
/// (1) 照会の結果は部品の包みで口ごとに作る（<see cref="AnswerPatient"/>・<see cref="Answer"/>）。結果の型は ReceiptPatientOutcome の入れ子
///     （Found・NotFound・AuthFailure・NotDelivered・Unknown・NotSupported。4.1）。模擬の台帳にない番号を NotFound にする手段（4.5。名前が決まっていない）は使わない。
/// (2) 部品の性質 <c>ReceiptSystemTraits</c> は IReceiptSystemAdapter の口（名前は決まっていない）が返すと考え、戻り値の型の名前で捕まえて PatientInquiryOptional を偽にする
///     （<see cref="PatientInquiryRequired"/>。3つの真偽が偽の、模擬でない部品を模す）。
/// (3) 送る前の照らしの監査の「受付つき」は、対象（target_type・target_id）が <c>encounter</c>・受付の ID であること。
/// (4) <c>inquirableAt</c>・<c>inquiryWaitSeconds</c> は、<c>needsInquiry</c> と同じ物の中に並ぶ（5節）。
/// (5) 409 の本文の differentItems・notComparableItems は最上位の文字列の配列。当たる項目がない側は空の配列か、項目がない。
/// </para>
/// 架空の値：患者は「試験　n番」（男、カナは重ならない）。相手の患者の目印はカナ「ベツジン　メジルシ」・生年月日 1931-02-03（ZERO の患者のどれとも違う）。
/// </summary>
public abstract class Issue1636Base : Issue542Base
{
    protected const string FindPatient = "FindPatientAsync";
    protected const string LinkReviews = "/api/billing/patient-link-reviews";
    protected const string MismatchAudit = "billing_link.receipt_identity_mismatch";
    protected const string SexConfirmedAudit = "billing_link.patient_link_sex_confirmed";

    /// <summary>相手の別の患者の目印。応答・ログ・監査のどこにも出てはいけない。</summary>
    protected const string StrangerKana = "ベツジン　メジルシ";
    protected static readonly DateOnly StrangerBirth = new(1931, 2, 3);

    // ---------- 部品の包み（患者の照会・一覧の性別・性質） ----------

    /// <summary>患者の照会の答え（設定してから外すまで、何回でも同じ答えを返す）。null なら本物の模擬の相手に回す。</summary>
    protected Func<MethodInfo, object?[], object?, object?>? PatientInquiry { get; set; }

    /// <summary>照会された（相手に渡った）レセコンの患者番号。</summary>
    protected ConcurrentQueue<string?> AskedNumbers { get; } = new();

    /// <summary>レセコンの受付の一覧の、全部の行の相手の側の性別（male・female）。null なら模擬が返すまま。</summary>
    protected string? VisitListSex { get; set; }

    /// <summary>患者の照会に答えないことを許さない部品（模擬でない部品）を模す（推測 (2)）。</summary>
    protected virtual bool PatientInquiryRequired => false;

    protected override Func<MethodInfo, object?[], object?, object?>? AdapterBehavior
    {
        get
        {
            var inner = base.AdapterBehavior!;
            return (method, args, real) =>
            {
                if (typeof(Task).IsAssignableFrom(method.ReturnType)) Interlocked.Increment(ref _all); // 性質（Traits）などの読みは数えない
                if (method.Name == FindPatient)
                {
                    AskedNumbers.Enqueue(NumberIn(args[0]));
                    if (PatientInquiry is { } answer) Next(FindPatient, answer);
                }

                var result = inner(method, args, real);
                if (method.Name == "ListVisitsAsync" && VisitListSex is { } sex) return Mapped(method, result!, outcome => WithSex(method, outcome, sex));
                return PatientInquiryRequired && method.ReturnType.Name == "ReceiptSystemTraits" ? Required(result!) : result;
            };
        }
    }

    private int _all;

    /// <summary>相手に届く口（Task を返す口）が呼ばれた回数の合計。「部品を呼ばない」の確かめに使う。</summary>
    protected int AllCalls => Volatile.Read(ref _all);

    private static string? NumberIn(object? query)
    {
        var property = query?.GetType().GetProperties().FirstOrDefault(p => p.PropertyType.Name == "ExternalPatientNumber");
        return BillingReflection.Flat(property?.GetValue(query));
    }

    private static object Required(object traits)
    {
        var copy = traits.GetType().GetMethod("<Clone>$")?.Invoke(traits, null) ?? traits;
        var optional = copy.GetType().GetProperty("PatientInquiryOptional")
            ?? throw new Xunit.Sdk.XunitException("ReceiptSystemTraits に PatientInquiryOptional がない（orca-adapter.md 4.5）。");
        optional.SetValue(copy, false);
        return copy;
    }

    private static object WithSex(MethodInfo method, object outcome, string sex)
    {
        if (outcome.GetType().Name != "Listed") return outcome;
        var items = ((System.Collections.IEnumerable)outcome.GetType().GetProperties().First(p => p.PropertyType != typeof(string)
            && typeof(System.Collections.IEnumerable).IsAssignableFrom(p.PropertyType)).GetValue(outcome)!).Cast<object>().ToList();
        var copies = Array.CreateInstance(BillingReflection.Find("ReceiptVisitListItem"), items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var copy = items[i].GetType().GetMethod("<Clone>$")!.Invoke(items[i], null)!;
            var identity = copy.GetType().GetProperty("PatientIdentity")!;
            var old = identity.GetValue(copy);
            var kana = (string?)old?.GetType().GetProperty("NameKana")!.GetValue(old);
            var birth = (DateOnly?)old?.GetType().GetProperty("BirthDate")!.GetValue(old);
            identity.SetValue(copy, BillingReflection.Identity(kana, birth, sex));
            copies.SetValue(copy, i);
        }

        return MakeOutcome(method, "Listed", copies);
    }

    private static object Done(MethodInfo method, object value) =>
        typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(null, [value])!;

    /// <summary>口の結果を見て（または替えて）返す。</summary>
    protected static object Mapped(MethodInfo method, object task, Func<object, object> map) =>
        typeof(Issue1636Base).GetMethod(nameof(MappedAsync), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(method.ReturnType.GetGenericArguments()[0]).Invoke(null, [task, map])!;

    private static async Task<T> MappedAsync<T>(Task<T> task, Func<object, object> map) => (T)map((await task)!);

    private static async Task<T> AfterAsync<T>(Func<Task> before, Func<object> value)
    {
        await before();
        return (T)value();
    }

    /// <summary>照会に、結果 <paramref name="caseName"/> で答える。</summary>
    protected void Answer(string caseName, params object?[] values) => PatientInquiry = (m, _, _) => Done(m, MakeOutcome(m, caseName, values));

    /// <summary>照会に、この患者で答える（番号は相手が返した番号）。</summary>
    protected void AnswerPatient(string number, string? kana, DateOnly? birth, string? sex) => PatientInquiry = (m, _, _) => Done(m, Found(m, number, kana, birth, sex));

    /// <summary>照会の間（ZERO のトランザクションの外）に別の職員の操作を1回だけ挟んでから、この患者で答える。</summary>
    protected void AnswerPatientAfter(Func<Task> meanwhile, string number, string? kana, DateOnly? birth, string? sex)
    {
        PatientInquiry = (m, _, _) =>
        {
            PatientInquiry = null; // 挟む操作と、その後の照会のやり直しは、下の答えか模擬に回す
            return typeof(Issue1636Base).GetMethod(nameof(AfterAsync), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(m.ReturnType.GetGenericArguments()[0]).Invoke(null, [meanwhile, () =>
                {
                    AnswerPatient(number, kana, birth, sex);
                    return Found(m, number, kana, birth, sex);
                }])!;
        };
    }

    /// <summary>照会の答えを1つ作る（呼ぶたびに答えを変える台本のため）。</summary>
    protected static object FoundTask(MethodInfo method, string number, string? kana, DateOnly? birth, string? sex) => Done(method, Found(method, number, kana, birth, sex));

    private static object Found(MethodInfo method, string number, string? kana, DateOnly? birth, string? sex)
    {
        var type = BillingReflection.Find("ReceiptPatientRecord");
        var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var record = ctor.Invoke(ctor.GetParameters().Select(p => p.ParameterType.Name switch
        {
            "ExternalPatientNumber" => BillingReflection.Make(p.ParameterType, number),
            "ReceiptPatientIdentity" => BillingReflection.Identity(kana, birth, sex, p.ParameterType),
            var other => throw new Xunit.Sdk.XunitException($"ReceiptPatientRecord の引数 {other} を作れない（orca-adapter.md 4.1）。"),
        }).ToArray());
        return MakeOutcome(method, "Found", record);
    }

    // ---------- 患者と対応づけ ----------

    /// <summary>ZERO の患者（対応づけの前）。</summary>
    protected sealed record Zero1636(string Id, string Number, string Kana, DateOnly Birth);

    protected static async Task<Zero1636> ZeroPatientAsync(Setup s, int i, string sex = "male")
    {
        var body = Distinct(i);
        body["sex"] = sex;
        var p = await RegisterOkAsync(s.Clerk, body);
        return new Zero1636(p.Id, p.Number, (string)body["nameKana"]!,
            DateOnly.ParseExact((string)body["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    protected static Task<HttpResponseMessage> LinkPatientAsync(Browser browser, Zero1636 p, string external, bool? sexConfirmed = null)
    {
        var body = new JsonObject { ["externalPatientNumber"] = external, ["confirmedPatientNumber"] = p.Number };
        if (sexConfirmed is not null) body["sexNotComparedConfirmed"] = sexConfirmed;
        return browser.PostAsync($"/api/patients/{p.Id}/receipt-system-link", body);
    }

    /// <summary>その患者の対応づけの行（番号・verification）。古い順。</summary>
    protected async Task<IReadOnlyList<(string Number, string Verification)>> LinksOfAsync(string patientId) =>
        (await RowsAdminAsync("SELECT external_patient_number AS n, verification AS v FROM billing_link.patient_link WHERE patient_id = @p ORDER BY linked_at, id",
            ("p", Guid.Parse(patientId)))).Select(r => ((string)r["n"]!, (string)r["v"]!)).ToList();

    protected async Task AssertNotLinkedAsync(Zero1636 p)
    {
        Assert.Empty(await LinksOfAsync(p.Id));
        Assert.Equal(0L, await AdminCountAsync("SELECT count(*) FROM billing_link.patient_link_current WHERE patient_id = @p", ("p", Guid.Parse(p.Id))));
    }

    /// <summary>所有者の接続で、患者の今の対応の番号だけを付け替える（M4-18 の付け替えはまだないので、試験の準備で作る。4.2）。</summary>
    protected async Task RelinkAsOwnerAsync(Setup s, string patientId, string number) => Assert.Equal(1, await ExecAdminAsync("""
        WITH a AS (
          INSERT INTO billing_link.patient_link (id, tenant_id, patient_id, external_patient_number, linked_at, linked_by, verification)
          VALUES (gen_random_uuid(), @t, @p, @n, now(), @by, 'not_verified') RETURNING id)
        UPDATE billing_link.patient_link_current SET link_id = (SELECT id FROM a), external_patient_number = @n WHERE tenant_id = @t AND patient_id = @p
        """, ("t", s.Tenant.Id), ("p", Guid.Parse(patientId)), ("n", number), ("by", s.ClerkStaffId)));

    /// <summary>所有者の接続で対応を足す（画面の確かめを越えて重なった状態・多くの組を作る。この仕組みの前の対応を模す）。linkedAtSeconds は決まった時刻からの秒（同じ値なら同じ時刻になる）。</summary>
    protected async Task<string> LinkAsOwnerAsync(Setup s, string patientId, string number, int linkedAtSeconds)
    {
        var id = Guid.NewGuid();
        Assert.Equal(2, await ExecAdminAsync("""
            INSERT INTO billing_link.patient_link (id, tenant_id, patient_id, external_patient_number, linked_at, linked_by, verification)
            VALUES (@i, @t, @p, @n, timestamptz '2026-12-01 09:00:00+09' + make_interval(secs => @at), @by, 'not_verified');
            INSERT INTO billing_link.patient_link_current (tenant_id, patient_id, link_id, external_patient_number) VALUES (@t, @p, @i, @n);
            """, ("i", id), ("t", s.Tenant.Id), ("p", Guid.Parse(patientId)), ("n", number), ("at", linkedAtSeconds), ("by", s.ClerkStaffId)));
        return id.ToString();
    }

    // ---------- 応答と監査 ----------

    protected static string[] Items(JsonNode? body, string name) => body?[name] is JsonArray a ? a.Select(x => (string)x!).Order(StringComparer.Ordinal).ToArray() : [];

    /// <summary>患者の違いの 409。違う項目・比べられない項目がちょうどこれで、生の本文に相手の患者の値がない。</summary>
    protected static async Task AssertMismatchAsync(HttpResponseMessage response, string[] different, string[] notComparable)
    {
        var raw = await response.Content.ReadAsStringAsync(Ct);
        var body = await AssertStatusAsync(response, HttpStatusCode.Conflict, "receipt-patient-identity-mismatch");
        Assert.Equal(different.Order(StringComparer.Ordinal), Items(body, "differentItems"));
        Assert.Equal(notComparable.Order(StringComparer.Ordinal), Items(body, "notComparableItems"));
        AssertNoStranger(raw);
    }

    /// <summary>照会できないときの 503。関係のない患者と比べた結果を返さない。</summary>
    protected static async Task AssertUnavailableAsync(HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync(Ct);
        await AssertStatusAsync(response, HttpStatusCode.ServiceUnavailable, "receipt-patient-unavailable");
        Assert.DoesNotContain("differentItems", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("notComparableItems", raw, StringComparison.Ordinal);
        AssertNoStranger(raw);
    }

    /// <summary>生の本文に、相手の別の患者の値がない（日付は区切りのない形も見る）。</summary>
    protected static void AssertNoStranger(string raw)
    {
        foreach (var word in new[] { StrangerKana, "メジルシ", "1931-02-03", "19310203", "1931/02/03" })
            Assert.DoesNotContain(word, raw, StringComparison.Ordinal);
    }

    protected async Task AssertNoStrangerInLogsOrAuditAsync(Setup s)
    {
        AssertLogsDoNotContain("メジルシ", "1931-02-03", "19310203", "1931/02/03");
        foreach (var word in new[] { "メジルシ", "1931-02-03", "19310203", "nameKana", "birthDate" })
            Assert.False(await AuditRowsContainAsync(s.Tenant, word), $"監査に {word} が出ている（4.1：項目の名前・値は入れない）");
    }

    /// <summary>その患者の「患者の違い」の監査の行：主体の種類・対象の種類・対象の ID。</summary>
    protected async Task<IReadOnlyList<(string Actor, string? TargetType, string? Target)>> MismatchAuditsAsync(Setup s, string patientId) =>
        (await RowsAdminAsync("SELECT actor_kind AS k, target_type AS t, target_id::text AS i FROM audit.audit_entry WHERE tenant_id = @t AND action = @a AND patient_id = @p ORDER BY chain_seq",
            ("t", s.Tenant.Id), ("a", MismatchAudit), ("p", Guid.Parse(patientId)))).Select(r => ((string)r["k"]!, (string?)r["t"], (string?)r["i"])).ToList();

    // ---------- 送る前の照らし ----------

    /// <summary>送信（来院・中途データ）が相手に届いた回数（台本で答えた分も数える）。</summary>
    protected int Writes() => CallsOf("SubmitVisitAsync") + CallsOf("SubmitMedicalDataAsync");

    /// <summary>その番号を、ZERO の患者の識別情報どおり（性別は sex）に答える。</summary>
    protected void AnswerSame(Ready431 r, int person, string? sex = "male", string? number = null)
    {
        var body = Distinct(person);
        AnswerPatient(number ?? r.R.Number, (string)body["nameKana"]!, BirthOf(person), sex);
    }

    /// <summary>レセコンの受付を取り消せる受付（来院が受理され、中途データは送っておらず、記録は取り消してある）。</summary>
    protected async Task<Ready431> CancellableAsync(Setup s, int person)
    {
        var r = await Ready431Async(setup: s, prescriptions: _ => [], person: person, withAppointment: true);
        await VoidRecordAsync(r, r.RecordVersionId);
        return r;
    }

    protected static string KanaOf(int person) => (string)Distinct(person)["nameKana"]!;

    protected static DateOnly BirthOf(int person) =>
        DateOnly.ParseExact((string)Distinct(person)["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>台帳に何も書かれず、相手に何も届いていないことを、操作の前後で確かめる。</summary>
    protected async Task AssertNothingSentAsync(Setup s, Func<Task> act)
    {
        var (written, writes) = (await Written431Async(s.Tenant), Writes());
        await act();
        Assert.Equal(writes, Writes());
        Assert.Equal(written, await Written431Async(s.Tenant));
    }

    // ---------- 早すぎる照会 ----------

    /// <summary>409・状態の中の、needsInquiry と同じ物の待ちの2項目（なければ試験を落とす）。</summary>
    protected static (DateTimeOffset? At, int? Seconds) WaitOf(JsonNode? state)
    {
        var o = Assert.IsType<JsonObject>(state);
        Assert.True(o.ContainsKey("inquirableAt") && o.ContainsKey("inquiryWaitSeconds"), $"待ちの2項目がない（5節）：{o.ToJsonString()}");
        return ((DateTimeOffset?)o["inquirableAt"], (int?)o["inquiryWaitSeconds"]);
    }
}
