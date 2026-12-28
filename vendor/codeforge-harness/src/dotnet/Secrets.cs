using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kortexio.CodeForge.Harness;

public static class Secrets
{
    public static JsonObject Read()
    {
        try
        {
            var text = File.ReadAllText(Paths.SecretsFile());
            return JsonNode.Parse(text) as JsonObject ?? new JsonObject();
        }
        catch
        {
            return new JsonObject();
        }
    }

    public static void Write(JsonObject data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Paths.SecretsFile())!);
        var tmp = Paths.SecretsFile() + $".{Environment.ProcessId}.tmp";
        File.WriteAllText(tmp, data.ToJsonString());
        File.Move(tmp, Paths.SecretsFile(), overwrite: true);
    }

    public static string ServerApiKey(string serverId)
    {
        var servers = Read()["servers"] as JsonObject;
        return servers?[serverId]?["apiKey"]?.GetValue<string>()?.Trim() ?? "";
    }
}
