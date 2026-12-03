using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DownScaler24K.App.Resources;
using DownScaler24K.App.Services;
using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Packages;

namespace DownScaler24K.App.ViewModels;

/// <summary>One target step in a category's list; steps that would not shrink anything are disabled.</summary>
public sealed partial class TargetChoice(int value, string title) : ObservableObject
{
    public int Value { get; } = value;
    public string Title { get; } = title;
    [ObservableProperty] private bool isEnabled = true;
    public override string ToString() => Title;
}

public sealed partial class CategoryRuleViewModel : ObservableObject
{
    private readonly Action _changed;

    public CategoryRuleViewModel(TextureCategory category, Action changed)
    {
        _changed = changed;
        Category = category;
        Title = Display.Category(category);
        Choices = TargetRules.Steps.Select(s => new TargetChoice(s, s == TargetRules.Original ? Strings.Target_Original : Display.SizeClass(s))).ToList();
    }

    public TextureCategory Category { get; }
    public string Title { get; }
    public IReadOnlyList<TargetChoice> Choices { get; }

    /// <summary>Empty until the user picks a preset or a size: nothing is reduced without a deliberate choice.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsMissing), nameof(ShowStar))] private TargetChoice? selected;
    [ObservableProperty] private string info = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsMissing), nameof(ShowStar))] private bool hasTextures = true;

    /// <summary>
    /// What the preset or the user asked for (null = nothing chosen yet). For a folder whose textures are all
    /// smaller than that, the box shows "Original" instead – the app never enlarges a texture.
    /// </summary>
    public int? Requested { get; private set; }

    /// <summary>
    /// Target used for planning: the requested size even when the box shows "Original" because nothing is larger
    /// (the planner never enlarges; this way "compress uncompressed" still applies). Original while nothing is chosen.
    /// </summary>
    public int Value => Requested ?? TargetRules.Original;

    /// <summary>This category has textures but no size chosen yet.</summary>
    public bool IsMissing => HasTextures && Requested is null;

    /// <summary>Red * at the title: missing, and the folder has something to reduce at all.</summary>
    public bool ShowStar => ShowMarks && IsMissing;

    private bool _showMarks;
    public bool ShowMarks
    {
        get => _showMarks;
        set { if (SetProperty(ref _showMarks, value)) OnPropertyChanged(nameof(ShowStar)); }
    }


    private int _largest;   // longest side of the largest texture in this category (0 = no package yet)

    /// <summary>Applies a preset value (or clears it with null) without raising the change callback.</summary>
    public void SetSilently(int? value)
    {
        Requested = value;
        ShowEffective();
        OnPropertyChanged(nameof(IsMissing)); OnPropertyChanged(nameof(ShowStar));
    }

    private bool _keepSizeCompresses;

    /// <summary>Called when the package or the category membership changes.</summary>
    /// <param name="keepSizeCompresses">
    /// "Compress uncompressed" is on and this category has such textures: a size that does not shrink anything
    /// still compresses them, so these steps stay selectable ("keep the size, only compress").
    /// </param>
    public void SetLargest(int largest, bool keepSizeCompresses = false)
    {
        _largest = largest;
        _keepSizeCompresses = keepSizeCompresses;
        foreach (var c in Choices)
            c.IsEnabled = largest == 0 || c.Value == TargetRules.Original || c.Value < largest || keepSizeCompresses;
        ShowEffective();
    }

    /// <summary>True when the requested size is not smaller than every texture and nothing gets compressed, so nothing changes.</summary>
    public bool RequestedHasNoEffect => !_keepSizeCompresses && _largest > 0 && Requested is int r && r != TargetRules.Original && r >= _largest;

    private void ShowEffective()
    {
        _suppress = true;
        Selected = Requested is int r ? Choices.First(c => c.Value == (RequestedHasNoEffect ? TargetRules.Original : r)) : null;
        _suppress = false;
    }

    private bool _suppress;
    partial void OnSelectedChanged(TargetChoice? value)
    {
        if (_suppress || value is null) return;
        Requested = value.Value;   // the user's own choice
        OnPropertyChanged(nameof(IsMissing)); OnPropertyChanged(nameof(ShowStar));
        _changed();
    }
}

public sealed record PresetOption(string Name, int ExteriorColor, int ExteriorNormalMaterial, int Cockpit, bool IsCustom, bool IsPlaceholder = false)
{
    public TargetRules ToRules() => new(ExteriorColor, ExteriorNormalMaterial, Cockpit);
    public string Display => IsCustom ? Name + " ★" : Name;
    public override string ToString() => Display;
}

/// <summary>Presets, the three category targets and the user's per-texture choices.</summary>
public sealed partial class RulesViewModel : ObservableObject
{
    private readonly Dictionary<string, int> _targetOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TextureCategory> _categoryOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly PresetOption _custom = new(Strings.Preset_Custom, 0, 0, 0, IsCustom: false, IsPlaceholder: true);
    private bool _applying;

