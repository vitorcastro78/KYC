using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Kortexio.CodeForge.Harness;

public sealed partial class ToolHost
{
    public JsonObject? Llm { get; set; }
    public bool Weak { get; set; } = true;
    public int Depth { get; set; }
    public bool HumanInLoop { get; set; }

    private static readonly Dictionary<string, BgJob> Jobs = new();
    private static int JobSeq;
    private static readonly Dictionary<string, List<JsonObject>> Todos = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private string Extra(string name, JsonObject args) => name switch
    {
        "skill" => Skills.RunTool(args, _workspace),
        "rename" => Rename(args),
        "open" => Open(args),
        "dotnet" => Dotnet(args),
        "await_shell" => AwaitShell(args),
        "search_history" => SearchHistory(args),
        "todo_write" => TodoWrite(args),
        "think" => Think(args),
        "wiki_search" => WikiSearch(args),
        "wiki_fact" => WikiFact(args),
        "wiki_facts" => WikiFacts(),
        "git_status" => Git(["status", "--short", "--branch"]),
        "git_diff" => GitDiff(args),
        "git_log" => Git(["log", $"-{Math.Min(50, Math.Max(1, args["count"]?.GetValue<int>() ?? 10))}", "--oneline", "--decorate"]),
        "git_commit_msg" => GitCommitMsg(),
        "git_blame" => GitBlame(args),
        "git_conflicts" => GitConflicts(args),
        "git_add" => GitAdd(args),
        "git_commit" => GitCommit(args),
        "git_push" => GitPush(args),
        "gh_pr_create" => GhPrCreate(args),
        "retrieve" => Retrieve(args),
        "diagnostics" => Diagnostics(args),
        "symbols" => Symbols(args),
        "references" => References(args),
        "definition" => Definition(args),
        "web_search" => WebSearch(args),
        "web_fetch" => WebFetch(args),
        "web_download" => WebDownload(args),
        "edit_notebook" => EditNotebook(args),
        "generate_image" => GenerateImage(args),
        "canvas_write" => CanvasWrite(args),
        "voice_status" => "Voice input is not available in CodeForge yet (UX pending).\nContinue with typed chat, or attach an audio transcript as text.",
        "create_goal" => CreateGoal(args),
        "update_goal" => UpdateGoal(args),
        "rename_chat" => RenameChat(args),
        "delegate_task" => DelegateTask(args),
        "mcp_call" => McpCall(args),
        "submit_and_exit" => args.ToJsonString(),
        var n when n.StartsWith("browser_") => Browser(n, args),
        var n when n.StartsWith("computer_") => ComputerTool(n, args),
        "process" => ProcessTool(args),
        "system_monitor" => SystemMonitor(),
        "clipboard" => ClipboardTool(args),
        "notify_user" => NotifyUser(args),
        "registry" => WindowsAdmin("registry", args),
        "service" => WindowsAdmin("service", args),
        "scheduled_task" => WindowsAdmin("scheduled_task", args),
        "package" => PackageTool(args),
        "windows_account" => WindowsAdmin("windows_account", args),
        "run_elevated" => RunElevated(args),
        _ => $"Not run: there is no tool named {name}.",
    };

    private string Rename(JsonObject args)
    {
        var oldPath = Resolve(args["oldPath"]?.GetValue<string>() ?? args["path"]?.GetValue<string>() ?? "");
        var newPath = Resolve(args["newPath"]?.GetValue<string>() ?? "");
        if (!File.Exists(oldPath) && !Directory.Exists(oldPath)) return $"Error: file not found: {args["oldPath"]}";
        Directory.CreateDirectory(Path.GetDirectoryName(newPath)!);
        if (File.Exists(oldPath)) File.Move(oldPath, newPath);
        else Directory.Move(oldPath, newPath);
        Writes++;
        return $"Renamed {args["oldPath"]} -> {args["newPath"]}";
    }

    private string Open(JsonObject args)
    {
        var path = Resolve(args["path"]?.GetValue<string>() ?? "");
        if (!File.Exists(path)) return $"Error: file not found: {args["path"]}";
        _readThisTurn.Add(path);
        return $"Opened {args["path"]}";
    }

    private string Dotnet(JsonObject args)
    {
        var built = BuildDotnet(args);
        if (built.StartsWith("Error:")) return built;
        return Shell(new JsonObject { ["command"] = built });
    }

    private static string BuildDotnet(JsonObject args)
    {
        var action = args["action"]?.GetValue<string>() ?? "";
        var project = args["project"]?.GetValue<string>() ?? "";
        return action switch
        {
            "new" when string.IsNullOrWhiteSpace(args["template"]?.GetValue<string>()) =>
                "Error: dotnet new needs template (e.g. classlib, xunit, console, webapi, sln).",
            "new" => string.Join(" ", new[]
            {
                "dotnet new", args["template"]!.GetValue<string>(),
                args["name"] != null ? $"-n {args["name"]}" : "",
                args["output"] != null ? $"-o {args["output"]}" : "",
                args["framework"] != null ? $"-f {args["framework"]}" : "",
            }.Where(s => s.Length > 0)),
            "sln_add" when args["solution"] is null || string.IsNullOrEmpty(project) => "Error: sln_add needs solution and project paths.",
            "sln_add" => $"dotnet sln {args["solution"]} add {project}",
            "add_reference" when string.IsNullOrEmpty(project) || args["reference"] is null => "Error: add_reference needs project and reference (.csproj paths).",
            "add_reference" => $"dotnet add {project} reference {args["reference"]}",
            "add_package" when string.IsNullOrEmpty(project) || args["package"] is null => "Error: add_package needs project and package.",
            "add_package" => $"dotnet add {project} package {args["package"]}{(args["version"] != null ? $" --version {args["version"]}" : "")}",
            "build" => $"dotnet build{(string.IsNullOrEmpty(project) ? "" : " " + project)} -nologo -v q",
            "test" => $"dotnet test{(string.IsNullOrEmpty(project) ? "" : " " + project)} -nologo -v q{(args["filter"] != null ? $" --filter {args["filter"]}" : "")}",
            _ => $"Error: Unknown dotnet action \"{action}\". Use one of: new, sln_add, add_reference, add_package, build, test.",
        };
    }

