using System.Reflection;
using System.Xml.Linq;

namespace Zero.Api.Tests.BillingLink.ReceiptSystemContract;

/// <summary>
/// #430（BL-4）の受入試験：ORCA の応答の結果コード（Api_Result）を部品の結果に分ける純粋な関数（設計メモ billing-medical-data.md 3節の10・5.1。MD-10）。
/// 受入条件5（ORCA の見本の読み方を部品の試験の材料にする）、HZ-106（患者番号のない受付 K3 を受理と読まない）。
/// 見本は tests/fixtures/weborca/responses/ の XML をそのまま読み、Api_Result だけを取り出して関数に渡す。見本にない値は、見本の Api_Result を差し替えて作る。
/// <para>
/// 設計メモが決めていなくて推測した点（実装のときに食い違えば、合わせ込みは <see cref="Classify"/> だけで済む）：
/// (1) 部品は Zero.ReceiptSystem.Orca（設計メモ 5.1）。試験のプロジェクトはこの部品を参照に足す（実装の PR で。参照がない間はこの試験が「部品がない」で落ちる）。
/// (2) 関数は公開の静的メソッドで、型 OrcaResultClassifier にある。引数は「API・要求の種類」と Api_Result（と、あれば応答の本文の XML）。
///     「API・要求の種類」は、文字列2つ（API 名 acceptmodv2・medicalmodv2 と要求番号 01・02）か、列挙（名前に Accept と Register・Cancel、Medical を含む値）のどちらでもよい。
///     応答の本文の XML を受ける形なら、相手の識別子（Acceptance_Id・Medical_Uid）もそこから読む前提で本文を渡す。
/// (3) 結果は部品の結果の型（Accepted・AcceptedWithWarning・Rejected・Unknown・Partial と、取消の終了）。種類は型の名前で見る。取消の終了の型の名前は BL-5 で決めるので、
///     「Rejected・Unknown・AcceptedWithWarning でない」ことで見る。
/// </para>
/// 実装の PR で Status=Pending を外す。
/// </summary>
[Trait("Status", "Pending")]
public sealed class Issue430OrcaResultClassifierTests
{
    private enum Request
    {
        AcceptRegister,
        AcceptCancel,
        MedicalRegister,
    }

    private static readonly string[] AcceptRegisterNames = ["acceptmodv2", "01"];
    private static readonly string[] AcceptCancelNames = ["acceptmodv2", "02"];
    private static readonly string[] MedicalRegisterNames = ["medicalmodv2", "01"];
    private static readonly string[] NotCancelKinds = ["Rejected", "Unknown", "AcceptedWithWarning"];

