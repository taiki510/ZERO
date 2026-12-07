namespace Zero.Modules.Access;

/// <summary>セッションの長さのうち、他のモジュールが読む値（ADR-0005）。</summary>
public static class SessionLimits
{
    /// <summary>セッションの最長の寿命（ログインからの絶対時間）。患者の画面の読み直しの印の寿命にも使う（patient-background.md 7.1節）。</summary>
    public static TimeSpan AbsoluteLifetime => AuthPolicy.AbsoluteSessionLifetime;
}
