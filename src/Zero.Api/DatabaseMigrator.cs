using Npgsql;
using Zero.Modules.Access;
using Zero.Modules.Audit;
using Zero.Modules.BillingLink;
using Zero.Modules.CareSupport;
using Zero.Modules.Patients;
using Zero.Modules.Platform;
using Zero.Modules.Reception;
using Zero.Modules.Documents;
using Zero.Modules.Orders;
using Zero.Modules.Records;
using Zero.Modules.Tenancy;

namespace Zero.Api;

internal static class DatabaseMigrator
{
    /// <summary>移行で作るモジュールのスキーマ。モジュールを追加したら、ここと <see cref="MigrateAllAsync"/> に足す。</summary>
    private static readonly string[] ModuleSchemas = [PlatformModule.Schema, AuditModule.Schema, TenancyModule.Schema, AccessModule.Schema, PatientsModule.Schema, ReceptionModule.Schema, RecordsModule.Schema, OrdersModule.Schema, DocumentsModule.Schema, BillingLinkModule.Schema, CareSupportModule.Schema];

    /// <summary>
    /// 全モジュールのDBスキーマを最新にする。移行用の接続（ConnectionStrings:ZeroMigration、zero_owner）で動く（ADR-0013）。
    /// 接続した利用者が zero_owner でない、または既にあるモジュールのスキーマの所有者が zero_owner でないなら、移行せずに止める。
    /// </summary>
    public static async Task MigrateAllAsync(IConfiguration configuration, CancellationToken cancellationToken = default)
    {
        var connectionString = configuration.GetConnectionString("ZeroMigration");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("移行用の接続文字列 ConnectionStrings:ZeroMigration が設定されていません（ADR-0013）。");
        }

        var empty = await EnsureRunningAsOwnerAsync(connectionString, cancellationToken);
        await PlatformModule.MigrateAsync(connectionString, cancellationToken);
        if (empty)
        {
            // 空の DB に初めて移行を当てたときだけ、始めからの環境として記録する。移行の SQL には書かない：この表ができる前の世代を戻して移行したときに、
            // 門が最初から開くため（docs/specs/db-backup-restore.md 5.2、ADR-0072）。この後で移行が止まったら、もう一度 --migrate を動かせば続きから当たる。
            // ここより前（Platform の移行と、この記録の間）で止まった DB は、記録がなく門が閉じるので、作り直す。
            await EnvironmentRecords.RecordInitialAsync(connectionString, cancellationToken);
        }

        await AuditModule.MigrateAsync(connectionString, cancellationToken);
        await TenancyModule.MigrateAsync(connectionString, cancellationToken);
        await AccessModule.MigrateAsync(connectionString, cancellationToken);
        await PatientsModule.MigrateAsync(connectionString, cancellationToken);
        await ReceptionModule.MigrateAsync(connectionString, cancellationToken);
        await RecordsModule.MigrateAsync(connectionString, cancellationToken);
        await OrdersModule.MigrateAsync(connectionString, cancellationToken);
        await DocumentsModule.MigrateAsync(connectionString, cancellationToken);
        await BillingLinkModule.MigrateAsync(connectionString, cancellationToken);
        await CareSupportModule.MigrateAsync(connectionString, cancellationToken);
    }

    /// <returns>モジュールのスキーマが1つもない（何も入っていない）DB なら true。</returns>
    private static async Task<bool> EnsureRunningAsOwnerAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using (var whoAmI = new NpgsqlCommand("SELECT current_user", connection))
        {
            var user = (string?)await whoAmI.ExecuteScalarAsync(cancellationToken);
            if (user != DatabaseRoleGuard.Owner)
            {
                throw new InvalidOperationException($"移行は {DatabaseRoleGuard.Owner} で動かします。接続した利用者は {user} です（ADR-0013）。");
            }
        }

        await using var owners = new NpgsqlCommand(
            "SELECT n.nspname, r.rolname FROM pg_namespace n JOIN pg_roles r ON r.oid = n.nspowner WHERE n.nspname = ANY (@schemas)", connection);
        owners.Parameters.AddWithValue("schemas", ModuleSchemas);
        await using var reader = await owners.ExecuteReaderAsync(cancellationToken);
        var empty = true;
        while (await reader.ReadAsync(cancellationToken))
        {
            empty = false;
            if (reader.GetString(1) != DatabaseRoleGuard.Owner)
            {
                throw new InvalidOperationException(
                    $"スキーマ {reader.GetString(0)} の所有者が {reader.GetString(1)} です。移行せずに止めます。" +
                    "開発用DBなら、ボリュームを作り直してください（docker compose -f deploy/compose.yaml down -v の後に起動し直し、--bootstrap-db から行う）。");
            }
        }

        return empty;
    }
}
