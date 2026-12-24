using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Zero.Api.Tests.TenantExport;

public abstract partial class Issue609PatientBackgroundExportTestBase
{
    // 一時の道具（コミットしない）：書き出しを DB から作り、30.4 の規則を試験の側で当てて、細工が狙いの符号だけに当たるかを見る
    protected static async Task FabricateAsync(TestDatabase db, Guid tenant, string folder)
    {
        foreach (var file in Files)
        {
            var rows = (await TextsAsync(db, $"SELECT (to_jsonb(r) - 'tenant_id')::text FROM {TableOf(file)} r WHERE tenant_id = @t", ("t", tenant))).Select(t =>
            {
                var o = new JsonObject();
                foreach (var (k, v) in JsonNode.Parse(t)!.AsObject()) o[Regex.Replace(k, "_([a-z])", m => m.Groups[1].Value.ToUpperInvariant())] = v?.DeepClone();
                return o;
            });
            var bytes = new UTF8Encoding(false).GetBytes(string.Concat(Sort(file, rows).Select(r => r.ToJsonString(LineOptions) + "\n")));
            await File.WriteAllBytesAsync(Path.Combine(folder, file), bytes, Ct);
            RewriteManifest(folder, m => m["files"]!.AsArray().Add(new JsonObject
            {
                ["path"] = file, ["itemType"] = TableOf(file), ["count"] = bytes.Count(b => b == 10), ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            }));
        }
    }

    private static string? S(JsonNode? n) => n is null ? null : (string?)n;

    private static int? I(JsonNode? n) => n is null ? null : (int)n;

