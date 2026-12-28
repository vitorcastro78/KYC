using System.Text.Json.Nodes;

namespace Kortexio.CodeForge.Harness;

public static class Loop
{
    public static JsonArray LoadAgentTools()
    {
        var path = Path.Combine(Paths.ContractDir(), "agent-tools.json");
        return JsonNode.Parse(File.ReadAllText(path)) as JsonArray ?? [];
    }

    public static async Task<JsonObject> RunAgent(
        string workspace,
        string task,
        JsonObject llm,
        JsonArray? history = null,
        string mode = "agent",
        int maxSteps = 30,
        int hardCap = 100,
        string? sessionId = null,
        Func<bool>? cancelled = null,
        Func<List<string>>? drainSteering = null,
        Func<JsonObject, string?>? onAskUser = null,
        Func<JsonObject, JsonObject>? onApproval = null,
        bool humanInLoop = false,
        Action<JsonObject>? onActivity = null,
        JsonArray? mcpTools = null,
        CancellationToken cancel = default,
        string? home = null,
        bool weak = true,
        bool chatSession = false,
        int depth = 0)
    {
        var resolvedHome = string.IsNullOrWhiteSpace(home)
            ? (SessionScope.Current?.Home ?? Paths.HomeRoot())
            : home;
        using (SessionScope.Enter(resolvedHome, workspace, sessionId))
        {
            return await RunAgentInSession(workspace, task, llm, history, mode, maxSteps, hardCap, sessionId, cancelled, drainSteering, onAskUser, onApproval, humanInLoop, onActivity, mcpTools, cancel, weak, chatSession, depth);
        }
    }

