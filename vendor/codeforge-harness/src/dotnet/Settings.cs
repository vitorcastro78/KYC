using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kortexio.CodeForge.Harness;

public sealed class Settings
{
    private JsonObject? _state;

    public JsonObject Open()
    {
        Paths.EnsureHomeLayout();
        if (File.Exists(Paths.SettingsFile()))
        {
            _state = JsonNode.Parse(File.ReadAllText(Paths.SettingsFile())) as JsonObject ?? Empty();
        }
        else
        {
            _state = Empty();
        }
        return GetState();
    }

    public JsonObject GetState()
    {
        if (_state is null) Open();
        var state = JsonNode.Parse(_state!.ToJsonString()) as JsonObject ?? Empty();
        var secrets = Secrets.Read();
        if (state["servers"] is JsonArray servers)
        {
            foreach (var node in servers)
            {
                if (node is not JsonObject server) continue;
                var id = server["id"]?.GetValue<string>() ?? "";
                var key = secrets["servers"]?[id]?["apiKey"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(key)) server["apiKey"] = key;
            }
        }
        return state;
    }

    public void Save(JsonObject state)
    {
        Paths.EnsureHomeLayout();
        var secrets = Secrets.Read();
        var vaultServers = secrets["servers"] as JsonObject ?? new JsonObject();
        if (state["servers"] is JsonArray servers)
        {
            foreach (var node in servers)
            {
                if (node is not JsonObject server) continue;
                var key = server["apiKey"]?.GetValue<string>()?.Trim();
                var id = server["id"]?.GetValue<string>() ?? "";
                if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(id))
                {
                    vaultServers[id] = new JsonObject { ["apiKey"] = key };
                }
            }
        }
        secrets["servers"] = vaultServers;
        Secrets.Write(secrets);
        var persisted = Strip(state);
        File.WriteAllText(Paths.SettingsFile(), persisted.ToJsonString());
        _state = persisted;
    }

    public JsonObject ActiveLlm()
    {
        var state = GetState();
        var activeId = state["activeServerId"]?.GetValue<string>();
        JsonObject? server = null;
        if (state["servers"] is JsonArray servers)
        {
            foreach (var node in servers)
            {
                if (node is JsonObject obj && obj["id"]?.GetValue<string>() == activeId && obj["enabled"]?.GetValue<bool>() != false)
                {
                    server = obj;
                    break;
                }
            }
        }
        if (server is null || string.IsNullOrWhiteSpace(server["baseUrl"]?.GetValue<string>()))
        {
            throw new InvalidOperationException("NotRun: no usable active server");
        }
        var models = server["models"] as JsonArray;
        var model = state["activeModel"]?.GetValue<string>() ?? models?[0]?.GetValue<string>() ?? "";
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException($"NotRun: no model selected on server {server["name"]}");
        }
        var apiKey = server["apiKey"]?.GetValue<string>()?.Trim();
        if (string.IsNullOrEmpty(apiKey)) apiKey = Secrets.ServerApiKey(server["id"]!.GetValue<string>());
        if (string.IsNullOrEmpty(apiKey)) apiKey = Environment.GetEnvironmentVariable("CODEFORGE_API_KEY") ?? "";
        return new JsonObject
        {
            ["server"] = server.DeepClone(),
            ["model"] = model,
            ["apiKey"] = apiKey,
        };
    }

    public JsonArray McpServers()
    {
        var state = GetState();
        var result = new JsonArray();
        if (state["mcpServers"] is JsonArray arr)
        {
            foreach (var node in arr)
            {
                if (node is JsonObject obj && obj["enabled"]?.GetValue<bool>() != false)
                {
                    result.Add(obj.DeepClone());
                }
            }
        }
        return result;
    }

    private static JsonObject Empty() => new()
    {
        ["servers"] = new JsonArray(),
        ["activeServerId"] = null,
        ["activeModel"] = null,
        ["mcpServers"] = new JsonArray(),
    };

    private static JsonObject Strip(JsonObject state)
    {
        var clone = JsonNode.Parse(state.ToJsonString()) as JsonObject ?? Empty();
        if (clone["servers"] is JsonArray servers)
        {
            foreach (var node in servers)
            {
                if (node is JsonObject server) server.Remove("apiKey");
            }
        }
        if (clone["mcpServers"] is JsonArray mcp)
        {
            foreach (var node in mcp)
            {
                if (node is JsonObject row)
                {
                    row.Remove("apiKey");
                    row.Remove("env");
                    row.Remove("headers");
                }
            }
        }
        return clone;
    }
}
