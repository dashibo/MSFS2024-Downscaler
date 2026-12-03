using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Packages;

namespace DownScaler24K.Core.Library;

/// <summary>What the current rules would do to one package (for the library ranking).</summary>
public sealed record PackageSavings(
    int Textures,
    int Changing,
    int Lossless,
    long BytesBefore,
    long BytesAfter,
    int WithoutMipmaps,
    int Uncompressed,
    int Unsupported,
    int OversizedThumbnails,
    int NestedPackages)
{
    public long Saved => BytesBefore - BytesAfter;
    public double SavedFraction => BytesBefore == 0 ? 0 : (double)Saved / BytesBefore;
}

public static class LibraryRanking
{
    public static PackageSavings Evaluate(PackageScan scan, TargetRules rules, PlanOptions? options = null)
    {
        var plans = ConversionPlanner.Plan(scan, rules, options);
        var a = PackageAnalysis.From(scan);
        return new PackageSavings(
            scan.Textures.Count,
            plans.Count(p => p.ChangesFile),
            plans.Count(p => p.IsLossless),
            plans.Sum(p => p.Texture.FileLength),
            plans.Sum(p => p.NewBytes),
            a.WithoutMipmaps,
            a.Uncompressed,
            a.Unsupported,
            a.OversizedThumbnails.Count,
            scan.NestedPackages.Count);
    }
}
