using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace AspireDebugHelper.Tests;

public sealed class IdeEndpointTests : IAsyncLifetime
{
    private const string Token = "secret";
    private readonly List<ProjectLaunch> _created = [];
    private readonly HttpClient _http = new();
    private IdeEndpoint _endpoint = null!;

    public async Task InitializeAsync()
    {
        _endpoint = await IdeEndpoint.Start(Token,
            launch => { _created.Add(launch); return Task.FromResult("abc123"); },
            id => Task.FromResult(id == "abc123"));
        _http.BaseAddress = new Uri($"http://localhost:{_endpoint.Port}");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _endpoint.DisposeAsync();
    }

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    private const string RunSessionBody = """
        {"launch_configurations":[{"type":"project","project_path":"/src/Sample.Api/Sample.Api.csproj","launch_profile":"https"}],
         "env":[{"name":"A","value":"1"}],"args":["--x"]}
        """;

    [Fact]
    public async Task MissingToken_Returns401()
    {
        using var anonymous = new HttpClient { BaseAddress = _http.BaseAddress };

        var response = await anonymous.GetAsync("/info?api-version=2025-10-01");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Info_ReturnsExactCapabilities()
    {
        var body = await _http.GetStringAsync("/info?api-version=2025-10-01");

        Assert.Equal("""{"protocols_supported":["2024-03-03","2024-04-23","2025-10-01"],"supported_launch_configurations":["project"]}""", body);
    }

    [Fact]
    public async Task PutRunSession_CallsCreateSessionAndReturnsLocation()
    {
        var response = await _http.PutAsync("/run_session?api-version=2025-10-01", Json(RunSessionBody));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal($"http://localhost:{_endpoint.Port}/run_session/abc123", response.Headers.Location!.ToString());
        Assert.Equal("/src/Sample.Api/Sample.Api.csproj", Assert.Single(_created).ProjectPath);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("""{"launch_configurations":[]}""")]
    public async Task PutRunSession_InvalidBody_Returns400WithErrorJson(string body)
    {
        var response = await _http.PutAsync("/run_session", Json(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["error"]!;
        Assert.Equal("BadRequest", (string?)error["code"]);
        Assert.False(string.IsNullOrEmpty((string?)error["message"]));
        Assert.Empty(_created);
    }

    [Fact]
    public async Task DeleteRunSession_Known200_Unknown204()
    {
        Assert.Equal(HttpStatusCode.OK, (await _http.DeleteAsync("/run_session/abc123?api-version=2025-10-01")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _http.DeleteAsync("/run_session/nope")).StatusCode);
    }

    [Fact]
    public async Task Notify_ReachesWebSocketSubscriber()
    {
        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Authorization", $"Bearer {Token}");
        await ws.ConnectAsync(new Uri($"ws://localhost:{_endpoint.Port}/run_session/notify?api-version=2025-10-01"), default);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // The server registers the subscriber just after the handshake completes, so retry until it has.
        var receive = ReceiveText(ws, timeout.Token);
        while (!receive.IsCompleted)
        {
            await _endpoint.Notify(new JsonObject { ["notification_type"] = "sessionTerminated", ["session_id"] = "x" });
            await Task.WhenAny(receive, Task.Delay(50, timeout.Token));
        }

        Assert.Equal("""{"notification_type":"sessionTerminated","session_id":"x"}""", await receive);
    }

    [Fact]
    public async Task Notify_ConcurrentCalls_AllReachSubscriber()
    {
        using var ws = new ClientWebSocket();
        ws.Options.SetRequestHeader("Authorization", $"Bearer {Token}");
        await ws.ConnectAsync(new Uri($"ws://localhost:{_endpoint.Port}/run_session/notify"), default);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // Wait until the subscriber is registered (it is, once a warm-up message arrives).
        var first = ReceiveText(ws, timeout.Token);
        while (!first.IsCompleted)
        {
            await _endpoint.Notify(new JsonObject { ["session_id"] = "warmup" });
            await Task.WhenAny(first, Task.Delay(50, timeout.Token));
        }

        const int count = 500;
        await Task.WhenAll(Enumerable.Range(0, count).Select(i =>
            Task.Run(() => _endpoint.Notify(new JsonObject { ["session_id"] = $"s{i}" }))));

        var seen = new HashSet<string>();
        while (seen.Count < count)
        {
            var id = (string)JsonNode.Parse(await ReceiveText(ws, timeout.Token))!["session_id"]!;
            if (id != "warmup") seen.Add(id);
        }
        Assert.Equal(count, seen.Count);
    }

    [Fact]
    public async Task Notify_AfterSubscriberDisconnected_StillReachesLiveSubscriber()
    {
        using var dead = new ClientWebSocket();
        using var live = new ClientWebSocket();
        foreach (var ws in new[] { dead, live })
        {
            ws.Options.SetRequestHeader("Authorization", $"Bearer {Token}");
            await ws.ConnectAsync(new Uri($"ws://localhost:{_endpoint.Port}/run_session/notify"), default);
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // Both are registered once each has received a warm-up message.
        foreach (var ws in new[] { dead, live })
        {
            var warm = ReceiveText(ws, timeout.Token);
            while (!warm.IsCompleted)
            {
                await _endpoint.Notify(new JsonObject { ["session_id"] = "warmup" });
                await Task.WhenAny(warm, Task.Delay(50, timeout.Token));
            }
        }

        dead.Abort();
        for (var i = 0; i < 3; i++)
            await _endpoint.Notify(new JsonObject { ["session_id"] = "after" });

        string text;
        do text = await ReceiveText(live, timeout.Token);
        while (!text.Contains("after"));
    }

    private static async Task<string> ReceiveText(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[1024];
        var result = await ws.ReceiveAsync(buffer, ct);
        return Encoding.UTF8.GetString(buffer, 0, result.Count);
    }
}
