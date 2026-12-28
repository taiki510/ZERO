using System.Text.Json;
using Zero.Kernel.Identifiers;

namespace Zero.Kernel.Settings;

/// <summary>
/// 医療機関の設定のうち、ほかのモジュールが持つ設定を保存する口（docs/specs/tenant-settings.md 3節「設定を持つモジュール」）。
/// 設定のモジュール（ADR-0014）ができるまで、Access の仮の置き場所 <c>PUT /api/settings/{key}</c> が、自分の知らないキーを
/// この口を持つモジュールに渡す（#86 で監査の設定のために足した）。設定のモジュールができたら、そちらの定義の登録に置き換える。
/// 実装は、いまの医療機関（<c>ITenantContext</c>）の値だけを、作業の単位のトランザクションの中で読み書きする。
/// </summary>
public interface ITenantSettingWriter
{
    /// <summary>
    /// このモジュールが持ち、この口で変えられるキーの全部。渡されるのはここにあるキーだけ（<see cref="TenantSettingWriterExtensions.Owns"/>）で、
    /// どれも <see cref="ITenantSettingListing.ListAsync"/> が返す（漏れると、変えても安全設定の差の一覧に出ない）。
    /// </summary>
    IReadOnlyCollection<string> Keys { get; }

    /// <summary>値を検証して保存する。認可（管理者だけ）は呼び出し側のエンドポイントが済ませている。</summary>
    Task<TenantSettingWriteResult> WriteAsync(TenantSettingWrite request, CancellationToken cancellationToken);
}

public static class TenantSettingWriterExtensions
{
    /// <summary>このモジュールが持つキーか。実装ごとに別の判定を書けないように、<see cref="ITenantSettingWriter.Keys"/> だけで決める。</summary>
    public static bool Owns(this ITenantSettingWriter writer, string key)
    {
        ArgumentNullException.ThrowIfNull(writer);
        return writer.Keys.Contains(key, StringComparer.Ordinal);
    }
}

/// <param name="Value">新しい値。既定値に戻すときは null。</param>
/// <param name="ExpectedRevision">いまの revision（食い違えば <see cref="TenantSettingWriteResult.Conflict"/>）。</param>
/// <param name="Reason">変更の理由（自由記述。設定の変更の記録にだけ残し、監査ログとアプリのログには出さない）。</param>
public sealed record TenantSettingWrite(string Key, JsonElement? Value, long ExpectedRevision, string Reason, UserId ChangedBy);

public abstract record TenantSettingWriteResult
{
    private TenantSettingWriteResult()
    {
    }

    /// <param name="Value">保存した値（既定値に戻したなら null）。</param>
    public sealed record Saved(long Revision, JsonElement? Value) : TenantSettingWriteResult;

    /// <param name="Error">利用者に見せる説明（値の中身は入れない）。</param>
    public sealed record Invalid(string Error) : TenantSettingWriteResult;

    public sealed record Conflict(long CurrentRevision) : TenantSettingWriteResult;

    /// <summary>ロックの後に読み直すと、操作した人がもう変えられる人でなかった（拒否の記録は、実装が残している）。</summary>
    public sealed record NotAllowed : TenantSettingWriteResult;
}
