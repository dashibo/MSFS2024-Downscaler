using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Packages;

public enum SimulatorFormat
{
    Unknown,
    Msfs2020,
    Msfs2024,
}

/// <summary>What a texture is used for, derived from its .json flags and file name.</summary>
public enum TextureRole
{
    Color,
    Normal,
    Material,
    Linear,
}

/// <summary>Rule category the user sets target sizes for.</summary>
public enum TextureCategory
{
    ExteriorColor,
    ExteriorNormalMaterial,
    Cockpit,
}

/// <summary>Content of the MSFS sidecar file "&lt;texture&gt;.json".</summary>
public sealed record TextureSidecar(IReadOnlyList<string> Flags, bool HasTransparency)
{
    public bool Has(string flag) => Flags.Any(f => f.Equals(flag, StringComparison.OrdinalIgnoreCase));
    public bool NoGammaCorrection => Has("FL_BITMAP_NO_GAMMA_CORRECTION");
    public bool IsTangentNormalMap => Has("FL_BITMAP_TANGENT_DXT5N");
    public bool IsMetalRoughAo => Has("FL_BITMAP_METAL_ROUGH_AO_DATA");
    public bool WantsMipmaps => Has("FL_BITMAP_MIPMAP");
}

public sealed class TextureEntry
{
    public required string RelativePath { get; init; }
    public required string FullPath { get; init; }
    public required long FileLength { get; init; }

    /// <summary>Header information; null when the file could not be read (see <see cref="Error"/>).</summary>
    public TextureInfo? Info { get; init; }
    public string? Error { get; init; }
    public TextureSidecar? Sidecar { get; init; }
    public required TextureRole Role { get; init; }
    public required TextureCategory Category { get; init; }

    public string Name => Path.GetFileName(RelativePath);
    public string Directory => Path.GetDirectoryName(RelativePath) ?? "";
    public bool IsUsable => Info is { IsSupported: true };

    /// <summary>Problem to show the user, or null.</summary>
    public string? Problem => Error ?? Info?.UnsupportedReason;

    /// <summary>
    /// sRGB colour space for colour textures. MSFS stores most textures with a UNORM format and marks
    /// linear data with FL_BITMAP_NO_GAMMA_CORRECTION, so the sidecar wins over the pixel format.
    /// </summary>
    public bool IsSrgb => Info?.IsSrgb == true || (Role == TextureRole.Color && Sidecar?.NoGammaCorrection != true);
}

public sealed record PackageFile(string RelativePath, long Length);

public sealed record ThumbnailEntry(string RelativePath, string FullPath, int Width, int Height, long FileLength);

public sealed record PackageManifest(string? Title, string? ContentType, string? Creator, string? PackageVersion, string? MinimumGameVersion);

public sealed class PackageScan
{
    public required string RootPath { get; init; }
    public required string FolderName { get; init; }
    public PackageManifest? Manifest { get; init; }
    public required IReadOnlyList<TextureEntry> Textures { get; init; }
    public required IReadOnlyList<ThumbnailEntry> Thumbnails { get; init; }

    /// <summary>Every file of the package (relative path and size), links below the root excluded.</summary>
    public required IReadOnlyList<PackageFile> Files { get; init; }

    /// <summary>Relative folders (below the root) that contain their own manifest.json.</summary>
    public required IReadOnlyList<string> NestedPackages { get; init; }

    /// <summary>Relative folders that are links (junctions/symlinks) inside the package; not followed.</summary>
    public required IReadOnlyList<string> SkippedLinks { get; init; }

    public required int OtherFileCount { get; init; }
    public required long TotalBytes { get; init; }
    public bool HasLayoutJson { get; init; }
    public bool IsLinkedRoot { get; init; }

    public string Title => string.IsNullOrWhiteSpace(Manifest?.Title) ? FolderName : Manifest!.Title!;

    public SimulatorFormat Simulator =>
        Textures.Count == 0 ? SimulatorFormat.Unknown
        : Textures.Any(t => t.FullPath.EndsWith(".ktx2", StringComparison.OrdinalIgnoreCase)) ? SimulatorFormat.Msfs2024
        : SimulatorFormat.Msfs2020;
}
