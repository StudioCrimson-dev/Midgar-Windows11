using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using Windows.System;

namespace Midgar;

/// <summary>Lookups into the Fluent (WinUI) resource set.</summary>
internal static class Theme
{
    public static ResourceDictionary Build() => [];

    // Lookups never throw: a missing resource degrades the look, never crashes the app.
    private static object? Find(string key) =>
        Application.Current.Resources.TryGetValue(key, out var v) ? v : null;

    public static Style? Style(string key) => Find(key) as Style;

    public static Brush Brush(string key) =>
        Find(key) as Brush ?? new SolidColorBrush(Microsoft.UI.Colors.Gray) { Opacity = 0.5 };

    public static Windows.UI.Color Color(string key) =>
        Find(key) is Windows.UI.Color c ? c : Windows.UI.Color.FromArgb(255, 0, 103, 192);

    public static Windows.UI.Color Accent => Color("SystemAccentColor");
    public static Windows.UI.Color AccentDark => Color("SystemAccentColorDark2");
    public static Windows.UI.Color AccentLight => Color("SystemAccentColorLight1");

    public static string Hex(Windows.UI.Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

    public const string SerifFonts = "Georgia, 'Cambria', 'Sitka Text', serif";
    public const string Glyphs = "Segoe Fluent Icons, Segoe MDL2 Assets";
}

internal static class Ui
{
    public static string Plural(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";

    public static string CountsLabel(int regular, int info) =>
        Plural(regular, "chapter") + (info > 0 ? $" · {info} info" : "");

    public static TextBlock Text(string text, string? style = null, double? size = null, bool secondary = false,
                                 TextWrapping wrap = TextWrapping.NoWrap, int maxLines = 0)
    {
        var t = new TextBlock { Text = text, TextWrapping = wrap, TextTrimming = TextTrimming.CharacterEllipsis };
        if (style != null && Theme.Style(style) is { } st) t.Style = st;
        if (size != null) t.FontSize = size.Value;
        if (secondary) t.Foreground = Theme.Brush("TextFillColorSecondaryBrush");
        if (maxLines > 0) t.MaxLines = maxLines;
        return t;
    }

    public static FontIcon Icon(string glyph, double size = 16) =>
        new() { Glyph = glyph, FontSize = size, FontFamily = new FontFamily(Theme.Glyphs) };

    /// <summary>An icon (+ optional label) button.</summary>
    public static Button Button(string glyph, string? label, string tooltip, Action onClick, bool accent = false)
    {
        object content = label == null
            ? Icon(glyph)
            : new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children = { Icon(glyph), new TextBlock { Text = label } },
            };
        var b = new Button { Content = content };
        if (accent && Theme.Style("AccentButtonStyle") is { } st) b.Style = st;
        ToolTipService.SetToolTip(b, tooltip);
        b.Click += (_, _) => onClick();
        return b;
    }

    public static MenuFlyoutItem MenuItem(string text, string glyph, Action onClick, VirtualKey? key = null,
                                          VirtualKeyModifiers mods = VirtualKeyModifiers.None)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = Icon(glyph) };
        item.Click += (_, _) => onClick();
        if (key != null)
            item.KeyboardAcceleratorTextOverride = AcceleratorText(key.Value, mods);
        return item;
    }

    public static string AcceleratorText(VirtualKey key, VirtualKeyModifiers mods)
    {
        var parts = new List<string>();
        if (mods.HasFlag(VirtualKeyModifiers.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(VirtualKeyModifiers.Shift)) parts.Add("Shift");
        if (mods.HasFlag(VirtualKeyModifiers.Menu)) parts.Add("Alt");
        parts.Add(key switch
        {
            VirtualKey.Left => "←",
            VirtualKey.Right => "→",
            VirtualKey.Up => "↑",
            VirtualKey.Down => "↓",
            (VirtualKey)187 => "=",
            (VirtualKey)189 => "-",
            >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((int)key - (int)VirtualKey.Number0).ToString(),
            _ => key.ToString(),
        });
        return string.Join("+", parts);
    }

    /// <summary>Attach a keyboard shortcut that works while <paramref name="scope"/> is on screen.</summary>
    public static void Shortcut(UIElement scope, VirtualKey key, VirtualKeyModifiers mods, Action action)
    {
        var acc = new KeyboardAccelerator { Key = key, Modifiers = mods };
        acc.Invoked += (_, e) =>
        {
            e.Handled = true;
            action();
        };
        scope.KeyboardAccelerators.Add(acc);
        scope.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
    }

    // ── dialogs ─────────────────────────────────────────────────
    private static readonly SemaphoreSlim DialogGate = new(1, 1);

    /// <summary>Show a ContentDialog; WinUI allows only one at a time, so calls are serialised.</summary>
    public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog, XamlRoot root)
    {
        await DialogGate.WaitAsync();
        try
        {
            dialog.XamlRoot = root;
            dialog.Style ??= Theme.Style("DefaultContentDialogStyle");
            return await dialog.ShowAsync();
        }
        finally
        {
            DialogGate.Release();
        }
    }

    public static async Task<bool> ConfirmAsync(XamlRoot root, string title, string message, string action)
    {
        var dlg = new ContentDialog
        {
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = action,
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        return await ShowAsync(dlg, root) == ContentDialogResult.Primary;
    }

    // ── file pickers (unpackaged apps must bind pickers to the window handle) ──
    private static T Bind<T>(T picker, Window window) where T : class
    {
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        return picker;
    }

    public static async Task<IReadOnlyList<string>> PickFilesAsync(Window window, IEnumerable<string> extensions, bool multiple = true)
    {
        var picker = Bind(new FileOpenPicker { ViewMode = PickerViewMode.List }, window);
        foreach (var e in extensions) picker.FileTypeFilter.Add(e);
        if (multiple)
        {
            var files = await picker.PickMultipleFilesAsync();
            return files?.Select(f => f.Path).ToList() ?? [];
        }
        var file = await picker.PickSingleFileAsync();
        return file == null ? [] : [file.Path];
    }

    public static async Task<string?> PickSaveAsync(Window window, string suggestedName, string typeName, string extension)
    {
        var picker = Bind(new FileSavePicker { SuggestedFileName = suggestedName }, window);
        picker.FileTypeChoices.Add(typeName, new List<string> { extension });
        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }

    public static Task<(string Name, byte[] Data)[]> ReadAllAsync(IEnumerable<string> paths) =>
        Task.WhenAll(paths.Select(async p => (System.IO.Path.GetFileName(p), await File.ReadAllBytesAsync(p))));
}
