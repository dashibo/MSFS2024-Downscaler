using System.Reflection;

namespace DownScaler24K.App.Services;

/// <summary>Version and title, read from the project file's &lt;Version&gt; – the only place the version is set.</summary>
public static class AppInfo
{
    /// <summary>"1.1" (major.minor), or "1.1.2" when a patch number is set.</summary>
    public static string Version { get; } = Format(Assembly.GetExecutingAssembly().GetName().Version);

    /// <summary>Shown after the coloured "DownScaler24K" in the title bar.</summary>
    public static string TitleSuffix { get; } = $" - by kobiwaldi v{Version}";

    /// <summary>Window title (taskbar, Alt+Tab).</summary>
    public static string Title { get; } = "DownScaler24K" + TitleSuffix;

    private static string Format(System.Version? v) =>
        v is null ? "?" : v.Build > 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
}
