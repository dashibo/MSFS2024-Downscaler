using DownScaler24K.Core.Textures;
using Xunit.Abstractions;

namespace DownScaler24K.Core.Tests;

/// <summary>
/// Runs the texture code against the real add-on packages in the "Beispiele" folder (not in source control).
/// When the folder is missing these tests pass without doing anything.
/// </summary>
public sealed class ExamplePackageTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempFolder _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private static readonly string? ExamplesRoot = FindExamples();

    private static string? FindExamples()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "Beispiele");
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static IEnumerable<string> AllTextures() => ExamplesRoot is null
        ? []
        : Directory.EnumerateFiles(ExamplesRoot, "*", SearchOption.AllDirectories)
            .Where(TextureFile.IsTextureFileName)
            .Where(p => !Path.GetRelativePath(ExamplesRoot, p).Split(Path.DirectorySeparatorChar).Any(s => s.StartsWith("converted_", StringComparison.OrdinalIgnoreCase)));

    [Fact]
    public void Every_example_texture_is_read_and_its_levels_fill_the_file()
    {
        if (ExamplesRoot is null) { output.WriteLine("Ordner Beispiele nicht gefunden – übersprungen."); return; }

        var failures = new List<string>();
        var stats = new Dictionary<string, int>();
        int count = 0;
        foreach (string path in AllTextures())
        {
            count++;
            try
            {
                var info = TextureFile.ReadInfo(path);
                if (!info.IsSupported) { failures.Add($"{Rel(path)}: {info.UnsupportedReason}"); continue; }
                long end = info.Levels.Max(l => l.Offset + l.Length);
                bool exact = info.Container == TextureContainer.Dds ? end == info.FileLength : end <= info.FileLength && info.FileLength - end < 64;
                if (!exact) failures.Add($"{Rel(path)}: Datenende {end} passt nicht zur Dateigröße {info.FileLength}");
                string key = $"{info.Container,-4} {info.Format,-5} {(info.IsSrgb ? "sRGB" : "    ")} {(info.HasMipmaps ? "mit Mipmaps " : "ohne Mipmaps")}";
                stats[key] = stats.GetValueOrDefault(key) + 1;
            }
            catch (Exception ex) when (ex is TextureFormatException or IOException)
            {
                failures.Add($"{Rel(path)}: {ex.Message}");
            }
        }

        output.WriteLine($"{count} Texturen gelesen");
        foreach (var (k, v) in stats.OrderBy(s => s.Key)) output.WriteLine($"  {v,4} × {k}");
        failures.ForEach(f => output.WriteLine("FEHLER " + f));
        Assert.True(count > 0);
        Assert.Empty(failures);
    }

    [Fact]
    public void Example_textures_with_mipmaps_are_reduced_losslessly()
    {
        if (ExamplesRoot is null) { output.WriteLine("Ordner Beispiele nicht gefunden – übersprungen."); return; }

        // One texture per package, container and format (the smallest one with mipmaps that is larger than 512),
        // plus the largest one overall as a real 8K case.
        var candidates = AllTextures()
            .Select(p => (Path: p, Info: TextureFile.ReadInfo(p)))
            .Where(t => t.Info.IsSupported && t.Info.HasMipmaps && t.Info.MaxSide > 512)
            .ToList();
        var picks = candidates
            .GroupBy(t => (Package(t.Path), t.Info.Container, t.Info.Format))
            .Select(g => g.OrderBy(t => t.Info.FileLength).First())
            .Append(candidates.OrderByDescending(t => t.Info.FileLength).First())
            .DistinctBy(t => t.Path)
            .ToList();

        foreach (var (path, info) in picks)
        {
            foreach (int target in new[] { info.MaxSide / 2, 512 })
            {
                int level = info.FirstLevelForTarget(target) ?? throw new Xunit.Sdk.XunitException("Keine passende Stufe");
                string dst = Path.Combine(_tmp.Path, $"{target}_{Path.GetFileName(path)}");
                var result = TextureFile.WriteFromLevel(info, level, dst); // verifies byte for byte internally

                Assert.True(result.MaxSide <= target);
                Assert.Equal(info.Container, result.Container);
                Assert.Equal(info.MipCount - level, result.MipCount);
                output.WriteLine($"{Rel(path)}: {info.Width}×{info.Height} → {result.Width}×{result.Height}, {info.FileLength / 1048576.0:0.0} → {result.FileLength / 1048576.0:0.0} MB");
                File.Delete(dst);
            }
        }
        Assert.NotEmpty(picks);
    }

    private static string Rel(string path) => Path.GetRelativePath(ExamplesRoot!, path);

    private static string Package(string path) => Rel(path).Split(Path.DirectorySeparatorChar).Take(2).Aggregate(Path.Combine);
}