    private static async Task<JsonObject> RunAgentInSession(
        string workspace,
        string task,
        JsonObject llm,
        JsonArray? history,
        string mode,
        int maxSteps,
        int hardCap,
        string? sessionId,
        Func<bool>? cancelled,
        Func<List<string>>? drainSteering,
        Func<JsonObject, string?>? onAskUser,
        Func<JsonObject, JsonObject>? onApproval,
        bool humanInLoop,
        Action<JsonObject>? onActivity,
        JsonArray? mcpTools,
        CancellationToken cancel,
        bool weak,
        bool chatSession,
        int depth)
    {
        if (!Directory.Exists(workspace)) throw new InvalidOperationException($"NotRun: workspace not found: {workspace}");
        if (string.IsNullOrWhiteSpace(task)) throw new InvalidOperationException("NotRun: task is empty");
        var host = new ToolHost(workspace, sessionId, mode, onApproval, onAskUser, unattended: !humanInLoop || onApproval is null);
        host.McpTools = mcpTools ?? [];
        host.Llm = llm;
        host.Weak = weak;
        host.Depth = depth;
        host.HumanInLoop = humanInLoop;
        var names = ToolSurface.AnnouncedNames(
            mode,
            workspace,
            weak,
            toolGroups: null,
            mcpAvailable: host.McpTools.Count > 0,
            chatSession: chatSession || humanInLoop,
            model: llm["model"]?.GetValue<string>() ?? "");
        var tools = Skills.ApplyCatalog(ToolSurface.FilterSchemas(LoadAgentTools(), names), workspace);
        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = SystemPrompt(workspace, mode, llm["model"]?.GetValue<string>() ?? "", names, weak) },
        };
        foreach (var item in history ?? [])
        {
            if (item is JsonObject msg) messages.Add(msg.DeepClone());
        }
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = task });
        var toolLog = new JsonArray();
        var loopExit = "budget";
        var reply = "";
        var steps = 0;
        var budget = Math.Min(maxSteps, hardCap);
        (string Action, string Output, string Summary) DecideSubmit(JsonObject args, ToolHost host)
        {
            var summary = args["summary"]?.GetValue<string>()?.Trim();
            if (string.IsNullOrEmpty(summary)) summary = "(no summary)";
            var verified = args["verified"]?.GetValue<bool>() == true;
            if (!verified)
            {
                return ("continue", "verified=false — keep working until requirements are met, then call submit_and_exit with verified=true", summary);
            }
            if (host.Writes <= 0)
            {
                if (!humanInLoop && mode == "agent")
                {
                    return ("continue", "verified=true but no files were written this turn — keep working until the task is done", summary);
                }
                return ("done", $"Accepted. Turn complete.\n{summary}", summary);
            }
            var cfg = Oracle.Detect(workspace);
            if (cfg is null)
            {
                return ("continue", "files changed and no verification command is recorded — call set_verify_command first", summary);
            }
            if (!string.IsNullOrWhiteSpace(cfg["none"]?.GetValue<string>()))
            {
                return ("done", $"Accepted. Turn complete.\n{summary}", summary);
            }
            var verdict = Oracle.Run(workspace);
            if (verdict["ok"]?.GetValue<bool>() != true)
            {
                return ("continue", "verified=true but build/test is not green", summary);
            }
            return ("done", $"Accepted. Turn complete.\n{summary}", summary);
        }
        while (steps < budget)
        {
            if (cancelled?.Invoke() == true || cancel.IsCancellationRequested)
            {
                loopExit = "cancelled";
                break;
            }
            foreach (var note in drainSteering?.Invoke() ?? [])
            {
                messages.Add(new JsonObject { ["role"] = "user", ["content"] = note });
            }
            if (messages.Count > 24)
            {
                var compacted = new JsonArray { messages[0]!.DeepClone(), new JsonObject { ["role"] = "user", ["content"] = "Compacted earlier turns. Continue from the latest tool results and remaining work." } };
                foreach (var node in messages.Skip(Math.Max(1, messages.Count - 8))) compacted.Add(node!.DeepClone());
                messages = compacted;
            }
            JsonObject result;
            try
            {
                result = await Llm.ChatComplete(
                    llm["baseUrl"]?.GetValue<string>() ?? "",
                    llm["model"]?.GetValue<string>() ?? "",
                    messages,
                    tools,
                    llm["apiKey"]?.GetValue<string>() ?? "",
                    llm["provider"]?.GetValue<string>() ?? "openai",
                    cancel);
            }
            catch (OperationCanceledException)
            {
                loopExit = "cancelled";
                break;
            }
            catch (Exception ex)
            {
                loopExit = cancelled?.Invoke() == true ? "cancelled" : "error";
                reply = ex.Message;
                break;
            }
            steps++;
            var calls = Llm.ParseToolCalls(result);
            var content = result["content"]?.GetValue<string>() ?? "";
            if (calls.Count > 0)
            {
                messages.Add(new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = content,
                    ["tool_calls"] = result["tool_calls"]?.DeepClone() ?? new JsonArray(),
                });
                string? submittedSummary = null;
                foreach (var call in calls)
                {
                    string output;
                    if (call.Name == "submit_and_exit")
                    {
                        var decision = DecideSubmit(call.Args, host);
                        output = decision.Output;
                        if (decision.Action == "done") submittedSummary = decision.Summary;
                    }
                    else
                    {
                        output = host.Execute(call.Name, call.Args);
                    }
                    toolLog.Add($"{call.Name}: {output[..Math.Min(200, output.Length)]}");
                    onActivity?.Invoke(new JsonObject { ["kind"] = "tool", ["label"] = call.Name, ["detail"] = output, ["toolStatus"] = "done" });
                    messages.Add(new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = call.Id,
                        ["name"] = call.Name,
                        ["content"] = output,
                    });
                }
                if (submittedSummary != null)
                {
                    reply = submittedSummary;
                    loopExit = "done";
                    break;
                }
                var note = host.VerifyAfterWrites();
                if (note != null) messages.Add(new JsonObject { ["role"] = "user", ["content"] = note });
                continue;
            }
            reply = content;
            if (host.Writes > 0)
            {
                messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = content });
                messages.Add(new JsonObject { ["role"] = "user", ["content"] = "Open work remains. Call submit_and_exit with verified=true after the oracle is green or recorded none." });
                continue;
            }
            loopExit = "done";
            break;
        }
        if (loopExit == "budget" && string.IsNullOrEmpty(reply))
        {
            reply = "Stopped at the step budget.";
        }
        if (sessionId != null)
        {
            Memory.WriteStatus(workspace, new JsonObject
            {
                ["objective"] = task,
                ["stoppedAt"] = reply,
                ["next"] = loopExit == "budget" ? "Continue the unfinished work." : "",
                ["outcome"] = loopExit == "budget" ? "max-steps" : loopExit,
                ["sessionId"] = sessionId,
                ["source"] = "harness",
                ["files"] = new JsonArray(),
            });
        }
        return new JsonObject
        {
            ["loopExit"] = loopExit,
            ["reply"] = reply,
            ["toolLog"] = toolLog,
            ["workspace"] = workspace,
            ["model"] = llm["model"]?.DeepClone(),
            ["steps"] = steps,
        };
    }

    public static string RunReview(string workspace)
    {
        var findings = new List<string>();
        foreach (var file in Directory.EnumerateFiles(workspace, "*", SearchOption.AllDirectories))
        {
            var ext = Path.GetExtension(file);
            if (ext is not (".py" or ".ts" or ".js" or ".cs")) continue;
            var text = File.ReadAllText(file);
            if (text.Contains("TODO") || text.Contains("FIXME"))
            {
                findings.Add($"- {Path.GetRelativePath(workspace, file).Replace('\\', '/')}: TODO/FIXME left in source");
            }
            if (findings.Count >= 8) break;
        }
        var report = "# BUGS\n\n" + (findings.Count == 0 ? "No confirmed findings." : string.Join("\n", findings)) + "\n";
        File.WriteAllText(Path.Combine(workspace, "BUGS.md"), report);
        return report;
    }

    private static string SystemPrompt(string workspace, string mode, string model, HashSet<string> names, bool weak)
    {
        return string.Join("\n", new[]
        {
            "You are CodeForge Agent, a coding agent inside a VS Code-based IDE on Windows.",
            $"Workspace root: {workspace}",
            "Paths are relative to the workspace root.",
            ToolContract.Build(names, weak),
            "Do not ask the user for API keys already configured in CodeForge settings; never paste secrets into the chat.",
            "The user reads `content`, not your planning. Put chain-of-thought and plans in the thinking channel (or <think>). While calling tools, `content` is at most a few sentences of progress for the user — no checklists, no file-by-file homework, no tool names, no \"stop reason\". When you are done, `content` is the answer.",
            "If the context does not support an API, version, or external behavior, call web_search with a more specific query and web_fetch a result. Do not fill that gap from memory.",
            "Long-running servers hand off to the Agent Terminal after startup.",
            "Call `skill` for playbooks. Use todo_write for multi-step work.",
            weak ? "For a focused lookup, call retrieve with the symptom or symbol, then read each hit file once." : "",
            "On tool rounds call tools directly (/no_think). Call `think` before a non-obvious next action; it has no side effects.",
            "Verification: this workspace's build/test commands live in .CodeForge/oracle.json. If none are recorded, find how the project builds and tests (README, CI config, build files) and record them with set_verify_command. The IDE runs them after writes and when you finish; done when green. If blocked, reply `blocked: <reason>`.",
            "When you finish writes, the oracle in .CodeForge/oracle.json decides done. done with a red oracle is a failure.",
            $"Mode: {mode}",
            $"Model: {model}",
            Memory.StatusPrompt(workspace),
            Memory.LessonsPrompt(workspace),
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }
}
