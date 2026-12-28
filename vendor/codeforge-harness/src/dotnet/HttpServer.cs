using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Kortexio.CodeForge.Harness;

public sealed class HttpServer
{
    private readonly HttpListener _listener = new();
    private readonly Dictionary<string, JsonObject> _jobs = new();
    private readonly Dictionary<string, ChatSession> _sessions = new();

    public HttpServer(string host, int port)
    {
        _listener.Prefixes.Add($"http://{host}:{port}/");
    }

    public void Start()
    {
        _listener.Start();
        _ = Task.Run(AcceptLoop);
    }

    public void Stop() => _listener.Stop();

    private async Task AcceptLoop()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { break; }
            _ = Task.Run(() => Handle(ctx));
        }
    }

    private async Task Handle(HttpListenerContext ctx)
    {
        var path = ctx.Request.Url?.AbsolutePath ?? "/";
        try
        {
            if (ctx.Request.HttpMethod == "GET" && path == "/health")
            {
                await Write(ctx, 200, new JsonObject { ["ok"] = true });
                return;
            }
            if (ctx.Request.HttpMethod == "GET" && path == "/v1/settings")
            {
                await Write(ctx, 200, new Settings().GetState());
                return;
            }
            if (ctx.Request.HttpMethod == "PUT" && path == "/v1/settings")
            {
                new Settings().Save(await Read(ctx));
                await Write(ctx, 200, new JsonObject { ["ok"] = true });
                return;
            }
            if (ctx.Request.HttpMethod == "POST" && path == "/v1/runs")
            {
                var body = await Read(ctx);
                var id = Guid.NewGuid().ToString();
                _jobs[id] = new JsonObject { ["id"] = id, ["status"] = "running" };
                await Write(ctx, 202, new JsonObject { ["id"] = id, ["status"] = "running" });
                try
                {
                    var result = await Loop.RunAgent(
                        body["workspace"]!.GetValue<string>(),
                        body["task"]!.GetValue<string>(),
                        body["llm"] as JsonObject ?? new JsonObject(),
                        home: body["codeforgeHome"]?.GetValue<string>());
                    _jobs[id] = new JsonObject { ["id"] = id, ["status"] = "done", ["result"] = result };
                }
                catch (Exception ex)
                {
                    _jobs[id] = new JsonObject { ["id"] = id, ["status"] = "error", ["error"] = ex.Message };
                }
                return;
            }
            if (ctx.Request.HttpMethod == "GET" && path.StartsWith("/v1/runs/"))
            {
                var id = path.Split('/').Last();
                await Write(ctx, _jobs.ContainsKey(id) ? 200 : 404, _jobs.GetValueOrDefault(id) ?? new JsonObject { ["error"] = "run not found" });
                return;
            }
            if (ctx.Request.HttpMethod == "POST" && path == "/v1/sessions")
            {
                var body = await Read(ctx);
                var session = new ChatSession(
                    body["workspace"]!.GetValue<string>(),
                    body["llm"] as JsonObject,
                    body["codeforgeHome"]?.GetValue<string>(),
                    connectMcp: body["connectMcp"]?.GetValue<bool>() ?? false);
                session.Open();
                _sessions[session.SessionId] = session;
                await Write(ctx, 201, new JsonObject { ["id"] = session.SessionId, ["mode"] = session.Mode });
                return;
            }
            var parts = path.Trim('/').Split('/');
            if (parts.Length >= 3 && parts[0] == "v1" && parts[1] == "sessions")
            {
                if (!_sessions.TryGetValue(parts[2], out var session))
                {
                    await Write(ctx, 404, new JsonObject { ["error"] = "session not found" });
                    return;
                }
                if (ctx.Request.HttpMethod == "GET" && parts.Length == 3)
                {
                    await Write(ctx, 200, new JsonObject { ["id"] = session.SessionId, ["mode"] = session.Mode, ["continueAvailable"] = session.ContinueAvailable });
                    return;
                }
                if (parts.Length == 4 && ctx.Request.HttpMethod == "POST")
                {
                    var body = await Read(ctx);
                    switch (parts[3])
                    {
                        case "send":
                            await Write(ctx, 200, await session.Send(body["text"]?.GetValue<string>() ?? ""));
                            return;
                        case "cancel":
                            session.Cancel();
                            await Write(ctx, 200, new JsonObject { ["ok"] = true });
                            return;
                        case "steer":
                            session.Steer(body["note"]?.GetValue<string>() ?? "");
                            await Write(ctx, 200, new JsonObject { ["ok"] = true });
                            return;
                        case "continue":
                            await Write(ctx, 200, await session.ContinueTurn());
                            return;
                    }
                }
            }
            await Write(ctx, 404, new JsonObject { ["error"] = "not found" });
        }
        catch (Exception ex)
        {
            await Write(ctx, 400, new JsonObject { ["error"] = ex.Message });
        }
    }

    private static async Task<JsonObject> Read(HttpListenerContext ctx)
    {
        using var reader = new StreamReader(ctx.Request.InputStream, ctx.Request.ContentEncoding);
        var text = await reader.ReadToEndAsync();
        return JsonNode.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text) as JsonObject ?? new JsonObject();
    }

    private static async Task Write(HttpListenerContext ctx, int status, JsonNode body)
    {
        var data = Encoding.UTF8.GetBytes(body.ToJsonString());
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.ContentLength64 = data.Length;
        await ctx.Response.OutputStream.WriteAsync(data);
        ctx.Response.Close();
    }
}
