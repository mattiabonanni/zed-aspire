using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using AspireDebugHelper;

string? Arg(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
var netcoredbg = Arg("--netcoredbg");
var workspace = Arg("--workspace");
if (!int.TryParse(Arg("--port"), out var port) || netcoredbg is null || workspace is null)
{
    Console.Error.WriteLine("usage: AspireDebugHelper --port <int> --netcoredbg <path> --workspace <path>");
    return 2;
}
Log.Write($"helper started, dap port {port}, netcoredbg {netcoredbg}, workspace {workspace}");

var sessions = new SessionRegistry();
var debuggers = new ConcurrentDictionary<Process, byte>();
ParentSession? parent = null;

// Zed connects here: the first connection is the "Aspire" session, every later one is a project's child session.
var listener = new TcpListener(IPAddress.Loopback, port);
listener.Start();
while (true)
{
    var client = await listener.AcceptTcpClientAsync();
    if (parent is null)
    {
        // The parent connection lives as long as the helper: the process exits when the session ends.
        var zed = new Dap(client.GetStream(), client.GetStream());
        var session = parent = new ParentSession(zed, workspace, sessions, KillDebuggers);
        _ = Task.Run(async () =>
        {
            await Guard("parent", session.Run);
            Environment.Exit(0);
        });
    }
    else
    {
        var child = new ChildSession(client, netcoredbg, sessions, debuggers, n => parent.Notify(n));
        _ = Task.Run(() => Guard("child", child.Run));
    }
}

void KillDebuggers()
{
    foreach (var dbg in debuggers.Keys)
    {
        try { dbg.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { } // already exited
    }
}

static async Task Guard(string what, Func<Task> run)
{
    try { await run(); }
    catch (Exception e) { Log.Write($"{what} crashed: {e}"); }
}
