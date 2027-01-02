using Npgsql;

namespace Zero.Api.Tests.DatabaseVersion;

// 一時的な見本（コミットしない）
internal static class ZzPrototype
{
    public static readonly string Mode = Environment.GetEnvironmentVariable("PROTO_1679") ?? "";

    public static async Task<string?> CheckAsync(string connectionString, List<AppliedMigration> known)
    {
        if (Mode == "off") return null;
        var problems = new List<string>();
        await using var c = new NpgsqlConnection(connectionString);
        await c.OpenAsync();
        async Task<List<string>> Read(string sql)
        {
            await using var command = new NpgsqlCommand(sql, c);
            await using var r = await command.ExecuteReaderAsync();
            var list = new List<string>();
            while (await r.ReadAsync()) list.Add(r.GetString(0));
            return list;
        }

        var schemas = await Read("SELECT n.nspname::text FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relname = '__ef_migrations_history'");
        foreach (var module in known.GroupBy(k => k.Schema))
        {
            if (!schemas.Contains(module.Key)) { if (Mode != "skip-absent") problems.Add($"{module.Key} の履歴がない"); continue; }
            List<string> applied;
            try { applied = await Read($"SELECT migration_id FROM {module.Key}.__ef_migrations_history ORDER BY 1"); }
            catch (PostgresException) { if (Mode != "skip-absent") problems.Add($"{module.Key} の履歴が読めない"); continue; }
            var mine = module.Select(m => m.Id).ToList();
            if (Mode == "last-only") { if (applied.LastOrDefault() != mine[^1]) problems.Add($"{module.Key} {applied.LastOrDefault()} {mine[^1]}"); continue; }
            problems.AddRange(mine.Except(applied).Select(m => $"{module.Key}：足りない {m}"));
            if (Mode != "missing-only") problems.AddRange(applied.Except(mine).Select(m => $"{module.Key}：知らない {m}"));
        }

        if (Mode != "own-list") problems.AddRange(schemas.Except(known.Select(k => k.Schema)).Select(s => $"知らないスキーマ {s}"));
        if (Mode == "first-name") problems = [.. problems.Take(1)];
        return problems.Count == 0 ? null : string.Join(" / ", problems);
    }
}
