using System.Text;
using System.Text.Json.Nodes;

namespace AspireDebugHelper;

sealed record ProjectLaunch(string SessionName, string ProjectPath, string? LaunchProfile,
                            bool DisableLaunchProfile, IReadOnlyList<KeyValuePair<string, string>> Env,
                            IReadOnlyList<string>? Args);

static class RunSessions
{
    public static ProjectLaunch Parse(JsonNode request)
    {
        var launch = (request["launch_configurations"]?.AsArray() ?? [])
            .FirstOrDefault(c => (string?)c?["type"] == "project")
            ?? throw new HelperException("Aspire requested a launch that is not a .NET project, which this debugger does not support.");
        var projectPath = (string?)launch["project_path"]
            ?? throw new HelperException("Aspire's run session request has no project_path.");

        var env = (request["env"]?.AsArray() ?? [])
            .Select(e => KeyValuePair.Create((string)e!["name"]!, (string?)e["value"] ?? ""))
            .ToList();
        var args = request["args"]?.AsArray().Select(a => (string?)a ?? "").ToList();

        return new ProjectLaunch(Path.GetFileNameWithoutExtension(projectPath), projectPath,
            (string?)launch["launch_profile"], (bool?)launch["disable_launch_profile"] == true, env, args);
    }

    public static LaunchProfile? ProfileFor(ProjectLaunch launch, string? appHostProfileName)
    {
        if (launch.DisableLaunchProfile) return null;
        var name = launch.LaunchProfile ?? appHostProfileName;
        return name is null ? null : LaunchProfiles.Read(ProjectDir(launch), name);
    }

    public static JsonObject BuildLaunchArgs(ProjectLaunch launch, string targetPath, LaunchProfile? profile)
    {
        var env = new JsonObject();
        foreach (var (k, v) in profile?.Env ?? new Dictionary<string, string>()) env[k] = v;
        foreach (var (k, v) in launch.Env) env[k] = v;

        var programArgs = new JsonArray(targetPath);
        var extra = launch.Args ?? (profile?.CommandLineArgs is { } line ? SplitCommandLine(line) : []);
        foreach (var a in extra) programArgs.Add(a);

        return new JsonObject
        {
            ["program"] = "dotnet",
            ["args"] = programArgs,
            ["cwd"] = profile?.WorkingDirectory ?? ProjectDir(launch),
            ["env"] = env,
            ["stopAtEntry"] = false,
        };
    }

    private static string ProjectDir(ProjectLaunch launch) => Path.GetDirectoryName(launch.ProjectPath)!;

    // Whitespace separates arguments; double quotes group (and are removed); \" inside quotes is a literal quote.
    private static List<string> SplitCommandLine(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes && c == '\\' && i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
            else if (c == '"') { inQuotes = !inQuotes; hasToken = true; }
            else if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken) result.Add(current.ToString());
                current.Clear();
                hasToken = false;
            }
            else { current.Append(c); hasToken = true; }
        }
        if (hasToken) result.Add(current.ToString());
        return result;
    }
}
