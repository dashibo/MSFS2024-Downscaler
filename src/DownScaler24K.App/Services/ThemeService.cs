using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace DownScaler24K.App.Services;

/// <summary>Light, dark or follow Windows. Uses WPF's Fluent ThemeMode and keeps brand colours in sync.</summary>
public static class ThemeService
{
    public const string System = "system";
    public const string Light = "light";
    public const string Dark = "dark";

    private static readonly Color GoldLight = Color.FromRgb(0xA8, 0x79, 0x00);
    private static readonly Color GoldDark = Color.FromRgb(0xF5, 0xC5, 0x42);

    public static string Current { get; private set; } = System;

    public static void Initialize(string? mode)
    {
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General && Current == System)
                Application.Current?.Dispatcher.Invoke(UpdateBrandColors);
        };
        Apply(mode ?? System);
    }

    public static void Apply(string mode)
    {
        Current = mode is Light or Dark ? mode : System;
        Application.Current.ThemeMode = Current switch
        {
            Light => ThemeMode.Light,
            Dark => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
        UpdateBrandColors();
    }

    public static bool IsDark => Current switch
    {
        Light => false,
        Dark => true,
        _ => WindowsUsesDarkApps(),
    };

    private static void UpdateBrandColors()
    {
        var brush = new SolidColorBrush(IsDark ? GoldDark : GoldLight);
        brush.Freeze();
        Application.Current.Resources["BrandGoldBrush"] = brush;
    }

    private static bool WindowsUsesDarkApps()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
    }
}
