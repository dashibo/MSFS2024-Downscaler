using System.IO;
using System.Threading;

namespace DownScaler24K.App.Services;

/// <summary>
/// Holds the named mutex <see cref="Name"/> while the app reduces, replaces, restores or deletes backups.
/// The installer checks for it (Inno Setup CheckForMutexes) and never closes the app in the middle of such work.
/// Only the existence of the mutex counts, it is never owned, so creating and disposing it works on any thread.
/// </summary>
public static class BusyMarker
{
    /// <summary>Contract with installer\DownScaler24K.iss (BusyMutex) - never rename.</summary>
    public const string Name = "DownScaler24K.Busy";

    private static readonly Lock Gate = new();
    private static readonly HashSet<object> Owners = [];
    private static Mutex? _mutex;

    public static void Set(object owner, bool busy)
    {
        lock (Gate)
        {
            if (busy) Owners.Add(owner); else Owners.Remove(owner);
            if (Owners.Count > 0 && _mutex is null)
            {
                try { _mutex = new Mutex(false, Name); }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException) { }
            }
            else if (Owners.Count == 0 && _mutex is not null)
            {
                _mutex.Dispose();
                _mutex = null;
            }
        }
    }

    public static bool IsBusy { get { lock (Gate) return Owners.Count > 0; } }
}
