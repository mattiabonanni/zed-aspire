using System.Text;
using System.Text.Json.Nodes;

namespace AspireDebugHelper.Tests;

public class DapTests
{
    static byte[] Frame(string json) =>
        Encoding.UTF8.GetBytes($"Content-Length: {Encoding.UTF8.GetByteCount(json)}\r\n\r\n{json}");

    static JsonObject Parse(MemoryStream output)
    {
        output.Position = 0;
        return new Dap(output, Stream.Null).Read().GetAwaiter().GetResult()!;
    }

    [Fact]
    public async Task Read_ParsesContentLengthFramedMessage()
    {
        var dap = new Dap(new MemoryStream(Frame("{\"seq\":1,\"type\":\"request\"}")), Stream.Null);
        var msg = await dap.Read();
        Assert.Equal(1, (int)msg!["seq"]!);
    }

    [Fact]
    public async Task Read_ReturnsNullAtEndOfStream()
    {
        var dap = new Dap(new MemoryStream(), Stream.Null);
        Assert.Null(await dap.Read());
    }

    [Fact]
    public async Task Send_ThenRead_RoundTrips()
    {
        var output = new MemoryStream();
        await new Dap(Stream.Null, output).Send(new JsonObject { ["city"] = "Zürich" });
        Assert.Equal("Zürich", (string?)Parse(output)["city"]);
    }

    [Fact]
    public async Task Respond_SetsRequestSeqCommandAndSuccess()
    {
        var output = new MemoryStream();
        await new Dap(Stream.Null, output).Respond(new JsonObject { ["seq"] = 7, ["command"] = "threads" }, null);
        var msg = Parse(output);
        Assert.Equal("response", (string?)msg["type"]);
        Assert.Equal(7, (int)msg["request_seq"]!);
        Assert.Equal("threads", (string?)msg["command"]);
        Assert.True((bool)msg["success"]!);
    }

    [Fact]
    public async Task RespondError_SetsSuccessFalseAndMessage()
    {
        var output = new MemoryStream();
        await new Dap(Stream.Null, output).RespondError(new JsonObject { ["seq"] = 7, ["command"] = "launch" }, "boom");
        var msg = Parse(output);
        Assert.Equal(7, (int)msg["request_seq"]!);
        Assert.Equal("launch", (string?)msg["command"]);
        Assert.False((bool)msg["success"]!);
        Assert.Equal("boom", (string?)msg["message"]);
    }

    [Fact]
    public async Task IsSwallowed_TrueOnlyOnceForSwallowedRequest()
    {
        var output = new MemoryStream();
        var dap = new Dap(Stream.Null, output);
        await dap.Request("disconnect", new JsonObject(), swallowResponse: true);
        var seq = (int)Parse(output)["seq"]!;

        JsonObject Response(int s) => new() { ["type"] = "response", ["request_seq"] = s };
        Assert.False(dap.IsSwallowed(Response(seq + 1)));
        Assert.True(dap.IsSwallowed(Response(seq)));
        Assert.False(dap.IsSwallowed(Response(seq)));
    }
}
