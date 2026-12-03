# Midgar for Windows 11

A quiet, private place to write and read your own books — the Windows 11
edition of [Midgar](https://github.com/StudioCrimson-dev/Midgar), built
as a native WinUI 3 app with Mica, Fluent controls and light/dark mode.

Organise long-form writing into books and chapters, write in Markdown with
inline pictures, and read it back in a clean, book-like view. Everything stays
on your PC. There are no accounts, no sync and no network connections.

> **Works with the Arch Linux version.** Both apps use the same library
> format, so backups (`.midgar`) and Markdown exports (`.zip`) move freely
> between Windows and Linux in either direction.

---

## Install

1. Open the repository's **Releases** page (or, for test builds, the
   **Actions** tab → the latest successful **Build** run → **Artifacts**) and
   download `Midgar-Setup-…-x64.exe`.
2. Run it. No administrator rights are needed — Midgar installs just for your
   Windows account.

Because the installer isn't code-signed yet, Windows SmartScreen may say
*"Windows protected your PC"*. Click **More info → Run anyway**.

Prefer not to install anything? Download `Midgar-…-x64-portable.zip`, extract
it anywhere and run `Midgar.exe`.

Requirements: Windows 11 (Windows 10 version 2004 or newer also works), x64 or
ARM64 PC (ARM runs the x64 build through Windows' built-in emulation). Nothing
else needs to be installed.

## Updating

Midgar never checks for updates by itself (it makes no network connections),
so updating is a quick manual step. Your library is never touched by an
update — it lives in `%LOCALAPPDATA%\Midgar`, separate from the app.

**If you used the installer:**

1. Download the newest `Midgar-Setup-…-x64.exe` from the **Releases** page.
2. Run it. It recognises the existing installation and upgrades it in place —
   no need to uninstall first. If Midgar is open, the installer offers to
   close it (save your chapter first).
3. As with the first install, SmartScreen may warn about the unsigned
   installer: **More info → Run anyway**.

**If you use the portable zip:** close Midgar, then replace the old folder with
the newly extracted one.

To check which version you have, open **⋯ → About Midgar** in the library.

**Get notified about new versions:** on the repository page click
**Watch → Custom → Releases**. GitHub will then email you when a new release
is published.

**Optional — before a big update**, make a backup with *Back up library…*
(`Ctrl+Shift+B`). Midgar also keeps a daily snapshot automatically.

## Features

- **Library** — a cover grid. Drag covers to reorder, or use *Move earlier /
  later*. Books without a cover get a typographic one.
- **Books & chapters** — chapter list beside the reader; drag to reorder.
  **Information chapters** (notes, glossaries, worldbuilding) are tagged
  `INFO`, left out of the numbering and counted separately.
- **Reader** — typeset reading view with previous / next navigation,
  adjustable text size, serif or sans-serif text, light / dark following
  Windows.
- **Editor** — Markdown with a formatting toolbar, **Write / Preview**,
  spell-checking, word and character counts, and an unsaved-changes guard
  (closing the editor or the window always asks).
- **Pictures** — paste, drag-and-drop or insert; large photos are downscaled
  automatically and stored inside the library.
- **PDFs** — *Import PDFs…* (`Ctrl+Shift+I` while reading) adds each PDF
  as its own chapter, tagged `PDF`. The file is stored byte-for-byte inside
  the library — never converted — and opens in the PDF viewer built into
  Windows 11 (the Microsoft Edge engine): continuous scrolling, thumbnails
  and outline, zoom and fit, find, text selection, and working links.
  *Save a copy…* gives you back the original file; *Open in another app*
  hands it to your default PDF reader. PDFs can also be inserted into any
  chapter from the editor; they show up as a card with a preview of the
  first page — click it to open the PDF.
- **Search** — the box in the title bar (`Ctrl+F`) searches book titles,
  descriptions, chapter titles and chapter text.
- **Import / export** — import `.md` files as chapters (select their pictures
  too); export a book or the whole library as a Markdown zip and import it
  back; full-library backup and restore.

## Keyboard shortcuts

| Shortcut                       | Action                         |
|--------------------------------|--------------------------------|
| `Ctrl+N`                       | New book                       |
| `Ctrl+F`                       | Search the library             |
| `Alt+←`                        | Back                           |
| `Ctrl+Shift+B`                 | Back up library                |
| `Ctrl+Q`                       | Quit                           |
| `Alt+↑` / `Alt+↓`              | Previous / next chapter        |
| `Ctrl+E`                       | Edit chapter                   |
| `Ctrl+Shift+N`                 | New chapter                    |
| `Ctrl+I` (reading)             | Import Markdown into this book |
| `Ctrl+Shift+I` (reading)       | Import PDFs into this book     |
| `Ctrl+=` / `Ctrl+-` / `Ctrl+0` | Reader text size               |
| `F9`                           | Show / hide the chapter list   |
| `Delete` (chapter list)        | Delete chapter                 |
| `Ctrl+S`                       | Save chapter                   |
| `Ctrl+P`                       | Toggle Write / Preview         |
| `Ctrl+B` / `Ctrl+I` (editor)   | Bold / italic                  |
| `Ctrl+K`                       | Insert link                    |
| `Ctrl+Shift+I` (editor)        | Insert pictures or PDFs        |
| `Esc`                          | Close the editor               |

## Your data

```
%LOCALAPPDATA%\Midgar\library.db       your whole library (one SQLite file)
%LOCALAPPDATA%\Midgar\snapshots\       automatic daily snapshots (last 7)
%LOCALAPPDATA%\Midgar\safety\          copies made before a restore
```

- **Crash-safe:** every change is a transaction (write-ahead log, full sync),
  so a crash or power cut can't leave a half-saved chapter.
- **Private:** the library lives in your own Windows profile.
- **Backups:** *Back up library…* (`Ctrl+Shift+B`) writes a single `.midgar`
  file — copy it to a USB drive, your NAS or your own cloud storage. Midgar
  never uploads anything. *Restore from backup…* checks the file is intact and
  saves a safety copy of your current library first. Don't copy `library.db`
  by hand while Midgar is running.
- **Uninstalling** removes the app but never your library.
- Set the `MIDGAR_DATA_DIR` environment variable to keep the library
  somewhere else.

## Privacy

- No network code, telemetry or update checks.
- The reader is a WebView2 view with scripts, dev tools, context menus,
  autofill and browser shortcuts disabled, an InPrivate profile, and every
  request answered by Midgar itself from the local library — anything else is
  refused, backed by a strict Content-Security-Policy.
- **Remote images are never loaded**; `![](https://…)` shows a note instead.
- Links open in your browser only when you click them.
- Raw HTML in Markdown is shown as text, never rendered.

## Building

```
src/Midgar.Core/        storage, Markdown renderer, import/export (plain .NET 8, cross-platform)
src/Midgar.App/         WinUI 3 app (UI written in C#; no XAML)
tests/Midgar.Core.Tests xUnit tests, including Arch Linux interop fixtures
installer/Midgar.iss    Inno Setup script
.github/workflows/      Windows CI: test → publish → smoke test with screenshots → installer
```

On Windows with the .NET 8 SDK:

```powershell
dotnet test tests/Midgar.Core.Tests
dotnet run --project src/Midgar.App -p:Platform=x64
```

On Linux or macOS you can run the core tests (`dotnet test tests/Midgar.Core.Tests`)
and type-check the app with `scripts/check-compile.sh`; building the app
itself needs Windows (CI does this on every push).

## License

Midgar is free software, licensed under the **GNU General Public License,
version 3 or (at your option) any later version** (GPL-3.0-or-later).

```
Copyright (C) 2026 Studio Crimson

This program is free software: you can redistribute it and/or modify it under
the terms of the GNU General Public License as published by the Free Software
Foundation, either version 3 of the License, or (at your option) any later
version.

This program is distributed in the hope that it will be useful, but WITHOUT ANY
WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A
PARTICULAR PURPOSE. See the GNU General Public License for more details.

You should have received a copy of the GNU General Public License along with
this program (see `LICENSE`). If not, see <https://www.gnu.org/licenses/>.

The name "Midgar" and the Midgar icon identify the official apps. If you
distribute a modified version, please give it a different name and icon so
people can tell it apart from the original.
```
