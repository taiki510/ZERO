using System.Net;

namespace Zero.Api.Tests.Access;

/// <summary>
/// 主な防御（医療機関の分離・確定した版の書き換えの禁止）を、操作の順番を乱数で入れ替えても成り立つかで確かめる（#910、
/// docs/process/design-and-verification.md の 3.5。設計メモ docs/specs/prescription-slips.md の 5.7・8.2、PS-27・PS-29）。
/// 操作（A・B の管理者の記録、古い期待の版での記録、同じ頼みの ID の送り直し、権限のない職員の記録、読み）を種を固定した乱数で並べ、
/// 操作ごとに次を確かめる：
/// (1) 各医療機関の読みは、自分の最後に記録した版の値だけを出し、相手の医療機関の値（甲・乙の印）を出さない。版がなければ 404。
/// (2) それまでに記録した版の行は書き換わっていない（追記だけ）。版の番号は 1 から飛ばずに続く。
/// (3) アプリの役割（zero_app_login）で、A の文脈から B の行が見えない（逆も）。
/// 落ちたときは、種と操作の列（操作の種類と順番だけ。値は出さない）を失敗の文に出す。実装前の受入テスト（qa が実装より先に書いた）。
/// </summary>
[Trait("Status", "Pending")]
[Trait("Issue", "910")]
public sealed class Issue910FacilityProfileOrderIndependenceTests : Issue910FacilityProfileTestBase
{
    private enum Op
    {
        RecordA,
        RecordB,
        StaleA,
        StaleB,
        ResendA,
        ResendB,
        PhysicianA,
        ClerkA,
        Read,
    }

    [Theory]
    [Trait("Req", "NFR-015-2")]
    [Trait("Req", "REQ-511")]
    [Trait("Hazard", "HZ-566")]
    [InlineData(910)]
    [InlineData(91001)]
    [InlineData(20261217)]
    public async Task PS29_in_any_order_each_tenant_reads_only_its_own_latest_version_and_recorded_versions_never_change(int seed)
    {
        var w = await WorldAsync();
        var random = new Random(seed);
        var ops = Enumerable.Range(0, 22).Select(_ => (Op)random.Next(Enum.GetValues<Op>().Length)).ToList();
        ops.Insert(random.Next(ops.Count + 1), Op.RecordA); // A・B の両方が少なくとも1回は記録する列にする（位置は乱数）
        ops.Insert(random.Next(ops.Count + 1), Op.RecordB);
        var done = new List<Op>();
        var countA = 0;
        var countB = 0;
        Guid? lastA = null;
        Guid? lastB = null;
        var rowsA = new List<string>();
        var rowsB = new List<string>();

        foreach (var op in ops)
        {
            done.Add(op);
            var trace = $"種 {seed}、操作の列 {string.Join(",", done)}";
            switch (op)
            {
                case Op.RecordA:
                    lastA = Guid.NewGuid();
                    await RecordOkAsync(w.AdminA, ProfileA(countA + 1), countA, lastA);
                    countA++;
                    break;
                case Op.RecordB:
                    lastB = Guid.NewGuid();
                    await RecordOkAsync(w.AdminB, ProfileB(countB + 1), countB, lastB);
                    countB++;
                    break;
                case Op.StaleA:
                    Assert.True(HttpStatusCode.Conflict == (await RecordAsync(w.AdminA, ProfileA(99), countA + 1)).StatusCode, trace);
                    break;
                case Op.StaleB:
                    Assert.True(HttpStatusCode.Conflict == (await RecordAsync(w.AdminB, ProfileB(99), countB + 1)).StatusCode, trace);
                    break;
                case Op.ResendA when lastA is { } r:
                    Assert.True(HttpStatusCode.OK == (await RecordAsync(w.AdminA, ProfileA(countA), countA - 1, r)).StatusCode, trace);
                    break;
                case Op.ResendB when lastB is { } r:
                    Assert.True(HttpStatusCode.OK == (await RecordAsync(w.AdminB, ProfileB(countB), countB - 1, r)).StatusCode, trace);
                    break;
                case Op.PhysicianA:
                    Assert.True(HttpStatusCode.Forbidden == (await RecordAsync(w.Physician, ProfileA(countA + 1), countA)).StatusCode, trace);
                    break;
                case Op.ClerkA:
                    Assert.True(HttpStatusCode.Forbidden == (await RecordAsync(w.Clerk, ProfileA(countA + 1), countA)).StatusCode, trace);
                    break;
            }

            await AssertInvariantsAsync(w, countA, countB, rowsA, rowsB, trace);
        }

        Assert.True(countA > 0 && countB > 0, $"種 {seed} の列で A・B の両方が記録していない：{string.Join(",", ops)}");
    }

    private async Task AssertInvariantsAsync(World w, int countA, int countB, List<string> rowsA, List<string> rowsB, string trace)
    {
        // (1) 読み
        await AssertReadAsync(w.AdminA, countA, ProfileA, "架空乙", trace + "、A の読み");
        await AssertReadAsync(w.AdminB, countB, ProfileB, "架空甲", trace + "、B の読み");

        // (2) 追記だけ：前に読んだ行は同じまま先頭に残り、行の数は記録した数
        var nowA = await VersionRowsAsync(w.A);
        var nowB = await VersionRowsAsync(w.B);
        Assert.True(nowA.Count == countA && nowA.Take(rowsA.Count).SequenceEqual(rowsA), $"{trace}：A の版の行が書き換わったか数が違う");
        Assert.True(nowB.Count == countB && nowB.Take(rowsB.Count).SequenceEqual(rowsB), $"{trace}：B の版の行が書き換わったか数が違う");
        rowsA.Clear();
        rowsA.AddRange(nowA);
        rowsB.Clear();
        rowsB.AddRange(nowB);
        Assert.True(countA == await CountAdminAsync($"SELECT coalesce(max(version), 0) FROM {Table} WHERE tenant_id = @t", ("t", w.A.Id)), $"{trace}：A の版の番号が飛んだ");

        // (3) 行単位のセキュリティ
        Assert.True(0L.Equals(await AppScalarAsync(w.A.Id, $"SELECT count(*) FROM {Table} WHERE tenant_id = @b", ("b", w.B.Id))), $"{trace}：A の文脈で B の行が見えた");
        Assert.True(0L.Equals(await AppScalarAsync(w.B.Id, $"SELECT count(*) FROM {Table} WHERE tenant_id = @a", ("a", w.A.Id))), $"{trace}：B の文脈で A の行が見えた");
    }

    private static async Task AssertReadAsync(Auth.Browser admin, int count, Func<int, Profile> profile, string otherMarker, string trace)
    {
        var response = await admin.GetAsync(ProfileApi);
        if (count == 0)
        {
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{trace}：版がないのに {(int)response.StatusCode}");
            return;
        }

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{trace}：{(int)response.StatusCode}");
        var text = StringValuesOf(await JsonOf(response));
        Assert.True(text.Contains(profile(count).Name, StringComparison.Ordinal), $"{trace}：最後に記録した版が出ない");
        Assert.False(text.Contains(otherMarker, StringComparison.Ordinal), $"{trace}：相手の医療機関の値が出た");
        if (count > 1) Assert.False(text.Contains(profile(count - 1).Name, StringComparison.Ordinal), $"{trace}：古い版が出た");
    }
}
