using System.Text.Json.Nodes;

namespace Kortexio.CodeForge.Harness;

public static class ToolSurface
{
    public static readonly string[] AskAllowed =
    [
        "list", "read", "search", "search_history", "retrieve", "diagnostics", "symbols",
        "references", "definition", "git_status", "git_diff", "git_log", "git_blame", "open",
        "wiki_read", "wiki_search", "wiki_facts", "web_search", "web_fetch", "skill",
        "update_status", "todo_write", "create_goal", "update_goal", "rename_chat",
    ];

    public static readonly string[] ExploreAllowed =
    [
        "read", "list", "search", "search_history", "retrieve", "diagnostics", "symbols",
        "references", "definition", "open", "skill", "update_status", "git_status", "git_diff",
        "git_log", "web_search", "web_fetch", "create_goal", "update_goal", "rename_chat",
    ];

    public static readonly string[] PlanAllowed =
    [
        "list", "read", "search", "search_history", "retrieve", "diagnostics", "symbols",
        "references", "definition", "git_status", "git_diff", "git_log", "git_blame", "open",
        "wiki_read", "wiki_search", "wiki_write", "wiki_fact", "wiki_facts", "update_status",
        "skill", "web_search", "web_fetch", "todo_write", "create_goal", "update_goal",
        "rename_chat", "write", "edit", "apply_patch",
    ];

    public static readonly string[] Core =
    [
        "read", "edit", "write", "delete", "apply_patch", "list", "search", "search_history",
        "retrieve", "shell", "await_shell", "dotnet", "set_verify_command", "diagnostics",
        "todo_write", "submit_and_exit", "delegate_task", "think", "update_status", "skill",
        "create_goal", "update_goal", "rename_chat", "canvas_write",
    ];

    public static readonly Dictionary<string, string[]> Groups = new(StringComparer.Ordinal)
    {
        ["web"] = ["web_search", "web_fetch", "web_download"],
        ["browser"] =
        [
            "browser_navigate", "browser_snapshot", "browser_click", "browser_type",
            "browser_screenshot", "browser_hover", "browser_key", "browser_mouse", "browser_tabs",
        ],
        ["computer"] =
        [
            "computer_screenshot", "computer_click", "computer_type", "computer_key",
            "computer_scroll", "computer_move", "computer_drag", "computer_hotkey",
            "computer_ocr", "computer_find_image",
        ],
        ["system"] = ["process", "system_monitor", "clipboard"],
        ["interaction"] = ["notify_user", "ask_user"],
        ["windows_admin"] = ["registry", "service", "scheduled_task", "package", "windows_account", "run_elevated"],
        ["git"] =
        [
            "git_status", "git_diff", "git_log", "git_blame", "git_conflicts", "git_commit_msg",
            "git_add", "git_commit", "git_push", "gh_pr_create",
        ],
        ["wiki"] = ["wiki_read", "wiki_search", "wiki_write", "wiki_fact", "wiki_facts"],
        ["media"] = ["generate_image", "canvas_write", "voice_status"],
        ["notebook"] = ["edit_notebook"],
        ["navigation"] = ["symbols", "references", "definition"],
        ["files"] = ["delete", "rename", "open"],
    };

    public static readonly string[] ChatToolGroups =
        ["web", "browser", "computer", "system", "interaction", "git", "wiki", "media"];

    public static List<string> CatalogNames()
    {
        var path = Path.Combine(Paths.ContractDir(), "agent-tools.json");
        var arr = JsonNode.Parse(File.ReadAllText(path)) as JsonArray ?? [];
        var names = new List<string>();
        foreach (var row in arr)
        {
            var name = row?["function"]?["name"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(name)) names.Add(name);
        }
        return names;
    }

    public static List<string> AgentToolGroups(IEnumerable<string>? configured, bool agentBuild)
    {
        var groups = (configured ?? []).Select(g => g.Trim()).Where(g => g.Length > 0).Distinct().ToList();
        if (!agentBuild) return groups;
        if (groups.Count == 0) return ["browser", "web"];
        return groups;
    }

    public static List<string> ReadPrefToolGroups()
    {
        var path = Paths.PrefsFile();
        if (!File.Exists(path)) return [];
        try
        {
            var data = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            var arr = data?["codeforge.ai.toolGroups"] as JsonArray ?? data?["toolGroups"] as JsonArray;
            if (arr is null) return [];
            return arr.Select(n => n?.GetValue<string>()?.Trim() ?? "").Where(s => s.Length > 0).ToList();
        }
        catch
        {
            return [];
        }
    }

    public static bool IncludeHistorySearch(string? workspace)
    {
        try { return StateDb.CountSessions(workspace) > 1; }
        catch { return false; }
    }

    public static string MutationSurface(bool weak, string model, bool runAgent)
    {
        var id = (model ?? "").ToLowerInvariant();
        if (id.Contains("gpt-") && !id.Contains("oss") && !id.Contains("gpt-4")) return "patch-only";
        if (runAgent && !weak) return "edit-write";
        return weak ? "edit-write" : "edit-write-patch";
    }

    public static HashSet<string> AnnouncedNames(
        string mode,
        string? workspace,
        bool weak,
        IEnumerable<string>? toolGroups,
        bool mcpAvailable,
        bool chatSession,
        string model = "")
    {
        var all = CatalogNames().ToHashSet(StringComparer.Ordinal);
        HashSet<string> names;
        if (mode == "ask")
        {
            names = AskAllowed.ToHashSet(StringComparer.Ordinal);
            if (mcpAvailable) names.Add("mcp_call");
        }
        else if (mode == "explore")
        {
            names = ExploreAllowed.ToHashSet(StringComparer.Ordinal);
            if (mcpAvailable) names.Add("mcp_call");
        }
        else if (mode == "plan")
        {
            names = PlanAllowed.ToHashSet(StringComparer.Ordinal);
            if (mcpAvailable) names.Add("mcp_call");
        }
        else
        {
            var configured = toolGroups?.ToList() ?? (chatSession ? ChatToolGroups.ToList() : ReadPrefToolGroups());
            var groups = AgentToolGroups(configured, agentBuild: true);
            names = Core.ToHashSet(StringComparer.Ordinal);
            foreach (var group in groups)
            {
                if (Groups.TryGetValue(group, out var extra))
                {
                    foreach (var name in extra) names.Add(name);
                }
            }
            if (mcpAvailable) names.Add("mcp_call");
        }
        names.IntersectWith(all);
        if (weak) names.Remove("delegate_task");
        var surface = MutationSurface(weak, model, runAgent: !chatSession);
        if (surface == "edit-write") names.Remove("apply_patch");
        if (surface == "patch-only")
        {
            names.Remove("edit");
            names.Remove("write");
        }
        if (names.Contains("search_history") && !IncludeHistorySearch(workspace)) names.Remove("search_history");
        return names;
    }

    public static JsonArray FilterSchemas(JsonArray tools, HashSet<string> names)
    {
        var outArr = new JsonArray();
        foreach (var node in tools)
        {
            var name = node?["function"]?["name"]?.GetValue<string>();
            if (name != null && names.Contains(name)) outArr.Add(node!.DeepClone());
        }
        return outArr;
    }
}
