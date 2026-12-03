using System.IO;
using System.Windows;
using System.Windows.Controls;
using DownScaler24K.App.Resources;
using DownScaler24K.App.Services;
using DownScaler24K.App.ViewModels;
using DownScaler24K.Core.Conversion;
using DownScaler24K.Core.Packages;

namespace DownScaler24K.App.Views;

public partial class PackageView : UserControl
{
    public PackageView() => InitializeComponent();

    private PackageViewModel? Vm => DataContext as PackageViewModel;

    private static string? DroppedFolder(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths && Directory.Exists(paths[0]) ? paths[0] : null;

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DroppedFolder(e) is null ? DragDropEffects.None : DragDropEffects.Link;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (DroppedFolder(e) is { } folder && Vm is { } vm)
            await vm.OpenAsync(folder);
    }

    /// <summary>Builds the right-click menu for the marked textures: own target or another category.</summary>
    private void OnGridContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var rows = TextureGrid.SelectedItems.OfType<TextureRowViewModel>().ToList();
        var menu = TextureGrid.ContextMenu;
        menu.Items.Clear();
        // No menu during a run or restore: the running job uses the plans it started with.
        if (Vm is not { } vm || rows.Count == 0 || vm.IsRunning) { e.Handled = true; return; }

        int maxSide = rows.Max(r => r.Entry.Info?.MaxSide ?? 0);
        menu.Items.Add(new MenuItem { Header = Display.F(Strings.Menu_TargetHeader, rows.Count), IsEnabled = false });
        menu.Items.Add(Item(Strings.Menu_UseRule, () => vm.SetTargetOverride(rows, null)));
        menu.Items.Add(new Separator());
        foreach (int step in TargetRules.Steps)
        {
            string title = step == TargetRules.Original ? Strings.Target_Original : Display.SizeClass(step);
            var item = Item(title, () => vm.SetTargetOverride(rows, step));
            item.IsEnabled = step == TargetRules.Original || step < maxSide;
            item.IsChecked = rows.All(r => r.Plan is { IsOverride: true } p && p.Target == step);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());

        var categories = new MenuItem { Header = Strings.Menu_Category };
        categories.Items.Add(Item(Strings.Menu_CategoryAuto, () => vm.SetCategoryOverride(rows, null)));
        categories.Items.Add(new Separator());
        foreach (var c in Enum.GetValues<TextureCategory>())
        {
            var item = Item(Display.Category(c), () => vm.SetCategoryOverride(rows, c));
            item.IsChecked = rows.All(r => r.Plan?.Category == c);
            categories.Items.Add(item);
        }
        menu.Items.Add(categories);
    }

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }
}
