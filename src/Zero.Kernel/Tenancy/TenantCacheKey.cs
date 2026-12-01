namespace Zero.Kernel.Tenancy;

/// <summary>
/// 医療機関で分けるデータをアプリの中で覚えるときのキー（docs/specs/tenant-isolation.md 4.4節）。
/// キーに必ずいまの医療機関を含め、DBを通らない経路で医療機関が混ざるのを防ぐ。医療機関は引数で受け取らない。
/// </summary>
public static class TenantCacheKey
{
    /// <summary>いまの医療機関を含めたキー。未設定なら <see cref="InvalidOperationException"/>。</summary>
    public static string For(ITenantContext tenantContext, string key)
    {
        ArgumentNullException.ThrowIfNull(tenantContext);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return $"tenant:{tenantContext.Required.Value:N}:{key}";
    }
}
