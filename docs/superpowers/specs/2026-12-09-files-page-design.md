# Files page: a general file viewer and editor for developers

Date: 2026-12-09
Status: reviewed, awaiting approval

## Intent

The Markdown page is the only place in DeveloperTools that browses folders and edits files, and it only shows
`.md` files. The user wants a separate page for "all kinds of dev things": open any developer file (JSON, SQL,
YAML, XML, C#, JS/TS, CSV, images, …) from their folders, read it with syntax colours, edit it, and see a preview
where the file type has one. The preview must be editable too: changing a value in the JSON tree or a cell in a
CSV table writes back into the text.

They also found folders awkward in the Markdown explorer: clicking a folder name does not fold it (only the small
chevron does), and a folder can only be removed from the explorer via Settings → Markdown. The new page must not
repeat that, and the Markdown explorer gets the same fix.

## Goals

- A new **Files** tool page (sidebar, Home, command palette, favorites like every other tool).
- Its own list of folders, added and removed **on the page itself**.
- An explorer showing every file in those folders (minus build/dependency noise).
- An editor for any text file: syntax colours by file type, find, save, unsaved-changes guard, reload on outside
  change.
- An Edit / Split / Preview switch for file types with a preview:
  - Markdown → the rendered page (existing renderer, task ticking works).
  - JSON → a tree, editable in place.
  - CSV / TSV → a table, editable in place.
  - Images → the picture.
- Preview edits patch only the affected spot of the text, so formatting, comments, quoting and line endings
  elsewhere stay byte-for-byte as they were, and Ctrl+Z in the editor undoes them.
- Markdown page explorer: clicking a folder name toggles it, right-click a top folder → "Remove from explorer",
  and a "Collapse all" button.

## Non-goals (for this version)

- Tabs / several files open at once (one file at a time, like Markdown).
- Rich-text editing inside the rendered Markdown preview (beyond the existing task ticking).
- HTML, PDF or SVG rendering (SVG and HTML open as text).
- Running SQL, git integration, terminals, IntelliSense/language servers.
- Editing images.

## Anti-goals (a failure even if it works)

- Breaking or regressing the Markdown page.
- Hanging or ballooning memory when a large repo is added (e.g. one with `node_modules` or thousands of files).
- Changing a file the user did not mean to change: saving or a preview edit must not reformat the file, change its
  encoding, BOM or line endings, or touch other values.
- Losing unsaved work (switching files, closing, outside changes).

## Constraints

- Avalonia 12 + AvaloniaEdit 12, CommunityToolkit.Mvvm; must build with native AOT (no reflection-based
  serialization; follow existing patterns) and run in the WebAssembly browser build.
- Browser build has no folder access: there the page opens single files through the file picker and saves the
  way the Markdown page does in the browser (write back where allowed, otherwise download).
- All user-visible strings go through `Loc.T` / `Loc.F` and get Turkish entries in `Assets/Lang/tr.json`.
- Theme: existing resources (`Bg.*`, `Fg.*`, `Syntax.*`, `Selection`, …), light and dark.
- `SelfTest` gets a Files step (open a JSON and a CSV, switch modes, make a preview edit, check the text).

## Approaches considered

1. **New Files page that reuses existing parts — chosen.** Reuses `FileWatch`, `CodeHighlighter` /
   `LineTokenColorizer`, `MarkdownRenderer`, the JSON tree look, dialogs and storage helpers; adds what is new
   (lazy file tree, CSV table, span-aware JSON editing). The Markdown page is untouched except the small explorer
   fix, so it cannot regress. Some explorer code is similar to Markdown's rather than shared.
2. **Generalise the Markdown page into a shared workspace used by both pages.** One explorer implementation, but
   it means reworking ~1,500 lines of a working page and re-testing every Markdown feature. Rejected: risk to the
   Markdown page (anti-goal) for little user-visible gain.
3. **Use a third-party data grid for the editable tables.** Faster CSV editing, but adds a dependency that must
   work under native AOT and in WebAssembly and would not match the app's look. Rejected.

The user handed the "how" to Claude; approach 1 is Claude's call.

## Design

### Page and registration

- `FilesPageViewModel : PageViewModel`, `FilesPage` view. Tool key `files`, title "Files", subtitle "Open, view
  and edit any developer file", placed right after Markdown in `MainWindowViewModel.Tools`, created lazily like the
  other tools, with palette entries (open folder, open file, save).
- Settings: new `FileFolders: List<string>` in `AppSettings` (separate from `MarkdownFolders`).
- Shortcuts as on the Markdown page: Ctrl+O open file, Ctrl+S save, Ctrl+Shift+S save as, Ctrl+N new file,
  F5 refresh, Ctrl+Shift+E toggle explorer, F2 rename.

### Layout (same structure as the Markdown page)

```
┌ FILES ───────── 📁 + ⟳ ⊟ ┬ config.json ●  …\my-api\db     [Edit|Split|Preview] ┐
│ ▾ my-api                 │  1 {                    │ ▾ $                       │
│   ▸ src                  │  2   "port": 8080,      │   port  8080              │
│   ▾ db                   │  3   "db": "main"       │   db    "main"            │
│     schema.sql           │  4 }                    │                           │
│     config.json  ◂       │                         │                           │
├──────────────────────────┤                         │                           │
│ 128 files in 2 folders   │ JSON · UTF-8 · LF · Ln 3, Col 9                     │
└──────────────────────────┴──────────────────────────────────────────────────────┘
```

Explorer header buttons: add folder, new/open file (menu), refresh, collapse all. Narrow windows hide the explorer
as Markdown does. A status bar shows language, encoding, line ending and caret position.

### Explorer

- Tree of `FileNode`s (reuse the model). **Lazy:** a folder's direct children are read when it is first expanded
  (on a background thread), not the whole tree up front, so large repos stay fast.
- *(Claude's call)* Everything is listed, dotfiles and dot-folders included (`.github`, `.vscode`, `.gitignore`,
  `.env`), on every platform; only reparse points (symlinks/junctions) are not followed. Because loading is lazy,
  "noise" folders cost nothing until opened: `node_modules`, `bin`, `obj`, `packages`, `dist`, `target`, `build`,
  `out`, `.git`, `.vs`, `.idea`, `__pycache__`, `venv` are shown dimmed, never auto-expanded, and `FileWatch` ignores
  changes inside them. Folders first, then files, case-insensitive order.
- Clicking a folder name toggles it; clicking a file opens it. A file-type icon/colour hint per kind is optional
  (builder's call).
- Context menu: files → Open, Rename (F2), Show in Explorer, Delete; folders → New file here, Show in Explorer;
  top folders also → **Remove from explorer** (removes from `FileFolders`, nothing deleted on disk).
- `FileWatch` watches the folders; refresh keeps expansion state and selection (same approach as Markdown's
  `RefreshAsync`).

### Opening and saving files

- Detect: image by extension (`png jpg jpeg gif bmp webp ico`) → image view. Otherwise check for a BOM first
  (UTF-16 contains NULs), then read the first 8 KB; a NUL byte means binary → a "binary file, can't be shown"
  message with size and "Show in Explorer".
- Text: encoding from the BOM (UTF-8 BOM, UTF-16 LE/BE); without one, strict UTF-8. *(Claude's call)* If strict
  UTF-8 fails, decode with the system's legacy code page (e.g. Windows-1254 for Turkish Excel CSV exports) via
  `CodePagesEncodingProvider` and save back in that same code page, so the bytes round-trip; the status bar shows
  the encoding. Where that provider is unavailable (verify under native AOT; likely the browser build), the file
  opens **read-only** with a notice, so it can never be damaged.
- Line endings: remember them; save writes the text as edited, so mixed endings stay as they were; new lines
  (editor Enter, preview inserts) use the file's dominant ending.
- Size: above 20 MB refuse with a message; above 2 MB open in the editor but turn the preview off (a button can
  force it).
- Unsaved changes: switching files, closing the app or removing the folder asks Save / Don't save / Cancel
  (`IDialogService.ConfirmUnsavedAsync`). Outside changes: reload silently when clean; when dirty, offer the same
  "Reload from disk / Keep my version" choice as Markdown.
- Language for colours: map extension or file name to a `CodeHighlighter` alias (`.json` → json, `.sql` → sql,
  `.yml` → yaml, `.csproj`/`.xml`/`.axaml` → xml, `Dockerfile` → dockerfile, `.ps1` → powershell, `.cs`, `.kt`,
  `.ts`, `.py`, `.go`, `.rs`, `.sh`, `.css`, `.html`, …); unknown → plain text. `.md` uses the existing Markdown
  highlighting.

### Preview: Markdown

The existing `MarkdownRenderer`, live-updating as the text changes, with task ticking writing back to the text,
relative images resolved from the file's folder — same behaviour as the Markdown page.

### Preview: JSON (editable)

- *(Claude's call)* The preview accepts **JSONC**: `//` and `/* */` comments and trailing commas, because common dev
  files (`tsconfig.json`, `appsettings.json`, `.vscode/*.json`) use them. When the text still does not parse, show
  the error with line/column and a "Go to error" link instead of the tree.
- Needs a **span-aware JSONC reader** (new, in `Tools/`): parses the document and records for every node its value
  span, for object members its key span, and the extent of each member/item including its separating comma
  (character offsets). `System.Text.Json` does not expose those.
- Edits, each applied as one `TextDocument.Replace` on the editor's document (so Ctrl+Z undoes it and the editor,
  dirty flag and tree all update from the same text):
  - **Edit a value** (double-click or F2 on a primitive): inline text box. *(Claude's call)* The value **keeps its
    type**: a string stays a string (typed text is escaped, so `2` or `null` typed into a string field are stored
    as `"2"` / `"null"`); a number must be a valid number; a boolean is a true/false toggle. Changing the type is a
    separate, explicit "Change type" context-menu action (string / number / boolean / null / object / array).
    Replaces only the value span.
  - **Rename a key**: replaces only the key span (escaped).
  - **Add**: on an object → new member (`"key": null`) after the selected member or at the end; on an array → new
    item. Inserted text copies the indentation and comma style of its siblings (or of the parent + 2 spaces when
    empty).
  - **Delete**: removes the member/item including its separating comma and its line when it sits on its own line,
    together with a comment on that same line; comments on lines of their own above it stay. A trailing comma
    left on the new last member is kept only if the file already used trailing commas.
- Expansion and selection survive re-parsing after an edit (matched by path).

### Preview: CSV / TSV (editable)

- Delimiter: `.tsv` → tab; `.csv` → whichever of `,` `;` tab gives the most consistent column count over the first
  rows. RFC 4180 quoting, quoted fields may contain delimiters, quotes and newlines. First row shown as the header.
- A virtualised table (own lightweight control, styled like the app); very large files show the first 10,000 rows
  with a note.
- Edits rewrite only the affected record's text (one `TextDocument.Replace`), quoting a field only when it needs
  it and otherwise keeping the record's existing quoting; added rows use the file's line ending.
  - Edit a cell (double-click / F2 / start typing; Enter commits, Esc cancels, Tab moves right).
  - Add row below / delete row; add column right / delete column (rewrites every record — one undo step).

### Preview: images

Fit-to-window with a 100% toggle; dimensions and size in the status bar. Edit and Split are unavailable.

### Markdown page explorer fix

- Clicking a folder row toggles `IsExpanded` (the chevron keeps working).
- Root folders' context menu gets "Remove from explorer" (removes from `MarkdownFolders`, same effect as the
  Settings button).
- A "Collapse all" button in the explorer header.

### Middle-click auto-scroll (app-wide)

Asked for during design: like Chrome, pressing the middle mouse button (without dragging) over a scrollable area
drops an anchor marker; moving the mouse away from it scrolls in that direction, faster the further away; any
click, key press or leaving the window stops it. Holding the middle button and dragging scrolls while held and
stops on release. Works in every AvaloniaEdit editor and every `ScrollViewer` (Markdown preview, Files previews,
JSON tree, diff panes — synced panes follow as they do for the wheel). Vertical and horizontal, limited to the
directions the area can scroll. Implemented once (an attached behaviour or a top-level handler), not per page.
Middle-click on a link or tab keeps any existing meaning only where one exists today (none known).

### Browser build

No folder list or explorer folders; the empty state offers "Open file" (any type). Saving follows the Markdown
page's browser behaviour. Everything else (editor, previews, preview editing) works the same.

## Left to the builder

- Exact control structure, file/class names, icons, and which existing Markdown-page code to extract into shared
  helpers versus copy (without changing Markdown behaviour).
- The full extension → language map and the file-type icon hints.
- CSV table control internals (virtualisation, column widths, keyboard navigation details).
- Exact wording of new strings (plain, consistent with existing ones) and their Turkish translations.
