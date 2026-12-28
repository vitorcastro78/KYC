using System.Text.Json.Nodes;
using Kortexio.CodeForge.Harness;

if (args.Length == 0)
{
    Console.Error.WriteLine("NotRun: need run|chat|settings|serve");
    return 2;
}

var cmd = args[0];
string Flag(string name)
{
    var idx = Array.IndexOf(args, name);
    return idx >= 0 && idx + 1 < args.Length ? args[idx + 1] : "";
}

if (cmd == "run")
{
    var maxSteps = int.TryParse(Flag("--max-steps"), out var parsedMax) ? parsedMax : 30;
    var hardCap = int.TryParse(Flag("--hard-cap"), out var parsedCap) ? parsedCap : 100;
    var home = Flag("--home");
    var weakFlag = Flag("--weak");
    var result = await Loop.RunAgent(
        Flag("--workspace"),
        Flag("--task"),
        new JsonObject
        {
            ["baseUrl"] = Flag("--base-url"),
            ["model"] = Flag("--model"),
            ["apiKey"] = string.IsNullOrEmpty(Flag("--api-key")) ? Environment.GetEnvironmentVariable("CODEFORGE_API_KEY") ?? "" : Flag("--api-key"),
            ["provider"] = "openai",
        },
        mode: string.IsNullOrEmpty(Flag("--mode")) ? "agent" : Flag("--mode"),
        maxSteps: maxSteps,
        hardCap: hardCap,
        home: string.IsNullOrEmpty(home) ? null : home,
        weak: weakFlag != "off");
    var json = result.ToJsonString();
    var outPath = Flag("--out");
    if (!string.IsNullOrEmpty(outPath)) File.WriteAllText(outPath, json);
    Console.WriteLine(json);
    return result["loopExit"]?.GetValue<string>() == "done" ? 0 : 1;
}
if (cmd == "chat")
{
    var session = new ChatSession(Flag("--workspace"), home: string.IsNullOrEmpty(Flag("--home")) ? null : Flag("--home"), connectMcp: false);
    session.Open();
    var result = await session.Send(Flag("--text"));
    session.Close();
    Console.WriteLine(result.ToJsonString());
    return result["loopExit"]?.GetValue<string>() == "done" ? 0 : 1;
}
if (cmd == "parity-tools")
{
    var home = Flag("--home");
    if (!string.IsNullOrEmpty(home)) Environment.SetEnvironmentVariable("CODEFORGE_HOME", home);
    var names = ToolSurface.AnnouncedNames(
        string.IsNullOrEmpty(Flag("--mode")) ? "agent" : Flag("--mode"),
        Flag("--workspace"),
        Flag("--weak") != "off",
        toolGroups: null,
        mcpAvailable: false,
        chatSession: args.Contains("--chat"),
        model: Flag("--model")).OrderBy(n => n).ToList();
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(names));
    return 0;
}
if (cmd == "settings")
{
    Console.WriteLine(new Settings().GetState().ToJsonString());
    return 0;
}
if (cmd == "parity-write")
{
    var home = Flag("--home");
    var workspace = Flag("--workspace");
    var title = string.IsNullOrEmpty(Flag("--title")) ? "ParityDotnetTitle" : Flag("--title");
    Environment.SetEnvironmentVariable("CODEFORGE_HOME", home);
    StateDb.Close();
    var settings = new Settings();
    settings.Open();
    settings.Save(JsonNode.Parse("""
        {"servers":[{"id":"parity-dn","name":"Parity Dotnet","kind":"openai","baseUrl":"http://127.0.0.1:9/v1","models":["parity-model"],"enabled":true,"apiKey":"parity-dotnet-key"}],"activeServerId":"parity-dn","activeModel":"parity-model","mcpServers":[]}
        """) as JsonObject ?? new JsonObject());
    var store = new SessionStore();
    var session = store.Create(title, "parity-model", "parity-dn", "agent", workspace);
    store.Rename(session["id"]!.GetValue<string>(), title);
    store.AppendMessage(session["id"]!.GetValue<string>(), "user", title);
    Console.WriteLine(new JsonObject { ["sessionId"] = session["id"]!.GetValue<string>(), ["title"] = title }.ToJsonString());
    StateDb.Close();
    return 0;
}
if (cmd == "serve")
{
    var host = string.IsNullOrEmpty(Flag("--host")) ? "127.0.0.1" : Flag("--host");
    var port = int.TryParse(Flag("--port"), out var p) ? p : 8789;
    var server = new HttpServer(host, port);
    server.Start();
    Console.WriteLine($"codeforge-harness dotnet listening on http://{host}:{port}");
    await Task.Delay(Timeout.Infinite);
    return 0;
}
Console.Error.WriteLine($"NotRun: unknown command {cmd}");
return 2;
