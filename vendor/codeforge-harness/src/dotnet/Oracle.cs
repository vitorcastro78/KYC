using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Kortexio.CodeForge.Harness;

public static class Oracle
{
    public static JsonObject? Detect(string workspace)
    {
        var path = Paths.OracleFile(workspace);
        if (!File.Exists(path)) return null;
        try
        {
            var raw = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (raw is null) return null;
            var commands = new JsonArray();
            if (raw["commands"] is JsonArray arr)
            {
                foreach (var item in arr)
                {
                    var text = item?.GetValue<string>()?.Trim();
                    if (!string.IsNullOrEmpty(text)) commands.Add(text);
                }
            }
            else if (!string.IsNullOrWhiteSpace(raw["command"]?.GetValue<string>()))
            {
                commands.Add(raw["command"]!.GetValue<string>().Trim());
            }
            if (commands.Count > 0) return new JsonObject { ["commands"] = commands };
            var none = raw["none"]?.GetValue<string>()?.Trim();
            if (!string.IsNullOrEmpty(none)) return new JsonObject { ["commands"] = new JsonArray(), ["none"] = none };
            return null;
        }
        catch
        {
            return null;
        }
    }

    public static void Write(string workspace, IEnumerable<string>? commands = null, string? none = null)
    {
        var path = Paths.OracleFile(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        JsonObject body;
        var list = commands?.Where(c => !string.IsNullOrWhiteSpace(c)).ToArray() ?? [];
        if (list.Length > 0)
        {
            var arr = new JsonArray();
            foreach (var c in list) arr.Add(c);
            body = new JsonObject { ["commands"] = arr };
        }
        else
        {
            if (string.IsNullOrWhiteSpace(none)) throw new InvalidOperationException("NotRun: oracle none requires a reason");
            body = new JsonObject { ["none"] = none.Trim() };
        }
        File.WriteAllText(path, body.ToJsonString() + "\n");
    }

    public static JsonObject Run(string workspace)
    {
        var cfg = Detect(workspace);
        if (cfg is null)
        {
            return new JsonObject { ["ok"] = false, ["output"] = "NotRun: oracle.json is missing" };
        }
        if (!string.IsNullOrWhiteSpace(cfg["none"]?.GetValue<string>()))
        {
            return new JsonObject { ["ok"] = true, ["output"] = cfg["none"]!.GetValue<string>(), ["none"] = cfg["none"]!.GetValue<string>() };
        }
        var output = new List<string>();
        foreach (var node in cfg["commands"] as JsonArray ?? [])
        {
            var command = node?.GetValue<string>() ?? "";
            var psi = new ProcessStartInfo
            {
                FileName = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh",
                Arguments = OperatingSystem.IsWindows() ? $"/c {command}" : $"-c \"{command.Replace("\"", "\\\"")}\"",
                WorkingDirectory = workspace,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var proc = Process.Start(psi)!;
            var text = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
            proc.WaitForExit(120_000);
            output.Add(text);
            if (proc.ExitCode != 0)
            {
                return new JsonObject { ["ok"] = false, ["output"] = string.Join("\n", output) };
            }
        }
        return new JsonObject { ["ok"] = true, ["output"] = string.Join("\n", output) };
    }
}
