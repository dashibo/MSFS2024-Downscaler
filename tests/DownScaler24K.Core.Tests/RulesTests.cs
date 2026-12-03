using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Packages;
using DownScaler24K.Core.Textures;

namespace DownScaler24K.Core.Tests;

public sealed class RulesTests : IDisposable
{
    private readonly TempFolder _tmp = new();
    public void Dispose() => _tmp.Dispose();

    private TextureEntry Entry(string rel, TextureCategory category, int size = 2048)
    {
        string path = Path.Combine(_tmp.Path, Path.GetFileName(rel));
        File.WriteAllBytes(path, TestTextures.DdsLegacy("DXT5", size, size, 12, PixelFormat.BC3));
        return new TextureEntry
        {
            RelativePath = rel, FullPath = path, FileLength = new FileInfo(path).Length,
            Info = TextureFile.ReadInfo(path), Role = TextureRole.Color, Category = category,
        };
    }

    [Fact]
    public void Category_override_moves_a_texture_to_another_rule()
    {
        var vc = Entry(@"texture.vc\PANEL.PNG.DDS", TextureCategory.Cockpit);
        var rules = new TargetRules(1024, 1024, TargetRules.Original);

        var normal = ConversionPlanner.Plan(vc, rules);
        Assert.Equal(PlannedAction.KeepRuleOriginal, normal.Action);
        Assert.Equal(TextureCategory.Cockpit, normal.Category);
        Assert.False(normal.IsCategoryOverride);

        var moved = ConversionPlanner.Plan(vc, rules with
        {
            CategoryOverrides = new Dictionary<string, TextureCategory>(StringComparer.OrdinalIgnoreCase) { [vc.FullPath.ToUpperInvariant()] = TextureCategory.ExteriorColor },
        });
        Assert.Equal(TextureCategory.ExteriorColor, moved.Category);
        Assert.True(moved.IsCategoryOverride);
        Assert.Equal(1024, moved.NewWidth);
    }

    [Fact]
    public void Target_override_wins_over_category_and_category_override()
    {
        var t = Entry(@"a\FUSE.PNG.DDS", TextureCategory.ExteriorColor);
        var rules = new TargetRules(512, 512, 512)
        {
            CategoryOverrides = new Dictionary<string, TextureCategory> { [t.FullPath] = TextureCategory.Cockpit },
            Overrides = new Dictionary<string, int> { [t.FullPath] = TargetRules.Original },
        };
        var plan = ConversionPlanner.Plan(t, rules);
        Assert.Equal(PlannedAction.KeepRuleOriginal, plan.Action);
        Assert.True(plan.IsOverride);
        Assert.Equal(TextureCategory.Cockpit, plan.Category);
    }

    [Fact]
    public void Built_in_presets_have_the_agreed_values()
    {
        Assert.Equal((4096, 4096, TargetRules.Original), (TargetRules.Quality.ExteriorColor, TargetRules.Quality.ExteriorNormalMaterial, TargetRules.Quality.Cockpit));
        Assert.Equal((4096, 2048, 4096), (TargetRules.Balanced.ExteriorColor, TargetRules.Balanced.ExteriorNormalMaterial, TargetRules.Balanced.Cockpit));
        Assert.Equal((2048, 1024, 2048), (TargetRules.SaveVram.ExteriorColor, TargetRules.SaveVram.ExteriorNormalMaterial, TargetRules.SaveVram.Cockpit));
        Assert.Equal((1024, 1024, 512), (TargetRules.AiTraffic.ExteriorColor, TargetRules.AiTraffic.ExteriorNormalMaterial, TargetRules.AiTraffic.Cockpit));
        Assert.True(TargetRules.Balanced.SameTargets(new TargetRules(4096, 2048, 4096) { Overrides = new Dictionary<string, int> { ["x"] = 1 } }));
        Assert.False(TargetRules.Balanced.SameTargets(TargetRules.SaveVram));
    }
}
