using Microsoft.AspNetCore.Http;
using Zero.Kernel.Data;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Audit;
using Zero.Modules.Patients;
using Zero.Modules.Reception;

namespace Zero.Modules.BillingLink;

/// <summary>患者の照会の、境目で検証した答えの種類（orca-adapter.md 4.1）。</summary>
internal enum PatientCallKind
{
    Found,
    NotFound,

    /// <summary>相手が患者の照会に答えない（模擬だけ。4.5）。</summary>
    NotSupported,

    /// <summary>照会できない（認証の失敗・届かない・不明・壊れた応答）。</summary>
    Unavailable,
}

/// <summary>患者の照会の答え。<see cref="Patient"/> は <see cref="PatientCallKind.Found"/> のときだけ。値は伏せる（中の型の ToString が値を出さない）。</summary>
internal sealed record PatientCall(PatientCallKind Kind, ReceiptPatientRecord? Patient)
{
    public static PatientCall Unavailable { get; } = new(PatientCallKind.Unavailable, null);
}

/// <summary>対応づけの手前で照会した番号と答え（入り直しの間、同じ番号についての答えであることを確かめるために番号を一緒に持つ）。</summary>
internal sealed record PatientAsked(ExternalPatientNumber Number, PatientCall Call);

/// <summary>
/// レセコンの患者と ZERO の患者の照らし（orca-adapter.md 4.1。#1636、HZ-106）。項目の名前だけを持ち、値を持たない（応答・監査・ログに相手の患者の値を出さない）。
/// 読みの比べ方は <see cref="ReceiptVisitOperations.IdentityMatch"/> と同じ（Patients の鍵）。
/// </summary>
/// <param name="Different">両方に値があって違う項目（nameKana・birthDate・sex）。</param>
/// <param name="NotComparable">どちらかの値が欠ける・読みの鍵が作れない項目。</param>
internal sealed record PatientComparison(IReadOnlyList<string> Different, IReadOnlyList<string> NotComparable)
{
    internal const string NameKana = "nameKana";
    internal const string BirthDate = "birthDate";
    internal const string Sex = "sex";

    /// <summary>3項目とも合う。</summary>
    public bool AllMatch => Different.Count == 0 && NotComparable.Count == 0;

    /// <summary>違いはなく、比べられないのが性別だけ（相手は男女の2値しか持たないので、止める理由にするのは対応づけのときの職員の確かめだけ。4.1・4.2）。</summary>
    public bool OnlySexNotComparable => Different.Count == 0 && NotComparable is [Sex];

    public static PatientComparison Of(ReceiptPatientIdentity receipt, PatientIdentityKey? zero)
    {
        var different = new List<string>();
        var notComparable = new List<string>();
        if (receipt.NameKana is not { } kana || zero?.Reading is not { } zeroReading || !PatientReading.TryCreateKey(kana, out var reading))
        {
            notComparable.Add(NameKana);
        }
        else if (!PatientReading.SameReading(reading, zeroReading))
        {
            different.Add(NameKana);
        }

        if (receipt.BirthDate is not { } birth || zero?.BirthDate is not { } zeroBirth)
        {
            notComparable.Add(BirthDate);
        }
        else if (birth != zeroBirth)
        {
            different.Add(BirthDate);
        }

        switch (SexDiffers(receipt.Sex, zero?.Sex))
        {
            case null:
                notComparable.Add(Sex);
                break;
            case true:
                different.Add(Sex);
                break;
        }

        return new PatientComparison(different, notComparable);
    }

    /// <summary>性別が違うか。どちらかが男女のどちらでもない（ZERO の「その他」「不明」、相手が返さない）なら、比べられないので null。</summary>
    internal static bool? SexDiffers(ReceiptSex? receipt, Sex? zero) => (receipt, zero) switch
    {
        (ReceiptSex.Male, Patients.Sex.Male) or (ReceiptSex.Female, Patients.Sex.Female) => false,
        (ReceiptSex.Male, Patients.Sex.Female) or (ReceiptSex.Female, Patients.Sex.Male) => true,
        _ => null,
    };
}

/// <summary>
/// レセコンの患者の照会と、対応づけ・送る前の照らし（orca-adapter.md 4.1・4.2。#1636）。照会はトランザクションの外で、判定は受付（対応づけでは患者の対応）のロックの後に行う。
/// 判定の順は対応づけでも送る前でも同じ：返った番号が別の番号（503。関係のない患者と比べた結果を返さない）→ 患者の違い・比べられない（409、監査1件）→ 番号の文字の違い（409）。
/// </summary>
internal sealed class ReceiptPatientCheck(AdapterInvoker invoker, IPatientDirectory patients, IUnitOfWork unitOfWork, IAuditRecorder recorder, ITenantContext tenant, BillingActorContext actors)
{
    internal const string MismatchCode = "receipt-patient-identity-mismatch";

    /// <summary>患者を照会する。トランザクションの外で呼ぶ（接続もロックも持たない）。</summary>
    public async Task<PatientAsked> AskAsync(ExternalPatientNumber number) =>
        new(number, await invoker.FindPatientAsync(new ReceiptPatientQuery(tenant.Required, number)));

