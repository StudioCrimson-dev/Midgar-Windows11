using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Midgar.Core;

namespace Midgar;

/// <summary>New / Edit book dialog: cover, title, description.</summary>
internal static class BookDialog
{
    /// <summary>Shows the dialog; returns the saved book, or null if cancelled.</summary>
    public static async Task<Book?> ShowAsync(MainWindow win, Book? book)
    {
        var store = win.Store;
        var session = new HashSet<string>();
        string? coverId = book?.CoverId;

        var title = new TextBox { Header = "Title", Text = book?.Title ?? "", PlaceholderText = "Book title", MaxLength = 200 };
        var desc = new TextBox
        {
            Header = "Description (optional)",
            PlaceholderText = "What is this book about?",
            AcceptsReturn = true,                  // before Text, or multi-line text is cut off
            TextWrapping = TextWrapping.Wrap,
            Height = 140,
            MaxLength = 1000,
        };
        desc.Text = book?.Description ?? "";
        ScrollViewer.SetVerticalScrollBarVisibility(desc, ScrollBarVisibility.Auto);

        var coverHost = new Border { Width = 132, Height = 198 };
        var remove = new HyperlinkButton { Content = "Remove cover", HorizontalAlignment = HorizontalAlignment.Center };
        void RefreshCover()
        {
            var preview = new Book("", title.Text.Trim() is { Length: > 0 } t ? t : "New book", "", coverId, 0, 0);
            coverHost.Child = LibraryView.Cover(store, preview, 132, 198);
            remove.Visibility = coverId != null ? Visibility.Visible : Visibility.Collapsed;
        }
        remove.Click += (_, _) => { coverId = null; RefreshCover(); };
        var choose = new Button { Content = "Choose cover…", HorizontalAlignment = HorizontalAlignment.Stretch };
        choose.Click += async (_, _) =>
        {
            var paths = await Ui.PickFilesAsync(win, Images.Extensions, multiple: false);
            if (paths.Count == 0) return;
            try
            {
                var data = await File.ReadAllBytesAsync(paths[0]);
                var (blob, mime) = await ImageService.PrepareAsync(data, paths[0], 1200);
                coverId = store.AddImage(mime, blob);
                session.Add(coverId);
                RefreshCover();
            }
            catch (InvalidDataException)
            {
                win.ShowMessage("That file couldn't be read as a picture", InfoBarSeverity.Warning);
            }
        };

        var coverColumn = new StackPanel { Spacing = 8, Width = 132 };
        coverColumn.Children.Add(coverHost);
        coverColumn.Children.Add(choose);
        coverColumn.Children.Add(remove);
        var fields = new StackPanel { Spacing = 16, Width = 320 };
        fields.Children.Add(title);
        fields.Children.Add(desc);
        var body = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 24 };
        body.Children.Add(coverColumn);
        body.Children.Add(fields);

        var dialog = new ContentDialog
        {
            Title = book == null ? "New book" : "Edit book",
            Content = body,
            PrimaryButtonText = book == null ? "Create" : "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = title.Text.Trim().Length > 0,
        };
        title.TextChanged += (_, _) =>
        {
            dialog.IsPrimaryButtonEnabled = title.Text.Trim().Length > 0;
            if (coverId == null) RefreshCover();
        };
        RefreshCover();
        dialog.Opened += (_, _) => title.Focus(FocusState.Programmatic);

        Book? saved = null;
        try
        {
            if (await Ui.ShowAsync(dialog, win.Content.XamlRoot) == ContentDialogResult.Primary)
            {
                if (book != null)
                {
                    store.UpdateBook(book.Id, title.Text, desc.Text.Replace('\r', '\n'), coverId);
                    saved = store.GetBook(book.Id);
                }
                else
                {
                    saved = store.CreateBook(title.Text, desc.Text.Replace('\r', '\n'), coverId);
                }
            }
        }
        finally
        {
            // Release this session's uploads; GC keeps whichever one became the cover.
            store.DiscardPending(session);
        }
        return saved;
    }
}