    private string AwaitShell(JsonObject args)
    {
        var id = args["id"]?.GetValue<string>() ?? "";
        if (!Jobs.TryGetValue(id, out var job)) return $"Error: unknown background job \"{id}\"";
        var timeout = Math.Min(7_140_000, Math.Max(0, args["block_until_ms"]?.GetValue<int>() ?? 30_000));
        var deadline = DateTime.UtcNow.AddMilliseconds(timeout);
        Regex? rx = null;
        if (args["pattern"] != null)
        {
            try { rx = new Regex(args["pattern"]!.GetValue<string>(), RegexOptions.Multiline); }
            catch { return $"Error: invalid pattern: {args["pattern"]}"; }
        }
        while (DateTime.UtcNow < deadline)
        {
            var output = job.Stdout + (job.Stderr.Length > 0 ? "\n" + job.Stderr : "");
            if (rx != null && rx.IsMatch(output)) return $"matched pattern\nexit {job.ExitCode?.ToString() ?? "?"}\n{output}";
            if (job.Done) return $"exit {job.ExitCode?.ToString() ?? "?"}\n{output}";
            Thread.Sleep(200);
        }
        var partial = job.Stdout + (job.Stderr.Length > 0 ? "\n" + job.Stderr : "");
        return $"still running after {timeout}ms\npartial:\n{(string.IsNullOrEmpty(partial) ? "(no output yet)" : partial)}";
    }

    private string SearchHistory(JsonObject args)
    {
        var query = args["query"]?.GetValue<string>()?.Trim() ?? "";
        if (query.Length == 0) return "Error: query is required.";
        var limit = Math.Min(20, Math.Max(1, args["limit"]?.GetValue<int>() ?? 8));
        List<Dictionary<string, string>> hits;
        try { hits = StateDb.SearchSessions(query, _workspace, limit); }
        catch (Exception ex) { return $"Error: history search failed: {ex.Message}"; }
        if (hits.Count == 0) return $"No chats matched \"{query}\".";
        return string.Join("\n\n", hits.Select(h => $"session: {h["sessionId"]}\ntitle: {h["title"]}\ndate: {h["updatedAt"]}"));
    }

    private string TodoWrite(JsonObject args)
    {
        var key = string.IsNullOrWhiteSpace(_sessionId) ? "default" : _sessionId!;
        var merge = args["merge"]?.GetValue<bool>() != false;
        var prev = merge && Todos.TryGetValue(key, out var existing) ? existing.ToDictionary(t => t["id"]!.GetValue<string>()) : new Dictionary<string, JsonObject>();
        var i = 0;
        foreach (var node in args["todos"] as JsonArray ?? [])
        {
            if (node is not JsonObject row) continue;
            var content = row["content"]?.GetValue<string>()?.Trim() ?? "";
            if (content.Length == 0) continue;
            var id = row["id"]?.GetValue<string>()?.Trim();
            if (string.IsNullOrEmpty(id)) id = $"t{++i}";
            var status = row["status"]?.GetValue<string>() ?? (prev.TryGetValue(id, out var old) ? old["status"]?.GetValue<string>() : null) ?? "pending";
            prev[id] = new JsonObject { ["id"] = id, ["content"] = content, ["status"] = status };
        }
        Todos[key] = prev.Values.ToList();
        var formatted = Todos[key].Count == 0 ? "(no todos)" : string.Join("\n", Todos[key].Select(t => $"- [{t["status"]}] {t["id"]}: {t["content"]}"));
        return $"Todos updated ({Todos[key].Count}):\n{formatted}";
    }

    private static string Think(JsonObject args)
    {
        var thought = args["thought"]?.GetValue<string>()?.Trim() ?? "";
        return thought.Length > 0
            ? $"Thought recorded ({thought.Length} chars). Continue with the next tool action."
            : "Thought recorded. Continue with the next tool action.";
    }

    private string WikiSearch(JsonObject args)
    {
        var hits = Memory.ProjectWikiSearch(_workspace, args["query"]?.GetValue<string>() ?? "");
        return hits.Count == 0 ? "No wiki matches." : string.Join("\n\n", hits.Select(h => $"## {h.Id}\n{h.Text}"));
    }

    private string WikiFact(JsonObject args)
    {
        var key = args["key"]?.GetValue<string>()?.Trim() ?? "";
        var value = args["value"]?.GetValue<string>()?.Trim() ?? "";
        if (key.Length == 0 || value.Length == 0) return "Error: key and value are required";
        var id = Memory.ProjectWikiAddFact(_workspace, key, value, args["reason"]?.GetValue<string>());
        return $"Fact recorded: {key} = {value} ({id})";
    }

    private string WikiFacts()
    {
        var facts = Memory.ProjectWikiFacts(_workspace);
        if (facts.Count == 0) return "No current facts.";
        return string.Join("\n", facts.OfType<JsonObject>().Select(f => $"- {f["key"]}: {f["value"]}"));
    }

    private string Git(string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = _workspace,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var proc = Process.Start(psi)!;
        var text = (proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd()).Trim();
        proc.WaitForExit(60_000);
        if (proc.ExitCode != 0) throw new InvalidOperationException(string.IsNullOrEmpty(text) ? $"git {string.Join(' ', args)} failed" : text);
        return string.IsNullOrEmpty(text) ? "(empty)" : text;
    }

    private string GitDiff(JsonObject args)
    {
        var path = args["path"]?.GetValue<string>();
        var stat = string.IsNullOrEmpty(path) ? Git(["diff", "--stat"]) : Git(["diff", "--stat", "--", path]);
        var full = string.IsNullOrEmpty(path) ? Git(["diff"]) : Git(["diff", "--", path]);
        var clipped = full.Length > 15000 ? full[..15000] + "\n…[truncated]" : full;
        return $"{stat}\n\n{clipped}";
    }

    private string GitCommitMsg()
    {
        var status = Git(["status", "--short", "--branch"]);
        var diff = Git(["diff", "--stat", "HEAD"]);
        return $"Suggested commit message:\n\nchore(repo): update project\n\nBased on:\n{status}\n\n{diff[..Math.Min(2000, diff.Length)]}";
    }

    private string GitBlame(JsonObject args)
    {
        var path = args["path"]?.GetValue<string>() ?? "";
        var list = new List<string> { "blame", "--line-porcelain" };
        if (args["startLine"] != null)
        {
            var start = args["startLine"]!.GetValue<int>();
            var end = args["endLine"]?.GetValue<int>() ?? start;
            list.Add("-L");
            list.Add($"{start},{end}");
        }
        list.Add("--");
        list.Add(path);
        var output = Git(list.ToArray());
        return output.Length > 12000 ? output[..12000] + "\n…[truncated]" : output;
    }

