using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;

using Zero.Api.Tests.Auth;
using Zero.Api.Tests.Authorization;
using Zero.Kernel.Identifiers;

namespace Zero.Api.Tests.BillingLink;

/// <summary>
/// 会計連携 M3-13：会計の結果と「会計済み」（#542、REQ-510 の1〜4・REQ-502 の3、CASE-01-R12、リスクA）の受入試験の共通部分。
/// 実装より先に、実装者とは別に qa が書いた（実装前なので Status=Pending の試験は落ちる）。
/// 設計メモ：docs/specs/billing-link-m3.md 14節（試験の番号 M3B-26〜M3B-36 は 14.11 の表）。危険事象：HZ-106・HZ-129・HZ-130。
/// <para>
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、このファイルだけを直す。PR 本文にも挙げた）：
/// (1) 照会の 201 の本文と GET の本文は、14.9 の <c>settlement</c> の形を、最上位か <c>settlement</c> の下に置く（<see cref="SettlementOf"/>）。
///     会計済みの 200 の本文は <c>confirmation</c>（最上位か <c>state</c> の下）を持つ。
/// (2) 模擬の相手の手段 <c>MockReceiptSystemControl.SettleVisit</c> の引数の並びは設計メモにない（14.7。「伝票番号・まとめ伝票番号・金額を指定」）。
///     引数の型（TenantId・ExternalVisitRef・ReceiptInvoiceNumber・YenAmount?）と名前で結ぶ（<see cref="SettleAtReceipt"/>）。レセコンの受付は相手の識別子で指す。
/// (3) 故障（患者番号の違う応答など）は、模擬の相手の故障の値（14.7 は名前を決めていない）に頼らず、部品の包みで <c>FindSettlementsAsync</c> に台本の結果を返して作る
///     （<see cref="Listed"/>・<see cref="Respond"/>）。結果の型は ReceiptSettlementOutcome の入れ子（Listed・PatientNotFound・AuthFailure・NotDelivered・Unknown）。
/// (4) 表の名前：billing_link.settlement_inquiry・settlement_invoice・settlement_confirmation・settlement_confirmed_invoice。遷移の表は reception.encounter_status_change
///     （to_status・cause・source_id・encounter_id）。受付の状態は reception.encounter_state.status。
/// (5) 設定の読めない値の作り方は #434 と同じ（<see cref="Issue434Base.AddUnreadableSettingAsync"/>）。
/// (6) 拒否の記録は access.authorization_denial の行（#429 と同じ）。監査は audit.audit_entry の action。
/// </para>
/// 架空の値：患者は「試験　n番」、レセコンの患者番号は R で始まる英数字、伝票番号は I で始まる英数字、診療科 01。
/// </summary>
public abstract class Issue542Base : Issue434Base
{
    protected const string SettleOnFoundKey = "billing_link.settle_on_invoice_found";
    protected const string InquiryTable = "billing_link.settlement_inquiry";
    protected const string InvoiceTable = "billing_link.settlement_invoice";
    protected const string ConfirmationTable = "billing_link.settlement_confirmation";
    protected const string ConfirmedInvoiceTable = "billing_link.settlement_confirmed_invoice";
    protected const string FindMethod = "FindSettlementsAsync";

    private int _invoices;

    protected string NewInvoice() => $"I{Interlocked.Increment(ref _invoices):D4}{Guid.NewGuid().ToString("N")[..5].ToUpperInvariant()}";

    // ---------- API ----------

    protected static Task<HttpResponseMessage> InquireSettlementAsync(Browser browser, string encounterId, string patientId) =>
        browser.PostAsync($"{Enc}/{encounterId}/settlement-inquiries", new JsonObject { ["patientId"] = patientId });

    protected static Task<HttpResponseMessage> ConfirmSettlementAsync(Browser browser, string encounterId, string patientId, string inquiryId, Guid? key = null) =>
        browser.PostAsync($"{Enc}/{encounterId}/settlement-confirmations", new JsonObject
        {
            ["patientId"] = patientId,
            ["inquiryId"] = inquiryId,
            ["idempotencyKey"] = (key ?? Guid.NewGuid()).ToString(),
        });

    protected static Task<HttpResponseMessage> ViewSettlementAsync(Browser browser, string encounterId) => browser.GetAsync($"{Enc}/{encounterId}/settlement");

    protected static JsonNode SettlementOf(JsonNode body) => body["settlement"] ?? body;

