using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Midgar.Core;
using Windows.System;

namespace Midgar;

/// <summary>The library: a grid of covers (drag to reorder) plus library-wide actions.</summary>
internal sealed class LibraryView : IView, IRebuildable
{
    public const double CoverW = 156, CoverH = 234;

    private readonly MainWindow _win;
    private readonly Grid _root = new();
    private readonly GridView _grid;
    private readonly ObservableCollection<BookCard> _cards = [];
    private readonly TextBlock _count;
    private readonly Grid _empty;
    private bool _reloading;

    public string Title => "Library";
    public UIElement Root => _root;

    public LibraryView(MainWindow win)
    {
        _win = win;
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ── header ──
        var header = new Grid { Margin = new Thickness(36, 20, 36, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel { Spacing = 2 };
        titles.Children.Add(Ui.Text("Library", "TitleTextBlockStyle"));
        _count = Ui.Text("", secondary: true);
        titles.Children.Add(_count);
        header.Children.Add(titles);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(Ui.Button("\uE710", "New book", "New book (Ctrl+N)", () => _ = win.NewBookAsync(), accent: true));
        var menu = new MenuFlyout();
        menu.Items.Add(Ui.MenuItem("Import books from export…", "\uE8B5", () => _ = win.ImportZipAsync()));
        menu.Items.Add(Ui.MenuItem("Export library as Markdown…", "\uEDE1", () => _ = win.ExportAsync(null, "Midgar Library")));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Ui.MenuItem("Back up library…", "\uE8F1", () => _ = win.BackupAsync(), VirtualKey.B,
                                   VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift));
        menu.Items.Add(Ui.MenuItem("Restore from backup…", "\uE777", () => _ = win.RestoreAsync()));
        menu.Items.Add(Ui.MenuItem("Open data folder", "\uE838", win.OpenDataFolder));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Ui.MenuItem("Keyboard shortcuts", "\uE765", () => _ = win.ShowShortcutsAsync()));
        menu.Items.Add(Ui.MenuItem("About Midgar", "\uE946", () => _ = win.ShowAboutAsync()));
        var more = new Button { Content = Ui.Icon("\uE712"), Flyout = menu };
        ToolTipService.SetToolTip(more, "More options");
        actions.Children.Add(more);
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        _root.Children.Add(header);

        // ── grid ──
        _grid = new GridView
        {
            ItemsSource = _cards,
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = true,
            CanDragItems = true,
            CanReorderItems = true,
            AllowDrop = true,
            Padding = new Thickness(28, 8, 28, 36),
        };
        _grid.ItemClick += (sender, e) => { if (e.ClickedItem is BookCard c) _ = win.OpenBookAsync(c.Book.Id); };
        _grid.DragItemsCompleted += (_, _) => SaveOrder();
        Grid.SetRow(_grid, 1);
        _root.Children.Add(_grid);

        _empty = EmptyState(win);
        Grid.SetRow(_empty, 1);
        _root.Children.Add(_empty);

        Ui.Shortcut(_root, VirtualKey.N, VirtualKeyModifiers.Control, () => _ = win.NewBookAsync());
        Ui.Shortcut(_root, VirtualKey.B, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = win.BackupAsync());
    }

