using System.Windows;

namespace DownScaler24K.App.Views;

/// <summary>Small dialog that asks for a name (e.g. for a custom preset).</summary>
public partial class NameDialog : Window
{
    private NameDialog(string title, string prompt, string initial)
    {
        InitializeComponent();
        Title = title;
        Prompt.Text = prompt;
        Input.Text = initial;
        Input.TextChanged += (_, _) => Error.Visibility = Visibility.Collapsed;
        Loaded += (_, _) => { Input.Focus(); Input.SelectAll(); };
    }

    public static string? Ask(string title, string prompt, string initial = "")
    {
        var dlg = new NameDialog(title, prompt, initial) { Owner = Application.Current.MainWindow };
        return dlg.ShowDialog() == true ? dlg.Input.Text.Trim() : null;
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Input.Text)) { Error.Visibility = Visibility.Visible; return; }
        DialogResult = true;
    }
}
