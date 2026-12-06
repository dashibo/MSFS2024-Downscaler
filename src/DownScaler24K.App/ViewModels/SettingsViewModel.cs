using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DownScaler24K.App.Resources;
using DownScaler24K.App.Services;
using Microsoft.Win32;

namespace DownScaler24K.App.ViewModels;

public sealed record LanguageOption(string Key, string Title) { public override string ToString() => Title; }

/// <summary>Language, design and backup location – everything is saved immediately.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly string _startLanguage;
    private bool _loading;

    /// <summary>Update check and links (shared with the main window).</summary>
    public UpdateViewModel Updates { get; }

    public SettingsViewModel(UpdateViewModel updates)
    {
        Updates = updates;
        _loading = true;
        var s = SettingsService.Load();
        _startLanguage = s.Language;
        Languages = [new("system", Strings.Settings_LangSystem), new("de", "Deutsch"), new("en", "English")];
        selectedLanguage = Languages.FirstOrDefault(l => l.Key == s.Language) ?? Languages[0];
        ThemeOptions =
        [
            new ThemeOption(ThemeService.System, Strings.Theme_System),
            new ThemeOption(ThemeService.Light, Strings.Theme_Light),
            new ThemeOption(ThemeService.Dark, Strings.Theme_Dark),
        ];
        selectedTheme = ThemeOptions.First(t => t.Key == ThemeService.Current);
        backupAutomatic = s.BackupFolder is null;
        backupFolder = s.BackupFolder ?? "";
        writeReports = s.WriteReports;
        _loading = false;
    }

    // ---- Language ----
    public IReadOnlyList<LanguageOption> Languages { get; }
    [ObservableProperty] private LanguageOption selectedLanguage;
    [ObservableProperty] private bool restartNeeded;

    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        if (_loading) return;
        Update(s => s.Language = value.Key);
        RestartNeeded = value.Key != _startLanguage;
    }

    [RelayCommand]
    private static void Restart()
    {
        string? exe = Environment.ProcessPath;
        if (exe is null) return;
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        Application.Current.Shutdown();
    }

    // ---- Design ----
    public IReadOnlyList<ThemeOption> ThemeOptions { get; }
    [ObservableProperty] private ThemeOption selectedTheme;

    partial void OnSelectedThemeChanged(ThemeOption value)
    {
        if (_loading) return;
        ThemeService.Apply(value.Key);
        Update(s => s.Theme = value.Key);
    }

    // ---- Backup location ----
    [ObservableProperty] private bool backupAutomatic;
    [ObservableProperty] private string backupFolder;

    partial void OnBackupAutomaticChanged(bool value)
    {
        if (_loading) return;
        if (!value && string.IsNullOrEmpty(BackupFolder)) { PickBackupFolder(); if (string.IsNullOrEmpty(BackupFolder)) { BackupAutomatic = true; return; } }
        Update(s => s.BackupFolder = value ? null : BackupFolder);
    }

    [RelayCommand]
    private void PickBackupFolder()
    {
        var dialog = new OpenFolderDialog { Title = Strings.Settings_BackupPick };
        if (dialog.ShowDialog() != true) return;
        BackupFolder = dialog.FolderName;
        if (!BackupAutomatic) Update(s => s.BackupFolder = BackupFolder);
        else BackupAutomatic = false;
    }

    /// <summary>Reads the saved values again (the backup folder can also be chosen on the folder page).</summary>
    public void Reload()
    {
        _loading = true;
        var s = SettingsService.Load();
        BackupAutomatic = s.BackupFolder is null;
        BackupFolder = s.BackupFolder ?? "";
        WriteReports = s.WriteReports;
        _loading = false;
    }

    // ---- Troubleshooting ----
    [ObservableProperty] private bool writeReports;

    partial void OnWriteReportsChanged(bool value)
    {
        if (!_loading) Update(s => s.WriteReports = value);
    }

    // ---- Columns ----
    [RelayCommand]
    private static void ResetColumns() => Update(s => s.VisibleColumns.Clear());

    private static void Update(Action<AppSettings> change)
    {
        var s = SettingsService.Load();
        change(s);
        SettingsService.Save(s);
    }
}