    public RulesViewModel()
    {
        Categories =
        [
            new CategoryRuleViewModel(TextureCategory.ExteriorColor, OnCategoryChanged),
            new CategoryRuleViewModel(TextureCategory.ExteriorNormalMaterial, OnCategoryChanged),
            new CategoryRuleViewModel(TextureCategory.Cockpit, OnCategoryChanged),
        ];
        RebuildPresets(SettingsService.Load());
        // No preset at the start: the user picks one deliberately.
    }

    public event Action? Changed;

    public IReadOnlyList<CategoryRuleViewModel> Categories { get; }
    public ObservableCollection<PresetOption> Presets { get; } = [];

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(DeletePresetCommand))]
    private PresetOption? selectedPreset;

    [ObservableProperty] private string overrideText = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ResetOverridesCommand))] private bool hasOverrides;

    /// <summary>Every category with textures has a size (from a preset or chosen one by one).</summary>
    public bool IsComplete => Categories.All(c => !c.IsMissing);

    /// <summary>Something still has to be chosen.</summary>
    public bool IsMissing => !IsComplete;

    /// <summary>Red marks at the categories are shown only when the folder has something to reduce at all.</summary>
    public bool ShowMarks
    {
        set { foreach (var c in Categories) c.ShowMarks = value; }
    }

    /// <summary>Back to "nothing chosen" (a folder is read in or read again). Raises no change event.</summary>
    public void Reset()
    {
        _applying = true;
        foreach (var c in Categories) c.SetSilently(null);
        Presets.Remove(_custom);
        SelectedPreset = null;
        _applying = false;
        ClearOverrides();
        NotifyCompleteness();
    }

    private void NotifyCompleteness()
    {
        OnPropertyChanged(nameof(IsComplete));
        OnPropertyChanged(nameof(IsMissing));
        SavePresetCommand.NotifyCanExecuteChanged();
    }

    /// <summary>The three requested values, as stored in presets (only when all are chosen).</summary>
    /// <remarks>A category without textures cannot be chosen (its box is off); it counts as "Original".</remarks>
    private TargetRules? Requested
    {
        get
        {
            static int? Of(CategoryRuleViewModel c) => c.Requested ?? (c.HasTextures ? null : TargetRules.Original);
            return Of(Categories[0]) is int a && Of(Categories[1]) is int b && Of(Categories[2]) is int c ? new TargetRules(a, b, c) : null;
        }
    }

    public TargetRules Current => new(Categories[0].Value, Categories[1].Value, Categories[2].Value)
    {
        Overrides = new Dictionary<string, int>(_targetOverrides, StringComparer.OrdinalIgnoreCase),
        CategoryOverrides = new Dictionary<string, TextureCategory>(_categoryOverrides, StringComparer.OrdinalIgnoreCase),
    };

    partial void OnSelectedPresetChanged(PresetOption? value)
    {
        if (_applying || value is null || value.IsPlaceholder) return;
        Apply(value);
        Changed?.Invoke();
    }

    private void Apply(PresetOption preset)
    {
        _applying = true;
        Categories[0].SetSilently(preset.ExteriorColor);
        Categories[1].SetSilently(preset.ExteriorNormalMaterial);
        Categories[2].SetSilently(preset.Cockpit);
        SelectedPreset = preset;
        _applying = false;
        NotifyCompleteness();
    }

    private void OnCategoryChanged()
    {
        MatchPreset();
        NotifyCompleteness();
        Changed?.Invoke();
    }

    /// <summary>Shows the preset that equals the chosen sizes, "Custom" for other complete choices, nothing while incomplete.</summary>
    private void MatchPreset()
    {
        _applying = true;
        if (Requested is { } current)
        {
            var match = Presets.FirstOrDefault(p => !p.IsPlaceholder && p.ToRules().SameTargets(current));
            if (match is null && !Presets.Contains(_custom)) Presets.Add(_custom);
            if (match is not null) Presets.Remove(_custom);
            SelectedPreset = match ?? _custom;
        }
        else SelectedPreset = null;   // only some categories chosen yet
        _applying = false;
    }

    // ---- Per-texture choices ----

    public void SetTarget(IEnumerable<string> paths, int? target)
    {
        foreach (string p in paths)
            if (target is int t) _targetOverrides[p] = t; else _targetOverrides.Remove(p);
        UpdateOverrideText();
        Changed?.Invoke();
    }

    public void SetCategory(IEnumerable<string> paths, TextureCategory? category)
    {
        foreach (string p in paths)
            if (category is { } c) _categoryOverrides[p] = c; else _categoryOverrides.Remove(p);
        UpdateOverrideText();
        Changed?.Invoke();
    }

    /// <summary>Forgets per-texture choices, e.g. when another package is opened.</summary>
    public void ClearOverrides()
    {
        _targetOverrides.Clear();
        _categoryOverrides.Clear();
        UpdateOverrideText();
    }

    [RelayCommand(CanExecute = nameof(HasOverrides))]
    private void ResetOverrides()
    {
        ClearOverrides();
        Changed?.Invoke();
    }

    private void UpdateOverrideText()
    {
        int n = _targetOverrides.Keys.Union(_categoryOverrides.Keys, StringComparer.OrdinalIgnoreCase).Count();
        HasOverrides = n > 0;
        OverrideText = n == 0 ? Strings.Rules_NoOverrides : Display.F(Strings.Rules_Overrides, Display.Count(n));
    }

    /// <summary>Info line and selectable steps per category, based on the textures that currently fall into it.</summary>
    /// <param name="included">The textures that take part (with many mods: those of the ticked mods).</param>
    /// <param name="compress">The option "compress uncompressed textures" is on.</param>
    public void UpdateAvailability(IEnumerable<TextureEntry> included, bool compress)
    {
        var rules = Current;
        var all = included.Where(t => t.IsUsable).ToList();
        bool flipped = false;
        foreach (var cat in Categories)
        {
            var textures = all.Where(t => rules.CategoryFor(t) == cat.Category).ToList();
            if (cat.HasTextures != textures.Count > 0) flipped = true;
            cat.HasTextures = textures.Count > 0;
            int max = textures.Count == 0 ? 0 : textures.Max(t => t.Info!.MaxSide);
            cat.SetLargest(max, compress && textures.Any(ConversionPlanner.IsCompressible));
            string info = textures.Count == 0 ? Strings.Convert_CategoryEmpty
                : Display.F(textures.Count == 1 ? Strings.Convert_CategoryInfoOne : Strings.Convert_CategoryInfo, Display.Count(textures.Count), Display.SizeClass(max));
            if (cat.RequestedHasNoEffect)
                info += " · " + Display.F(Strings.Convert_NoUpscale, Display.SizeClass(cat.Requested!.Value));
            cat.Info = info;
        }
        if (flipped) MatchPreset();   // a category gained or lost its textures: the choice may be complete or incomplete now
        NotifyCompleteness();
    }

    // ---- Presets ----

    private bool CanSavePreset() => Requested is not null;

    [RelayCommand(CanExecute = nameof(CanSavePreset))]
    private void SavePreset()
    {
        string? name = Views.NameDialog.Ask(Strings.Preset_SaveTitle, Strings.Preset_SavePrompt,
            SelectedPreset is { IsCustom: true } p ? p.Name : "");
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        if (Presets.Any(x => !x.IsCustom && !x.IsPlaceholder && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            System.Windows.MessageBox.Show(System.Windows.Application.Current.MainWindow, Strings.Preset_NameTaken, Strings.Dlg_Title);
            return;
        }
        var settings = SettingsService.Load();
        settings.Presets.RemoveAll(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (Requested is not { } r) return;
        settings.Presets.Add(new SavedPreset { Name = name, ExteriorColor = r.ExteriorColor, ExteriorNormalMaterial = r.ExteriorNormalMaterial, Cockpit = r.Cockpit });
        settings.LastPreset = name;
        SettingsService.Save(settings);
        _applying = true;
        RebuildPresets(settings);
        SelectedPreset = Presets.First(x => x.Name == name);
        _applying = false;
    }

    private bool CanDeletePreset() => SelectedPreset is { IsCustom: true };

    [RelayCommand(CanExecute = nameof(CanDeletePreset))]
    private void DeletePreset()
    {
        if (SelectedPreset is not { IsCustom: true } preset) return;
        var settings = SettingsService.Load();
        settings.Presets.RemoveAll(x => x.Name == preset.Name);
        SettingsService.Save(settings);
        _applying = true;
        RebuildPresets(settings);
        Presets.Add(_custom);
        SelectedPreset = _custom;
        _applying = false;
        OnCategoryChanged(); // re-match: the values may equal a built-in preset
    }

    private void RebuildPresets(AppSettings settings)
    {
        Presets.Clear();
        Presets.Add(new PresetOption(Strings.Preset_Quality, TargetRules.Quality.ExteriorColor, TargetRules.Quality.ExteriorNormalMaterial, TargetRules.Quality.Cockpit, false));
        Presets.Add(new PresetOption(Strings.Preset_Balanced, TargetRules.Balanced.ExteriorColor, TargetRules.Balanced.ExteriorNormalMaterial, TargetRules.Balanced.Cockpit, false));
        Presets.Add(new PresetOption(Strings.Preset_SaveVram, TargetRules.SaveVram.ExteriorColor, TargetRules.SaveVram.ExteriorNormalMaterial, TargetRules.SaveVram.Cockpit, false));
        Presets.Add(new PresetOption(Strings.Preset_AiTraffic, TargetRules.AiTraffic.ExteriorColor, TargetRules.AiTraffic.ExteriorNormalMaterial, TargetRules.AiTraffic.Cockpit, false));
        // "Everything to …": one size for all categories (smaller textures stay as they are).
        foreach (int size in new[] { 4096, 2048, 1024, 512 })
            Presets.Add(new PresetOption(Display.F(Strings.Preset_All, Display.SizeClass(size)), size, size, size, false));
        foreach (var p in settings.Presets.Where(p => TargetRules.Steps.Contains(p.ExteriorColor) && TargetRules.Steps.Contains(p.ExteriorNormalMaterial) && TargetRules.Steps.Contains(p.Cockpit)))
            Presets.Add(new PresetOption(p.Name, p.ExteriorColor, p.ExteriorNormalMaterial, p.Cockpit, true));
    }
}
