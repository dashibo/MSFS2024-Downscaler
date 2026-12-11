using System.Text.RegularExpressions;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Packages;

/// <summary>Suggests role and rule category for a texture. The user can override the category later.</summary>
public static partial class TextureClassifier
{
    public static TextureRole Role(string fileName, TextureSidecar? sidecar, PixelFormat format)
    {
        string name = BaseName(fileName);
        if (sidecar?.IsTangentNormalMap == true || format == PixelFormat.BC5 || NormalName().IsMatch(name))
            return TextureRole.Normal;
        if (sidecar?.IsMetalRoughAo == true || MaterialName().IsMatch(name))
            return TextureRole.Material;
        if (sidecar?.NoGammaCorrection == true)
            return TextureRole.Linear;
        return TextureRole.Color;
    }

    public static TextureCategory Category(string relativePath, TextureRole role)
    {
        string normalized = relativePath.Replace('/', '\\');
        string[] parts = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        string file = parts.Length > 0 ? parts[^1] : "";
        bool cockpit = parts.Take(parts.Length - 1).Any(IsCockpitFolder) || CockpitName().IsMatch(BaseName(file));
        if (cockpit) return TextureCategory.Cockpit;
        return role == TextureRole.Color ? TextureCategory.ExteriorColor : TextureCategory.ExteriorNormalMaterial;
    }

    /// <summary>"…_COMP": the MSFS name for a combined occlusion (R), roughness (G) and metal (B) texture.</summary>
    public static bool IsCompName(string fileName) => BaseName(fileName).EndsWith("_COMP", StringComparison.OrdinalIgnoreCase);

    /// <summary>"PMDG_NG3_VC_08_ALBEDO.PNG.KTX2" → "PMDG_NG3_VC_08_ALBEDO".</summary>
    public static string BaseName(string fileName)
    {
        string n = fileName;
        foreach (string ext in new[] { ".ktx2", ".dds" })
            if (n.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { n = n[..^ext.Length]; break; }
        foreach (string ext in new[] { ".png", ".tif", ".tiff", ".jpg", ".jpeg", ".tga", ".bmp" })
            if (n.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { n = n[..^ext.Length]; break; }
        return n;
    }

    private static bool IsCockpitFolder(string folder) =>
        folder.StartsWith("texture", StringComparison.OrdinalIgnoreCase)
        && (folder.Contains("interior", StringComparison.OrdinalIgnoreCase)
            || folder.EndsWith(".vc", StringComparison.OrdinalIgnoreCase)
            || folder.Contains(".vc.", StringComparison.OrdinalIgnoreCase)
            || folder.Contains("cockpit", StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"(_N|_NRM|_NORM|_NORMAL|_NORMALS|_DN)$", RegexOptions.IgnoreCase)]
    private static partial Regex NormalName();

    [GeneratedRegex(@"(_COMP|_M|_MRA|_ORM|_MR|_METAL|_ROUGH|_DM)$", RegexOptions.IgnoreCase)]
    private static partial Regex MaterialName();

    [GeneratedRegex(@"(^|_)VC(_|\d|$)", RegexOptions.IgnoreCase)]
    private static partial Regex CockpitName();
}
