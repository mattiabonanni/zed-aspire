namespace AspireDebugHelper.Tests;

public sealed class LaunchProfilesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "launch-profiles-" + Guid.NewGuid().ToString("N"));

    public LaunchProfilesTests() => Directory.CreateDirectory(Path.Combine(_dir, "Properties"));

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private void WriteSettings(string json) => File.WriteAllText(Path.Combine(_dir, "Properties", "launchSettings.json"), json);

    [Fact]
    public void Read_FirstProjectProfileWhenNameNull()
    {
        WriteSettings("""
            { "profiles": {
                "IIS Express": { "commandName": "IISExpress" },
                "https": { "commandName": "Project", "environmentVariables": { "A": "1" } },
                "http": { "commandName": "Project" } } }
            """);

        var profile = LaunchProfiles.Read(_dir, null);

        Assert.Equal("https", profile!.Name);
        Assert.Equal("1", profile.Env["A"]);
    }

    [Fact]
    public void Read_AddsAspnetcoreUrlsFromApplicationUrl()
    {
        WriteSettings("""
            { "profiles": { "https": { "commandName": "Project", "applicationUrl": "https://localhost:7130;http://localhost:5220" } } }
            """);

        Assert.Equal("https://localhost:7130;http://localhost:5220", LaunchProfiles.Read(_dir, "https")!.Env["ASPNETCORE_URLS"]);
    }

    [Fact]
    public void Read_ReadsCommandLineArgsAndWorkingDirectory()
    {
        WriteSettings("""
            { "profiles": { "p": { "commandName": "Project", "commandLineArgs": "--x", "workingDirectory": "/w" } } }
            """);

        var profile = LaunchProfiles.Read(_dir, "p")!;

        Assert.Equal("--x", profile.CommandLineArgs);
        Assert.Equal("/w", profile.WorkingDirectory);
    }

    [Fact]
    public void Read_MissingFileOrProfile_ReturnsNull()
    {
        Assert.Null(LaunchProfiles.Read(_dir, null));

        WriteSettings("""{ "profiles": { "https": { "commandName": "Project" }, "iis": { "commandName": "IISExpress" } } }""");

        Assert.Null(LaunchProfiles.Read(_dir, "nope"));
        Assert.Null(LaunchProfiles.Read(_dir, "iis"));
    }

    [Fact]
    public void Read_AcceptsCommentsAndTrailingCommas()
    {
        WriteSettings("""
            {
              // a comment
              "profiles": {
                /* commented-out profile */
                "https": { "commandName": "Project", "environmentVariables": { "A": "1", }, },
              },
            }
            """);

        Assert.Equal("1", LaunchProfiles.Read(_dir, null)!.Env["A"]);
    }
}