    private static Grid EmptyState(MainWindow win)
    {
        var panel = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420 };
        panel.Children.Add(new FontIcon { Glyph = "\uE82D", FontSize = 56, FontFamily = new FontFamily(Theme.Glyphs),
                                          Foreground = Theme.Brush("TextFillColorTertiaryBrush") });
        var title = Ui.Text("Your library is empty", "SubtitleTextBlockStyle");
        title.HorizontalAlignment = HorizontalAlignment.Center;
        var desc = Ui.Text("Create a book to start writing. Everything stays on this PC.", secondary: true, wrap: TextWrapping.Wrap);
        desc.TextAlignment = TextAlignment.Center;
        var btn = Ui.Button("\uE710", "New book", "New book (Ctrl+N)", () => _ = win.NewBookAsync(), accent: true);
        btn.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(title);
        panel.Children.Add(desc);
        panel.Children.Add(btn);
        return new Grid { Children = { panel } };
    }

    public void OnShown() => Reload();
    public void Rebuild() => Reload();

    private void Reload()
    {
        _reloading = true;
        var books = _win.Store.ListBooks();
        _cards.Clear();
        foreach (var b in books) _cards.Add(new BookCard(_win, b, this));
        _count.Text = books.Count == 0 ? "" : Ui.Plural(books.Count, "book");
        _empty.Visibility = books.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _grid.Visibility = books.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _reloading = false;
    }

    private void SaveOrder()
    {
        if (_reloading) return;
        _win.Store.ReorderBooks(_cards.Select(c => c.Book.Id));
    }

    public void Move(string bookId, int delta)
    {
        var i = _cards.ToList().FindIndex(c => c.Book.Id == bookId);
        var j = Math.Clamp(i + delta, 0, _cards.Count - 1);
        if (i < 0 || i == j) return;
        _cards.Move(i, j);
        SaveOrder();
    }

    // ── cover rendering (shared with the book view and dialog) ───
    public static string Initials(string title)
    {
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetterOrDigit(w[0])).Take(2).ToList();
        var s = words.Count > 0 ? string.Concat(words.Select(w => w[0])) : title.Length > 0 ? title[..1] : "?";
        return s.ToUpperInvariant();
    }

    public static FrameworkElement Cover(Store store, Book book, double w = CoverW, double h = CoverH, bool small = false)
    {
        var border = new Border
        {
            Width = w,
            Height = h,
            CornerRadius = new CornerRadius(small ? 4 : 8),
            BorderThickness = new Thickness(1),
            BorderBrush = Theme.Brush("CardStrokeColorDefaultBrush"),
        };
        if (book.CoverId != null)
        {
            var img = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            border.Child = img;
            _ = SetSourceAsync(store, book.CoverId, img, (int)(w * 2), border, book, small);
        }
        else
        {
            Placeholder(border, book, small);
        }
        return border;
    }

    private static async Task SetSourceAsync(Store store, string id, Image img, int width, Border border, Book book, bool small)
    {
        var src = await ImageService.ThumbnailAsync(store, id, width);
        if (src != null) img.Source = src;
        else Placeholder(border, book, small);
    }

    private static void Placeholder(Border border, Book book, bool small)
    {
        border.Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
            GradientStops =
            {
                new GradientStop { Color = Theme.Accent, Offset = 0 },
                new GradientStop { Color = Theme.AccentDark, Offset = 1 },
            },
        };
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 8, Margin = new Thickness(10) };
        panel.Children.Add(new TextBlock
        {
            Text = Initials(book.Title), FontSize = small ? 16 : 36, FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), HorizontalAlignment = HorizontalAlignment.Center,
        });
        if (!small)
            panel.Children.Add(new TextBlock
            {
                Text = book.Title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White) { Opacity = 0.9 },
            });
        border.Child = panel;
    }
}

/// <summary>One book in the library grid (the item itself is the visual).</summary>
internal sealed class BookCard : Grid
{
    public Book Book { get; }

    public BookCard(MainWindow win, Book book, LibraryView library)
    {
        Book = book;
        Width = LibraryView.CoverW + 16;
        Padding = new Thickness(8, 10, 8, 6);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var cover = LibraryView.Cover(win.Store, book);
        cover.HorizontalAlignment = HorizontalAlignment.Center;
        Children.Add(cover);

        var info = new Grid { Margin = new Thickness(2, 12, 0, 0) };
        info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        info.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 1 };
        var title = Ui.Text(book.Title, "BodyStrongTextBlockStyle");
        ToolTipService.SetToolTip(title, book.Title);
        text.Children.Add(title);
        text.Children.Add(Ui.Text(Ui.CountsLabel(book.RegularCount, book.InfoCount), "CaptionTextBlockStyle", secondary: true));
        info.Children.Add(text);

        var menu = new MenuFlyout();
        menu.Items.Add(Ui.MenuItem("Open", "\uE8E5", () => _ = win.OpenBookAsync(book.Id)));
        menu.Items.Add(Ui.MenuItem("Edit details…", "\uE70F", () => _ = win.EditBookAsync(book.Id)));
        menu.Items.Add(Ui.MenuItem("Export as Markdown…", "\uEDE1", () => _ = win.ExportAsync([book.Id], book.Title)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Ui.MenuItem("Move earlier", "\uE76B", () => library.Move(book.Id, -1)));
        menu.Items.Add(Ui.MenuItem("Move later", "\uE76C", () => library.Move(book.Id, +1)));
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(Ui.MenuItem("Delete book…", "\uE74D", () => _ = win.DeleteBookAsync(book.Id)));
        var more = new Button
        {
            Content = Ui.Icon("\uE712", 14),
            Flyout = menu,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(more, "Book options");
        Grid.SetColumn(more, 1);
        info.Children.Add(more);
        Grid.SetRow(info, 1);
        Children.Add(info);
        ContextFlyout = menu;
        AutomationProperties.SetName(this, book.Title);
    }
}

file static class AutomationProperties
{
    public static void SetName(DependencyObject o, string name) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(o, name);
}
