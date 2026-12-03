using System.Globalization;
using Hl7.Fhir.Model;

namespace Zero.Experiments.E2;

/// <summary>予定の状態（Appointment.status の一部）。B の形（Encounter の planned）に写すと、Noshow と Cancelled は区別がなくなる。</summary>
internal enum ScheduleState
{
    Booked,
    Noshow,
    Cancelled,
    Fulfilled,
}

/// <summary>受診の予定1件。日は基準日からの差（負なら過去）。時刻は日本時間。</summary>
internal sealed record ScheduleSpec(int Day, int Hour, int Minute, ScheduleState State);

/// <summary>受診（Encounter）1件。LinkedSchedule は、その受診が果たした予定の番号（Encounter.appointment で結ぶ。A の形だけ）。</summary>
internal sealed record VisitSpec(int Day, string Class, Encounter.EncounterStatus Status, int? LinkedSchedule);

/// <summary>抽出の結果の種類。</summary>
internal enum Outcome
{
    /// <summary>抽出し、新しく割り当てた。</summary>
    Assigned,

    /// <summary>抽出したが、同じ予定への作業（Task）が既にある。</summary>
    AlreadyAssigned,

    /// <summary>予定日を過ぎていないか、過ぎてから設定の日数以内か、受診がある。</summary>
    NotOverdue,

    /// <summary>管理対象だが、数えられる予定日がない（この条件では拾えない）。</summary>
    NoSchedule,

    /// <summary>管理対象から外す（死亡、記録が使われていない、管理の終了）。</summary>
    Excluded,
}

/// <summary>割当の先の期待。CareManager は管理の主担当、Pool は担当の候補のうち持っている作業の少ない人。</summary>
internal enum ExpectedOwner
{
    None,
    CareManager,
    Pool,
}

/// <summary>架空の患者1人分の筋書き。期待値は A（Appointment）と B（Encounter の planned）の形ごとに書く。</summary>
internal sealed record PatientSpec(
    string Id,
    string Label,
    string? CareManager,
    EpisodeOfCare.EpisodeOfCareStatus? Episode,
    bool Deceased,
    bool Inactive,
    IReadOnlyList<ScheduleSpec> Schedules,
    IReadOnlyList<VisitSpec> Visits,
    Hl7.Fhir.Model.Task.TaskStatus? ExistingTaskStatus,
    Outcome? ExpectedA,
    Outcome? ExpectedB,
    ExpectedOwner ExpectedOwnerKind)
{
    public bool IsScenario => ExpectedA is not null;
}

/// <summary>架空の職員。Active=false は退職した職員（主担当のまま残っている場合を試す）。</summary>
internal sealed record StaffSpec(string Id, string Name, string Kana, bool Active);

/// <summary>
/// 種を固定した架空の糖尿病の患者の集団。筋書きを決めた患者（S01〜）と、種から作る患者（R01〜）からなる。
/// ここで作る筋書きは FHIR に書き出すためだけに使い、抽出のプログラムはここを読まない（読むのは書き出した JSON だけ）。
/// </summary>
internal static class FictionalPopulation
{
    public const string InstitutionCode10 = "0019999999";
    public const string Doctor = "staff-doctor-a";
    public const string NurseB = "staff-nurse-b";
    public const string ClerkC = "staff-clerk-c";
    public const string DietitianD = "staff-dietitian-d";
    public const string RetiredNurseE = "staff-nurse-e";

    public static IReadOnlyList<StaffSpec> Staff() =>
    [
        new(Doctor, "架空　医師", "カクウ　イシ", true),
        new(NurseB, "架空　看護", "カクウ　カンゴ", true),
        new(ClerkC, "架空　事務", "カクウ　ジム", true),
        new(DietitianD, "架空　栄養", "カクウ　エイヨウ", true),
        new(RetiredNurseE, "架空　退職", "カクウ　タイショク", false),
    ];

    public static IReadOnlyList<PatientSpec> Patients(ulong seed, int randomCount)
    {
        var list = new List<PatientSpec>(Scenarios());
        list.AddRange(RandomPatients(seed, randomCount));
        return list;
    }

