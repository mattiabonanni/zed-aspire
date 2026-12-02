using System.Diagnostics;

namespace AspireDebugHelper;

sealed class AppHostProcess
{
    private readonly Process _process;

    internal AppHostProcess(Process process, Task outputPumps)
    {
        _process = process;
        Exited = WaitForExit(process, outputPumps);
    }

    private static async Task WaitForExit(Process process, Task outputPumps)
    {
        await process.WaitForExitAsync();
        // A descendant (e.g. a still-running child process) can keep the pipes open: don't wait for it forever.
        await Task.WhenAny(outputPumps, Task.Delay(TimeSpan.FromSeconds(2)));
    }

    public int ProcessId => _process.Id;
    /// <summary>Completes when the process has exited and its output has been fully read.</summary>
    public Task Exited { get; }
    /// <summary>Valid once <see cref="Exited"/> has completed.</summary>
    public int ExitCode => _process.ExitCode;

    public static async Task<AppHostProcess> BuildAndStart(string appHostPath, IReadOnlyDictionary<string, string> extraEnv, Func<string, bool, Task> onOutputLine)
    {
        // Build, then start the AppHost directly (not via `dotnet run`, which doesn't forward signals).
        var build = Start(new ProcessStartInfo("dotnet") { ArgumentList = { "build", appHostPath, "-nologo", "-v:q" } });
        await Task.WhenAll(Pump(build, onOutputLine), build.WaitForExitAsync());
        if (build.ExitCode != 0) throw new HelperException("AppHost build failed, see the output above.");

        var psi = new ProcessStartInfo("dotnet") { ArgumentList = { await MsBuild.TargetPath(appHostPath) }, WorkingDirectory = Path.GetDirectoryName(appHostPath)! };
        foreach (var (k, v) in extraEnv) psi.Environment[k] = v;
        var process = Start(psi);
        return new AppHostProcess(process, Pump(process, onOutputLine));
    }

    /// <summary>Returns once the process has exited and its output has been passed on (Zed kills us right after).</summary>
    public async Task Stop(TimeSpan gracePeriod)
    {
        await StopProcess(_process, gracePeriod);
        await Exited;
    }

    internal static async Task StopProcess(Process process, TimeSpan gracePeriod)
    {
        if (process.HasExited) return;
        // SIGTERM, not SIGINT: background launchers can leave SIGINT ignored. Both trigger Aspire's graceful shutdown.
        using var kill = Process.Start(new ProcessStartInfo("kill") { ArgumentList = { "-TERM", process.Id.ToString() } })!;
        await kill.WaitForExitAsync();
        using var cts = new CancellationTokenSource(gracePeriod);
        try { await process.WaitForExitAsync(cts.Token); }
        // Only the AppHost: DCP watches its pid and removes the containers itself; killing DCP would cut that short.
        catch (OperationCanceledException) { process.Kill(); }
    }

    private static Process Start(ProcessStartInfo psi)
    {
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        return Process.Start(psi)!;
    }

    internal static Task Pump(Process process, Func<string, bool, Task> onOutputLine)
    {
        async Task Read(StreamReader reader, bool isStdErr)
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                // Keep reading whatever happens downstream, or the process blocks on a full pipe.
                try { await onOutputLine(line, isStdErr); }
                catch (Exception e) { Log.Write($"output callback failed: {e.Message}"); }
            }
        }
        return Task.WhenAll(Read(process.StandardOutput, false), Read(process.StandardError, true));
    }
}
