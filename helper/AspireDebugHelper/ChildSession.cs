using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace AspireDebugHelper;

/// <summary>
/// One Zed child session per project: relays Zed &lt;-&gt; its own netcoredbg, swapping in the real launch
/// arguments, and reports the project's output and lifetime to Aspire.
/// </summary>
sealed class ChildSession(TcpClient client, string netcoredbg, SessionRegistry sessions,
                          ConcurrentDictionary<Process, byte> debuggers, Func<JsonObject, Task> notify)
{
    private int? _debuggeePid;
    // Set once netcoredbg reports that the debuggee ended or answers a disconnect: then it leaves nothing behind.
    private volatile bool _endedNormally;

    public async Task Run()
    {
        var zed = new Dap(client.GetStream(), client.GetStream());
        using var dbgProcess = Process.Start(new ProcessStartInfo(netcoredbg, ["--interpreter=vscode"])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        })!;
        var dbgStarted = dbgProcess.StartTime;
        debuggers[dbgProcess] = 0;
        var dbg = new Dap(dbgProcess.StandardOutput.BaseStream, dbgProcess.StandardInput.BaseStream);
        RunSession? session = null;

        var fromDebugger = Task.Run(async () =>
        {
            try
            {
                while (await dbg.Read() is { } m)
                {
                    if ((string?)m["event"] is "exited" or "terminated" || (string?)m["command"] == "disconnect")
                        _endedNormally = true;
                    if (dbg.IsSwallowed(m)) continue;
                    if (session is not null && (string?)m["type"] == "event") await Report(session, m);
                    await zed.Send(m);
                }
            }
            catch (IOException) { } // netcoredbg died mid-message, or Zed closed the connection
        });
        // When netcoredbg is done, end Zed's side too (which ends the loop below). Watch the process as well as
        // its output: a debuggee orphaned by a netcoredbg crash keeps the inherited output pipe open.
        var relayEnded = Task.Run(async () =>
        {
            await Task.WhenAny(fromDebugger, dbgProcess.WaitForExitAsync());
            await Task.WhenAny(fromDebugger, Task.Delay(TimeSpan.FromSeconds(1))); // pass on its last messages
            client.Close();
        });

        try
        {
            while (await zed.Read() is { } m)
            {
                if ((string?)m["command"] == "launch")
                {
                    var id = (string?)m["arguments"]?["aspireSessionId"];
                    if (id is null || !sessions.TryGet(id, out var found))
                    {
                        Log.Write($"child launch for unknown run session {id}");
                        await zed.RespondError(m, $"Unknown Aspire run session \"{id}\".");
                        break;
                    }
                    session = found;
                    session.Debugger = dbg;
                    m["arguments"] = session.LaunchArgs.DeepClone();
                    Log.Write($"child launch {session.Id} {session.Name}");
                }
                await dbg.Send(m);
            }
        }
        // Either side is gone: netcoredbg exited (broken pipe) or we closed Zed's connection above.
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        finally
        {
            // netcoredbg crashed or was killed: its debuggee is orphaned (killing netcoredbg's tree no longer reaches it).
            var crashed = dbgProcess.HasExited && !_endedNormally;
            if (!dbgProcess.HasExited) dbgProcess.Kill(entireProcessTree: true);
            if (crashed && _debuggeePid is { } pid && KillIfStartedSince(pid, dbgStarted))
                Log.Write($"killed debuggee {pid} left behind by netcoredbg");
            debuggers.TryRemove(dbgProcess, out _);
            client.Close();
            await relayEnded;
            if (session is not null)
            {
                sessions.Remove(session.Id);
                var ended = new JsonObject { ["notification_type"] = "sessionTerminated", ["session_id"] = session.Id };
                if (session.ExitCode is { } code) ended["exit_code"] = code;
                await notify(ended);
                Log.Write($"sessionTerminated sent for run session {session.Id}, exit code {session.ExitCode?.ToString() ?? "unknown"}");
            }
        }
    }

    /// <summary>
    /// Kills the process tree of <paramref name="pid"/> unless it started before <paramref name="notBefore"/>: then
    /// the pid has been reused by a process that isn't ours. Returns whether it killed anything.
    /// </summary>
    internal static bool KillIfStartedSince(int pid, DateTime notBefore)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.StartTime < notBefore) return false;
            process.Kill(entireProcessTree: true);
            return true;
        }
        // Already gone, or exiting while we look at it.
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    private async Task Report(RunSession session, JsonObject evt)
    {
        var name = (string?)evt["event"];
        var body = evt["body"];
        var category = (string?)body?["category"];
        if (name == "output" && category is "stdout" or "stderr")
            await notify(new JsonObject
            {
                ["notification_type"] = "serviceLogs", ["session_id"] = session.Id,
                ["is_std_err"] = category == "stderr",
                ["log_message"] = ((string?)body?["output"])?.TrimEnd('\n'),
            });
        if (name == "process" && body?["systemProcessId"] is { } pid)
        {
            _debuggeePid = (int)pid;
            await notify(new JsonObject { ["notification_type"] = "processRestarted", ["session_id"] = session.Id, ["pid"] = (int)pid });
        }
        if (name == "exited")
            session.ExitCode = (int?)body?["exitCode"];
    }
}
