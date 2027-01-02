namespace Zero.Modules.Tenancy;

/// <summary>
/// 今の環境では門を開けられない・管理者を戻せないので、先に <c>--begin-recovery</c> が要る（docs/specs/db-backup-restore.md 5.3・6.2）。
/// 運用者のコマンドは、この文を標準出力に出す（次にすることが分かるように）。文に医療機関の名前・利用者・患者の情報を入れない。
/// </summary>
public sealed class RecoveryRequiredException : InvalidOperationException
{
    public const string Command = "--begin-recovery";

    public RecoveryRequiredException()
        : base("この DB には、今の環境で作ったことを示す記録がありません（写しから戻した DB か、写しを流し込んだ DB です）。先に " + Command + " を動かしてください。何も変えていません。")
    {
    }

    public RecoveryRequiredException(string message)
        : base(message)
    {
    }

    public RecoveryRequiredException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
