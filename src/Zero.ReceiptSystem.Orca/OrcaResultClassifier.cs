using System.Xml.Linq;
using Zero.Modules.BillingLink;

namespace Zero.ReceiptSystem.Orca;

/// <summary>ORCA の API と要求の種類（同じ Api_Result でも API・要求で意味が違う。billing-medical-data.md 5.1）。</summary>
public enum OrcaRequest
{
    /// <summary>受付の登録（acceptmodv2 の要求 01）。</summary>
    AcceptRegister,

    /// <summary>受付の取消（acceptmodv2 の要求 02。BL-5 で使う）。</summary>
    AcceptCancel,

    /// <summary>中途データの登録（medicalmodv2 の要求 01）。</summary>
    MedicalRegister,
}

/// <summary>受付の取消が終わった（BL-5 で部品の結果の型を決めるまでの、分け方の結果。<paramref name="Warning"/> は K で始まる警告の符号）。</summary>
public sealed record OrcaAcceptCancelFinished(ReceiptErrorCode? Warning);

/// <summary>
/// ORCA の応答の結果コード（Api_Result）を部品の結果の種類に分ける純粋な関数（billing-medical-data.md 3節の10・5.1 の表）。通信・登録はしない（M4）。
/// <list type="bullet">
/// <item>「API・要求の種類」と Api_Result の組で分ける（Api_Result だけで分けない。x5 の K3 は患者番号のない受付、r1 の K3 は取消の終了）。</item>
/// <item>K の値は、意味を見本で確かめた組だけを許す一覧で分ける（今は acceptmodv2 01 の K2 だけが警告つき受理）。一覧にない K は Unknown(UnrecognizedWarning)。</item>
/// <item>Api_Result_Message・Api_Warning_Message は読まない（分け方に使わず、結果に写さない。患者の情報を含みうる）。</item>
/// </list>
/// </summary>
public static class OrcaResultClassifier
{
    /// <summary>意味を見本で確かめた警告（警告つき受理と読んでよい組）。M4 で見本が増えたら足し、分け方の試験（MD-10）にも見本を足す。</summary>
    private static readonly HashSet<(OrcaRequest Request, string Code)> RecognizedWarnings = [(OrcaRequest.AcceptRegister, "K2")];

    /// <summary>
    /// 応答を分ける。戻り値は、受付の登録なら <see cref="ReceiptSubmitOutcome"/>、中途データの登録なら <see cref="ReceiptMedicalDataOutcome"/>、
    /// 受付の取消なら <see cref="OrcaAcceptCancelFinished"/> か <see cref="ReceiptSubmitOutcome"/>（Rejected・Unknown）。
    /// 部品の結果の型が API ごとに違うので object で返す（BL-5・M4 で部品の口に合わせて分ける）。
    /// </summary>
    public static object Classify(OrcaRequest request, XDocument response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var result = Element(response, "Api_Result");
        return request switch
        {
            OrcaRequest.AcceptRegister => ClassifyAcceptRegister(result, response),
            OrcaRequest.AcceptCancel => ClassifyAcceptCancel(result),
            OrcaRequest.MedicalRegister => ClassifyMedicalRegister(result, response),
            _ => throw new ArgumentOutOfRangeException(nameof(request), request, null),
        };
    }

    private static ReceiptSubmitOutcome ClassifyAcceptRegister(string? result, XDocument response)
    {
        switch (result)
        {
            case null:
                return new ReceiptSubmitOutcome.Unknown(UnknownCause.MalformedResponse, null);
            case "00":
                return ExternalVisitRef.TryParse(Element(response, "Acceptance_Id"), out var accepted)
                    ? new ReceiptSubmitOutcome.Accepted(accepted)
                    : new ReceiptSubmitOutcome.Unknown(UnknownCause.MalformedResponse, null);
            case "16":
                return new ReceiptSubmitOutcome.Unknown(UnknownCause.DuplicateSuspected, CodeOf(result));
            case "K3":
                // 患者番号のない受付（x5）。受理と読むと患者番号のない受付に結び付けを作る（HZ-106）。
                return new ReceiptSubmitOutcome.Rejected(CodeOf(result)!.Value);
        }

        if (IsWarning(result))
        {
            if (RecognizedWarnings.Contains((OrcaRequest.AcceptRegister, result)))
            {
                return ExternalVisitRef.TryParse(Element(response, "Acceptance_Id"), out var warned)
                    ? new ReceiptSubmitOutcome.AcceptedWithWarning(warned, CodeOf(result)!.Value)
                    : new ReceiptSubmitOutcome.Unknown(UnknownCause.MalformedResponse, null);
            }

            return new ReceiptSubmitOutcome.Unknown(UnknownCause.UnrecognizedWarning, CodeOf(result));
        }

        return CodeOf(result) is { } code ? new ReceiptSubmitOutcome.Rejected(code) : new ReceiptSubmitOutcome.Unknown(UnknownCause.MalformedResponse, null);
    }

    private static object ClassifyAcceptCancel(string? result)
    {
        if (result == "00")
        {
            return new OrcaAcceptCancelFinished(null);
        }

        if (IsWarning(result))
        {
            return new OrcaAcceptCancelFinished(CodeOf(result)); // r1 の K3「受付削除終了」
        }

        return CodeOf(result) is { } code ? new ReceiptSubmitOutcome.Rejected(code) : new ReceiptSubmitOutcome.Unknown(UnknownCause.MalformedResponse, null);
    }

    private static ReceiptMedicalDataOutcome ClassifyMedicalRegister(string? result, XDocument response)
    {
        var uid = Element(response, "Medical_Uid");
        switch (result)
        {
            case null:
                return new ReceiptMedicalDataOutcome.Unknown(UnknownCause.MalformedResponse, null);
            case "00":
                return ExternalMedicalDataRef.TryParse(uid, out var accepted)
                    ? new ReceiptMedicalDataOutcome.Accepted(accepted)
                    : new ReceiptMedicalDataOutcome.Unknown(UnknownCause.MalformedResponse, null);
            case "80":
                // 同じ日・同じ診療科の2回目（m3）。失敗でも受理でもなく、照会で確かめる（6.4）。
                return new ReceiptMedicalDataOutcome.Unknown(UnknownCause.DuplicateSuspected, CodeOf(result));
            case "20" or "21":
                // 20：病名だけ残った、21：診療行為だけ残った（orca-weborca-api.md 2.8節。見本なし。M4 で確かめる）。
                var part = result == "20" ? MedicalDataPart.Diseases : MedicalDataPart.Drugs;
                return ExternalMedicalDataRef.TryParse(uid, out var partial)
                    ? new ReceiptMedicalDataOutcome.Partial(partial, part)
                    : new ReceiptMedicalDataOutcome.Unknown(UnknownCause.MalformedResponse, CodeOf(result));
        }

        if (IsWarning(result))
        {
            // 中途データの K は、どれが登録済みを意味するかを確かめていない（見本なし）。照会に回す。
            return new ReceiptMedicalDataOutcome.Unknown(UnknownCause.UnrecognizedWarning, CodeOf(result));
        }

        return CodeOf(result) is { } code ? new ReceiptMedicalDataOutcome.Rejected(code) : new ReceiptMedicalDataOutcome.Unknown(UnknownCause.MalformedResponse, null);
    }

    private static bool IsWarning(string? result) => result is { Length: > 1 } && result[0] == 'K';

    private static ReceiptErrorCode? CodeOf(string? result) => ReceiptErrorCode.TryParse(result, out var code) ? code : null;

    private static string? Element(XDocument response, string name) =>
        response.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();
}
