using System.Net;
using Zero.Api.Tests.Authorization;

namespace Zero.Api.Tests.Orders;

/// <summary>
/// 目安の読みの guideRecordedByMe（docs/specs/next-visit-guide.md 7.1。PR #999 の画面の確認の M5）。画面が、409 next-visit-guide-changed の知らせで
/// 「ほかの職員が変えました」と「あなたが先に変えています」を分けるのに使う（UI-6-7）。開発担当が実装と一緒に書いた。
/// </summary>
public sealed class Issue539GuideRecordedByMeTests : Issue539NextVisitTestBase
{
    [Fact]
    [Trait("Req", "REQ-512-1")]
    public async Task UI6_7_guide_recorded_by_me_is_true_only_for_the_staff_who_recorded_the_current_version_including_a_removal()
    {
        var (s, _) = await NvAsync();
        var p = await PatientAsync(s, 0);
        var e = await EncounterAtAsync(s, p, 0);
        var (other, _) = await RoleAsync(s, Role.Physician, 41);

        async Task<(bool First, bool Other, bool Clerk)> MineAsync() => (
            (bool)(await ReadGuideOkAsync(s.Physician, e, p))["guideRecordedByMe"]!,
            (bool)(await ReadGuideOkAsync(other, e, p))["guideRecordedByMe"]!,
            (bool)(await ReadGuideOkAsync(s.Clerk, e, p))["guideRecordedByMe"]!);

        Assert.Equal((false, false, false), await MineAsync()); // まだ目安がない

        await SetGuideOkAsync(s.Physician, e, p, "weeks", intervalCount: 4);
        Assert.Equal((true, false, false), await MineAsync());

        // 別の医師が変えたら、前の版を記録した医師のものではなくなる
        Assert.Equal(HttpStatusCode.OK, (await PutGuideAsync(other, e, GuideBody(p, 1, "weeks", intervalCount: 6))).StatusCode);
        Assert.Equal((false, true, false), await MineAsync());

        // 取り除きの版も、取り除いた医師で決まる
        Assert.Equal(HttpStatusCode.OK, (await RemoveGuideAsync(s.Physician, e, p, 2, "withdrawn")).StatusCode);
        Assert.Equal((true, false, false), await MineAsync());
    }
}
