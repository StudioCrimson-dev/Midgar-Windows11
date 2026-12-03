using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Midgar.Core;
using Windows.System;

namespace Midgar;

/// <summary>A single book: chapter list (drag to reorder) + reader.</summary>
internal sealed class BookView : IView, IRebuildable
{
    private const double NarrowWidth = 760;

    private readonly MainWindow _win;
    private readonly Store _store;
    public string BookId { get; }
    private Book _book;
    private List<Chapter> _chapters = [];
    private string? _currentId;
    private bool _reloading;

    private readonly SplitView _split;
    private readonly StackPanel _bookHeader = new() { Spacing = 12, Orientation = Orientation.Horizontal, Margin = new Thickness(16, 16, 16, 8) };
    private readonly ListView _list;
    private readonly ObservableCollection<ChapterRow> _rows = [];
    private readonly Grid _content = new();
    private readonly ReaderView _reader;
    private readonly PdfViewer _pdf;
    private readonly Grid _welcome = new();
    private readonly TextBlock _chapterTitle = new() { Style = Theme.Style("SubtitleTextBlockStyle"), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _chapterSub = Ui.Text("", "CaptionTextBlockStyle", secondary: true);
    private readonly Button _prev, _next, _edit, _chapterMore, _paneToggle;

    public string Title => _book.Title;
    public UIElement Root => _split;

    public BookView(MainWindow win, string bookId, string? chapterId)
    {
        _win = win;
        _store = win.Store;
        BookId = bookId;
        _currentId = chapterId;
        _book = _store.GetBook(bookId) ?? throw new InvalidOperationException("Book not found");

        // ── pane: book header, chapter list, new chapter ──
        var pane = new Grid { Background = Theme.Brush("LayerFillColorDefaultBrush"), BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(0, 1, 1, 0), CornerRadius = new CornerRadius(0, 8, 0, 0) };
        pane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        pane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pane.Children.Add(_bookHeader);

        var listHeader = new Grid { Margin = new Thickness(16, 8, 8, 4) };
        listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        listHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        listHeader.Children.Add(new TextBlock { Text = "Chapters", Style = Theme.Style("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center });
        var bookMenu = new MenuFlyout();
        bookMenu.Items.Add(Ui.MenuItem("Edit details…", "\uE70F", () => _ = win.EditBookAsync(BookId)));
        bookMenu.Items.Add(Ui.MenuItem("Import Markdown…", "\uE8B5", () => _ = win.ImportMarkdownAsync(BookId), VirtualKey.I, VirtualKeyModifiers.Control));
        bookMenu.Items.Add(Ui.MenuItem("Import PDFs…", "\uEA90", () => _ = win.ImportPdfsAsync(BookId), VirtualKey.I,
                                       VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift));
        bookMenu.Items.Add(Ui.MenuItem("Export as Markdown…", "\uEDE1", () => _ = win.ExportAsync([BookId], _book.Title)));
        bookMenu.Items.Add(new MenuFlyoutSeparator());
        bookMenu.Items.Add(Ui.MenuItem("Delete book…", "\uE74D", () => _ = win.DeleteBookAsync(BookId)));
        var bookMore = new Button { Content = Ui.Icon("\uE712", 14), Flyout = bookMenu, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0) };
        ToolTipService.SetToolTip(bookMore, "Book options");
        Grid.SetColumn(bookMore, 1);
        listHeader.Children.Add(bookMore);
        Grid.SetRow(listHeader, 1);
        pane.Children.Add(listHeader);

        _list = new ListView
        {
            ItemsSource = _rows,
            SelectionMode = ListViewSelectionMode.Single,
            CanDragItems = true,
            CanReorderItems = true,
            AllowDrop = true,
            Padding = new Thickness(4, 0, 4, 8),
        };
        _list.SelectionChanged += (_, _) =>
        {
            if (!_reloading && _list.SelectedItem is ChapterRow r && r.Chapter.Id != _currentId) ShowChapter(r.Chapter.Id);
        };
        _list.DragItemsCompleted += (_, _) => SaveOrder();
        Grid.SetRow(_list, 2);
        pane.Children.Add(_list);

        var newChapter = Ui.Button("\uE710", "New chapter", "New chapter (Ctrl+Shift+N)", () => win.OpenEditor(BookId, null), accent: true);
        newChapter.HorizontalAlignment = HorizontalAlignment.Stretch;
        newChapter.Margin = new Thickness(12);
        Grid.SetRow(newChapter, 3);
        pane.Children.Add(newChapter);

        // ── content: chapter header + reader ──
        _content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new Grid { Margin = new Thickness(12, 8, 16, 8) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _paneToggle = Ui.Button("\uE700", null, "Show or hide chapters (F9)", () => _split!.IsPaneOpen = !_split.IsPaneOpen);
        _paneToggle.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _paneToggle.BorderThickness = new Thickness(0);
        _paneToggle.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(_paneToggle);
        var titles = new StackPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(_chapterTitle);
        titles.Children.Add(_chapterSub);
        Grid.SetColumn(titles, 1);
        bar.Children.Add(titles);

        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        _prev = Ui.Button("\uE70E", null, "Previous chapter (Alt+↑)", () => Step(-1));
        _next = Ui.Button("\uE70D", null, "Next chapter (Alt+↓)", () => Step(+1));
        _edit = Ui.Button("\uE70F", "Edit", "Edit chapter (Ctrl+E)", EditCurrent);
        var chMenu = new MenuFlyout();
        chMenu.Items.Add(Ui.MenuItem("Move up", "\uE74A", () => MoveCurrent(-1)));
        chMenu.Items.Add(Ui.MenuItem("Move down", "\uE74B", () => MoveCurrent(+1)));
        chMenu.Items.Add(new MenuFlyoutSeparator());
        chMenu.Items.Add(Ui.MenuItem("Serif text", "\uE8D2", () => _reader!.SetFamily("serif")));
        chMenu.Items.Add(Ui.MenuItem("Sans-serif text", "\uE8D2", () => _reader!.SetFamily("sans")));
        chMenu.Items.Add(Ui.MenuItem("Larger text", "\uE8E8", () => _reader!.SetZoom(_reader.Zoom + 0.1), (VirtualKey)187, VirtualKeyModifiers.Control));
        chMenu.Items.Add(Ui.MenuItem("Smaller text", "\uE71F", () => _reader!.SetZoom(_reader.Zoom - 0.1), (VirtualKey)189, VirtualKeyModifiers.Control));
        chMenu.Items.Add(Ui.MenuItem("Reset text size", "\uE72C", () => _reader!.SetZoom(1.0), VirtualKey.Number0, VirtualKeyModifiers.Control));
        chMenu.Items.Add(new MenuFlyoutSeparator());
        chMenu.Items.Add(Ui.MenuItem("Delete chapter…", "\uE74D", () => _ = DeleteCurrentAsync(), VirtualKey.Delete));
        _chapterMore = new Button { Content = Ui.Icon("\uE712"), Flyout = chMenu };
        ToolTipService.SetToolTip(_chapterMore, "Chapter options");
        tools.Children.Add(_prev);
        tools.Children.Add(_next);
        tools.Children.Add(_edit);
        tools.Children.Add(_chapterMore);
        Grid.SetColumn(tools, 2);
        bar.Children.Add(tools);
        _content.Children.Add(bar);

        _reader = new ReaderView(_store) { OnPager = d => Step(d == "prev" ? -1 : 1), OnOpenPdf = win.OpenPdf };
        _pdf = new PdfViewer(win) { Visibility = Visibility.Collapsed };
        Grid.SetRow(_pdf, 1);
        _content.Children.Add(_pdf);
        Grid.SetRow(_reader, 1);
        _content.Children.Add(_reader);
        Grid.SetRow(_welcome, 1);
        _content.Children.Add(_welcome);

        _split = new SplitView
        {
            Pane = pane,
            Content = _content,
            IsPaneOpen = true,
            DisplayMode = SplitViewDisplayMode.Inline,
            OpenPaneLength = 300,
            PaneBackground = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        _split.SizeChanged += (_, e) => Adapt(e.NewSize.Width);

        Ui.Shortcut(_split, VirtualKey.N, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => win.OpenEditor(BookId, null));
        Ui.Shortcut(_split, VirtualKey.E, VirtualKeyModifiers.Control, EditCurrent);
        Ui.Shortcut(_split, VirtualKey.Up, VirtualKeyModifiers.Menu, () => Step(-1));
        Ui.Shortcut(_split, VirtualKey.Down, VirtualKeyModifiers.Menu, () => Step(+1));
        Ui.Shortcut(_split, VirtualKey.PageUp, VirtualKeyModifiers.Control, () => Step(-1));
        Ui.Shortcut(_split, VirtualKey.PageDown, VirtualKeyModifiers.Control, () => Step(+1));
        Ui.Shortcut(_split, VirtualKey.I, VirtualKeyModifiers.Control, () => _ = win.ImportMarkdownAsync(BookId));
        Ui.Shortcut(_split, VirtualKey.I, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = win.ImportPdfsAsync(BookId));
        Ui.Shortcut(_split, (VirtualKey)187, VirtualKeyModifiers.Control, () => _reader.SetZoom(_reader.Zoom + 0.1));
        Ui.Shortcut(_split, (VirtualKey)189, VirtualKeyModifiers.Control, () => _reader.SetZoom(_reader.Zoom - 0.1));
        Ui.Shortcut(_split, VirtualKey.Number0, VirtualKeyModifiers.Control, () => _reader.SetZoom(1.0));
        Ui.Shortcut(_split, VirtualKey.F9, VirtualKeyModifiers.None, () => _split.IsPaneOpen = !_split.IsPaneOpen);
        Ui.Shortcut(_list, VirtualKey.Delete, VirtualKeyModifiers.None, () => _ = DeleteCurrentAsync());
    }

    private void Adapt(double width)
    {
        var narrow = width < NarrowWidth;
        var mode = narrow ? SplitViewDisplayMode.Overlay : SplitViewDisplayMode.Inline;
        if (_split.DisplayMode == mode) return;
        _split.DisplayMode = mode;
        _split.IsPaneOpen = !narrow || _currentId == null;
    }

    public void OnShown() => Reload();
    public void Rebuild() => Reload();

    // ── data ────────────────────────────────────────────────────
    private void Reload()
    {
        if (_store.GetBook(BookId) is not { } book) return;   // deleted
        _book = book;
        _win.RefreshTitle();

        _bookHeader.Children.Clear();
        _bookHeader.Children.Add(LibraryView.Cover(_store, _book, 56, 84, small: true));
        var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, MaxWidth = 200 };
        var t = Ui.Text(_book.Title, "BodyStrongTextBlockStyle", wrap: TextWrapping.Wrap, maxLines: 2);
        meta.Children.Add(t);
        meta.Children.Add(Ui.Text(Ui.CountsLabel(_book.RegularCount, _book.InfoCount), "CaptionTextBlockStyle", secondary: true));
        if (_book.Description.Length > 0)
            meta.Children.Add(Ui.Text(_book.Description, "CaptionTextBlockStyle", secondary: true, wrap: TextWrapping.Wrap, maxLines: 3));
        _bookHeader.Children.Add(meta);

        _chapters = _store.ListChapters(BookId);
        _reloading = true;
        _rows.Clear();
        var n = 0;
        foreach (var c in _chapters) _rows.Add(new ChapterRow(c, c.IsInfo ? null : ++n, PdfOf(c) != null));
        _reloading = false;
        if (_currentId != null && _chapters.All(c => c.Id != _currentId)) _currentId = null;
        ShowChapter(_currentId);
    }

    private void SaveOrder()
    {
        _store.ReorderChapters(BookId, _rows.Select(r => r.Chapter.Id));
        Reload();
    }

    public void Preset(string chapterId) => _currentId = chapterId;

    public void Select(string? chapterId, bool reload = false)
    {
        if (chapterId != null) _currentId = chapterId;
        if (reload) Reload();
        else ShowChapter(_currentId);
    }

    /// <summary>The attachment id if this chapter is a PDF chapter (its whole text is one PDF embed).</summary>
    private string? PdfOf(Chapter c) =>
        Attachments.PdfChapterId(c.Content) is { } id && _store.ImageInfo(id) is { Mime: Attachments.PdfMime } ? id : null;

    private int Index() => _chapters.FindIndex(c => c.Id == _currentId);

    private void ShowChapter(string? id)
    {
        _currentId = id;
        var idx = Index();
        var has = idx >= 0;
        _prev.IsEnabled = has && idx > 0;
        _next.IsEnabled = _chapters.Count > 0 && idx < _chapters.Count - 1;
        _edit.Visibility = _chapterMore.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        _reloading = true;
        _list.SelectedIndex = idx;
        _reloading = false;

        if (!has)
        {
            _chapterTitle.Text = _book.Title;
            _chapterSub.Text = "";
            _welcome.Children.Clear();
            var panel = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420 };
            panel.Children.Add(new FontIcon { Glyph = "\uE736", FontSize = 48, FontFamily = new FontFamily(Theme.Glyphs), Foreground = Theme.Brush("TextFillColorTertiaryBrush") });
            var title = Ui.Text(_book.Title, "SubtitleTextBlockStyle", wrap: TextWrapping.Wrap);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            title.TextAlignment = TextAlignment.Center;
            var desc = Ui.Text(_chapters.Count > 0 ? "Pick a chapter to start reading." : "This book has no chapters yet.",
                               secondary: true, wrap: TextWrapping.Wrap);
            desc.HorizontalAlignment = HorizontalAlignment.Center;
            var btn = Ui.Button("\uE710", "New chapter", "New chapter (Ctrl+Shift+N)", () => _win.OpenEditor(BookId, null), accent: true);
            btn.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Children.Add(title);
            panel.Children.Add(desc);
            panel.Children.Add(btn);
            _welcome.Children.Add(panel);
            _welcome.Visibility = Visibility.Visible;
            _reader.Visibility = Visibility.Collapsed;
            _pdf.Visibility = Visibility.Collapsed;
            if (_split.DisplayMode == SplitViewDisplayMode.Overlay) _split.IsPaneOpen = true;
            return;
        }

        var ch = _chapters[idx];
        var number = _chapters.Take(idx + 1).Count(c => !c.IsInfo);
        _chapterTitle.Text = ch.Title;
        _chapterSub.Text = ch.IsInfo ? "Information" : $"Chapter {number}";
        _welcome.Visibility = Visibility.Collapsed;
        if (PdfOf(ch) is { } pdfId && _pdf.Load(pdfId, ch.Title))
        {
            _chapterSub.Text += " · PDF";
            _reader.Visibility = Visibility.Collapsed;
            _pdf.Visibility = Visibility.Visible;
        }
        else
        {
            _reader.Show(ch.IsInfo ? "Information" : $"Chapter {number}", ch.Title, ch.Content,
                         idx > 0 ? _chapters[idx - 1].Title : null,
                         idx + 1 < _chapters.Count ? _chapters[idx + 1].Title : null);
            _pdf.Visibility = Visibility.Collapsed;
            _reader.Visibility = Visibility.Visible;
        }
        if (_split.DisplayMode == SplitViewDisplayMode.Overlay) _split.IsPaneOpen = false;
    }

    private void Step(int delta)
    {
        if (_chapters.Count == 0) return;
        var idx = Index();
        var j = idx < 0 ? 0 : idx + delta;
        if (j >= 0 && j < _chapters.Count) ShowChapter(_chapters[j].Id);
    }

    private void EditCurrent()
    {
        if (_currentId != null) _win.OpenEditor(BookId, _currentId);
    }

    private void MoveCurrent(int delta)
    {
        var i = Index();
        var j = i + delta;
        if (i < 0 || j < 0 || j >= _rows.Count) return;
        _rows.Move(i, j);
        SaveOrder();
    }

    private async Task DeleteCurrentAsync()
    {
        var idx = Index();
        if (idx < 0) return;
        var ch = _chapters[idx];
        if (!await Ui.ConfirmAsync(_split.XamlRoot, $"Delete “{ch.Title}”?",
                "This chapter and its pictures will be removed permanently.", "Delete")) return;
        _store.DeleteChapter(ch.Id);
        var remaining = _chapters.Where(c => c.Id != ch.Id).ToList();
        _currentId = remaining.Count > 0 ? remaining[Math.Min(idx, remaining.Count - 1)].Id : null;
        Reload();
        _win.ShowMessage($"Deleted “{ch.Title}”");
    }
}

/// <summary>One row of the chapter list.</summary>
internal sealed class ChapterRow : Grid
{
    public Chapter Chapter { get; }

    public ChapterRow(Chapter chapter, int? number, bool isPdf = false)
    {
        Chapter = chapter;
        Padding = new Thickness(4, 6, 4, 6);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var num = Ui.Text(number?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "·", "CaptionTextBlockStyle", secondary: true);
        num.VerticalAlignment = VerticalAlignment.Center;
        num.HorizontalAlignment = HorizontalAlignment.Right;
        num.Margin = new Thickness(0, 0, 10, 0);
        Children.Add(num);
        var title = Ui.Text(chapter.Title);
        title.VerticalAlignment = VerticalAlignment.Center;
        ToolTipService.SetToolTip(title, chapter.Title);
        Grid.SetColumn(title, 1);
        Children.Add(title);
        var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(pills, 2);
        Children.Add(pills);
        if (isPdf)
        {
            var pdf = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(7, 1, 7, 2),
                Margin = new Thickness(8, 0, 0, 0),
                Background = Theme.Brush("SystemFillColorCriticalBackgroundBrush"),
                Child = new TextBlock { Text = "PDF", FontSize = 10, FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                                        Foreground = Theme.Brush("SystemFillColorCriticalBrush") },
            };
            ToolTipService.SetToolTip(pdf, "PDF document");
            pills.Children.Add(pdf);
        }
        if (chapter.IsInfo)
        {
            var pill = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(7, 1, 7, 2),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = Theme.Brush("AccentFillColorDefaultBrush"),
                Child = new TextBlock { Text = "INFO", FontSize = 10, FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                                        Foreground = Theme.Brush("TextOnAccentFillColorPrimaryBrush") },
            };
            ToolTipService.SetToolTip(pill, "Information chapter");
            pills.Children.Add(pill);
        }
    }
}
