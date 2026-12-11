using DownScaler24K.Core.Packages;
using DownScaler24K.Core.Textures;
using PixelFormat = DownScaler24K.Core.Textures.PixelFormat;

namespace DownScaler24K.Core.Imaging;

/// <summary>Everything needed to re-encode one texture.</summary>
public sealed record TranscodeRequest(
    TextureInfo Info,
    int Factor,
    SampleMode Mode,
    bool AlphaWeighted,
    PixelFormat OutputFormat,
    bool OutputSrgb,
    bool OutputSigned,
    bool GenerateMipmaps)
{
    /// <summary>Derives filtering and output format from the texture's role, sidecar and format.</summary>
    /// <param name="output">Output format from the plan; null = the BC counterpart of the source (compressing).</param>
    public static TranscodeRequest For(TextureEntry entry, int factor, bool generateMipmaps, PixelFormat? output = null)
    {
        var info = entry.Info ?? throw new ArgumentException("Textur ohne lesbaren Kopf.", nameof(entry));
        var mode = info.Format == PixelFormat.BC5 || (entry.Role == TextureRole.Normal && info.Format is PixelFormat.RG8)
            ? SampleMode.Normal
            : entry.IsSrgb && entry.Role == TextureRole.Color ? SampleMode.Srgb
            : IsMsfs2024Comp(entry, info) ? SampleMode.OcclusionRoughMetal : SampleMode.Linear;
        // No alpha weighting, even for textures marked as transparent: add-on makers and the MSFS tools average plainly
        // (measured on 531 such textures: their stored mips match plain averaging, Δ 0.05 of 255; alpha weighting was off by 45).
        // Recalculated levels must look like the maker's own ones, or the reduced texture changes colour.
        return new TranscodeRequest(info, factor, mode, AlphaWeighted: false,
            output ?? OutputFormatFor(info.Format, entry.Role), info.IsSrgb, info.IsSigned, generateMipmaps || info.HasMipmaps);
    }

    /// <summary>
    /// An MSFS 2024 occlusion/roughness/metal texture: a .ktx2 file marked FL_BITMAP_METAL_ROUGH_AO_DATA or named
    /// "…_COMP", with all three channels. Only shown for MSFS 2024 – for MSFS 2020 (.dds) the makers' mipmaps
    /// gave no clear picture, so those keep the plain averaging.
    /// </summary>
    private static bool IsMsfs2024Comp(TextureEntry entry, TextureInfo info) =>
        entry.Role == TextureRole.Material
        && entry.FullPath.EndsWith(".ktx2", StringComparison.OrdinalIgnoreCase)
        && (info.Format is PixelFormat.BC1 or PixelFormat.BC2 or PixelFormat.BC3 or PixelFormat.BC7 or PixelFormat.RGBA8 or PixelFormat.BGRA8)
        && (entry.Sidecar?.IsMetalRoughAo == true || TextureClassifier.IsCompName(entry.Name));

    /// <summary>
    /// Same format for BC textures. Uncompressed data becomes the matching BC format when <paramref name="compress"/>
    /// is set (the user's option); otherwise it keeps its format.
    /// </summary>
    public static PixelFormat OutputFormatFor(PixelFormat source, TextureRole role, bool compress = true) => !compress ? source : source switch
    {
        PixelFormat.R8 => PixelFormat.BC4,
        PixelFormat.RG8 => PixelFormat.BC5,
        PixelFormat.RGBA8 or PixelFormat.BGRA8 => role == TextureRole.Normal ? PixelFormat.BC5 : PixelFormat.BC7,
        _ => source,
    };

    public static bool CanTranscode(PixelFormat source, TextureRole role, bool compress = true) =>
        TextureDecoder.CanDecode(source) && TextureEncoder.CanEncode(OutputFormatFor(source, role, compress));
}

/// <summary>
/// Re-encodes textures that have no stored level of the wanted size (no mipmaps), and compresses uncompressed
/// textures: decode → filter in the right colour space → (optional mip chain) → BC encode → write → verify.
/// </summary>
public static class TextureTranscoder
{
    /// <summary>Largest allowed mean colour difference (0–255) between the written file and the expected image.</summary>
    public const double VerifyTolerance = 24;

