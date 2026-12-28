using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Kortexio.CodeForge.Harness;

public sealed class SessionStore
{
    public JsonObject Create(string task, string? model, string? server, string mode, string? workspace, string? sessionId = null)
    {
        var id = sessionId ?? Guid.NewGuid().ToString();
        var now = DateTime.UtcNow.ToString("o");
        var session = new JsonObject
        {
            ["id"] = id,
            ["title"] = task.Length > 80 ? task[..80] : (string.IsNullOrWhiteSpace(task) ? "chat" : task),
            ["task"] = task,
            ["state"] = "running",
            ["model"] = model,
            ["serverName"] = server,
            ["mode"] = mode,
            ["workspaceFolder"] = workspace,
            ["createdAt"] = now,
            ["updatedAt"] = now,
            ["messages"] = new JsonArray(),
            ["goal"] = null,
        };
        Write(session);
        Directory.CreateDirectory(Paths.SessionWikiDir(id));
        return session;
    }

    public JsonObject Ensure(string sessionId, string task, string? model, string? server, string mode, string? workspace)
    {
        return Get(sessionId) ?? Create(task, model, server, mode, workspace, sessionId);
    }

    public JsonObject? Get(string sessionId)
    {
        var conn = StateDb.Get();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM sessions WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", sessionId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        var session = new JsonObject
        {
            ["id"] = reader["id"]?.ToString(),
            ["title"] = reader["title"]?.ToString(),
            ["task"] = reader["task"]?.ToString(),
            ["state"] = reader["state"]?.ToString(),
            ["model"] = reader["model"] as string,
            ["serverName"] = reader["server"] as string,
            ["mode"] = reader["chat_mode"] as string ?? "agent",
            ["workspaceFolder"] = reader["workspace"] as string,
            ["createdAt"] = reader["created_at"]?.ToString(),
            ["updatedAt"] = reader["updated_at"]?.ToString(),
        };
        var goalText = reader["goal_text"] as string;
        if (!string.IsNullOrEmpty(goalText))
        {
            session["goal"] = new JsonObject
            {
                ["text"] = goalText,
                ["status"] = reader["goal_status"] as string ?? "open",
            };
        }
        reader.Close();
        var messages = new JsonArray();
        using var msg = conn.CreateCommand();
        msg.CommandText = "SELECT * FROM messages WHERE session_id = $id ORDER BY idx";
        msg.Parameters.AddWithValue("$id", sessionId);
        using var mr = msg.ExecuteReader();
        while (mr.Read())
        {
            messages.Add(new JsonObject
            {
                ["role"] = mr["role"]?.ToString(),
                ["content"] = mr["content"]?.ToString(),
                ["timestamp"] = mr["ts"]?.ToString(),
                ["llmContent"] = mr["llm_content"] as string,
            });
        }
        session["messages"] = messages;
        return session;
    }

    public void AppendMessage(string sessionId, string role, string content, string? llmContent = null)
    {
        var session = Get(sessionId) ?? throw new InvalidOperationException($"NotRun: session not found: {sessionId}");
        var messages = session["messages"] as JsonArray ?? new JsonArray();
        messages.Add(new JsonObject
        {
            ["role"] = role,
            ["content"] = content,
            ["timestamp"] = DateTime.UtcNow.ToString("o"),
            ["llmContent"] = llmContent,
        });
        session["messages"] = messages;
        session["updatedAt"] = DateTime.UtcNow.ToString("o");
        Write(session);
    }

    public void UpdateMode(string sessionId, string mode)
    {
        var session = Get(sessionId);
        if (session is null) return;
        session["mode"] = mode;
        session["updatedAt"] = DateTime.UtcNow.ToString("o");
        Write(session);
    }

    public void Rename(string sessionId, string title)
    {
        var session = Get(sessionId);
        if (session is null) return;
        session["title"] = title;
        session["updatedAt"] = DateTime.UtcNow.ToString("o");
        Write(session);
    }

    public void SetGoal(string sessionId, string text)
    {
        var session = Get(sessionId);
        if (session is null) return;
        session["goal"] = new JsonObject { ["text"] = text, ["status"] = "open" };
        session["updatedAt"] = DateTime.UtcNow.ToString("o");
        Write(session);
    }

    public void CompleteGoal(string sessionId)
    {
        var session = Get(sessionId);
        if (session?["goal"] is not JsonObject goal) return;
        goal["status"] = "done";
        session["updatedAt"] = DateTime.UtcNow.ToString("o");
        Write(session);
    }

