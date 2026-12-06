using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DownScaler24K.App.Resources;
using DownScaler24K.App.Services;
using DownScaler24K.Core.Backup;

namespace DownScaler24K.App.ViewModels;

public sealed class BackupRowViewModel(BackupInfo backup)
{
    public BackupInfo Backup { get; } = backup;
    public string Title { get; } = string.IsNullOrWhiteSpace(backup.Title) ? backup.PackageName : backup.Title;
    public string PackageRoot { get; } = backup.PackageRoot;
    public string Created { get; } = Display.F(Strings.Backups_Created, Display.DateTime(backup.Created));
    public string Rules { get; } = backup.Rules;
    public string Files { get; } = Display.F(Strings.Backups_Files, Display.Count(backup.Files.Count), Display.Bytes(backup.BytesBefore), Display.Bytes(backup.BytesAfter));
    public bool IsIncomplete { get; } = backup.State != BackupState.Complete;
    public bool PackageMissing { get; } = !Directory.Exists(backup.PackageRoot);
    public string StateText => IsIncomplete ? Strings.Backups_Incomplete : PackageMissing ? Strings.Backups_Missing : "";
}

/// <summary>All backups made by "replace with backup"; restore puts the originals back into the package.</summary>
public sealed partial class BackupsViewModel : ObservableObject
{
    private readonly PackageViewModel package;

    public BackupsViewModel(PackageViewModel package)
    {
        this.package = package;
        // Restore and delete are blocked while a run or restore is going: re-check when that changes.
        package.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PackageViewModel.IsRunning))
            {
                DeleteAllCommand.NotifyCanExecuteChanged();
                RestoreCommand.NotifyCanExecuteChanged();
            }
        };
    }

    public ObservableCollection<BackupRowViewModel> Items { get; } = [];
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(DeleteAllCommand))] private bool isEmpty = true;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(DeleteAllCommand), nameof(RestoreCommand))] private bool isBusy;
    partial void OnIsBusyChanged(bool value) => Services.BusyMarker.Set(this, value);
    [ObservableProperty] private string summary = "";

    [RelayCommand]
    public async Task Refresh()
    {
        var roots = SettingsService.Load().KnownBackupRoots().ToList();
        var list = await Task.Run(() => BackupStore.FindAll(roots));
        Items.Clear();
        foreach (var b in list) Items.Add(new BackupRowViewModel(b));
        IsEmpty = Items.Count == 0;
        Summary = Display.F(Strings.Backups_Summary, Display.Count(Items.Count), Display.Bytes(list.Sum(b => b.BytesBefore)));
    }

    private bool CanDeleteAll() => !IsEmpty && !IsBusy && !package.IsRunning;

    /// <summary>Deletes every backup found, after a clear warning: the originals are lost and nothing can be restored.</summary>
    [RelayCommand(CanExecute = nameof(CanDeleteAll))]
    private async Task DeleteAll()
    {
        var backups = Items.Select(i => i.Backup).ToList();
        if (backups.Count == 0) return;
        int incomplete = backups.Count(b => b.State != BackupState.Complete);
        string text = Display.F(Strings.Dlg_DeleteAllBackups, Display.Count(backups.Count), Display.Bytes(backups.Sum(b => b.BytesBefore)), Environment.NewLine)
                      + (incomplete > 0 ? Environment.NewLine + Environment.NewLine + Display.F(Strings.Dlg_DeleteIncomplete, Display.Count(incomplete)) : "");
        if (System.Windows.MessageBox.Show(System.Windows.Application.Current.MainWindow, text, Strings.Dlg_Title, System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.No) != System.Windows.MessageBoxResult.Yes) return;

        IsBusy = true;
        var failed = new List<string>();
        try
        {
            failed = await Task.Run(() =>
            {
                var errors = new List<string>();
                foreach (var b in backups)
                {
                    try { BackupStore.Delete(b); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    { errors.Add($"{(string.IsNullOrWhiteSpace(b.Title) ? b.PackageName : b.Title)} ({ex.Message})"); }
                }
                return errors;
            });
        }
        finally
        {
            IsBusy = false;
        }
        await Refresh();
        if (failed.Count > 0)
            System.Windows.MessageBox.Show(System.Windows.Application.Current.MainWindow, Display.F(Strings.Dlg_DeleteFailed, Environment.NewLine, string.Join(Environment.NewLine, failed)),
                Strings.Dlg_Title, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
        if (package.Folder is not null) await package.RescanKeepingMessage(); // "already reduced" notices are gone now
    }

    private bool CanRestore(BackupRowViewModel? row) => !IsBusy && !package.IsRunning;

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task Restore(BackupRowViewModel row)
    {
        if (await package.RestoreAsync(row.Backup, askFirst: true) is null) return;   // not done (no, simulator, busy)
        await Refresh();
        if (package.Shows(row.PackageRoot))
            await package.RescanKeepingMessage();
    }

    [RelayCommand]
    private static void OpenFolder(BackupRowViewModel row)
    {
        if (Directory.Exists(row.Backup.Directory))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{row.Backup.Directory}\"") { UseShellExecute = true });
    }
}
