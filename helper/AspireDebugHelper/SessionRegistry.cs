using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace AspireDebugHelper;

/// <summary>A project Aspire asked us to run, debugged in its own Zed child session.</summary>
sealed class RunSession(string id, string name, JsonObject launchArgs)
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    /// <summary>netcoredbg `launch` arguments that replace the child session's own.</summary>
    public JsonObject LaunchArgs { get; } = launchArgs;
    /// <summary>The child session's netcoredbg, once it has launched.</summary>
    public Dap? Debugger { get; set; }
    public int? ExitCode { get; set; }
}

sealed class SessionRegistry
{
    private readonly ConcurrentDictionary<string, RunSession> _sessions = new();

    public RunSession Add(string name, JsonObject launchArgs)
    {
        var session = new RunSession(Guid.NewGuid().ToString("N")[..12], name, launchArgs);
        _sessions[session.Id] = session;
        return session;
    }

    public bool TryGet(string id, out RunSession session) => _sessions.TryGetValue(id, out session!);

    public void Remove(string id) => _sessions.TryRemove(id, out _);

    public IEnumerable<RunSession> All => _sessions.Values;
}