    public void UpdateState(string sessionId, string state)
    {
        var session = Get(sessionId);
        if (session is null) return;
        session["state"] = state;
        session["updatedAt"] = DateTime.UtcNow.ToString("o");
        Write(session);
    }

    private static void Write(JsonObject session)
    {
        var conn = StateDb.Get();
        using var tx = conn.BeginTransaction();
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO sessions (id, workspace, title, task, state, model, server, created_at, updated_at, goal_text, goal_status, chat_mode)
                VALUES ($id, $workspace, $title, $task, $state, $model, $server, $created, $updated, $goal, $goalStatus, $mode)
                ON CONFLICT(id) DO UPDATE SET
                  workspace=excluded.workspace, title=excluded.title, task=excluded.task, state=excluded.state,
                  model=excluded.model, server=excluded.server, updated_at=excluded.updated_at,
                  goal_text=excluded.goal_text, goal_status=excluded.goal_status, chat_mode=excluded.chat_mode
                """;
            cmd.Parameters.AddWithValue("$id", session["id"]!.GetValue<string>());
            cmd.Parameters.AddWithValue("$workspace", (object?)session["workspaceFolder"]?.GetValue<string>() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$title", session["title"]!.GetValue<string>());
            cmd.Parameters.AddWithValue("$task", session["task"]!.GetValue<string>());
            cmd.Parameters.AddWithValue("$state", session["state"]!.GetValue<string>());
            cmd.Parameters.AddWithValue("$model", (object?)session["model"]?.GetValue<string>() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$server", (object?)session["serverName"]?.GetValue<string>() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$created", session["createdAt"]!.GetValue<string>());
            cmd.Parameters.AddWithValue("$updated", session["updatedAt"]!.GetValue<string>());
            var goal = session["goal"] as JsonObject;
            cmd.Parameters.AddWithValue("$goal", (object?)goal?["text"]?.GetValue<string>() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$goalStatus", (object?)goal?["status"]?.GetValue<string>() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$mode", session["mode"]?.GetValue<string>() ?? "agent");
            cmd.ExecuteNonQuery();
        }
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM messages WHERE session_id = $id";
            del.Parameters.AddWithValue("$id", session["id"]!.GetValue<string>());
            del.ExecuteNonQuery();
        }
        var messages = session["messages"] as JsonArray ?? new JsonArray();
        var body = new List<string>();
        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i] as JsonObject ?? new JsonObject();
            body.Add(message["content"]?.GetValue<string>() ?? "");
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText =
                "INSERT INTO messages (session_id, idx, role, content, ts, llm_content) VALUES ($sid, $idx, $role, $content, $ts, $llm)";
            ins.Parameters.AddWithValue("$sid", session["id"]!.GetValue<string>());
            ins.Parameters.AddWithValue("$idx", i);
            ins.Parameters.AddWithValue("$role", message["role"]?.GetValue<string>() ?? "user");
            ins.Parameters.AddWithValue("$content", message["content"]?.GetValue<string>() ?? "");
            ins.Parameters.AddWithValue("$ts", message["timestamp"]?.GetValue<string>() ?? DateTime.UtcNow.ToString("o"));
            ins.Parameters.AddWithValue("$llm", (object?)message["llmContent"]?.GetValue<string>() ?? DBNull.Value);
            ins.ExecuteNonQuery();
        }
        using (var delFts = conn.CreateCommand())
        {
            delFts.Transaction = tx;
            delFts.CommandText = "DELETE FROM sessions_fts WHERE session_id = $id";
            delFts.Parameters.AddWithValue("$id", session["id"]!.GetValue<string>());
            delFts.ExecuteNonQuery();
        }
        using (var fts = conn.CreateCommand())
        {
            fts.Transaction = tx;
            fts.CommandText = "INSERT INTO sessions_fts (session_id, title, task, tldr, body) VALUES ($id, $title, $task, '', $body)";
            fts.Parameters.AddWithValue("$id", session["id"]!.GetValue<string>());
            fts.Parameters.AddWithValue("$title", session["title"]!.GetValue<string>());
            fts.Parameters.AddWithValue("$task", session["task"]!.GetValue<string>());
            fts.Parameters.AddWithValue("$body", string.Join("\n", body));
            fts.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
