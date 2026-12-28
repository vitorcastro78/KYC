using Microsoft.Data.Sqlite;

namespace Kortexio.CodeForge.Harness;

public static class StateDb
{
    private static readonly Dictionary<string, SqliteConnection> Pool = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Gate = new();

    public static void Close()
    {
        lock (Gate)
        {
            foreach (var conn in Pool.Values) conn.Dispose();
            Pool.Clear();
        }
    }

    public static SqliteConnection Get()
    {
        Paths.EnsureHomeLayout();
        var file = Paths.StateDbFile();
        lock (Gate)
        {
            if (Pool.TryGetValue(file, out var existing)) return existing;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var conn = new SqliteConnection($"Data Source={file}");
            conn.Open();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";
                cmd.ExecuteNonQuery();
            }
            int version;
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA user_version;";
                version = Convert.ToInt32(cmd.ExecuteScalar());
            }
            if (version < 9)
            {
                var sql = File.ReadAllText(Path.Combine(Paths.ContractDir(), "state-db.sql"));
                try
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = sql;
                    cmd.ExecuteNonQuery();
                }
                catch (SqliteException ex) when (ex.Message.Contains("fts5", StringComparison.OrdinalIgnoreCase) ||
                                                 ex.Message.Contains("no such module", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("NotRun: SQLite FTS5 is required for state.db", ex);
                }
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA user_version=9;";
                    cmd.ExecuteNonQuery();
                }
            }
            using (var probe = conn.CreateCommand())
            {
                probe.CommandText = "SELECT 1 FROM sessions_fts LIMIT 1;";
                probe.ExecuteScalar();
            }
            Pool[file] = conn;
            return conn;
        }
    }

    public static List<Dictionary<string, string>> SearchSessions(string query, string? workspace = null, int limit = 8)
    {
        var hits = new List<Dictionary<string, string>>();
        var match = string.Join(" ", query.Replace("\"", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (string.IsNullOrWhiteSpace(match)) return hits;
        var conn = Get();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT s.id, s.title, s.updated_at, s.workspace
            FROM sessions_fts
            JOIN sessions s ON s.id = sessions_fts.session_id
            WHERE sessions_fts MATCH $q
            ORDER BY s.updated_at DESC
            LIMIT $limit
            """;
        cmd.Parameters.AddWithValue("$q", match);
        cmd.Parameters.AddWithValue("$limit", Math.Max(limit * 4, limit));
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var ws = reader["workspace"] as string;
            if (!string.IsNullOrEmpty(workspace) && !string.IsNullOrEmpty(ws) &&
                !string.Equals(Path.GetFullPath(ws), Path.GetFullPath(workspace), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            hits.Add(new Dictionary<string, string>
            {
                ["sessionId"] = reader["id"]?.ToString() ?? "",
                ["title"] = reader["title"]?.ToString() ?? "",
                ["updatedAt"] = reader["updated_at"]?.ToString() ?? "",
            });
            if (hits.Count >= limit) break;
        }
        return hits;
    }

    public static int CountSessions(string? workspace = null)
    {
        var conn = Get();
        using var cmd = conn.CreateCommand();
        if (string.IsNullOrEmpty(workspace))
        {
            cmd.CommandText = "SELECT count(*) FROM sessions";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
        cmd.CommandText = "SELECT workspace FROM sessions";
        using var reader = cmd.ExecuteReader();
        var n = 0;
        var target = Path.GetFullPath(workspace);
        while (reader.Read())
        {
            var ws = reader["workspace"] as string;
            if (!string.IsNullOrEmpty(ws) &&
                string.Equals(Path.GetFullPath(ws), target, StringComparison.OrdinalIgnoreCase))
            {
                n++;
            }
        }
        return n;
    }
}
