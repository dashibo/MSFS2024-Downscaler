using System.Globalization;
using DownScaler24K.Core.Packages;
using DownScaler24K.Core.Textures;
using DownScaler24K.App.Resources;

namespace DownScaler24K.App.Services;

/// <summary>Formatting of numbers, sizes and enum values for the German user interface.</summary>
public static class Display
{
    /// <summary>Number and date format of the chosen UI language.</summary>
    public static CultureInfo Culture => CultureInfo.CurrentUICulture;

    /// <summary>Short date and time in the UI language (01.12.2026 13:06 / 12/1/2026 1:06 PM).</summary>
    public static string DateTime(System.DateTime d) => d.ToString("g", Culture);

    public static string Bytes(long bytes)
    {
        double mb = bytes / 1048576.0;
        if (mb >= 1024) return (mb / 1024).ToString("0.00", Culture) + " GB";
        if (mb >= 10) return mb.ToString("0", Culture) + " MB";
        if (mb >= 0.1) return mb.ToString("0.0", Culture) + " MB";
        return (bytes / 1024.0).ToString("0", Culture) + " KB";
    }

    public static string Count(int n) => n.ToString("N0", Culture);

    /// <summary>8192 → "8K", 512 → "512".</summary>
    public static string SizeClass(int side) => side >= 1024 && side % 1024 == 0 ? side / 1024 + "K" : side.ToString(Culture);

    public static string Resolution(int w, int h) => w == h ? $"{SizeClass(w)} · {w}²" : $"{w} × {h}";

    public static string Format(PixelFormat f) => PixelFormatInfo.DisplayName(f);

    public static string Category(TextureCategory c) => c switch
    {
        TextureCategory.ExteriorColor => Strings.Category_ExteriorColor,
        TextureCategory.ExteriorNormalMaterial => Strings.Category_ExteriorNormalMaterial,
        _ => Strings.Category_Cockpit,
    };

    public static string Role(TextureRole r) => r switch
    {
        TextureRole.Color => Strings.Role_Color,
        TextureRole.Normal => Strings.Role_Normal,
        TextureRole.Material => Strings.Role_Material,
        _ => Strings.Role_Linear,
    };

    public static string Simulator(SimulatorFormat s) => s switch
    {
        SimulatorFormat.Msfs2024 => "MSFS 2024",
        SimulatorFormat.Msfs2020 => "MSFS 2020",
        _ => Strings.Simulator_Unknown,
    };

    /// <summary>Texture format of a package ("2024-Format" = KTX2, "2020-Format" = DDS); "–" without textures.</summary>
    public static string PackageFormat(SimulatorFormat s) => s switch
    {
        SimulatorFormat.Msfs2024 => Strings.Format_2024,
        SimulatorFormat.Msfs2020 => Strings.Format_2020,
        _ => "–",
    };

    public static string F(string format, params object[] args) => string.Format(Culture, format, args);
}
