using System.IO;
using System.Text.Json;

namespace DownScaler24K.App.Services;

public sealed class AppSettings
{
    public string Theme { get; set; } = ThemeService.System;

    /// <summary>Name of the preset used last (built-in or custom).</summary>
    public string? LastPreset { get; set; }

    /// <summary>Presets the user saved.</summary>
    public List<SavedPreset> Presets { get; set; } = [];

    /// <summary>"system", "de" or "en".</summary>
    public string Language { get; set; } = "system";

    /// <summary>Only read from older settings files; merged into <see cref="LibraryFolders"/>.</summary>
    public List<string>? CommunityFolders { get; set; }

    /// <summary>Fixed backup folder; null = automatic (same drive as the package).</summary>
    public string? BackupFolder { get; set; }

    /// <summary>Optional table columns the user switched on, per table.</summary>
    public Dictionary<string, List<string>> VisibleColumns { get; set; } = [];

    /// <summary>All folders with add-ons the user added: Community folder, add-on linker libraries, …</summary>
    public List<string> LibraryFolders { get; set; } = [];

    /// <summary>Backup roots that were used, so backups on other drives are found again.</summary>
    public List<string> BackupRoots { get; set; } = [];

    /// <summary>Save a text report after each run (only for troubleshooting).</summary>
    public bool WriteReports { get; set; }

    /// <summary>Ask GitHub for a newer version at startup (off by default; at most about once a day).</summary>
    public bool CheckUpdates { get; set; }

    /// <summary>When GitHub was asked last (UTC).</summary>
    public DateTime? LastUpdateCheck { get; set; }

    /// <summary>All places where backups may be: used roots plus the default on the system drive.</summary>
    /// <remarks>
    /// Also the automatic folder X:\DownScaler24K_Backup on every fixed drive: backups there are found again even
    /// when the settings file was lost.
    /// </remarks>
    public IEnumerable<string> KnownBackupRoots() =>
        BackupRoots.Concat(BackupFolder is null ? [] : [BackupFolder])
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DownScaler24K", "Backups"))
            .Concat(FixedDriveRoots())
            .Distinct(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> FixedDriveRoots()
    {
        var roots = new List<string>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
                if (d.DriveType == DriveType.Fixed && d.IsReady)
                    roots.Add(Path.Combine(d.RootDirectory.FullName, DownScaler24K.Core.Backup.BackupStore.FolderName));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return roots;
    }
}

public sealed class SavedPreset
{
    public string Name { get; set; } = "";
    public int ExteriorColor { get; set; }
    public int ExteriorNormalMaterial { get; set; }
    public int Cockpit { get; set; }
}

/// <summary>Stores user settings in %AppData%\DownScaler24K\settings.json.</summary>
public static class SettingsService
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DownScaler24K", "settings.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private static bool _brokenKept;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options) ?? new AppSettings();
                // A hand-edited file may hold "null" for lists or texts.
                s.Presets = s.Presets?.Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Name)).ToList() ?? [];
                s.LibraryFolders = s.LibraryFolders?.Where(f => !string.IsNullOrWhiteSpace(f)).ToList() ?? [];
                s.BackupRoots = s.BackupRoots?.Where(f => !string.IsNullOrWhiteSpace(f)).ToList() ?? [];
                s.VisibleColumns ??= [];
                foreach (string key in s.VisibleColumns.Keys.ToList()) s.VisibleColumns[key] ??= [];
                s.Theme ??= ThemeService.System;
                s.Language ??= "system";
                if (string.IsNullOrWhiteSpace(s.BackupFolder)) s.BackupFolder = null;
                if (s.CommunityFolders is { Count: > 0 } old)
                    s.LibraryFolders.InsertRange(0, old.Where(f => !string.IsNullOrWhiteSpace(f) && !s.LibraryFolders.Contains(f, StringComparer.OrdinalIgnoreCase)));
                s.CommunityFolders = null;
                return s;
            }
        }
        catch (JsonException)
        {
            // A broken settings file must never stop the app: fall back to defaults, but keep the broken file,
            // so presets and the list of backup folders in it are not lost with the next save.
            if (!_brokenKept)
            {
                _brokenKept = true;
                try { File.Copy(FilePath, FilePath + ".defekt", overwrite: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Settings are a convenience; failing to save them is not an error the user must handle.
        }
    }
}