    private string GitConflicts(JsonObject args)
    {
        var status = Git(["status", "--short"]);
        var files = status.Split('\n').Where(l => l.Length >= 3 && new[] { "UU", "AA", "DD", "AU", "UA", "DU", "UD" }.Contains(l[..2])).Select(l => l[3..].Trim()).ToList();
        if (files.Count == 0) return "No merge conflicts detected.";
        var parts = new List<string> { $"Conflict files ({files.Count}):" };
        foreach (var file in files.Take(12))
        {
            var full = Path.IsPathRooted(file) ? file : Path.Combine(_workspace, file);
            parts.Add($"\n## {file}");
            parts.Add(File.Exists(full) ? File.ReadAllText(full)[..Math.Min(3000, File.ReadAllText(full).Length)] : "(missing)");
        }
        return string.Join("\n", parts);
    }

    private string GitAdd(JsonObject args)
    {
        if (args["paths"] is JsonArray paths && paths.Count > 0)
        {
            var list = new List<string> { "add", "--" };
            list.AddRange(paths.Select(p => p?.GetValue<string>() ?? ""));
            Git(list.ToArray());
            return $"Staged: {string.Join(", ", paths)}\n\n{Git(["status", "--short", "--branch"])}";
        }
        Git(["add", "-A"]);
        return $"Staged: all changes\n\n{Git(["status", "--short", "--branch"])}";
    }

