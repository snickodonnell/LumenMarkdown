# Lumen Markdown

A dependency-free, native Windows Markdown reader focused on fast startup and very large files.

## Features

- File-backed, virtualized rendering: only visible lines are decoded and drawn.
- Light and dark themes (`Ctrl+T`), remembered between launches.
- Zoom from 50% to 300% (`Ctrl++`, `Ctrl+-`, `Ctrl+0`, or `Ctrl` and the mouse wheel).
- Headings, nested emphasis, strikethrough, inline code, links, quotes, nested lists, tasks, rules, tables, and fenced code.
- Reference links, bare URLs, HTML entities, simple inline HTML, front matter, and local images. Web images stay links, so opening a document never contacts a server.
- Text selection with the mouse (double-click for a word, triple-click for a paragraph), `Ctrl+C`, `Ctrl+A`, and a Copy link on every code block. `Ctrl+Shift+C` copies the raw Markdown file.
- Tables with column widths shared across every row, sized to their content, and honoring `:---:` / `---:` alignment.
- Drag and drop, `Ctrl+O`, `Home`, and `End` keyboard support.
- Closable tabs with multi-select Open and multi-file drag and drop.
- Fast in-document search (`Ctrl+F`) that highlights every match and marks the current one.
- A lightweight heading outline (`Ctrl+Shift+O`) that opens on the section being read; click a heading, or use the arrow keys and `Enter`.
- Tabs with the same file name show their folder.
- UTF-8, UTF-16 and older Windows-1252 files.
- Session restoration for open tabs, active tab, scroll positions, window bounds, and theme.
- Tab navigation with `Ctrl+Tab`, `Ctrl+Shift+Tab`, `Ctrl+1`–`Ctrl+9`, and middle-click close.
- Relative Markdown links, local-file links, and heading anchors that follow GitHub's rules. Links open documents, never programs or scripts.
- Automatic external-file reload with a brief, unobtrusive update toast.
- Adaptive horizontal scrolling for wide tables and long code lines.
- Single-instance Explorer integration: additional files open as tabs in the existing window.
- A custom Lumen icon embedded in the app, shortcuts, installer, and file registration.
- File menu with Open, recent files, Save As, reload, reveal, copy path, Copy Raw Markdown, tab closing, and Exit commands.
- A bounded 12-file recent list stored locally with no startup scanning.
- No browser runtime and no third-party packages.

## Build

```powershell
dotnet build LumenMarkdown.slnx -c Release
dotnet run --project tests/LumenMarkdown.Tests -c Release
dotnet run --project tests/LumenMarkdown.UiTests -c Release
dotnet publish src/LumenMarkdown/LumenMarkdown.csproj -c Release -r win-x64 --self-contained false -p:DebugType=None -o dist
```

The UI tests drive the real window on a hidden Windows desktop, so nothing appears on screen or takes keyboard focus. Add scenario names to run only those, or `--keep` to keep the logs and screenshots.

The deployed reader is about 525 KB including the multi-resolution icon, and uses the installed .NET Windows Desktop runtime.

The app icon assets can be regenerated from `src/LumenMarkdown/Assets/LumenMarkdown-source.jpg` with `tools/Generate-AppIcon.ps1`.

## Installer

Run `./build-installer.ps1` to build the MSI. It installs per-user, appears in Windows Installed Apps, adds a Start-menu shortcut, supports upgrades/uninstall, and registers `.md` and `.markdown` files.
