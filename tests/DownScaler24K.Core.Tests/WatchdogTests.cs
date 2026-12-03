using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Tests;

/// <summary>The watchdog stops a texture that hangs and names it, so a run never waits forever.</summary>
public sealed class WatchdogTests
{
    // Short limits for the tests only (passed per call, so other tests running in parallel keep the real ones).
    private static readonly TextureWatchdog.Limits Short = new(TimeSpan.FromMilliseconds(600), TimeSpan.FromMinutes(5), TimeSpan.FromMilliseconds(600));

    [Fact]
    public void Work_without_progress_is_stopped_with_a_timeout_naming_the_file()
    {
        var ex = Assert.Throws<TextureTimeoutException>(() =>
            TextureWatchdog.Run(@"C:\mod\texture\A.PNG.KTX2", default, (token, _) => Task.Delay(Timeout.Infinite, token).Wait(token), Short));
        Assert.Contains(@"C:\mod\texture\A.PNG.KTX2", ex.Message);
        Assert.Contains("kein Fortschritt", ex.Message);
    }

    [Fact]
    public void Work_that_ignores_the_cancel_is_left_behind_after_the_grace_time()
    {
        using var release = new ManualResetEventSlim();
        try
        {
            var started = DateTime.UtcNow;
            Assert.Throws<TextureTimeoutException>(() => TextureWatchdog.Run("B", default, (_, _) => release.Wait(), Short));
            Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
        }
        finally { release.Set(); }
    }

    [Fact]
    public void Slow_work_that_keeps_reporting_progress_is_not_stopped()
    {
        int steps = 0;
        TextureWatchdog.Run("C", default, (token, alive) =>
        {
            for (; steps < 12; steps++) { Thread.Sleep(150); alive(); }   // 1.8 s in total, longer than the stall time
        }, Short);
        Assert.Equal(12, steps);
    }

    [Fact]
    public void Errors_of_the_work_and_a_user_cancel_pass_through_unchanged()
    {
        Assert.Throws<TextureVerificationException>(() => TextureWatchdog.Run("D", default, (_, _) => throw new TextureVerificationException("x"), Short));

        using var cts = new CancellationTokenSource(200);
        Assert.ThrowsAny<OperationCanceledException>(() => TextureWatchdog.Run("E", cts.Token, (token, alive) =>
        {
            while (true) { token.ThrowIfCancellationRequested(); alive(); Thread.Sleep(20); }
        }, Short));
    }

    [Fact]
    public void A_run_limit_stops_work_that_reports_progress_but_never_ends()
    {
        var ex = Assert.Throws<TextureTimeoutException>(() => TextureWatchdog.Run("F", default, (token, alive) =>
        {
            while (true) { token.ThrowIfCancellationRequested(); alive(); Thread.Sleep(20); }
        }, Short with { MaxPerFile = TimeSpan.FromMilliseconds(800) }));
        Assert.Contains("länger als", ex.Message);
    }
}
