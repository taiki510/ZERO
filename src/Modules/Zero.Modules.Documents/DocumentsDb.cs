using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Npgsql;
using NpgsqlTypes;
using Zero.Kernel.Data;
using Zero.Kernel.Tenancy;

namespace Zero.Modules.Documents;

/// <summary>
/// 作業の単位の接続とトランザクションで SQL を直に流す部品（Orders の OrdersDb と同じ形）。SQL の文はこのモジュールの定数だけで、値はすべて引数で渡す
/// （文字列をつないで値を入れない）。医療機関の列は <see cref="TenantId"/> から入れ、行単位のセキュリティが照らす。
/// </summary>
internal sealed class DocumentsDb(IUnitOfWork unitOfWork, ITenantContext tenant)
{
    public Guid TenantId => tenant.Required.Value;

    public Task ExecAsync([StringSyntax("sql")] string sql, CancellationToken ct, params (string Name, object? Value)[] parameters) =>
        RunAsync(sql, async (batch, token) => await batch.ExecuteNonQueryAsync(token), parameters, ct);

    public Task<List<T>> QueryAsync<T>([StringSyntax("sql")] string sql, Func<DbDataReader, T> map, CancellationToken ct, params (string Name, object? Value)[] parameters) =>
        RunAsync(sql, async (batch, token) =>
        {
            var rows = new List<T>();
            await using var reader = await batch.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                rows.Add(map(reader));
            }

            return rows;
        }, parameters, ct);

    private async Task<T> RunAsync<T>(string sql, Func<NpgsqlBatch, CancellationToken, Task<T>> run, (string Name, object? Value)[] parameters, CancellationToken ct)
    {
        await unitOfWork.BeginAsync(ct);
        await using var batch = new NpgsqlBatch((NpgsqlConnection)unitOfWork.Connection, (NpgsqlTransaction)unitOfWork.Transaction);
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.AddWithValue("t", TenantId);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.Add(Parameter(name, value));
        }

        batch.BatchCommands.Add(command);
        return await run(batch, ct);
    }

    private static NpgsqlParameter Parameter(string name, object? value) => value switch
    {
        null => new NpgsqlParameter(name, DBNull.Value),
        DateTimeOffset at => new NpgsqlParameter(name, NpgsqlDbType.TimestampTz) { Value = at.ToUniversalTime() },
        _ => new NpgsqlParameter(name, value),
    };

    /// <summary>文書の勧告ロック（文書の書き込みを1件ずつにする。documents.md 6節）。鍵の式は、所有者のトリガー（移行 InitialDocuments）と同じにする。</summary>
    public Task LockDocumentAsync(Guid document, CancellationToken ct) =>
        ExecAsync("SELECT pg_advisory_xact_lock(hashtextextended('zero.documents.document:' || @t::text || ':' || @d::text, 0))", ct, ("d", document));

    public static T? Nullable<T>(DbDataReader r, int i)
        where T : struct => r.IsDBNull(i) ? null : r.GetFieldValue<T>(i);

    public static string? Text(DbDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}