    /// <summary>
    /// 相手が患者を返した後の、対応づけと送る前に共通の判定（1・2）。止めるときは、トランザクションを終えて応答を返す。通れば null（性別だけ比べられないときは呼ぶ側が決める）。
    /// 番号が別の番号なら壊れた応答と読み、患者と比べない。患者の違いは、職員の操作なら監査を1件残す（背景の処理では、仕事を終わらせるときに
    /// <see cref="BillingAutomationWorker"/> が1件残す。一回りごとに増やさない。4.2）。
    /// </summary>
    /// <param name="encounter">送る前の照らしの受付（監査の対象）。対応づけでは null。</param>
    public async Task<(IResult? Refusal, PatientComparison? Comparison)> JudgeAsync(PatientAsked asked, PatientId patient, EncounterId? encounter, CancellationToken ct)
    {
        switch (asked.Call.Kind)
        {
            case PatientCallKind.NotSupported:
                return (null, null);
            case PatientCallKind.NotFound:
                return (await RollbackAsync(NotFound(), ct), null);
            case PatientCallKind.Unavailable:
                return (await RollbackAsync(Unavailable(), ct), null);
        }

        var found = asked.Call.Patient ?? throw new InvalidOperationException("照会の答えに患者がありません。");
        if (!found.Number.IsSameNumberAs(asked.Number))
        {
            return (await RollbackAsync(Unavailable(), ct), null);
        }

        // ZERO の側は今の版（照会している間に訂正されたら、訂正の後の値）。
        var comparison = PatientComparison.Of(found.Identity, await patients.GetIdentityKeyAsync(patient, ct));
        if (comparison.AllMatch || comparison.OnlySexNotComparable)
        {
            return (null, comparison);
        }

        await unitOfWork.RollbackAsync(ct);
        if (!actors.IsAutomatic)
        {
            await unitOfWork.BeginAsync(ct);
            RecordMismatch(recorder, patient, encounter);
            await unitOfWork.CommitAsync(ct);
        }

        return (Mismatch(comparison), comparison);
    }

    /// <summary>送る前の照らし（4.2）。止めるときは、トランザクションを終えて応答を返す。通れば null（性別だけが比べられないときは通す）。</summary>
    public async Task<IResult?> PreSendRefusalAsync(PatientAsked asked, PatientId patient, EncounterId encounter, CancellationToken ct)
    {
        var (refusal, _) = await JudgeAsync(asked, patient, encounter, ct);
        if (refusal is not null)
        {
            return refusal;
        }

        // 番号の文字だけが違う：そのまま送ると、相手の一覧が返す番号（00123）と ZERO の番号（123）が文字で合わず、「相手に受付はない」と読んで二重に登録しうる（4.3、HZ-107）。
        // 患者の違いより後に見る（先に見ると、別の患者の番号でも画面が「レセコンで直接受け付けて」と案内する。HZ-106）。
        return asked.Call.Patient is { } found && found.Number.Value != asked.Number.Value ? await RollbackAsync(NotCanonical(), ct) : null;
    }

    /// <summary>患者の違いで止めた監査（患者と、あれば受付。違った項目・値は入れない。4.1・4.2）。</summary>
    internal static void RecordMismatch(IAuditRecorder recorder, PatientId patient, EncounterId? encounter) =>
        recorder.Record(new AuditEvent(AuditAction.BillingLinkReceiptIdentityMismatch, AuditOutcome.Failed)
        {
            Patient = patient,
            Target = encounter is { } e ? new AuditTarget(AuditTargetType.Encounter, AuditTargetId.From(e.Value)) : null,
        });

    /// <summary>409 patient-link-changed（送る番号が、患者のいまの対応の番号と違う。部品を呼ばず、何も書かない。4.2）。</summary>
    internal static IResult LinkChanged() =>
        BillingOperations.Problem(StatusCodes.Status409Conflict, "patient-link-changed", "この患者のレセコンの患者番号の対応が変わりました。この受付はレセコンで直接扱ってください");

    private static IResult Mismatch(PatientComparison comparison) =>
        BillingOperations.Problem(StatusCodes.Status409Conflict, MismatchCode,
            "レセコンのその番号の患者と、ZERO の患者が合いません（または比べられません）。レセコンで番号を確かめてください",
            extra: new Dictionary<string, object?> { ["differentItems"] = comparison.Different, ["notComparableItems"] = comparison.NotComparable });

    private static IResult NotFound() =>
        BillingOperations.Problem(StatusCodes.Status409Conflict, "receipt-patient-not-found", "その番号の患者がレセコンにいません。番号を確かめてください");

    private static IResult Unavailable() =>
        BillingOperations.Problem(StatusCodes.Status503ServiceUnavailable, "receipt-patient-unavailable", "レセコンの患者を確かめられませんでした。しばらくしてからやり直してください");

    private static IResult NotCanonical() =>
        BillingOperations.Problem(StatusCodes.Status409Conflict, "receipt-patient-number-not-canonical",
            "対応づけた番号の書き方が、レセコンの番号と違います。この受付はレセコンで直接扱ってください");

    private async Task<IResult> RollbackAsync(IResult result, CancellationToken ct)
    {
        await unitOfWork.RollbackAsync(ct);
        return result;
    }
}
