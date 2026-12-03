using DownScaler24K.Core.Imaging;
using DownScaler24K.Core.Textures;
using Xunit.Abstractions;

namespace DownScaler24K.Core.Tests;

/// <summary>Measures how different "before" and "after" really are at the preview's zoom levels.</summary>
public sealed class PreviewDifferenceProbe(ITestOutputHelper output)
{
    [Fact]
    public void Difference_is_invisible_when_fitted_and_visible_when_zoomed()
    {
        string? examples = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "Beispiele"))) { examples = Path.Combine(dir.FullName, "Beispiele"); break; }
        if (examples is null) return;

        string path = Directory.EnumerateFiles(Path.Combine(examples, "MS24 Format", "tfdi-md11-D-ALCD"), "TF_MD11_FUSE1_F_ALBD.PNG.KTX2", SearchOption.AllDirectories).First();
        var info = TextureFile.ReadInfo(path);

        // Fitted to 640 px: 8K and 4K both reduced to the stage size.
        var fitBefore = TextureDecoder.DecodeLevelFitted(info, 0, 640);
        var fitAfter = TextureDecoder.DecodeLevelFitted(info, 1, 640);
        double fitted = TextureTranscoder.MeanDifference(fitBefore, fitAfter);

        // 100 %: 640×640 region of 8K vs. the matching 320×320 region of 4K, enlarged.
        var zBefore = TextureDecoder.DecodeRegion(info, 0, 4096, 5200, 640, 640);
        var zAfter = TextureDecoder.DecodeRegion(info, 1, 2048, 2600, 320, 320).ResizeBilinear(640, 640);
        double zoomed = TextureTranscoder.MeanDifference(zBefore, zAfter);

        output.WriteLine($"Ø Abweichung eingepasst: {fitted:0.00}/255, bei 100 %: {zoomed:0.00}/255");
        Assert.True(fitted < 1.5);
        Assert.True(zoomed > fitted * 2);
    }
}
