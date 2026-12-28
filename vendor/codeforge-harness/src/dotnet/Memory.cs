using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kortexio.CodeForge.Harness;

public static class Memory
{
    public static string LessonsPath(string workspace) => Path.Combine(Paths.ProjectMemoryDir(workspace), "lessons.json");

    public static JsonObject LoadLessons(string workspace)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(LessonsPath(workspace))) as JsonObject
                   ?? new JsonObject { ["version"] = 1, ["lessons"] = new JsonArray() };
        }
        catch
        {
            return new JsonObject { ["version"] = 1, ["workspace"] = workspace, ["lessons"] = new JsonArray() };
        }
    }

    public static void RecordLesson(string workspace, string id, string title, string pattern, string advice, string evidence)
    {
        var data = LoadLessons(workspace);
        var lessons = data["lessons"] as JsonArray ?? new JsonArray();
        JsonObject? found = null;
        foreach (var node in lessons)
        {
            if (node is JsonObject row && row["id"]?.GetValue<string>() == id) found = row;
        }
        if (found != null)
        {
            found["hits"] = (found["hits"]?.GetValue<int>() ?? 0) + 1;
            found["lastSeen"] = DateTime.UtcNow.ToString("o");
        }
        else
        {
            lessons.Add(new JsonObject
            {
                ["id"] = id,
                ["kind"] = "shell",
                ["title"] = title,
                ["pattern"] = pattern,
                ["advice"] = advice,
                ["hits"] = 1,
                ["lastSeen"] = DateTime.UtcNow.ToString("o"),
                ["evidence"] = new JsonArray { evidence },
            });
        }
        data["lessons"] = lessons;
        Directory.CreateDirectory(Paths.ProjectMemoryDir(workspace));
        File.WriteAllText(LessonsPath(workspace), data.ToJsonString());
    }

    public static string LessonsPrompt(string workspace)
    {
        var lessons = LoadLessons(workspace)["lessons"] as JsonArray;
        if (lessons is null || lessons.Count == 0) return "";
        var lines = new List<string> { "## LESSONS" };
        foreach (var node in lessons.Take(12))
        {
            if (node is JsonObject row)
            {
                lines.Add($"- {row["title"]}: {row["advice"]}");
            }
        }
        return string.Join("\n", lines);
    }

    public static void WriteStatus(string workspace, JsonObject entry)
    {
        var dir = Paths.ProjectMemoryDir(workspace);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "status.json");
        var current = new JsonObject
        {
            ["updatedAt"] = DateTime.UtcNow.ToString("o"),
            ["source"] = entry["source"]?.GetValue<string>() ?? "model",
            ["objective"] = entry["objective"]?.GetValue<string>() ?? "",
            ["stoppedAt"] = entry["stoppedAt"]?.GetValue<string>() ?? "",
            ["next"] = entry["next"]?.GetValue<string>() ?? "",
            ["blockers"] = entry["blockers"]?.GetValue<string>() ?? "",
            ["files"] = entry["files"]?.DeepClone() ?? new JsonArray(),
            ["outcome"] = entry["outcome"]?.GetValue<string>() ?? "done",
            ["sessionId"] = entry["sessionId"]?.GetValue<string>(),
        };
        var history = new JsonArray();
        if (File.Exists(path))
        {
            try
            {
                var prev = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                if (prev?["current"] != null) history.Add(prev["current"]!.DeepClone());
            }
            catch { /* first write */ }
        }
        var body = new JsonObject
        {
            ["version"] = 2,
            ["current"] = current,
            ["history"] = history,
            ["digest"] = current["stoppedAt"]?.GetValue<string>() ?? "",
        };
        File.WriteAllText(path, body.ToJsonString());
        File.WriteAllText(Path.Combine(dir, "status.md"), $"# Status\n\n{current["objective"]}\n");
    }

    public static string StatusPrompt(string workspace)
    {
        var path = Path.Combine(Paths.ProjectMemoryDir(workspace), "status.json");
        if (!File.Exists(path)) return "## PROJECT STATUS\nNo status file yet (.CodeForge/memory/status.json).";
        try
        {
            var data = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            var current = data?["current"] as JsonObject ?? data;
            return $"## PROJECT STATUS\nObjective: {current?["objective"]}\nStopped at: {current?["stoppedAt"]}\nNext: {current?["next"]}";
        }
        catch
        {
            return "## PROJECT STATUS\nstatus.json could not be read.";
        }
    }

    public static void WikiWrite(string sessionId, string pageId, string title, string content)
    {
        var folder = Paths.SessionWikiDir(sessionId);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, $"{pageId}.md"), $"# {title}\n\n{content}\n");
    }

    public static string WikiRead(string sessionId, string pageId)
    {
        var path = Path.Combine(Paths.SessionWikiDir(sessionId), $"{pageId}.md");
        return File.Exists(path) ? File.ReadAllText(path) : $"NotRun: wiki page not found: {pageId}";
    }

    public static string ProjectWikiDir(string workspace) => Path.Combine(workspace, ".CodeForge", "wiki");

    public static void ProjectWikiWrite(string workspace, string pageId, string title, string content)
    {
        var folder = ProjectWikiDir(workspace);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, $"{pageId}.md"), $"# {title}\n\n{content}\n");
    }

    public static string? ProjectWikiRead(string workspace, string pageId)
    {
        var path = Path.Combine(ProjectWikiDir(workspace), $"{pageId}.md");
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    public static List<string> ProjectWikiList(string workspace)
    {
        var folder = ProjectWikiDir(workspace);
        if (!Directory.Exists(folder)) return [];
        return Directory.GetFiles(folder, "*.md").Select(Path.GetFileNameWithoutExtension).Where(n => n != "facts").OrderBy(n => n).ToList()!;
    }

    public static List<(string Id, string Text)> ProjectWikiSearch(string workspace, string query, int limit = 8)
    {
        var hits = new List<(string, string)>();
        var folder = ProjectWikiDir(workspace);
        var needle = query.Trim().ToLowerInvariant();
        if (!Directory.Exists(folder) || needle.Length == 0) return hits;
        foreach (var path in Directory.GetFiles(folder, "*.md").OrderBy(p => p))
        {
            var text = File.ReadAllText(path);
            var id = Path.GetFileNameWithoutExtension(path);
            if (text.ToLowerInvariant().Contains(needle) || id.ToLowerInvariant().Contains(needle))
            {
                hits.Add((id, text.Length > 300 ? text[..300] : text));
            }
            if (hits.Count >= limit) break;
        }
        return hits;
    }

    public static string ProjectWikiAddFact(string workspace, string key, string value, string? reason)
    {
        var folder = ProjectWikiDir(workspace);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "facts.json");
        var facts = new JsonArray();
        if (File.Exists(path))
        {
            try { facts = JsonNode.Parse(File.ReadAllText(path)) as JsonArray ?? []; }
            catch { facts = []; }
        }
        var next = new JsonArray();
        foreach (var node in facts)
        {
            if (node is JsonObject row && row["key"]?.GetValue<string>() != key) next.Add(row.DeepClone());
        }
        var id = $"fact-{next.Count + 1}";
        next.Add(new JsonObject { ["id"] = id, ["key"] = key, ["value"] = value, ["reason"] = reason ?? "" });
        File.WriteAllText(path, next.ToJsonString());
        return id;
    }

    public static JsonArray ProjectWikiFacts(string workspace)
    {
        var path = Path.Combine(ProjectWikiDir(workspace), "facts.json");
        if (!File.Exists(path)) return [];
        try { return JsonNode.Parse(File.ReadAllText(path)) as JsonArray ?? []; }
        catch { return []; }
    }
}
