using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DownScaler24K.App.Resources;
using DownScaler24K.App.Services;
using DownScaler24K.Core.Backup;
using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Library;
using DownScaler24K.Core.Packages;
using Microsoft.Win32;

namespace DownScaler24K.App.ViewModels;

public enum Severity { Info, Success, Warning, Error }

public sealed record InfoMessage(Severity Severity, string Title, string Text);

public sealed record Chip(string Text, bool Accent = false);

public sealed record ResolutionGroupViewModel(string Size, string Pixels, string Files, string Mipmaps);

public sealed record ThumbnailViewModel(string Name, string Folder, string Dimensions, string Size, bool Oversized);

public enum TextureFilter { All, Changing, Unchanged, WithoutMipmaps, Overridden, Problems }

// ToString returns the title so screen readers and UI automation see a readable name.
public sealed record FilterOption(TextureFilter Value, string Title) { public override string ToString() => Title; }

public sealed record TargetOption(int Value, string Title) { public override string ToString() => Title; }


public sealed record MipmapOption(bool Generate, string Title) { public override string ToString() => Title; }

/// <summary>How a run writes: a copy (complete package, or an add-on mod next to the original) or replacing in place with a backup.</summary>
/// <param name="NoBackup">Replace without backup: the originals are overwritten for good.</param>
public sealed record ModeOption(bool Replace, OutputContent Content, string Title, bool NoBackup = false) { public override string ToString() => Title; }

/// <summary>Texture list filter by mod (null = all mods).</summary>
public sealed record ModFilterOption(ModRowViewModel? Mod, string Title) { public override string ToString() => Title; }

/// <summary>
/// The "Ordner" page: a chosen folder is either one mod or a folder with many mods (Community folder, add-on
/// linker library, …). All found mods are analysed together and reduced in one go.
/// </summary>
public sealed partial class PackageViewModel : ObservableObject
{
    private readonly Action<string> _setStatus;
    private CancellationTokenSource? _scanCancel;
    private CancellationTokenSource? _runCancel;
    private IReadOnlyList<TexturePlan> _plans = [];

    public PackageViewModel(Action<string> setStatus)
    {
        _setStatus = setStatus;
        TexturesView = CollectionViewSource.GetDefaultView(Textures);
        TexturesView.Filter = o => Matches((TextureRowViewModel)o);
        selectedFilter = Filters[0];
        Rules.Changed += Replan;
        selectedMode = ModeOptions[0];
        MipmapOptions = [new(false, Strings.Mipmaps_Keep), new(true, Strings.Mipmaps_Generate)];
        selectedMipmap = MipmapOptions[0];
    }

    public IReadOnlyList<MipmapOption> MipmapOptions { get; }
    [ObservableProperty] private MipmapOption selectedMipmap;
    /// <summary>Off by default and after every (re)read of a folder; switching it on needs an explicit confirmation.</summary>
    [ObservableProperty] private bool compressUncompressed;
    [ObservableProperty] private bool hasTexturesWithoutMipmaps;
    [ObservableProperty] private bool hasUncompressed;
    [ObservableProperty] private string compressHint = "";
    private bool _silentCompress;

    private bool _silentMipmap;
    partial void OnSelectedMipmapChanged(MipmapOption value) { if (!_silentMipmap) Replan(); }

    partial void OnCompressUncompressedChanged(bool value)
    {
        if (!_silentCompress && value && !ConfirmCompress())
        {
            // Undo after the checkbox has finished its own update.
            System.Windows.Application.Current.Dispatcher.BeginInvoke(() => SetCompressSilently(false));
            return;
        }
        if (!_silentCompress) Replan();
    }

    private void SetCompressSilently(bool value)
    {
        _silentCompress = true;
        CompressUncompressed = value;
        _silentCompress = false;
    }

    /// <summary>Warns that compressing takes long (with a rough estimate) and asks for an explicit yes.</summary>
    private bool ConfirmCompress()
    {
        if (Scan is null) return false;
        // Without a complete choice yet, estimate at the textures' own size (largest target), so the time is not "0".
        List<TexturePlan> Compressed(TargetRules rules) =>
            ConversionPlanner.Plan(Scan, rules, CurrentOptions with { CompressUncompressed = true })
                .Zip(Textures).Where(x => (x.Second.Mod is null || x.Second.Mod.IsIncluded) && CompressionCheck.Applies(x.First)).Select(x => x.First).ToList();
        var compress = Rules.IsComplete ? Compressed(Rules.Current) : [];
        // The current choice compresses nothing (e.g. "Original"): show what compressing at the present size would mean.
        if (compress.Count == 0) compress = Compressed(new TargetRules(8192, 8192, 8192) { CategoryOverrides = Rules.Current.CategoryOverrides });
        return Ask(Display.F(Strings.Dlg_CompressWarning, Display.Count(compress.Count), EstimateMinutes(compress), Environment.NewLine), MessageBoxImage.Warning);
    }

    /// <summary>
    /// Rough time for re-encoding, from a measurement: 4K BC7 with mipmaps (22 MB) took 36 s on 16 logical cores,
    /// i.e. about 26 s per MB of output divided by the number of cores. Depends a lot on the processor.
    /// </summary>
    private static string EstimateMinutes(IEnumerable<TexturePlan> encoded)
    {
        double seconds = encoded.Sum(p => p.NewBytes) / (1024.0 * 1024.0) * 26.0 / Math.Max(2, Environment.ProcessorCount);
        return Minutes(TimeSpan.FromSeconds(seconds));
    }

    private static string Minutes(TimeSpan t) => t.TotalMinutes < 1 ? Strings.Time_UnderMinute : Display.F(Strings.Time_Minutes, Math.Ceiling(t.TotalMinutes));

    private PlanOptions CurrentOptions => new(SelectedMipmap.Generate, CompressUncompressed);

    public event Action? PackageOpened;

