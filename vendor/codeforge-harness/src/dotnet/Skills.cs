using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Kortexio.CodeForge.Harness;

public static class Skills
{
    private static List<SkillDoc>? _cache;
    private static string _cacheKey = "";

    public sealed class SkillDoc
    {
        public string Id { get; init; } = "";
        public string Title { get; init; } = "";
        public string Description { get; init; } = "";
        public string Body { get; init; } = "";
        public bool Enabled { get; init; } = true;
        public string Path { get; init; } = "";
    }

    public static List<SkillDoc> Reload(string? workspace = null)
    {
        var rows = new List<SkillDoc>();
        LoadDir(Paths.SkillsDir(), "global", rows);
        foreach (var home in new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Paths.HomeRoot(), Paths.CatalogHome() })
        {
            LoadDir(System.IO.Path.Combine(home, "skills"), "global", rows);
        }
        if (!string.IsNullOrWhiteSpace(workspace))
        {
            LoadDir(System.IO.Path.Combine(workspace, ".CodeForge", "skills"), "workspace", rows);
            LoadDir(System.IO.Path.Combine(workspace, ".opencode", "skills"), "workspace", rows);
        }
        _cache = rows;
        _cacheKey = $"{Paths.HomeRoot()}|{workspace ?? ""}";
        return rows;
    }

    public static List<SkillDoc> List(string? workspace = null)
    {
        if (_cache is null || _cacheKey != $"{Paths.HomeRoot()}|{workspace ?? ""}") Reload(workspace);
        return (_cache ?? []).Where(s => s.Enabled).ToList();
    }

    public static string FormatCatalog(string? workspace = null, int maxChars = 8000)
    {
        var rows = List(workspace);
        if (rows.Count == 0) return "(no skills registered)";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = new List<string>();
        foreach (var row in rows)
        {
            if (!seen.Add(row.Title)) continue;
            var desc = string.IsNullOrWhiteSpace(row.Description) ? "" : $" — {row.Description}";
            lines.Add($"- {row.Id}: {row.Title}{desc}");
        }
        var text = string.Join("\n", lines);
        return text.Length <= maxChars ? text : text[..(maxChars - 1)] + "…";
    }

    public static SkillDoc? Resolve(string name, string? workspace = null)
    {
        var query = name.Trim();
        if (query.Length == 0) return null;
        return List(workspace).FirstOrDefault(s =>
            s.Title.Equals(query, StringComparison.OrdinalIgnoreCase) ||
            s.Id.Equals(query, StringComparison.OrdinalIgnoreCase) ||
            s.Id.EndsWith(":" + query, StringComparison.OrdinalIgnoreCase));
    }

    public static string ToolDescription(string? workspace = null) =>
        string.Join("\n", new[]
        {
            "Load a playbook/skill by id or title when you need domain conventions or a workflow.",
            "Available skills:",
            FormatCatalog(workspace),
        });

    public static JsonArray ApplyCatalog(JsonArray tools, string? workspace = null)
    {
        Reload(workspace);
        var next = new JsonArray();
        foreach (var node in tools)
        {
            if (node is not JsonObject tool)
            {
                next.Add(node?.DeepClone());
                continue;
            }
            var clone = tool.DeepClone() as JsonObject ?? new JsonObject();
            if (clone["function"] is JsonObject fn && fn["name"]?.GetValue<string>() == "skill")
            {
                fn["description"] = ToolDescription(workspace);
            }
            next.Add(clone);
        }
        return next;
    }

    public static string RunTool(JsonObject args, string? workspace = null)
    {
        var name = args["name"]?.GetValue<string>() ?? args["id"]?.GetValue<string>() ?? "";
        var catalog = FormatCatalog(workspace);
        if (string.IsNullOrWhiteSpace(name)) return $"Error: skill name required. Catalog:\n{catalog}";
        var resolved = Resolve(name, workspace);
        if (resolved is null) return $"Error: unknown skill \"{name}\". Catalog:\n{catalog}";
        var body = resolved.Body.Trim();
        if (body.Length > 6000) body = body[..5999] + "…";
        return $"# Skill: {resolved.Title}\n\n{body}";
    }

    private static void LoadDir(string folder, string scope, List<SkillDoc> rows)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var path in Directory.GetFileSystemEntries(folder).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            if (Directory.Exists(path))
            {
                foreach (var nested in new[] { "SKILL.md", "skill.md" })
                {
                    var nestedPath = System.IO.Path.Combine(path, nested);
                    if (!File.Exists(nestedPath)) continue;
                    var row = LoadFile(nestedPath, System.IO.Path.GetFileName(path), scope);
                    if (row != null) rows.Add(row);
                    break;
                }
                continue;
            }
            var ext = System.IO.Path.GetExtension(path);
            if (!ext.Equals(".md", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".mdc", StringComparison.OrdinalIgnoreCase)) continue;
            var loaded = LoadFile(path, System.IO.Path.GetFileNameWithoutExtension(path), scope);
            if (loaded != null) rows.Add(loaded);
        }
    }

    private static SkillDoc? LoadFile(string path, string fallback, string scope)
    {
        string raw;
        try { raw = File.ReadAllText(path); }
        catch { return null; }
        var (meta, body) = ParseFrontmatter(raw);
        var title = meta.GetValueOrDefault("name") ?? meta.GetValueOrDefault("title") ?? fallback;
        var enabled = !string.Equals(meta.GetValueOrDefault("enabled"), "false", StringComparison.OrdinalIgnoreCase);
        return new SkillDoc
        {
            Id = $"{scope}:{title}",
            Title = title,
            Description = meta.GetValueOrDefault("description") ?? "",
            Body = body,
            Enabled = enabled,
            Path = path,
        };
    }

    private static (Dictionary<string, string> Meta, string Body) ParseFrontmatter(string raw)
    {
        var text = raw.TrimStart('\uFEFF');
        var match = Regex.Match(text, @"^---\r?\n([\s\S]*?)\r?\n---\r?\n?([\s\S]*)$");
        if (!match.Success) return (new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), text.Trim());
        var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in match.Groups[1].Value.Split('\n'))
        {
            var idx = line.IndexOf(':');
            if (idx <= 0) continue;
            meta[line[..idx].Trim()] = line[(idx + 1)..].Trim().Trim('\'', '"');
        }
        return (meta, match.Groups[2].Value.Trim());
    }
}
