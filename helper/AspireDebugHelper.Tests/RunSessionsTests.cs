using System.Text.Json.Nodes;

namespace AspireDebugHelper.Tests;

public sealed class RunSessionsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "run-sessions-" + Guid.NewGuid().ToString("N"));

    public RunSessionsTests() => Directory.CreateDirectory(Path.Combine(_dir, "Properties"));

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string ProjectPath => Path.Combine(_dir, "My.Api.csproj");

    private void WriteSettings(string json) => File.WriteAllText(Path.Combine(_dir, "Properties", "launchSettings.json"), json);

    private ProjectLaunch Launch(string? profile = null, bool disable = false, string? env = null, string? args = null)
    {
        var lc = new JsonObject { ["type"] = "project", ["project_path"] = ProjectPath, ["disable_launch_profile"] = disable };
        if (profile is not null) lc["launch_profile"] = profile;
        var request = new JsonObject { ["launch_configurations"] = new JsonArray(lc) };
        if (env is not null) request["env"] = JsonNode.Parse(env);
        if (args is not null) request["args"] = JsonNode.Parse(args);
        return RunSessions.Parse(request);
    }

    private static string[] ArgsOf(JsonObject launchArgs) => launchArgs["args"]!.AsArray().Select(a => (string)a!).ToArray();

    [Fact]
    public void Parse_RealAspireRequest()
    {
        var request = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "run-session-request.json")))!;

        var launch = RunSessions.Parse(request);

        Assert.Equal("Sample.Api", launch.SessionName);
        Assert.EndsWith("Sample.Api.csproj", launch.ProjectPath);
        Assert.Equal("https", launch.LaunchProfile);
        Assert.False(launch.DisableLaunchProfile);
        Assert.Null(launch.Args);
        Assert.Contains(new KeyValuePair<string, string>("ASPNETCORE_ENVIRONMENT", "Development"), launch.Env);
        Assert.Contains(new KeyValuePair<string, string>("SOME_EMPTY_INHERITED_VAR", ""), launch.Env);
        Assert.Contains(new KeyValuePair<string, string>("EXPLICIT_EMPTY", ""), launch.Env);
    }

    [Fact]
    public void Parse_EnvEntryWithoutValue_IsEmptyString()
    {
        var launch = Launch(env: """[{"name":"A"}]""");

        Assert.Equal([KeyValuePair.Create("A", "")], launch.Env);
    }

    [Fact]
    public void Parse_ArgsAbsent_IsNull_ArgsEmpty_IsEmptyList()
    {
        Assert.Null(Launch().Args);
        Assert.Empty(Launch(args: "[]").Args!);
        Assert.Equal(["a", "b"], Launch(args: """["a","b"]""").Args!);
    }

    [Fact]
    public void Parse_NoProjectConfiguration_Throws()
    {
        var request = JsonNode.Parse("""{ "launch_configurations": [ { "type": "executable" } ] }""")!;

        Assert.Throws<HelperException>(() => RunSessions.Parse(request));
        Assert.Throws<HelperException>(() => RunSessions.Parse(JsonNode.Parse("{}")!));
    }

    [Fact]
    public void BuildLaunchArgs_RequestEnvOverridesProfileEnv()
    {
        WriteSettings("""{ "profiles": { "p": { "commandName": "Project", "environmentVariables": { "A": "profile", "B": "profile" } } } }""");
        var launch = Launch("p", env: """[{"name":"A","value":"request"}]""");

        var result = RunSessions.BuildLaunchArgs(launch, "/x/My.Api.dll", RunSessions.ProfileFor(launch, null));

        Assert.Equal("request", (string)result["env"]!["A"]!);
        Assert.Equal("profile", (string)result["env"]!["B"]!);
    }

    [Fact]
    public void BuildLaunchArgs_BasicShape()
    {
        var launch = Launch();

        var result = RunSessions.BuildLaunchArgs(launch, "/x/My.Api.dll", null);

        Assert.Equal("dotnet", (string)result["program"]!);
        Assert.Equal(["/x/My.Api.dll"], ArgsOf(result));
        Assert.False((bool)result["stopAtEntry"]!);
        Assert.Empty(result["env"]!.AsObject());
    }

    [Fact]
    public void BuildLaunchArgs_RequestArgsReplaceProfileArgs()
    {
        WriteSettings("""{ "profiles": { "p": { "commandName": "Project", "commandLineArgs": "--from profile" } } }""");
        var launch = Launch("p", args: """["--from","request"]""");

        var result = RunSessions.BuildLaunchArgs(launch, "app.dll", RunSessions.ProfileFor(launch, null));

        Assert.Equal(["app.dll", "--from", "request"], ArgsOf(result));
    }

    [Fact]
    public void BuildLaunchArgs_EmptyRequestArgsMeansNoArgs()
    {
        WriteSettings("""{ "profiles": { "p": { "commandName": "Project", "commandLineArgs": "--from profile" } } }""");
        var launch = Launch("p", args: "[]");

        var result = RunSessions.BuildLaunchArgs(launch, "app.dll", RunSessions.ProfileFor(launch, null));

        Assert.Equal(["app.dll"], ArgsOf(result));
    }

    [Fact]
    public void BuildLaunchArgs_AbsentRequestArgsUsesProfileArgs()
    {
        WriteSettings("""{ "profiles": { "p": { "commandName": "Project", "commandLineArgs": "--name \"a b\" --q \"say \\\"hi\\\"\"  last" } } }""");
        var launch = Launch("p");

        var result = RunSessions.BuildLaunchArgs(launch, "app.dll", RunSessions.ProfileFor(launch, null));

        Assert.Equal(["app.dll", "--name", "a b", "--q", "say \"hi\"", "last"], ArgsOf(result));
    }

    [Fact]
    public void BuildLaunchArgs_CwdDefaultsToProjectFolder_ProfileWorkingDirectoryWins()
    {
        Assert.Equal(_dir, (string)RunSessions.BuildLaunchArgs(Launch(), "app.dll", null)["cwd"]!);

        WriteSettings("""{ "profiles": { "p": { "commandName": "Project", "workingDirectory": "/somewhere" } } }""");
        var launch = Launch("p");

        Assert.Equal("/somewhere", (string)RunSessions.BuildLaunchArgs(launch, "app.dll", RunSessions.ProfileFor(launch, null))["cwd"]!);
    }

    [Fact]
    public void ProfileFor_DisableLaunchProfile_IgnoresName()
    {
        WriteSettings("""{ "profiles": { "p": { "commandName": "Project" } } }""");

        Assert.Null(RunSessions.ProfileFor(Launch("p", disable: true), "p"));
    }

    [Fact]
    public void ProfileFor_NameMissingInProject_ReturnsNull()
    {
        WriteSettings("""{ "profiles": { "p": { "commandName": "Project" } } }""");

        Assert.Null(RunSessions.ProfileFor(Launch("missing"), "p"));
    }

    [Fact]
    public void ProfileFor_NoName_FallsBackToAppHostProfileName()
    {
        WriteSettings("""{ "profiles": { "http": { "commandName": "Project" }, "https": { "commandName": "Project" } } }""");

        Assert.Equal("https", RunSessions.ProfileFor(Launch(), "https")!.Name);
        Assert.Null(RunSessions.ProfileFor(Launch(), null));
    }
}
