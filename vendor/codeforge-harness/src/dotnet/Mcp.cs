using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Kortexio.CodeForge.Harness;

public static class Mcp
{
    private static readonly Dictionary<string, Process> Sessions = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, int> NextId = new(StringComparer.Ordinal);

    public static JsonArray ConnectSettings(JsonArray servers)
    {
        var tools = new JsonArray();
        foreach (var node in servers)
        {
            if (node is not JsonObject server) continue;
            if (server["enabled"]?.GetValue<bool>() == false) continue;
            var serverId = server["id"]?.GetValue<string>() ?? "";
            var command = server["command"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(command)) continue;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = command,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                };
                if (server["args"] is JsonArray args)
                {
                    foreach (var arg in args) psi.ArgumentList.Add(arg?.GetValue<string>() ?? "");
                }
                var proc = Process.Start(psi);
                if (proc is null) continue;
                Rpc(proc, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"codeforge-harness","version":"0.1.0"}}}""");
                var listed = Rpc(proc, """{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
                Sessions[serverId] = proc;
                NextId[serverId] = 3;
                var payload = JsonNode.Parse(listed) as JsonObject;
                foreach (var tool in payload?["result"]?["tools"] as JsonArray ?? [])
                {
                    if (tool is JsonObject t)
                    {
                        tools.Add(new JsonObject
                        {
                            ["serverId"] = server["id"]?.DeepClone(),
                            ["name"] = t["name"]?.DeepClone(),
                            ["description"] = t["description"]?.DeepClone() ?? "",
                        });
                    }
                }
            }
            catch
            {
                /* server failed to start */
            }
        }
        return tools;
    }

    public static string CallTool(string name, JsonObject arguments, JsonArray listed)
    {
        if (listed.Count == 0) return "NotRun: no MCP servers connected from Settings";
        JsonObject? match = null;
        foreach (var node in listed)
        {
            if (node is JsonObject row && row["name"]?.GetValue<string>() == name) match = row;
        }
        if (match is null) return $"Error: MCP tool not found: {name}";
        var serverId = match["serverId"]?.GetValue<string>() ?? "";
        if (!Sessions.TryGetValue(serverId, out var proc) || proc.HasExited)
            return $"NotRun: MCP server {serverId} is not connected";
        var id = NextId.GetValueOrDefault(serverId, 3);
        NextId[serverId] = id + 1;
        var payload = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = name, ["arguments"] = arguments.DeepClone() },
        };
        try
        {
            var raw = Rpc(proc, payload.ToJsonString());
            var parsed = JsonNode.Parse(raw) as JsonObject;
            if (parsed?["error"] != null) return $"Error: {parsed["error"]}";
            var result = parsed?["result"];
            if (result?["content"] is JsonArray content)
            {
                var texts = content.OfType<JsonObject>().Select(item => item["text"]?.GetValue<string>() ?? item.ToJsonString());
                return string.Join("\n", texts);
            }
            return result?.ToJsonString() ?? raw;
        }
        catch (Exception ex)
        {
            return $"NotRun: MCP call failed: {ex.Message}";
        }
    }

    private static string Rpc(Process proc, string json)
    {
        proc.StandardInput.WriteLine(json);
        proc.StandardInput.Flush();
        var line = proc.StandardOutput.ReadLine();
        if (string.IsNullOrEmpty(line)) throw new InvalidOperationException("MCP server closed the pipe");
        return line;
    }
}
