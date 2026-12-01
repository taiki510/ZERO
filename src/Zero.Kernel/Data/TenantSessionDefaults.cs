using Npgsql;

namespace Zero.Kernel.Data;

/// <summary>
/// 医療機関の設定（zero.tenant_id）が、接続の既定値として入っていないことを守る（docs/specs/tenant-isolation.md 3.2節、#105）。
/// 既定値が入っていると、作業の単位の外の照会や、作業の単位を通らない接続が、その医療機関の行を読めてしまう。
/// 既定値の経路は、ALTER ROLE/DATABASE … SET、接続文字列の Options、環境変数 PGOPTIONS の3つ。
/// 接続文字列の Options は登録のときに拒み（<see cref="EnsureConnectionStringIsSafe"/>）、
/// どの経路から入ったかによらず、起動時に新しい接続で値が空であることを確かめる（<see cref="HasDefaultTenantAsync"/>。
/// 呼ぶのはホストの起動時の確かめ）。
/// </summary>
public static class TenantSessionDefaults
{
    private const string SettingName = "zero.tenant_id";

    private const string CurrentSettingSql = "SELECT current_setting('zero.tenant_id', true)";

    /// <summary>
    /// 実行用の接続文字列を、使い方を限る構成（3.2節）に照らす。多重化（Multiplexing）、接続を返すときの後始末を止める設定、
    /// Options での zero.tenant_id の指定を拒む。
    /// </summary>
    public static void EnsureConnectionStringIsSafe(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);

        // 多重化は M2 では使わない（3.2節「使い方を限る構成」）。
        if (builder.Multiplexing)
        {
            throw new InvalidOperationException("ConnectionStrings:Zero で Multiplexing は使えません（docs/specs/tenant-isolation.md 3.2節）。");
        }

        // 接続をプールに返すときの後始末（DISCARD ALL）を止めると、前の利用者のセッションの設定が次の要求に残りうる。
        if (builder.NoResetOnClose)
        {
            throw new InvalidOperationException("ConnectionStrings:Zero で、接続を返すときの後始末を止める設定は使えません（docs/specs/tenant-isolation.md 3.2節）。");
        }

        // PostgreSQL の設定の名前は大文字と小文字を区別しない。Options の中では、設定の名前のハイフンは下線に読み替えられ
        // （-c zero.tenant-id=… も zero.tenant_id になる）、バックスラッシュは次の1文字をそのまま使う印になる（zero.tenant\_id）。
        // そこで、バックスラッシュを除き、ハイフンを下線に置き換えてから比べる（余分に拒むことはあっても、すり抜けない側に倒す）。
        // これは手前の守りで、本当の守りは、どの経路から入った値も新しい接続で読んで止める起動時の確かめ（HasDefaultTenantAsync）。
        if (builder.Options is { } options
            && options.Replace("\\", string.Empty, StringComparison.Ordinal).Replace('-', '_')
                .Contains(SettingName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("ConnectionStrings:Zero の Options で医療機関の設定（zero.tenant_id）を指定できません（docs/specs/tenant-isolation.md 3.2節）。");
        }
    }

    /// <summary>
    /// 開いたばかりの接続（トランザクションの外）で、医療機関の設定に値が入っているかを返す。NULL か空なら false。
    /// 値（医療機関のID）は返さない（記録に出さないため）。呼び出し側は、真なら起動を止める。
    /// </summary>
    public static async Task<bool> HasDefaultTenantAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await using var command = new NpgsqlCommand(CurrentSettingSql, connection);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string { Length: > 0 };
    }
}
