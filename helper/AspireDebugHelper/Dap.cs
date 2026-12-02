using System.Text;
using System.Text.Json.Nodes;

namespace AspireDebugHelper;

// Minimal DAP framing: "Content-Length: N\r\n\r\n<json>".
internal sealed class Dap(Stream input, Stream output)
{
    readonly SemaphoreSlim writeLock = new(1, 1);
    readonly HashSet<int> swallowed = [];
    int seq = 1_000_000; // our own requests/events; far from the peers' seq numbers

    public async Task<JsonObject?> Read()
    {
        int length = -1;
        while (true)
        {
            var line = await ReadLine();
            if (line is null) return null;
            if (line.Length == 0) break;
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(line[15..].Trim());
        }
        var buf = new byte[length];
        await input.ReadExactlyAsync(buf);
        return JsonNode.Parse(buf)!.AsObject();
    }

    async Task<string?> ReadLine()
    {
        var sb = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            if (await input.ReadAsync(one) == 0) return null;
            if (one[0] == '\n') return sb.ToString().TrimEnd('\r');
            sb.Append((char)one[0]);
        }
    }

    public async Task Send(JsonObject msg)
    {
        var body = Encoding.UTF8.GetBytes(msg.ToJsonString());
        await writeLock.WaitAsync();
        try
        {
            await output.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
            await output.WriteAsync(body);
            await output.FlushAsync();
        }
        finally { writeLock.Release(); }
    }

    public Task Respond(JsonObject req, JsonNode? body) => Send(new JsonObject
    {
        ["seq"] = Interlocked.Increment(ref seq), ["type"] = "response", ["request_seq"] = (int)req["seq"]!,
        ["success"] = true, ["command"] = (string)req["command"]!, ["body"] = body,
    });

    public Task RespondError(JsonObject req, string message) => Send(new JsonObject
    {
        ["seq"] = Interlocked.Increment(ref seq), ["type"] = "response", ["request_seq"] = (int)req["seq"]!,
        ["success"] = false, ["command"] = (string)req["command"]!, ["message"] = message,
    });

    public Task Event(string name, JsonNode? body = null) => Send(new JsonObject
    {
        ["seq"] = Interlocked.Increment(ref seq), ["type"] = "event", ["event"] = name, ["body"] = body,
    });

    public Task Request(string command, JsonNode arguments, bool swallowResponse = false)
    {
        var s = Interlocked.Increment(ref seq);
        if (swallowResponse) lock (swallowed) swallowed.Add(s);
        return Send(new JsonObject { ["seq"] = s, ["type"] = "request", ["command"] = command, ["arguments"] = arguments });
    }

    // Responses to requests we sent ourselves (not Zed) must not be relayed to Zed.
    public bool IsSwallowed(JsonObject m)
    {
        if ((string?)m["type"] != "response") return false;
        lock (swallowed) return swallowed.Remove((int)m["request_seq"]!);
    }
}
