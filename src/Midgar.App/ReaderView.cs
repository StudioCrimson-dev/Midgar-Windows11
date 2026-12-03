using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Midgar.Core;

namespace Midgar;

/// <summary>
/// The reading surface: rendered Markdown in a locked-down WebView2.
///
/// Privacy hardening (mirrors the Arch app):
///  * scripts, dev tools, context menus, autofill, browser shortcuts and web messages are disabled;
///  * the browser profile lives in Midgar's own data folder and is InPrivate (nothing persisted);
///  * every request is answered by the app itself: the chapter and its pictures are served from the
///    local database under the reserved host <c>midgar.invalid</c> (RFC 2606 — never resolvable),
///    and anything else is refused, backed by a strict Content-Security-Policy;
///  * every navigation is intercepted; links open in your browser only when clicked.
/// </summary>
internal sealed class ReaderView : Grid
{
    private const string Origin = "https://midgar.invalid";
    private const string Csp = "default-src 'none'; img-src https://midgar.invalid data:; style-src 'unsafe-inline'; font-src 'none'";

    private static CoreWebView2Environment? _environment;
    private readonly Store _store;
    private readonly WebView2 _web = new();
    private string? _html;
    private int _generation;
    private (string Eyebrow, string Title, string Body, string? Prev, string? Next)? _last;

    public Action<string>? OnPager { get; set; }

    /// <summary>Called with the attachment id when an embedded PDF's card is clicked.</summary>
    public Action<string>? OnOpenPdf { get; set; }

    private static readonly Dictionary<string, (byte[] Png, int Pages)> PdfPreviews = [];

    /// <summary>When any reader last finished loading a page (UTC); used by the CI smoke test.</summary>
    public static DateTime LastLoaded { get; private set; }
    public double Zoom { get; private set; }
    public string Family { get; private set; }

    public ReaderView(Store store)
    {
        _store = store;
        Zoom = double.TryParse(store.GetSetting("reader.zoom", "1.0"), System.Globalization.NumberStyles.Float,
                               System.Globalization.CultureInfo.InvariantCulture, out var z) ? z : 1.0;
        Family = store.GetSetting("reader.font", "serif") ?? "serif";
        _web.DefaultBackgroundColor = Microsoft.UI.Colors.Transparent;
        Children.Add(_web);
        _ = InitAsync();
        ActualThemeChanged += (_, _) => Refresh();
    }

