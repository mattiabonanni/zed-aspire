using System.Text.RegularExpressions;

namespace AspireDebugHelper;

static partial class AppHostLocator
{
    private static readonly string[] SkippedDirectories = ["bin", "obj", "node_modules", ".git"];

    [GeneratedRegex("""Sdk\s*=\s*["']Aspire\.AppHost\.Sdk[/"']|<Sdk\s+Name\s*=\s*["']Aspire\.AppHost\.Sdk["']|<IsAspireHost>\s*true\s*</IsAspireHost>|<PackageReference\b[^>]*\bInclude\s*=\s*["']Aspire\.Hosting\.AppHost["']""", RegexOptions.IgnoreCase)]
    private static partial Regex AppHostMarker();

    /// <summary>Absolute paths of the AppHost projects under <paramref name="workspaceRoot"/>, sorted.</summary>
    public static IReadOnlyList<string> Find(string workspaceRoot)
    {
        var found = new List<string>();
        Scan(Path.GetFullPath(workspaceRoot), found);
        found.Sort(StringComparer.Ordinal);
        return found;
    }

    private static void Scan(string directory, List<string> found)
    {
        foreach (var file in Directory.EnumerateFiles(directory, "*.csproj"))
            if (AppHostMarker().IsMatch(File.ReadAllText(file)))
                found.Add(file);

        foreach (var child in Directory.EnumerateDirectories(directory))
            if (!SkippedDirectories.Contains(Path.GetFileName(child)))
                Scan(child, found);
    }

    public static string Resolve(string? appHost, string workspaceRoot)
    {
        var root = Path.GetFullPath(workspaceRoot);

        if (!string.IsNullOrWhiteSpace(appHost))
        {
            var path = Path.GetFullPath(appHost, root);
            if (File.Exists(path) && path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                && AppHostMarker().IsMatch(File.ReadAllText(path)))
                return path;
            if (Directory.Exists(path) && Find(path) is [var only])
                return only;
            throw new HelperException($"\"appHost\" does not point to an Aspire AppHost project: {path}");
        }

        var all = Find(root);
        return all switch
        {
            [var only] => only,
            [] => throw new HelperException($"No Aspire AppHost project found in {root}. Single-file AppHosts (apphost.cs) are not supported yet. Set \"appHost\" in your debug configuration to point at one."),
            _ => throw new HelperException($"Found several Aspire AppHost projects:\n{string.Join("\n", all.Select(p => Path.GetRelativePath(root, p)))}\nSet \"appHost\" in your debug configuration to pick one."),
        };
    }
}
