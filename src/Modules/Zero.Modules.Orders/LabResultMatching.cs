using Zero.Kernel.Identifiers;
using Zero.LabResultFiles;
using Zero.Modules.Patients;

namespace Zero.Modules.Orders;

/// <summary>
/// 検査結果の値（届いた文字と、数として読めた値。docs/specs/lab-results-import.md 5.3）。文字から数への変換は部品（Zero.LabResultFiles）の1か所だけで行い、
/// ここでは受け渡すだけ（数を読み違えて桁がずれる誤りを、変換の場所を1つに限って防ぐ）。
/// </summary>
internal readonly record struct LabResultValue(string Text, decimal? Numeric);

/// <summary>検査結果の単位（届いたとおり。空は「単位なし」。換算しない。REQ-603 の4）。</summary>
internal readonly record struct LabResultUnit(string Text);

/// <summary>
/// 照合の規則（6.2 の自動の照合と、6.3 の6 の違いの判定・7.4 の違いの印、6.2.1 の同じ検体と見なす条件）。自動・手・並べの3か所がこの1か所を使う
/// （画面の印とサーバーの判定を同じ規則にする）。
/// </summary>
internal static class LabResultMatching
{
    /// <summary>性別の対応（6.2）：M↔male、F↔female の2組だけを同じとする。U・unknown・other を「何にでも合う」と読まない。</summary>
    public static bool SameSex(string fileSex, Sex patientSex) =>
        (fileSex == "M" && patientSex == Sex.Male) || (fileSex == "F" && patientSex == Sex.Female);

    /// <summary>自動の照合の結果（結び付けるなら指示・患者、照合できなければ理由）。</summary>
    public sealed record AutoOutcome(string? Reason, LabOrderMatchFacts? Order, PatientMatchIdentity? Patient);

    /// <summary>
    /// 自動の照合（6.2 の表を上から順に確かめ、最初に当たった理由）。表の区切りのとおり、番号の照らし（1〜7）→ 状態の照らし（8・9）→
    /// 本人と検体の照らし（10・11）→ 前に取り消した検体の照らし（12）の順に呼ぶ（取り消された指示を指し生年月日も違う報告は order-cancelled。
    /// docs/specs/tenant-export.md 20.3）。12 を番号・本人と検体の照らしに混ぜない：書き出しの取り込みがその2つを使い、12 を照らすと正しい書き出しを拒む（6.2.1）。
    /// </summary>
    /// <param name="fileOrder">ファイルの指示の識別子を読んだもの（<see cref="LabFileOrderRef.Read"/>）。</param>
    /// <param name="undone">照合の材料に出てくる患者の、取り消した結び付け。新しい報告なので、どれも別の報告のもの。</param>
    public static AutoOutcome Auto(LabResultFileReport report, LabFileOrderRef fileOrder, IReadOnlyDictionary<Guid, LabOrderMatchFacts> orders,
        IReadOnlyDictionary<PatientNumber, PatientMatchIdentity> patients, IEnumerable<LinkFacts> undone)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(undone);
        if (NumberReason(fileOrder, report.PatientNumber, orders, patients, out var order, out var patient) is { } numberReason)
        {
            return new(numberReason, null, null);
        }

        if (StateReason(order!) is { } stateReason)
        {
            return new(stateReason, null, null);
        }

        if (IdentityReason(fileOrder, report.SubjectNameKana, report.BirthDate, report.Sex, report.CollectedOn, order!, patient!) is { } identityReason)
        {
            return new(identityReason, null, null);
        }

        if (undone.Any(u => SameSpecimen(null, patient!.PatientId.Value, fileOrder.Order, report.CollectedOn, u) is not null))
        {
            return new("previously-unlinked", null, null);
        }

