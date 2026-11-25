using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Midgar.Core;

namespace Midgar;

/// <summary>
/// The application. App.xaml loads the Fluent control styles; everything else is built in C#.
/// </summary>
public sealed partial class App : Application
{
    private MainWindow? _window;

    public static new App? Current { get; private set; }
    public Store? Store { get; private set; }

    public App()
    {
        InitializeComponent();
        Current = this;
        UnhandledException += (_, e) =>
        {
            Diagnostics.Log($"Unhandled UI exception: {e.Exception}");
            e.Handled = true;
            _window?.ShowMessage($"Something went wrong: {e.Exception.Message}", InfoBarSeverity.Error);
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            Launch();
        }
        catch (Exception err)
        {
            Diagnostics.Log($"FATAL (OnLaunched): {err}");
            throw;
        }
    }

    private void Launch()
    {
        Diagnostics.Log("opening library");

        try
        {
            Store = new Store(AppPaths.LibraryPath);
        }
        catch (LibraryException err)
        {
            ShowFatal(err.Message);
            return;
        }
        try
        {
            Store.GcImages();
            Store.Snapshot(AppPaths.SnapshotDir, keep: 7);
        }
        catch (Exception err) when (err is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            System.Diagnostics.Debug.WriteLine($"midgar: housekeeping skipped: {err.Message}");
        }

        Diagnostics.Log("creating window");
        _window = new MainWindow(Store);
        _window.Closed += (_, _) => Store.Dispose();
        _window.Activate();
        Diagnostics.Log("window shown");
    }

    public void BringToFront() => _window?.DispatcherQueue.TryEnqueue(() =>
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_window);
        Native.ShowWindow(hwnd, Native.SW_RESTORE);
        _window.Activate();
        Native.SetForegroundWindow(hwnd);
    });

    private static void ShowFatal(string message)
    {
        var w = new Window { Title = "Midgar" };
        w.Content = new StackPanel
        {
            Margin = new Thickness(32),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = "Library unavailable", Style = Theme.Style("SubtitleTextBlockStyle") },
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            },
        };
        w.Activate();
    }
}

#if MIDGAR_NO_XAML_COMPILER
// Stand-in for the code the XAML compiler generates from App.xaml. Used only for the Linux/macOS
// type-check (scripts/check-compile.sh); real builds on Windows compile App.xaml.
public sealed partial class App
{
    private void InitializeComponent() =>
        Resources.MergedDictionaries.Add(new Microsoft.UI.Xaml.Controls.XamlControlsResources());
}
#endif
