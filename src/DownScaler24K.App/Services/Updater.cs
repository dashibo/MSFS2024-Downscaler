using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using DownScaler24K.Core.Updates;
using Microsoft.Win32;

namespace DownScaler24K.App.Services;

/// <summary>
/// Update over GitHub Releases: asks for the latest release, downloads the new EXE, checks it against the
/// published SHA-256 checksum and swaps it with the running one. Nothing about the user or the machine is sent
/// (a fixed User-Agent only, which GitHub requires). Nothing is installed without a click.
/// </summary>
public static class Updater
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    static Updater()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("DownScaler24K-Updater");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    /// <summary>"owner/repo" the releases come from (set at build time), or null.</summary>
    public static string? Repo { get; } = Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdateRepo")?.Value
        is { Length: > 0 } r && r.Contains('/') ? r.Trim() : null;

    public static Version Current { get; } = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);

    /// <summary>The finished build is one EXE; a development build is a folder of files and cannot replace itself.</summary>
#pragma warning disable IL3000 // Assembly.Location is empty in a single-file app – exactly what is tested here
    public static bool IsSingleFile => string.IsNullOrEmpty(typeof(Updater).Assembly.Location);
#pragma warning restore IL3000

    public static string ReleasesPage => Repo is null ? AppInfo.RepoUrl : $"https://github.com/{Repo}/releases";

    /// <summary>The latest published release, or null when the repository has none yet (or only drafts/pre-releases).</summary>
    public static async Task<ReleaseInfo?> LatestAsync(CancellationToken cancel = default)
    {
        if (Repo is null) throw new InvalidOperationException("Kein GitHub-Repository hinterlegt.");
        using var res = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", cancel);
        if (res.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        res.EnsureSuccessStatusCode();
        return Releases.Parse(await res.Content.ReadAsStringAsync(cancel));
    }

    /// <summary>
    /// Downloads the release's EXE next to the running one, compares its SHA-256 with the published checksum and
    /// swaps the two. On any error nothing is replaced. Returns the path of the EXE to start.
    /// </summary>
    public static async Task<string> DownloadAndReplaceAsync(ReleaseInfo rel, IProgress<int>? progress = null, CancellationToken cancel = default)
    {
        if (rel.ExeUrl is null) throw new InvalidOperationException($"Das Release {rel.Tag} enthält keine {Releases.ExeName}.");
        if (rel.ShaUrl is null) throw new InvalidOperationException($"Das Release {rel.Tag} hat keine Prüfsumme – ohne Prüfsumme wird nicht aktualisiert.");
        if (!IsSingleFile) throw new InvalidOperationException("Die Aktualisierung funktioniert nur mit der fertigen EXE, nicht mit einem Entwicklungs-Build.");

        string target = Environment.ProcessPath ?? throw new InvalidOperationException("Der Pfad der laufenden EXE ist unbekannt.");
        string expected = Releases.ParseChecksum(await Http.GetStringAsync(rel.ShaUrl, cancel))
                          ?? throw new InvalidDataException("Die Prüfsummen-Datei ist nicht lesbar.");
        string temp = Path.Combine(Path.GetDirectoryName(target)!, $"DownScaler24K.{rel.Version}.download");
        try
        {
            using (var res = await Http.GetAsync(rel.ExeUrl, HttpCompletionOption.ResponseHeadersRead, cancel))
            {
                res.EnsureSuccessStatusCode();
                long total = res.Content.Headers.ContentLength ?? rel.ExeSize, done = 0;
                await using var input = await res.Content.ReadAsStreamAsync(cancel);
                await using var output = File.Create(temp);
                var buffer = new byte[81920];
                int n;
                while ((n = await input.ReadAsync(buffer, cancel)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, n), cancel);
                    done += n;
                    if (total > 0) progress?.Report((int)Math.Min(100, done * 100 / total));
                }
            }

            string actual;
            await using (var f = File.OpenRead(temp))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(f, cancel)).ToLowerInvariant();
            if (actual != expected)
                throw new InvalidDataException("Der Download passt nicht zur veröffentlichten Prüfsumme und wurde verworfen. Es wurde nichts ersetzt.");

            // The running EXE can be renamed (not overwritten): move it aside, move the new one into its place.
            string old = target + ".old";
            if (File.Exists(old)) File.Delete(old);
            File.Move(target, old);
            try { File.Move(temp, target); }
            catch { File.Move(old, target); throw; }
            return target;
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Starts the new EXE (it waits until this process has ended) – the caller then quits the app.</summary>
    public static void StartNew(string exe) =>
        Process.Start(new ProcessStartInfo(exe, $"--wait-pid {Environment.ProcessId}") { UseShellExecute = false });

    /// <summary>
    /// First thing at startup: after an update, wait for the old process (given as "--wait-pid N"), remove the
    /// EXE it left behind and bring the version shown in "Installed apps" up to date.
    /// </summary>
    public static void OnStartup(string[] args)
    {
        int i = Array.IndexOf(args, "--wait-pid");
        if (i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out int pid))
        {
            try { using var old = Process.GetProcessById(pid); old.WaitForExit(30_000); }
            catch (ArgumentException) { }            // already gone
            catch (InvalidOperationException) { }
        }
        try
        {
            string? old = Environment.ProcessPath is { } p ? p + ".old" : null;
            if (old is not null && File.Exists(old)) File.Delete(old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // still in use: next start
        RefreshInstalledVersion();
    }

    /// <summary>Uninstall entry written by the installer (per user). The name must match AppId in installer\DownScaler24K.iss.</summary>
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6B1E0C52-7C0F-4D0A-9E7B-24D0A5C1E2F4}_is1";

    /// <summary>An installed copy that updated itself still shows the old version in Windows' app list: correct it.</summary>
    private static void RefreshInstalledVersion()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallKey, writable: true);
            if (key is null || Environment.ProcessPath is not { } exe) return;
            string? location = (key.GetValue("InstallLocation") as string)?.TrimEnd('\\');
            if (!string.Equals(location, Path.GetDirectoryName(exe)?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;   // a portable copy elsewhere
            string version = Current.ToString(3);   // as the installer writes it, e.g. "1.3.0"
            if (key.GetValue("DisplayVersion") as string != version) key.SetValue("DisplayVersion", version);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }
}