        return new(null, order, patient);
    }

    /// <summary>
    /// 結び付けと、その報告（6.2.1 の条件の材料。どれも後から変わらない値）。取り消した結び付け、取り消すとしたら何が残るかを見る生きている結び付け、
    /// 残っている側の結び付け（6.4.1）のどれも、この形で渡す。LinkNo は報告の中の結び付けの番号（1から。後の結び付けほど大きい）。
    /// FileOrder は、報告のファイルの指示の識別子が指す指示（<see cref="LabFileOrderRef.Read"/> で解いたもの。文字のまま持たない：ID と番号のどちらで届いても同じ指示と分かるように）。
    /// </summary>
    public sealed record LinkFacts(Guid LinkId, Guid ReportId, short LinkNo, Guid PatientId, Guid? LinkedOrderId, DateOnly CollectedOn, LabOrderId? FileOrder);

    /// <summary>同じ検体と見なした根拠（採取日が同じ・指示が同じ。少なくとも一方は真）。</summary>
    public readonly record struct SameSpecimenGrounds(bool CollectedOn, bool Order);

    /// <summary>
    /// 報告を患者に結び付けるとき、取り消した結び付けの検体と同じ検体と見なすか（6.2.1）。見なさなければ null。
    /// 条件は、別の報告の、同じ患者（ID で比べる）の取り消した結び付けで、採取日が同じか、報告のファイルの指示の識別子が、取り消した結び付けの指示か
    /// その報告のファイルの指示の識別子と同じ指示を指すこと（ID で比べ、空・書式の誤りは「同じ」にしない）。迷えば人が見る側に倒す。
    /// 職員が選んだ指示では変えない（患者を選んだ時点の知らせと、送ったときの判定を分けない）。
    /// </summary>
    /// <param name="reportId">結び付けようとしている報告。まだ ID のない新しい報告は null。</param>
    /// <param name="fileOrder">報告のファイルの指示の識別子が指す指示（空・書式の誤り・付けていない番号は null）。</param>
    public static SameSpecimenGrounds? SameSpecimen(Guid? reportId, Guid patientId, LabOrderId? fileOrder, DateOnly collectedOn, LinkFacts undone)
    {
        ArgumentNullException.ThrowIfNull(undone);
        if (undone.ReportId == reportId || undone.PatientId != patientId)
        {
            return null;
        }

        var sameOrder = fileOrder is { } order && (undone.LinkedOrderId == order.Value || undone.FileOrder == order);
        var sameDay = undone.CollectedOn == collectedOn;
        return sameDay || sameOrder ? new SameSpecimenGrounds(sameDay, sameOrder) : null;
    }

    /// <summary>
    /// 同じ患者に結び付いている（いた）別の報告の結び付け <paramref name="other"/> が、<paramref name="undone"/> を取り消した（取り消すとした）とき、
    /// 同じ検体かもしれない報告として残るか（6.4.1）。条件は上の1か所。<paramref name="other"/> の側は、結び付けの指示でなくファイルの指示で比べる。
    /// </summary>
    public static SameSpecimenGrounds? SameSpecimen(LinkFacts other, LinkFacts undone)
    {
        ArgumentNullException.ThrowIfNull(other);
        return SameSpecimen(other.ReportId, other.PatientId, other.FileOrder, other.CollectedOn, undone);
    }

    /// <summary>
    /// 確認したか対応を指示した結び付け <paramref name="involved"/> の中に、<paramref name="link"/> そのものか、同じ報告の、同じ患者への前の結び付けがあるか（6.4.1。#1199）。
    /// 結び付け直した後、誰も確認しないうちに取り消すと、その結び付けに関わった医師は1人もいない。前の結び付けで値を見た医師に知らせるため、前の結び付けも数える。
    /// 別の患者への結び付けと、後の結び付け（番号が大きい）は数えない。
    /// </summary>
    public static bool InvolvedUpTo(LinkFacts link, IEnumerable<LinkFacts> involved)
    {
        ArgumentNullException.ThrowIfNull(link);
        ArgumentNullException.ThrowIfNull(involved);
        return involved.Any(i => i.ReportId == link.ReportId && i.PatientId == link.PatientId && i.LinkNo <= link.LinkNo);
    }

    /// <summary>
    /// 取消の知らせに関わる職員か（6.4.1 の「知らせの相手を広げる決まり」）：確認したか対応を指示した結び付け <paramref name="involved"/> の中に、取り消した結び付けそのものか、
    /// 同じ報告の同じ患者への前の結び付け（<see cref="InvolvedUpTo"/>）か、同じ患者への別の報告の、同じ検体と見なせる結び付けがある。既読の口（7.6）と、書き出しの取り込みの照らしが、
    /// どちらも取り消し済みの結び付けを含めて渡す（口を通った既読が、必ず取り込めるように）。知らせを出す相手は、これより狭く、別の報告は今その患者に残っているものだけで決める。
    /// </summary>
    public static bool ConcernsUnlink(LinkFacts undone, IEnumerable<LinkFacts> involved)
    {
        ArgumentNullException.ThrowIfNull(undone);
        ArgumentNullException.ThrowIfNull(involved);
        var own = involved as IReadOnlyCollection<LinkFacts> ?? involved.ToList();
        return InvolvedUpTo(undone, own) || own.Any(i => SameSpecimen(i, undone) is not null);
    }

    /// <summary>
    /// 番号の照らし（6.2 の1〜7）：指示の識別子と患者番号の書式、指示と患者が見つかること、患者が指示の患者であること。
    /// 当たらなければ null と、見つけた指示・患者。患者番号の空の欄は空の文字で渡す（報告の行の null も空の文字）。
    /// </summary>
    public static string? NumberReason(LabFileOrderRef fileOrder, string patientNumber, IReadOnlyDictionary<Guid, LabOrderMatchFacts> orders,
        IReadOnlyDictionary<PatientNumber, PatientMatchIdentity> patients, out LabOrderMatchFacts? order, out PatientMatchIdentity? patient)
    {
        ArgumentNullException.ThrowIfNull(patientNumber);
        ArgumentNullException.ThrowIfNull(orders);
        ArgumentNullException.ThrowIfNull(patients);
        order = null;
        patient = null;
        if (fileOrder.Form == LabFileOrderRefForm.None)
        {
            return "no-order-ref";
        }

        if (fileOrder.Form == LabFileOrderRefForm.Invalid)
        {
            return "order-ref-invalid";
        }

        if (patientNumber.Length == 0)
        {
            return "patient-number-missing";
        }

        if (!PatientNumber.TryParse(patientNumber, out var number))
        {
            return "patient-number-invalid";
        }

        if (fileOrder.Order is not { } orderId || !orders.TryGetValue(orderId.Value, out var foundOrder))
        {
            return "order-not-found";
        }

        if (!patients.TryGetValue(number, out var foundPatient))
        {
            return "patient-not-found";
        }

        if (foundPatient.PatientId.Value != foundOrder.PatientId)
        {
            return "patient-order-mismatch";
        }

        order = foundOrder;
        patient = foundPatient;
        return null;
    }

    /// <summary>状態の照らし（6.2 の8・9）：指示が確定していて、取り消されていない。結び付けた時点の状態で決まり、後から変わる（書き出しの取り込みは使わない）。</summary>
    public static string? StateReason(LabOrderMatchFacts order)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (!order.Finalized)
        {
            return "order-not-finalized";
        }

        return order.Cancelled || order.CurrentAuthor is null ? "order-cancelled" : null;
    }

    /// <summary>
    /// 本人と検体の照らし（6.2 の10・11）：生年月日と性別が患者の版と同じで、採取日が指示の診療日以後。依頼番号で返った結果では、カナも同じ（読みの鍵で比べ、
    /// 鍵が作れなければ違う）：番号は医療機関ごとに1から始まるので、別の医療機関宛てのファイルが、この医療機関の指示と患者番号の組に当たりうる
    /// （docs/specs/specimen-collection.md 4.4.2）。指示の ID（UUID）で返った結果では、カナを比べない。
    /// 比べる値はどれも後から変わらない（報告・指示は追記だけの表、患者は版の番号で指す）ので、書き出しの取り込みも同じ関数を、結び付けの版に対して呼ぶ。
    /// </summary>
    public static string? IdentityReason(LabFileOrderRef fileOrder, string kana, DateOnly birthDate, string sex, DateOnly collectedOn, LabOrderMatchFacts order, PatientMatchIdentity patient)
    {
        ArgumentNullException.ThrowIfNull(kana);
        ArgumentNullException.ThrowIfNull(sex);
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(patient);
        if (birthDate != patient.BirthDate || !SameSex(sex, patient.Sex) || (fileOrder.Form == LabFileOrderRefForm.Number && !SameKana(kana, patient)))
        {
            return "demographics-mismatch";
        }

        return collectedOn < order.ServiceDate ? "collected-before-order" : null;
    }

    /// <summary>ファイルのカナが、患者の版のカナと読みの鍵で同じか。どちらかの鍵が作れなければ違う。</summary>
    private static bool SameKana(string fileKana, PatientMatchIdentity patient) =>
        PatientReading.TryCreateKey(fileKana, out var fileKey) && patient.Reading is { } patientKey && PatientReading.SameReading(fileKey, patientKey);

    /// <summary>手の結び付け・並べで選んだ指示（ID と診療日）。</summary>
    public readonly record struct ChosenOrder(LabOrderId Id, DateOnly ServiceDate);

    /// <summary>
    /// 手の結び付け・並べで比べる欄（7.4 の欄ごとの違いの印。監査に入れる欄の名前と同じ）。CollectedOn は、採取日が選んだ指示の診療日より前のとき
    /// （自動の照合の規則11 `collected-before-order` と同じ境界。指示より前に採った検体を指示の結果として結び付けると、指示が「結果あり」になり
    /// 「本日の検査あり」が消えて検査が漏れる。6.3 の6、6.5）。
    /// </summary>
    public sealed record IdentityDifferences(bool PatientNumber, bool OrderRef, bool BirthDate, bool Sex, bool Kana, bool CollectedOn)
    {
        public bool Any => PatientNumber || OrderRef || BirthDate || Sex || Kana || CollectedOn;

        public IReadOnlyList<string> Fields =>
            new (bool, string)[]
            {
                (PatientNumber, "patientNumber"), (OrderRef, "orderRef"), (BirthDate, "birthDate"), (Sex, "sex"), (Kana, "kana"), (CollectedOn, "collectedOn"),
            }.Where(x => x.Item1).Select(x => x.Item2).ToList();
    }

    /// <summary>
    /// 違いの判定（6.3 の6）。ファイルの患者番号・指示の識別子が空のときは、その欄は比べない。書式の誤りで比べられないものは「違う」。
    /// 患者番号は自動の照合（<see cref="NumberReason"/>）と同じ読み方で番号として比べる（先頭の 0 の有無は違いにしない。画面は7桁で出すので、文字で比べると同じ番号が「違う」になる）。
    /// 指示の識別子は、指す指示の ID として比べる（大文字・小文字の違いだけの GUID も、依頼番号も同じ指示。付けていない番号は違う）。カナは読みの鍵で比べ、鍵が作れなければ違う。
    /// 指示を選んだときは、採取日が指示の診療日より前なら違う（指示を選ばないときは比べない）。
    /// </summary>
    public static IdentityDifferences Differences(LabFileOrderRef fileOrder, string? filePatientNumber, string fileKana, DateOnly fileBirthDate, string fileSex,
        DateOnly collectedOn, PatientMatchIdentity patient, ChosenOrder? chosenOrder)
    {
        ArgumentNullException.ThrowIfNull(patient);
        var numberDiffers = !string.IsNullOrEmpty(filePatientNumber)
            && !(PatientNumber.TryParse(filePatientNumber, out var fileNumber) && fileNumber == patient.PatientNumber);
        var orderDiffers = fileOrder.Form != LabFileOrderRefForm.None
            && (chosenOrder is null || fileOrder.Order is not { } target || target != chosenOrder.Value.Id);
        var collectedBeforeOrder = chosenOrder is { } order && collectedOn < order.ServiceDate;
        return new IdentityDifferences(numberDiffers, orderDiffers, fileBirthDate != patient.BirthDate, !SameSex(fileSex, patient.Sex), !SameKana(fileKana, patient), collectedBeforeOrder);
    }

    /// <summary>報告の行から <see cref="Differences(LabFileOrderRef, string?, string, DateOnly, string, DateOnly, PatientMatchIdentity, ChosenOrder?)"/>。</summary>
    public static IdentityDifferences Differences(LabReportRow report, PatientMatchIdentity patient, ChosenOrder? chosenOrder)
    {
        ArgumentNullException.ThrowIfNull(report);
        return Differences(report.FileOrder, report.PatientNumberText, report.SubjectNameKana, report.SubjectBirthDate, report.SubjectSex, report.CollectedOn, patient,
            chosenOrder);
    }
}
