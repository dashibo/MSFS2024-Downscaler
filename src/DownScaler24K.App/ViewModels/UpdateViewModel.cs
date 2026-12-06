using System.IO;
using System.Net.Http;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DownScaler24K.App.Resources;
using DownScaler24K.App.Services;
using DownScaler24K.Core.Updates;

namespace DownScaler24K.App.ViewModels;

/// <summary>
/// Update check and self-update over GitHub Releases. The check at startup is opt-in and runs at most about
/// once a day; "check now" always works. A new version is only shown – installing needs a click and a yes.
/// </summary>
public sealed partial class UpdateViewModel : ObservableObject
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(20);
    private readonly PackageViewModel _package;
    private bool _loading;

    public UpdateViewModel(PackageViewModel package)
    {
        _package = package;
        _loading = true;
        checkAtStartup = SettingsService.Load().CheckUpdates;
        _loading = false;
        _package.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PackageViewModel.IsRunning)) InstallCommand.NotifyCanExecuteChanged();
        };
    }

    public string CurrentVersion { get; } = Display.F(Strings.Update_Current, Updater.Current.ToString(3));

    /// <summary>Ask GitHub at startup (off by default).</summary>
    [ObservableProperty] private bool checkAtStartup;

    partial void OnCheckAtStartupChanged(bool value)
    {
        if (_loading) return;
        var s = SettingsService.Load();
        s.CheckUpdates = value;
        SettingsService.Save(s);
        if (value) _ = CheckAsync(quiet: true);
    }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CheckNowCommand), nameof(InstallCommand))] private bool isChecking;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CheckNowCommand), nameof(InstallCommand))] private bool isInstalling;
    [ObservableProperty] private int progress;

    /// <summary>Result of the last check, shown on the settings page.</summary>
    [ObservableProperty] private string status = "";
    [ObservableProperty] private bool statusIsError;

    /// <summary>The newer release, if there is one.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasUpdate), nameof(ShowNotice), nameof(NoticeText)), NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private ReleaseInfo? available;

    /// <summary>The notice bar in the main window was closed for this session.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowNotice))] private bool noticeDismissed;

    public bool HasUpdate => Available is not null;
    public bool ShowNotice => HasUpdate && !NoticeDismissed;
    public string NoticeText => Available is { } a ? Display.F(Strings.Update_Available, a.Version.ToString(3), Updater.Current.ToString(3)) : "";

    /// <summary>At startup: only when switched on, and not more often than about once a day.</summary>
    public async Task CheckAtStartupAsync()
    {
        var s = SettingsService.Load();
        if (!s.CheckUpdates) return;
        if (s.LastUpdateCheck is { } last && DateTime.UtcNow - last < CheckInterval && DateTime.UtcNow >= last) return;
        await CheckAsync(quiet: true);
    }

    private bool CanCheck() => !IsChecking && !IsInstalling;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task CheckNow() => CheckAsync(quiet: false);

    /// <param name="quiet">Startup check: errors (no network …) are not shown.</param>
    private async Task CheckAsync(bool quiet)
    {
        if (IsChecking || IsInstalling) return;
        IsChecking = true;
        if (!quiet) { Status = Strings.Update_Checking; StatusIsError = false; }
        try
        {
            var latest = await Updater.LatestAsync();
            var s = SettingsService.Load();
            s.LastUpdateCheck = DateTime.UtcNow;
            SettingsService.Save(s);

            if (latest is not null && Releases.IsNewer(latest.Version, Updater.Current))
            {
                NoticeDismissed = false;
                Available = latest;
                Status = NoticeText;
            }
            else
            {
                Available = null;
                Status = latest is null ? Strings.Update_NoRelease : Display.F(Strings.Update_UpToDate, Updater.Current.ToString(3));
            }
            StatusIsError = false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            if (!quiet) { Status = Display.F(Strings.Update_CheckFailed, ex.Message); StatusIsError = true; }
        }
        finally { IsChecking = false; }
    }

    private bool CanInstall() => HasUpdate && !IsChecking && !IsInstalling && !_package.IsRunning;

    /// <summary>Downloads the new version, checks it and restarts the app – after an explicit yes.</summary>
    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task Install()
    {
        if (Available is not { } release) return;
        var owner = Application.Current.MainWindow;

        // A release without the single EXE and its checksum, or a development build: only the release page helps.
        if (release.ExeUrl is null || release.ShaUrl is null || !Updater.IsSingleFile)
        {
            if (MessageBox.Show(owner, Display.F(Strings.Update_ManualOnly, release.Version.ToString(3), Environment.NewLine), Strings.Dlg_Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes) == MessageBoxResult.Yes)
                OpenReleasePage();
            return;
        }
        if (MessageBox.Show(owner, Display.F(Strings.Update_Confirm, release.Version.ToString(3), Updater.Current.ToString(3), Environment.NewLine), Strings.Dlg_Title,
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;

        IsInstalling = true;
        Progress = 0;
        Status = Display.F(Strings.Update_Downloading, 0);
        StatusIsError = false;
        try
        {
            var progress = new Progress<int>(p => { Progress = p; Status = Display.F(Strings.Update_Downloading, p); });
            string exe = await Updater.DownloadAndReplaceAsync(release, progress);
            Updater.StartNew(exe);
            Application.Current.Shutdown();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException
                                       or InvalidOperationException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            Status = Display.F(Strings.Update_Failed, ex.Message);
            StatusIsError = true;
            MessageBox.Show(owner, Display.F(Strings.Update_FailedDialog, ex.Message, Environment.NewLine), Strings.Dlg_Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { IsInstalling = false; }
    }

    /// <summary>The page of the new release (or all releases) on GitHub.</summary>
    [RelayCommand]
    private void OpenReleasePage() =>
        AppInfo.OpenInBrowser(Available is { } a && Releases.IsGitHubPage(a.PageUrl) ? a.PageUrl : Updater.ReleasesPage);

    [RelayCommand]
    private void DismissNotice() => NoticeDismissed = true;

    [RelayCommand]
    private static void OpenKofi() => AppInfo.OpenInBrowser(AppInfo.KofiUrl);

    [RelayCommand]
    private static void OpenRepo() => AppInfo.OpenInBrowser(AppInfo.RepoUrl);
}