    private string GitCommit(JsonObject args)
    {
        var message = args["message"]?.GetValue<string>()?.Trim() ?? "";
        if (message.Length == 0) return "Error: commit message is required";
        try
        {
            var list = new List<string> { "commit" };
            foreach (var part in message.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
            {
                list.Add("-m");
                list.Add(part);
            }
            return $"{Git(list.ToArray())}\n\n{Git(["status", "--short", "--branch"])}";
        }
        catch (Exception ex)
        {
            return $"Error: git commit failed: {ex.Message}";
        }
    }

    private string GitPush(JsonObject args)
    {
        try
        {
            var remote = args["remote"]?.GetValue<string>() ?? "origin";
            if (args["set_upstream"]?.GetValue<bool>() == true) return Git(["push", "-u", remote, args["branch"]?.GetValue<string>() ?? "HEAD"]);
            if (args["branch"] != null) return Git(["push", remote, args["branch"]!.GetValue<string>()]);
            return Git(["push"]);
        }
        catch (Exception ex)
        {
            return $"Error: git push failed: {ex.Message}";
        }
    }

    private string GhPrCreate(JsonObject args)
    {
        var title = args["title"]?.GetValue<string>()?.Trim() ?? "";
        if (title.Length == 0) return "Error: title is required";
        var psi = new ProcessStartInfo { FileName = "gh", WorkingDirectory = _workspace, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add("pr");
        psi.ArgumentList.Add("create");
        psi.ArgumentList.Add("--title");
        psi.ArgumentList.Add(title);
        psi.ArgumentList.Add("--body");
        psi.ArgumentList.Add(args["body"]?.GetValue<string>() ?? title);
        if (args["base"] != null) { psi.ArgumentList.Add("--base"); psi.ArgumentList.Add(args["base"]!.GetValue<string>()); }
        if (args["draft"]?.GetValue<bool>() == true) psi.ArgumentList.Add("--draft");
        using var proc = Process.Start(psi)!;
        var text = (proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd()).Trim();
        proc.WaitForExit(60_000);
        return proc.ExitCode == 0 ? (string.IsNullOrEmpty(text) ? "PR created" : text) : $"Error: gh pr create failed: {text}";
    }

    private string Retrieve(JsonObject args)
    {
        var query = args["query"]?.GetValue<string>() ?? args["pattern"]?.GetValue<string>() ?? "";
        if (string.IsNullOrWhiteSpace(query)) return "No snippets for \"\"";
        var terms = Regex.Matches(query, @"[A-Za-z_][\w]+").Select(m => m.Value.ToLowerInvariant()).Where(t => t.Length > 1).ToList();
        if (terms.Count == 0) terms.Add(query.ToLowerInvariant());
        var scored = new List<(int Score, string Path, int Start, int End, string Text)>();
        foreach (var file in EnumerateCode())
        {
            var lines = File.ReadAllLines(file);
            var rel = Path.GetRelativePath(_workspace, file).Replace('\\', '/');
            for (var start = 0; start < Math.Max(1, lines.Length); start += 40)
            {
                var block = lines.Skip(start).Take(40).ToArray();
                if (block.Length == 0) continue;
                var text = string.Join("\n", block);
                var blob = text.ToLowerInvariant();
                var hits = terms.Sum(t => Regex.Matches(blob, Regex.Escape(t)).Count);
                if (hits > 0) scored.Add((hits, rel, start + 1, start + block.Length, text));
            }
        }
        var k = Math.Min(12, Math.Max(1, args["k"]?.GetValue<int>() ?? 6));
        var top = scored.OrderByDescending(s => s.Score).Take(k).ToList();
        if (top.Count == 0) return $"No snippets for \"{query}\"";
        var parts = new List<string> { "### RETRIEVED" };
        foreach (var hit in top)
        {
            parts.Add($"#### {hit.Path}:{hit.Start}-{hit.End} (lexical score={hit.Score:0.000})\n```\n{hit.Text[..Math.Min(600, hit.Text.Length)]}\n```\n→ read {{ path: \"{hit.Path}\", startLine: {hit.Start}, limit: {Math.Max(1, hit.End - hit.Start + 1)} }}");
        }
        return string.Join("\n\n", parts);
    }

    private IEnumerable<string> EnumerateCode()
    {
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", "node_modules", "bin", "obj", "dist", "out", ".CodeForge" };
        foreach (var file in Directory.EnumerateFiles(_workspace, "*", SearchOption.AllDirectories))
        {
            if (file.Split(Path.DirectorySeparatorChar).Any(skip.Contains)) continue;
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is ".ts" or ".tsx" or ".js" or ".jsx" or ".cs" or ".py" or ".go" or ".rs" or ".md") yield return file;
        }
    }

    private string Diagnostics(JsonObject args)
    {
        var lines = new List<string>();
        IEnumerable<string> files = args["path"] != null
            ? [Resolve(args["path"]!.GetValue<string>())]
            : EnumerateCode().Where(f => f.EndsWith(".py", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
        foreach (var file in files)
        {
            if (!File.Exists(file)) return $"Error: file not found: {args["path"]}";
            var rel = Path.GetRelativePath(_workspace, file).Replace('\\', '/');
            var text = File.ReadAllText(file);
            if (text.Count(c => c == '{') != text.Count(c => c == '}')) lines.Add($"{rel}:1 [Error] unbalanced braces");
            if (file.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            {
                var psi = new ProcessStartInfo { FileName = "python", Arguments = $"-m py_compile \"{file}\"", RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    var err = proc.StandardError.ReadToEnd();
                    proc.WaitForExit(15_000);
                    if (proc.ExitCode != 0) lines.Add($"{rel}:1 [Error] {err.Trim()}");
                }
            }
        }
        return lines.Count == 0 ? "No diagnostics" : string.Join("\n", lines.Take(80));
    }

    private string Symbols(JsonObject args)
    {
        if (args["query"] != null) return WorkspaceSymbols(args["query"]!.GetValue<string>());
        if (args["path"] != null) return DocumentSymbols(args["path"]!.GetValue<string>());
        return "Provide path or query";
    }

    private string DocumentSymbols(string rel)
    {
        var path = Resolve(rel);
        if (!File.Exists(path)) return $"Error: file not found: {rel}";
        var rx = new Regex(@"^\s*(?:export\s+)?(?:async\s+)?(?:function|class|def|interface|enum|struct|record)\s+([A-Za-z_][\w]*)");
        var rows = new List<string>();
        var i = 0;
        foreach (var line in File.ReadAllLines(path))
        {
            i++;
            var m = rx.Match(line);
            if (m.Success) rows.Add($"symbol {m.Groups[1].Value} {rel}:{i}");
        }
        return rows.Count == 0 ? "No symbols" : string.Join("\n", rows);
    }

    private string WorkspaceSymbols(string query)
    {
        var needle = query.Trim().ToLowerInvariant();
        if (needle.Length == 0) return "Provide path or query";
        var hits = new List<string>();
        foreach (var file in EnumerateCode())
        {
            var rel = Path.GetRelativePath(_workspace, file).Replace('\\', '/');
            foreach (var line in DocumentSymbols(rel).Split('\n'))
            {
                if (line.ToLowerInvariant().Contains(needle)) hits.Add(line);
                if (hits.Count >= 40) return string.Join("\n", hits);
            }
        }
        return hits.Count == 0 ? "No symbols" : string.Join("\n", hits);
    }

    private string? IdentAt(string rel, int line, int character)
    {
        var path = Resolve(rel);
        if (!File.Exists(path)) return null;
        var lines = File.ReadAllLines(path);
        if (line < 1 || line > lines.Length) return null;
        var text = lines[line - 1];
        var col = Math.Max(0, Math.Min(text.Length, character));
        var left = col;
        while (left > 0 && (char.IsLetterOrDigit(text[left - 1]) || text[left - 1] == '_')) left--;
        var right = col;
        while (right < text.Length && (char.IsLetterOrDigit(text[right]) || text[right] == '_')) right++;
        var ident = text[left..right];
        return ident.Length == 0 ? null : ident;
    }

    private string References(JsonObject args)
    {
        var rel = args["path"]?.GetValue<string>() ?? "";
        var ident = IdentAt(rel, args["line"]?.GetValue<int>() ?? 1, args["character"]?.GetValue<int>() ?? 0);
        if (ident is null) return File.Exists(Resolve(rel)) ? "No identifier at that position" : $"Error: file not found: {rel}";
        var rx = new Regex($@"\b{Regex.Escape(ident)}\b");
        var hits = new List<string>();
        foreach (var file in EnumerateCode())
        {
            var i = 0;
            foreach (var line in File.ReadAllLines(file))
            {
                i++;
                if (!rx.IsMatch(line)) continue;
                hits.Add($"{Path.GetRelativePath(_workspace, file).Replace('\\', '/')}:{i}:{line.Trim()}");
                if (hits.Count >= 50) return string.Join("\n", hits);
            }
        }
        return hits.Count == 0 ? "No references" : string.Join("\n", hits);
    }

    private string Definition(JsonObject args)
    {
        var rel = args["path"]?.GetValue<string>() ?? "";
        var ident = IdentAt(rel, args["line"]?.GetValue<int>() ?? 1, args["character"]?.GetValue<int>() ?? 0);
        if (ident is null) return File.Exists(Resolve(rel)) ? "No identifier at that position" : $"Error: file not found: {rel}";
        var rx = new Regex($@"\b(?:function|class|def|interface|enum|struct|record|const|let|var|type)\s+{Regex.Escape(ident)}\b|\b{Regex.Escape(ident)}\s*=");
        foreach (var file in EnumerateCode())
        {
            var i = 0;
            foreach (var line in File.ReadAllLines(file))
            {
                i++;
                if (rx.IsMatch(line)) return $"{Path.GetRelativePath(_workspace, file).Replace('\\', '/')}:{i}:{line.Trim()}";
            }
        }
        return "No definition";
    }

    private static string? BlockedUrl(string raw)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return "Error: invalid URL";
        if (uri.Scheme is not ("http" or "https")) return "Error: only http and https URLs are allowed";
        var host = uri.Host.ToLowerInvariant();
        if (host == "metadata.google.internal" || host.StartsWith("169.254.")) return "Error: link-local and metadata hosts are blocked";
        return null;
    }

    private static string HttpGet(string url)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", "CodeForgeAgent/0.1");
        using var res = Http.Send(req);
        return res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
    }

    private string WebSearch(JsonObject args)
    {
        var query = args["query"]?.GetValue<string>()?.Trim() ?? "";
        if (query.Length == 0) return "Error: query is required";
        try
        {
            var html = HttpGet("https://html.duckduckgo.com/html/?q=" + Uri.EscapeDataString(query));
            var hits = new List<string>();
            foreach (Match m in Regex.Matches(html, "<a[^>]+class=\"result__a\"[^>]+href=\"([^\"]+)\"[^>]*>([\\s\\S]*?)</a>", RegexOptions.IgnoreCase))
            {
                var title = Regex.Replace(m.Groups[2].Value, "<[^>]+>", " ").Trim();
                hits.Add($"{hits.Count + 1}. {title}\n   {m.Groups[1].Value}");
                if (hits.Count >= (args["max_results"]?.GetValue<int>() ?? 8)) break;
            }
            return hits.Count == 0 ? $"No results for: {query}" : $"Web search: {query}\n\n{string.Join("\n", hits)}";
        }
        catch (Exception ex)
        {
            return $"Error: web_search failed: {ex.Message}";
        }
    }

    private string WebFetch(JsonObject args)
    {
        var url = args["url"]?.GetValue<string>() ?? "";
        var blocked = BlockedUrl(url);
        if (blocked != null) return blocked;
        try
        {
            var text = HttpGet(url);
            if (text.TrimStart().StartsWith('<')) text = Regex.Replace(text, "<[^>]+>", " ");
            var max = Math.Min(40_000, Math.Max(1000, args["max_chars"]?.GetValue<int>() ?? 40_000));
            if (text.Length > max) text = text[..max] + $"\n…[clipped {text.Length - max} chars]";
            return $"URL: {url}\n\n{text}";
        }
        catch (Exception ex)
        {
            return $"Error: web_fetch failed: {ex.Message}";
        }
    }

    private string WebDownload(JsonObject args)
    {
        var url = args["url"]?.GetValue<string>() ?? "";
        var dest = args["path"]?.GetValue<string>() ?? "";
        var blocked = BlockedUrl(url);
        if (blocked != null) return blocked;
        if (dest.Length == 0) return "Error: path is required";
        var path = Resolve(dest);
        if (File.Exists(path) && args["overwrite"]?.GetValue<bool>() != true) return $"Error: file exists: {dest} (set overwrite=true)";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            using var res = Http.Send(req);
            var bytes = res.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
            Writes++;
            return $"Downloaded {url} -> {dest} ({bytes.Length} bytes)";
        }
        catch (Exception ex)
        {
            return $"Error: web_download failed: {ex.Message}";
        }
    }

    private string EditNotebook(JsonObject args)
    {
        var rel = args["path"]?.GetValue<string>() ?? "";
        var path = Resolve(rel);
        JsonObject nb;
        try { nb = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject(); }
        catch (Exception ex)
        {
            if (args["is_new_cell"]?.GetValue<bool>() != true) return $"Error: cannot read notebook: {ex.Message}";
            nb = new JsonObject { ["nbformat"] = 4, ["nbformat_minor"] = 5, ["cells"] = new JsonArray() };
        }
        var cells = nb["cells"] as JsonArray ?? [];
        nb["cells"] = cells;
        var idx = Math.Max(0, args["cell_index"]?.GetValue<int>() ?? 0);
        var lang = (args["cell_language"]?.GetValue<string>() ?? "python").ToLowerInvariant();
        var cellType = lang is "markdown" or "md" ? "markdown" : "code";
        var source = args["new_source"]?.GetValue<string>() ?? "";
        if (!source.EndsWith('\n')) source += "\n";
        if (args["is_new_cell"]?.GetValue<bool>() == true || idx >= cells.Count)
        {
            var insertAt = Math.Min(idx, cells.Count);
            cells.Insert(insertAt, new JsonObject { ["cell_type"] = cellType, ["metadata"] = new JsonObject(), ["source"] = source });
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, nb.ToJsonString());
            Writes++;
            return $"Inserted {cellType} cell at index {insertAt} in {rel}";
        }
        var cell = cells[idx] as JsonObject ?? new JsonObject();
        cell["source"] = source;
        cells[idx] = cell;
        File.WriteAllText(path, nb.ToJsonString());
        Writes++;
        return $"Updated cell {idx} ({cell["cell_type"]}) in {rel}";
    }

