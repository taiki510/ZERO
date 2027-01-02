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

    /// <summary>設定で選んだ部品が模擬の相手か（起動時の確かめ <see cref="BillingLinkModule.EnsureAdapterTraits(IServiceProvider, bool)"/> に渡す。#1636）。</summary>
    internal static bool IsMock(IConfiguration configuration) => string.Equals(configuration[AdapterKey], Mock, StringComparison.Ordinal);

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

        var developmentCodes = environment.IsDevelopment() || environment.IsEnvironment(DevelopmentCredentialGuard.LocalComposeEnvironment);
        services.AddSingleton(_ =>
        {
            var mock = new MockReceiptSystem();
            if (developmentCodes)
            {
                // 開発の環境（scripts/dev-app.sh）：模擬の相手は、知らない医師・診療科の送信を拒む（#428）。開発の初期データ（--seed-dev-data）は
                // 別のプロセスで、アプリの起動の後に対応表を入れるので、その対応表と同じ符号を、どの医療機関でも知るものとして入れる。
                // 試験（Testing）では入れない（試験の工場が医療機関ごとに入れる）。HTTP の口は通らない。
                var control = new MockReceiptSystemControl(mock);
                control.KnowForEveryTenant(DevelopmentSeed.BillingPhysicianCodes(), DevelopmentSeed.BillingDepartmentCodes());

                // 持ち主が receipt_system の流れを開発の環境で見るため、どの医療機関でも、ある日に初めて触れられたときに RS0001・RS0002 の受付を置く
                // （billing-link-m3.md 6.6。初期データの命令は別のプロセスなので、模擬の記憶に受付を足せない）。
                control.PlaceForEveryTenant(DevelopmentSeed.ReceiptSideVisits());

                // 会計の結果の照会（billing-link-m3.md 14.7。#542）を開発の環境で見るため、照会のときに、伝票のない受付の会計を架空の金額で確定させる
                // （レセコンで会計を確定した場面を模す）。試験（Testing）では入れない（試験は SettleVisit で伝票を置く）。
                control.SettleOnInquiryForEveryTenant();

                // ZERO から送った受付の患者は、模擬の患者の台帳に識別情報がない。開発の環境・通し試験（CASE-01 の P1）で照会が伝票を見つけるよう、
                // 架空の患者の識別情報を台帳に置く（レセコンでの患者登録を模す。billing-link-m3.md 14.7）。
                // 患者の照会と照らし（#1636）を画面で見るための、通る・違う・性別を比べられない の3人も同じ台帳に置き、いない番号には「いない」と答える。
                control.RegisterPatientsForEveryTenant(DevelopmentSeed.ReceiptRegisteredPatients());
                control.AnswerNotFoundForEveryTenant([DevelopmentSeed.ReceiptMissingPatient()]);
            }

            return mock;
        });
        services.AddSingleton<IReceiptSystemAdapter>(sp => sp.GetRequiredService<MockReceiptSystem>());
        return services;
    }
}
