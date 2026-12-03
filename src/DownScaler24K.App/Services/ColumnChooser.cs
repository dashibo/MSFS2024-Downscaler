using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using DownScaler24K.App.Resources;

namespace DownScaler24K.App.Services;

/// <summary>
/// Right-click on a DataGrid header: show or hide optional columns. Columns marked as optional via
/// <see cref="OptionalProperty"/> can be toggled; the choice is stored in the settings per grid.
/// Columns without the flag (the important ones) always stay visible.
/// </summary>
public static class ColumnChooser
{
    /// <summary>Attached on DataGrid: key under which the hidden columns are saved.</summary>
    public static readonly DependencyProperty KeyProperty =
        DependencyProperty.RegisterAttached("Key", typeof(string), typeof(ColumnChooser), new PropertyMetadata(null, OnKeyChanged));

    /// <summary>Attached on a column: "hidden" = optional and hidden by default, "shown" = optional and shown by default.</summary>
    public static readonly DependencyProperty OptionalProperty =
        DependencyProperty.RegisterAttached("Optional", typeof(string), typeof(ColumnChooser), new PropertyMetadata(null));

    /// <summary>Attached on a column: stable id used for saving (defaults to the header text).</summary>
    public static readonly DependencyProperty IdProperty =
        DependencyProperty.RegisterAttached("Id", typeof(string), typeof(ColumnChooser), new PropertyMetadata(null));

    public static void SetKey(DependencyObject o, string v) => o.SetValue(KeyProperty, v);
    public static string? GetKey(DependencyObject o) => (string?)o.GetValue(KeyProperty);
    public static void SetOptional(DependencyObject o, string v) => o.SetValue(OptionalProperty, v);
    public static string? GetOptional(DependencyObject o) => (string?)o.GetValue(OptionalProperty);
    public static void SetId(DependencyObject o, string v) => o.SetValue(IdProperty, v);
    public static string? GetId(DependencyObject o) => (string?)o.GetValue(IdProperty);

    private static void OnKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid) return;
        grid.Loaded += (_, _) => Apply(grid);
        var menu = new ContextMenu();
        menu.Opened += (_, _) => Fill(grid, menu);
        var headerStyle = new Style(typeof(DataGridColumnHeader), grid.TryFindResource(typeof(DataGridColumnHeader)) as Style);
        headerStyle.Setters.Add(new Setter(FrameworkElement.ContextMenuProperty, menu));
        headerStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, Strings.Columns_Hint));
        grid.ColumnHeaderStyle = headerStyle;
    }

    private static string Id(DataGridColumn c) => GetId(c) ?? c.Header?.ToString() ?? "";

    private static void Apply(DataGrid grid)
    {
        if (GetKey(grid) is not { } key) return;
        var saved = SettingsService.Load().VisibleColumns.GetValueOrDefault(key);
        foreach (var c in grid.Columns)
        {
            if (GetOptional(c) is not { } optional) continue;
            bool visible = saved is null ? optional == "shown" : saved.Contains(Id(c));
            c.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static void Fill(DataGrid grid, ContextMenu menu)
    {
        menu.Items.Clear();
        menu.Items.Add(new MenuItem { Header = Strings.Columns_Title, IsEnabled = false });
        foreach (var c in grid.Columns.Where(c => GetOptional(c) is not null))
        {
            var item = new MenuItem { Header = c.Header, IsCheckable = true, IsChecked = c.Visibility == Visibility.Visible };
            var column = c;
            item.Click += (_, _) =>
            {
                column.Visibility = item.IsChecked ? Visibility.Visible : Visibility.Collapsed;
                Save(grid);
            };
            menu.Items.Add(item);
        }
    }

    private static void Save(DataGrid grid)
    {
        if (GetKey(grid) is not { } key) return;
        var settings = SettingsService.Load();
        settings.VisibleColumns[key] = grid.Columns.Where(c => GetOptional(c) is not null && c.Visibility == Visibility.Visible).Select(Id).ToList();
        SettingsService.Save(settings);
    }
}
