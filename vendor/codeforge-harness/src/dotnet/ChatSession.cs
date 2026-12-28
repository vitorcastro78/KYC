using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Kortexio.CodeForge.Harness;

public sealed class ChatSession
{
    public const string ContinueTurnPrompt =
        "Continue the unfinished work from the previous turn. Pick up from the last tool results and remaining plan items.";

    public string Workspace { get; }
    public string Home { get; }
    public string SessionId { get; private set; } = "";
    public string Mode { get; private set; }
    public bool ContinueAvailable => _lastExit == "budget";
    public JsonArray McpTools { get; private set; } = [];

    private JsonObject? _llm;
    private readonly bool _connectMcp;
    private readonly int _maxSteps;
    private readonly int _hardCap;
    private readonly Settings _settings = new();
    private readonly SessionStore _store = new();
    private readonly List<string> _steer = [];
    private readonly List<string> _followups = [];
    private CancellationTokenSource _cancel = new();
    private bool _running;
    private string _lastExit = "done";
    private readonly Func<JsonObject, JsonObject>? _onApproval;
    private readonly Func<JsonObject, string?>? _onAskUser;
    private readonly Action<JsonObject>? _onActivity;

    public ChatSession(
        string workspace,
        JsonObject? llm = null,
        string? home = null,
        string? sessionId = null,
        string mode = "agent",
        bool connectMcp = true,
        int maxSteps = 30,
        int hardCap = 100,
        Func<JsonObject, JsonObject>? onApproval = null,
        Func<JsonObject, string?>? onAskUser = null,
        Action<JsonObject>? onActivity = null)
    {
        Workspace = Path.GetFullPath(workspace);
        Home = home ?? Paths.CatalogHome();
        _llm = llm;
        SessionId = sessionId ?? "";
        Mode = mode;
        _connectMcp = connectMcp;
        _maxSteps = maxSteps;
        _hardCap = hardCap;
        _onApproval = onApproval;
        _onAskUser = onAskUser;
        _onActivity = onActivity;
    }

    private IDisposable Scope() => SessionScope.Enter(Home, Workspace, SessionId);

    public JsonObject Open()
    {
        using (Scope()) return OpenInSession();
    }

    private JsonObject OpenInSession()
    {
        if (!Directory.Exists(Workspace)) throw new InvalidOperationException($"NotRun: workspace not found: {Workspace}");
        Paths.EnsureHomeLayout();
        _settings.Open();
        if (_llm is null)
        {
            var active = _settings.ActiveLlm();
            var server = active["server"] as JsonObject ?? new JsonObject();
            _llm = new JsonObject
            {
                ["baseUrl"] = server["baseUrl"]?.DeepClone(),
                ["model"] = active["model"]?.DeepClone(),
                ["apiKey"] = active["apiKey"]?.DeepClone(),
                ["provider"] = server["kind"]?.DeepClone() ?? "openai",
                ["serverId"] = server["id"]?.DeepClone(),
            };
        }
        if (_connectMcp) McpTools = Mcp.ConnectSettings(_settings.McpServers());
        JsonObject session;
        if (!string.IsNullOrEmpty(SessionId))
        {
            session = _store.Ensure(SessionId, "chat", _llm["model"]?.GetValue<string>(), _llm["serverId"]?.GetValue<string>(), Mode, Workspace);
        }
        else
        {
            session = _store.Create("chat", _llm["model"]?.GetValue<string>(), _llm["serverId"]?.GetValue<string>(), Mode, Workspace);
            SessionId = session["id"]!.GetValue<string>();
        }
        return session;
    }

    public void Rename(string title)
    {
        using (Scope()) _store.Rename(SessionId, title);
    }
    public void SetMode(string mode)
    {
        using (Scope())
        {
            Mode = mode;
            _store.UpdateMode(SessionId, mode);
        }
    }
    public void Steer(string note)
    {
        if (!string.IsNullOrWhiteSpace(note)) _steer.Add(note.Trim());
    }
    public void Cancel() => _cancel.Cancel();
    public void Close() => Cancel();

