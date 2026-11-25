using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Midgar.Core;

namespace Midgar;

/// <summary>
/// The application. The UI is built in C#, so App supplies the WinUI control metadata that
/// a XAML-generated App would normally provide.
/// </summary>
public sealed class App : Application, IXamlMetadataProvider
{
    private readonly Microsoft.UI.Xaml.XamlTypeInfo.XamlControlsXamlMetaDataProvider _controls = new();
    private MainWindow? _window;

    public static new App? Current { get; private set; }
    public Store? Store { get; private set; }

    public App()
    {
        Current = this;
        UnhandledException += (_, e) =>
        {
            e.Handled = true;
            _window?.ShowMessage($"Something went wrong: {e.Exception.Message}", InfoBarSeverity.Error);
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        Resources.MergedDictionaries.Add(Theme.Build());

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

        _window = new MainWindow(Store);
        _window.Closed += (_, _) => Store.Dispose();
        _window.Activate();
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

    // ── IXamlMetadataProvider ───────────────────────────────────
    public IXamlType GetXamlType(Type type) => _controls.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _controls.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _controls.GetXmlnsDefinitions();
}
