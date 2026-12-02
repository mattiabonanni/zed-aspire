using System.Text;
using System.Text.Json.Nodes;

namespace AspireDebugHelper.Tests;

public sealed class ParentSessionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "parent-session-" + Guid.NewGuid().ToString("N"));

    public ParentSessionTests() => Directory.CreateDirectory(Path.Combine(_root, "App.AppHost", "Properties"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static byte[] Frame(string json) =>
        Encoding.UTF8.GetBytes($"Content-Length: {Encoding.UTF8.GetByteCount(json)}\r\n\r\n{json}");

    [Fact]
    public async Task Launch_UnexpectedFailure_AnswersWithAnError()
    {
        File.WriteAllText(Path.Combine(_root, "App.AppHost", "App.AppHost.csproj"), """<Project Sdk="Aspire.AppHost.Sdk/17.0.0"></Project>""");
        File.WriteAllText(Path.Combine(_root, "App.AppHost", "Properties", "launchSettings.json"), "{ not json");
        var input = new MemoryStream(Frame("""{"seq":1,"type":"request","command":"launch","arguments":{}}"""));
        var output = new MemoryStream();

        await new ParentSession(new Dap(input, output), _root, new SessionRegistry(), () => { }).Run()
            .WaitAsync(TimeSpan.FromSeconds(10));

        output.Position = 0;
        var response = (await new Dap(output, Stream.Null).Read())!;
        Assert.Equal("launch", (string?)response["command"]);
        Assert.False((bool)response["success"]!);
        Assert.StartsWith("Aspire launch failed: ", (string?)response["message"]);
    }
}
