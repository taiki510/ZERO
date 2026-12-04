using Zero.Modules.BillingLink;
using Zero.ReceiptSystem.Mock;

namespace Zero.Api;

/// <summary>
/// 会計連携の部品の登録（docs/specs/visit-flow.md 7.4、billing-link.md 10.5）。設定 BillingLink:Adapter で選ぶ。M2.5 は mock（模擬の相手）だけ。
/// mock は環境が Development・Testing・LocalCompose のときだけ許し、それ以外では起動を止める（実在の患者の会計が、どこにも届かないまま「受理」と
/// 出ることを防ぐ）。設定がなければ起動を止める。アプリを組み立てる前（開発用DBの資格情報の確かめより前）に止まる。
/// </summary>
internal static class ReceiptSystemAdapterRegistration
{
    internal const string AdapterKey = "BillingLink:Adapter";
    internal const string Mock = "mock";

    private static readonly string[] MockEnvironments = ["Development", "Testing", "LocalCompose"];

    public static IServiceCollection AddReceiptSystemAdapter(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var adapter = configuration[AdapterKey];
        if (string.IsNullOrWhiteSpace(adapter))
        {
            throw new InvalidOperationException($"{AdapterKey} が設定されていません。会計連携の部品を選んでください（M2.5 は {Mock} だけ。visit-flow.md 7.4）。");
        }

        if (!string.Equals(adapter, Mock, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{AdapterKey} に使えない部品が設定されています（M2.5 は {Mock} だけ。visit-flow.md 7.4）。");
        }

        if (!MockEnvironments.Any(environment.IsEnvironment))
        {
            throw new InvalidOperationException(
                $"{AdapterKey}={Mock}（模擬の会計連携。BillingLink）は Development・Testing・LocalCompose の環境でだけ使えます（実在の患者の会計が届かないまま受理と出ることを防ぐ。visit-flow.md 7.4）。");
        }

        services.AddSingleton<MockReceiptSystem>();
        services.AddSingleton<IReceiptSystemAdapter>(sp => sp.GetRequiredService<MockReceiptSystem>());
        return services;
    }
}
