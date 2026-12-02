namespace AspireDebugHelper.Tests;

public sealed class AppHostEnvironmentTests
{
    private const string InfoJson = """{"protocols_supported":["2024-03-03","2024-04-23","2025-10-01"],"supported_launch_configurations":["project"]}""";

    private static LaunchProfile Profile() =>
        new("https", new Dictionary<string, string> { ["A"] = "1", ["ASPNETCORE_URLS"] = "https://localhost:17147" }, null, null);

    [Fact]
    public void Build_ContainsDebugSessionVariablesExactly()
    {
        var env = AppHostEnvironment.Build(null, 4321, "tok", 99, 1700000000);

        Assert.Equal("localhost:4321", env["DEBUG_SESSION_PORT"]);
        Assert.Equal("tok", env["DEBUG_SESSION_TOKEN"]);
        Assert.Equal("Debug", env["DEBUG_SESSION_RUN_MODE"]);
        Assert.Equal(InfoJson, env["DEBUG_SESSION_INFO"]);
        Assert.Equal("99", env["ASPIRE_CLI_PID"]);
        Assert.Equal("1700000000", env["ASPIRE_CLI_STARTED"]);
    }

    [Fact]
    public void Build_AddsProfileEnvAndLaunchProfileName()
    {
        var env = AppHostEnvironment.Build(Profile(), 1, "t", 1, 1);

        Assert.Equal("https", env["DOTNET_LAUNCH_PROFILE"]);
        Assert.Equal("1", env["A"]);
        Assert.Equal("https://localhost:17147", env["ASPNETCORE_URLS"]);
    }

    [Fact]
    public void Build_NoProfile_NoLaunchProfileVariable() =>
        Assert.DoesNotContain("DOTNET_LAUNCH_PROFILE", AppHostEnvironment.Build(null, 1, "t", 1, 1).Keys);

    [Fact]
    public void DashboardUrl_ExtractsUrl() =>
        Assert.Equal("https://localhost:17147/login?t=abc",
            AppHostEnvironment.DashboardUrl("      Login to the dashboard at https://localhost:17147/login?t=abc "));

    [Fact]
    public void DashboardUrl_OtherLine_Null() => Assert.Null(AppHostEnvironment.DashboardUrl("Now listening on: http://localhost:5000"));
}