    internal static async Task<CoreWebView2Environment> EnvironmentAsync()
    {
        // Unpackaged apps can't write next to the .exe (Program Files), so keep the profile in our data folder.
        return _environment ??= await CoreWebView2Environment.CreateWithOptionsAsync(
            null, Path.Combine(AppPaths.DataDir, "WebView2"),
            new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--disable-features=msSmartScreenProtection --disable-background-networking",
            });
    }

    private async Task InitAsync()
    {
        try
        {
            var env = await EnvironmentAsync();
            var options = env.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = true;
            await _web.EnsureCoreWebView2Async(env, options);
            Diagnostics.Log($"reader: WebView2 {env.BrowserVersionString} ready");
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Log($"reader: WebView2 failed to start: {err}");
            Children.Clear();
            Children.Add(new TextBlock
            {
                Text = "The reading view needs the Microsoft Edge WebView2 Runtime, which is part of Windows 11. " +
                       $"({err.Message})",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(32),
            });
            return;
        }
        var core = _web.CoreWebView2;
        var s = core.Settings;
        s.IsScriptEnabled = false;
        s.IsWebMessageEnabled = false;
        s.AreDevToolsEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.AreDefaultScriptDialogsEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsBuiltInErrorPageEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.IsPinchZoomEnabled = false;

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (sender, e) =>
        {
            var uri = e.Request.Uri;
            if (uri.StartsWith(Origin + "/pdfpreview/", StringComparison.Ordinal))
            {
                var deferral = e.GetDeferral();          // rendering the first page is asynchronous
                _ = ServePdfPreviewAsync(core.Environment, e, deferral, uri[(Origin.Length + 12)..]);
                return;
            }
            if (Serve(core.Environment, uri) is { } response) e.Response = response;
        };
        core.NavigationStarting += OnNavigationStarting;
        core.NavigationCompleted += (sender, e) =>
        {
            LastLoaded = DateTime.UtcNow;
            if (!e.IsSuccess)
                Diagnostics.Log($"reader: page failed: {e.WebErrorStatus} (HTTP {e.HttpStatusCode})");
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            OpenExternal(e.Uri);
        };
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;

        if (_html != null) Load(_html);
    }

    private void Load(string html)
    {
        _html = html;
        if (_web.CoreWebView2 == null) return;      // InitAsync loads it once ready
        // Pictures are referenced by URL (served below), so the page itself stays small. NavigateToString
        // is limited to 2 MB; anything larger (a book-length chapter) goes through the private origin.
        if (System.Text.Encoding.UTF8.GetByteCount(html) < 1_500_000)
            _web.NavigateToString(html);
        else
            _web.CoreWebView2.Navigate($"{Origin}/chapter/{++_generation}");
    }

    /// <summary>Answers every request the page makes. Nothing ever reaches the network.</summary>
    private CoreWebView2WebResourceResponse? Serve(CoreWebView2Environment env, string uri)
    {
        // The page itself (NavigateToString) and inline data: pictures need no network: let them through.
        if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
            return null;
        CoreWebView2WebResourceResponse Respond(byte[] body, string mime) =>
            env.CreateWebResourceResponse(new MemoryStream(body).AsRandomAccessStream(), 200, "OK",
                $"Content-Type: {mime}\nCache-Control: no-store\nContent-Security-Policy: {Csp}");

        if (uri.StartsWith(Origin + "/chapter/", StringComparison.Ordinal) && _html != null)
            return Respond(System.Text.Encoding.UTF8.GetBytes(_html), "text/html; charset=utf-8");
        if (uri.StartsWith(Origin + "/img/", StringComparison.Ordinal) &&
            _store.GetImage(uri[(Origin.Length + 5)..]) is { } img)
            return Respond(img.Data, img.Mime);
        Diagnostics.Log($"reader: blocked request {uri}");
        return env.CreateWebResourceResponse(null, 403, "Blocked", "");
    }

    /// <summary>First page of an embedded PDF, rendered with Windows' own PDF engine.</summary>
    private async Task ServePdfPreviewAsync(CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs e,
                                            Windows.Foundation.Deferral deferral, string id)
    {
        try
        {
            if (!PdfPreviews.TryGetValue(id, out var preview) && _store.GetImage(id) is { Mime: Attachments.PdfMime } img)
            {
                using var input = new MemoryStream(img.Data).AsRandomAccessStream();
                var doc = await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(input);
                using var page = doc.GetPage(0);
                using var output = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(output, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = 480 });
                var bytes = new byte[output.Size];
                using (var reader = new Windows.Storage.Streams.DataReader(output.GetInputStreamAt(0)))
                {
                    await reader.LoadAsync((uint)output.Size);
                    reader.ReadBytes(bytes);
                }
                preview = (bytes, (int)doc.PageCount);
                PdfPreviews[id] = preview;
            }
            e.Response = preview.Png is { Length: > 0 }
                ? env.CreateWebResourceResponse(new MemoryStream(preview.Png).AsRandomAccessStream(), 200, "OK",
                                                "Content-Type: image/png\nCache-Control: no-store")
                : env.CreateWebResourceResponse(null, 404, "Not found", "");
        }
        catch (Exception err) when (err is not OutOfMemoryException)
        {
            Diagnostics.Log($"reader: PDF preview failed: {err.Message}");     // password-protected or damaged
            e.Response = env.CreateWebResourceResponse(null, 404, "Not found", "");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private Markdown.EmbedCard? PdfCard(string id)
    {
        if (_store.ImageInfo(id) is not { Mime: Attachments.PdfMime }) return null;
        var caption = PdfPreviews.TryGetValue(id, out var p) ? $"PDF · {p.Pages} page{(p.Pages == 1 ? "" : "s")} — open" : "PDF — open";
        return new Markdown.EmbedCard($"{Origin}/pdfpreview/{id}", $"midgar-pdf:{id}", caption);
    }

    private void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!e.IsUserInitiated && (e.Uri.StartsWith("data:text/html", StringComparison.Ordinal) ||
                                   e.Uri.StartsWith(Origin + "/chapter/", StringComparison.Ordinal)))
            return;                                 // our own Load()
        e.Cancel = true;
        if (e.Uri.StartsWith("midgar-nav:", StringComparison.Ordinal))
            OnPager?.Invoke(e.Uri["midgar-nav:".Length..]);
        else if (e.Uri.StartsWith("midgar-pdf:", StringComparison.Ordinal))
            OnOpenPdf?.Invoke(e.Uri["midgar-pdf:".Length..]);
        else
            OpenExternal(e.Uri);
    }

    private static void OpenExternal(string uri)
    {
        var scheme = uri.Split(':', 2)[0].ToLowerInvariant();
        if (scheme is "http" or "https" or "mailto" or "tel" && Uri.TryCreate(uri, UriKind.Absolute, out var u))
            _ = Windows.System.Launcher.LaunchUriAsync(u);
    }

    // ── rendering ───────────────────────────────────────────────
    public void Show(string eyebrow, string title, string bodyMd, string? prevTitle = null, string? nextTitle = null)
    {
        _last = (eyebrow, title, bodyMd, prevTitle, nextTitle);
        var body = bodyMd.Trim().Length > 0
            ? Markdown.Render(bodyMd, id => _store.ImageInfo(id) is null ? null : $"{Origin}/img/{id}", PdfCard)
            : "<p class=\"empty\">This chapter is empty.</p>";
        var pager = "";
        if (prevTitle != null || nextTitle != null)
        {
            pager = "<nav class=\"pager\">";
            if (prevTitle != null)
                pager += $"<a class=\"prev\" href=\"midgar-nav:prev\"><small>Previous</small>{Markdown.Esc(prevTitle)}</a>";
            if (nextTitle != null)
                pager += $"<a class=\"next\" href=\"midgar-nav:next\"><small>Next</small>{Markdown.Esc(nextTitle)}</a>";
            pager += "</nav>";
        }
        var html = "<!doctype html><html><head><meta charset=\"utf-8\">" +
                   $"<meta http-equiv=\"Content-Security-Policy\" content=\"{Csp}\">" +
                   $"<style>{Css()}</style></head><body><main>" +
                   $"<p class=\"eyebrow\">{Markdown.Esc(eyebrow)}</p>" +
                   $"<h1 class=\"chapter-title\">{Markdown.Esc(title)}</h1>" +
                   $"{body}{pager}</main></body></html>";
        Load(html);
    }

    public void Refresh()
    {
        if (_last is { } l) Show(l.Eyebrow, l.Title, l.Body, l.Prev, l.Next);
    }

    public void SetZoom(double zoom)
    {
        Zoom = Math.Clamp(Math.Round(zoom, 2), 0.6, 2.2);
        _store.SetSetting("reader.zoom", Zoom.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Refresh();
    }

    public void SetFamily(string family)
    {
        Family = family;
        _store.SetSetting("reader.font", family);
        Refresh();
    }

    private string Css()
    {
        var dark = ActualTheme == ElementTheme.Dark;
        var accent = Theme.Hex(dark ? Theme.AccentLight : Theme.AccentDark);
        var (fg, dim, rule, code, quote, sel) = dark
            ? ("#e8e6e3", "#9a9996", "#3a3a40", "#2a2a30", "#c0bfbc", "#264b78")
            : ("#1f1f24", "#5e5c64", "#deddda", "#f1f0ee", "#3d3846", "#c0d8f5");
        var family = Family == "sans" ? "'Segoe UI Variable Text', 'Segoe UI', sans-serif" : Theme.SerifFonts;
        var size = Math.Round(17 * Zoom, 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return $$"""
            :root { color-scheme: {{(dark ? "dark" : "light")}}; }
            html { font-size: {{size}}px; }
            body { margin: 0; padding: 40px 32px 96px; background: transparent; color: {{fg}};
              font-family: {{family}}; line-height: 1.72; text-rendering: optimizeLegibility; hyphens: auto; }
            ::selection { background: {{sel}}; }
            main { max-width: 38em; margin: 0 auto; }
            .eyebrow { font-family: 'Segoe UI Variable Text', 'Segoe UI', sans-serif; font-size: .72rem; font-weight: 600;
              letter-spacing: .14em; text-transform: uppercase; color: {{accent}}; margin: 0 0 .6rem; }
            h1.chapter-title { font-size: 2.3rem; line-height: 1.15; margin: 0 0 2.4rem; font-weight: 700;
              padding-bottom: 1.4rem; border-bottom: 1px solid {{rule}}; }
            h1, h2, h3, h4, h5, h6 { line-height: 1.25; margin: 2.2em 0 .7em; font-weight: 700; }
            h1 { font-size: 1.9rem; } h2 { font-size: 1.5rem; } h3 { font-size: 1.25rem; } h4, h5, h6 { font-size: 1.05rem; }
            p { margin: 0 0 1.1em; }
            a { color: {{accent}}; text-decoration-thickness: 1px; text-underline-offset: 3px; }
            blockquote { margin: 1.6em 0; padding: .1em 0 .1em 1.3em; border-left: 3px solid {{accent}};
              color: {{quote}}; font-style: italic; }
            hr { border: 0; text-align: center; margin: 2.6em 0; }
            hr::before { content: "\2042"; color: {{dim}}; font-size: 1.2rem; }
            code { font-family: 'Cascadia Code', 'Cascadia Mono', Consolas, monospace; font-size: .86em;
              background: {{code}}; padding: .12em .38em; border-radius: 5px; }
            pre { background: {{code}}; padding: 1em 1.2em; border-radius: 8px; overflow-x: auto; line-height: 1.5; }
            pre code { background: none; padding: 0; }
            ul, ol { padding-left: 1.6em; margin: 0 0 1.1em; } li { margin: .25em 0; }
            img { display: block; max-width: 100%; height: auto; margin: 1.8em auto; border-radius: 8px; }
            .table-wrap { overflow-x: auto; margin: 1.6em 0; }
            table { border-collapse: collapse; width: 100%; font-size: .92em; font-family: 'Segoe UI', sans-serif; }
            th, td { border-bottom: 1px solid {{rule}}; padding: .55em .8em; text-align: left; }
            th { font-weight: 600; }
            .img-note { display: inline-block; font-family: 'Segoe UI', sans-serif; font-size: .8rem; color: {{dim}};
              border: 1px dashed {{rule}}; border-radius: 6px; padding: .3em .7em; }
            .empty { color: {{dim}}; font-style: italic; }
            a.embed { display: block; width: fit-content; max-width: 100%; margin: 1.8em auto; padding: 14px 14px 10px;
              border: 1px solid {{rule}}; border-radius: 12px; background: {{code}}; text-decoration: none; color: inherit; }
            a.embed img { margin: 0 auto 10px; max-height: 380px; border-radius: 3px; box-shadow: 0 1px 4px rgba(0,0,0,.28); }
            .embed-caption { display: block; text-align: center; font-family: 'Segoe UI', sans-serif; font-size: .82rem;
              color: {{accent}}; }
            nav.pager { display: flex; justify-content: space-between; gap: 16px; margin-top: 4rem; padding-top: 1.4rem;
              border-top: 1px solid {{rule}}; font-family: 'Segoe UI', sans-serif; font-size: .9rem; }
            nav.pager a { text-decoration: none; display: flex; flex-direction: column; max-width: 48%; }
            nav.pager a.next { margin-left: auto; text-align: right; }
            nav.pager small { color: {{dim}}; font-size: .72rem; text-transform: uppercase; letter-spacing: .1em; }
            """;
    }
}
