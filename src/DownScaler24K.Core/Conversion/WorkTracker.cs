using System.Collections.Concurrent;
using System.Diagnostics;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Conversion;

/// <summary>
/// Counts the work of a run (files and bytes) and reports it, with the files being worked on right now and how far
/// each of them is. Reports are thinned out to a few per second; starting a texture is always reported.
/// </summary>
internal sealed class WorkTracker(IProgress<ConversionProgress>? progress, int total, long bytesTotal)
{
    private static readonly long MinGap = Stopwatch.Frequency / 10;   // 100 ms

    private readonly ConcurrentDictionary<string, long> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();
    private int _done;
    private long _bytesDone;
    private string? _last;
    private long _lastReport;

    /// <summary>Sends the current state (e.g. at the start).</summary>
    public void Report() => Send(force: true);

    public void Start(string path)
    {
        _active[path] = 0;
        _last = path;
        Send(force: true);
    }

    /// <summary>Part of a file in work is done (<paramref name="bytes"/> of its source size).</summary>
    public void Partial(string path, long bytes)
    {
        if (!_active.ContainsKey(path)) return;
        _active[path] = bytes;
        Send(force: false);
    }

    public void Finish(string path, long bytes)
    {
        _active.TryRemove(path, out _);
        _last = path;
        int done = Interlocked.Increment(ref _done);
        Interlocked.Add(ref _bytesDone, bytes);
        Send(force: done == total);
    }

    private void Send(bool force)
    {
        if (progress is null) return;
        long now = Stopwatch.GetTimestamp();
        if (!force && now - Interlocked.Read(ref _lastReport) < MinGap) return;
        lock (_gate)
        {
            if (!force && now - _lastReport < MinGap) return;
            Interlocked.Exchange(ref _lastReport, now);
            var active = _active.ToArray();
            var files = active.Select(a => a.Key).Order(StringComparer.OrdinalIgnoreCase).ToList();
            long bytes = Math.Min(bytesTotal, Interlocked.Read(ref _bytesDone) + active.Sum(a => a.Value));
            progress.Report(new ConversionProgress(Volatile.Read(ref _done), total, files.Count > 0 ? files[0] : _last, bytes, bytesTotal) { ActiveFiles = files });
        }
    }
}

/// <summary>
/// Guards the work on one texture: when it makes no progress for <see cref="StallTimeout"/> or takes longer than
/// <see cref="MaxPerFile"/>, it is cancelled and a <see cref="TextureTimeoutException"/> names the file.
/// Work that does not react to the cancel is left behind after <see cref="Grace"/>, so the run never hangs.
/// </summary>
public static class TextureWatchdog
{
    /// <summary>Limits: no progress for StallTimeout, or longer than MaxPerFile in all; Grace = how long a cancelled job may take to stop.</summary>
    public sealed record Limits(TimeSpan StallTimeout, TimeSpan MaxPerFile, TimeSpan Grace)
    {
        public static Limits Default { get; } = new(TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(30));
    }

    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(250);

    /// <param name="work">Gets the token to obey and a callback to call whenever it makes progress.</param>
    public static void Run(string path, CancellationToken cancel, Action<CancellationToken, Action> work, Limits? limits = null)
    {
        var (StallTimeout, MaxPerFile, Grace) = limits ?? Limits.Default;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        long start = Stopwatch.GetTimestamp(), last = start;
        // Own thread (not inlined into Wait), so the checks below run while the work runs.
        var task = Task.Factory.StartNew(() => work(cts.Token, () => Interlocked.Exchange(ref last, Stopwatch.GetTimestamp())),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        string? reason = null;
        long stoppedAt = 0;
        while (Task.WaitAny([task], CheckInterval) < 0)   // WaitAny does not throw the work's errors
        {
            long now = Stopwatch.GetTimestamp();
            if (reason is null && !cancel.IsCancellationRequested)
            {
                if (Stopwatch.GetElapsedTime(Interlocked.Read(ref last), now) > StallTimeout)
                    reason = $"seit {Minutes(StallTimeout)} kein Fortschritt";
                else if (Stopwatch.GetElapsedTime(start, now) > MaxPerFile)
                    reason = $"dauert länger als {Minutes(MaxPerFile)}";
                if (reason is not null) { stoppedAt = now; cts.Cancel(); }
            }
            else if (stoppedAt == 0 && cancel.IsCancellationRequested) stoppedAt = now;   // the user cancelled
            if (stoppedAt != 0 && Stopwatch.GetElapsedTime(stoppedAt, now) > Grace) break; // the work ignores the cancel: leave it
        }

        if (!task.IsCompleted)
        {
            if (cancel.IsCancellationRequested) throw new OperationCanceledException(cancel);
            throw new TextureTimeoutException(path, reason ?? "reagiert nicht");
        }
        cts.Dispose();
        if (reason is not null && !cancel.IsCancellationRequested && task.Exception?.InnerException is OperationCanceledException)
            throw new TextureTimeoutException(path, reason);
        task.GetAwaiter().GetResult();   // the work's own error, unchanged
    }

    private static string Minutes(TimeSpan t) => t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0} Minuten" : $"{t.TotalSeconds:0.#} Sekunden";
}
