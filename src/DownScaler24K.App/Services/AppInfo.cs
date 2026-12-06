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

    /// <summary>Project page with source and releases.</summary>
    public const string RepoUrl = "https://github.com/dashibo/MSFS2024-Downscaler";

    /// <summary>The author's Ko-fi page (voluntary support).</summary>
    public const string KofiUrl = "https://ko-fi.com/devnull53891";

    /// <summary>Opens one of the app's own links in the browser – only https pages on github.com or ko-fi.com.</summary>
    public static void OpenInBrowser(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) return;
        if (!u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && !u.Host.Equals("ko-fi.com", StringComparison.OrdinalIgnoreCase)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }   // no browser registered
    }

    private static string Format(System.Version? v) =>
        v is null ? "?" : v.Build > 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
}
