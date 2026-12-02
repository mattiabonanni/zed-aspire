using System.Diagnostics;
using System.Text.Json.Nodes;

namespace AspireDebugHelper;

/// <summary>
/// The "Aspire" session (Zed's first connection): owns the AppHost and the IDE endpoint, and asks Zed to open
/// a child session for every project Aspire launches. Has no threads or breakpoints of its own.
/// </summary>
sealed class ParentSession(Dap zed, string workspace, SessionRegistry sessions, Action killDebuggers)
{
    private readonly string _token = Guid.NewGuid().ToString("N");
    private AppHostProcess? _appHost;
    private IdeEndpoint? _ide;
    private LaunchProfile? _appHostProfile;
    private volatile bool _stopping;

    public Task Notify(JsonObject notification) => _ide?.Notify(notification) ?? Task.CompletedTask;

    /// <summary>Returns when the session is over and everything it started has been stopped.</summary>
    public async Task Run()
    {
        while (await zed.Read() is { } msg)
        {
            if ((string?)msg["type"] != "request") continue;
            var command = (string)msg["command"]!;
            Log.Write($"parent <- {command}");
            JsonNode? body = null;
            switch (command)
            {
                case "initialize":
                    body = new JsonObject { ["supportsConfigurationDoneRequest"] = true, ["supportsTerminateRequest"] = true };
                    break;
                case "launch":
                    try { await Launch(msg["arguments"]); }
                    catch (Exception e)
                    {
                        // Anything can go wrong here (bad launchSettings.json, unreadable folders, port taken):
                        // always tell Zed, which shows the message, and leave nothing running.
                        Log.Write($"launch failed: {(e is HelperException ? e.Message : e)}");
                        await Shutdown();
                        if (_ide is { } ide) await ide.DisposeAsync();
                        _ide = null;
                        await zed.RespondError(msg, e is HelperException ? e.Message : $"Aspire launch failed: {e.Message}");
                        continue;
                    }
                    break;
                case "threads":
                    body = new JsonObject { ["threads"] = new JsonArray() };
                    break;
                case "setBreakpoints":
                    var requested = msg["arguments"]?["breakpoints"]?.AsArray() ?? [];
                    body = new JsonObject { ["breakpoints"] = new JsonArray(requested.Select(_ => (JsonNode)new JsonObject { ["verified"] = false }).ToArray()) };
                    break;
                case "terminate":
                case "disconnect":
                    // Zed kills us as soon as we answer: clean up first.
                    await Shutdown();
                    await zed.Respond(msg, null);
                    if (command == "terminate") await zed.Event("terminated");
                    return;
            }
            await zed.Respond(msg, body);
            if (command == "initialize") await zed.Event("initialized");
        }
        await Shutdown(); // Zed went away without stopping the session
    }

    private async Task Launch(JsonNode? args)
    {
        var appHostPath = AppHostLocator.Resolve((string?)args?["appHost"], workspace);
        var appHostDir = Path.GetDirectoryName(appHostPath)!;
        _appHostProfile = LaunchProfiles.Read(appHostDir, (string?)args?["launchProfile"]);

        _ide = await IdeEndpoint.Start(_token, CreateSession, StopSession);
        Log.Write($"ide endpoint on port {_ide.Port}");

        using var self = Process.GetCurrentProcess();
        var env = AppHostEnvironment.Build(_appHostProfile, _ide.Port, _token, Environment.ProcessId,
            ((DateTimeOffset)self.StartTime).ToUnixTimeSeconds());
        var dashboardOpened = false;
        _appHost = await AppHostProcess.BuildAndStart(appHostPath, env, async (line, isStdErr) =>
        {
            if (!dashboardOpened && AppHostEnvironment.DashboardUrl(line) is { } url)
            {
                dashboardOpened = true;
                using var _ = Process.Start("open", [url]);
            }
            await zed.Event("output", new JsonObject { ["category"] = isStdErr ? "stderr" : "stdout", ["output"] = line + "\n" });
        });
        Log.Write($"apphost started, pid {_appHost.ProcessId}");
        _ = ReportUnexpectedExit(_appHost);
    }

    // The AppHost can exit on its own (crash, port already taken): end the session, its output stays visible.
    private async Task ReportUnexpectedExit(AppHostProcess appHost)
    {
        await appHost.Exited;
        if (_stopping) return;
        Log.Write($"apphost exited with code {appHost.ExitCode}");
        try
        {
            await zed.Event("output", new JsonObject { ["category"] = "console", ["output"] = $"AppHost exited with code {appHost.ExitCode}.\n" });
            await zed.Event("terminated");
        }
        catch (IOException) { } // Zed is gone already
    }

    private async Task<string> CreateSession(ProjectLaunch launch)
    {
        // No build here: the AppHost build already built the projects it references.
        var targetPath = await MsBuild.TargetPath(launch.ProjectPath);
        var profile = RunSessions.ProfileFor(launch, _appHostProfile?.Name);
        // Always debug: Aspire 13.0 requests "NoDebug" unless a debugger is attached to the AppHost itself.
        var session = sessions.Add(launch.SessionName, RunSessions.BuildLaunchArgs(launch, targetPath, profile));
        Log.Write($"run session {session.Id} created for {launch.ProjectPath}");
        await zed.Request("startDebugging", new JsonObject
        {
            ["request"] = "launch",
            ["configuration"] = new JsonObject { ["aspireSessionId"] = session.Id, ["name"] = session.Name },
        });
        return session.Id;
    }

    private async Task<bool> StopSession(string id)
    {
        Log.Write($"stop requested for run session {id}");
        if (!sessions.TryGet(id, out var session)) return false;
        try
        {
            if (session.Debugger is { } dbg)
                await dbg.Request("disconnect", new JsonObject { ["terminateDebuggee"] = true }, swallowResponse: true);
        }
        catch (IOException) { } // its netcoredbg is gone already
        return true;
    }

    private async Task Shutdown()
    {
        _stopping = true;
        if (_appHost is { } appHost) await appHost.Stop(TimeSpan.FromSeconds(10));
        killDebuggers();
        Log.Write("parent session stopped");
    }
}
