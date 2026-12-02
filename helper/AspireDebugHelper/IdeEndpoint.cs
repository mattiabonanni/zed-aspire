using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AspireDebugHelper;

/// <summary>The HTTP + WebSocket endpoint Aspire's orchestrator uses to launch projects and receive notifications.</summary>
sealed class IdeEndpoint : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<WebSocket, byte> _subscribers = new();
    private readonly SemaphoreSlim _sendLock = new(1); // a WebSocket supports one send at a time

    public int Port { get; }

    private IdeEndpoint(WebApplication app, int port) => (_app, Port) = (app, port);

    // createSession returns the new session id; stopSession returns false when the id is unknown.
    public static async Task<IdeEndpoint> Start(string token, Func<ProjectLaunch, Task<string>> createSession,
                                                Func<string, Task<bool>> stopSession)
    {
        // DCP calls "localhost:<port>"; Kestrel can't bind localhost to port 0, so grab a free port first.
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        var web = WebApplication.CreateSlimBuilder();
        web.WebHost.UseUrls($"http://localhost:{port}");
        web.Logging.ClearProviders();
        var app = web.Build();
        var endpoint = new IdeEndpoint(app, port);

        app.UseWebSockets();
        app.Use(async (ctx, next) =>
        {
            Log.Write($"dcp -> {ctx.Request.Method} {ctx.Request.Path}{ctx.Request.QueryString}");
            if (ctx.Request.Headers.Authorization != $"Bearer {token}") { ctx.Response.StatusCode = 401; return; }
            await next();
        });
        app.MapGet("/info", () => Results.Json(AppHostEnvironment.Info()));
        app.MapGet("/run_session/notify", async ctx =>
        {
            var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            endpoint._subscribers[ws] = 0;
            var buffer = new byte[1024];
            try
            {
                while (ws.State == WebSocketState.Open
                       && (await ws.ReceiveAsync(buffer, ctx.RequestAborted)).MessageType != WebSocketMessageType.Close) { }
            }
            catch (Exception e) when (e is WebSocketException or OperationCanceledException) { }
            endpoint._subscribers.TryRemove(ws, out _);
        });
        app.MapPut("/run_session", async ctx =>
        {
            string id;
            try
            {
                var request = await JsonNode.ParseAsync(ctx.Request.Body) ?? throw new HelperException("The run session request body is empty.");
                id = await createSession(RunSessions.Parse(request));
            }
            catch (Exception e) when (e is HelperException or JsonException or InvalidOperationException or FormatException)
            {
                ctx.Response.StatusCode = 400;
                await ctx.Response.WriteAsJsonAsync(new JsonObject
                {
                    ["error"] = new JsonObject { ["code"] = "BadRequest", ["message"] = e.Message },
                });
                return;
            }
            ctx.Response.StatusCode = 201;
            ctx.Response.Headers.Location = $"http://localhost:{port}/run_session/{id}";
        });
        app.MapDelete("/run_session/{id}", async (string id) =>
            await stopSession(id) ? Results.Ok() : Results.NoContent());

        await app.StartAsync();
        return endpoint;
    }

    public async Task Notify(JsonObject notification)
    {
        var bytes = Encoding.UTF8.GetBytes(notification.ToJsonString());
        await _sendLock.WaitAsync();
        try
        {
            foreach (var ws in _subscribers.Keys)
            {
                if (ws.State != WebSocketState.Open) { _subscribers.TryRemove(ws, out _); continue; }
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await ws.SendAsync(bytes, WebSocketMessageType.Text, true, timeout.Token); }
                catch (Exception e) when (e is WebSocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
                {
                    // Dead or stuck subscriber: drop it so it can't block or break later notifications.
                    _subscribers.TryRemove(ws, out _);
                    ws.Abort();
                }
            }
        }
        finally { _sendLock.Release(); }
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
