using System.Globalization;
using Zero.Modules.Access;
using Zero.Modules.Tenancy;

namespace Zero.Api;

/// <summary>
/// 運用者の手順 <c>--allow-self-approval &lt;医療機関コード&gt; --reason &lt;理由&gt;</c>：管理者が1人だけの医療機関で、申請した人が自分で承認することを認める
/// （docs/specs/staff-administration.md 4.4・12節）。変える前に、対象の管理者と最後に止めた人を出し、医療機関コードを打ち直させる：
/// 頼んできた管理者自身が、もう1人を止めた直後だと気づけるようにするため。断る理由・案内・結果は、どれも <c>output</c> に出す。
/// </summary>
internal static class SelfApprovalCommand
{
    public const string Name = "--allow-self-approval";

    private const string Usage = Name + " <医療機関コード> --reason <理由>";

    public static async Task<int> RunAsync(string ownerConnectionString, string[] args, TextReader input, TextWriter output, CancellationToken cancellationToken)
    {
        // 知らない引数を黙って読み飛ばさない（二人の承認を外す操作なので、形が違えば何もしない）。
        var index = Array.IndexOf(args, Name);
        if (args.Length != index + 4 || args[index + 2] != "--reason")
        {
            throw new ArgumentException($"引数の形が違います：{Usage}");
        }

        var reason = SelfApprovalOperator.RequireReason(args[index + 3]);
        var code = TenantCode.Parse(args[index + 1]);
        var tenant = await TenancyModule.FindTenantAsync(ownerConnectionString, code, cancellationToken)
                     ?? throw new InvalidOperationException("その医療機関コードの医療機関は見つかりません。");

        var state = await SelfApprovalOperator.ReadAsync(ownerConnectionString, tenant.Id, cancellationToken);
        if (state.SelfApproval)
        {
            await output.WriteLineAsync("この医療機関では、申請した人が自分で承認することを、すでに認めています。何も変えていません。");
            return 0;
        }

        await output.WriteLineAsync($"医療機関 {code.Value} の、無効でない管理者（停止中・ログインできない人も含む）：");
        foreach (var admin in state.CountedAdmins)
        {
            await output.WriteLineAsync(Describe(admin));
        }

        if (!state.CanAllow)
        {
            await output.WriteLineAsync(state.CountedAdmins.Count == 1
                ? "この人は今ログインできない（停止中か、パスワード・2つ目の要素がそろっていないか、仮のパスワードの期限が切れている）ため、認めても承認できる人がいません。先に、この人を使える状態に戻してください。何も変えていません。"
                : "無効でない管理者が1人だけのときにしか認められません。ほかの管理者が止められた・2つ目の要素を外された経緯（上の「最後の変更」）を、頼んできた人とは別の方法で確かめてください。"
                  + "戻らない人は、先に無効にしてください。何も変えていません。");
            return 1;
        }

        await output.WriteLineAsync("認めると、この管理者は、職員の職種（管理者の職種を含む）を、ほかの人の承認なしに変えられるようになります。");
        await output.WriteLineAsync($"理由：{reason}");
        await output.WriteLineAsync("本人と確かめたうえで、認めてよければ、医療機関コードをもう一度入力してください：");
        var typed = await input.ReadLineAsync(cancellationToken);
        if (!string.Equals(typed?.Trim(), code.Value, StringComparison.Ordinal))
        {
            await output.WriteLineAsync("入力が医療機関コードと違います。何も変えていません。");
            return 1;
        }

        var receipt = await SelfApprovalOperator.AllowAsync(ownerConnectionString, tenant.Id, reason, state.CountedAdmins[0], cancellationToken);
        await output.WriteLineAsync("申請した人が自分で承認することを認めました。管理者が2人以上になったら、管理者の画面か API でやめてください（自動では戻りません）。");
        await output.WriteLineAsync(
            $"監査の記録：連鎖 audit の番号 {receipt.AuditChainSequence.ToString(CultureInfo.InvariantCulture)}、日時 {Time(receipt.AuditOccurredAt)}。"
            + "実行した人・端末と一緒に運用の記録に書いてください（staff-administration.md 12節）。");
        return 0;
    }

    private static string Describe(SelfApprovalOperator.CountedAdmin admin)
    {
        var usage = admin.UsageStatus == "suspended" ? "利用停止" : "有効";
        var lines = $"- {admin.LoginId}（{admin.DisplayName}）、職種 {string.Join("・", admin.Roles)}、{usage}、{(admin.Usable ? "使える" : "今はログインできない")}";
        lines += admin.LastUsageChange is { } change
            ? $"\n    最後の利用状態の変更：{Time(change.ChangedAt)} に {change.ChangedBy ?? "運用者"} が {change.StatusAfter} にした（理由：{change.Reason}）"
            : "\n    最後の利用状態の変更：なし";
        lines += admin.LastSecondFactorRemoval is { } removal
            ? $"\n    最後の2つ目の要素の解除：{Time(removal.At)} に {removal.RemovedBy ?? "不明"} が外した"
            : "\n    最後の2つ目の要素の解除：なし";
        return lines;
    }

    private static string Time(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
