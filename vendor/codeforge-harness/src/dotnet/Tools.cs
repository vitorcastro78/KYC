using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Kortexio.CodeForge.Harness;

public sealed partial class ToolHost
{
    private readonly string _workspace;
    private readonly string? _sessionId;
    private readonly string _mode;
    private readonly Func<JsonObject, JsonObject>? _onApproval;
    private readonly Func<JsonObject, string?>? _onAskUser;
    private readonly bool _unattended;
    private readonly HashSet<string> _readThisTurn = new(StringComparer.OrdinalIgnoreCase);
    public int Writes { get; private set; }
    public JsonArray McpTools { get; set; } = [];
    public bool ProtectExistingTests { get; set; } = true;
    private readonly HashSet<string> _createdThisRun = new(StringComparer.OrdinalIgnoreCase);

    public ToolHost(
        string workspace,
        string? sessionId,
        string mode,
        Func<JsonObject, JsonObject>? onApproval,
        Func<JsonObject, string?>? onAskUser,
        bool unattended)
    {
        _workspace = Path.GetFullPath(workspace);
        _sessionId = sessionId;
        _mode = mode;
        _onApproval = onApproval;
        _onAskUser = onAskUser;
        _unattended = unattended;
    }

    public string Execute(string name, JsonObject args)
    {
        var mutating = name is "write" or "edit" or "apply_patch" or "delete" or "rename" or "shell" or "dotnet"
            or "git_add" or "git_commit" or "git_push" or "gh_pr_create" or "web_download"
            or "edit_notebook" or "generate_image" or "canvas_write" or "wiki_write" or "wiki_fact";
        if ((_mode is "ask" or "explore") && mutating) return $"NotRun: {name} is not available in {_mode} mode";
        if (_mode == "plan" && name is "delete" or "shell" or "dotnet" or "git_commit" or "git_push")
            return $"NotRun: {name} is not available in plan mode";
        if (mutating && !Approved(name, args)) return $"NotRun: {name} was not approved";
        var blocked = GuardMutation(name, args);
        if (blocked != null) return blocked;
        try
        {
            return name switch
            {
                "read" => Read(args),
                "write" => Write(args),
                "edit" => Edit(args),
                "apply_patch" => ApplyPatch(args),
                "list" => List(args),
                "search" => Search(args),
                "shell" => Shell(args),
                "set_verify_command" => SetVerify(args),
                "update_status" => UpdateStatus(args),
                "ask_user" => AskUser(args),
                "wiki_write" => WikiWrite(args),
                "wiki_read" => WikiRead(args),
                "delete" => Delete(args),
                _ => Extra(name, args),
            };
        }
        catch (Exception ex)
        {
            return $"Error: {ex.Message}";
        }
    }

    public string? VerifyAfterWrites()
    {
        if (Writes <= 0) return null;
        var cfg = Oracle.Detect(_workspace);
        if (cfg is null) return null;
        var result = Oracle.Run(_workspace);
        return result["ok"]?.GetValue<bool>() == true ? "Oracle green" : $"Oracle red:\n{result["output"]}";
    }

    private bool Approved(string name, JsonObject args)
    {
        if (_onApproval != null)
        {
            var decision = _onApproval(new JsonObject { ["tool"] = name, ["arguments"] = args.DeepClone(), ["risk"] = "medium", ["reason"] = name });
            return decision["approved"]?.GetValue<bool>() == true;
        }
        return _unattended;
    }