    public async Task<JsonObject> ContinueTurn()
    {
        if (_lastExit != "budget") throw new InvalidOperationException("NotRun: continue is only available after a budget exit");
        return await Send(ContinueTurnPrompt);
    }

    public async Task<JsonObject> Send(string text, IEnumerable<string>? attachments = null)
    {
        using (Scope()) return await SendInSession(text, attachments);
    }

    private async Task<JsonObject> SendInSession(string text, IEnumerable<string>? attachments = null)
    {
        if (string.IsNullOrEmpty(SessionId)) OpenInSession();
        var slash = ParseSlash(text);
        if (slash != null)
        {
            var handled = await DispatchSlash(slash.Value.Command, slash.Value.Args);
            if (handled != null) return handled;
        }
        if (_running)
        {
            _followups.Add(text);
            return new JsonObject
            {
                ["reply"] = "Queued until the current turn finishes.",
                ["loopExit"] = "done",
                ["sessionId"] = SessionId,
                ["continueAvailable"] = false,
            };
        }
        return await RunTurn(text, attachments);
    }

    private async Task<JsonObject> RunTurn(string text, IEnumerable<string>? attachments)
    {
        var llmContent = Compose(text, attachments);
        var history = History();
        _store.AppendMessage(SessionId, "user", text, llmContent);
        _running = true;
        _cancel = new CancellationTokenSource();
        JsonObject result;
        try
        {
            result = await Loop.RunAgent(
                Workspace,
                llmContent,
                _llm!,
                history,
                Mode,
                _maxSteps,
                _hardCap,
                SessionId,
                () => _cancel.IsCancellationRequested,
                () =>
                {
                    var notes = _steer.ToList();
                    _steer.Clear();
                    return notes;
                },
                _onAskUser,
                _onApproval,
                humanInLoop: true,
                _onActivity,
                McpTools,
                _cancel.Token,
                chatSession: true);
        }
        finally
        {
            _running = false;
        }
        _lastExit = result["loopExit"]?.GetValue<string>() ?? "error";
        _store.AppendMessage(SessionId, "assistant", result["reply"]?.GetValue<string>() ?? "");
        _store.UpdateState(SessionId, _lastExit == "cancelled" ? "cancelled" : _lastExit == "done" ? "completed" : "failed");
        if (_followups.Count > 0)
        {
            var next = _followups[0];
            _followups.RemoveAt(0);
            return await SendInSession(next);
        }
        return new JsonObject
        {
            ["reply"] = result["reply"]?.DeepClone(),
            ["loopExit"] = _lastExit,
            ["sessionId"] = SessionId,
            ["continueAvailable"] = _lastExit == "budget",
            ["toolLog"] = result["toolLog"]?.DeepClone(),
        };
    }

    private JsonArray History()
    {
        var session = _store.Get(SessionId);
        var arr = new JsonArray();
        foreach (var node in session?["messages"] as JsonArray ?? [])
        {
            if (node is not JsonObject msg) continue;
            arr.Add(new JsonObject
            {
                ["role"] = msg["role"]?.DeepClone(),
                ["content"] = msg["llmContent"]?.GetValue<string>() ?? msg["content"]?.GetValue<string>() ?? "",
            });
        }
        return arr;
    }

    private string Compose(string task, IEnumerable<string>? attachments)
    {
        if (attachments is null) return task;
        var parts = new List<string> { task };
        foreach (var item in attachments)
        {
            var abs = Path.IsPathRooted(item) ? item : Path.Combine(Workspace, item);
            if (!File.Exists(abs) && !Directory.Exists(abs)) throw new InvalidOperationException($"NotRun: attachment not found: {item}");
            parts.Add($"### Attached file: {Path.GetFileName(abs)}\nNot inlined. Call read on this path before relying on its contents.");
        }
        return string.Join("\n\n", parts);
    }

