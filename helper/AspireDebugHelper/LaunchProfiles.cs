using System.Text.Json;
using System.Text.Json.Nodes;

namespace AspireDebugHelper;

sealed record LaunchProfile(string Name, IReadOnlyDictionary<string, string> Env,
                            string? CommandLineArgs, string? WorkingDirectory);

static class LaunchProfiles
{
    // dotnet run and Visual Studio accept comments and trailing commas in launchSettings.json.
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>
    /// Reads a "Project" profile from Properties/launchSettings.json. A null name picks the first
    /// "Project" profile in the file, like `dotnet run`. Returns null when there is no such profile.
    /// </summary>
    public static LaunchProfile? Read(string projectDir, string? name)
    {
        var file = Path.Combine(projectDir, "Properties", "launchSettings.json");
        if (!File.Exists(file)) return null;
        var profiles = JsonNode.Parse(File.ReadAllText(file), documentOptions: Lenient)?["profiles"]?.AsObject();
        if (profiles is null) return null;

        foreach (var (profileName, profile) in profiles)
        {
            if ((string?)profile?["commandName"] != "Project") continue;
            if (name is not null && profileName != name) continue;

            var env = new Dictionary<string, string>();
            foreach (var (k, v) in profile["environmentVariables"]?.AsObject() ?? []) env[k] = v?.ToString() ?? "";
            if (profile["applicationUrl"] is { } urls) env["ASPNETCORE_URLS"] = urls.ToString();
            return new LaunchProfile(profileName, env, (string?)profile["commandLineArgs"], (string?)profile["workingDirectory"]);
        }
        return null;
    }
}
