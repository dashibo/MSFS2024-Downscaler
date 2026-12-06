using System.Globalization;
using System.Windows;
using DownScaler24K.App.Services;

namespace DownScaler24K.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // After an update: wait for the old process, remove the EXE it left behind.
        Updater.OnStartup(e.Args);
        var settings = SettingsService.Load();
        ApplyLanguage(settings.Language);
        // An unexpected error in the window must not close the app silently: show it and keep going.
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            MessageBox.Show(MainWindow ?? Current.MainWindow!, Display.F(DownScaler24K.App.Resources.Strings.Dlg_UnexpectedError, Environment.NewLine, args.Exception.Message),
                DownScaler24K.App.Resources.Strings.Dlg_Title, MessageBoxButton.OK, MessageBoxImage.Error);
        };
        base.OnStartup(e);
        ThemeService.Initialize(settings.Theme);
    }

    /// <summary>German or English UI. "system": German on a German Windows, otherwise English.</summary>
    private static void ApplyLanguage(string language)
    {
        string code = language switch
        {
            "de" => "de-DE",
            "en" => "en-US",
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de" ? "de-DE" : "en-US",
        };
        var culture = CultureInfo.GetCultureInfo(code);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;
        Thread.CurrentThread.CurrentCulture = culture;
    }
}
