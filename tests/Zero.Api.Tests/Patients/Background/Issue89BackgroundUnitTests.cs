using Microsoft.AspNetCore.DataProtection;
using Zero.Api.Tests.Auth;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Patients.Background;

namespace Zero.Api.Tests.Patients.Background;

/// <summary>
/// アレルギー・既往歴・他院の処方薬（#89）の DB を使わない試験（docs/specs/patient-background.md 10.1節）。実装の PR で足した
/// （受入テストの PR #404 が「型の名前と場所が設計メモにない」として残したもの）。
/// まとめの規則の期待値は、規則の実装を写さず、5.3節の表から試験の中に別に書いた。
/// </summary>
public sealed class Issue89BackgroundUnitTests
{
    private static readonly DateOnly Old = new(2026, 11, 2);
    private static readonly DateOnly New = new(2026, 12, 1);

    public static TheoryData<string, string, string> All27()
    {
        var d = new TheoryData<string, string, string>();
        string[] states = ["present", "none_confirmed", "unconfirmed"];
        foreach (var a in states)
            foreach (var b in states)
                foreach (var c in states) d.Add(a, b, c);
        return d;
    }

    /// <summary>5.3節の表（試験の側の写し）：あり → present、ありがなく未確認 → unconfirmed、すべてなし → none_confirmed。</summary>
    private static string Expected(string[] s) => s.Contains("present") ? "present" : s.Contains("unconfirmed") ? "unconfirmed" : "none_confirmed";

    [Theory]
    [Trait("Req", "REQ-205-9")]
    [Trait("Hazard", "HZ-401")]
    [MemberData(nameof(All27))]
    public void REQ205_9_summary_rule_unit_follows_the_table(string drug, string food, string other)
    {
        string[] states = [drug, food, other];
        var input = new[] { ("drug", drug, Old), ("food", food, New), ("other", other, New) }
            .Select(x => new CategoryState(x.Item1, x.Item2, x.Item2 == "none_confirmed" ? x.Item3 : null)).ToList();

        var summary = AllergySummaryRule.Summarize(input, hasHidden: false);

        Assert.Equal(Expected(states), summary.Overall);
        Assert.Equal(input.Where(c => c.State == "present").Select(c => c.Category), summary.PresentCategories);
        Assert.Equal(input.Where(c => c.State == "unconfirmed").Select(c => c.Category), summary.UnconfirmedCategories);
        // 確認日は、すべてなしのときだけ「最も古い日」（薬の日が最も古い）
        Assert.Equal(Expected(states) == "none_confirmed" ? Old : null, summary.OldestConfirmedOn);
    }

    [Theory]
    [Trait("Req", "REQ-205-13")]
    [Trait("Hazard", "HZ-401")]
    [InlineData("food")]
    [InlineData("drug,other")]
    public void REQ205_13_summary_with_hidden_categories_never_reports_whole_none(string visible)
    {
        var input = visible.Split(',').Select(c => new CategoryState(c, "none_confirmed", New)).ToList();
        var summary = AllergySummaryRule.Summarize(input, hasHidden: true);
        Assert.Equal("none_confirmed_in_visible_scope", summary.Overall);
        Assert.Equal(New, summary.OldestConfirmedOn);
    }

    // ---------- openToken（7.1節。API の試験の HZ408_refresh_… と同じ組を、DB なしで当てる） ----------

    private sealed class Tenant(Guid id) : ITenantContext
    {
        public TenantId? Current => new TenantId(id);

        public TenantId Required => new(id);

        public Task SetAsync(TenantId tenant, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class User(Guid? session, Guid staff) : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public UserId? UserId => null;

        public StaffId? StaffId => new StaffId(staff);

        public Guid? SessionId => session;
    }

    public static TheoryData<string> Mismatches() => new() { "tenant", "session", "staff", "patient", "kind", "tampered", "expired", "no-session" };

    [Theory]
    [Trait("Hazard", "HZ-408")]
    [MemberData(nameof(Mismatches))]
    public void HZ408_open_token_is_rejected_when_any_part_differs(string mismatch)
    {
        var provider = new EphemeralDataProtectionProvider();
        var clock = new FakeClock();
        var (tenant, session, staff, patient) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), PatientId.New());
        var issued = new BackgroundOpenToken(provider, new Tenant(tenant), new User(session, staff), clock).Issue(patient, BackgroundOpenToken.Allergies);

        var checker = mismatch switch
        {
            "tenant" => new BackgroundOpenToken(provider, new Tenant(Guid.NewGuid()), new User(session, staff), clock),
            "session" => new BackgroundOpenToken(provider, new Tenant(tenant), new User(Guid.NewGuid(), staff), clock),
            "staff" => new BackgroundOpenToken(provider, new Tenant(tenant), new User(session, Guid.NewGuid()), clock),
            "no-session" => new BackgroundOpenToken(provider, new Tenant(tenant), new User(null, staff), clock),
            _ => new BackgroundOpenToken(provider, new Tenant(tenant), new User(session, staff), clock),
        };
        var token = mismatch == "tampered" ? issued[..^2] + (issued.EndsWith("AA", StringComparison.Ordinal) ? "BB" : "AA") : issued;
        if (mismatch == "expired") clock.Advance(Zero.Modules.Access.SessionLimits.AbsoluteLifetime + TimeSpan.FromSeconds(1));
        var path = mismatch == "patient" ? PatientId.New() : patient;
        var kind = mismatch == "kind" ? BackgroundOpenToken.MedicalBackground : BackgroundOpenToken.Allergies;

        Assert.False(checker.IsValid(token, path, kind));
        // 同じ組で、合っている印は通る（試験の組み立ての誤りで全部落ちていないことの確かめ）
        Assert.True(new BackgroundOpenToken(provider, new Tenant(tenant), new User(session, staff), new FakeClock()).IsValid(issued, patient, BackgroundOpenToken.Allergies));
    }
}
