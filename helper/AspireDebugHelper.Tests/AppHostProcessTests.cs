using System.Diagnostics;

namespace AspireDebugHelper.Tests;

[Trait("Category", "Process")]
public sealed class AppHostProcessTests
{
    private static Process Start(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Process.Start(psi)!;
    }

    [Fact]
    public async Task Stop_TerminatesProcessThatHandlesSigterm()
    {
        using var p = Start("sleep", "60");

        await AppHostProcess.StopProcess(p, TimeSpan.FromSeconds(5));

        Assert.True(p.WaitForExit(2000));
    }

    [Fact]
    public async Task Stop_KillsOnlyTheProcessThatIgnoresSigtermAfterGracePeriod()
    {
        // The child stands in for DCP: it must survive, to clean up containers on its own.
        using var p = Start("sh", "-c", "trap '' TERM; sleep 30 & echo $!; while true; do sleep 1; done");
        var childPid = int.Parse((await p.StandardOutput.ReadLineAsync())!);
        using var child = Process.GetProcessById(childPid);
        try
        {
            await AppHostProcess.StopProcess(p, TimeSpan.FromSeconds(1));

            Assert.True(p.WaitForExit(2000));
            Assert.False(child.HasExited);
        }
        finally { child.Kill(); }
    }

    [Fact]
    public async Task ExitCode_IsAvailableOnceExitedCompletes()
    {
        using var p = Start("sh", "-c", "echo out; exit 3");
        var host = new AppHostProcess(p, Task.CompletedTask);

        await host.Exited;

        Assert.Equal(3, host.ExitCode);
    }

    [Fact]
    public async Task Stop_ReturnsOnlyAfterOutputIsDrained()
    {
        using var p = Start("sh", "-c", "trap 'echo bye; exit 0' TERM; echo ready; while true; do sleep 0.1; done");
        var lines = new List<string>();
        var ready = new TaskCompletionSource();
        var host = new AppHostProcess(p, AppHostProcess.Pump(p, async (line, _) =>
        {
            if (line == "bye") await Task.Delay(500); // a slow consumer (Zed) of the last output
            lock (lines) lines.Add(line);
            if (line == "ready") ready.TrySetResult();
        }));
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await host.Stop(TimeSpan.FromSeconds(5));

        lock (lines) Assert.Contains("bye", lines);
    }

    [Fact]
    public async Task Pump_KeepsReadingWhenTheCallbackThrows()
    {
        using var p = Start("sh", "-c", "echo a; echo b");
        var lines = new List<string>();

        await AppHostProcess.Pump(p, (line, _) =>
        {
            lock (lines) lines.Add(line);
            return line == "a" ? throw new IOException("Zed is gone") : Task.CompletedTask;
        }).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["a", "b"], lines);
    }

    [Fact]
    public async Task Exited_DoesNotWaitForOutputHeldOpenByADescendant()
    {
        using var p = Start("sh", "-c", "exit 0");
        var host = new AppHostProcess(p, new TaskCompletionSource().Task); // output never ends

        await host.Exited.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task TargetPath_ReturnsDllPath()
    {
        var sample = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../sample/Sample.AppHost"));
        using var build = Start("dotnet", "build", sample, "-nologo", "-v:q");
        await build.WaitForExitAsync();
        Assert.Equal(0, build.ExitCode);

        var path = await MsBuild.TargetPath(sample);

        Assert.EndsWith("Sample.AppHost.dll", path);
    }
}
