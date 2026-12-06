using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DownScaler24K.App.Resources;

namespace DownScaler24K.App.ViewModels;

public sealed record NavItem(string Title, string Glyph, ObservableObject Page);

public sealed record ThemeOption(string Key, string Title)
{
    public override string ToString() => Title; // accessible name
}

public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel()
    {
        Package = new PackageViewModel(text => StatusText = text);
        Backups = new BackupsViewModel(Package);
        Updates = new UpdateViewModel(Package);
        Settings = new SettingsViewModel(Updates);
        Package.BackupsChanged += () => _ = Backups.Refresh();
        NavItems =
        [
            new NavItem(Strings.Nav_Package, "", Package),
            new NavItem(Strings.Nav_Backups, "", Backups),
        ];
        selectedNav = NavItems[0];
        currentPage = Package;
        Package.PackageOpened += () => SelectedNav = NavItems[0];
    }

    public PackageViewModel Package { get; }
    public BackupsViewModel Backups { get; }
    public SettingsViewModel Settings { get; }

    /// <summary>Update check, and the links to the project page and Ko-fi.</summary>
    public UpdateViewModel Updates { get; }

    public ObservableCollection<NavItem> NavItems { get; }

    /// <summary>Selected entry of the navigation (null while the settings are open).</summary>
    [ObservableProperty] private NavItem? selectedNav;

    /// <summary>The page shown on the right.</summary>
    [ObservableProperty] private ObservableObject currentPage;

    [ObservableProperty] private string statusText = Strings.Footer_Ready;

    partial void OnSelectedNavChanged(NavItem? value)
    {
        if (value is null) return;
        CurrentPage = value.Page;
        if (value.Page == Backups) _ = Backups.Refresh();
        if (value.Page == Package) Package.RefreshSettings();
    }

    [RelayCommand]
    private void OpenSettings()
    {
        SelectedNav = null;
        Settings.Reload();
        CurrentPage = Settings;
    }
}
