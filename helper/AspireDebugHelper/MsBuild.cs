using System.Diagnostics;

namespace AspireDebugHelper;

static class MsBuild
{
    public static async Task<string> TargetPath(string projectPath)
    {
        var msbuild = Process.Start(new ProcessStartInfo("dotnet") { ArgumentList = { "msbuild", projectPath, "-getProperty:TargetPath" }, RedirectStandardOutput = true })!;
        var path = (await msbuild.StandardOutput.ReadToEndAsync()).Trim();
        await msbuild.WaitForExitAsync();
        return path;
    }
}