    private static ScheduleSpec At(int day, ScheduleState state) => new(day, 10, 0, state);

    private static VisitSpec Amb(int day, int? linked = null) => new(day, "AMB", Encounter.EncounterStatus.Finished, linked);

    private static PatientSpec S(
        string no, string label, IReadOnlyList<ScheduleSpec> schedules, IReadOnlyList<VisitSpec> visits, Outcome a, Outcome b,
        ExpectedOwner owner = ExpectedOwner.None, string? careManager = NurseB,
        EpisodeOfCare.EpisodeOfCareStatus? episode = EpisodeOfCare.EpisodeOfCareStatus.Active,
        bool deceased = false, bool inactive = false, Hl7.Fhir.Model.Task.TaskStatus? existingTask = null) =>
        new("pt-" + no, no + " " + label, careManager, episode, deceased, inactive, schedules, visits, existingTask, a, b, owner);

    /// <summary>
    /// 筋書きを決めた患者。設定の値（基準日 2026-12-01、超過日数 14、前倒しの許容 7 日、受診に数える区分 AMB）を前提に期待値を書く。
    /// 前回の受診は、どの患者も予定日より前の、予定を果たした受診として置く（過去の受診がある普通の患者にするため）。
    /// </summary>
    private static IEnumerable<PatientSpec> Scenarios()
    {
        var prior = At(-60, ScheduleState.Fulfilled);
        static VisitSpec PriorVisit() => Amb(-60, 0);

        yield return S("S01", "予定日から20日、受診なし（予定は booked のまま）", [prior, At(-20, ScheduleState.Booked)], [PriorVisit()],
            Outcome.Assigned, Outcome.Assigned, ExpectedOwner.CareManager);
        yield return S("S02", "予定日から10日（設定の日数以内）", [prior, At(-10, ScheduleState.Booked)], [PriorVisit()],
            Outcome.NotOverdue, Outcome.NotOverdue);
        yield return S("S03", "予定日からちょうど14日（境界。超えていない）", [prior, At(-14, ScheduleState.Booked)], [PriorVisit()],
            Outcome.NotOverdue, Outcome.NotOverdue);
        yield return S("S04", "予定日からちょうど15日（境界。超えた）", [prior, At(-15, ScheduleState.Booked)], [PriorVisit()],
            Outcome.Assigned, Outcome.Assigned, ExpectedOwner.CareManager);
        yield return S("S05", "予定どおり受診（予定は fulfilled、受診が予定を参照）", [prior, At(-20, ScheduleState.Fulfilled)], [PriorVisit(), Amb(-20, 1)],
            Outcome.NotOverdue, Outcome.NoSchedule);
        yield return S("S06", "予定の3日後に受診（予定は booked のまま、受診は予定を参照しない）", [prior, At(-20, ScheduleState.Booked)], [PriorVisit(), Amb(-17)],
            Outcome.NotOverdue, Outcome.NotOverdue);
        yield return S("S07", "予定の3日前に前倒しで受診（予定は booked のまま、参照なし）", [prior, At(-20, ScheduleState.Booked)], [PriorVisit(), Amb(-23)],
            Outcome.NotOverdue, Outcome.NotOverdue);
        yield return S("S08", "予定の10日前に別の用件で受診（前倒しの許容を超える。参照なし）", [prior, At(-20, ScheduleState.Booked)], [PriorVisit(), Amb(-30)],
            Outcome.Assigned, Outcome.Assigned, ExpectedOwner.CareManager);
        yield return S("S09", "来院せず（noshow）、20日経過", [prior, At(-20, ScheduleState.Noshow)], [PriorVisit()],
            Outcome.Assigned, Outcome.NoSchedule, ExpectedOwner.CareManager);
        // S10：A では取り消した予定を数えないので、最後に数える予定は前回の（果たした）予定になり、「受診あり」に見える。
        // 最初の版では期待を NoSchedule と書いて不一致になった。この条件では拾えない形として、期待を実際の動きに合わせ、報告に書く。
        yield return S("S10", "予定を取り消し（cancelled）、次の予定なし（この条件では拾えない）", [prior, At(-20, ScheduleState.Cancelled)], [PriorVisit()],
            Outcome.NotOverdue, Outcome.NoSchedule);
        yield return S("S25", "前回は予定どおり受診したが、次の予定を立てていない（この条件では拾えない）", [At(-120, ScheduleState.Fulfilled)], [Amb(-120, 0)],
            Outcome.NotOverdue, Outcome.NoSchedule);
        yield return S("S11", "過去の予定は過ぎたが、取り直した先の予定あり", [prior, At(-30, ScheduleState.Noshow), At(12, ScheduleState.Booked)], [PriorVisit()],
            Outcome.NotOverdue, Outcome.NotOverdue);
        yield return S("S12", "予定の後は電話の受診（VR）だけ", [prior, At(-20, ScheduleState.Booked)], [PriorVisit(), new VisitSpec(-18, "VR", Encounter.EncounterStatus.Finished, null)],
            Outcome.Assigned, Outcome.Assigned, ExpectedOwner.CareManager);
        yield return S("S13", "予定の後の受診が entered-in-error（誤登録）", [prior, At(-20, ScheduleState.Booked)], [PriorVisit(), new VisitSpec(-18, "AMB", Encounter.EncounterStatus.EnteredInError, null)],
            Outcome.Assigned, Outcome.Assigned, ExpectedOwner.CareManager);
        yield return S("S14", "死亡（Patient.deceased）", [prior, At(-40, ScheduleState.Booked)], [PriorVisit()],
            Outcome.Excluded, Outcome.Excluded, deceased: true);
        yield return S("S15", "患者の記録が使われていない（Patient.active=false）", [prior, At(-40, ScheduleState.Booked)], [PriorVisit()],
            Outcome.Excluded, Outcome.Excluded, inactive: true);
        yield return S("S16", "管理を終えた（EpisodeOfCare が finished。転院など）", [prior, At(-40, ScheduleState.Booked)], [PriorVisit()],
            Outcome.Excluded, Outcome.Excluded, episode: EpisodeOfCare.EpisodeOfCareStatus.Finished);
        yield return S("S17", "主担当が退職した職員（Practitioner.active=false）", [prior, At(-20, ScheduleState.Booked)], [PriorVisit()],
            Outcome.Assigned, Outcome.Assigned, ExpectedOwner.Pool, careManager: RetiredNurseE);
        yield return S("S18", "主担当がいない（careManager なし）", [prior, At(-20, ScheduleState.Booked)], [PriorVisit()],
            Outcome.Assigned, Outcome.Assigned, ExpectedOwner.Pool, careManager: null);
        yield return S("S19", "同じ予定への作業が既にある（前回の実行で割当済み）", [prior, At(-25, ScheduleState.Booked)], [PriorVisit()],
            Outcome.AlreadyAssigned, Outcome.AlreadyAssigned, existingTask: Hl7.Fhir.Model.Task.TaskStatus.Requested);
        // S26・S27：臨床安全のレビュー（PR #255 の必須1）を受けて足した。既存の作業が閉じている（取り消し・完了）場合の書き戻し。
        // S26 は、取り消した作業を「既存の作業」に数えないので Assigned と判定するが、条件付きの作成は識別子だけで照らすので
        // 取り消した作業に一致し、何も作られない（判定と書き戻しの結果が食い違う）。期待は判定の値で書き、食い違いは書き戻しの後に数える。
        yield return S("S26", "同じ予定への作業が既にあるが取り消した（cancelled。担当を替えるためなど）", [prior, At(-25, ScheduleState.Booked)], [PriorVisit()],
            Outcome.Assigned, Outcome.Assigned, ExpectedOwner.CareManager, existingTask: Hl7.Fhir.Model.Task.TaskStatus.Cancelled);
        // S27 は、完了した作業（電話したがつながらず、その後も来ない）がある予定。同じ予定では以後ずっと割当済みになる。
        yield return S("S27", "同じ予定への作業が既にあり完了した（completed）が、その後も受診なし", [prior, At(-25, ScheduleState.Booked)], [PriorVisit()],
            Outcome.AlreadyAssigned, Outcome.AlreadyAssigned, existingTask: Hl7.Fhir.Model.Task.TaskStatus.Completed);
        yield return S("S20", "予定は日本時間 0:30（UTC では前日）、日本時間で数えて14日", [prior, new ScheduleSpec(-14, 0, 30, ScheduleState.Booked)], [PriorVisit()],
            Outcome.NotOverdue, Outcome.NotOverdue);
        yield return S("S21", "予定は fulfilled だが受診の記録がない（記録の食い違い）", [prior, At(-20, ScheduleState.Fulfilled)], [PriorVisit()],
            Outcome.Assigned, Outcome.NoSchedule, ExpectedOwner.CareManager);
        yield return S("S22", "予定日も受診もない管理対象（登録だけ）", [], [],
            Outcome.NoSchedule, Outcome.NoSchedule);
        yield return S("S23", "医師が主担当（担当の候補の外）", [prior, At(-20, ScheduleState.Booked)], [PriorVisit()],
            Outcome.Assigned, Outcome.Assigned, ExpectedOwner.CareManager, careManager: Doctor);
        yield return S("S24", "管理対象の登録がない（EpisodeOfCare なし。予定は過ぎている）", [prior, At(-20, ScheduleState.Booked)], [PriorVisit()],
            Outcome.Excluded, Outcome.Excluded, episode: null);
    }

