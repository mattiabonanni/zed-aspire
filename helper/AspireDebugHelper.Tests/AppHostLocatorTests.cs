namespace AspireDebugHelper.Tests;

public sealed class AppHostLocatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "apphost-locator-" + Guid.NewGuid().ToString("N"));

    public AppHostLocatorTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Write(string relativePath, string content)
    {
        var path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private const string SdkAttribute = """<Project Sdk="Aspire.AppHost.Sdk/17.0.0"></Project>""";
    private const string VersionlessSdkAttribute = """<Project Sdk="Aspire.AppHost.Sdk"></Project>""";
    private const string SdkElement = """
        <Project Sdk="Microsoft.NET.Sdk">
          <Sdk Name="Aspire.AppHost.Sdk" Version="9.0.0" />
        </Project>
        """;
    private const string IsAspireHost = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup><IsAspireHost>true</IsAspireHost></PropertyGroup>
        </Project>
        """;
    private const string PackageReference = """
        <Project Sdk="Microsoft.NET.Sdk">
          <ItemGroup><PackageReference Version="17.0.0" Include='Aspire.Hosting.AppHost' /></ItemGroup>
        </Project>
        """;
    private const string PlainWeb = """<Project Sdk="Microsoft.NET.Sdk.Web"></Project>""";

    [Fact]
    public void Find_DetectsSdkAttributeSdkElementAndIsAspireHost()
    {
        Write("a/A.csproj", SdkAttribute);
        Write("b/B.csproj", SdkElement);
        Write("c/C.csproj", IsAspireHost);

        Assert.Equal(3, AppHostLocator.Find(_root).Count);
    }

    [Fact]
    public void Find_DetectsSdkAttributeWithoutVersion()
    {
        var path = Write("a/A.csproj", VersionlessSdkAttribute);

        Assert.Equal([path], AppHostLocator.Find(_root));
    }

    [Fact]
    public void Resolve_ExplicitCsprojWithVersionlessSdk_IsAccepted()
    {
        Write("one/One.csproj", SdkAttribute);
        var two = Write("two/Two.csproj", VersionlessSdkAttribute);

        Assert.Equal(two, AppHostLocator.Resolve(Path.Combine("two", "Two.csproj"), _root));
    }

    [Fact]
    public void Find_DetectsAspireHostingAppHostPackageReference()
    {
        var path = Write("a/A.csproj", PackageReference);

        Assert.Equal([path], AppHostLocator.Find(_root));
    }

    [Fact]
    public void Find_IgnoresOtherAspireHostingPackages()
    {
        Write("a/A.csproj", """<Project><ItemGroup><PackageReference Include="Aspire.Hosting.Redis" Version="17.0.0" /></ItemGroup></Project>""");
        Write("b/B.csproj", """<Project><ItemGroup><PackageReference Include="Aspire.Hosting.AppHost.Something" Version="17.0.0" /></ItemGroup></Project>""");

        Assert.Empty(AppHostLocator.Find(_root));
    }

    [Fact]
    public void Find_IgnoresNonAppHostsAndSkippedFolders()
    {
        Write("web/Web.csproj", PlainWeb);
        var real = Write("src/App.AppHost/App.AppHost.csproj", SdkAttribute);
        Write("src/App.AppHost/obj/App.AppHost.csproj", SdkAttribute);
        Write("src/App.AppHost/bin/App.AppHost.csproj", SdkAttribute);
        Write("node_modules/x/X.csproj", SdkAttribute);
        Write(".git/Y.csproj", SdkAttribute);

        Assert.Equal([real], AppHostLocator.Find(_root));
    }

    [Fact]
    public void Find_WorksWithSpacesInPath()
    {
        var path = Write("My Work/app/App.AppHost.csproj", SdkAttribute);

        Assert.Equal([path], AppHostLocator.Find(Path.Combine(_root, "My Work", "app")));
    }

    [Fact]
    public void Resolve_NoAppHost_ThrowsWithSingleFileHint()
    {
        Write("web/Web.csproj", PlainWeb);

        var ex = Assert.Throws<HelperException>(() => AppHostLocator.Resolve(null, _root));

        Assert.Equal(
            $"No Aspire AppHost project found in {_root}. Single-file AppHosts (apphost.cs) are not supported yet. Set \"appHost\" in your debug configuration to point at one.",
            ex.Message);
    }

    [Fact]
    public void Resolve_SeveralAppHosts_ThrowsListingThem()
    {
        Write("one/One.csproj", SdkAttribute);
        Write("two/Two.csproj", IsAspireHost);

        var ex = Assert.Throws<HelperException>(() => AppHostLocator.Resolve(null, _root));

        Assert.Equal(
            $"Found several Aspire AppHost projects:\n{Path.Combine("one", "One.csproj")}\n{Path.Combine("two", "Two.csproj")}\nSet \"appHost\" in your debug configuration to pick one.",
            ex.Message);
    }

    [Fact]
    public void Resolve_SingleAppHost_ReturnsIt()
    {
        var path = Write("one/One.csproj", SdkAttribute);

        Assert.Equal(path, AppHostLocator.Resolve(null, _root));
    }

    [Fact]
    public void Resolve_ExplicitRelativeCsproj_Wins()
    {
        Write("one/One.csproj", SdkAttribute);
        var two = Write("two/Two.csproj", IsAspireHost);

        Assert.Equal(two, AppHostLocator.Resolve(Path.Combine("two", "Two.csproj"), _root));
    }

    [Fact]
    public void Resolve_ExplicitFolder_WithOneAppHost_ReturnsIt()
    {
        Write("one/One.csproj", SdkAttribute);
        var two = Write("two/Two.csproj", IsAspireHost);

        Assert.Equal(two, AppHostLocator.Resolve("two", _root));
    }

    [Fact]
    public void Resolve_ExplicitNonAppHost_Throws()
    {
        var web = Write("web/Web.csproj", PlainWeb);
        Write("one/One.csproj", SdkAttribute);

        var ex = Assert.Throws<HelperException>(() => AppHostLocator.Resolve(Path.Combine("web", "Web.csproj"), _root));

        Assert.Equal($"\"appHost\" does not point to an Aspire AppHost project: {web}", ex.Message);
    }
}