    private string GenerateImage(JsonObject args)
    {
        var prompt = args["prompt"]?.GetValue<string>()?.Trim() ?? "";
        if (prompt.Length == 0) return "Error: prompt is required";
        var dir = Path.Combine(_workspace, ".CodeForge", "artifacts", "images");
        Directory.CreateDirectory(dir);
        var baseName = Regex.Replace(args["filename"]?.GetValue<string>() ?? $"img-{Environment.ProcessId}", @"[^\w.-]+", "_");
        var file = Path.Combine(dir, baseName.EndsWith(".svg") ? baseName : baseName + ".svg");
        var escaped = prompt.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        File.WriteAllText(file, $"<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1024\" height=\"1024\"><rect width=\"100%\" height=\"100%\" fill=\"#1a2332\"/><text x=\"50%\" y=\"50%\" text-anchor=\"middle\" fill=\"#e8e6e3\" font-size=\"28\">{escaped[..Math.Min(200, escaped.Length)]}</text></svg>");
        Writes++;
        var rel = Path.GetRelativePath(_workspace, file).Replace('\\', '/');
        return $"Image saved (SVG poster — configure an images API for photorealistic output): {rel}\nPrompt: {prompt[..Math.Min(200, prompt.Length)]}";
    }

    private string CanvasWrite(JsonObject args)
    {
        var id = Regex.Replace(args["id"]?.GetValue<string>() ?? "canvas", @"[^\w.-]+", "_");
        var format = args["format"]?.GetValue<string>() == "html" ? "html" : "md";
        var dir = Path.Combine(_workspace, ".CodeForge", "canvas");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"{id}.{format}");
        var title = args["title"]?.GetValue<string>() ?? "Canvas";
        var content = args["content"]?.GetValue<string>() ?? "";
        File.WriteAllText(file, format == "html" ? $"<!DOCTYPE html><html><body><h1>{title}</h1>{content}</body></html>" : $"# {title}\n\n{content}\n");
        Writes++;
        return $"Canvas written: {Path.GetRelativePath(_workspace, file).Replace('\\', '/')}";
    }

    private string CreateGoal(JsonObject args)
    {
        var text = args["text"]?.GetValue<string>()?.Trim() ?? "";
        if (text.Length == 0) return "Error: create_goal needs text.";
        if (_sessionId is null) return "Error: create_goal needs an open chat session.";
        new SessionStore().SetGoal(_sessionId, text);
        return $"Goal set: {text}";
    }

    private string UpdateGoal(JsonObject args)
    {
        if (_sessionId is null) return "Error: update_goal needs an open chat session.";
        var action = args["action"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? "";
        var store = new SessionStore();
        if (action == "done")
        {
            store.CompleteGoal(_sessionId);
            return "Goal marked done.";
        }
        var text = args["text"]?.GetValue<string>()?.Trim() ?? "";
        if (text.Length > 0)
        {
            store.SetGoal(_sessionId, text);
            return $"Goal updated: {text}";
        }
        return "Error: update_goal needs action=done or text.";
    }

    private string RenameChat(JsonObject args)
    {
        var title = args["title"]?.GetValue<string>()?.Trim() ?? "";
        if (title.Length == 0) return "Error: title is required";
        if (_sessionId is null) return "Error: rename_chat needs an open chat session.";
        new SessionStore().Rename(_sessionId, title);
        return $"Chat renamed to: {title}";
    }

    private string DelegateTask(JsonObject args)
    {
        if (Depth >= 1) return "Error: max subagent depth reached";
        if (Llm is null) return "NotRun: delegate_task needs an LLM on this run";
        var task = args["task"]?.GetValue<string>()?.Trim() ?? "";
        if (task.Length == 0) return "Error: task is required";
        var modeRaw = (args["mode"]?.GetValue<string>() ?? "explore").ToLowerInvariant();
        var childMode = modeRaw is "explore" or "bugbot" or "security-review" ? "explore" : modeRaw == "plan" ? "plan" : "agent";
        var result = Loop.RunAgent(_workspace, task, Llm, mode: childMode, maxSteps: childMode == "explore" ? 8 : 12, hardCap: 16, mcpTools: McpTools, weak: Weak, depth: Depth + 1).GetAwaiter().GetResult();
        var tools = (result["toolLog"] as JsonArray)?.Count ?? 0;
        return $"Subagent report ({tools} tools, exit {result["loopExit"]}):\n{result["reply"]}";
    }

    private string McpCall(JsonObject args)
    {
        if (McpTools.Count == 0) return "NotRun: no MCP servers connected from Settings";
        var name = args["tool"]?.GetValue<string>() ?? args["name"]?.GetValue<string>() ?? "";
        var arguments = args["arguments"] as JsonObject ?? new JsonObject();
        return Mcp.CallTool(name, arguments, McpTools);
    }

    private string Browser(string name, JsonObject args) => BrowserHost.Run(name, args);

    private string ComputerTool(string name, JsonObject args)
    {
        if (!OperatingSystem.IsWindows()) return "Not run: computer use is implemented on Windows only.";
        return name switch
        {
            "computer_screenshot" => ComputerScreenshot(),
            "computer_click" => ComputerClick(args),
            "computer_move" => RunPs($"Add-Type -AssemblyName System.Windows.Forms; [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point({args["x"]},{args["y"]}); 'moved'"),
            "computer_type" => RunPs($"Add-Type -AssemblyName System.Windows.Forms; [System.Windows.Forms.SendKeys]::SendWait('{EscapePs(args["text"]?.GetValue<string>() ?? "")}')"),
            "computer_key" or "computer_hotkey" => RunPs($"Add-Type -AssemblyName System.Windows.Forms; [System.Windows.Forms.SendKeys]::SendWait('{EscapePs(args["key"]?.GetValue<string>() ?? args["keys"]?.GetValue<string>() ?? "")}')"),
            "computer_scroll" => ComputerScroll(args),
            "computer_drag" => ComputerDrag(args),
            "computer_ocr" => ComputerOcr(),
            "computer_find_image" => ComputerFindImage(args),
            _ => $"Not run: there is no tool named {name}.",
        };
    }

    private string ComputerScreenshot()
    {
        var output = Path.Combine(Path.GetTempPath(), $"cf-screen-{Environment.ProcessId}.png");
        var script = $@"
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
$bmp = New-Object System.Drawing.Bitmap([Math]::Max(1, $vs.Width), [Math]::Max(1, $vs.Height))
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($vs.X, $vs.Y, 0, 0, $bmp.Size)
$bmp.Save('{output.Replace("'", "''")}', [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
Write-Output ('virtual ' + $vs.X + ',' + $vs.Y + ' ' + $vs.Width + 'x' + $vs.Height)
";
        var info = RunPs(script);
        if (info.StartsWith("Error:")) return $"NotRun: desktop capture failed: {info}";
        if (!File.Exists(output) || new FileInfo(output).Length <= 0) return "NotRun: desktop capture wrote no pixels";
        var bytes = new FileInfo(output).Length;
        return $"Desktop screenshot saved at {output} ({bytes} bytes)\nBounds: {info}\nCoordinates for click/move are virtual-screen pixels (all monitors).";
    }

    private string ComputerClick(JsonObject args)
    {
        var x = args["x"]?.GetValue<int>() ?? 0;
        var y = args["y"]?.GetValue<int>() ?? 0;
        RunPs($"Add-Type -AssemblyName System.Windows.Forms; [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point({x},{y})");
        RunPs(@"
Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public class CfMouse { [DllImport(""user32.dll"")] public static extern void mouse_event(uint f, uint dx, uint dy, int data, System.UIntPtr extra); }
'@
[CfMouse]::mouse_event(0x0002,0,0,0,[UIntPtr]::Zero)
[CfMouse]::mouse_event(0x0004,0,0,0,[UIntPtr]::Zero)
");
        return $"Clicked {x},{y}";
    }

    private string ComputerScroll(JsonObject args)
    {
        var dy = args["dy"]?.GetValue<int>() ?? 0;
        RunPs($@"
Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public class CfWheel {{ [DllImport(""user32.dll"")] public static extern void mouse_event(uint f, uint dx, uint dy, int data, System.UIntPtr extra); }}
'@
[CfWheel]::mouse_event(0x0800,0,0,{dy},[UIntPtr]::Zero)
");
        return $"Scrolled dy={dy}";
    }

    private string ComputerDrag(JsonObject args)
    {
        ComputerClick(new JsonObject { ["x"] = args["x1"]?.DeepClone(), ["y"] = args["y1"]?.DeepClone() });
        return ComputerClick(new JsonObject { ["x"] = args["x2"]?.DeepClone(), ["y"] = args["y2"]?.DeepClone() }).Replace("Clicked", "Dragged to");
    }

    private string ComputerOcr()
    {
        var shot = ComputerScreenshot();
        if (shot.StartsWith("NotRun")) return shot;
        var path = Path.Combine(Path.GetTempPath(), $"cf-screen-{Environment.ProcessId}.png");
        if (!File.Exists(path)) return "NotRun: OCR needs a desktop screenshot";
        var script = $@"
Add-Type -AssemblyName System.Runtime.WindowsRuntime
$asTaskGeneric = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object {{ $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' }})[0]
Function Await($WinRtTask, $ResultType) {{
  $asTask = $asTaskGeneric.MakeGenericMethod($ResultType)
  $netTask = $asTask.Invoke($null, @($WinRtTask))
  $netTask.Wait(-1) | Out-Null
  $netTask.Result
}}
$file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync('{path.Replace("'", "''")}')) ([Windows.Storage.StorageFile])
$stream = Await ($file.OpenAsync([Windows.Storage.FileAccessMode]::Read)) ([Windows.Storage.Streams.IRandomAccessStream])
$decoder = Await ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
$bitmap = Await ($decoder.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
$engine = [Windows.Media.Ocr.OcrEngine]::TryCreateFromUserProfileLanguages()
if (-not $engine) {{ throw 'OCR engine unavailable' }}
$result = Await ($engine.RecognizeAsync($bitmap)) ([Windows.Media.Ocr.OcrResult])
$result.Text
";
        var text = RunPs(script);
        return text.StartsWith("Error:") ? $"NotRun: Windows OCR failed: {text}" : text;
    }

    private string ComputerFindImage(JsonObject args)
    {
        var raw = args["path"]?.GetValue<string>() ?? "";
        var template = File.Exists(raw) ? raw : Resolve(raw);
        if (!File.Exists(template)) return $"Error: template image not found: {raw}";
        var shot = ComputerScreenshot();
        if (shot.StartsWith("NotRun")) return shot;
        var screen = Path.Combine(Path.GetTempPath(), $"cf-screen-{Environment.ProcessId}.png");
        var script = $@"
Add-Type -AssemblyName System.Drawing
$screen = [System.Drawing.Bitmap]::FromFile('{screen.Replace("'", "''")}')
$tpl = [System.Drawing.Bitmap]::FromFile('{template.Replace("'", "''")}')
$best = 1e9; $bx = -1; $by = -1
for ($y = 0; $y -le $screen.Height - $tpl.Height; $y += 4) {{
  for ($x = 0; $x -le $screen.Width - $tpl.Width; $x += 4) {{
    $diff = 0
    for ($ty = 0; $ty -lt $tpl.Height; $ty += 6) {{
      for ($tx = 0; $tx -lt $tpl.Width; $tx += 6) {{
        $a = $screen.GetPixel($x+$tx, $y+$ty); $b = $tpl.GetPixel($tx, $ty)
        $diff += [Math]::Abs($a.R-$b.R)+[Math]::Abs($a.G-$b.G)+[Math]::Abs($a.B-$b.B)
      }}
    }}
    if ($diff -lt $best) {{ $best = $diff; $bx = $x; $by = $y }}
  }}
}}
$screen.Dispose(); $tpl.Dispose()
Write-Output ('match ' + $bx + ',' + $by + ' score=' + $best)
";
        var result = RunPs(script);
        return result.StartsWith("Error:") ? $"NotRun: find_image failed: {result}" : result;
    }

    private string ProcessTool(JsonObject args)
    {
        var action = args["action"]?.GetValue<string>() ?? "list";
        if (action == "list")
        {
            return OperatingSystem.IsWindows()
                ? RunPs("Get-Process | Select-Object -First 40 Id,ProcessName | ConvertTo-Json -Compress")
                : RunFile("ps", ["-eo", "pid,comm"]);
        }
        if (action == "kill")
        {
            if (args["pid"] != null)
            {
                try { Process.GetProcessById(args["pid"]!.GetValue<int>()).Kill(true); return $"Killed {args["pid"]}"; }
                catch (Exception ex) { return $"Error: {ex.Message}"; }
            }
            return "Error: kill needs pid or name";
        }
        return $"Error: unknown process action {action}";
    }

    private string SystemMonitor()
    {
        if (!OperatingSystem.IsWindows()) return JsonSerializer.Serialize(new { processors = Environment.ProcessorCount });
        return RunPs("$os = Get-CimInstance Win32_OperatingSystem; [pscustomobject]@{ freeMemMB=[int]($os.FreePhysicalMemory/1024); totalMemMB=[int]($os.TotalVisibleMemorySize/1024) } | ConvertTo-Json -Compress");
    }

    private string ClipboardTool(JsonObject args)
    {
        if (!OperatingSystem.IsWindows()) return "Not run: clipboard is implemented on Windows only.";
        var action = args["action"]?.GetValue<string>() ?? "";
        if (action == "read")
        {
            var text = RunPs("Get-Clipboard -Raw");
            return string.IsNullOrWhiteSpace(text) || text == "(no output)" ? "The clipboard has no text." : text;
        }
        if (action == "write")
        {
            var text = args["text"]?.GetValue<string>();
            if (text is null) return "Error: write needs text";
            RunPs($"Set-Clipboard -Value '{EscapePs(text)}'");
            var back = RunPs("Get-Clipboard -Raw");
            if (back.Trim() != text && back != text) return "Error: the clipboard does not hold the written text (another app may own it).";
            return $"Clipboard set ({text.Length} chars).";
        }
        return "Error: unknown clipboard action. Use one of: read, write.";
    }

    private string NotifyUser(JsonObject args)
    {
        var message = args["message"]?.GetValue<string>()?.Trim() ?? "";
        if (message.Length == 0) return "Error: message is required";
        if (Environment.GetEnvironmentVariable("CODEFORGE_HEADLESS") == "1" || Environment.GetEnvironmentVariable("CODEFORGE_BENCH") == "1" || Environment.GetEnvironmentVariable("CI") == "true")
            return "Not run: no interactive user in headless/bench runs.";
        if (!OperatingSystem.IsWindows()) return "Not run: tray notification is implemented on Windows only.";
        var title = args["title"]?.GetValue<string>() ?? "CodeForge";
        RunPs($@"
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$n = New-Object System.Windows.Forms.NotifyIcon
$n.Icon = [System.Drawing.SystemIcons]::Information
$n.Visible = $true
$n.ShowBalloonTip(3000, '{EscapePs(title)}', '{EscapePs(message)}', 'Info')
Start-Sleep -Seconds 1
$n.Dispose()
");
        return "Notification shown in the Windows tray.";
    }

    private string WindowsAdmin(string tool, JsonObject args)
    {
        if (!OperatingSystem.IsWindows()) return $"Not run: {tool} is implemented on Windows only.";
        var action = args["action"]?.GetValue<string>() ?? "list";
        return tool switch
        {
            "registry" => RunPs($"Get-ItemProperty -Path '{args["path"]}' | ConvertTo-Json -Compress"),
            "service" when action == "list" || args["name"] is null => RunPs("Get-Service | Select-Object -First 40 Name,Status | ConvertTo-Json -Compress"),
            "service" => RunPs($"Get-Service -Name '{args["name"]}' | Select-Object Name,Status | ConvertTo-Json -Compress"),
            "scheduled_task" => RunPs("Get-ScheduledTask | Select-Object -First 40 TaskName,State | ConvertTo-Json -Compress"),
            "windows_account" => RunPs("Get-LocalUser | Select-Object Name,Enabled | ConvertTo-Json -Compress"),
            _ => $"Error: unknown {tool} action {action}",
        };
    }

    private string PackageTool(JsonObject args)
    {
        var action = args["action"]?.GetValue<string>() ?? "list";
        var id = args["id"]?.GetValue<string>() ?? args["name"]?.GetValue<string>() ?? "";
        if (action == "list") return RunFile("winget", ["list", "--disable-interactivity"]);
        if (id.Length == 0) return "Error: id is required";
        var verb = action is "install" or "upgrade" or "uninstall" ? action : "";
        if (verb.Length == 0) return $"Error: unknown package action {action}";
        var output = RunFile("winget", [verb, "--id", id, "--disable-interactivity", "-e"]);
        var listed = RunFile("winget", ["list", "--id", id, "--disable-interactivity"]).Contains(id, StringComparison.OrdinalIgnoreCase);
        if (action is "install" or "upgrade" && !listed) return $"Error: not installed afterwards\n{output}";
        if (action == "uninstall" && listed) return $"Error: still installed afterwards\n{output}";
        return $"Verified: {id} is {(listed ? "installed" : "not installed")}.\n{output}";
    }

    private string RunElevated(JsonObject args)
    {
        if (!OperatingSystem.IsWindows()) return "Not run: run_elevated is implemented on Windows only.";
        var command = args["command"]?.GetValue<string>()?.Trim() ?? "";
        if (command.Length == 0) return "Error: command is required";
        var dir = Path.Combine(Path.GetTempPath(), "cf-elev-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        var inner = Path.Combine(dir, "inner.cmd");
        var output = Path.Combine(dir, "out.txt");
        File.WriteAllText(inner, $"@echo off\r\ncd /d \"{_workspace}\"\r\n{command} > \"{output}\" 2>&1\r\n");
        var result = RunPs($"$p = Start-Process -FilePath '{inner.Replace("'", "''")}' -Verb RunAs -Wait -PassThru -WindowStyle Hidden; if (-not $p) {{ '{{\"denied\":true}}' }} else {{ '{{\"denied\":false,\"exitCode\":' + $p.ExitCode + '}}' }}");
        var text = File.Exists(output) ? File.ReadAllText(output) : "";
        if (result.Contains("\"denied\":true") || result.Contains("denied")) return "Not run: denied by user at the UAC prompt.";
        return result.StartsWith("Error:") ? result : $"{result}\n{text[..Math.Min(8000, text.Length)]}";
    }

    private static string EscapePs(string text) => text.Replace("'", "''");

    private static string RunPs(string script)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add(script);
        using var proc = Process.Start(psi)!;
        var output = proc.StandardOutput.ReadToEnd();
        var err = proc.StandardError.ReadToEnd();
        proc.WaitForExit(60_000);
        if (proc.ExitCode != 0) return $"Error: {(string.IsNullOrWhiteSpace(err) ? output : err).Trim()}";
        return string.IsNullOrWhiteSpace(output) ? "(no output)" : output.Trim();
    }

    private static string RunFile(string file, string[] args)
    {
        var psi = new ProcessStartInfo { FileName = file, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var proc = Process.Start(psi)!;
        var text = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
        proc.WaitForExit(120_000);
        return text.Trim();
    }

    internal string StartBackground(string command)
    {
        var id = $"bg-{++JobSeq}-{DateTimeOffset.UtcNow.ToUnixTimeSeconds():x}";
        var job = new BgJob { Id = id, Command = command };
        Jobs[id] = job;
        var psi = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh",
            Arguments = OperatingSystem.IsWindows() ? $"/c {command}" : $"-c \"{command.Replace("\"", "\\\"")}\"",
            WorkingDirectory = _workspace,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        var proc = Process.Start(psi)!;
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) job.Stdout += e.Data + "\n"; };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) job.Stderr += e.Data + "\n"; };
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        proc.EnableRaisingEvents = true;
        proc.Exited += (_, _) => { job.Done = true; job.ExitCode = proc.ExitCode; };
        return $"Background shell started: {id}\ncwd: {_workspace}\ncommand: {command}\nUse await_shell with id=\"{id}\" to poll or wait for a pattern.";
    }

    private sealed class BgJob
    {
        public string Id { get; set; } = "";
        public string Command { get; set; } = "";
        public string Stdout { get; set; } = "";
        public string Stderr { get; set; } = "";
        public bool Done { get; set; }
        public int? ExitCode { get; set; }
    }
}

internal static class BrowserHost
{
    public static string Run(string name, JsonObject args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "python",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("import json,sys; from playwright.sync_api import sync_playwright; print('ok')");
            using var probe = Process.Start(psi);
            probe?.WaitForExit(10_000);
            if (probe is null || probe.ExitCode != 0)
            {
                return "NotRun: Playwright is not installed for the .NET SDK";
            }
        }
        catch
        {
            return "NotRun: Playwright is not installed for the .NET SDK";
        }

        // Drive Playwright through a short Python helper so the .NET SDK uses the same engine.
        var payload = JsonSerializer.Serialize(new { name, args = JsonNode.Parse(args.ToJsonString()) });
        var helper = Path.Combine(Path.GetTempPath(), "cf-dotnet-browser.py");
        File.WriteAllText(helper, """
import json, sys
from playwright.sync_api import sync_playwright
req = json.loads(sys.stdin.read())
name = req["name"]
args = req.get("args") or {}
pw = sync_playwright().start()
browser = pw.chromium.launch(headless=True)
page = browser.new_page()
try:
    if name == "browser_navigate":
        page.goto(str(args.get("url") or ""), wait_until="domcontentloaded")
        print(f"Opened {page.url}")
    elif name == "browser_snapshot":
        text = page.inner_text("body") if page.query_selector("body") else page.content()
        print(f"URL: {page.url}\nTitle: {page.title()}\n\n{text[:8000]}")
    elif name == "browser_click":
        page.click(str(args.get("selector") or ""))
        print(f"Clicked {args.get('selector')}")
    elif name == "browser_type":
        page.fill(str(args.get("selector") or ""), str(args.get("text") or ""))
        print(f"Typed into {args.get('selector')}")
    elif name == "browser_screenshot":
        png = page.screenshot()
        print(f"Screenshot captured ({len(png)} bytes) of {page.url}")
    elif name == "browser_hover":
        page.hover(str(args.get("selector") or ""))
        print(f"Hovered {args.get('selector')}")
    elif name == "browser_key":
        page.keyboard.press(str(args.get("key") or ""))
        print(f"Pressed {args.get('key')}")
    elif name == "browser_mouse":
        page.mouse.click(float(args.get("x") or 0), float(args.get("y") or 0))
        print("Mouse click")
    elif name == "browser_tabs":
        print(f"0: {page.url}")
    else:
        print(f"Not run: there is no tool named {name}.")
finally:
    browser.close()
    pw.stop()
""");
        var run = new ProcessStartInfo
        {
            FileName = "python",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        run.ArgumentList.Add(helper);
        using var proc = Process.Start(run)!;
        proc.StandardInput.Write(payload);
        proc.StandardInput.Close();
        var output = proc.StandardOutput.ReadToEnd();
        var err = proc.StandardError.ReadToEnd();
        proc.WaitForExit(60_000);
        if (proc.ExitCode != 0)
        {
            if (err.Contains("playwright", StringComparison.OrdinalIgnoreCase) || err.Contains("No module named"))
                return "NotRun: Playwright is not installed for the .NET SDK";
            return $"Error: {err.Trim()}";
        }
        return output.Trim();
    }
}
