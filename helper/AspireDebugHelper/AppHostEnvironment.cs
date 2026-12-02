using System.Text.Json.Nodes;

namespace AspireDebugHelper;

static class AppHostEnvironment
{
    public static Dictionary<string, string> Build(LaunchProfile? profile, int idePort, string token, int helperPid, long helperStartUnixSeconds)
    {
        var env = new Dictionary<string, string>();
        if (profile is not null)
        {
            foreach (var (k, v) in profile.Env) env[k] = v;
            env["DOTNET_LAUNCH_PROFILE"] = profile.Name;
        }
        env["DEBUG_SESSION_PORT"] = $"localhost:{idePort}"; // Aspire 13 expects host:port
        env["DEBUG_SESSION_RUN_MODE"] = "Debug"; // otherwise projects are requested as NoDebug
        env["DEBUG_SESSION_TOKEN"] = token;
        env["DEBUG_SESSION_INFO"] = Info().ToJsonString();
        // Aspire's orphan check: the AppHost polls this PID and shuts down once it is gone.
        // The start time guards against PID reuse.
        env["ASPIRE_CLI_PID"] = helperPid.ToString();
        env["ASPIRE_CLI_STARTED"] = helperStartUnixSeconds.ToString();
        return env;
    }

    public static string? DashboardUrl(string outputLine)
    {
        const string marker = "Login to the dashboard at ";
        var at = outputLine.IndexOf(marker);
        return at >= 0 ? outputLine[(at + marker.Length)..].Trim() : null;
    }

    public static JsonObject Info() => new()
    {
        ["protocols_supported"] = new JsonArray("2024-03-03", "2024-04-23", "2025-10-01"),
        ["supported_launch_configurations"] = new JsonArray("project"),
    };
}
