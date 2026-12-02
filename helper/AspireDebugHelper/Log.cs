namespace AspireDebugHelper;

/// <summary>The helper's diagnostic log: $TMPDIR/aspire-zed-helper.log.</summary>
static class Log
{
    private static readonly string FilePath = Path.Combine(Path.GetTempPath(), "aspire-zed-helper.log");
    private static readonly Lock Gate = new();

    public static void Write(string message)
    {
        lock (Gate) File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss.fff} {message}\n");
    }
}