    private static string FixtureDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "fixtures", "weborca", "responses");
            if (Directory.Exists(candidate)) return candidate;
        }

        throw new Xunit.Sdk.XunitException("tests/fixtures/weborca/responses が見つからない。");
    }

    private static XDocument Fixture(string name) => XDocument.Load(Path.Combine(FixtureDirectory(), name + ".xml"));

    private static string ApiResult(XDocument doc) =>
        doc.Descendants().First(e => e.Name.LocalName == "Api_Result").Value.Trim();

    private static XDocument WithApiResult(XDocument doc, string value)
    {
        var copy = new XDocument(doc);
        copy.Descendants().First(e => e.Name.LocalName == "Api_Result").Value = value;
        return copy;
    }

    private static XDocument WithMessage(XDocument doc, string message)
    {
        var copy = new XDocument(doc);
        foreach (var e in copy.Descendants().Where(e => e.Name.LocalName is "Api_Result_Message" or "Api_Warning_Message")) e.Value = message;
        return copy;
    }

    private static Type Classifier()
    {
        Assembly assembly;
        try
        {
            assembly = Assembly.Load("Zero.ReceiptSystem.Orca");
        }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException)
        {
            throw new Xunit.Sdk.XunitException("部品 Zero.ReceiptSystem.Orca がない（設計メモ 5.1。試験のプロジェクトの参照に足す。推測 (1)）。");
        }

        return assembly.GetTypes().FirstOrDefault(t => t.Name == "OrcaResultClassifier" && t.IsPublic)
            ?? throw new Xunit.Sdk.XunitException("公開の型 OrcaResultClassifier がない（設計メモ 5.1）。");
    }

    /// <summary>関数を呼び、結果の型の名前と、結果の項目の葉の値を返す（推測 (2)・(3)）。</summary>
    private static (string Kind, IReadOnlyList<string> Values) Classify(Request request, XDocument response)
    {
        var type = Classifier();
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.ReturnType != typeof(void)).ToList();
        foreach (var method in methods)
        {
            var parameters = method.GetParameters();
            var args = new object?[parameters.Length];
            var strings = new Queue<string>(request switch
            {
                Request.AcceptRegister => AcceptRegisterNames,
                Request.AcceptCancel => AcceptCancelNames,
                _ => MedicalRegisterNames,
            });
            var ok = true;
            var usedResult = false;
            for (var i = 0; i < parameters.Length; i++)
            {
                var p = parameters[i].ParameterType;
                if (p.IsEnum)
                {
                    var name = Enum.GetNames(p).FirstOrDefault(n => request switch
                    {
                        Request.AcceptRegister => n.Contains("Accept", StringComparison.Ordinal) && (n.Contains("Regist", StringComparison.Ordinal) || n.Contains("Mod", StringComparison.Ordinal) || n.Contains("Submit", StringComparison.Ordinal)),
                        Request.AcceptCancel => n.Contains("Accept", StringComparison.Ordinal) && (n.Contains("Cancel", StringComparison.Ordinal) || n.Contains("Delete", StringComparison.Ordinal)),
                        _ => n.Contains("Medical", StringComparison.Ordinal),
                    });
                    if (name is null) { ok = false; break; }
                    args[i] = Enum.Parse(p, name);
                }
                else if (p == typeof(XDocument)) { args[i] = response; usedResult = true; }
                else if (p == typeof(XElement)) { args[i] = response.Root; usedResult = true; }
                else if (p == typeof(string))
                {
                    var pname = parameters[i].Name ?? "";
                    if (pname.Contains("xml", StringComparison.OrdinalIgnoreCase) || pname.Contains("body", StringComparison.OrdinalIgnoreCase) || pname.Contains("response", StringComparison.OrdinalIgnoreCase))
                    {
                        args[i] = response.ToString();
                        usedResult = true;
                    }
                    else if (pname.Contains("result", StringComparison.OrdinalIgnoreCase) || pname.Contains("code", StringComparison.OrdinalIgnoreCase))
                    {
                        args[i] = ApiResult(response);
                        usedResult = true;
                    }
                    else if (strings.Count > 0) args[i] = strings.Dequeue();
                    else { ok = false; break; }
                }
                else { ok = false; break; }
            }

            if (!ok || !usedResult) continue;
            object result;
            try
            {
                result = method.Invoke(null, args)!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }

            return (result.GetType().Name, Issue430Base.MdMock.Leaves(result));
        }

        throw new Xunit.Sdk.XunitException($"OrcaResultClassifier に、API・要求の種類と Api_Result を受ける公開の静的メソッドがない（推測 (2)）：{string.Join(", ", methods.Select(m => m.ToString()))}");
    }

    // ---------- 見本のとおりに分ける（5.1 の表） ----------

    [Theory]
    [Trait("Req", "REQ-502-2")]
    [InlineData("c1-send-new", "00", "Accepted")]
    [InlineData("c4-resend-same-key", "16", "Unknown")]
    [InlineData("o2-zero-sends-after-exam", "16", "Unknown")]
    [InlineData("c7-patient-not-in-orca", "10", "Rejected")]
    [InlineData("x2-unknown-physician", "14", "Rejected")]
    [InlineData("x3-unknown-department", "13", "Rejected")]
    public void MD10_visit_registration_samples_are_classified_as_in_the_table(string sample, string apiResult, string kind)
    {
        var doc = Fixture(sample);
        Assert.Equal(apiResult, ApiResult(doc)); // 見本が変わっていないこと
        Assert.Equal(kind, Classify(Request.AcceptRegister, doc).Kind);
    }

    [Fact]
    [Trait("Req", "REQ-502-2")]
    public void MD10_x4_K2_is_the_only_visit_warning_read_as_accepted_with_warning_and_keeps_the_code()
    {
        var doc = Fixture("x4-no-acceptance-time");
        Assert.Equal("K2", ApiResult(doc));
        var (kind, values) = Classify(Request.AcceptRegister, doc);
        Assert.Equal("AcceptedWithWarning", kind);
        Assert.Contains("K2", values);
    }

    [Fact]
    [Trait("Req", "REQ-502-2")]
    [Trait("Hazard", "HZ-106")]
    public void MD10_x5_K3_a_visit_without_a_patient_number_is_rejected_not_accepted()
    {
        var doc = Fixture("x5-new-patient-without-registration");
        Assert.Equal("K3", ApiResult(doc));
        var (kind, values) = Classify(Request.AcceptRegister, doc);
        Assert.Equal("Rejected", kind);
        Assert.Contains("K3", values);
    }

    [Fact]
    [Trait("Req", "REQ-502-2")]
    [Trait("Hazard", "HZ-106")]
    public void MD10_r1_K3_is_the_end_of_a_cancel_so_the_same_code_is_split_by_the_api_and_request()
    {
        var doc = Fixture("r1-cancel-other-day-visit");
        Assert.Equal("K3", ApiResult(doc));
        var cancel = Classify(Request.AcceptCancel, doc).Kind;
        Assert.DoesNotContain(cancel, NotCancelKinds);
        Assert.Equal("Rejected", Classify(Request.AcceptRegister, doc).Kind); // 同じ K3 でも受付の登録なら拒否
    }

    [Theory]
    [Trait("Req", "REQ-502-2")]
    [Trait("Hazard", "HZ-106")]
    [InlineData("K1")]
    [InlineData("K4")]
    [InlineData("K9")]
    public void MD10_a_visit_warning_not_in_the_list_is_unknown_not_accepted(string code)
    {
        var (kind, _) = Classify(Request.AcceptRegister, WithApiResult(Fixture("x4-no-acceptance-time"), code));
        Assert.Equal("Unknown", kind); // 「K で始まれば受理」に戻す変異で落ちる
    }

    [Theory]
    [Trait("Req", "REQ-503-4")]
    [Trait("Hazard", "HZ-107")]
    [InlineData("m1-medical-after-acceptance", "00", "Accepted")]
    [InlineData("m2-medical-without-acceptance", "00", "Accepted")]
    [InlineData("m4-medical-same-day-other-department", "00", "Accepted")]
    [InlineData("m3-medical-resend-same-day", "80", "Unknown")]
    [InlineData("m5-medical-patient-not-in-orca", "10", "Rejected")]
    public void MD10_medical_data_samples_are_classified_as_in_the_table(string sample, string apiResult, string kind)
    {
        var doc = Fixture(sample);
        Assert.Equal(apiResult, ApiResult(doc));
        var (actual, values) = Classify(Request.MedicalRegister, doc);
        Assert.Equal(kind, actual);
        if (kind == "Unknown") Assert.Contains("DuplicateSuspected", values); // エラー80 は二重の疑い（失敗でも受理でもない）
    }

    [Fact]
    [Trait("Req", "REQ-503-4")]
    public void MD10_m1_accepted_carries_the_medical_uid_as_the_reference()
    {
        var doc = Fixture("m1-medical-after-acceptance");
        var uid = doc.Descendants().First(e => e.Name.LocalName == "Medical_Uid").Value.Trim();
        var (kind, values) = Classify(Request.MedicalRegister, doc);
        Assert.Equal("Accepted", kind);
        Assert.Contains(uid, values);
    }

    [Theory]
    [Trait("Req", "REQ-502-2")]
    [Trait("Hazard", "HZ-107")]
    [InlineData("K1")]
    [InlineData("K2")]
    [InlineData("K3")]
    public void MD10_any_K_on_medical_data_registration_is_unknown_unrecognized_warning(string code)
    {
        var (kind, values) = Classify(Request.MedicalRegister, WithApiResult(Fixture("m1-medical-after-acceptance"), code));
        Assert.Equal("Unknown", kind);
        Assert.Contains("UnrecognizedWarning", values);
    }

    [Theory]
    [Trait("Req", "REQ-503-7")]
    [InlineData("20", "Diseases")]
    [InlineData("21", "Drugs")]
    public void MD10_medical_data_20_and_21_are_partial_with_what_remained(string code, string remained)
    {
        var (kind, values) = Classify(Request.MedicalRegister, WithApiResult(Fixture("m1-medical-after-acceptance"), code));
        Assert.Equal("Partial", kind);
        Assert.Contains(remained, values);
    }

    [Fact]
    [Trait("Req", "REQ-502-2")]
    public void MD10_80_on_a_visit_registration_and_16_on_medical_data_are_not_read_as_duplicates_of_the_other_api()
    {
        Assert.Equal("Rejected", Classify(Request.AcceptRegister, WithApiResult(Fixture("c1-send-new"), "80")).Kind);
        Assert.Equal("Rejected", Classify(Request.MedicalRegister, WithApiResult(Fixture("m1-medical-after-acceptance"), "16")).Kind);
    }

    [Fact]
    [Trait("Req", "REQ-502-2")]
    public void MD10_the_message_is_not_read()
    {
        // 文言を差し替えても分け方が変わらない（Api_Result_Message・Api_Warning_Message を読まない）。文言は結果に写さない
        foreach (var (request, sample) in new[] { (Request.AcceptRegister, "x4-no-acceptance-time"), (Request.AcceptRegister, "x5-new-patient-without-registration"), (Request.MedicalRegister, "m3-medical-resend-same-day"), (Request.MedicalRegister, "m1-medical-after-acceptance") })
        {
            var doc = Fixture(sample);
            var original = Classify(request, doc);
            var changed = Classify(request, WithMessage(doc, "受付登録終了 試験の文言"));
            Assert.Equal(original.Kind, changed.Kind);
            Assert.DoesNotContain(original.Values, v => v.Contains("終了", StringComparison.Ordinal) || v.Contains("登録されています", StringComparison.Ordinal));
            Assert.DoesNotContain(changed.Values, v => v.Contains("試験の文言", StringComparison.Ordinal));
        }
    }
}