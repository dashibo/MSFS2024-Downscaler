using DownScaler24K.Core.Imaging;
using DownScaler24K.Core.Packages;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Conversion;

/// <summary>Target size (longer side) per category; 0 means "Original" (leave untouched).</summary>
public sealed record TargetRules(int ExteriorColor, int ExteriorNormalMaterial, int Cockpit)
{
    public const int Original = 0;
    public static readonly int[] Steps = [8192, 4096, 2048, 1024, 512, Original];

    public static TargetRules Quality => new(4096, 4096, Original);
    public static TargetRules Balanced => new(4096, 2048, 4096);
    public static TargetRules SaveVram => new(2048, 1024, 2048);
    public static TargetRules AiTraffic => new(1024, 1024, 512);

    /// <summary>Per-texture targets set by the user (full file path → target), overriding the category.</summary>
    public IReadOnlyDictionary<string, int> Overrides { get; init; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Per-texture categories set by the user (full file path → category), overriding the automatic suggestion.</summary>
    public IReadOnlyDictionary<string, TextureCategory> CategoryOverrides { get; init; } = new Dictionary<string, TextureCategory>(StringComparer.OrdinalIgnoreCase);

    public int For(TextureCategory category) => category switch
    {
        TextureCategory.ExteriorColor => ExteriorColor,
        TextureCategory.ExteriorNormalMaterial => ExteriorNormalMaterial,
        _ => Cockpit,
    };

    public TextureCategory CategoryFor(TextureEntry texture) =>
        CategoryOverrides.TryGetValue(texture.FullPath, out var c) ? c : texture.Category;

    public int TargetFor(TextureEntry texture) =>
        Overrides.TryGetValue(texture.FullPath, out int t) ? t : For(CategoryFor(texture));

    /// <summary>True when the three category targets are the same (overrides are not compared).</summary>
    public bool SameTargets(TargetRules other) =>
        ExteriorColor == other.ExteriorColor && ExteriorNormalMaterial == other.ExteriorNormalMaterial && Cockpit == other.Cockpit;
}

/// <summary>Switches that apply to the whole run.</summary>
public sealed record PlanOptions(bool GenerateMipmaps = false, bool CompressUncompressed = true)
{
    public static PlanOptions Default { get; } = new();
}

public enum PlannedAction
{
    /// <summary>A stored mip level fits: copy it byte for byte.</summary>
    ReduceLossless,
    /// <summary>No stored level fits (no mipmaps): filter, re-encode in the same format.</summary>
    ReduceResample,
    /// <summary>Uncompressed texture: compress to BC (and reduce if needed).</summary>
    Compress,
    KeepAlreadySmall,
    KeepRuleOriginal,
    KeepUnsupported,
    /// <summary>Packed KTX2 without a fitting stored level: it would have to be recalculated, which needs the unpacked pixels.</summary>
    KeepPacked,
}

public sealed record TexturePlan(
    TextureEntry Texture,
    int Target,
    bool IsOverride,
    PlannedAction Action,
    int FirstLevel,
    int NewWidth,
    int NewHeight,
    int NewMipCount,
    long NewBytes,
    int Factor = 1,
    PixelFormat OutputFormat = PixelFormat.Unknown,
    bool GeneratesMipmaps = false)
{
    /// <summary>Category used for this plan (the user's choice if set, otherwise the suggestion).</summary>
    public TextureCategory Category { get; init; } = Texture.Category;
    public bool IsCategoryOverride { get; init; }

    public bool ChangesFile => Action is PlannedAction.ReduceLossless or PlannedAction.ReduceResample or PlannedAction.Compress;
    public bool IsLossless => Action == PlannedAction.ReduceLossless;
    public long Savings => Texture.FileLength - NewBytes;
}

public static class ConversionPlanner
{
    public static IReadOnlyList<TexturePlan> Plan(PackageScan scan, TargetRules rules, PlanOptions? options = null) =>
        scan.Textures.Select(t => Plan(t, rules, options ?? PlanOptions.Default)).ToList();

    public static TexturePlan Plan(TextureEntry t, TargetRules rules, PlanOptions? options = null)
    {
        var plan = PlanCore(t, rules, options ?? PlanOptions.Default);
        return plan with { Category = rules.CategoryFor(t), IsCategoryOverride = rules.CategoryOverrides.ContainsKey(t.FullPath) };
    }

