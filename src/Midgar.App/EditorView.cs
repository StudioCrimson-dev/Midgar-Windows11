using System.Text.RegularExpressions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Midgar.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace Midgar;

/// <summary>The chapter editor: Markdown source, formatting toolbar, live preview, pictures.</summary>
internal sealed partial class EditorView : IView
{
    private readonly MainWindow _win;
    private readonly Store _store;
    private readonly string _bookId;
    private string? _chapterId;
    private readonly HashSet<string> _session = [];
    private bool _loading = true;
    private (string Title, string Text, bool Info) _saved;

    private readonly Grid _root = new();
    private readonly TextBox _title, _text;
    private readonly CheckBox _info;
    private readonly SelectorBar _tabs;
    private readonly ReaderView _preview;
    private readonly Grid _writePane = new();
    private readonly TextBlock _state = Ui.Text("", "CaptionTextBlockStyle", secondary: true);
    private readonly TextBlock _counts = Ui.Text("", "CaptionTextBlockStyle", secondary: true);

    public bool Dirty { get; private set; }
    public string Title => (Dirty ? "• " : "") + (_title.Text.Trim() is { Length: > 0 } t ? t : _chapterId == null ? "New chapter" : "Untitled chapter");
    public UIElement Root => _root;

    public EditorView(MainWindow win, string bookId, string? chapterId)
    {
        _win = win;
        _store = win.Store;
        _bookId = bookId;
        _chapterId = chapterId;
        var chapter = chapterId != null ? _store.GetChapter(chapterId) : null;
        var book = _store.GetBook(bookId);

        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                       // toolbar
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });  // body
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                       // status

        // ── top bar: tabs | formatting | save ──
        var top = new Grid { Margin = new Thickness(16, 4, 16, 4) };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _tabs = new SelectorBar { VerticalAlignment = VerticalAlignment.Center };
        _tabs.Items.Add(new SelectorBarItem { Text = "Write", Icon = new FontIcon { Glyph = "\uE70F", FontFamily = new FontFamily(Theme.Glyphs) }, IsSelected = true });
        _tabs.Items.Add(new SelectorBarItem { Text = "Preview", Icon = new FontIcon { Glyph = "\uE8A1", FontFamily = new FontFamily(Theme.Glyphs) } });
        _tabs.SelectionChanged += (_, _) => OnTab();
        top.Children.Add(_tabs);

        var format = new CommandBar
        {
            DefaultLabelPosition = CommandBarDefaultLabelPosition.Collapsed,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            OverflowButtonVisibility = CommandBarOverflowButtonVisibility.Auto,
        };
        void Cmd(string glyph, string label, Action a, string? textGlyph = null)
        {
            IconElement icon = textGlyph == null
                ? new FontIcon { Glyph = glyph, FontFamily = new FontFamily(Theme.Glyphs) }
                : new FontIcon { Glyph = textGlyph, FontFamily = new FontFamily("Segoe UI"), FontWeight = Microsoft.UI.Text.FontWeights.Bold };
            var b = new AppBarButton { Icon = icon, Label = label };
            ToolTipService.SetToolTip(b, label);
            b.Click += (_, _) => a();
            format.PrimaryCommands.Add(b);
        }
        Cmd("", "Heading", () => LinePrefix("# "), "H1");
        Cmd("", "Subheading", () => LinePrefix("## "), "H2");
        format.PrimaryCommands.Add(new AppBarSeparator());
        Cmd("\uE8DD", "Bold (Ctrl+B)", () => Wrap("**", "**", "bold text"));
        Cmd("\uE8DB", "Italic (Ctrl+I)", () => Wrap("*", "*", "italic text"));
        Cmd("\uEDE0", "Strikethrough", () => Wrap("~~", "~~", "text"));
        format.PrimaryCommands.Add(new AppBarSeparator());
        Cmd("\uE9B2", "Quote", () => LinePrefix("> "));
        Cmd("\uE8FD", "Bulleted list", () => LinePrefix("- "));
        Cmd("", "Numbered list", () => LinePrefix("1. "), "1.");
        Cmd("\uE738", "Scene break", () => InsertBlock("---"));
        format.PrimaryCommands.Add(new AppBarSeparator());
        Cmd("\uE71B", "Link (Ctrl+K)", InsertLink);
        Cmd("\uE91B", "Insert pictures or PDFs (Ctrl+Shift+I) — you can also paste or drop them", () => _ = PickImagesAsync());
        Grid.SetColumn(format, 1);
        top.Children.Add(format);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var save = Ui.Button("\uE74E", "Save", "Save chapter (Ctrl+S)", () => Save(), accent: true);
        right.Children.Add(save);
        Grid.SetColumn(right, 2);
        top.Children.Add(right);
        _root.Children.Add(top);

        // ── write pane ──
        _title = new TextBox
        {
            Text = chapter?.Title ?? "",
            PlaceholderText = "Chapter title",
            FontSize = 28,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Padding = new Thickness(0, 4, 0, 4),
        };
        _title.TextChanged += (_, _) => MarkDirty();
        _title.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) { e.Handled = true; _text!.Focus(FocusState.Keyboard); } };
        _info = new CheckBox { Content = "Information chapter", IsChecked = chapter?.IsInfo == true };
        ToolTipService.SetToolTip(_info, "Notes, glossaries, worldbuilding — listed and counted separately from story chapters");
        _info.Checked += (_, _) => MarkDirty();
        _info.Unchecked += (_, _) => MarkDirty();

        // AcceptsReturn must be set before Text: a single-line TextBox drops everything after the first line break.
        _text = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            IsSpellCheckEnabled = true,
            PlaceholderText = "Begin writing… Markdown is supported. Paste or drop pictures here.",
            FontFamily = new FontFamily(_store.GetSetting("editor.mono") == "1" ? "Cascadia Mono, Consolas" : Theme.SerifFonts),
            FontSize = 17,
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Padding = new Thickness(0, 12, 0, 12),
            AllowDrop = true,
        };
        _text.Text = chapter?.Content ?? "";
        ScrollViewer.SetVerticalScrollBarVisibility(_text, ScrollBarVisibility.Auto);
        _text.TextChanged += (_, _) => { MarkDirty(); UpdateStatus(); };
        _text.Paste += OnPaste;
        _text.AddHandler(UIElement.DragOverEvent, new DragEventHandler(OnDragOver), true);
        _text.AddHandler(UIElement.DropEvent, new DragEventHandler(OnDrop), true);

        var column = new Grid { MaxWidth = 820, Padding = new Thickness(32, 12, 32, 0) };
        column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        column.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        column.Children.Add(_title);
        Grid.SetRow(_info, 1);
        column.Children.Add(_info);
        var rule = new Border { Height = 1, Background = Theme.Brush("DividerStrokeColorDefaultBrush"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 8, 0, 0) };
        Grid.SetRow(rule, 2);
        column.Children.Add(rule);
        var textHost = new Grid { Margin = new Thickness(0, 9, 0, 0) };
        textHost.Children.Add(_text);
        Grid.SetRow(textHost, 2);
        column.Children.Add(textHost);
        _writePane.Children.Add(column);
        Grid.SetRow(_writePane, 1);
        _root.Children.Add(_writePane);

        _preview = new ReaderView(_store) { Visibility = Visibility.Collapsed };
        Grid.SetRow(_preview, 1);
        _root.Children.Add(_preview);

        // ── status bar ──
        var status = new Grid
        {
            Padding = new Thickness(20, 6, 20, 8),
            BorderBrush = Theme.Brush("DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
        };
        status.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        status.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        status.Children.Add(_state);
        Grid.SetColumn(_counts, 1);
        status.Children.Add(_counts);
        Grid.SetRow(status, 2);
        _root.Children.Add(status);
        _bookTitle = book?.Title ?? "";

        // ── shortcuts ──
        Ui.Shortcut(_root, VirtualKey.S, VirtualKeyModifiers.Control, () => Save());
        Ui.Shortcut(_root, VirtualKey.Escape, VirtualKeyModifiers.None, () => _ = win.GoBackAsync());
        Ui.Shortcut(_root, VirtualKey.B, VirtualKeyModifiers.Control, () => Wrap("**", "**", "bold text"));
        Ui.Shortcut(_root, VirtualKey.I, VirtualKeyModifiers.Control, () => Wrap("*", "*", "italic text"));
        Ui.Shortcut(_root, VirtualKey.K, VirtualKeyModifiers.Control, InsertLink);
        Ui.Shortcut(_root, VirtualKey.I, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = PickImagesAsync());
        Ui.Shortcut(_root, VirtualKey.P, VirtualKeyModifiers.Control, () =>
            _tabs.SelectedItem = _tabs.Items[_tabs.SelectedItem == _tabs.Items[0] ? 1 : 0]);

        _saved = Snapshot();
        _loading = false;
        UpdateStatus();
        _root.Loaded += (_, _) =>
        {
            if (chapter == null) _title.Focus(FocusState.Programmatic);
            else { _text.Focus(FocusState.Programmatic); _text.SelectionStart = 0; }
        };
    }

    private readonly string _bookTitle;

    public void OnShown() => _win.RefreshTitle();

    public void ShowPreview() => _tabs.SelectedItem = _tabs.Items[1];

    public ReaderView Preview => _preview;

    // ── state ────────────────────────────────────────────────────
    private static string Normalize(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    private (string, string, bool) Snapshot() => (_title.Text.Trim(), Normalize(_text.Text), _info.IsChecked == true);

    /// <summary>"Unsaved" means different from what was last saved — not merely "edited".</summary>
    private void MarkDirty()
    {
        if (_loading) return;
        var dirty = Snapshot() != _saved;
        if (dirty != Dirty)
        {
            Dirty = dirty;
            _win.RefreshTitle();
        }
        UpdateStatus();
    }

    [GeneratedRegex(@"[\w'’-]+")]
    private static partial Regex WordRe();

    [GeneratedRegex(@"!\[[^\]]*\]\([^)]*\)")]
    private static partial Regex ImageRe();

    private void UpdateStatus()
    {
        var text = _text.Text;
        var words = WordRe().Matches(ImageRe().Replace(text, "")).Count;
        _counts.Text = $"{Ui.Plural(words, "word")}  ·  {Ui.Plural(text.Length, "character")}";
        _state.Text = Dirty ? "● Unsaved changes" : _bookTitle;
        _state.Foreground = Dirty ? Theme.Brush("SystemFillColorCautionBrush") : Theme.Brush("TextFillColorSecondaryBrush");
    }

    private void OnTab()
    {
        var preview = _tabs.SelectedItem == _tabs.Items[1];
        _writePane.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
        _preview.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        if (preview)
            _preview.Show(_info.IsChecked == true ? "Information" : "Preview",
                          _title.Text.Trim() is { Length: > 0 } t ? t : "Untitled chapter", _text.Text);
    }

    // ── text helpers ─────────────────────────────────────────────
    // WinUI's TextBox reports selection in a text where line breaks are single '\r' characters.
    private void Replace(int start, int length, string insert, int selectFrom, int selectLength)
    {
        var text = _text.Text;
        _text.Text = text[..start] + insert + text[(start + length)..];
        _text.Select(selectFrom, selectLength);
        _text.Focus(FocusState.Programmatic);
    }

    private void Wrap(string before, string after, string placeholder)
    {
        if (_tabs.SelectedItem != _tabs.Items[0]) return;
        int start = _text.SelectionStart, len = _text.SelectionLength;
        if (len > 0)
        {
            var sel = _text.Text.Substring(start, len);
            Replace(start, len, before + sel + after, start + before.Length, sel.Length);
        }
        else
        {
            Replace(start, 0, before + placeholder + after, start + before.Length, placeholder.Length);
        }
    }

    private void LinePrefix(string prefix)
    {
        var text = _text.Text;
        int start = _text.SelectionStart, end = start + _text.SelectionLength;
        var lineStart = start == 0 ? 0 : text.LastIndexOf('\r', Math.Max(0, start - 1)) + 1;
        if (start > 0 && text[start - 1] == '\r') lineStart = start;
        var lineEnd = text.IndexOf('\r', end);
        if (lineEnd < 0) lineEnd = text.Length;
        var lines = text[lineStart..lineEnd].Split('\r').Select(l =>
            l.StartsWith(prefix, StringComparison.Ordinal) ? l[prefix.Length..]
                : prefix + Regex.Replace(l, @"^(#{1,6} |> |- |\d+\. )", ""));
        var joined = string.Join("\r", lines);
        Replace(lineStart, lineEnd - lineStart, joined, lineStart + joined.Length, 0);
    }

    private void InsertBlock(string block)
    {
        var start = _text.SelectionStart;
        var lead = start == 0 || _text.Text[start - 1] == '\r' ? "" : "\r";
        var insert = $"{lead}\r{block}\r\r";
        Replace(start, _text.SelectionLength, insert, start + insert.Length, 0);
    }

    private void InsertLink()
    {
        int start = _text.SelectionStart, len = _text.SelectionLength;
        if (len > 0)
        {
            var label = _text.Text.Substring(start, len);
            var insert = $"[{label}](https://)";
            Replace(start, len, insert, start + label.Length + 3, "https://".Length);
        }
        else
        {
            Wrap("[", "](https://)", "link text");
        }
    }

    // ── pictures ─────────────────────────────────────────────────
    private async Task InsertImagesAsync(IReadOnlyList<(string Name, byte[] Data)> items)
    {
        var refs = new List<string>();
        var failed = 0;
        foreach (var (name, data) in items)
        {
            try
            {
                var (blob, mime) = Attachments.IsPdf(data)
                    ? (data, Attachments.PdfMime)                          // PDFs are kept exactly as they are
                    : await ImageService.PrepareAsync(data, name);
                var id = _store.AddImage(mime, blob);
                _session.Add(id);
                var alt = Regex.Replace(Path.GetFileNameWithoutExtension(name), "[-_]+", " ").Trim();
                if (alt.Equals("image", StringComparison.OrdinalIgnoreCase) || alt.Equals("pasted", StringComparison.OrdinalIgnoreCase)) alt = "";
                refs.Add($"![{alt}](img:{id})");
            }
            catch (InvalidDataException)
            {
                failed++;
            }
        }
        if (refs.Count > 0)
        {
            var start = _text.SelectionStart;
            var lead = start == 0 || _text.Text[start - 1] == '\r' ? "" : "\r";
            var insert = lead + string.Join("\r\r", refs) + "\r";
            Replace(start, _text.SelectionLength, insert, start + insert.Length, 0);
        }
        if (failed > 0) _win.ShowMessage($"{Ui.Plural(failed, "file")} couldn't be read as a picture or PDF", InfoBarSeverity.Warning);
    }

    private async Task PickImagesAsync()
    {
        var paths = await Ui.PickFilesAsync(_win, [.. Images.Extensions, ".pdf"]);
        if (paths.Count > 0) await InsertImagesAsync(await Ui.ReadAllAsync(paths));
    }

    private async void OnPaste(object sender, TextControlPasteEventArgs e)
    {
        var content = Clipboard.GetContent();
        if (content.Contains(StandardDataFormats.Text)) return;   // normal text paste
        if (content.Contains(StandardDataFormats.Bitmap))
        {
            e.Handled = true;
            var reference = await content.GetBitmapAsync();
            using var stream = await reference.OpenReadAsync();
            var bytes = new byte[stream.Size];
            using (var reader = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0)))
            {
                await reader.LoadAsync((uint)stream.Size);
                reader.ReadBytes(bytes);
            }
            await InsertImagesAsync([("pasted.png", bytes)]);
        }
        else if (content.Contains(StandardDataFormats.StorageItems))
        {
            e.Handled = true;
            await InsertStorageItemsAsync(await content.GetStorageItemsAsync());
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Insert picture";
            e.Handled = true;
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        await InsertStorageItemsAsync(await e.DataView.GetStorageItemsAsync());
    }

    private async Task InsertStorageItemsAsync(IReadOnlyList<IStorageItem> items)
    {
        var paths = items.OfType<StorageFile>().Select(f => f.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (paths.Count > 0) await InsertImagesAsync(await Ui.ReadAllAsync(paths));
    }

    // ── save / leave ─────────────────────────────────────────────
    private bool Save(bool quiet = false)
    {
        var title = _title.Text.Trim();
        var content = Normalize(_text.Text);
        var isInfo = _info.IsChecked == true;
        try
        {
            if (_chapterId != null) _store.UpdateChapter(_chapterId, title, content, isInfo);
            else _chapterId = _store.CreateChapter(_bookId, title, content, isInfo).Id;
            _store.DiscardPending(_session);   // pictures removed from the text before saving are garbage now
            _session.Clear();
        }
        catch (Exception err) when (err is Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            _win.ShowMessage($"Couldn't save: {err.Message}", InfoBarSeverity.Error);
            return false;
        }
        _saved = Snapshot();
        Dirty = false;
        _win.RefreshTitle();
        UpdateStatus();
        if (!quiet) _win.ShowMessage("Chapter saved");
        return true;
    }

    private void Discard()
    {
        _store.DiscardPending(_session);
        _session.Clear();
        Dirty = false;
    }

    public async Task<bool> CanLeaveAsync()
    {
        if (!Dirty)
        {
            Discard();
            Leave();
            return true;
        }
        var dlg = new ContentDialog
        {
            Title = "Save changes?",
            Content = "This chapter has unsaved changes. Changes you don't save are lost.",
            PrimaryButtonText = "Save",
            SecondaryButtonText = "Don't save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        switch (await Ui.ShowAsync(dlg, _root.XamlRoot))
        {
            case ContentDialogResult.Primary when Save(quiet: true):
                Leave();
                return true;
            case ContentDialogResult.Secondary:
                Discard();
                Leave();
                return true;
            default:
                return false;
        }
    }

    /// <summary>Tell the book view which chapter to show when we return to it.</summary>
    private void Leave()
    {
        if (_chapterId != null) _win.SetReturnChapter(_bookId, _chapterId);
    }
}
