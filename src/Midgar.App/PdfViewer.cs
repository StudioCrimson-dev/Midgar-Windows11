using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Midgar.Core;

namespace Midgar;

/// <summary>
/// Shows a PDF exactly as it is stored, using the PDF viewer built into WebView2 (Microsoft Edge's PDF
/// engine, part of Windows 11): continuous scrolling, page thumbnails and outline, zoom and fit modes,
/// find, text selection and copy, internal links. Like Obsidian's viewer, but native to Windows.
///
/// Privacy is the same as the reader: the PDF is served from the library by Midgar itself under the
/// reserved host <c>midgar.invalid</c>, every other request is refused, the browser profile is InPrivate,
/// downloads are blocked, and web links open in your browser only when you click them.
/// </summary>
internal sealed class PdfViewer : Grid
{
    private const string Origin = "https://midgar.invalid";

    private readonly MainWindow _win;
    private readonly Store _store;
    private readonly WebView2 _web = new();
    private string? _id;
    private byte[]? _data;
    private int _generation;

    public string Title { get; private set; } = "PDF";

    /// <summary>When any PDF last finished loading (UTC); used by the CI smoke test.</summary>
    public static DateTime LastLoaded { get; private set; }

    public PdfViewer(MainWindow win)
    {
        _win = win;
        _store = win.Store;
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right,
                                   Margin = new Thickness(12, 0, 16, 6) };
        bar.Children.Add(Ui.Button("", "Save a copy…", "Save the original PDF file", () => _ = SaveCopyAsync()));
        bar.Children.Add(Ui.Button("", "Open in another app", "Open in your default PDF app", () => _ = OpenExternalAsync()));
        Children.Add(bar);
        Grid.SetRow(_web, 1);
        _web.DefaultBackgroundColor = Microsoft.UI.Colors.Transparent;
        Children.Add(_web);
        _ = InitAsync();
    }

    private async Task InitAsync()
    {
        try
        {
            var env = await ReaderView.EnvironmentAsync();
            var options = env.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = true;
            await _web.EnsureCoreWebView2Async(env, options);
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Log($"pdf: WebView2 failed to start: {err}");
            Children.Remove(_web);
            var msg = new TextBlock { Text = $"PDFs need the Microsoft Edge WebView2 Runtime, which is part of Windows 11. ({err.Message})",
                                      TextWrapping = TextWrapping.Wrap, Margin = new Thickness(32) };
            Grid.SetRow(msg, 1);
            Children.Add(msg);
            return;
        }
        var core = _web.CoreWebView2;
        var s = core.Settings;
        s.AreDevToolsEnabled = false;
        s.IsWebMessageEnabled = false;
        s.AreDefaultScriptDialogsEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        // Midgar offers its own "Save a copy" (the original bytes); downloads are blocked below.
        s.HiddenPdfToolbarItems = CoreWebView2PdfToolbarItems.Save | CoreWebView2PdfToolbarItems.SaveAs;

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            var uri = e.Request.Uri;
            if (uri.StartsWith(Origin + "/pdf/", StringComparison.Ordinal) && _data != null)
            {
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(_data).AsRandomAccessStream(), 200, "OK",
                    "Content-Type: application/pdf\nCache-Control: no-store\nContent-Disposition: inline");
            }
            else if (uri.StartsWith("http:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("https:", StringComparison.OrdinalIgnoreCase)
                     || uri.StartsWith("ws", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("ftp:", StringComparison.OrdinalIgnoreCase))
            {
                Diagnostics.Log($"pdf: blocked request {uri}");
                e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
            }
            // anything else (the viewer's own built-in resources) is local and left alone
        };
        core.NavigationStarting += (_, e) =>
        {
            // Only our own PDF address may load here. (WebView2 counts the app's own Navigate() calls as
            // "user initiated", so that flag can't tell them apart from clicked links.)
            if (e.Uri.StartsWith(Origin + "/pdf/", StringComparison.Ordinal)) return;
            e.Cancel = true;
            if (e.IsUserInitiated) OpenLink(e.Uri);      // a link clicked in the PDF
        };
        core.NavigationCompleted += (_, e) =>
        {
            LastLoaded = DateTime.UtcNow;
            if (!e.IsSuccess) Diagnostics.Log($"pdf: load failed: {e.WebErrorStatus} (HTTP {e.HttpStatusCode})");
        };
        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenLink(e.Uri); };
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        Diagnostics.Log("pdf: viewer ready");
        if (_id != null) Navigate();
    }

    private static void OpenLink(string uri)
    {
        var scheme = uri.Split(':', 2)[0].ToLowerInvariant();
        if (scheme is "http" or "https" or "mailto" && Uri.TryCreate(uri, UriKind.Absolute, out var u))
            _ = Windows.System.Launcher.LaunchUriAsync(u);
    }

    /// <summary>Show the PDF stored under <paramref name="attachmentId"/>. Returns false if it isn't a PDF.</summary>
    public bool Load(string attachmentId, string? title = null)
    {
        if (attachmentId == _id) return true;
        if (_store.GetImage(attachmentId) is not { Mime: Attachments.PdfMime } img) return false;
        _id = attachmentId;
        _data = img.Data;
        Title = title ?? "PDF";
        Navigate();
        return true;
    }

    private void Navigate()
    {
        if (_web.CoreWebView2 == null || _id == null) return;      // InitAsync navigates once ready
        _web.CoreWebView2.Navigate($"{Origin}/pdf/{_id}/{++_generation}/{Uri.EscapeDataString(FileName())}");
    }

    private string FileName() => Transfer.SafeName(Title, "Document") + ".pdf";

    private async Task SaveCopyAsync()
    {
        if (_data == null) return;
        var dest = await Ui.PickSaveAsync(_win, Path.GetFileNameWithoutExtension(FileName()), "PDF document", ".pdf");
        if (dest == null) return;
        try
        {
            await File.WriteAllBytesAsync(dest, _data);          // the original bytes, unchanged
            _win.ShowMessage($"Saved {Path.GetFileName(dest)}");
        }
        catch (Exception err) when (err is IOException or UnauthorizedAccessException)
        {
            _win.ShowMessage($"Couldn't save: {err.Message}", InfoBarSeverity.Error);
        }
    }

    private async Task OpenExternalAsync()
    {
        if (_data == null) return;
        var folder = Path.Combine(Path.GetTempPath(), "Midgar");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, FileName());
        await File.WriteAllBytesAsync(path, _data);
        var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
        await Windows.System.Launcher.LaunchFileAsync(file);
    }
}

/// <summary>A PDF embedded in a chapter, opened on its own screen (Back returns to the chapter).</summary>
internal sealed class PdfPageView : IView
{
    private readonly PdfViewer _viewer;
    public bool Ok { get; }
    public string Title => _viewer.Title;
    public UIElement Root => _viewer;

    public PdfPageView(MainWindow win, string attachmentId)
    {
        _viewer = new PdfViewer(win);
        Ok = _viewer.Load(attachmentId);
    }

    public void OnShown() { }
}
