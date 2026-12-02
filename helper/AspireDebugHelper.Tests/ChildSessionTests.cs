using System.Diagnostics;

namespace AspireDebugHelper.Tests;

[Trait("Category", "Process")]
public sealed class ChildSessionTests
{
    [Fact]
    public void KillIfStartedSince_KillsAProcessStartedAfterTheCutoff()
    {
        var cutoff = DateTime.Now.AddSeconds(-5);
        using var p = Process.Start("sleep", "30");

        Assert.True(ChildSession.KillIfStartedSince(p.Id, cutoff));
        Assert.True(p.WaitForExit(2000));
    }

    [Fact]
    public void KillIfStartedSince_SparesAProcessStartedBeforeTheCutoff()
    {
        using var p = Process.Start("sleep", "30");
        try
        {
            Assert.False(ChildSession.KillIfStartedSince(p.Id, DateTime.Now.AddMinutes(1)));
            Assert.False(p.HasExited);
        }
        finally { p.Kill(); }
    }

    [Fact]
    public void KillIfStartedSince_IgnoresAPidThatIsGone()
    {
        using var p = Process.Start("true");
        p.WaitForExit();

        Assert.False(ChildSession.KillIfStartedSince(p.Id, DateTime.MinValue));
    }
}