    /// <summary>種から作る患者。期待値は書かず、A と B の結果の違いと件数だけを見る。</summary>
    private static IEnumerable<PatientSpec> RandomPatients(ulong seed, int count)
    {
        var rng = new SplitMix64(seed);
        string?[] managers = [NurseB, NurseB, ClerkC, DietitianD, RetiredNurseE, null];
        for (var i = 1; i <= count; i++)
        {
            var schedules = new List<ScheduleSpec>();
            var visits = new List<VisitSpec>();

            // 過去の受診の履歴（予定どおりの受診を 1〜3 回）。
            var day = -150 - rng.Next(30);
            var history = 1 + rng.Next(3);
            for (var h = 0; h < history; h++)
            {
                schedules.Add(At(day, ScheduleState.Fulfilled));
                visits.Add(Amb(day, schedules.Count - 1));
                day += 28 + rng.Next(35);
            }

            // 最後の予定（基準日の 60 日前〜40 日後）。
            var last = -60 + rng.Next(101);
            var roll = rng.Next(100);
            var state = roll < 80 ? ScheduleState.Booked : roll < 90 ? ScheduleState.Noshow : ScheduleState.Cancelled;
            if (last < 0 && state == ScheduleState.Booked && rng.Next(100) < 55)
            {
                // 予定どおり来た。半分は予定を参照する受診、残りは予定が booked のまま参照なしの受診。
                if (rng.Next(2) == 0)
                {
                    schedules.Add(At(last, ScheduleState.Fulfilled));
                    visits.Add(Amb(last, schedules.Count - 1));
                }
                else
                {
                    schedules.Add(At(last, ScheduleState.Booked));
                    visits.Add(Amb(Math.Min(last + rng.Next(5), 0)));
                }
            }
            else
            {
                schedules.Add(At(last, state));
            }

            var no = "R" + i.ToString("00", CultureInfo.InvariantCulture);
            yield return new PatientSpec(
                "pt-" + no, no, managers[rng.Next(managers.Length)], EpisodeOfCare.EpisodeOfCareStatus.Active,
                Deceased: rng.Next(100) < 3, Inactive: false, schedules, visits, ExistingTaskStatus: null,
                ExpectedA: null, ExpectedB: null, ExpectedOwner.None);
        }
    }
}

/// <summary>種を固定した擬似乱数（SplitMix64）。架空データを毎回同じに作るためだけに使う。</summary>
internal sealed class SplitMix64(ulong seed)
{
    private ulong _state = seed;

    public int Next(int maxExclusive)
    {
        _state += 0x9E3779B97F4A7C15UL;
        var z = _state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (int)(z % (ulong)maxExclusive);
    }
}
