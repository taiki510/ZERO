using Npgsql;
using Zero.Kernel.Identifiers;

namespace Zero.Kernel.Data;

/// <summary>
/// 運用者のコマンドが、所有者の接続の1つのトランザクションの中で、扱う医療機関を順に切り替える（docs/specs/db-backup-restore.md 5.2、#1643）。
/// 「全部の医療機関のセッションを、環境の記録と同じトランザクションで終える」「医療機関の行と、作った場所の行を一緒に書く」ためのもの。
/// 行単位のセキュリティは所有者にも効く（FORCE）ので、1つの医療機関ずつ設定して書く。
/// <para>
/// 要求の処理では使わない（<see cref="Tenancy.ITenantContext"/> は一度だけ設定できる）。誤って実行用の接続で呼ばれても切り替えないよう、
/// 接続した利用者が所有者（zero_owner）でなければ <see cref="InvalidOperationException"/> にする。
/// </para>
/// </summary>
public static class OwnerTenantSwitch
{
    private const string Sql = "SELECT current_user = 'zero_owner' AND set_config('zero.tenant_id', @tenant, true) IS NOT NULL";

    /// <summary>このトランザクションで扱う医療機関を <paramref name="tenant"/> にする（トランザクション限り）。</summary>
    public static async Task UseAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, TenantId tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        GuidIdentifier.RequireNotEmpty(tenant.Value, nameof(TenantId));
        await using var command = new NpgsqlCommand(Sql, connection, transaction);
        command.Parameters.AddWithValue("tenant", tenant.Value.ToString());
        if (await command.ExecuteScalarAsync(cancellationToken) is not true)
        {
            throw new InvalidOperationException("医療機関の切り替えは、所有者の接続で動く運用者のコマンドだけが使えます。");
        }
    }
}
