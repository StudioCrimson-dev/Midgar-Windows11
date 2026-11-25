using Midgar.Core;

namespace Midgar;

/// <summary>
/// Automated walk-through used by CI (only when <c>MIDGAR_SMOKE=1</c>; never in normal use).
/// It seeds a sample library, then visits each screen. After each step it writes
/// <c>step-N.ready</c> into the data folder and waits for the CI script to take a screenshot
/// and answer with <c>step-N.done</c>.
/// </summary>
internal static class SmokeTest
{
    public static bool Enabled => Environment.GetEnvironmentVariable("MIDGAR_SMOKE") == "1";

    private static string Dir => AppPaths.DataDir;

    private static void Log(string message) => Diagnostics.Log("smoke: " + message);

    public static async void Run(MainWindow win)
    {
        try
        {
            Log("smoke test started");
            var (book, chapter) = await SeedAsync(win.Store);
            win.CurrentView?.OnShown();

            await StepAsync(1, "library", () => Task.CompletedTask);
            await StepAsync(2, "reader", () => win.OpenBookAsync(book, chapter));
            await StepAsync(3, "editor", () => { win.OpenEditor(book, chapter); return Task.CompletedTask; });
            await StepAsync(4, "preview", () => { (win.CurrentView as EditorView)?.ShowPreview(); return Task.CompletedTask; });
            await StepAsync(5, "back to book", async () =>
            {
                if (!await win.GoBackAsync()) throw new InvalidOperationException("editor refused to close");
            });
            await StepAsync(6, "search", () => { win.FocusSearch(); return Task.CompletedTask; });
            Log("smoke test finished");
            File.WriteAllText(Path.Combine(Dir, "smoke-finished"), "ok");
        }
        catch (Exception err)
        {
            Log($"FAILED: {err}");
            File.WriteAllText(Path.Combine(Dir, "smoke-failed"), err.ToString());
        }
    }

    private static async Task StepAsync(int n, string name, Func<Task> action)
    {
        Log($"step {n}: {name}");
        var before = ReaderView.LastLoaded;
        await action();
        if (name is "reader" or "preview" or "back to book")
        {
            for (var i = 0; i < 40 && ReaderView.LastLoaded == before; i++) await Task.Delay(250);
            Log(ReaderView.LastLoaded == before ? "  page did not finish loading within 10 s" : "  page loaded");
        }
        await Task.Delay(2500);                     // let rendering settle
        File.WriteAllText(Path.Combine(Dir, $"step-{n}.ready"), name);
        var done = Path.Combine(Dir, $"step-{n}.done");
        for (var i = 0; i < 240 && !File.Exists(done); i++) await Task.Delay(500);
    }

    private static async Task<(string Book, string Chapter)> SeedAsync(Store store)
    {
        if (store.ListBooks().FirstOrDefault() is { } existing)
            return (existing.Id, store.ListChapters(existing.Id).First().Id);

        var cover = store.AddImage("image/png", await ImageService.SolidPngAsync(400, 600, 0x2B, 0x50, 0x78));
        var map = store.AddImage("image/png", await ImageService.SolidPngAsync(600, 240, 0x1E, 0x78, 0x5A));
        var book = store.CreateBook("The Northern Reach", "A saga of ice, ships and the people who chart the edge of the world.", cover);
        var ch = store.CreateChapter(book.Id, "The Harbour at Dawn",
            "The fog lifted *slowly* over the harbour, and **Ingrid** watched the masts appear one by one.\n\n" +
            "> The sea keeps no promises.\n\n## The Ship\n\n- Forty oars\n- One sail\n  - patched twice\n\n" +
            "| Crew | Count |\n|---|:-:|\n| Rowers | 40 |\n| Navigators | 2 |\n\n---\n\n" +
            $"She stepped aboard.\n\n![The route north](img:{map})");
        store.CreateChapter(book.Id, "Into the White", "The ice came on the third day.");
        store.CreateChapter(book.Id, "Glossary", "**Reach** — the northern waters.", isInfo: true);
        foreach (var t in new[] { "Letters to Nobody", "Field Notes" })
            store.CreateChapter(store.CreateBook(t).Id, "One", "Hello.");
        return (book.Id, ch.Id);
    }
}
