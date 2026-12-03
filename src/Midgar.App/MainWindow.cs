using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Midgar.Core;
using Windows.Graphics;
using Windows.System;

namespace Midgar;

/// <summary>A screen shown in the window (library, book, editor).</summary>
internal interface IView
{
    string Title { get; }
    UIElement Root { get; }
    /// <summary>Called when the view is shown (again); reload data here.</summary>
    void OnShown();
    /// <summary>Return false to veto leaving (e.g. unsaved changes); may prompt.</summary>
    Task<bool> CanLeaveAsync() => Task.FromResult(true);
}

internal sealed class MainWindow : Window
{
    public Store Store { get; }
    private readonly List<IView> _stack = [];
    private readonly Grid _host = new();
    private readonly Button _back;
    private readonly TextBlock _titleText = new()
    {
        VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private readonly AutoSuggestBox _search;
    private readonly InfoBar _info = new()
    {
        IsOpen = false,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(16, 0, 16, 24),
        MaxWidth = 640,
    };
    private readonly DispatcherQueueTimerWrapper _infoTimer;
    private bool _closing;

    public MainWindow(Store store)
    {
        Store = store;
        Title = "Midgar";
        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Midgar.ico"));
        RestoreGeometry();

        // ── title bar: [back] [icon title (drag)] [search] [drag spacer] [caption buttons] ──
        _back = new Button
        {
            Content = Ui.Icon("\uE72B", 14),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Width = 40,
            Height = 32,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        ToolTipService.SetToolTip(_back, "Back (Alt+←)");
        _back.Click += async (_, _) => await GoBackAsync();

        var drag = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
        drag.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        drag.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new Image
        {
            Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Midgar.png"))),
            Width = 18,
            Height = 18,
            Margin = new Thickness(12, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _titleText.Style = Theme.Style("CaptionTextBlockStyle");
        Grid.SetColumn(_titleText, 1);
        drag.Children.Add(icon);
        drag.Children.Add(_titleText);

        _search = new AutoSuggestBox
        {
            PlaceholderText = "Search books and chapters",
            QueryIcon = new SymbolIcon(Symbol.Find),
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 220,
            MaxWidth = 520,
            Margin = new Thickness(8, 0, 8, 0),
        };
        _search.TextChanged += OnSearchTextChanged;
        _search.SuggestionChosen += (sender, e) => { if (e.SelectedItem is SearchItem s) _ = OpenHitAsync(s.Hit); };
        _search.QuerySubmitted += (box, e) =>
        {
            if (e.ChosenSuggestion is SearchItem s) _ = OpenHitAsync(s.Hit);
            else if (Store.Search(e.QueryText).FirstOrDefault() is { } first) _ = OpenHitAsync(first);
        };

        var titleBar = new Grid { Height = 48 };
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });                       // back
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 }); // drag
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MaxWidth = 520 }); // search
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 48 });  // drag
        var caption = new ColumnDefinition { Width = new GridLength(140) };                                     // caption buttons
        titleBar.ColumnDefinitions.Add(caption);
        Grid.SetColumn(drag, 1);
        Grid.SetColumn(_search, 2);
        var drag2 = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
        Grid.SetColumn(drag2, 3);
        titleBar.Children.Add(_back);
        titleBar.Children.Add(drag);
        titleBar.Children.Add(_search);
        titleBar.Children.Add(drag2);

        Diagnostics.Log("title bar built");
        // ── layout ──
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_host, 1);
        Grid.SetRow(_info, 1);
        root.Children.Add(titleBar);
        root.Children.Add(_host);
        root.Children.Add(_info);
        Content = root;
        SetTitleBar(drag);

        root.Loaded += (_, _) =>
        {
            var scale = root.XamlRoot.RasterizationScale;
            caption.Width = new GridLength(AppWindow.TitleBar.RightInset / scale);
        };
        root.ActualThemeChanged += (_, _) => Rebuild();

        Ui.Shortcut(root, VirtualKey.F, VirtualKeyModifiers.Control, FocusSearch);
        Ui.Shortcut(root, VirtualKey.Left, VirtualKeyModifiers.Menu, () => _ = GoBackAsync());
        Ui.Shortcut(root, VirtualKey.Q, VirtualKeyModifiers.Control, Close);

        _infoTimer = new DispatcherQueueTimerWrapper(DispatcherQueue, TimeSpan.FromSeconds(4), () => _info.IsOpen = false);
        AppWindow.Closing += OnClosing;
        Diagnostics.Log("showing library");
        Navigate(new LibraryView(this));
        Diagnostics.Log("library shown");
        if (SmokeTest.Enabled)
        {
            if (AppWindow.Presenter is OverlappedPresenter op) op.Maximize();
            root.Loaded += (sender, e) => SmokeTest.Run(this);
        }
    }

    // ── navigation ───────────────────────────────────────────────
    public IView? CurrentView => _stack.Count > 0 ? _stack[^1] : null;

    public void Navigate(IView view)
    {
        _stack.Add(view);
        Show(view);
    }

    private void Show(IView view)
    {
        _host.Children.Clear();
        _host.Children.Add(view.Root);
        _titleText.Text = _stack.Count > 1 ? $"{view.Title} — Midgar" : "Midgar";
        _back.Visibility = _stack.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        view.OnShown();
    }

    public async Task<bool> GoBackAsync()
    {
        if (_stack.Count <= 1 || !await _stack[^1].CanLeaveAsync()) return false;
        _stack.RemoveAt(_stack.Count - 1);
        Show(_stack[^1]);
        return true;
    }

    /// <summary>Return to the library, asking any open editor first.</summary>
    public async Task<bool> GoHomeAsync()
    {
        while (_stack.Count > 1)
            if (!await GoBackAsync()) return false;
        return true;
    }

    public void RefreshTitle() { if (CurrentView is { } v) _titleText.Text = _stack.Count > 1 ? $"{v.Title} — Midgar" : "Midgar"; }

    /// <summary>Rebuild the visible view (e.g. after the Windows theme changes).</summary>
    private void Rebuild()
    {
        if (CurrentView is IRebuildable r) r.Rebuild();
    }

    public async Task OpenBookAsync(string bookId, string? chapterId = null)
    {
        if (CurrentView is EditorView) return;
        if (CurrentView is BookView bv && bv.BookId == bookId)
        {
            bv.Select(chapterId);
            return;
        }
        if (!await GoHomeAsync()) return;
        Navigate(new BookView(this, bookId, chapterId));
    }

    /// <summary>When the editor closes, the book view should show the chapter just edited.</summary>
    public void SetReturnChapter(string bookId, string chapterId)
    {
        foreach (var bv in _stack.OfType<BookView>().Where(b => b.BookId == bookId)) bv.Preset(chapterId);
    }

    public void OpenEditor(string bookId, string? chapterId)
    {
        if (CurrentView is EditorView) return;
        Navigate(new EditorView(this, bookId, chapterId));
    }

    // ── search ───────────────────────────────────────────────────
    private sealed record SearchItem(SearchHit Hit)
    {
        public override string ToString() => Hit.Kind == "book" ? $"📘 {Hit.Title}" : $"{Hit.Title}  ·  {Hit.BookTitle}";
    }

    private void OnSearchTextChanged(AutoSuggestBox box, AutoSuggestBoxTextChangedEventArgs e)
    {
        if (e.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        box.ItemsSource = string.IsNullOrWhiteSpace(box.Text)
            ? null
            : Store.Search(box.Text, 30).Select(h => new SearchItem(h)).ToList();
    }

    private async Task OpenHitAsync(SearchHit hit)
    {
        _search.Text = "";
        _search.ItemsSource = null;
        await OpenBookAsync(hit.BookId, hit.ChapterId);
    }

    public void FocusSearch() => _search.Focus(FocusState.Keyboard);

    // ── messages ─────────────────────────────────────────────────
    public void ShowMessage(string message, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        _info.Message = message;
        _info.Severity = severity;
        _info.IsOpen = true;
        _infoTimer.Restart(severity == InfoBarSeverity.Error ? TimeSpan.FromSeconds(8) : TimeSpan.FromSeconds(4));
    }

    // ── library-wide actions ─────────────────────────────────────
    public async Task NewBookAsync()
    {
        if (CurrentView is EditorView) return;
        var book = await BookDialog.ShowAsync(this, null);
        if (book != null) await OpenBookAsync(book.Id);
    }

    public async Task EditBookAsync(string bookId)
    {
        if (Store.GetBook(bookId) is not { } book) return;
        if (await BookDialog.ShowAsync(this, book) != null) CurrentView?.OnShown();
    }

    public async Task DeleteBookAsync(string bookId)
    {
        if (Store.GetBook(bookId) is not { } book) return;
        var ok = await Ui.ConfirmAsync(Content.XamlRoot, $"Delete “{book.Title}”?",
            $"The book, its {Ui.Plural(book.ChapterCount, "chapter")} and all of its pictures will be removed " +
            "permanently. Consider exporting it first.", "Delete book");
        if (!ok) return;
        Store.DeleteBook(bookId);
        if (!await GoHomeAsync()) return;
        CurrentView?.OnShown();
        ShowMessage($"Deleted “{book.Title}”");
    }

    public async Task ImportMarkdownAsync(string bookId)
    {
        var paths = await Ui.PickFilesAsync(this, [.. Transfer.MarkdownExtensions, .. Images.Extensions]);
        if (paths.Count == 0) return;
        var files = await Ui.ReadAllAsync(paths);
        var prepare = await ImageService.PrepareAllAsync(files);
        var res = Transfer.ImportMarkdown(Store, bookId, files, prepare);
        if (res.Chapters.Count == 0)
        {
            ShowMessage(res.Errors.FirstOrDefault() ?? "Nothing was imported", InfoBarSeverity.Warning);
            return;
        }
        var msg = $"Imported {Ui.Plural(res.Chapters.Count, "chapter")}";
        if (res.UnmatchedImages > 0)
            msg += $" — {Ui.Plural(res.UnmatchedImages, "picture")} not found; select the pictures together with the Markdown files to include them";
        else if (res.Errors.Count > 0)
            msg += $" — {Ui.Plural(res.Errors.Count, "file")} skipped";
        if (CurrentView is BookView bv) bv.Select(res.Chapters[0].Id, reload: true);
        ShowMessage(msg, res.UnmatchedImages > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
    }

    public async Task ImportPdfsAsync(string bookId)
    {
        var paths = await Ui.PickFilesAsync(this, [".pdf"]);
        if (paths.Count == 0) return;
        var res = Transfer.ImportPdfs(Store, bookId, await Ui.ReadAllAsync(paths));
        if (res.Chapters.Count == 0)
        {
            ShowMessage(res.Errors.FirstOrDefault() ?? "Nothing was imported", InfoBarSeverity.Warning);
            return;
        }
        var msg = $"Added {Ui.Plural(res.Chapters.Count, "PDF")}";
        if (res.Errors.Count > 0) msg += $" — {Ui.Plural(res.Errors.Count, "file")} skipped (not PDFs)";
        if (CurrentView is BookView bv) bv.Select(res.Chapters[0].Id, reload: true);
        ShowMessage(msg);
    }

    /// <summary>Open a PDF embedded in a chapter on its own screen (Back returns to the chapter).</summary>
    public void OpenPdf(string attachmentId)
    {
        var view = new PdfPageView(this, attachmentId);
        if (view.Ok) Navigate(view);
        else ShowMessage("That PDF couldn't be found in the library", InfoBarSeverity.Warning);
    }

    public async Task ExportAsync(IReadOnlyCollection<string>? bookIds, string name)
    {
        if (Store.ListBooks().Count == 0)
        {
            ShowMessage("There's nothing to export yet", InfoBarSeverity.Informational);
            return;
        }
        var dest = await Ui.PickSaveAsync(this, Transfer.SafeName(name, "Midgar"), "Zip archive", ".zip");
        if (dest == null) return;
        try
        {
            var n = Transfer.ExportZip(Store, dest, bookIds);
            ShowMessage($"Exported {Ui.Plural(n, "book")} to {Path.GetFileName(dest)}");
        }
        catch (Exception err) when (err is IOException or UnauthorizedAccessException)
        {
            ShowMessage($"Export failed: {err.Message}", InfoBarSeverity.Error);
        }
    }

    public async Task ImportZipAsync()
    {
        var paths = await Ui.PickFilesAsync(this, [".zip"], multiple: false);
        if (paths.Count == 0) return;
        try
        {
            var (books, res) = Transfer.ImportZip(Store, paths[0], Images.PassThrough);
            if (books.Count == 0)
            {
                ShowMessage(res.Errors.FirstOrDefault() ?? "No books found in that file", InfoBarSeverity.Warning);
                return;
            }
            CurrentView?.OnShown();
            ShowMessage($"Imported {Ui.Plural(books.Count, "book")} ({Ui.Plural(res.Chapters.Count, "chapter")})");
        }
        catch (Exception err) when (err is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            ShowMessage($"Couldn't read that file: {err.Message}", InfoBarSeverity.Error);
        }
    }

    public async Task BackupAsync()
    {
        var dest = await Ui.PickSaveAsync(this, $"Midgar Backup {DateTime.Now:yyyy-MM-dd}", "Midgar backup", ".midgar");
        if (dest == null) return;
        try
        {
            Store.BackupTo(dest);
            ShowMessage($"Library backed up to {Path.GetFileName(dest)}");
        }
        catch (Exception err) when (err is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            ShowMessage($"Backup failed: {err.Message}", InfoBarSeverity.Error);
        }
    }

    public async Task RestoreAsync()
    {
        if (!await GoHomeAsync()) return;
        var paths = await Ui.PickFilesAsync(this, [".midgar", ".db"], multiple: false);
        if (paths.Count == 0) return;
        try
        {
            Store.ValidateBackup(paths[0]);
        }
        catch (LibraryException err)
        {
            ShowMessage(err.Message, InfoBarSeverity.Error);
            return;
        }
        var ok = await Ui.ConfirmAsync(Content.XamlRoot, "Replace your library?",
            "Everything currently in Midgar will be replaced by the contents of this backup. " +
            "A safety copy of your current library is saved first.", "Restore");
        if (!ok) return;
        try
        {
            var safety = Store.RestoreFrom(paths[0], AppPaths.SafetyDir);
            CurrentView?.OnShown();
            ShowMessage($"Library restored. Your previous library was kept as {Path.GetFileName(safety)}");
        }
        catch (Exception err) when (err is LibraryException or IOException or Microsoft.Data.Sqlite.SqliteException)
        {
            ShowMessage($"Restore failed: {err.Message}", InfoBarSeverity.Error);
        }
    }

    public void OpenDataFolder()
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.DataDir}\"") { UseShellExecute = true });
    }

    public async Task ShowShortcutsAsync()
    {
        var groups = new (string, (string, string)[])[]
        {
            ("General", [("Ctrl+N", "New book"), ("Ctrl+F", "Search the library"), ("Alt+←", "Back"),
                         ("Ctrl+Shift+B", "Back up library"), ("Ctrl+Q", "Quit")]),
            ("Reading", [("Alt+↑ / Alt+↓", "Previous / next chapter"), ("Ctrl+E", "Edit chapter"),
                         ("Ctrl+Shift+N", "New chapter"), ("Ctrl+I", "Import Markdown"), ("Ctrl+Shift+I", "Import PDFs"),
                         ("Ctrl+= / Ctrl+-", "Text size"), ("F9", "Toggle chapter list"),
                         ("Delete", "Delete chapter")]),
            ("Writing", [("Ctrl+S", "Save"), ("Ctrl+P", "Toggle preview"), ("Ctrl+B / Ctrl+I", "Bold / italic"),
                         ("Ctrl+K", "Insert link"), ("Ctrl+Shift+I", "Insert pictures or PDFs"), ("Esc", "Close editor")]),
        };
        var panel = new StackPanel { Spacing = 4, MinWidth = 380 };
        foreach (var (title, items) in groups)
        {
            panel.Children.Add(new TextBlock { Text = title, Style = Theme.Style("BodyStrongTextBlockStyle"), Margin = new Thickness(0, 12, 0, 4) });
            foreach (var (keys, label) in items)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var k = Ui.Text(keys, secondary: true);
                k.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                Grid.SetColumn(k, 1);
                row.Children.Add(new TextBlock { Text = label });
                row.Children.Add(k);
                panel.Children.Add(row);
            }
        }
        await Ui.ShowAsync(new ContentDialog
        {
            Title = "Keyboard shortcuts",
            Content = new ScrollViewer { Content = panel, MaxHeight = 520 },
            CloseButtonText = "Close",
        }, Content.XamlRoot);
    }

    /// <summary>The released version (set from the release tag by CI), e.g. "1.0.0".</summary>
    public static string AppVersion =>
        typeof(MainWindow).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion
        ?? typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";

    public async Task ShowAboutAsync()
    {
        var s = Store.Stats();
        var panel = new StackPanel { Spacing = 8, MaxWidth = 420 };
        panel.Children.Add(Ui.Text("A private, offline library for writing and reading your own books.", wrap: TextWrapping.Wrap));
        panel.Children.Add(Ui.Text($"Version {AppVersion} · Studio Crimson", secondary: true));
        panel.Children.Add(Ui.Text("Free software under the GNU General Public License, version 3 or later. " +
                                   "It comes with absolutely no warranty.", secondary: true, wrap: TextWrapping.Wrap));
        panel.Children.Add(new TextBlock
        {
            Text = $"Library: {Store.Path}\nBooks: {s.Books} · Chapters: {s.Chapters} · Pictures: {s.Images}\n" +
                   $"Size: {s.Bytes / 1048576.0:0.0} MiB\nDaily snapshots: {AppPaths.SnapshotDir}",
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Theme.Brush("TextFillColorSecondaryBrush"),
            Margin = new Thickness(0, 8, 0, 0),
        });
        await Ui.ShowAsync(new ContentDialog { Title = "Midgar", Content = panel, CloseButtonText = "Close" }, Content.XamlRoot);
    }

    // ── window geometry & closing ────────────────────────────────
    private void RestoreGeometry()
    {
        if (int.TryParse(Store.GetSetting("win.width"), out var w) && int.TryParse(Store.GetSetting("win.height"), out var h)
            && w >= 480 && h >= 400)
            AppWindow.Resize(new SizeInt32(w, h));
        else
            AppWindow.Resize(new SizeInt32(1280, 820));
        if (Store.GetSetting("win.maximized") == "1" && AppWindow.Presenter is OverlappedPresenter p) p.Maximize();
    }

    private void SaveGeometry()
    {
        var maximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        Store.SetSetting("win.maximized", maximized ? "1" : "0");
        if (!maximized)
        {
            Store.SetSetting("win.width", AppWindow.Size.Width.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Store.SetSetting("win.height", AppWindow.Size.Height.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs e)
    {
        if (_closing) return;
        if (CurrentView is EditorView editor && editor.Dirty)
        {
            e.Cancel = true;
            if (!await editor.CanLeaveAsync()) return;
        }
        _closing = true;
        SaveGeometry();
        if (e.Cancel) Close();
    }
}

internal interface IRebuildable
{
    void Rebuild();
}

/// <summary>A restartable one-shot timer on the UI thread.</summary>
internal sealed class DispatcherQueueTimerWrapper
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _timer;

    public DispatcherQueueTimerWrapper(Microsoft.UI.Dispatching.DispatcherQueue queue, TimeSpan interval, Action tick)
    {
        _timer = queue.CreateTimer();
        _timer.Interval = interval;
        _timer.IsRepeating = false;
        _timer.Tick += (_, _) => tick();
    }

    public void Restart(TimeSpan interval)
    {
        _timer.Stop();
        _timer.Interval = interval;
        _timer.Start();
    }
}
