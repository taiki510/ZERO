using Zero.Api.Tests.TenantIsolation;
using Zero.Kernel.Identifiers;
using Zero.Kernel.Tenancy;
using Zero.Modules.Tenancy;

namespace Zero.Api.Tests.Kernel;

/// <summary>いまの医療機関（docs/specs/tenant-isolation.md 3.1節の2、m2-modules.md 4節）と、Kernel・Tenancy の小さな部品。</summary>
public sealed class TenantContextTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TenantId A = new(IsolationDb.TenantA);
    private static readonly TenantId B = new(IsolationDb.TenantB);

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public void NFR015_2_required_throws_while_the_tenant_is_unset()
    {
        var context = new TenantContext();

        Assert.Null(context.Current);
        Assert.Throws<InvalidOperationException>(() => context.Required);
    }

    [Fact]
    [Trait("Req", "NFR-015-3")]
    public async Task NFR015_3_setting_the_empty_tenant_id_is_rejected()
    {
        var context = new TenantContext();

        await Assert.ThrowsAsync<ArgumentException>(() => context.SetAsync(default, Ct));
        Assert.Null(context.Current);
    }

    [Fact]
    [Trait("Req", "REQ-703-5")]
    public async Task REQ703_5_the_tenant_can_be_set_only_once_per_request_and_never_switched()
    {
        var context = new TenantContext();
        await context.SetAsync(A, Ct);

        Assert.Equal(A, context.Required);
        await Assert.ThrowsAsync<InvalidOperationException>(() => context.SetAsync(B, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => context.SetAsync(A, Ct));
        Assert.Equal(A, context.Current);
    }

    [Fact]
    [Trait("Req", "NFR-015-2")]
    public async Task NFR015_2_cache_keys_include_the_current_tenant_and_require_it()
    {
        var unset = new TenantContext();
        Assert.Throws<InvalidOperationException>(() => TenantCacheKey.For(unset, "settings"));

        var a = new TenantContext();
        await a.SetAsync(A, Ct);
        var b = new TenantContext();
        await b.SetAsync(B, Ct);
        Assert.NotEqual(TenantCacheKey.For(a, "settings"), TenantCacheKey.For(b, "settings"));
    }

    [Theory]
    [InlineData("kakuu-01", "kakuu-01")]
    [InlineData(" KAKUU-01 ", "kakuu-01")]
    [InlineData("abc", "abc")]
    [Trait("Req", "NFR-015-3")]
    public void NFR015_3_tenant_codes_in_the_allowed_format_are_accepted_and_lowercased(string input, string expected)
    {
        Assert.True(TenantCode.TryParse(input, out var code));
        Assert.Equal(expected, code.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("-abc")]
    [InlineData("kakuu_01")]
    [InlineData("架空医療機関")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456")]
    [Trait("Req", "NFR-015-3")]
    public void NFR015_3_tenant_codes_outside_the_format_are_rejected(string? input)
    {
        Assert.False(TenantCode.TryParse(input, out _));
    }
}
