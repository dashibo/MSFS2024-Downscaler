using System.Globalization;
using System.Text;
using DownScaler24K.Core.Packages;

namespace DownScaler24K.Core.Conversion;

/// <summary>Plain-text report written next to the converted package (not into it).</summary>
public static class ConversionReport
{
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    public static string Build(PackageScan scan, IReadOnlyList<TexturePlan> plans, string contentLine, string outputLine,
        string writtenPackageDir, DateTime started, IReadOnlyList<string> notes)
    {
        var sb = new StringBuilder();
        var reduced = plans.Where(p => p.ChangesFile).ToList();
        long before = plans.Sum(p => p.Texture.FileLength);
        long after = plans.Sum(p => p.ChangesFile ? new FileInfo(Path.Combine(writtenPackageDir, p.Texture.RelativePath)).Length : p.Texture.FileLength);

        sb.AppendLine("DownScaler24K – Bericht");
        sb.AppendLine(new string('=', 60));
        sb.AppendLine($"Erstellt:  {started.ToString("dd.MM.yyyy HH:mm:ss", De)} (Dauer {(DateTime.Now - started).TotalSeconds.ToString("0", De)} s)");
        sb.AppendLine($"Paket:     {scan.Title}");
        sb.AppendLine($"Quelle:    {scan.RootPath}");
        sb.AppendLine($"Ausgabe:   {outputLine}");
        sb.AppendLine($"Inhalt:    {contentLine}");
        sb.AppendLine();
        sb.AppendLine("Zusammenfassung");
        sb.AppendLine(new string('-', 60));
        sb.AppendLine($"Verkleinert, verlustfrei und Bit für Bit geprüft: {reduced.Count(p => p.IsLossless)}");
        int recoded = reduced.Count(p => p.Action == PlannedAction.ReduceResample);
        if (recoded > 0) sb.AppendLine($"Neu berechnet und neu komprimiert, geprüft: {recoded}");
        int compressed = reduced.Count(p => p.Action == PlannedAction.Compress);
        if (compressed > 0) sb.AppendLine($"Unkomprimiert → komprimiert, geprüft: {compressed}");
        foreach (var g in plans.Where(p => !p.ChangesFile).GroupBy(p => p.Action).OrderBy(g => g.Key))
            sb.AppendLine($"{ActionText(g.Key)}: {g.Count()}");
        sb.AppendLine($"Größe aller Texturen: {Bytes(before)} → {Bytes(after)} (−{(before == 0 ? 0 : (1 - (double)after / before) * 100).ToString("0", De)} %)");
        sb.AppendLine();

        if (notes.Count > 0)
        {
            sb.AppendLine("Hinweise");
            sb.AppendLine(new string('-', 60));
            foreach (string n in notes) sb.AppendLine("• " + n);
            sb.AppendLine();
        }

        sb.AppendLine("Texturen");
        sb.AppendLine(new string('-', 60));
        foreach (var p in plans.OrderBy(p => p.Texture.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            var i = p.Texture.Info;
            string dims = i is null ? "?" : $"{i.Width}×{i.Height}";
            string mips = p.ChangesFile && !p.IsLossless ? $", {(p.NewMipCount > 1 ? p.NewMipCount + " Mip-Stufen" : "ohne Mipmaps")}, {p.OutputFormat}" : "";
            string line = p.ChangesFile
                ? $"[{ActionText(p.Action)}] {dims} → {p.NewWidth}×{p.NewHeight}{mips}, {Bytes(p.Texture.FileLength)} → {Bytes(new FileInfo(Path.Combine(writtenPackageDir, p.Texture.RelativePath)).Length)}, geprüft"
                : $"[{ActionText(p.Action)}] {dims}, {Bytes(p.Texture.FileLength)}{(p.Texture.Problem is { } pr ? " – " + pr : "")}";
            sb.AppendLine($"{p.Texture.RelativePath}");
            sb.AppendLine($"    {line}; Ziel {Target(p.Target)}{(p.IsOverride ? " (eigene Einstellung)" : "")}{(p.IsCategoryOverride ? $"; Kategorie {p.Category} (geändert)" : "")}");
        }
        return sb.ToString();
    }

    public static string ActionText(PlannedAction a) => a switch
    {
        PlannedAction.ReduceLossless => "verkleinert, verlustfrei",
        PlannedAction.ReduceResample => "neu berechnet",
        PlannedAction.Compress => "komprimiert",
        PlannedAction.KeepAlreadySmall => "bereits klein genug",
        PlannedAction.KeepRuleOriginal => "Regel „Original“",
        _ => "nicht lesbar, unverändert",
    };

    private static string Target(int t) => t == TargetRules.Original ? "Original" : t >= 1024 ? $"{t / 1024}K" : t.ToString(De);

    private static string Bytes(long b) => b >= 1L << 30
        ? (b / (double)(1L << 30)).ToString("0.00", De) + " GB"
        : (b / 1048576.0).ToString("0.0", De) + " MB";
}