    private string Resolve(string rel)
    {
        var path = Path.IsPathRooted(rel) ? Path.GetFullPath(rel) : Path.GetFullPath(Path.Combine(_workspace, rel));
        var root = _workspace.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && !string.Equals(path, _workspace, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"path escapes workspace: {rel}");
        }
        return path;
    }

    private string Read(JsonObject args)
    {
        var path = Resolve(args["path"]?.GetValue<string>() ?? "");
        if (!File.Exists(path)) return $"Error: file not found: {args["path"]}";
        _readThisTurn.Add(path);
        int? start = args["startLine"] is JsonNode s && int.TryParse(s.ToString(), out var startVal) ? startVal : null;
        int? limit = args["limit"] is JsonNode l && int.TryParse(l.ToString(), out var limitVal) ? limitVal : null;
        return MutationGuard.FormatRead(args["path"]?.GetValue<string>() ?? path, File.ReadAllText(path), start, limit);
    }

    private string Write(JsonObject args)
    {
        var path = Resolve(args["path"]?.GetValue<string>() ?? "");
        var content = args["content"]?.GetValue<string>() ?? "";
        if (Weak && File.Exists(path))
        {
            var existing = File.ReadAllText(path);
            var existingLines = existing.Split('\n').Length;
            if (existingLines > 60 && IsPartialRewrite(existing, content))
            {
                return $"Not written: {args["path"]} already has {existingLines} lines and most of them would stay the same. Change the parts that differ with edit (old_string → new_string).";
            }
        }
        var existed = File.Exists(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        Writes++;
        if (!existed) _createdThisRun.Add(Rel(path));
        return $"Wrote {args["path"]} ({content.Length} chars)";
    }

    private string Rel(string absolute)
    {
        return Path.GetRelativePath(_workspace, absolute).Replace('\\', '/');
    }

    private string? GuardMutation(string name, JsonObject args)
    {
        if (name is not ("write" or "edit" or "apply_patch" or "delete" or "rename")) return null;
        var raw = args["path"]?.GetValue<string>() ?? args["oldPath"]?.GetValue<string>() ?? args["old_path"]?.GetValue<string>() ?? "";
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string abs;
        try { abs = Resolve(raw); }
        catch { return null; }
        var rel = Rel(abs);
        var existed = File.Exists(abs);
        var refusal = MutationGuard.ExistingTestMutationRefusal(
            ProtectExistingTests,
            name,
            rel,
            existed && !_createdThisRun.Contains(rel));
        if (refusal != null) return refusal;
        if (ProtectExistingTests
            && name is "edit" or "write"
            && (MutationGuard.IsTestFilePath(rel) || MutationGuard.IsTestFilePath("/" + rel))
            && existed
            && !_createdThisRun.Contains(rel))
        {
            var before = File.ReadAllText(abs);
            var after = name == "write"
                ? args["content"]?.GetValue<string>() ?? ""
                : MutationGuard.ApplyEditPreview(
                    before,
                    args["old_string"]?.GetValue<string>() ?? "",
                    args["new_string"]?.GetValue<string>() ?? "",
                    args["replace_all"]?.GetValue<bool>() == true);
            if (after != null)
            {
                var blocked = MutationGuard.AssertionEditRefusal(rel, MutationGuard.MissingAssertions(before, after));
                if (blocked != null) return blocked;
            }
        }
        return null;
    }

    private string Edit(JsonObject args)
    {
        var rel = args["path"]?.GetValue<string>() ?? "";
        var path = Resolve(rel);
        if (!_readThisTurn.Contains(path))
        {
            if (File.Exists(path))
            {
                return "Not run: you must copy old_string from the file. Current contents (now marked as read this turn):\n" + Read(args);
            }
            return $"Error: file not found: {rel}";
        }
        var old = args["old_string"]?.GetValue<string>() ?? "";
        var neu = args["new_string"]?.GetValue<string>() ?? "";
        if (string.IsNullOrEmpty(old)) return "old_string is empty. To create a file use write; to change one, copy the exact text to replace.";
        var text = File.ReadAllText(path);
        var count = Regex.Matches(text, Regex.Escape(old)).Count;
        if (count == 0)
        {
            return "old_string was not found in the file. Copy old_string from the numbered lines below (drop the \"N|\" prefix) and call edit again.\n" + Read(args);
        }
        if (count > 1 && args["replace_all"]?.GetValue<bool>() != true)
        {
            return $"old_string matches {count} places. Add surrounding lines to make it unique, or set replace_all=true.";
        }
        var next = args["replace_all"]?.GetValue<bool>() == true ? text.Replace(old, neu) : ReplaceFirst(text, old, neu);
        File.WriteAllText(path, next);
        Writes++;
        return $"Edited {rel}";
    }

    private string ApplyPatch(JsonObject args)
    {
        if (args["path"] != null && args["content"] != null) return Write(args);
        var patch = args["patch"]?.GetValue<string>() ?? args["input"]?.GetValue<string>() ?? "";
        if (string.IsNullOrWhiteSpace(patch)) return "Error: patch is empty";
        string? current = null;
        var buf = new List<string>();
        foreach (var line in patch.Split('\n'))
        {
            if (line.StartsWith("+++ "))
            {
                var rel = line[4..].Trim();
                if (rel.StartsWith("b/")) rel = rel[2..];
                current = Resolve(rel);
                buf = File.Exists(current) ? File.ReadAllLines(current).ToList() : [];
            }
            else if (line.StartsWith('+') && !line.StartsWith("+++")) buf.Add(line[1..]);
            else if (line.StartsWith('-') && !line.StartsWith("---")) buf.Remove(line[1..]);
        }
        if (current is null) return "Error: apply_patch could not find a target file";
        Directory.CreateDirectory(Path.GetDirectoryName(current)!);
        File.WriteAllLines(current, buf);
        Writes++;
        return $"Patched {current}";
    }

    private string List(JsonObject args)
    {
        var path = Resolve(args["path"]?.GetValue<string>() ?? ".");
        if (!Directory.Exists(path)) return $"Error: not a directory: {args["path"]}";
        return string.Join("\n", Directory.GetFileSystemEntries(path)
            .Select(entry => Directory.Exists(entry) ? Path.GetFileName(entry) + "/" : Path.GetFileName(entry))
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
    }

    private string Search(JsonObject args)
    {
        var pattern = args["pattern"]?.GetValue<string>() ?? args["query"]?.GetValue<string>() ?? "";
        if (string.IsNullOrEmpty(pattern)) return "Error: pattern is required";
        var rx = new Regex(pattern);
        var hits = new List<string>();
        foreach (var file in Directory.EnumerateFiles(_workspace, "*", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}") ||
                file.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}")) continue;
            string[] lines;
            try { lines = File.ReadAllLines(file); }
            catch { continue; }
            for (var i = 0; i < lines.Length; i++)
            {
                if (!rx.IsMatch(lines[i])) continue;
                hits.Add($"{Path.GetRelativePath(_workspace, file).Replace('\\', '/')}:{i + 1}:{lines[i]}");
                if (hits.Count >= 50) return string.Join("\n", hits);
            }
        }
        return hits.Count == 0 ? "No matches" : string.Join("\n", hits);
    }

    private string Shell(JsonObject args)
    {
        var command = args["command"]?.GetValue<string>()?.Trim() ?? "";
        if (string.IsNullOrEmpty(command)) return "Error: command is required";
        if (args["background"]?.GetValue<bool>() == true || args["block_until_ms"]?.GetValue<int>() == 0)
        {
            return StartBackground(command);
        }
        var psi = new ProcessStartInfo
        {
            FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh",
            Arguments = OperatingSystem.IsWindows() ? $"/c {command}" : $"-c \"{command.Replace("\"", "\\\"")}\"",
            WorkingDirectory = _workspace,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var proc = Process.Start(psi)!;
        var output = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
        proc.WaitForExit(120_000);
        var result = $"exit {proc.ExitCode}\n{output}";
        if (proc.ExitCode != 0)
        {
            Memory.RecordLesson(_workspace, "shell.nonzero-exit", "Shell command failed", command,
                "Read the command output, fix the cause, and retry a corrected command.", result[..Math.Min(500, result.Length)]);
        }
        return result;
    }

    private string SetVerify(JsonObject args)
    {
        var none = args["none"]?.GetValue<string>();
        if (!string.IsNullOrWhiteSpace(none))
        {
            Oracle.Write(_workspace, none: none);
            return $"Oracle set to none: {none}";
        }
        var commands = new List<string>();
        if (args["commands"] is JsonArray arr)
        {
            foreach (var item in arr)
            {
                var text = item?.GetValue<string>()?.Trim();
                if (!string.IsNullOrEmpty(text)) commands.Add(text);
            }
        }
        var command = args["command"]?.GetValue<string>()?.Trim() ?? "";
        if (commands.Count == 0 && command.Length > 0) commands.Add(command);
        if (commands.Count == 0) return "NotRun: set_verify_command needs command or none+reason";
        Oracle.Write(_workspace, commands);
        return Oracle.Run(_workspace).ToJsonString();
    }

    private string UpdateStatus(JsonObject args)
    {
        args["sessionId"] = _sessionId;
        args["source"] = "model";
        Memory.WriteStatus(_workspace, args);
        return "Status updated";
    }

    private string AskUser(JsonObject args)
    {
        var question = args["question"]?.GetValue<string>()?.Trim() ?? "";
        if (string.IsNullOrEmpty(question)) return "Error: question is required";
        if (_onAskUser is null) return "NotRun: ask_user needs an onAskUser host callback.";
        var answer = _onAskUser(args);
        return string.IsNullOrEmpty(answer) ? "The user dismissed the question without answering." : $"User answered: {answer}";
    }

    private string WikiWrite(JsonObject args)
    {
        var id = args["id"]?.GetValue<string>() ?? "page";
        var title = args["title"]?.GetValue<string>() ?? "page";
        var content = args["content"]?.GetValue<string>() ?? "";
        Memory.ProjectWikiWrite(_workspace, id, title, content);
        if (_sessionId != null) Memory.WikiWrite(_sessionId, id, title, content);
        return $"Saved wiki document {id} ({title})";
    }

    private string WikiRead(JsonObject args)
    {
        var id = args["id"]?.GetValue<string>() ?? "";
        if (string.IsNullOrEmpty(id))
        {
            var ids = Memory.ProjectWikiList(_workspace);
            return ids.Count == 0 ? "No project wiki documents yet. Use wiki_write to create one." : string.Join("\n", ids.Select(x => $"- {x}"));
        }
        var text = Memory.ProjectWikiRead(_workspace, id);
        if (text != null) return text;
        if (_sessionId != null)
        {
            var sessionText = Memory.WikiRead(_sessionId, id);
            if (!sessionText.StartsWith("NotRun:")) return sessionText;
        }
        return $"Wiki document not found: {id}";
    }

    private string Delete(JsonObject args)
    {
        var path = Resolve(args["path"]?.GetValue<string>() ?? "");
        if (!File.Exists(path)) return $"Error: file not found: {args["path"]}";
        File.Delete(path);
        Writes++;
        return $"Deleted {args["path"]}";
    }

    private static bool IsPartialRewrite(string oldText, string newText)
    {
        static IEnumerable<string> Norm(string s) =>
            s.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 2);
        var oldLines = Norm(oldText).ToList();
        if (oldLines.Count == 0) return false;
        var next = Norm(newText).ToHashSet();
        var kept = oldLines.Count(l => next.Contains(l));
        return kept / (double)oldLines.Count >= 0.5;
    }

    private static string ReplaceFirst(string text, string old, string neu)
    {
        var idx = text.IndexOf(old, StringComparison.Ordinal);
        return idx < 0 ? text : text[..idx] + neu + text[(idx + old.Length)..];
    }
}