    private async Task<JsonObject?> DispatchSlash(string command, string args)
    {
        JsonObject Done(string reply) => new()
        {
            ["reply"] = reply,
            ["loopExit"] = "done",
            ["sessionId"] = SessionId,
            ["continueAvailable"] = ContinueAvailable,
            ["slash"] = true,
        };
        switch (command)
        {
            case "help":
                var slash = JsonNode.Parse(File.ReadAllText(Path.Combine(Paths.ContractDir(), "slash-commands.json"))) as JsonObject;
                var lines = (slash?["commands"] as JsonArray ?? []).Select(c => $"/{c?["name"]} — {c?["description"]}");
                return Done(string.Join("\n", lines));
            case "clear":
                var created = _store.Create("chat", _llm?["model"]?.GetValue<string>(), _llm?["serverId"]?.GetValue<string>(), Mode, Workspace);
                SessionId = created["id"]!.GetValue<string>();
                return Done($"Started chat {SessionId}");
            case "ask":
            case "explore":
            case "plan":
            case "agent":
                SetMode(command);
                return Done($"Switched to {command} mode.");
            case "auto":
                SetMode("agent");
                return Done("Allow all enabled for this session (Agent mode).");
            case "permissions":
                return Done("Permissions: default.");
            case "goal":
                if (string.IsNullOrWhiteSpace(args))
                {
                    var goal = _store.Get(SessionId)?["goal"] as JsonObject;
                    return Done(goal?["status"]?.GetValue<string>() == "open" ? $"Active goal: {goal["text"]}" : "No active goal.");
                }
                if (args.Equals("done", StringComparison.OrdinalIgnoreCase))
                {
                    _store.CompleteGoal(SessionId);
                    return Done("Goal marked done.");
                }
                _store.SetGoal(SessionId, args);
                return Done($"Goal set: {args}");
            case "rename-chat":
                if (string.IsNullOrWhiteSpace(args)) return Done("Usage: /rename-chat <title>");
                Rename(args);
                return Done($"Chat renamed to: {args}");
            case "shell":
                var psi = new ProcessStartInfo
                {
                    FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh",
                    Arguments = OperatingSystem.IsWindows() ? $"/c {args}" : $"-c \"{args}\"",
                    WorkingDirectory = Workspace,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using (var proc = Process.Start(psi)!)
                {
                    var output = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
                    proc.WaitForExit();
                    return Done(output);
                }
            case "loop":
                return Done(args.Equals("stop", StringComparison.OrdinalIgnoreCase) ? "Loop stopped." : "Usage: /loop <interval> <prompt>");
            case "instructions":
                var agents = Path.Combine(Workspace, "AGENTS.md");
                if (File.Exists(agents)) return Done($"{agents} already exists.");
                File.WriteAllText(agents, "# AGENTS.md\n\nGenerated by the CodeForge SDK.\n");
                return Done($"Wrote {agents}");
            case "review":
            case "review-bugbot":
            case "review-security":
                return Done(Loop.RunReview(Workspace));
            case "cards":
            case "plan-run":
                return await RunTurn(string.IsNullOrWhiteSpace(args) ? "Implement the cards in docs/ in dependency order." : args, null);
            case "worker":
                return Done(string.IsNullOrWhiteSpace(args) ? "Usage: /worker <task>" : "NotRun: worker script is missing.");
            case "projects":
                return Done(string.IsNullOrWhiteSpace(args) ? "Usage: /projects <thread title> | <thread title>" : $"Proposed threads: {args}.");
            case "onboard":
                return Done($"Onboard:\nWorkspace: {Workspace}\nModel: {_llm?["model"]}");
            default:
                return null;
        }
    }

    private static (string Command, string Args)? ParseSlash(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith('/')) return null;
        var parts = trimmed[1..].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        return (parts[0].ToLowerInvariant(), parts.Length > 1 ? parts[1] : "");
    }
}
