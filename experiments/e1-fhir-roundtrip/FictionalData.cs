using System.Globalization;

namespace Zero.Experiments.E1;

/// <summary>
/// 架空のデータだけ（CLAUDE.md の決まり1）。氏名・住所・電話・医療機関コードは、実在しない形にしてある
/// （郵便番号 000-0000 と都道府県番号 00 は割り当てがない）。往復で落ちやすい形を選んで混ぜた：
/// 語の間の全角空白、中黒と長音、英字の氏名、空白のない氏名、2月29日生まれ、下限の生年月日、
/// 性別の other・unknown、住所・電話のない患者、マイクロ秒つきの時刻（PostgreSQL の timestamptz の精度）、版の訂正（連絡先・識別情報）、同一人物の疑いの印（有効・外したもの）。
/// </summary>
internal static class FictionalData
{
    /// <summary>架空の医療機関コード10桁（都道府県番号 00 は存在しない。点数表番号 1 は医科）。JP-CLINS の形式の検査（R1010）は通る形。</summary>
    public const string InstitutionCode10 = "0019999999";

    private static readonly Guid StaffClerk = Guid.Parse("00000000-0000-4000-8000-00000000c001");
    private static readonly Guid StaffDoctor = Guid.Parse("00000000-0000-4000-8000-00000000d001");

    private static readonly Guid P1 = Guid.Parse("10000000-0000-4000-8000-000000000001");
    private static readonly Guid P2 = Guid.Parse("10000000-0000-4000-8000-000000000002");
    private static readonly Guid P3 = Guid.Parse("10000000-0000-4000-8000-000000000003");
    private static readonly Guid P4 = Guid.Parse("10000000-0000-4000-8000-000000000004");
    private static readonly Guid P5 = Guid.Parse("10000000-0000-4000-8000-000000000005");