    protected static (int Exit, string Output) TmpCheck(string folder, string? expected, List<(string File, int Line)> allowed)
    {
        var stages = new List<(string Rule, string File, int Line)>[6];
        for (var i = 0; i < 6; i++) stages[i] = [];
        var patients = RowsOf(folder, "patients/patient.ndjson").Select(r => S(r["id"])!).ToHashSet();
        var staff = RowsOf(folder, "access/staff.ndjson").ToDictionary(r => S(r["id"])!, r => r["roles"]!.AsArray().Select(x => S(x)!).ToHashSet());
        var rows = Files.ToDictionary(f => f, f => RowsOf(folder, f).Select((r, i) => (Row: r, Line: i + 1)).ToList());
        var entries = rows[EntryFile];
        var byId = entries.GroupBy(e => S(e.Row["id"])!).ToDictionary(g => g.Key, g => g.First());
        void Add(int stage, string rule, string file, int line) => stages[stage].Add((rule, file, line));

        // (A)
        foreach (var file in Files)
            foreach (var g in rows[file].GroupBy(r => S(r.Row["id"])).Where(g => g.Count() > 1))
                foreach (var x in g) Add(0, "value.duplicate", file, x.Line);
        foreach (var g in entries.GroupBy(r => S(r.Row["requestId"])).Where(g => g.Count() > 1))
            foreach (var x in g) Add(0, "value.duplicate", EntryFile, x.Line);
        foreach (var e in entries) if (!patients.Contains(S(e.Row["patientId"])!)) Add(0, "reference.missing", EntryFile, e.Line);
        foreach (var file in Files.Skip(1))
            foreach (var r in rows[file])
            {
                if (file == LedgerFile && !patients.Contains(S(r.Row["patientId"])!)) Add(0, "reference.missing", file, r.Line);
                if (S(r.Row["entryId"]) is not { } id) continue;
                if (!byId.TryGetValue(id, out var e)) { Add(0, "reference.missing", file, r.Line); continue; }
                if (S(e.Row["patientId"]) != S(r.Row["patientId"])) Add(0, "reference.patient_mismatch", file, r.Line);
                if (S(e.Row["section"]) != S(r.Row["section"])) Add(0, "patients.background_section_mismatch", file, r.Line);
            }

        // (B)
        string[] allergy = ["created/active/none", "corrected/active/active", "retracted/retracted/active"];
        string[] history = [.. allergy, "reconfirmed/active/active"];
        string[] outside = [.. history, "discontinued/discontinued/active", "corrected/discontinued/discontinued", "retracted/retracted/discontinued"];
        var meta = Common609.Concat(["endedPeriod"]).ToHashSet();
        var versions = Files.Skip(1).Take(3).SelectMany(f => rows[f].Select(r => (File: f, r.Row, r.Line))).GroupBy(v => S(v.Row["entryId"])!).ToDictionary(g => g.Key, g => g.OrderBy(v => I(v.Row["version"])).ToList());
        foreach (var e in entries) if (!versions.ContainsKey(S(e.Row["id"])!)) Add(1, "patients.background_without_versions", EntryFile, e.Line);
        foreach (var chain in versions.Values)
            for (var i = 0; i < chain.Count; i++)
            {
                var (file, row, line) = chain[i];
                var prev = i == 0 ? null : chain[i - 1].Row;
                if (I(row["version"]) != i + 1 || I(row["prevVersion"]) != I(prev?["version"]) || S(row["prevStatus"]) != S(prev?["status"])) Add(1, "patients.background_version_sequence_broken", file, line);
                var move = $"{S(row["changeKind"])}/{S(row["status"])}/{S(row["prevStatus"]) ?? "none"}";
                if (!(file == AllergyFile ? allergy : file == HistoryFile ? history : outside).Contains(move)) Add(1, "patients.background_version_transition_invalid", file, line);
                if (prev is null) continue;
                var changed = row.Where(p => !meta.Contains(p.Key)).Any(p => p.Value?.ToJsonString() != prev[p.Key]?.ToJsonString());
                if (S(row["changeKind"]) != "corrected" && changed) Add(1, "patients.background_carried_content_changed", file, line);
                if (S(row["changeKind"]) != "discontinued" && S(row["endedPeriod"]) != S(prev["endedPeriod"])) Add(1, "patients.background_carried_content_changed", file, line);
            }

        // (C)
        foreach (var g in rows[LedgerFile].GroupBy(r => (S(r.Row["patientId"]), S(r.Row["section"]))))
        {
            JsonObject? prev = null;
            var n = 0;
            foreach (var (row, line) in g.OrderBy(r => I(r.Row["stateVersion"])))
            {
                n++;
                if (I(row["stateVersion"]) != n || I(row["prevStateVersion"]) != I(prev?["stateVersion"]) || S(row["prevEventKind"]) != S(prev?["eventKind"]) || I(row["activeEntriesBefore"]) != I(prev?["activeEntriesAfter"]))
                    Add(2, "patients.background_state_sequence_broken", LedgerFile, line);
                var (kind, b, a, section) = (S(row["eventKind"])!, I(row["activeEntriesBefore"]) ?? 0, I(row["activeEntriesAfter"])!.Value, S(row["section"])!);
                var none = kind.StartsWith("none", StringComparison.Ordinal);
                var ok = kind switch
                {
                    "entry_created" => a == b + 1,
                    "entry_retracted" => a == b - 1,
                    "entry_discontinued" => a == b - 1 && section == Outside,
                    "discontinued_entry_retracted" => a == b && section == Outside,
                    "none_confirmed" => a == 0 && b == 0,
                    "none_reconfirmed" => a == 0 && !IsAllergy(section) && S(row["prevEventKind"]) is "none_confirmed" or "none_reconfirmed" && !IsAllergy(section),
                    _ => false,
                };
                if (!ok || none != (row["entryId"] is null) || (row["source"] is not null) != (kind == "none_confirmed")) Add(2, "patients.background_state_event_invalid", LedgerFile, line);
                prev = row;
            }
        }

        // (D)
        var events = rows[LedgerFile].Where(r => r.Row["entryId"] is not null).GroupBy(r => S(r.Row["entryId"])!).ToDictionary(g => g.Key, g => g.Select(x => x.Row).ToList());
        foreach (var e in entries)
        {
            var id = S(e.Row["id"])!;
            if (!versions.TryGetValue(id, out var chain)) continue;
            var mine = events.GetValueOrDefault(id) ?? [];
            var ended = chain.Select(v => v.Row).FirstOrDefault(v => S(v["changeKind"]) == "discontinued");
            var gone = chain.Select(v => v.Row).FirstOrDefault(v => S(v["changeKind"]) == "retracted");
            List<JsonObject> Of(string kind) => [.. mine.Where(m => S(m["eventKind"]) == kind)];
            bool Same(JsonObject x, JsonObject y) => S(x["recordedBy"]) == S(y["recordedBy"]) && S(x["recordedAt"]) == S(y["recordedAt"]);
            var ok = Of("entry_created").Count == 1 && Of("entry_discontinued").Count == (ended is null ? 0 : 1)
                && Of("entry_retracted").Count == (S(gone?["prevStatus"]) == "active" ? 1 : 0) && Of("discontinued_entry_retracted").Count == (S(gone?["prevStatus"]) == "discontinued" ? 1 : 0);
            if (ok)
            {
                var c = Of("entry_created")[0];
                ok = Same(c, chain[0].Row) && S(e.Row["createdBy"]) == S(c["recordedBy"]) && S(e.Row["createdAt"]) == S(c["recordedAt"]);
                var x = Of("entry_discontinued").SingleOrDefault();
                var y = Of("entry_retracted").Concat(Of("discontinued_entry_retracted")).SingleOrDefault();
                if (x is not null) ok &= Same(x, ended!) && I(x["stateVersion"]) > I(c["stateVersion"]);
                if (y is not null) ok &= Same(y, gone!) && I(y["stateVersion"]) > I((x ?? c)["stateVersion"]);
            }

            if (!ok) Add(3, "patients.background_ledger_mismatch", EntryFile, e.Line);
        }

        // (E)
        var texts = new Dictionary<string, (int Max, bool Required)>
        {
            ["cause"] = (200, true), ["conditionName"] = (200, true), ["drugName"] = (200, true), ["symptom"] = (1000, false), ["note"] = (1000, false), ["dosage"] = (500, false),
            ["prescriberName"] = (200, false), ["period"] = (100, false), ["endedPeriod"] = (100, false),
        };
        string[] sources = ["self_report", "family_report", "medication_notebook", "referral_letter", "online_eligibility", "other"];
        foreach (var file in Files.Skip(1))
            foreach (var (row, line) in rows[file])
            {
                var bad = false;
                foreach (var (k, v) in row)
                {
                    var t = v is JsonValue j && j.TryGetValue<string>(out var str) ? str : null;
                    if (texts.TryGetValue(k, out var rule)) bad |= t is null ? rule.Required : !Stored(t, rule.Max, false);
                    if (k is "codeSystem" or "code" or "causeCode" or "causeCodeSystem") bad |= v is not null;
                    if (k == "source" && t is not null) bad |= !sources.Contains(t) || (file == LedgerFile && IsAllergy(S(row["section"])!) && t == "online_eligibility");
                    if (k == "retractionReason") bad |= (t is not null) != (S(row["status"]) == "retracted") || (t is not null && !Stored(t, 500, true));
                    if (k == "prescriberKind") bad |= t is not ("institution" or "otc_supplement") || (t == "institution") != (row["prescriberName"] is not null);
                    if (k == "endedPeriod") bad |= t is not null && S(row["status"]) == "active";
                }

                if (bad) Add(4, "value.invalid", file, line);
            }

        // (F)
        foreach (var file in Files)
            foreach (var (row, line) in rows[file])
            {
                var by = S(row[file == EntryFile ? "createdBy" : "recordedBy"])!;
                if (!staff.TryGetValue(by, out var roles)) Add(5, "reference.missing", file, line);
                else if (!roles.Contains("physician") && !roles.Contains("nurse") && !(S(row["section"]) == Food && roles.Contains("dietitian"))) Add(5, "role.not_held_at_time", file, line);
            }

        var hits = stages.Select((s, i) => (Stage: i, Hits: s)).Where(s => s.Hits.Count > 0).ToList();
        if (hits.Count == 0) return (0, "");
        if (expected is not null)
        {
            var first = hits[0].Hits;
            if (first.Any(h => h.Rule != expected)) return (1, "曖昧な符号：" + string.Join(",", first.Select(h => h.Rule).Distinct()));
            if (allowed.Count > 0 && first.Any(h => !allowed.Contains((h.File, h.Line)))) return (1, "許していない行：" + string.Join(",", first.Select(h => $"{h.File}:{h.Line.ToString(CultureInfo.InvariantCulture)}")));
            // 別の段の符号は、段の順（A〜F）を守らない実装で先に出うるので、別に数える
            var later = hits.Skip(1).SelectMany(h => h.Hits.Select(x => x.Rule)).Distinct().Where(r => r != expected).ToList();
            if (later.Count > 0) File.AppendAllText(Path.Combine(Path.GetTempPath(), "tmp609-later.txt"), $"{expected} の後に {string.Join(",", later)}\n");
        }

        var f0 = hits[0].Hits[0];
        return (1, $"取り込みを拒みました：{f0.File} の {f0.Line} 行目 の項目 x が規則 {f0.Rule} に反しています。");
    }

    private static readonly string[] Common609 =
        ["id", "patientId", "entryId", "section", "version", "changeKind", "status", "prevVersion", "prevStatus", "retractionReason", "recordedAt", "recordedBy"];

    private static bool Stored(string t, int max, bool newline)
    {
        if (t.Length == 0 || t.Trim(' ', '\u3000', '\n', '\r') != t) return false;
        var runes = t.EnumerateRunes().ToList();
        return runes.Count <= max && runes.All(r => (newline && r.Value == '\n') || Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate));
    }
}
