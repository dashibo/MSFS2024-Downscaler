using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Conversion;

/// <summary>Checked: compressed textures that were found correct. Problems: one line per file (full path and reason).</summary>
public sealed record CompressionCheckResult(int Checked, IReadOnlyList<string> Problems)
{
    public static CompressionCheckResult None { get; } = new(0, []);

    public CompressionCheckResult Add(CompressionCheckResult other) => new(Checked + other.Checked, [.. Problems, .. other.Problems]);
}

/// <summary>
/// After a run: reads the finished files of every texture that was uncompressed and should now be block compressed,
/// and confirms it really is (BC format as planned, file smaller than before).
/// </summary>
public static class CompressionCheck
{
    /// <summary>True for plans that turn an uncompressed texture into a BC format.</summary>
    public static bool Applies(TexturePlan p) =>
        p.ChangesFile && !p.IsLossless && p.Texture.Info is { IsUncompressed: true } && PixelFormatInfo.IsBlockCompressed(p.OutputFormat);

    /// <param name="packageDirectory">Folder that now holds the finished files (same relative paths as the plans).</param>
    public static CompressionCheckResult Run(IEnumerable<TexturePlan> plans, string packageDirectory)
    {
        int ok = 0;
        var problems = new List<string>();
        foreach (var p in plans.Where(Applies))
        {
            string path = Path.Combine(packageDirectory, p.Texture.RelativePath);
            try
            {
                var info = TextureFile.ReadInfo(path);
                if (!PixelFormatInfo.IsBlockCompressed(info.Format))
                    problems.Add($"{path}: nicht komprimiert ({info.Format})");
                else if (info.Format != p.OutputFormat)
                    problems.Add($"{path}: {info.Format} statt {p.OutputFormat}");
                else if (info.FileLength >= p.Texture.FileLength)
                    problems.Add($"{path}: nicht kleiner geworden");
                else ok++;
            }
            catch (Exception ex) when (ex is TextureFormatException or IOException or UnauthorizedAccessException)
            {
                problems.Add($"{path}: {ex.Message}");
            }
        }
        return new CompressionCheckResult(ok, problems);
    }
}