    private static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);

    private static Guid G(int n) => Guid.Parse(string.Create(CultureInfo.InvariantCulture, $"20000000-0000-4000-8000-{n:D12}"));

    public static IReadOnlyList<ZeroPatient> Patients()
    {
        var p1 = new ZeroPatient(
            P1,
            Damm.FromBody(1),
            G(101),
            "no_candidates",
            At("2026-04-01T09:00:00+09:00"),
            StaffClerk,
            [
                new(G(1), 1, ChangeKind.Registration, "架空　太郎", "カクウ　タロ", new DateOnly(1960, 2, 29), ZeroSex.Male, "0000000", "架空県架空市架空町1-2-3", "00000000000", null, At("2026-04-01T09:00:00+09:00"), StaffClerk),
                new(G(2), 2, ChangeKind.ContactUpdate, "架空　太郎", "カクウ　タロ", new DateOnly(1960, 2, 29), ZeroSex.Male, "0000000", "架空県架空市架空町1-2-3", "00000000001", null, At("2026-05-10T10:15:00+09:00"), StaffClerk),
                new(G(3), 3, ChangeKind.IdentityCorrection, "架空　太郎", "カクウ　タロウ", new DateOnly(1960, 2, 29), ZeroSex.Male, "0000000", "架空県架空市架空町1-2-3", "00000000001", "カナの入力の誤り（保険証の読みと照合。架空）", At("2026-06-01T11:00:00+09:00"), StaffClerk),
            ],
            [],
            [new(G(201), 3, At("2026-06-01T11:30:00+09:00"), StaffDoctor)],
            [
                new(G(301), P1, P2, 1, "同じ電話番号（架空）", At("2026-05-01T09:00:00+09:00"), StaffClerk, new LinkRemoval("家族と判明（架空）", At("2026-05-02T09:00:00+09:00"), StaffClerk)),
            ]);

        var p2 = new ZeroPatient(
            P2,
            Damm.FromBody(2),
            G(102),
            "no_candidates",
            At("2026-04-02T09:00:00+09:00"),
            StaffClerk,
            [new(G(4), 1, ChangeKind.Registration, "試験　花子", "シケン　ハナコ", new DateOnly(1985, 7, 1), ZeroSex.Female, null, null, null, null, At("2026-04-02T09:00:00+09:00"), StaffClerk)],
            [],
            [],
            [
                new(G(301), P1, P2, 1, "同じ電話番号（架空）", At("2026-05-01T09:00:00+09:00"), StaffClerk, new LinkRemoval("家族と判明（架空）", At("2026-05-02T09:00:00+09:00"), StaffClerk)),
                new(G(302), P2, P3, 1, "生年月日と読みが同じで、漢字の一字違い（架空）", At("2026-04-03T09:30:00+09:00"), StaffClerk, null),
            ]);

        var p3 = new ZeroPatient(
            P3,
            Damm.FromBody(3),
            G(103),
            "registered_as_distinct",
            At("2026-04-03T09:00:00+09:00"),
            StaffClerk,
            [new(G(5), 1, ChangeKind.Registration, "試験　華子", "シケン　ハナコ", new DateOnly(1985, 7, 1), ZeroSex.Female, null, null, "0000000000", null, At("2026-04-03T09:00:00+09:00"), StaffClerk)],
            [P2],
            [],
            [new(G(302), P2, P3, 1, "生年月日と読みが同じで、漢字の一字違い（架空）", At("2026-04-03T09:30:00+09:00"), StaffClerk, null)]);

        var p4 = new ZeroPatient(
            P4,
            Damm.FromBody(1234),
            G(104),
            "no_candidates",
            At("2026-04-04T09:00:00+09:00"),
            StaffClerk,
            [new(G(6), 1, ChangeKind.Registration, "Kakuu　Taro　Junior", "カクウ・タロウ　ジュニアー", new DateOnly(1870, 1, 1), ZeroSex.Other, null, "架空県架空市（番地なし）", "+810000000000", null, At("2026-04-04T09:00:00+09:00"), StaffClerk)],
            [],
            [],
            []);

        var p5 = new ZeroPatient(
            P5,
            Damm.FromBody(20000),
            G(105),
            "no_candidates",
            At("2026-04-05T09:00:00.123456+09:00"),
            StaffClerk,
            [new(G(7), 1, ChangeKind.Registration, "架空", "カクウ", new DateOnly(2026, 4, 5), ZeroSex.Unknown, "0000000", null, null, null, At("2026-04-05T09:00:00.123456+09:00"), StaffClerk)],
            [],
            [],
            []);

        return [p1, p2, p3, p4, p5];
    }

    /// <summary>短い記録（仮の型）。確定した記録は患者1の版2の時点（後の版3の訂正の前）、下書きは患者2。</summary>
    public static IReadOnlyList<ZeroShortRecord> Records() =>
    [
        new(
            G(401),
            1,
            P1,
            2,
            G(501),
            Confirmed: true,
            Subjective: "口渇あり。\n間食が増えた（架空）。",
            Objective: "BMI 27.1、血圧 138/84（架空）",
            Assessment: "2型糖尿病の疑い（架空）",
            Plan: "HbA1c を次回測定。食事の記録を依頼（架空）。",
            StaffDoctor,
            At("2026-05-20T10:00:00+09:00"),
            At("2026-05-20T10:12:00+09:00"),
            StaffDoctor),
        new(
            G(402),
            1,
            P2,
            1,
            G(502),
            Confirmed: false,
            Subjective: "下書き（架空）",
            Objective: string.Empty,
            Assessment: string.Empty,
            Plan: string.Empty,
            StaffDoctor,
            At("2026-05-21T10:00:00+09:00"),
            null,
            null),
    ];
}

/// <summary>Damm 方式の検査用の数字（製品の PatientTypes.cs の Damm と同じ表。患者番号を作るためだけに写した）。</summary>
internal static class Damm
{
    private static readonly byte[,] Table =
    {
        { 0, 3, 1, 7, 5, 9, 8, 6, 4, 2 },
        { 7, 0, 9, 2, 1, 5, 4, 8, 6, 3 },
        { 4, 2, 0, 6, 8, 7, 1, 3, 5, 9 },
        { 1, 7, 5, 0, 9, 8, 3, 4, 2, 6 },
        { 6, 1, 2, 3, 0, 4, 5, 9, 7, 8 },
        { 3, 6, 7, 4, 2, 0, 9, 5, 8, 1 },
        { 5, 8, 6, 9, 7, 2, 0, 1, 3, 4 },
        { 8, 9, 4, 5, 3, 6, 2, 0, 1, 7 },
        { 9, 4, 3, 8, 6, 1, 7, 2, 0, 5 },
        { 2, 5, 8, 1, 4, 3, 6, 7, 9, 0 },
    };

    private static int Interim(long value)
    {
        var interim = 0;
        foreach (var c in value.ToString(CultureInfo.InvariantCulture))
        {
            interim = Table[interim, c - '0'];
        }

        return interim;
    }

    public static long FromBody(long body) => (body * 10) + Interim(body);

    public static bool IsValid(long number) => number > 0 && Interim(number) == 0;
}