    protected static async Task<JsonNode> InquireOkAsync542(Browser browser, string encounterId, string patientId)
    {
        var response = await InquireSettlementAsync(browser, encounterId, patientId);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"照会が {(int)response.StatusCode}（201 のはず）: {text}");
        return SettlementOf(JsonNode.Parse(text)!);
    }

    protected static async Task<JsonNode> ViewOkAsync(Browser browser, string encounterId)
    {
        var response = await ViewSettlementAsync(browser, encounterId);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"会計の結果の読みが {(int)response.StatusCode}: {text}");
        return SettlementOf(JsonNode.Parse(text)!);
    }

    protected static string SettleState(JsonNode settlement) => (string)settlement["state"]!;

    protected static string InquiryIdOf(JsonNode settlement) => (string)settlement["inquiryId"]!;

    protected static JsonArray InvoicesOf(JsonNode settlement) => (settlement["invoices"] as JsonArray) ?? [];

    /// <summary>問題の符号（problem+json の type の末尾）が <paramref name="code"/> であること。</summary>
    protected static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}（期待 {(int)status}）: {text}");
        Assert.Contains(Problem(code), text, StringComparison.Ordinal);
    }

    // ---------- 準備 ----------

    /// <summary>受付 1 件（記録を確定し、来院を送って受理。受付は診察終了）と、その患者のカナ・生年月日。</summary>
    protected sealed record Case542(Ready431 R, int Person, string Kana, DateOnly Birth)
    {
        public Setup S => R.S;

        public string EncounterId => R.EncounterId;

        public string PatientId => R.PatientId;

        public string Number => R.R.Number;

        public DateOnly Today => R.R.Today;
    }

    protected async Task<Case542> CaseAsync(Setup s, int person)
    {
        var r = await Ready431Async(setup: s, person: person);
        var body = Distinct(person);
        var kana = (string)body["nameKana"]!;
        var birth = DateOnly.ParseExact((string)body["birthDate"]!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        // ZERO の来院の送信は患者の識別情報を送らない。照会の表の4（識別情報の比べ）を通すには、レセコンの患者登録に当たる準備が要る（設計メモ 14.7「模擬の相手の患者の台帳」）。
        RegisterPatientAtReceipt(s.Tenant.Id, r.R.Number, kana, birth);
        return new Case542(r, person, kana, birth);
    }

    /// <summary>模擬の相手の患者の台帳に、患者番号の識別情報（氏名カナ・生年月日。#1636 の A から性別も）を置く（<c>MockReceiptSystemControl.RegisterPatient</c>。設計メモ 14.7）。</summary>
    protected void RegisterPatientAtReceipt(Guid tenant, string patientNumber, string kana, DateOnly birth, string? sex = null)
    {
        var control = Control();
        var method = control.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(m => m.Name == "RegisterPatient")
            ?? throw new Xunit.Sdk.XunitException("MockReceiptSystemControl.RegisterPatient（設計メモ 14.7）がまだない。");
        var args = method.GetParameters().Select(p => p.ParameterType.Name switch
        {
            "TenantId" => (object?)new TenantId(tenant),
            "ExternalPatientNumber" => BillingReflection.Make(p.ParameterType, patientNumber),
            "ReceiptPatientIdentity" => BillingReflection.Identity(kana, birth, sex, p.ParameterType),
            var other => throw new Xunit.Sdk.XunitException($"RegisterPatient の引数 {other} を結べない。"),
        }).ToArray();
        method.Invoke(control, args);
    }

    /// <summary>受付を作り、レセコンで会計を確定させる（模擬の相手に伝票を持たせる）。伝票番号を返す。</summary>
    protected async Task<string> SettledAtReceiptAsync(Case542 c, long billed = 3210, long paid = 3000, long? unpaid = 210, string? invoice = null, string? group = null)
    {
        invoice ??= NewInvoice();
        SettleAtReceipt(c.S.Tenant.Id, await VisitRefOfAsync(c.R), invoice, group, billed, paid, unpaid);
        return invoice;
    }

    // ---------- 模擬の相手の試験用の手段（推測 (2)） ----------

    private object Control()
    {
        var type = AdapterObject().GetType().Assembly.GetType("Zero.ReceiptSystem.Mock.MockReceiptSystemControl")
            ?? throw new Xunit.Sdk.XunitException("MockReceiptSystemControl がない。");
        return Activator.CreateInstance(type, AdapterObject())!;
    }

    protected void SettleAtReceipt(Guid tenant, string visitRef, string invoice, string? group, long? billed, long? paid, long? unpaid)
    {
        var control = Control();
        var method = control.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(m => m.Name == "SettleVisit")
            ?? throw new Xunit.Sdk.XunitException("MockReceiptSystemControl.SettleVisit（設計メモ 14.7）がまだない。");
        var invoiceSeen = 0;
        var amountSeen = 0;
        var args = method.GetParameters().Select(p =>
        {
            var type = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
            var name = p.Name ?? "";
            switch (type.Name)
            {
                case "TenantId": return (object?)new TenantId(tenant);
                case "ExternalVisitRef": return BillingReflection.Make(type, visitRef);
                case "ReceiptInvoiceNumber":
                    var isGroup = name.Contains("group", StringComparison.OrdinalIgnoreCase) || (!name.Contains("invoice", StringComparison.OrdinalIgnoreCase) && invoiceSeen++ == 1);
                    return isGroup ? (group is null ? null : BillingReflection.Make(type, group)) : BillingReflection.Make(type, invoice);
                case "YenAmount":
                    var value = name.Contains("unpaid", StringComparison.OrdinalIgnoreCase) ? unpaid
                        : name.Contains("paid", StringComparison.OrdinalIgnoreCase) ? paid
                        : name.Contains("bill", StringComparison.OrdinalIgnoreCase) ? billed
                        : new[] { billed, paid, unpaid }[Math.Min(amountSeen++, 2)];
                    return value is null ? null : MakeYen(type, value.Value);
                default: throw new Xunit.Sdk.XunitException($"SettleVisit の引数 {type.Name} を結べない（推測 (2)）。");
            }
        }).ToArray();
        method.Invoke(control, args);
    }

    protected static object MakeYen(Type type, long yen)
    {
        foreach (var name in new[] { "From", "Create", "Of" })
        {
            var m = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, [typeof(long)], null);
            if (m is not null) return m.Invoke(null, [yen])!;
        }

        var tryCreate = type.GetMethod("TryCreate", BindingFlags.Public | BindingFlags.Static, null, [typeof(long), type.MakeByRefType()], null);
        if (tryCreate is not null)
        {
            var a = new object?[] { yen, null };
            if ((bool)tryCreate.Invoke(null, a)!) return a[1]!;
        }

        var ctor = type.GetConstructor([typeof(long)]);
        if (ctor is not null) return ctor.Invoke([yen]);
        return BillingReflection.Make(type, yen.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>台本で返す伝票（部品の ReceiptInvoice。14.7）。診療日・診療科は受付のもの。金額は null で「取得できなかった」。</summary>
    protected sealed record Inv(string Number, string? Group, DateOnly Date, string Department, long? Billed, long? Paid, long? Unpaid);

    /// <summary>台本の <c>Listed</c>：患者番号と識別情報（カナ・生年月日）は相手が返す値。null の識別情報は「欠けた応答」。</summary>
    protected void Listed(string patientNumber, string? kana, DateOnly? birth, bool identity, IEnumerable<Inv> invoices, bool truncated = false, string? sex = null)
    {
        var listType = BillingReflection.Find("ReceiptSettlementList");
        var invoiceType = BillingReflection.Find("ReceiptInvoice");
        var invoiceList = invoices.ToList();
        var array = Array.CreateInstance(invoiceType, invoiceList.Count);
        for (var i = 0; i < invoiceList.Count; i++) array.SetValue(MakeInvoice(invoiceType, invoiceList[i]), i);
        var ctor = listType.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var args = ctor.GetParameters().Select(p =>
        {
            var type = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
            if (type.Name == "ExternalPatientNumber") return BillingReflection.Make(type, patientNumber);
            if (type.Name == "ReceiptPatientIdentity") return identity ? BillingReflection.Identity(kana, birth, sex, type) : null;
            if (type == typeof(bool)) return truncated;
            return array; // IReadOnlyList<ReceiptInvoice>
        }).ToArray();
        Respond(FindMethod, "Listed", ctor.Invoke(args));
    }

    private static object MakeInvoice(Type type, Inv i)
    {
        var ctor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();
        var invoiceSeen = 0;
        var amountSeen = 0;
        var args = ctor.GetParameters().Select(p =>
        {
            var t = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;
            var name = p.Name ?? "";
            if (t.Name == "ReceiptInvoiceNumber")
                return name.Contains("group", StringComparison.OrdinalIgnoreCase) || invoiceSeen++ == 1
                    ? (i.Group is null ? null : BillingReflection.Make(t, i.Group)) : BillingReflection.Make(t, i.Number);
            if (t == typeof(DateOnly)) return i.Date;
            if (t == typeof(bool)) return true; // 外来
            if (t.Name == "ReceiptDepartmentCode") return BillingReflection.Make(t, i.Department);
            if (t.Name == "YenAmount")
            {
                var v = name.Contains("unpaid", StringComparison.OrdinalIgnoreCase) ? i.Unpaid
                    : name.Contains("paid", StringComparison.OrdinalIgnoreCase) ? i.Paid
                    : name.Contains("bill", StringComparison.OrdinalIgnoreCase) ? i.Billed
                    : new[] { i.Billed, i.Paid, i.Unpaid }[Math.Min(amountSeen++, 2)];
                return v is null ? null : MakeYen(t, v.Value);
            }

            throw new Xunit.Sdk.XunitException($"ReceiptInvoice の引数 {t.Name} を作れない（設計メモ 14.7 の並びと違う）。");
        }).ToArray();
        return ctor.Invoke(args);
    }

    protected static Inv InvoiceOf(Case542 c, string number, string? group = null, long? billed = 3210, long? paid = 3000, long? unpaid = 210) =>
        new(number, group, c.Today, "01", billed, paid, unpaid);

    // ---------- DB ----------

    protected Task<long> InquiriesAsync(TestTenant tenant) => AdminCountAsync($"SELECT count(*) FROM {InquiryTable} WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> InvoiceRowsAsync(TestTenant tenant) => AdminCountAsync($"SELECT count(*) FROM {InvoiceTable} WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> ConfirmationsAsync(TestTenant tenant) => AdminCountAsync($"SELECT count(*) FROM {ConfirmationTable} WHERE tenant_id = @t", ("t", tenant.Id));

    protected Task<long> ConfirmedInvoicesAsync(TestTenant tenant) => AdminCountAsync($"SELECT count(*) FROM {ConfirmedInvoiceTable} WHERE tenant_id = @t", ("t", tenant.Id));

    /// <summary>照会・伝票・会計済み・使った伝票・受付の遷移の行の数（何も書かれていないことの確かめ）。</summary>
    protected async Task<long[]> Written542Async(TestTenant tenant) =>
        [await InquiriesAsync(tenant), await InvoiceRowsAsync(tenant), await ConfirmationsAsync(tenant), await ConfirmedInvoicesAsync(tenant),
            await AdminCountAsync("SELECT count(*) FROM reception.encounter_status_change WHERE tenant_id = @t", ("t", tenant.Id))];

    protected async Task<string?> LatestOutcomeAsync(string encounterId) =>
        (string?)await ScalarAdminAsync($"SELECT outcome FROM {InquiryTable} WHERE encounter_id = @e ORDER BY seq DESC LIMIT 1", ("e", Guid.Parse(encounterId)));

    protected async Task<string?> LatestCauseAsync(string encounterId) =>
        (string?)await ScalarAdminAsync($"SELECT cause FROM {InquiryTable} WHERE encounter_id = @e ORDER BY seq DESC LIMIT 1", ("e", Guid.Parse(encounterId)));

    protected Task<long> AuditCountAsync(TestTenant tenant, string action) =>
        AdminCountAsync("SELECT count(*) FROM audit.audit_entry WHERE tenant_id = @t AND chain_kind = 'audit' AND action = @a", ("t", tenant.Id), ("a", action));

    protected async Task AssertSettledAsync(string encounterId) => Assert.Equal("settled", await EncounterStatusAsync(encounterId));

    /// <summary>受付を会計済みにする（照会 → 会計済み。200 を確かめる）。照会の ID を返す。</summary>
    protected static async Task<string> SettleOkAsync(Case542 c, Guid? key = null)
    {
        var inquiry = await InquireOkAsync542(c.S.Clerk, c.EncounterId, c.PatientId);
        Assert.Equal("found", SettleState(inquiry));
        var response = await ConfirmSettlementAsync(c.S.Clerk, c.EncounterId, c.PatientId, InquiryIdOf(inquiry), key);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"会計済みが {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return InquiryIdOf(inquiry);
    }
}
