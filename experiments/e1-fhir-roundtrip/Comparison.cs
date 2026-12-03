using System.Globalization;

namespace Zero.Experiments.E1;

/// <summary>1つの項目の往復の結果。</summary>
internal enum Outcome
{
    /// <summary>元に値があり、同じ値に戻った。</summary>
    Same,

    /// <summary>元も戻りも空（この架空データでは確かめられていない）。</summary>
    BothEmpty,

    /// <summary>元に値があり、戻りでは空になった。</summary>
    Lost,

    /// <summary>元と戻りの値が違う。</summary>
    Changed,
}

/// <summary>項目ごとの比べ方。値は文字列にして比べ、結果だけを返す（値そのものは出力しない。架空でもログに患者情報を出さない決まりに合わせる）。</summary>
internal static class Comparison
{
    private const string Empty = "";

    public static Outcome Compare(string? original, string? imported)
    {
        original ??= Empty;
        imported ??= Empty;
        if (original.Length == 0)
        {
            return imported.Length == 0 ? Outcome.BothEmpty : Outcome.Changed;
        }

        if (imported.Length == 0)
        {
            return Outcome.Lost;
        }

        if (string.Equals(original, imported, StringComparison.Ordinal))
        {
            return Outcome.Same;
        }

        // 複数の値をつないだ項目（過去の版など）は部分ごとに比べる。違いが「値があった部分が空になった」だけなら、
        // 変わったのでなく失われたとする（例：UPDATE からは版の種類が分からず空になる）。
        var o = original.Split(Separator);
        var i = imported.Split(Separator);
        if (o.Length > 1 && o.Length == i.Length
            && o.Zip(i).All(p => string.Equals(p.First, p.Second, StringComparison.Ordinal) || p.Second.Length == 0))
        {
            return Outcome.Lost;
        }

        return Outcome.Changed;
    }

    private const char Separator = '\u001f';

    public static string S(object? value) => value switch
    {
        null => Empty,
        DateTimeOffset d => d.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? Empty,
    };

    public static string Join(IEnumerable<string> parts) => string.Join("\u001f", parts);

    /// <summary>読みの鍵（カナから空白を除いたもの。製品の DemographicsInput.KanaKey と同じ決まり）。</summary>
    public static string? KanaKey(string? kana) => kana?.Replace(" ", string.Empty, StringComparison.Ordinal).Replace("　", string.Empty, StringComparison.Ordinal);

    private const string RegistrationRequestIdField = "登録の要求ID（二重送信の防止）";
    private const string DuplicateCheckField = "重複の確かめの結果（候補なし／別人として登録）";
    private const string DismissedCandidatesField = "「別人として登録」のときに見せた候補";
    private const string AcknowledgementsField = "訂正の後の確かめ終わり（誰がいつ）";

    /// <summary>FHIR の形に書き出していない項目（往復を試していない）。表では「失われる」と区別して出す。</summary>
    public static readonly IReadOnlySet<string> NotExportedFields = new HashSet<string>(StringComparer.Ordinal)
    {
        RegistrationRequestIdField,
        DuplicateCheckField,
        DismissedCandidatesField,
        AcknowledgementsField,
    };