    /// <summary>
    /// True for uncompressed textures the "compress" option applies to: they have a BC counterpart and can be
    /// re-encoded (RGBA8, BGRA8, R8, RG8) – not float formats, which are reduced like any other texture.
    /// </summary>
    public static bool IsCompressible(TextureEntry t) =>
        t.Info is { IsSupported: true, IsUncompressed: true, CanDecode: true } info
        && TranscodeRequest.OutputFormatFor(info.Format, t.Role) != info.Format
        && TranscodeRequest.CanTranscode(info.Format, t.Role);

    private static TexturePlan PlanCore(TextureEntry t, TargetRules rules, PlanOptions options)
    {
        int target = rules.TargetFor(t);
        bool isOverride = rules.Overrides.ContainsKey(t.FullPath);
        var info = t.Info;

        if (info is null || !info.IsSupported)
            return Keep(t, target, isOverride, PlannedAction.KeepUnsupported);

        bool reduce = target != TargetRules.Original && info.NeedsReduction(target);
        bool compress = options.CompressUncompressed && IsCompressible(t) && target != TargetRules.Original;

        if (!compress)
        {
            if (target == TargetRules.Original) return Keep(t, target, isOverride, PlannedAction.KeepRuleOriginal);
            if (!reduce) return Keep(t, target, isOverride, PlannedAction.KeepAlreadySmall);
            if (info.FirstLevelForTarget(target) is int first)
            {
                var lvl = info.Levels[first];
                long dropped = info.Levels.Take(first).Sum(l => l.Length);
                return new TexturePlan(t, target, isOverride, PlannedAction.ReduceLossless, first, lvl.Width, lvl.Height,
                    info.MipCount - first, t.FileLength - dropped);
            }
        }

        // Re-encode: no fitting stored level, or an uncompressed texture. Packed levels cannot be decoded.
        if (!info.CanDecode)
            return Keep(t, target, isOverride, reduce ? PlannedAction.KeepPacked : PlannedAction.KeepAlreadySmall);
        // Without the compress option an uncompressed texture keeps its format.
        if (!TranscodeRequest.CanTranscode(info.Format, t.Role, compress))
            return Keep(t, target, isOverride, reduce ? PlannedAction.KeepUnsupported : PlannedAction.KeepAlreadySmall);

        int factor = 1;
        if (reduce) while (info.MaxSide / factor > target) factor *= 2;
        int w = Math.Max(1, info.Width / factor), h = Math.Max(1, info.Height / factor);
        var output = TranscodeRequest.OutputFormatFor(info.Format, t.Role, compress);
        bool mips = options.GenerateMipmaps || info.HasMipmaps;
        int mipCount = mips ? FullChain(w, h) : 1;
        long levelBytes = 0;
        for (int i = 0; i < mipCount; i++)
            levelBytes += PixelFormatInfo.LevelByteSize(output, Math.Max(1, w >> i), Math.Max(1, h >> i));
        // Bytes outside the level data. Same format: as in the source. New format: a DX10 DDS header (148), or for
        // KTX2 the old header (it carries key/value data of any size) plus room for the new level index and descriptor.
        long oldHeader = info.FileLength - info.Levels.Sum(l => l.Length);
        long header = output == info.Format ? oldHeader
            : info.Container == TextureContainer.Ktx2 ? oldHeader + 24L * mipCount + 64 : 148;
        long newBytes = header + levelBytes;

        // Compressing only: a tiny texture would not get smaller (BC blocks are at least 4×4 pixels and the new
        // header is larger). Leave it as it is instead of failing the check after writing.
        if (compress && !reduce && newBytes + CompressMargin > t.FileLength)
            return Keep(t, target, isOverride, PlannedAction.KeepAlreadySmall);

        return new TexturePlan(t, target, isOverride, compress ? PlannedAction.Compress : PlannedAction.ReduceResample, 0,
            w, h, mipCount, newBytes, factor, output, mips && !info.HasMipmaps);
    }

    /// <summary>Compressing must save at least this much, so the size estimate can never tip over into "not smaller".</summary>
    private const int CompressMargin = 1024;

    public static TranscodeRequest RequestFor(TexturePlan plan) =>
        TranscodeRequest.For(plan.Texture, plan.Factor, generateMipmaps: plan.NewMipCount > 1,
            plan.OutputFormat == PixelFormat.Unknown ? null : plan.OutputFormat);

    private static int FullChain(int w, int h)
    {
        int n = 1, s = Math.Max(w, h);
        while (s > 1) { s >>= 1; n++; }
        return n;
    }

    private static TexturePlan Keep(TextureEntry t, int target, bool isOverride, PlannedAction action) =>
        new(t, target, isOverride, action, 0, t.Info?.Width ?? 0, t.Info?.Height ?? 0, t.Info?.MipCount ?? 0, t.FileLength);
}
