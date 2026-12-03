using DownScaler24K.Core.Textures;
using Xunit.Abstractions;

namespace DownScaler24K.Core.Tests;

/// <summary>
/// Local check with real packed textures: set DS24K_PACKED_DIR to a folder (read only). Without it the test does nothing.
/// Every texture is read; the first ones with mipmaps are written one level smaller into a temp folder and verified.
/// </summary>
public sealed class RealPackedProbe(ITestOutputHelper output)
{
    [Fact]
    public void Real_packed_textures_can_be_read_and_reduced()
    {
        string? dir = Environment.GetEnvironmentVariable("DS24K_PACKED_DIR");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        using var tmp = new TempFolder();
        int read = 0, packed = 0, written = 0, errors = 0;
        long before = 0, after = 0;
        foreach (string f in Directory.EnumerateFiles(dir, "*.ktx2", SearchOption.AllDirectories))
        {
            TextureInfo info;
            try { info = TextureFile.ReadInfo(f); read++; }
            catch (TextureFormatException ex) { errors++; output.WriteLine($"Fehler {Path.GetFileName(f)}: {ex.Message}"); continue; }
            if (!info.IsSupported) { errors++; output.WriteLine($"Nicht unterstützt {Path.GetFileName(f)}: {info.UnsupportedReason}"); continue; }
            if (info.IsPacked) packed++;
            if (written < 25 && info.IsPacked && info.MipCount > 1 && info.MaxSide >= 1024)
            {
                var r = TextureFile.WriteFromLevel(info, 1, Path.Combine(tmp.Path, written + "_" + Path.GetFileName(f)));
                Assert.Equal(info.Supercompression, r.Supercompression);
                before += info.FileLength; after += r.FileLength;
                written++;
            }
        }
        output.WriteLine($"gelesen {read}, gepackt {packed}, verkleinert+geprüft {written} ({before / 1024} KB → {after / 1024} KB), Fehler {errors}");
        Assert.Equal(0, errors);
    }
}