    /// <summary>患者の項目の一覧（表の行）。各行は (項目名, 元の値, 戻った値)。</summary>
    public static IEnumerable<(string Field, string Original, string Imported)> PatientFields(ZeroPatient o, ImportedPatient i)
    {
        var oc = o.Current;
        var ic = i.Current;
        yield return ("内部のID（patient.id）", S(o.Id), S(i.Id));
        yield return ("患者番号（検査用の数字つき）", S(o.PatientNumber), S(i.PatientNumber));
        yield return ("氏名（漢字。語の間の全角空白を含む）", oc.Name, S(ic.Name));
        yield return ("カナ", oc.NameKana, S(ic.NameKana));
        yield return ("読みの鍵（カナから作り直す）", S(KanaKey(oc.NameKana)), S(KanaKey(ic.NameKana)));
        yield return ("生年月日", S(oc.BirthDate), S(ic.BirthDate));
        yield return ("性別（unknown・other を含む）", S(oc.Sex), S(ic.Sex));
        yield return ("郵便番号", S(oc.PostalCode), S(ic.PostalCode));
        yield return ("住所", S(oc.Address), S(ic.Address));
        yield return ("電話", S(oc.Phone), S(ic.Phone));
        yield return ("今の版の番号", S(oc.Version), S(ic.Version));
        yield return ("今の版の記録日時", S(oc.RecordedAt), S(ic.RecordedAt));
        yield return ("今の版の記録者", S(oc.RecordedBy), S(ic.RecordedBy));
        yield return ("今の版の種類（登録・連絡先の訂正・識別情報の訂正）", S(oc.ChangeKind), S(ic.ChangeKind));
        yield return ("今の版の訂正の理由", S(oc.Reason), S(ic.Reason));
        yield return ("版の行のID", S(oc.Id), S(ic.Id));

        var olderO = o.Versions.Take(o.Versions.Count - 1).ToList();
        var olderI = i.Versions.Take(i.Versions.Count - 1).ToList();
        yield return (
            "過去の版の中身（氏名〜電話）",
            Join(olderO.Select(v => Join([S(v.Version), v.Name, v.NameKana, S(v.BirthDate), S(v.Sex), S(v.PostalCode), S(v.Address), S(v.Phone)]))),
            Join(olderI.Select(v => Join([S(v.Version), S(v.Name), S(v.NameKana), S(v.BirthDate), S(v.Sex), S(v.PostalCode), S(v.Address), S(v.Phone)]))));
        yield return (
            "過去の版の種類・理由・記録日時・記録者",
            Join(olderO.Select(v => Join([S(v.Version), S(v.ChangeKind), S(v.Reason), S(v.RecordedAt), S(v.RecordedBy)]))),
            Join(olderI.Select(v => Join([S(v.Version), S(v.ChangeKind), S(v.Reason), S(v.RecordedAt), S(v.RecordedBy)]))));

        var v1 = i.Versions.FirstOrDefault(v => v.Version == 1);
        yield return ("登録日時・登録者（patient の行）", Join([S(o.RegisteredAt), S(o.RegisteredBy)]), v1?.RecordedAt is null || v1.RecordedBy is null ? Empty : Join([S(v1.RecordedAt), S(v1.RecordedBy)]));

        // 以下は FHIR の形に書き出していない（往復を試していない）ZERO の内部の項目。戻りは常に空なので、
        // 結果は「失われる」でなく「書き出していない」として出す（NotExportedFields）。標準の項目には載せる先がないが、
        // 独自の拡張でなら運べるはずで、運べないことを確かめたわけではない。
        yield return (RegistrationRequestIdField, S(o.RegistrationRequestId), Empty);
        yield return (DuplicateCheckField, o.DuplicateCheck, Empty);
        yield return (DismissedCandidatesField, Join(o.DismissedCandidates.Select(c => S(c))), Empty);
        yield return (AcknowledgementsField, Join(o.Acknowledgements.Select(a => Join([S(a.Version), S(a.AcknowledgedAt), S(a.AcknowledgedBy)]))), Empty);

        var activeO = o.IdentityLinks.Where(l => l.Removal is null).Select(l => S(l.PatientLow == o.Id ? l.PatientHigh : l.PatientLow));
        var activeI = i.IdentityLinks.Where(l => l.RemovedAt is null).Select(l => S(l.Other));
        yield return ("同一人物の疑いの印（有効な相手）", Join(activeO), Join(activeI));
        yield return (
            "印の来歴（世代・理由・付けた人と日時・外した記録）",
            Join(o.IdentityLinks.Select(l => Join([S(l.Id), S(l.Generation), l.Reason, S(l.CreatedAt), S(l.CreatedBy), S(l.Removal?.RemovedAt), S(l.Removal?.Reason), S(l.Removal?.RemovedBy)]))),
            Join(i.IdentityLinks.Select(l => Join([S(l.Id), S(l.Generation), l.Reason, S(l.CreatedAt), S(l.CreatedBy), S(l.RemovedAt), S(l.RemovalReason), S(l.RemovedBy)]))));
    }

    public static IEnumerable<(string Field, string Original, string Imported)> RecordFields(ZeroShortRecord o, ImportedRecord i)
    {
        yield return ("記録のID", S(o.Id), S(i.Id));
        yield return ("記録の版の番号", S(o.RecordVersion), S(i.RecordVersion));
        yield return ("患者（内部のID）", S(o.PatientId), S(i.PatientId));
        yield return ("確定時点（書いた時点）の患者の版", S(o.PatientDemographicsVersion), S(i.PatientDemographicsVersion));
        yield return ("受付", S(o.ReceptionId), S(i.ReceptionId));
        yield return ("状態（下書き・確定）", S(o.Confirmed), S(i.Confirmed));
        yield return ("S（改行を含む）", o.Subjective, S(i.Subjective));
        yield return ("O", o.Objective, S(i.Objective));
        yield return ("A", o.Assessment, S(i.Assessment));
        yield return ("P", o.Plan, S(i.Plan));
        yield return ("作成者", S(o.AuthorStaffId), S(i.AuthorStaffId));
        yield return ("作成日時", S(o.CreatedAt), S(i.CreatedAt));
        yield return ("確定日時", S(o.ConfirmedAt), S(i.ConfirmedAt));
        yield return ("確定者", S(o.ConfirmedBy), S(i.ConfirmedBy));
    }
}