    // ---- State ----
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEmpty), nameof(IsLoaded), nameof(FooterMessage)), NotifyCanExecuteChangedFor(nameof(RunCommand))]
    private bool isScanning;

    /// <summary>All textures of the chosen folder (one mod, or all mods combined).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEmpty), nameof(IsLoaded), nameof(FooterMessage)), NotifyCanExecuteChangedFor(nameof(RunCommand))]
    private PackageScan? scan;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsMulti), nameof(RunButtonText))]
    private FolderScan? folder;

    /// <summary>The chosen folder contains several mods.</summary>
    public bool IsMulti => Folder is { IsSinglePackage: false };

    public bool IsEmpty => !IsScanning && Scan is null;
    public bool IsLoaded => !IsScanning && Scan is not null;

    [ObservableProperty] private int scanDone;
    [ObservableProperty] private int scanTotal;
    [ObservableProperty] private string scanText = "";
    [ObservableProperty] private string? errorText;

    // ---- Header ----
    [ObservableProperty] private string title = "";
    [ObservableProperty] private string rootPath = "";
    public ObservableCollection<Chip> Chips { get; } = [];

    // ---- Mods (folder with many mods) ----
    public ObservableCollection<ModRowViewModel> Mods { get; } = [];
    [ObservableProperty] private string modsSummary = "";
    [ObservableProperty] private ModRowViewModel? selectedMod;
    public ObservableCollection<ModFilterOption> ModFilters { get; } = [];
    [ObservableProperty] private ModFilterOption? selectedModFilter;

    partial void OnSelectedModChanged(ModRowViewModel? value)
    {
        if (value is not null) SelectedModFilter = ModFilters.FirstOrDefault(f => f.Mod == value);
    }

    partial void OnSelectedModFilterChanged(ModFilterOption? value) => RefreshList();

    private IEnumerable<ModRowViewModel> IncludedMods => Mods.Where(m => m.IsIncluded);

    [RelayCommand]
    private void IncludeAll() { foreach (var m in Mods) m.SetIncludedSilently(true); ModsChanged(); }

    [RelayCommand]
    private void IncludeNone() { foreach (var m in Mods) m.SetIncludedSilently(false); ModsChanged(); }

    private void ModsChanged()
    {
        Rules.UpdateAvailability(IncludedTextures(), CompressUncompressed);   // sizes and red marks follow the ticked mods
        UpdateSummary();
        RefreshList();
        UpdateOutputText();
    }

    // ---- Analysis ----
    [ObservableProperty] private string analysisSummary = "";
    public ObservableCollection<ResolutionGroupViewModel> Groups { get; } = [];
    public ObservableCollection<InfoMessage> Messages { get; } = [];
    [ObservableProperty] private InfoMessage? runMessage;

    // ---- Rules and output ----
    public RulesViewModel Rules { get; } = new();
    /// <summary>What a copy contains, from the mode (not used when replacing).</summary>
    private OutputContent Content => SelectedMode?.Content ?? OutputContent.CompletePackage;
    [ObservableProperty] private string outputParent = "";
    [ObservableProperty] private string outputResult = "";
    [ObservableProperty] private string outputNote = "";
    [ObservableProperty] private string planSummary = "";

    partial void OnOutputParentChanged(string value) => UpdateOutputText();

    // ---- Run ----
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RunCommand), nameof(RestoreCommand), nameof(PickFolderCommand), nameof(RescanCommand)),
     NotifyPropertyChangedFor(nameof(ShowRunProgress), nameof(IsIdle))]
    private bool isRunning;

    /// <summary>The installer must not close the app while it works (see BusyMarker).</summary>
    partial void OnIsRunningChanged(bool value) => Services.BusyMarker.Set(this, value);

    /// <summary>A restore is going (counts as running, but has no progress bars and cannot be cancelled).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowRunProgress))] private bool isRestoring;

    /// <summary>Progress bars and "Abbrechen": only for a real run.</summary>
    public bool ShowRunProgress => IsRunning && !IsRestoring;

    /// <summary>Settings can be changed (not during a run or restore).</summary>
    public bool IsIdle => !IsRunning;
    [ObservableProperty] private string? lastOutputPackage;
    [ObservableProperty] private bool hasChanges;

    // ---- Texture list ----
    public ObservableCollection<TextureRowViewModel> Textures { get; } = [];
    public ICollectionView TexturesView { get; }
    public IReadOnlyList<FilterOption> Filters { get; } =
    [
        new(TextureFilter.All, Strings.Filter_All),
        new(TextureFilter.Changing, Strings.Filter_Changing),
        new(TextureFilter.Unchanged, Strings.Filter_Unchanged),
        new(TextureFilter.WithoutMipmaps, Strings.Filter_WithoutMipmaps),
        new(TextureFilter.Overridden, Strings.Filter_Overridden),
        new(TextureFilter.Problems, Strings.Filter_Problems),
    ];
    [ObservableProperty] private FilterOption selectedFilter;
    [ObservableProperty] private string searchText = "";
    [ObservableProperty] private TextureRowViewModel? selectedTexture;
    [ObservableProperty] private string listSummary = "";

    // ---- Thumbnails ----
    public ObservableCollection<ThumbnailViewModel> Thumbnails { get; } = [];
    [ObservableProperty] private bool hasThumbnails;
    [ObservableProperty] private string thumbnailHint = "";
    [ObservableProperty] private bool thumbnailsOversized;

    partial void OnSelectedFilterChanged(FilterOption value) => RefreshList();
    partial void OnSearchTextChanged(string value) => RefreshList();

    /// <summary>Another folder / read again: not while a run or restore is going.</summary>
    private bool CanChangeFolder() => !IsRunning;

    [RelayCommand(CanExecute = nameof(CanChangeFolder))]
    private async Task PickFolder()
    {
        var dialog = new OpenFolderDialog { Title = Strings.Package_PickTitle, Multiselect = false };
        if (Folder is not null) dialog.InitialDirectory = Path.GetDirectoryName(Folder.RootPath);
        if (dialog.ShowDialog() == true) await OpenAsync(dialog.FolderName);
    }

    [RelayCommand(CanExecute = nameof(CanChangeFolder))]
    private async Task Rescan()
    {
        if (Folder is not null) await OpenAsync(Folder.RootPath);
    }

    [RelayCommand]
    private void CancelScan() => _scanCancel?.Cancel();

    [RelayCommand]
    private void PickOutput()
    {
        // The output folder may not exist yet (many mods: "converted" is created on the first run).
        string? start = Directory.Exists(OutputParent) ? OutputParent : Path.GetDirectoryName(OutputParent);
        var dialog = new OpenFolderDialog { Title = Strings.Convert_OutputPick, InitialDirectory = start };
        if (dialog.ShowDialog() == true) OutputParent = dialog.FolderName;
    }

    /// <param name="keepChoices">Keep preset and options (only inside a run that rereads the folder); otherwise they are reset.</param>
    /// <returns>True when the folder was read and is shown now; false when cancelled, failed or refused.</returns>
    public async Task<bool> OpenAsync(string path, bool keepChoices = false)
    {
        if (IsRunning) return false;
        _scanCancel?.Cancel();
        var cts = _scanCancel = new CancellationTokenSource();
        ErrorText = null;
        IsScanning = true;
        ScanDone = 0; ScanTotal = 0; ScanText = Strings.Scan_Starting;
        PackageOpened?.Invoke();
        _setStatus(Strings.Scan_Starting);

        var progress = new Progress<ScanProgress>(p =>
        {
            ScanDone = p.Done; ScanTotal = p.Total;
            ScanText = p.CountsPackages
                ? Display.F(Strings.Scan_ProgressMods, Display.Count(p.Done), Display.Count(p.Total), p.CurrentFile ?? "")
                : Display.F(Strings.Scan_Progress, Display.Count(p.Done), Display.Count(p.Total));
        });

        try
        {
            var result = await Task.Run(() =>
            {
                var folder = FolderScanner.Scan(path, progress, cts.Token);
                var backups = BackupStore.FindAll(KnownBackupRoots());
                return (folder, backups);
            }, cts.Token);
            // A newer read took over, or a run started meanwhile: this result is not shown.
            if (_scanCancel != cts || IsRunning) return false;
            Load(result.folder, result.backups, keepChoices);
            return true;
        }
        catch (OperationCanceledException)
        {
            _setStatus(Strings.Scan_Cancelled);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorText = Display.F(Strings.Scan_Failed, ex.Message);
            _setStatus(ErrorText);
            // A folder is still shown (the previous one): the error must be visible at the bottom too.
            if (Scan is not null) RunMessage = new InfoMessage(Severity.Error, Strings.Scan_FailedTitle, ErrorText);
            return false;
        }
        finally
        {
            if (_scanCancel == cts) IsScanning = false;
        }
    }

    private void Load(FolderScan f, IReadOnlyList<BackupInfo> backups, bool keepChoices)
    {
        var s = f.Combined;
        var a = PackageAnalysis.From(s);
        Folder = f;
        RunMessage = null;
        RunFinished = false;   // only when a folder was really read (a failed/cancelled read keeps the old state)
        LastOutputPackage = null;
        if (!keepChoices)
        {
            // Every (re)read starts from nothing: no preset, no own texture settings, no compression, no generated
            // mipmaps – the user chooses deliberately. (keepChoices: the same run goes on, e.g. after restoring first.)
            Rules.Reset();
            SetCompressSilently(false);
            _silentMipmap = true;
            SelectedMipmap = MipmapOptions[0];
            _silentMipmap = false;
        }
        // Could anything be reduced at all? Tried with every size step and compression on: a packed texture whose
        // stored levels end above 512 can be reduced to 2K but not to 512.
        CanReduceAnything = TargetRules.Steps.Where(step => step != TargetRules.Original).Any(step =>
            ConversionPlanner.Plan(s, new TargetRules(step, step, step), new PlanOptions(GenerateMipmaps: false, CompressUncompressed: true)).Any(p => p.ChangesFile));
        // A single mod: converted_<Mod>\<Mod> next to it. Many mods: one folder "converted" inside the chosen folder,
        // with every mod under its original name (here OutputParent is that folder itself).
        OutputParent = f.IsSinglePackage ? Path.GetDirectoryName(f.RootPath) ?? f.RootPath : Path.Combine(f.RootPath, PackageWriter.CollectionFolder);

        // Mods
        Mods.Clear();
        ModFilters.Clear();
        SelectedMod = null;
        var modOf = new Dictionary<string, ModRowViewModel>(StringComparer.OrdinalIgnoreCase);
        if (IsMulti)
        {
            ModFilters.Add(new ModFilterOption(null, Strings.List_AllMods));
            foreach (var p in f.Packages)
            {
                var row = new ModRowViewModel(p, BackupStore.ActiveIn(p.Scan.RootPath, backups), ModsChanged);
                Mods.Add(row);
                ModFilters.Add(new ModFilterOption(row, row.Title));
                foreach (var t in p.Scan.Textures) modOf[t.FullPath] = row;
            }
        }
        SelectedModFilter = ModFilters.FirstOrDefault();
        Scan = s;

        Title = IsMulti ? f.Name : s.Title;
        RootPath = f.RootPath;
        FindActiveBackup(backups);

        Chips.Clear();
        if (IsMulti)
        {
            Chips.Add(new Chip(Display.F(Strings.Chip_Mods, Display.Count(Mods.Count)), Accent: true));
            foreach (var sim in f.Packages.Select(p => p.Scan.Simulator).Where(x => x != SimulatorFormat.Unknown).Distinct().Order())
                Chips.Add(new Chip(Display.Simulator(sim)));
            foreach (var c in a.Containers) Chips.Add(new Chip(c.ToString().ToUpperInvariant()));
            int linked = Mods.Count(m => m.IsLinked);
            if (linked > 0) Chips.Add(new Chip(Display.F(Strings.Chip_LinkedMods, Display.Count(linked))));
            int reduced = Mods.Count(m => m.HasBackup);
            if (reduced > 0) Chips.Add(new Chip(Display.F(Strings.Chip_ReducedMods, Display.Count(reduced)), Accent: true));
        }
        else
        {
            Chips.Add(new Chip(Display.Simulator(s.Simulator), Accent: true));
            foreach (var c in a.Containers) Chips.Add(new Chip(c.ToString().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(s.Manifest?.ContentType)) Chips.Add(new Chip(s.Manifest!.ContentType!));
            if (!string.IsNullOrWhiteSpace(s.Manifest?.Creator)) Chips.Add(new Chip(Display.F(Strings.Chip_Creator, s.Manifest!.Creator!)));
            if (s.IsLinkedRoot) Chips.Add(new Chip(Strings.Chip_Linked));
            if (HasActiveBackup) Chips.Add(new Chip(Strings.Chip_Reduced, Accent: true));
        }
        RefreshSimStatus();

        AnalysisSummary = Display.F(Strings.Analysis_Summary,
            Display.Count(a.TextureCount), Display.Bytes(a.TextureBytes),
            string.Join(", ", a.Formats.Select(Display.Format)),
            Display.Count(a.WithMipmaps), Display.Count(a.WithoutMipmaps), Display.Count(a.Uncompressed),
            Display.Count(a.Categories[TextureCategory.ExteriorColor]),
            Display.Count(a.Categories[TextureCategory.ExteriorNormalMaterial]),
            Display.Count(a.Categories[TextureCategory.Cockpit]));

        Groups.Clear();
        foreach (var g in a.Groups)
        {
            string size = g.Size == ResolutionGroup.SmallestBucket ? "≤ 256" : Display.SizeClass(g.Size);
            string px = g.Size == ResolutionGroup.SmallestBucket ? "" : Display.F(Strings.Group_Pixels, g.Size);
            string files = Display.F(g.Count == 1 ? Strings.Group_File : Strings.Group_Files, g.Count, string.Join(", ", g.Formats.Select(Display.Format)));
            string mips = g.WithMipmaps == g.Count ? Strings.Group_AllMipmaps
                : g.WithMipmaps == 0 ? Strings.Group_NoMipmaps
                : Display.F(Strings.Group_SomeMipmaps, g.WithMipmaps, g.Count - g.WithMipmaps);
            Groups.Add(new ResolutionGroupViewModel(size, px, files, mips));
        }

        Messages.Clear();
        if (!IsMulti && s.Manifest is null) Messages.Add(new InfoMessage(Severity.Warning, Strings.Msg_NoManifest_Title, Strings.Msg_NoManifest_Text));
        if (s.NestedPackages.Count > 0)
            Messages.Add(new InfoMessage(Severity.Warning, Strings.Msg_Nested_Title, Display.F(Strings.Msg_Nested_Text, string.Join(", ", s.NestedPackages))));
        if (a.Unsupported > 0)
            Messages.Add(new InfoMessage(Severity.Error, Display.F(Strings.Msg_Unsupported_Title, a.Unsupported), Strings.Msg_Unsupported_Text));
        // Only textures that can be decoded are recalculated; packed ones without mipmaps stay as they are.
        int recalculable = s.Textures.Count(t => t.IsUsable && !t.Info!.HasMipmaps && t.Info.CanDecode);
        if (recalculable > 0)
            Messages.Add(new InfoMessage(Severity.Warning, Display.F(Strings.Msg_NoMipmaps_Title, recalculable), Display.F(Strings.Msg_NoMipmaps_Text, a.WithMipmaps)));
        else if (a.WithMipmaps > 0)
            Messages.Add(new InfoMessage(Severity.Success, Strings.Msg_AllMipmaps_Title, Strings.Msg_AllMipmaps_Text));
        if (a.Empty > 0)
            Messages.Add(new InfoMessage(Severity.Info, Display.F(Strings.Msg_Empty_Title, a.Empty), Strings.Msg_Empty_Text));
        if (a.Packed > 0)
            Messages.Add(new InfoMessage(Severity.Info, Display.F(Strings.Msg_Packed_Title, a.Packed), Strings.Msg_Packed_Text));
        if (a.Uncompressed > 0)
            Messages.Add(new InfoMessage(Severity.Info, Display.F(Strings.Msg_Uncompressed_Title, a.Uncompressed), Strings.Msg_Uncompressed_Text));
        if (s.SkippedLinks.Count > 0)
            Messages.Add(new InfoMessage(Severity.Info, Strings.Msg_Links_Title, Display.F(Strings.Msg_Links_Text, string.Join(", ", s.SkippedLinks))));
        if (f.WithoutTextures.Count > 0)
            Messages.Add(new InfoMessage(Severity.Info, Display.F(Strings.Msg_NoTextures_Title, f.WithoutTextures.Count), Display.F(Strings.Msg_NoTextures_Text, string.Join(", ", f.WithoutTextures))));

        Textures.Clear();
        foreach (var t in s.Textures) Textures.Add(new TextureRowViewModel(t, modOf.GetValueOrDefault(t.FullPath)));
        SelectedTexture = null;

        // Thumbnails: listed for a single mod; with many mods only the hint (the mod list marks the mods concerned).
        Thumbnails.Clear();
        if (!IsMulti)
            foreach (var t in s.Thumbnails)
                Thumbnails.Add(new ThumbnailViewModel(Path.GetFileName(t.RelativePath), Path.GetDirectoryName(t.RelativePath) ?? "",
                    t.Width > 0 ? $"{t.Width} × {t.Height}" : "?", Display.Bytes(t.FileLength), t.Width > PackageAnalysis.ThumbnailMaxWidth));
        HasThumbnails = s.Thumbnails.Count > 0;
        ThumbnailsOversized = a.OversizedThumbnails.Count > 0;
        ThumbnailHint = ThumbnailsOversized
            ? Display.F(Strings.Thumbs_Oversized, a.OversizedThumbnails.Count, PackageAnalysis.ThumbnailMaxWidth)
            : Strings.Thumbs_Fine;

        Replan();
        UpdateOutputText();
    }

    private void Replan()
    {
        if (Scan is null) return;
        // First fit the category targets to THIS folder (e.g. 4K requested: "Original" for a folder that is already 4K,
        // 4K again for the next folder with 8K textures) – only then plan. Planning first used the previous folder's values.
        Rules.UpdateAvailability(IncludedTextures(), CompressUncompressed);
        _plans = ConversionPlanner.Plan(Scan, Rules.Current, CurrentOptions);
        HasTexturesWithoutMipmaps = Scan.Textures.Any(t => t.IsUsable && !t.Info!.HasMipmaps && t.Info.CanDecode);
        int uncompressed = Scan.Textures.Count(ConversionPlanner.IsCompressible);   // not float formats: they have no BC counterpart here
        HasUncompressed = uncompressed > 0;
        CompressHint = HasUncompressed ? Display.F(Strings.Convert_CompressHint, Display.Count(uncompressed)) : Strings.Convert_CompressNone;
        foreach (var (row, plan) in Textures.Zip(_plans)) row.Apply(plan);

        if (Mods.Count > 0)
        {
            var byMod = Textures.Where(r => r.Mod is not null).GroupBy(r => r.Mod!).ToDictionary(g => g.Key, g => g.Select(r => r.Plan!).ToList());
            foreach (var m in Mods) m.Apply(byMod.GetValueOrDefault(m) ?? []);
            long max = Math.Max(1, Mods.Max(m => m.SavedBytes));
            foreach (var m in Mods) m.SavedFraction = (double)m.SavedBytes / max;
        }
        UpdateSummary();
        RefreshList();
    }

    /// <summary>The plans of the textures that take part (with many mods: only the ticked ones).</summary>
    /// <summary>The textures that take part (with many mods: only those of the ticked ones).</summary>
    private IEnumerable<TextureEntry> IncludedTextures() =>
        Textures.Where(r => r.Mod is null || r.Mod.IsIncluded).Select(r => r.Entry);

    private List<TexturePlan> IncludedPlans() =>
        Textures.Where(r => r.Mod is null || r.Mod.IsIncluded).Select(r => r.Plan!).Where(p => p is not null).ToList();

    private void UpdateSummary()
    {
        if (Scan is null) return;
        var plans = IncludedPlans();
        int changing = plans.Count(p => p.ChangesFile);
        long before = plans.Sum(p => p.Texture.FileLength), after = plans.Sum(p => p.NewBytes);
        int resample = plans.Count(p => p.Action is PlannedAction.ReduceResample or PlannedAction.Compress);
        string mods = IsMulti ? Display.F(Strings.Summary_Mods, Display.Count(IncludedMods.Count()), Display.Count(Mods.Count)) : "";
        PlanSummary = mods + Display.F(Strings.Summary_Plan, Display.Count(changing), Display.Count(plans.Count), Display.Bytes(before), Display.Bytes(after),
                          before == 0 ? 0 : Math.Round((1 - (double)after / before) * 100))
                      + (resample > 0 ? Display.F(Strings.Summary_PlanResample, Display.Count(resample)) : "");
        if (IsMulti)
        {
            long allBefore = Mods.Sum(m => m.BytesBefore), allAfter = Mods.Sum(m => m.BytesAfter);
            ModsSummary = Display.F(Strings.Mods_Summary, Display.Count(Mods.Count), Display.Count(Scan.Textures.Count),
                Display.Count(Mods.Count(m => m.HasChanges)), Display.Bytes(allBefore - allAfter));
        }
        HasChanges = changing > 0;
        OnPropertyChanged(nameof(RunButtonText));
        RunCommand.NotifyCanExecuteChanged();
        NotifyNeeds();
        if (!IsRunning) _setStatus(PlanSummary);
    }

    /// <summary>Right-click in the list: own target for the marked textures (null = use the category rule).</summary>
    public void SetTargetOverride(IEnumerable<TextureRowViewModel> rows, int? target) =>
        Rules.SetTarget(rows.Select(r => r.Entry.FullPath).ToList(), target);

    /// <summary>Right-click in the list: move the marked textures to another category (null = automatic).</summary>
    public void SetCategoryOverride(IEnumerable<TextureRowViewModel> rows, TextureCategory? category) =>
        Rules.SetCategory(rows.Select(r => r.Entry.FullPath).ToList(), category);

    private string OutputRoot => Folder is null ? "" : Path.Combine(OutputParent, PackageWriter.Prefix + Folder.Name);

    /// <summary>Safety: a copy never goes into an output folder that already exists. (Cheap: also run when the window gets the focus.)</summary>
    private void UpdateOutputBlocked()
    {
        if (Folder is null) return;
        OutputBlockedText = !IsCopyMode || string.IsNullOrEmpty(OutputParent) ? null
            : IsMulti ? BlockedTargetForMods() is { } taken ? Display.F(taken.Foreign ? Strings.Output_BlockedForeign : Strings.Output_Blocked, taken.Path) : null
            : Directory.Exists(OutputRoot) ? Display.F(Strings.Output_Blocked, OutputRoot) : null;
    }

    private void UpdateOutputText()
    {
        if (Folder is null) return;
        string? fixedBackup = SettingsService.Load().BackupFolder;   // read once, not once per mod
        string RootFor(string packageRoot) => fixedBackup ?? BackupStore.DefaultRootFor(packageRoot);
        BackupRoot = IsMulti
            ? string.Join("; ", IncludedMods.Select(m => RootFor(m.Scan.RootPath)).DefaultIfEmpty(RootFor(Folder.RootPath)).Distinct(StringComparer.OrdinalIgnoreCase))
            : RootFor(Folder.RootPath);
        HasFixedBackupFolder = fixedBackup is not null;
        BackupFolderNote = HasFixedBackupFolder ? Strings.Replace_BackupFixedNote : Strings.Replace_Note;
        UpdateOutputBlocked();
        if (string.IsNullOrEmpty(OutputParent)) return;
        if (IsMulti)
        {
            var example = IncludedMods.FirstOrDefault(m => m.HasChanges) ?? Mods.FirstOrDefault();
            OutputResult = example is null ? "" : Display.F(Strings.Convert_OutputResultMods, PackageWriter.CollectionTarget(OutputParent, new PackageJob(example.Scan, example.Plans, example.RelativePath), Content));
            OutputNote = Content == OutputContent.CompletePackage ? Strings.Convert_NoteMods : Strings.Convert_NoteModsAddOn;
        }
        else
        {
            OutputResult = Display.F(Strings.Convert_OutputResult, Path.Combine(OutputRoot, PackageWriter.PackageFolderName(Folder.Name, Content)));
            OutputNote = Display.F(Content == OutputContent.CompletePackage ? Strings.Convert_NoteComplete : Strings.Convert_NoteAddOn, PackageWriter.PackageFolderName(Folder.Name, Content));
        }
    }

    /// <summary>
    /// Off while scanning/running, after a finished run, and when there is nothing to reduce. While settings are
    /// missing it stays clickable: a click lists what is still needed, and the controls concerned carry a red *.
    /// </summary>
    private bool CanRun() => IsLoaded && !IsRunning && !RunFinished && !NothingToDo;

    /// <summary>
    /// True when some setting could reduce something in this folder at all (smallest target, compression on).
    /// When false there is nothing to choose: no red marks, the button stays grey.
    /// </summary>
    [ObservableProperty] private bool canReduceAnything;

    /// <summary>Nothing to do: nothing can be reduced at all, or the complete choice changes no file of the ticked mods.</summary>
    public bool NothingToDo => Scan is not null && (!CanReduceAnything || (Rules.IsComplete && !NeedsMods && !HasChanges));

    // ---- Required settings (red * at the control) ----
    // (Not tied to IsLoaded: they are computed while the scan is still marked as running; the card is hidden without a folder.)
    // Marks only while a run is possible at all: something to reduce, and not right after a finished run.
    private bool MarksApply => Scan is not null && CanReduceAnything && !RunFinished;
    /// <summary>Preset box: nothing chosen yet.</summary>
    public bool NeedsRules => MarksApply && Rules.IsMissing;
    public bool NeedsMods => MarksApply && IsMulti && !IncludedMods.Any();
    /// <summary>Output folder exists (copy mode); not when the current choice reduces nothing anyway.</summary>
    public bool NeedsOutput => MarksApply && IsCopyMode && OutputBlockedText is not null && !(Rules.IsComplete && !NeedsMods && !HasChanges);

    private InfoMessage? _missingMessage;

    partial void OnOutputBlockedTextChanged(string? value) => NotifyNeeds();

    /// <summary>What still has to be set before a run can start (empty = ready).</summary>
    private List<string> MissingSettings()
    {
        var missing = new List<string>();
        if (NeedsRules) missing.Add(Strings.Missing_Preset);
        if (NeedsMods) missing.Add(Strings.Missing_Mods);
        if (NeedsOutput) missing.Add(Display.F(Strings.Missing_Output, OutputBlockedText ?? ""));
        return missing;
    }

    private InfoMessage MissingMessage(List<string> missing) =>
        new(Severity.Error, Strings.Missing_Title, string.Join(Environment.NewLine, missing.Select(m => "* " + m)));

    /// <summary>Refreshes the red marks; an open "still missing" notice follows along and closes once all is set.</summary>
    private void NotifyNeeds()
    {
        OnPropertyChanged(nameof(NeedsRules));
        OnPropertyChanged(nameof(NeedsMods));
        OnPropertyChanged(nameof(NeedsOutput));
        OnPropertyChanged(nameof(NothingToDo));
        OnPropertyChanged(nameof(FooterMessage));
        Rules.ShowMarks = MarksApply;
        RunCommand.NotifyCanExecuteChanged();
        if (RunMessage is not null && RunMessage == _missingMessage)
        {
            var missing = MissingSettings();
            RunMessage = _missingMessage = missing.Count == 0 ? null : MissingMessage(missing);
        }
    }

    // ---- Replace with backup ----
    public IReadOnlyList<ModeOption> ModeOptions { get; } =
    [
        new(false, OutputContent.CompletePackage, Strings.Mode_Copy),
        new(false, OutputContent.AddOnMod, Strings.Mode_CopyAddOn),
        new(true, OutputContent.CompletePackage, Strings.Mode_Replace),   // content is not used when replacing
        new(true, OutputContent.CompletePackage, Strings.Mode_Overwrite, NoBackup: true),
    ];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsReplaceMode), nameof(IsCopyMode), nameof(IsBackupMode), nameof(IsOverwriteMode), nameof(RunButtonText))]
    private ModeOption? selectedMode;
    /// <summary>The textures are replaced in the package itself (with or without backup).</summary>
    public bool IsReplaceMode => SelectedMode?.Replace == true;
    public bool IsCopyMode => !IsReplaceMode;
    /// <summary>Replace with backup: the backup folder is shown and used.</summary>
    public bool IsBackupMode => IsReplaceMode && !IsOverwriteMode;
    /// <summary>Replace without backup: the originals are gone afterwards.</summary>
    public bool IsOverwriteMode => SelectedMode?.NoBackup == true;

    public string RunButtonText => IsMulti && IncludedMods.Count(m => m.HasChanges && !(IsReplaceMode && m.HasBackup)) is > 0 and var count   // already reduced mods are skipped when replacing
        ? Display.F(IsOverwriteMode ? Strings.Run_StartOverwriteMods : IsReplaceMode ? Strings.Run_StartReplaceMods : Strings.Run_StartMods, Display.Count(count))
        : IsOverwriteMode ? Strings.Run_StartOverwrite : IsReplaceMode ? Strings.Run_StartReplace : Strings.Run_Start;

    [ObservableProperty] private string backupRoot = "";
    [ObservableProperty] private string simStatus = "";
    [ObservableProperty] private bool simRunning;

    /// <summary>Single mod: the backup holding its originals.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasActiveBackup)), NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    private BackupInfo? activeBackup;

    public bool HasActiveBackup => ActiveBackup is not null || Mods.Any(m => m.HasBackup);
    [ObservableProperty] private string activeBackupTitle = "";
    [ObservableProperty] private string activeBackupText = "";
    [ObservableProperty] private string restoreButtonText = Strings.Msg_Reduced_Restore;

    /// <summary>Raised after a replace or restore, so the backups page can refresh.</summary>
    public event Action? BackupsChanged;

    partial void OnSelectedModeChanged(ModeOption? value) { UpdateOutputText(); RefreshSimStatus(); RunCommand.NotifyCanExecuteChanged(); NotifyNeeds(); }

    private void RefreshSimStatus()
    {
        var running = SimulatorCheck.Running();
        SimRunning = running.Count > 0;
        SimStatus = SimRunning ? Display.F(Strings.Sim_Running, string.Join(", ", running)) : Strings.Sim_None;
    }

    private static List<string> KnownBackupRoots() => SettingsService.Load().KnownBackupRoots().ToList();

    // ---- Backup folder: chosen here, saved as the general setting ----
    [ObservableProperty] private bool hasFixedBackupFolder;
    [ObservableProperty] private string backupFolderNote = "";

    /// <summary>Picks the backup folder for "replace with backup" and stores it as the fixed folder in the settings.</summary>
    [RelayCommand]
    private void PickBackupFolder()
    {
        var settings = SettingsService.Load();
        string? current = settings.BackupFolder ?? BackupRoot.Split("; ").FirstOrDefault();
        string? start = current is null ? null : Directory.Exists(current) ? current : Path.GetDirectoryName(current);
        var dialog = new OpenFolderDialog { Title = Strings.Settings_BackupPick, InitialDirectory = start };
        if (dialog.ShowDialog() != true) return;

        // Backups inside the chosen folder or a mod would later be read in as mods (and could be loaded by the simulator).
        if (Folder is { } f && (PackageWriter.IsInside(dialog.FolderName, f.RootPath)
                                || f.Packages.Any(p => PackageWriter.IsInside(dialog.FolderName, BackupStore.RealPath(p.Scan.RootPath)))))
        {
            Show(Strings.Dlg_BackupInside, MessageBoxImage.Warning);
            return;
        }
        settings.BackupFolder = dialog.FolderName;
        SettingsService.Save(settings);
        UpdateOutputText();
    }

    /// <summary>Shows settings changed elsewhere (e.g. the backup folder on the settings page).</summary>
    /// <remarks>Also called when the window gets the focus again: folders may have changed in Explorer meanwhile.</remarks>
    public void RefreshSettings()
    {
        if (!IsRunning && !IsScanning) UpdateOutputText();
    }

    /// <summary>The window got the focus again: folders may have been deleted or created in Explorer meanwhile.</summary>
    public void RefreshOutputState()
    {
        if (!IsRunning && !IsScanning) UpdateOutputBlocked();
    }

    /// <summary>Back to the automatic backup folder (on the drive of each mod).</summary>
    [RelayCommand]
    private void UseAutomaticBackupFolder()
    {
        var settings = SettingsService.Load();
        settings.BackupFolder = null;
        SettingsService.Save(settings);
        UpdateOutputText();
    }

    /// <summary>The fixed backup folder from the settings, or automatically one on the package's drive.</summary>
    private static string BackupRootFor(string packageRoot) =>
        SettingsService.Load().BackupFolder ?? BackupStore.DefaultRootFor(packageRoot);

    private void FindActiveBackup(IReadOnlyList<BackupInfo> backups)
    {
        ActiveBackup = IsMulti || Scan is null ? null : BackupStore.ActiveIn(Scan.RootPath, backups);
        int reduced = Mods.Count(m => m.HasBackup);
        ActiveBackupTitle = IsMulti ? Display.F(Strings.Msg_ReducedMods_Title, Display.Count(reduced)) : Strings.Msg_Reduced_Title;
        ActiveBackupText = ActiveBackup is { } b ? Display.F(Strings.Msg_Reduced_Text, Display.DateTime(b.Created), b.Directory)
            : IsMulti ? Strings.Msg_ReducedMods_Text : "";
        RestoreButtonText = IsMulti ? Strings.Msg_Reduced_RestoreAll : Strings.Msg_Reduced_Restore;
        OnPropertyChanged(nameof(HasActiveBackup));
        RestoreCommand.NotifyCanExecuteChanged();
    }

    /// <summary>True when the open folder contains the package whose (real) folder is given.</summary>
    public bool Shows(string packageRoot) =>
        Folder is { } f && BackupStore.RealPath(packageRoot).TrimEnd('\\') is var real && f.Packages.Any(p =>
            BackupStore.RealPath(p.Scan.RootPath).TrimEnd('\\') is var mine
            && (string.Equals(mine, packageRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || string.Equals(mine, real, StringComparison.OrdinalIgnoreCase)));

    private string RulesDescription()
    {
        var r = Rules.Current;
        string t(int v) => v == TargetRules.Original ? Strings.Target_Original : Display.SizeClass(v);
        return $"{Rules.SelectedPreset?.Name}: {Strings.Category_ExteriorColor} {t(r.ExteriorColor)}, {Strings.Category_ExteriorNormalMaterial} {t(r.ExteriorNormalMaterial)}, " +
               $"{Strings.Category_Cockpit} {t(r.Cockpit)}{(Rules.HasOverrides ? " · " + Rules.OverrideText : "")}";
    }

    // ---- Progress: overall and current mod, both in percent of the data handled ----
    [ObservableProperty] private double overallPercent;
    [ObservableProperty] private string overallText = "";
    [ObservableProperty] private double currentPercent;
    [ObservableProperty] private string currentText = "";
    [ObservableProperty] private string currentFile = "";

    /// <summary>The second bar (current mod) is shown when several mods are handled.</summary>
    [ObservableProperty] private bool showCurrent;

    /// <summary>Rough remaining time of the whole run ("noch ca. 12 Min.").</summary>
    [ObservableProperty] private string remainingText = "";

    private System.Diagnostics.Stopwatch _runClock = new();

    private void StartProgress(bool perMod)
    {
        OverallPercent = 0; CurrentPercent = 0;
        OverallText = Display.F(Strings.Progress_Overall, 0);
        RemainingText = Strings.Time_Estimating;
        CurrentText = ""; CurrentFile = "";
        ShowCurrent = perMod;
        _runClock = System.Diagnostics.Stopwatch.StartNew();
    }

    /// <summary>
    /// Remaining time from the pace so far (share of data done per second). Shown after a few seconds;
    /// it settles while the run goes on, since re-encoding is much slower per byte than copying.
    /// </summary>
    private void UpdateRemaining(double overall)
    {
        var elapsed = _runClock.Elapsed;
        if (overall < 0.01 || elapsed < TimeSpan.FromSeconds(5)) { RemainingText = Strings.Time_Estimating; return; }
        var left = TimeSpan.FromSeconds(elapsed.TotalSeconds * (1 - overall) / overall);
        RemainingText = Display.F(Strings.Time_Remaining, Minutes(left));
    }

    /// <summary>Progress of item <paramref name="index"/>; <paramref name="weights"/> is each item's share of the whole run (data size).</summary>
    private Progress<ConversionProgress> ItemProgress(IReadOnlyList<double> weights, int index, string title) => new(p =>
    {
        double total = weights.Sum(), done = weights.Take(index).Sum();
        double overall = total <= 0 ? p.Fraction : (done + weights[index] * p.Fraction) / total;
        OverallPercent = overall * 100;
        OverallText = Display.F(Strings.Progress_Overall, (int)Math.Floor(OverallPercent));
        UpdateRemaining(overall);
        CurrentPercent = p.Fraction * 100;
        CurrentText = Display.F(Strings.Progress_Current, title, (int)Math.Floor(CurrentPercent));
        // Full paths; textures that are worked on side by side each get a line.
        var files = p.ActiveFiles is { Count: > 0 } active ? active : p.CurrentFile is { } last ? [last] : [];
        if (files.Count > 0) CurrentFile = string.Join(Environment.NewLine, files.Select(f => Display.F(Strings.Progress_File, f)));
        _setStatus(weights.Count > 1
            ? Display.F(Strings.Run_ProgressMod, index + 1, weights.Count, title, Display.Count(p.Done), Display.Count(p.Total))
            : Display.F(Strings.Run_Progress, Display.Count(p.Done), Display.Count(p.Total)));
    });

    /// <summary>Data a mod's run handles: the whole package for a complete copy, otherwise the changing textures.</summary>
    private static double WorkWeight(PackageScan scan, IEnumerable<TexturePlan> plans, bool completeCopy) =>
        completeCopy ? scan.TotalBytes : plans.Where(p => p.ChangesFile).Sum(p => p.Texture.FileLength);

    private static bool WriteReports => SettingsService.Load().WriteReports;

    /// <summary>Set after a finished run: the run button stays off until the folder is read again.</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RunCommand)), NotifyPropertyChangedFor(nameof(FooterMessage))] private bool runFinished;

    partial void OnRunFinishedChanged(bool value) => NotifyNeeds();

    /// <summary>Red notice when the output folder already exists (a copy is then not started).</summary>
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(RunCommand)), NotifyPropertyChangedFor(nameof(FooterMessage))]
    private string? outputBlockedText;

    /// <summary>
    /// Shown at the bottom of the window: the result of the last run, or why no run is possible. The red
    /// "output exists" notice only while a run would otherwise be possible (not after a run, not with nothing to do).
    /// </summary>
    public InfoMessage? FooterMessage => RunMessage
        ?? (NeedsOutput && IsLoaded ? new InfoMessage(Severity.Error, Strings.Output_BlockedTitle, OutputBlockedText!) : null);

    partial void OnRunMessageChanged(InfoMessage? value) => OnPropertyChanged(nameof(FooterMessage));

    [RelayCommand]
    private void DismissMessage() => RunMessage = null;

    private async Task RunReplace()
    {
        if (Scan is null || Folder is null) return;
        RefreshSimStatus();
        if (SimRunning) { Show(Display.F(Strings.Dlg_SimRunning, string.Join(", ", SimulatorCheck.Running())), MessageBoxImage.Warning); return; }
        if (IsOverwriteMode) { await (IsMulti ? RunOverwriteMods() : RunOverwrite()); return; }
        if (IsMulti) { await RunReplaceMods(); return; }

        if (ActiveBackup is { } existing)
        {
            if (!Ask(Display.F(Strings.Dlg_AlreadyReduced, Display.DateTime(existing.Created), Environment.NewLine))) return;
            if (await RestoreAsync(existing, askFirst: false) != true) return;
            string restored = Folder.RootPath;
            // Rescan the originals, plans are rebuilt with the same rules. Only go on when exactly this read worked.
            if (!await OpenAsync(restored, keepChoices: true) || !StillShows(restored) || Scan is null || !HasChanges) return;
        }

        var scan = Scan;
        var plans = _plans;
        string root = BackupRootFor(scan.RootPath);
        if (!Ask(Display.F(Strings.Dlg_ConfirmReplace, Display.Count(plans.Count(p => p.ChangesFile)), Environment.NewLine, root))) return;
        RememberBackupRoots([root]);

        var cts = _runCancel = new CancellationTokenSource();
        IsRunning = true;
        RunMessage = null;
        LastOutputPackage = null;
        StartProgress(false);
        string rules = RulesDescription();
        var progress = ItemProgress([1.0], 0, scan.Title);
        InfoMessage? message;
        string status;
        try
        {
            bool reports = WriteReports;
            var result = await Task.Run(() => PackageReplacer.Replace(scan, plans, root, rules, progress, cts.Token, reports), cts.Token);
            LastOutputPackage = result.Backup.Directory;
            message = new InfoMessage(result.Compression.Problems.Count > 0 ? Severity.Error : Severity.Success, Strings.Run_Replaced_Title, Display.F(Strings.Run_Replaced_Text,
                Display.Count(result.Replaced), Display.Bytes(result.TextureBytesBefore), Display.Bytes(result.TextureBytesAfter), result.Backup.Directory)
                + CompressionText(result.Compression));
            status = Display.F(Strings.Run_ReplacedStatus, Display.Count(result.Replaced), Display.Bytes(result.TextureBytesBefore), Display.Bytes(result.TextureBytesAfter));
        }
        catch (OperationCanceledException)
        {
            message = new InfoMessage(Severity.Info, Strings.Run_Cancelled, "");
            status = Strings.Run_Cancelled;
        }
        catch (Exception ex) when (IsRunError(ex))
        {
            message = new InfoMessage(Severity.Error, Strings.Run_Failed_Title, ex.Message);
            status = Strings.Run_Failed_Title + " " + ex.Message;
        }
        finally
        {
            IsRunning = false;
        }

        BackupsChanged?.Invoke();
        string? output = LastOutputPackage;   // set only when the replace went through
        string shown = Folder.RootPath;
        bool reread = await OpenAsync(shown);   // show the package as it is now (choices are reset)
        if (!StillShows(shown)) return;   // another folder was chosen meanwhile: the result does not belong to it
        LastOutputPackage = output;
        RunMessage = reread ? message : WithRereadHint(message);
        // Without the re-read the screen shows the state from before the run: keep the button off until it is read.
        RunFinished = output is not null || !reread;
        _setStatus(status);
    }

    /// <summary>
    /// Many mods, copy: the folder that is already taken, or null. The standard "converted" folder in the chosen
    /// folder must not exist at all. A folder picked with "…" may exist when it is empty or one of ours, as long as
    /// the mods' own target folders in it are free (a folder with someone else's files is refused by the writer too).
    /// </summary>
    private (string Path, bool Foreign)? BlockedTargetForMods()
    {
        if (Folder is null) return null;
        string output = Path.GetFullPath(OutputParent).TrimEnd('\\');
        string standard = Path.GetFullPath(Path.Combine(Folder.RootPath, PackageWriter.CollectionFolder)).TrimEnd('\\');
        if (!Directory.Exists(output)) return null;
        if (string.Equals(output, standard, StringComparison.OrdinalIgnoreCase)) return (output, false);
        try
        {
            // Files of someone else: "delete it" would be the wrong advice – another folder has to be chosen.
            if (!PackageWriter.IsOwnCollection(output) && Directory.EnumerateFileSystemEntries(output).Any()) return (output, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (output, true); }
        return IncludedMods.Select(m => PackageWriter.CollectionTarget(output, new PackageJob(m.Scan, m.Plans, m.RelativePath), Content))
            .Where(Directory.Exists).Select(p => ((string Path, bool Foreign)?)(p, false)).FirstOrDefault();
    }

    /// <summary>The run result, plus the note that the folder could not be read again afterwards.</summary>
    private static InfoMessage WithRereadHint(InfoMessage m) =>
        m with { Severity = m.Severity == Severity.Success ? Severity.Warning : m.Severity, Text = (m.Text + " " + Strings.Run_RereadNeeded).Trim() };

    /// <summary>True when the given folder is (still) the one shown and no other folder is being read.</summary>
    private bool StillShows(string root) =>
        !IsScanning && Folder is { } f && string.Equals(f.RootPath, root, StringComparison.OrdinalIgnoreCase);

    /// <summary>Result of checking the compressed textures after the run (appended to the result text).</summary>
    private static string CompressionText(CompressionCheckResult c) =>
        c.Problems.Count > 0 ? " " + Display.F(Strings.Run_CompressFailed, Display.Count(c.Problems.Count), string.Join("; ", c.Problems))
        : c.Checked > 0 ? " " + Display.F(Strings.Run_CompressChecked, Display.Count(c.Checked))
        : "";

    /// <summary>Replaces the textures in every ticked mod, one after the other, each with its own backup.</summary>
    private async Task RunReplaceMods()
    {
        var folder = Folder!;
        var candidates = IncludedMods.Where(m => m.HasChanges).ToList();
        var skipped = candidates.Where(m => m.HasBackup).ToList();
        var todo = candidates.Except(skipped).ToList();
        if (todo.Count == 0) { Show(Strings.Dlg_NothingToReplace, MessageBoxImage.Information); return; }

        // Fixed now: plans and backup folders as confirmed below (settings cannot change them during the run).
        var work = todo.Select(m => (Mod: m, Plans: m.Plans, Root: BackupRootFor(m.Scan.RootPath))).ToList();
        var roots = work.Select(w => w.Root).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string skipText = skipped.Count > 0 ? Environment.NewLine + Environment.NewLine + Display.F(Strings.Dlg_SkipReduced, Display.Count(skipped.Count)) : "";
        if (!Ask(Display.F(Strings.Dlg_ConfirmReplaceMods, Display.Count(todo.Count), Display.Count(todo.Sum(m => m.Changing)),
                Environment.NewLine, string.Join(Environment.NewLine, roots), skipText))) return;
        RememberBackupRoots(roots);

        var cts = _runCancel = new CancellationTokenSource();
        IsRunning = true;
        RunMessage = null;
        StartProgress(true);
        var weights = work.Select(w => WorkWeight(w.Mod.Scan, w.Plans, completeCopy: false)).ToList();
        bool reports = WriteReports;
        string rules = RulesDescription();
        int ok = 0, replaced = 0;
        long before = 0, after = 0;
        var failed = new List<string>();
        bool cancelled = false;
        var compression = CompressionCheckResult.None;

        try
        {
            for (int i = 0; i < work.Count; i++)
            {
                var (mod, plans, root) = work[i];
                var progress = ItemProgress(weights, i, mod.Title);
                try
                {
                    var r = await Task.Run(() => PackageReplacer.Replace(mod.Scan, plans, root, rules, progress, cts.Token, reports), cts.Token);
                    ok++; replaced += r.Replaced; before += r.TextureBytesBefore; after += r.TextureBytesAfter;
                    compression = compression.Add(r.Compression);
                }
                catch (OperationCanceledException) { cancelled = true; break; }
                catch (Exception ex) when (IsRunError(ex)) { failed.Add($"{mod.Title} ({ex.Message})"); }
            }
        }
        finally { IsRunning = false; }

        string text = Display.F(Strings.Run_ReplacedMods_Text, Display.Count(ok), Display.Count(replaced), Display.Bytes(before), Display.Bytes(after), string.Join("; ", roots));
        if (skipped.Count > 0) text += " " + Display.F(Strings.Run_ReplacedSkipped, string.Join(", ", skipped.Select(m => m.Title)));
        if (failed.Count > 0) text += " " + Display.F(Strings.Run_ReplacedFailed, string.Join("; ", failed));
        if (cancelled) text += " " + Strings.Run_CancelledMods;
        text += CompressionText(compression);
        var message = new InfoMessage(failed.Count > 0 || compression.Problems.Count > 0 ? Severity.Error : cancelled ? Severity.Info : Severity.Success,
            cancelled ? (ok > 0 ? Strings.Run_CancelledPartial : Strings.Run_Cancelled) : Strings.Run_Replaced_Title, text);

        BackupsChanged?.Invoke();
        bool reread = await OpenAsync(folder.RootPath);
        if (!StillShows(folder.RootPath)) return;
        RunMessage = reread ? message : WithRereadHint(message);
        RunFinished = ok > 0 || !reread;
        _setStatus(Display.F(Strings.Run_ReplacedStatus, Display.Count(replaced), Display.Bytes(before), Display.Bytes(after)));
    }

    /// <summary>One mod, replace without backup: the originals are overwritten for good.</summary>
    private async Task RunOverwrite()
    {
        if (Scan is null || Folder is null) return;
        if (ActiveBackup is { } existing)
        {
            // Overwriting would leave a backup that no longer fits: start from the originals, and the backup is used up.
            if (!Ask(Display.F(Strings.Dlg_OverwriteHasBackup, Display.DateTime(existing.Created), Environment.NewLine), MessageBoxImage.Warning)) return;
            if (await RestoreAsync(existing, askFirst: false) != true) return;
            string restored = Folder.RootPath;
            if (!await OpenAsync(restored, keepChoices: true) || !StillShows(restored) || Scan is null || !HasChanges) return;
        }

        var scan = Scan;
        var plans = _plans;
        if (!Ask(Display.F(Strings.Dlg_ConfirmOverwrite, Display.Count(plans.Count(p => p.ChangesFile)), Environment.NewLine, scan.RootPath), MessageBoxImage.Warning)) return;

        var cts = _runCancel = new CancellationTokenSource();
        IsRunning = true;
        RunMessage = null;
        LastOutputPackage = null;
        StartProgress(false);
        string rules = RulesDescription();
        var progress = ItemProgress([1.0], 0, scan.Title);
        var roots = KnownBackupRoots();
        bool done = false;
        InfoMessage? message;
        string status;
        try
        {
            bool reports = WriteReports;
            var result = await Task.Run(() => PackageReplacer.Overwrite(scan, plans, rules, progress, cts.Token, reports, roots), cts.Token);
            done = true;
            message = new InfoMessage(result.Compression.Problems.Count > 0 ? Severity.Error : Severity.Success, Strings.Run_Overwritten_Title,
                Display.F(Strings.Run_Overwritten_Text, Display.Count(result.Replaced), Display.Bytes(result.TextureBytesBefore), Display.Bytes(result.TextureBytesAfter))
                + CompressionText(result.Compression));
            status = Display.F(Strings.Run_OverwrittenStatus, Display.Count(result.Replaced), Display.Bytes(result.TextureBytesBefore), Display.Bytes(result.TextureBytesAfter));
        }
        catch (OperationCanceledException)
        {
            message = new InfoMessage(Severity.Info, Strings.Run_Cancelled, Strings.Run_OverwriteCancelled);
            status = Strings.Run_Cancelled;
        }
        catch (Exception ex) when (IsRunError(ex))
        {
            done = ex is IOException && ex.InnerException is not null;   // failed half-way during the swap: the package changed
            message = new InfoMessage(Severity.Error, Strings.Run_Failed_Title, ex.Message);
            status = Strings.Run_Failed_Title + " " + ex.Message;
        }
        finally
        {
            IsRunning = false;
        }

        string shown = Folder.RootPath;
        bool reread = await OpenAsync(shown);
        if (!StillShows(shown)) return;
        RunMessage = reread ? message : WithRereadHint(message);
        RunFinished = done || !reread;
        _setStatus(status);
    }

    /// <summary>Many mods, replace without backup, one after the other. Mods with a backup are skipped.</summary>
    private async Task RunOverwriteMods()
    {
        var folder = Folder!;
        var candidates = IncludedMods.Where(m => m.HasChanges).ToList();
        var skipped = candidates.Where(m => m.HasBackup).ToList();
        var todo = candidates.Except(skipped).ToList();
        if (todo.Count == 0) { Show(Strings.Dlg_NothingToOverwrite, MessageBoxImage.Information); return; }

        var work = todo.Select(m => (Mod: m, Plans: m.Plans)).ToList();
        string skipText = skipped.Count > 0 ? Environment.NewLine + Environment.NewLine + Display.F(Strings.Dlg_OverwriteSkipBackup, Display.Count(skipped.Count)) : "";
        if (!Ask(Display.F(Strings.Dlg_ConfirmOverwriteMods, Display.Count(todo.Count), Display.Count(todo.Sum(m => m.Changing)), Environment.NewLine, skipText),
                MessageBoxImage.Warning)) return;

        var cts = _runCancel = new CancellationTokenSource();
        IsRunning = true;
        RunMessage = null;
        StartProgress(true);
        var weights = work.Select(w => WorkWeight(w.Mod.Scan, w.Plans, completeCopy: false)).ToList();
        bool reports = WriteReports;
        string rules = RulesDescription();
        var roots = KnownBackupRoots();
        int ok = 0, replaced = 0;
        long before = 0, after = 0;
        var failed = new List<string>();
        bool cancelled = false, changedAny = false;
        var compression = CompressionCheckResult.None;

        try
        {
            for (int i = 0; i < work.Count; i++)
            {
                var (mod, plans) = work[i];
                var progress = ItemProgress(weights, i, mod.Title);
                try
                {
                    var r = await Task.Run(() => PackageReplacer.Overwrite(mod.Scan, plans, rules, progress, cts.Token, reports, roots), cts.Token);
                    ok++; replaced += r.Replaced; before += r.TextureBytesBefore; after += r.TextureBytesAfter;
                    compression = compression.Add(r.Compression);
                }
                catch (OperationCanceledException) { cancelled = true; break; }
                catch (Exception ex) when (IsRunError(ex))
                {
                    if (ex is IOException && ex.InnerException is not null) changedAny = true;
                    failed.Add($"{mod.Title} ({ex.Message})");
                }
            }
        }
        finally { IsRunning = false; }

        string text = Display.F(Strings.Run_OverwrittenMods_Text, Display.Count(ok), Display.Count(replaced), Display.Bytes(before), Display.Bytes(after));
        if (skipped.Count > 0) text += " " + Display.F(Strings.Run_OverwriteSkipped, string.Join(", ", skipped.Select(m => m.Title)));
        if (failed.Count > 0) text += " " + Display.F(Strings.Run_ReplacedFailed, string.Join("; ", failed));
        if (cancelled) text += " " + Strings.Run_OverwriteCancelledMods;
        text += CompressionText(compression);
        var message = new InfoMessage(failed.Count > 0 || compression.Problems.Count > 0 ? Severity.Error : cancelled ? Severity.Info : Severity.Success,
            cancelled ? (ok > 0 ? Strings.Run_CancelledPartial : Strings.Run_Cancelled) : Strings.Run_Overwritten_Title, text);

        bool reread = await OpenAsync(folder.RootPath);
        if (!StillShows(folder.RootPath)) return;
        RunMessage = reread ? message : WithRereadHint(message);
        RunFinished = ok > 0 || changedAny || !reread;
        _setStatus(Display.F(Strings.Run_OverwrittenStatus, Display.Count(replaced), Display.Bytes(before), Display.Bytes(after)));
    }

    private static void RememberBackupRoots(IEnumerable<string> roots)
    {
        var settings = SettingsService.Load();
        bool changed = false;
        foreach (string root in roots)
            if (!settings.BackupRoots.Contains(root, StringComparer.OrdinalIgnoreCase)) { settings.BackupRoots.Add(root); changed = true; }
        if (changed) SettingsService.Save(settings);
    }

    private static bool IsRunError(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidOperationException
        or Core.Textures.TextureFormatException or Core.Textures.TextureVerificationException or Core.Textures.TextureTimeoutException;

    private bool CanRestore() => HasActiveBackup && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task Restore()
    {
        if (Folder is null || IsRunning) return;
        if (ActiveBackup is { } b)
        {
            if (await RestoreAsync(b, askFirst: true) is null) return;   // not done: nothing to read again
        }
        else
        {
            var mods = Mods.Where(m => m.ActiveBackup is not null).ToList();
            if (mods.Count == 0) return;
            var running = SimulatorCheck.Running();
            if (running.Count > 0) { Show(Display.F(Strings.Dlg_SimRunning, string.Join(", ", running)), MessageBoxImage.Warning); return; }
            if (!Ask(Display.F(Strings.Dlg_ConfirmRestoreMods, Display.Count(mods.Count), Environment.NewLine))) return;
            int done = 0, partial = 0;
            var failed = new List<string>();
            IsRestoring = true;
            IsRunning = true;
            try
            {
                foreach (var m in mods)
                {
                    _setStatus(Display.F(Strings.Restore_RunningMod, done + 1, mods.Count, m.Title));
                    try
                    {
                        var r = await Task.Run(() => PackageReplacer.Restore(m.ActiveBackup!));
                        done++;
                        if (!r.BackupRemoved) partial++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { failed.Add($"{m.Title} ({ex.Message})"); }
                }
            }
            finally
            {
                IsRunning = false;
                IsRestoring = false;
                BackupsChanged?.Invoke();
            }
            string text = Display.F(Strings.Restore_DoneMods_Text, Display.Count(done));
            if (partial > 0) text += " " + Display.F(Strings.Restore_PartialMods, Display.Count(partial));
            if (failed.Count > 0) text += " " + Display.F(Strings.Run_ReplacedFailed, string.Join("; ", failed));
            RunMessage = new InfoMessage(failed.Count > 0 || partial > 0 ? Severity.Warning : Severity.Success, Strings.Restore_Done_Title, text);
            _setStatus(Strings.Restore_Done_Title + " " + text);
        }
        await RescanKeepingMessage();
    }

    /// <summary>Reads the open folder again (after restore/replace) without losing the result message.</summary>
    public async Task RescanKeepingMessage()
    {
        if (Folder is null || IsRunning) return;
        var message = RunMessage;
        string shown = Folder.RootPath;
        await OpenAsync(shown);
        if (StillShows(shown)) RunMessage = message;
    }

    /// <summary>
    /// Puts the originals back. Returns true when the package is complete again, false when the restore ran but
    /// failed or was partial, and null when it did not run (a run is going, the simulator runs, or the user said no).
    /// </summary>
    public async Task<bool?> RestoreAsync(BackupInfo backup, bool askFirst)
    {
        if (IsRunning) { Show(Strings.Dlg_BusyRunning, MessageBoxImage.Information); return null; }
        var running = SimulatorCheck.Running();
        if (running.Count > 0) { Show(Display.F(Strings.Dlg_SimRunning, string.Join(", ", running)), MessageBoxImage.Warning); return null; }
        if (askFirst && !Ask(Display.F(Strings.Dlg_ConfirmRestore, backup.Title, Display.DateTime(backup.Created), Environment.NewLine))) return null;

        IsRestoring = true;
        IsRunning = true;
        _setStatus(Strings.Restore_Running);
        try
        {
            var result = await Task.Run(() => PackageReplacer.Restore(backup));
            var msg = result.BackupRemoved
                ? new InfoMessage(Severity.Success, Strings.Restore_Done_Title, Display.F(Strings.Restore_Done_Text, Display.Count(result.Restored)))
                : new InfoMessage(Severity.Warning, Strings.Restore_Done_Title, Display.F(Strings.Restore_Partial_Text, Display.Count(result.Restored), Display.Count(result.Skipped.Count)));
            RunMessage = msg;
            _setStatus(msg.Title + " " + msg.Text);
            return result.BackupRemoved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            RunMessage = new InfoMessage(Severity.Error, Strings.Restore_Failed_Title, ex.Message);
            _setStatus(Strings.Restore_Failed_Title + " " + ex.Message);
            return false;
        }
        finally
        {
            IsRunning = false;
            IsRestoring = false;
            BackupsChanged?.Invoke();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task Run()
    {
        if (Scan is null || Folder is not { } folder) return;
        UpdateOutputBlocked();   // the output folder may have been deleted or created in Explorer since the last look
        var missing = MissingSettings();
        if (missing.Count > 0)
        {
            RunMessage = _missingMessage = MissingMessage(missing);
            return;
        }
        if (IsReplaceMode) { await RunReplace(); return; }
        if (IsMulti) { await RunCopyMods(); return; }

        var jobs = new List<PackageJob> { new(Scan, _plans, "") };
        var options = new ConversionOptions(OutputParent, Content, WriteReport: WriteReports);
        var check = PackageWriter.CheckAll(folder.Name, folder.RootPath, jobs, options);

        if (check.InsideSource) { Show(Strings.Dlg_InsideSource, MessageBoxImage.Warning); return; }
        if (check.Exists && !check.ExistsFromDownScaler) { Show(Display.F(Strings.Dlg_ExistsForeign, Environment.NewLine, check.OutputRoot), MessageBoxImage.Warning); return; }
        if (!check.EnoughSpace) { Show(Display.F(Strings.Dlg_NoSpace, Display.Bytes(check.RequiredBytes), Display.Bytes(check.FreeBytes ?? 0)), MessageBoxImage.Warning); return; }
        if (check.LooksLikeCommunityFolder && Content == OutputContent.CompletePackage && !Ask(Display.F(Strings.Dlg_Community, Environment.NewLine))) return;
        if (check.Exists)
        {
            if (!Ask(Display.F(Strings.Dlg_Exists, Environment.NewLine, check.OutputRoot))) return;
            options = options with { OverwriteExisting = true };
        }

        var cts = _runCancel = new CancellationTokenSource();
        IsRunning = true;
        RunMessage = null;
        StartProgress(false);
        var plans = jobs.SelectMany(j => j.Plans).ToList();
        var progress = ItemProgress([1.0], 0, Scan.Title);

        try
        {
            var result = await Task.Run(() => PackageWriter.WriteAll(folder.Name, folder.RootPath, jobs, options, progress, cts.Token), cts.Token);
            LastOutputPackage = result.PackageDirectory;
            string text = Display.F(Content == OutputContent.AddOnMod ? Strings.Run_Done_TextAddOn : Strings.Run_Done_Text,
                Display.Count(plans.Count(p => p.IsLossless)), Display.Count(plans.Count(p => p.ChangesFile && !p.IsLossless)),
                Display.Bytes(result.TextureBytesBefore), Display.Bytes(result.TextureBytesAfter), result.PackageDirectory)
                + CompressionText(result.Compression);
            RunMessage = new InfoMessage(result.Compression.Problems.Count > 0 ? Severity.Error : Severity.Success, Strings.Run_Done_Title, text);
            RunFinished = true;
            _setStatus(Display.F(Strings.Run_DoneStatus, Display.Count(result.Reduced), Display.Bytes(result.TextureBytesBefore), Display.Bytes(result.TextureBytesAfter)));
        }
        catch (OperationCanceledException)
        {
            RunMessage = new InfoMessage(Severity.Info, Strings.Run_Cancelled, "");
            _setStatus(Strings.Run_Cancelled);
        }
        catch (Exception ex) when (IsRunError(ex))
        {
            RunMessage = new InfoMessage(Severity.Error, Strings.Run_Failed_Title, ex.Message);
            _setStatus(Strings.Run_Failed_Title + " " + ex.Message);
        }
        finally
        {
            IsRunning = false;
            UpdateOutputText();
        }
    }

    /// <summary>Copies every ticked mod with changes into the output folder under its original name (same subfolders).</summary>
    private async Task RunCopyMods()
    {
        string output = OutputParent;
        var items = IncludedMods.Where(m => m.HasChanges)
            .Select(m => (Mod: m, Job: new PackageJob(m.Scan, m.Plans, m.RelativePath), Options: new ConversionOptions(output, Content, WriteReport: WriteReports)))
            .ToList();
        if (items.Count == 0) return;
        var checks = items.Select(i => PackageWriter.CheckInto(output, i.Job, i.Options.Content)).ToList();

        if (checks.Any(c => c.InsideSource)) { Show(Strings.Dlg_InsideSource, MessageBoxImage.Warning); return; }
        if (checks.FirstOrDefault(c => c.Exists && !c.ExistsFromDownScaler) is { } foreign)
        { Show(Display.F(Strings.Dlg_ExistsForeign, Environment.NewLine, foreign.OutputRoot), MessageBoxImage.Warning); return; }
        long required = checks.Sum(c => c.RequiredBytes);
        if (checks.Select(c => c.FreeBytes).Where(f => f is not null).Min() is long free && free < required + 64L * 1024 * 1024)
        { Show(Display.F(Strings.Dlg_NoSpace, Display.Bytes(required), Display.Bytes(free)), MessageBoxImage.Warning); return; }
        if (Content == OutputContent.CompletePackage && checks.Any(c => c.LooksLikeCommunityFolder) && !Ask(Display.F(Strings.Dlg_Community, Environment.NewLine))) return;
        int existing = checks.Count(c => c.Exists);
        if (existing > 0 && !Ask(Display.F(Strings.Dlg_ExistsMods, Display.Count(existing), Environment.NewLine))) return;

        var cts = _runCancel = new CancellationTokenSource();
        IsRunning = true;
        RunMessage = null;
        StartProgress(true);
        bool complete = Content == OutputContent.CompletePackage;
        var weights = items.Select(i => WorkWeight(i.Mod.Scan, i.Mod.Plans, complete)).ToList();
        int ok = 0, lossless = 0, resampled = 0;
        long before = 0, after = 0;
        var failed = new List<string>();
        bool cancelled = false;
        var compression = CompressionCheckResult.None;

        try
        {
            for (int i = 0; i < items.Count; i++)
            {
                var (mod, job, options) = items[i];
                options = options with { OverwriteExisting = checks[i].Exists };
                var progress = ItemProgress(weights, i, mod.Title);
                try
                {
                    var plans = job.Plans;   // as captured at the start
                    var r = await Task.Run(() => PackageWriter.WriteInto(output, job, options, progress, cts.Token), cts.Token);
                    ok++; before += r.TextureBytesBefore; after += r.TextureBytesAfter;
                    compression = compression.Add(r.Compression);
                    lossless += plans.Count(p => p.IsLossless);
                    resampled += plans.Count(p => p.ChangesFile && !p.IsLossless);
                }
                catch (OperationCanceledException) { cancelled = true; break; }
                catch (Exception ex) when (IsRunError(ex)) { failed.Add($"{mod.Title} ({ex.Message})"); }
            }
        }
        finally { IsRunning = false; }
        LastOutputPackage = output;
        RunFinished = ok > 0;
        UpdateOutputText();

        string text = Display.F(Content == OutputContent.AddOnMod ? Strings.Run_DoneModsTextAddOn : Strings.Run_DoneModsText, Display.Count(ok), Display.Count(lossless), Display.Count(resampled),
            Display.Bytes(before), Display.Bytes(after), output);
        if (failed.Count > 0) text += " " + Display.F(Strings.Run_ReplacedFailed, string.Join("; ", failed));
        if (cancelled) text += " " + Strings.Run_CancelledCopy;
        text += CompressionText(compression);
        RunMessage = new InfoMessage(failed.Count > 0 || compression.Problems.Count > 0 ? Severity.Error : cancelled ? Severity.Info : Severity.Success,
            cancelled ? (ok > 0 ? Strings.Run_CancelledPartial : Strings.Run_Cancelled) : Strings.Run_Done_Title, text);
        _setStatus(Display.F(Strings.Run_DoneStatus, Display.Count(lossless + resampled), Display.Bytes(before), Display.Bytes(after)));
    }

    [RelayCommand]
    private void CancelRun() => _runCancel?.Cancel();

    [RelayCommand]
    private void OpenOutput()
    {
        string? path = IsOverwriteMode ? Folder?.RootPath
            : IsReplaceMode
            ? ActiveBackup?.Directory ?? BackupRoot.Split("; ").FirstOrDefault(Directory.Exists)
            : LastOutputPackage ?? (Folder is null ? null : IsMulti ? OutputParent : OutputRoot);
        if (path is not null && Directory.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        else if ((Directory.Exists(OutputParent) ? OutputParent : Path.GetDirectoryName(OutputParent)) is { } fallback && Directory.Exists(fallback))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{fallback}\"") { UseShellExecute = true });
    }

    private static void Show(string text, MessageBoxImage image) =>
        MessageBox.Show(Application.Current.MainWindow, text, Strings.Dlg_Title, MessageBoxButton.OK, image);

    private static bool Ask(string text, MessageBoxImage image = MessageBoxImage.Question) =>
        MessageBox.Show(Application.Current.MainWindow, text, Strings.Dlg_Title, MessageBoxButton.YesNo, image, MessageBoxResult.No) == MessageBoxResult.Yes;

    private bool Matches(TextureRowViewModel r)
    {
        // A mod chosen in the filter is shown even when it is unticked; otherwise unticked mods are hidden.
        if (SelectedModFilter?.Mod is { } mod) { if (r.Mod != mod) return false; }
        else if (r.Mod is { IsIncluded: false }) return false;
        bool filter = SelectedFilter.Value switch
        {
            TextureFilter.Changing => r.Plan?.ChangesFile == true,
            TextureFilter.Unchanged => r.Plan?.ChangesFile == false,
            TextureFilter.WithoutMipmaps => r.Entry.IsUsable && !r.Entry.Info!.HasMipmaps,
            TextureFilter.Problems => r.HasProblem,
            TextureFilter.Overridden => r.Plan is { } p && (p.IsOverride || p.IsCategoryOverride),
            _ => true,
        };
        if (!filter) return false;
        if (string.IsNullOrWhiteSpace(SearchText)) return true;
        string q = SearchText.Trim();
        return r.Entry.RelativePath.Contains(q, StringComparison.OrdinalIgnoreCase)
               || (r.Mod?.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private void RefreshList()
    {
        TexturesView.Refresh();
        int shown = TexturesView.Cast<object>().Count();
        ListSummary = Display.F(Strings.List_Summary, Display.Count(shown), Display.Count(Textures.Count));
    }
}

/// <summary>One mod in a folder with many mods: tick to include it, and what the current rules would save.</summary>
public sealed partial class ModRowViewModel : ObservableObject
{
    private readonly Action _includedChanged;
    private readonly PackageAnalysis _analysis;

    public ModRowViewModel(FolderPackage package, BackupInfo? activeBackup, Action includedChanged)
    {
        Package = package;
        ActiveBackup = activeBackup;
        _includedChanged = includedChanged;
        _analysis = PackageAnalysis.From(package.Scan);
        Location = package.IsLinked ? Display.F(Strings.Mods_Linked, BackupStore.RealPath(package.Scan.RootPath)) : package.RelativePath;
    }

    public FolderPackage Package { get; }
    public PackageScan Scan => Package.Scan;
    public string RelativePath => Package.RelativePath;
    public bool IsLinked => Package.IsLinked;
    public BackupInfo? ActiveBackup { get; }
    public bool HasBackup => ActiveBackup is not null;
    public string Title => Scan.Title;
    public string Location { get; }
    public string Simulator => Display.PackageFormat(Scan.Simulator);
    public string TextureCount => Display.Count(Scan.Textures.Count);

    [ObservableProperty] private bool isIncluded = true;
    partial void OnIsIncludedChanged(bool value) { if (!_silent) _includedChanged(); }

    private bool _silent;
    public void SetIncludedSilently(bool value) { _silent = true; IsIncluded = value; _silent = false; }

    public IReadOnlyList<TexturePlan> Plans { get; private set; } = [];
    public int Changing { get; private set; }
    public bool HasChanges => Changing > 0;
    public long BytesBefore { get; private set; }
    public long BytesAfter { get; private set; }
    public long SavedBytes => BytesBefore - BytesAfter;

    [ObservableProperty] private string before = "";
    [ObservableProperty] private string after = "";
    [ObservableProperty] private string saved = "";
    [ObservableProperty] private double savedFraction;
    [ObservableProperty] private string hints = "";

    public void Apply(IReadOnlyList<TexturePlan> plans)
    {
        Plans = plans;
        Changing = plans.Count(p => p.ChangesFile);
        BytesBefore = plans.Sum(p => p.Texture.FileLength);
        BytesAfter = plans.Sum(p => p.NewBytes);
        Before = Display.Bytes(BytesBefore);
        After = Display.Bytes(BytesAfter);
        Saved = SavedBytes <= 0 ? "–" : $"{Display.Bytes(SavedBytes)} · −{Math.Round((double)SavedBytes / Math.Max(1, BytesBefore) * 100)} %";
        var h = new List<string>();
        if (HasBackup) h.Add(Strings.Chip_Reduced);
        if (_analysis.WithoutMipmaps > 0) h.Add(Display.F(Strings.Mods_HintNoMips, _analysis.WithoutMipmaps));
        if (_analysis.Uncompressed > 0) h.Add(Display.F(Strings.Mods_HintUncompressed, _analysis.Uncompressed));
        if (_analysis.Unsupported > 0) h.Add(Display.F(Strings.Mods_HintUnsupported, _analysis.Unsupported));
        if (Scan.NestedPackages.Count > 0) h.Add(Strings.Mods_HintNested);
        if (_analysis.OversizedThumbnails.Count > 0) h.Add(Strings.Mods_HintThumbs);
        Hints = string.Join(" · ", h);
        OnPropertyChanged(nameof(SavedBytes));
    }
}

public sealed partial class TextureRowViewModel(TextureEntry entry, ModRowViewModel? mod = null) : ObservableObject
{
    public TextureEntry Entry { get; } = entry;

    /// <summary>The mod the texture belongs to (only when a folder with many mods is open).</summary>
    public ModRowViewModel? Mod { get; } = mod;
    public string Name { get; } = TextureClassifier.BaseName(entry.Name);
    public string Folder { get; } = entry.Directory;
    public string Category { get; } = Display.Category(entry.Category);
    public string Role { get; } = Display.Role(entry.Role);
    public string Format { get; } = entry.Info is null ? "–"
        : Display.Format(entry.Info.Format) + (entry.IsSrgb ? " · sRGB" : " · linear") + (entry.Info.IsPacked ? " · " + Strings.Format_Packed : "");
    public string Resolution { get; } = entry.Info is null ? "–" : Display.Resolution(entry.Info.Width, entry.Info.Height);
    public int SortSide { get; } = entry.Info?.MaxSide ?? 0;
    public string Mipmaps { get; } = entry.Info is null ? "–" : entry.Info.HasMipmaps ? entry.Info.MipCount.ToString(Display.Culture) : Strings.Mipmaps_None;
    public string Size { get; } = Display.Bytes(entry.FileLength);
    public long SortBytes { get; } = entry.FileLength;
    /// <summary>Unreadable texture (an empty file is no problem: it is simply taken over).</summary>
    public bool HasProblem { get; } = !entry.IsUsable && entry.FileLength > 0;
    public string Note { get; } = entry.Problem
        ?? (entry.Info?.ExtensionMismatch == true ? Display.F(Strings.Note_ExtensionMismatch, entry.Info.Container.ToString().ToUpperInvariant()) : "");

    /// <summary>Path shown as tooltip: with many mods the mod folder comes first.</summary>
    public string ToolTipPath { get; } = mod is null ? entry.RelativePath : Path.Combine(mod.RelativePath, entry.RelativePath);

    /// <summary>Second line under the name: mod (with many mods), category (as used by the rules) and format.</summary>
    [ObservableProperty] private string subtitle = "";

    /// <summary>The user set a target or category for this texture.</summary>
    [ObservableProperty] private bool hasOverride;

    /// <summary>"8K · 8192² · 14 Mipmaps".</summary>
    public string ResolutionText { get; } = entry.Info is null ? "–"
        : $"{Display.Resolution(entry.Info.Width, entry.Info.Height)}{Environment.NewLine}{(entry.Info.HasMipmaps ? Display.F(Strings.List_MipCount, entry.Info.MipCount) : Strings.List_NoMips)}";

    public TexturePlan? Plan { get; private set; }
    [ObservableProperty] private string target = "";
    [ObservableProperty] private string method = "";
    [ObservableProperty] private Severity methodSeverity;
    [ObservableProperty] private string newSize = "";
    [ObservableProperty] private string sizeChange = "";

    public void Apply(TexturePlan plan)
    {
        Plan = plan;
        Target = plan.Target == TargetRules.Original ? Strings.Target_Original : Display.SizeClass(plan.Target);
        string category = Display.Category(plan.Category);
        string modPrefix = Mod is null ? "" : Mod.Title + " · ";
        Subtitle = $"{modPrefix}{(plan.IsCategoryOverride ? Display.F(Strings.Category_Changed, category) : category)} · {Format}";
        HasOverride = plan.IsOverride || plan.IsCategoryOverride;
        (Method, MethodSeverity) = plan.Action switch
        {
            PlannedAction.ReduceLossless => ($"{Strings.Method_Lossless} → {Display.SizeClass(Math.Max(plan.NewWidth, plan.NewHeight))}", Severity.Success),
            PlannedAction.ReduceResample => (Display.F(Strings.Method_Resample, Display.SizeClass(Math.Max(plan.NewWidth, plan.NewHeight))), Severity.Warning),
            PlannedAction.Compress => (Display.F(Strings.Method_Compress, plan.OutputFormat), Severity.Warning),
            PlannedAction.KeepAlreadySmall => (Strings.Method_AlreadySmall, Severity.Info),
            PlannedAction.KeepRuleOriginal => (plan.IsOverride ? Strings.Target_Original : Strings.Method_Original, Severity.Info),
            PlannedAction.KeepPacked => (Strings.Method_PackedNoLevel, Severity.Info),
            _ when Entry.FileLength == 0 => (Strings.Method_Empty, Severity.Info),
            _ => (Strings.Method_Unsupported, Severity.Error),
        };
        NewSize = plan.ChangesFile ? $"{Display.Resolution(plan.NewWidth, plan.NewHeight)} · {Display.Bytes(plan.NewBytes)}" : "";
        OnPropertyChanged(nameof(Plan));
        SizeChange = plan.ChangesFile ? $"{Size}{Environment.NewLine}→ {Display.Bytes(plan.NewBytes)}" : Size;
    }
}
