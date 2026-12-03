using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Packages;

/// <summary>Textures of one size class, e.g. all 8K textures.</summary>
public sealed record ResolutionGroup(int Size, IReadOnlyList<TextureEntry> Textures)
{
    /// <summary>Smallest size class; everything at or below it is grouped together.</summary>
    public const int SmallestBucket = 256;

    public int Count => Textures.Count;
    public int WithMipmaps => Textures.Count(t => t.Info!.HasMipmaps);
    public IReadOnlyList<PixelFormat> Formats => Textures.Select(t => t.Info!.Format).Distinct().OrderBy(f => f).ToList();
    public long Bytes => Textures.Sum(t => t.FileLength);
}

/// <summary>Summary numbers for the analysis card.</summary>
public sealed class PackageAnalysis
{
    public static readonly int[] Buckets = [8192, 4096, 2048, 1024, 512, ResolutionGroup.SmallestBucket];

    public required int TextureCount { get; init; }
    public required long TextureBytes { get; init; }
    public required int WithMipmaps { get; init; }
    public required int WithoutMipmaps { get; init; }
    public required int Uncompressed { get; init; }
    /// <summary>Texture files that cannot be read (empty files not counted, see <see cref="Empty"/>).</summary>
    public required int Unsupported { get; init; }

    /// <summary>Texture files with 0 bytes – they are taken over unchanged.</summary>
    public int Empty { get; init; }

    /// <summary>Packed KTX2 textures (only lossless reducing via stored mip levels).</summary>
    public int Packed { get; init; }
    public required int ExtensionMismatches { get; init; }
    public required IReadOnlyList<PixelFormat> Formats { get; init; }
    public required IReadOnlyList<TextureContainer> Containers { get; init; }
    public required IReadOnlyDictionary<TextureCategory, int> Categories { get; init; }
    public required IReadOnlyList<ResolutionGroup> Groups { get; init; }
    public required IReadOnlyList<ThumbnailEntry> OversizedThumbnails { get; init; }

    /// <summary>Thumbnails wider than this are reported. The final value is checked against the MSFS SDK documentation.</summary>
    public const int ThumbnailMaxWidth = 720;

    public static PackageAnalysis From(PackageScan scan)
    {
        var usable = scan.Textures.Where(t => t.IsUsable).ToList();
        var groups = new List<ResolutionGroup>();
        foreach (int b in Buckets)
        {
            var g = usable.Where(t => BucketOf(t.Info!.MaxSide) == b).ToList();
            if (g.Count > 0) groups.Add(new ResolutionGroup(b, g));
        }

        return new PackageAnalysis
        {
            TextureCount = scan.Textures.Count,
            TextureBytes = scan.Textures.Sum(t => t.FileLength),
            WithMipmaps = usable.Count(t => t.Info!.HasMipmaps),
            WithoutMipmaps = usable.Count(t => !t.Info!.HasMipmaps),
            Uncompressed = usable.Count(t => t.Info!.IsUncompressed),
            Unsupported = scan.Textures.Count(t => !t.IsUsable && t.FileLength > 0),
            Empty = scan.Textures.Count(t => t.FileLength == 0),
            Packed = usable.Count(t => t.Info!.IsPacked),
            ExtensionMismatches = usable.Count(t => t.Info!.ExtensionMismatch),
            Formats = usable.Select(t => t.Info!.Format).Distinct().OrderBy(f => f).ToList(),
            Containers = usable.Select(t => t.Info!.Container).Distinct().OrderBy(c => c).ToList(),
            Categories = Enum.GetValues<TextureCategory>().ToDictionary(c => c, c => scan.Textures.Count(t => t.Category == c)),
            Groups = groups,
            OversizedThumbnails = scan.Thumbnails.Where(t => t.Width > ThumbnailMaxWidth).ToList(),
        };
    }

    /// <summary>Size class for a longer side: the largest bucket that is not bigger than the texture (16K counts as 8K).</summary>
    public static int BucketOf(int maxSide)
    {
        foreach (int b in Buckets)
            if (maxSide >= b) return b;
        return ResolutionGroup.SmallestBucket;
    }
}