    /// <param name="progress">Share of the work done (0–1): reading and filtering up to 10 %, encoding up to 90 %, writing and checking the rest.</param>
    public static TextureInfo Write(TranscodeRequest r, string destinationPath, CancellationToken cancel = default, Action<double>? progress = null)
    {
        progress?.Invoke(0);
        var top = Resampler.ReduceFromFile(r.Info, r.Factor, r.Mode, r.AlphaWeighted, cancel);
        var images = new List<RgbaImage> { top };
        if (r.GenerateMipmaps) images.AddRange(Resampler.MipChain(top, r.Mode, r.AlphaWeighted));
        bool hasAlpha = r.OutputFormat == PixelFormat.BC1 && HasTransparentPixels(top);
        progress?.Invoke(0.1);

        // Encoding progress weighted by pixels: the top level is three quarters of the work.
        double pixels = images.Sum(i => (double)i.Width * i.Height), before = 0;
        var levels = new List<EncodedLevel>(images.Count);
        foreach (var img in images)
        {
            cancel.ThrowIfCancellationRequested();
            double share = img.Width * (double)img.Height / pixels, start = before;
            Action<double>? step = progress is null ? null : f => progress(0.1 + 0.8 * (start + share * Math.Clamp(f, 0, 1)));
            levels.Add(new EncodedLevel(img.Width, img.Height, TextureEncoder.Encode(img, r.OutputFormat, r.OutputSigned, hasAlpha, cancel, step)));
            before += share;
            progress?.Invoke(0.1 + 0.8 * before);
        }

        string temp = destinationPath + ".d24k.tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationPath))!);
        try
        {
            using (var source = new FileStream(r.Info.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var dest = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16))
            {
                if (r.Info.Container == TextureContainer.Dds)
                    DdsFile.WriteNew(r.Info, source, r.OutputFormat, r.OutputSrgb, r.OutputSigned, levels, dest);
                else
                    Ktx2File.WriteNew(r.Info, source, r.OutputFormat, r.OutputSrgb, r.OutputSigned, levels, dest);
                dest.Flush(flushToDisk: true);
            }
            cancel.ThrowIfCancellationRequested();
            progress?.Invoke(0.95);
            Verify(r, top, levels.Count, temp);
            File.Move(temp, destinationPath, overwrite: true);
            progress?.Invoke(1);
            return TextureFile.ReadInfo(destinationPath);
        }
        catch
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Reads the new file back and compares it with the expected image at a small size.</summary>
    private static void Verify(TranscodeRequest r, RgbaImage expectedTop, int expectedLevels, string path)
    {
        var info = TextureFile.ReadInfo(path);
        if (info.Container != r.Info.Container || info.Format != r.OutputFormat)
            throw new TextureVerificationException($"Neue Datei hat das Format {info.Container} {info.Format} statt {r.Info.Container} {r.OutputFormat}.");
        if (info.Width != expectedTop.Width || info.Height != expectedTop.Height)
            throw new TextureVerificationException($"Neue Datei hat {info.Width}×{info.Height} statt {expectedTop.Width}×{expectedTop.Height}.");
        if (info.MipCount != expectedLevels)
            throw new TextureVerificationException($"Neue Datei hat {info.MipCount} statt {expectedLevels} Mip-Stufen.");
        // Compressing must really compress: a BC format and a smaller file than the uncompressed source.
        if (PixelFormatInfo.IsBlockCompressed(r.OutputFormat) && r.Info.IsUncompressed && r.Factor == 1 && info.FileLength >= r.Info.FileLength)
            throw new TextureVerificationException($"Neue Datei ist nicht kleiner als das unkomprimierte Original ({info.FileLength} statt < {r.Info.FileLength} Byte).");

        var written = TextureDecoder.DecodeLevelFitted(info, 0, 256);
        // Factor from the longer side: for very narrow textures (1×512) the shorter side says nothing.
        int factor = Math.Max(1, Math.Max(expectedTop.Width, expectedTop.Height) / Math.Max(written.Width, written.Height));
        var expected = expectedTop.Downsample(factor);
        double diff = MeanDifference(expected, written, channels: r.Mode == SampleMode.Normal ? 2 : 3);
        if (diff > VerifyTolerance)
            throw new TextureVerificationException($"Neue Datei weicht zu stark vom erwarteten Bild ab ({diff:0.0}).");
    }

    /// <summary>Encodes and decodes an image in memory, to show real compression results in the preview.</summary>
    public static RgbaImage SimulateCompression(RgbaImage img, PixelFormat format, bool signed)
    {
        if (!TextureEncoder.CanEncode(format) || !PixelFormatInfo.IsBlockCompressed(format)) return img;
        var raw = TextureEncoder.Encode(img, format, signed, format == PixelFormat.BC1 && HasTransparentPixels(img));
        var decoded = TextureDecoder.DecodeBlockData(raw, (img.Width + 3) / 4, (img.Height + 3) / 4, format, signed);
        return decoded.Crop(0, 0, img.Width, img.Height);
    }

    public static double MeanDifference(RgbaImage a, RgbaImage b, int channels = 3)
    {
        int w = Math.Min(a.Width, b.Width), h = Math.Min(a.Height, b.Height);
        long sum = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int ia = (y * a.Width + x) * 4, ib = (y * b.Width + x) * 4;
                for (int c = 0; c < channels; c++) sum += Math.Abs(a.Pixels[ia + c] - b.Pixels[ib + c]);
            }
        return sum / (double)(w * h * channels);
    }

    private static bool HasTransparentPixels(RgbaImage img)
    {
        for (int i = 3; i < img.Pixels.Length; i += 4)
            if (img.Pixels[i] < 128) return true;
        return false;
    }
}
