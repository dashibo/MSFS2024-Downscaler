using System.IO;
using System.Windows;
using System.Windows.Interop;
using DownScaler24K.App.Resources;
using DownScaler24K.App.ViewModels;

namespace DownScaler24K.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        StateChanged += (_, _) => UpdateWindowState();
        // Back from Explorer: an output folder deleted or created there must show (or clear) the red notice at once.
        Activated += (_, _) => (DataContext as MainViewModel)?.Package.RefreshOutputState();
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
        UpdateWindowState();
    }

    /// <summary>A package folder passed on the command line (or dropped onto the exe) is opened right away.</summary>
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        string[] args = Environment.GetCommandLineArgs();
        if (DataContext is not MainViewModel vm) return;
        _ = vm.Updates.CheckAtStartupAsync();   // only when switched on in the settings, at most about once a day
        if (args.Length > 1 && Directory.Exists(args[1]))
            await vm.Package.OpenAsync(args[1]);
    }

    /// <summary>
    /// Closing in the middle of a run (above all while originals are being replaced) could leave an add-on half done,
    /// so the window stays open until the work is finished or cancelled.
    /// </summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (Services.BusyMarker.IsBusy)
        {
            e.Cancel = true;
            MessageBox.Show(this, Strings.Dlg_BusyRunning, Strings.Dlg_Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        base.OnClosing(e);
    }

    // ---- Own caption buttons ----

    private void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnMaximizeRestore(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void OnClose(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void ToggleMaximize()
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    /// <summary>
    /// Glyph and tooltip of the maximise button; when maximised, the window is larger than the screen by the
    /// resize border on every side, so the content is moved in by that much (otherwise the buttons are cut off).
    /// </summary>
    private void UpdateWindowState()
    {
        bool max = WindowState == WindowState.Maximized;
        MaxButton.Content = max ? "" : "";
        string tip = max ? Strings.Window_Restore : Strings.Window_Maximize;
        MaxButton.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(MaxButton, tip);
        if (!max) { Root.Margin = new Thickness(0); return; }
        // Resize border plus the invisible "padded border" Windows adds since Vista (pixels → device-independent units).
        double padded = GetSystemMetrics(SmCxPaddedBorder) / System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        var b = SystemParameters.WindowResizeBorderThickness;
        Root.Margin = new Thickness(b.Left + padded, b.Top + padded, b.Right + padded, b.Bottom + padded);
    }

    private const int SmCxPaddedBorder = 92;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    // Windows 11 shows the snap layouts when the pointer rests on the maximise button. That only works if Windows
    // treats the area as its own maximise button (HTMAXBUTTON), so the button's mouse handling is done here.
    private const int WmNcHitTest = 0x0084, WmNcMouseMove = 0x00A0, WmNcLButtonDown = 0x00A1, WmNcLButtonUp = 0x00A2, WmNcMouseLeave = 0x02A2;
    private const int HtMaxButton = 9;
    private bool _maxPressed;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmNcHitTest:
                if (IsOverMaxButton(lParam))
                {
                    MaxButton.Tag = _maxPressed ? "pressed" : "hot";
                    handled = true;
                    return HtMaxButton;
                }
                ClearMaxButton();
                break;
            case WmNcLButtonDown when wParam.ToInt32() == HtMaxButton:
                _maxPressed = true;
                MaxButton.Tag = "pressed";
                handled = true;
                break;
            case WmNcLButtonUp when wParam.ToInt32() == HtMaxButton:
                bool click = _maxPressed;
                _maxPressed = false;
                MaxButton.Tag = "hot";
                handled = true;
                if (click) Dispatcher.BeginInvoke(new Action(ToggleMaximize));
                break;
            case WmNcMouseMove when wParam.ToInt32() != HtMaxButton:
            case WmNcMouseLeave:
                ClearMaxButton();
                break;
        }
        return IntPtr.Zero;
    }

    private void ClearMaxButton()
    {
        if (MaxButton.Tag is null) return;
        MaxButton.Tag = null;
        _maxPressed = false;
    }

    /// <summary>lParam of WM_NCHITTEST holds the pointer in screen pixels (signed 16-bit each).</summary>
    private bool IsOverMaxButton(IntPtr lParam)
    {
        if (!MaxButton.IsVisible) return false;
        long v = lParam.ToInt64();
        var screen = new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
        try
        {
            var p = MaxButton.PointFromScreen(screen);
            return p.X >= 0 && p.Y >= 0 && p.X < MaxButton.ActualWidth && p.Y < MaxButton.ActualHeight;
        }
        catch (InvalidOperationException) { return false; }   // not connected to a presentation source yet
    }
}
