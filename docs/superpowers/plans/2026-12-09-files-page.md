# Files Page Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a "Files" tool page that browses folders and opens any developer file with syntax colours, saving
without changing encoding or line endings, with Markdown / editable JSON tree / editable CSV table / image previews;
fix folder handling in the Markdown explorer; add Chrome-style middle-click auto-scroll app-wide.

**Architecture:** Pure logic (file kinds, text codec, JSONC span reader + edits, CSV reader + edits, lazy file tree,
auto-scroll maths) lives in `src/DeveloperTools/Tools/` and `Services/` and is unit-tested in a new xUnit project.
`FilesPageViewModel` owns the open document (an AvaloniaEdit `TextDocument`); every preview edit is a `TextEdit`
applied with `TextDocument.Replace`, so the editor, undo, dirty flag and previews share one source of truth. The
view follows `MarkdownPage`'s layout; the Markdown page itself only gets the small explorer fix.

**Tech Stack:** .NET 11, Avalonia 12.2, AvaloniaEdit 12.0, CommunityToolkit.Mvvm 8.4, xUnit 2.9.2; native AOT
(desktop) and WebAssembly (browser).

**Spec:** `docs/superpowers/specs/2026-12-09-files-page-design.md`

## Global Constraints

- Core project is `IsAotCompatible`/`IsTrimmable` with compiled bindings: no reflection-based serialization, no
  `{Binding}` without `x:DataType`.
- Every user-visible string goes through `Loc.T` / `Loc.F`, with a Turkish entry added to
  `src/DeveloperTools/Assets/Lang/tr.json` in the same task.
- Colours only from theme resources (`Bg.*`, `Fg.*`, `Line*`, `Syntax.*`, `Selection`, `Diff.*`, …); check light
  and dark.
- Limits (from spec): refuse files > 20 MB; preview off above 2 MB (button forces it); CSV preview max 10,000 rows;
  binary = NUL byte in the first 8 KB after BOM check; images = `png jpg jpeg gif bmp webp ico`.
- Noise folders (dimmed, never auto-expanded, ignored by the watcher): `node_modules bin obj packages dist target
  build out .git .vs .idea __pycache__ venv`. Dotfiles/dot-folders are listed; reparse points are not followed.
- Saving and preview edits never change bytes outside the edited spot: same encoding, BOM, line endings.
- The Markdown page's behaviour must not change except the explorer fix in Task 10.
- Do not commit generated test files or user data; commit after each task on `master` (project convention),
  message style: plain sentence, ending with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **A file changed on disk while the user has unsaved edits** → must offer Reload / Keep mine, never silently
   overwrite either side. Test: Task 6 `Outside_change_while_dirty_does_not_reload`.
2. **A preview edit while the editor text is momentarily invalid or stale** (user typed a broken brace, then edits
   the tree) → the tree shows the error instead, and no edit is applied to stale spans. Test: Task 8
   `Stale_tree_edit_is_ignored`.
3. **Saving a CRLF / BOM / Windows-1254 file after one edit** → only the edited bytes differ. Test: Task 6
   `Save_after_edit_changes_only_edited_bytes`.
4. **Adding a big repo or a folder that disappears** → explorer stays responsive (lazy), a missing folder shows
   "not found" and can still be removed. Test: Task 6 `Missing_root_is_flagged` + `Noise_folders_are_not_read_until_loaded`.
5. **Switching file or closing the app with unsaved edits** → Save / Don't save / Cancel; Cancel keeps the file
   open and the window open. Test: Task 6 `Switching_file_when_dirty_and_cancel_keeps_current`.

---

### Task 1: Test project + file kinds

**Files:**
- Create: `tests/DeveloperTools.Tests/DeveloperTools.Tests.csproj`, `tests/DeveloperTools.Tests/FileKindsTests.cs`
- Create: `src/DeveloperTools/Tools/FileKinds.cs`
- Modify: `DeveloperTools.slnx` (add `<Folder Name="/tests/">` with the test project)

**Interfaces:**
- Produces:
  ```csharp
  namespace DeveloperTools.Tools;
  public enum FileKind { Text, Markdown, Json, Csv, Image }
  public static class FileKinds {
      public static FileKind KindOf(string path);
      public static string? LanguageOf(string path);   // CodeHighlighter alias, null = plain text
      public static bool HasPreview(FileKind kind);     // Markdown, Json, Csv, Image
  }
  public readonly record struct TextEdit(int Offset, int Length, string Text);   // shared by Tasks 3, 4
  ```

- [ ] **Step 1:** Create the test project: `net11.0`, `IsPackable=false`, packages `Microsoft.NET.Test.Sdk 17.12.0`,
  `xunit 2.9.2`, `xunit.runner.visualstudio 2.8.2`, `ProjectReference ..\..\src\DeveloperTools\DeveloperTools.Core.csproj`.
  Add it to `DeveloperTools.slnx`.
- [ ] **Step 2: Write the failing tests** `FileKindsTests`:
  ```csharp
  [Theory]
  [InlineData("a/b.json", FileKind.Json)] [InlineData("x.jsonc", FileKind.Json)]
  [InlineData("x.csv", FileKind.Csv)] [InlineData("x.TSV", FileKind.Csv)]
  [InlineData("README.MD", FileKind.Markdown)] [InlineData("x.markdown", FileKind.Markdown)]
  [InlineData("p.png", FileKind.Image)] [InlineData("p.webp", FileKind.Image)]
  [InlineData("i.svg", FileKind.Text)] [InlineData("q.sql", FileKind.Text)] [InlineData("Dockerfile", FileKind.Text)]
  public void KindOf_maps_extensions(string path, FileKind kind) => Assert.Equal(kind, FileKinds.KindOf(path));

  [Theory]
  [InlineData("q.sql", "sql")] [InlineData("Dockerfile", "dockerfile")] [InlineData("app.csproj", "xml")]
  [InlineData("ci.yml", "yaml")] [InlineData("x.ps1", "powershell")] [InlineData("a.json", "json")]
  [InlineData("a.tsx", "tsx")] [InlineData("Main.kt", "kt")] [InlineData("x.cs", "cs")] [InlineData("s.scss", "scss")]
  [InlineData("notes.txt", null)] [InlineData(".gitignore", null)] [InlineData("x.unknown", null)]
  public void LanguageOf_maps_to_highlighter_aliases(string path, string? lang) => Assert.Equal(lang, FileKinds.LanguageOf(path));

  [Fact] public void Every_language_is_supported_by_the_highlighter() =>
      Assert.All(new[] { "q.sql", "Dockerfile", "app.csproj", "ci.yml", "x.ps1", "a.tsx" },
                 p => Assert.True(CodeHighlighter.IsSupported(FileKinds.LanguageOf(p))));
  ```
- [ ] **Step 3:** Run `dotnet test tests/DeveloperTools.Tests` → FAIL (types missing).
- [ ] **Step 4:** Implement `FileKinds` (and `TextEdit`) in `Tools/FileKinds.cs`. `LanguageOf`: file-name rules first
  (`Dockerfile`, `Containerfile` → `dockerfile`), then extension without the dot, lower-cased, mapped through a
  small table for non-alias extensions (`csproj props targets xaml axaml xml svg resx config nuspec plist` → `xml`;
  `yml` → `yaml`; `htm` → `html`; `md`/`markdown` → null, the Markdown highlighter is used instead), else the
  extension itself if `CodeHighlighter.IsSupported(ext)`, else null.
- [ ] **Step 5:** Run tests → PASS. Commit "Add test project and file kind detection".

### Task 2: Text codec (encoding, BOM, line endings, binary)

**Files:** Create `src/DeveloperTools/Tools/TextFileCodec.cs`, `tests/DeveloperTools.Tests/TextFileCodecTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record TextFormat(Encoding Encoding, bool HasBom, string LineEnding, bool ReadOnly);
  public sealed record DecodedText(string Text, TextFormat Format);
  public static class TextFileCodec {
      public const long MaxBytes = 20L * 1024 * 1024;
      public const long PreviewMaxBytes = 2L * 1024 * 1024;
      public static bool LooksBinary(ReadOnlySpan<byte> bytes);
      public static DecodedText Decode(byte[] bytes, int? legacyCodePage = null); // null = current culture's ANSI code page
      public static byte[] Encode(string text, TextFormat format);
      public static string DominantLineEnding(string text);   // "\r\n" when CRLF count > LF-only count, else "\n"
      public static string Describe(TextFormat format);        // "UTF-8", "UTF-8 BOM", "UTF-16 LE", "Windows-1254", …
  }
  ```

- [ ] **Step 1: Write the failing tests** (all assert byte-exact round trips with `Assert.Equal(bytes, Encode(Decode(bytes)…))`):
  - `Utf8_without_bom_round_trips_mixed_line_endings` — bytes of `"a\r\nb\nc"` → `HasBom==false`,
    `LineEnding=="\n"` (1 CRLF vs 1 LF: a tie goes to `"\n"`), `Text` unchanged, round-trips.
  - `Utf8_bom_round_trips` — `EF BB BF` + `"x"`; `HasBom=true`, `Describe=="UTF-8 BOM"`.
  - `Utf16le_bom_round_trips_and_is_not_binary` — `Encoding.Unicode.GetPreamble()` + `Encoding.Unicode.GetBytes("hé")`;
    `LooksBinary==false`, `Describe=="UTF-16 LE"`.
  - `Invalid_utf8_uses_legacy_code_page` — bytes `47 FC 6C` with `legacyCodePage: 1254` → `Text=="Gül"`,
    `ReadOnly==false`, `Describe=="Windows-1254"`, round-trips.
  - `Nul_byte_means_binary` — `{ 0x50, 0x4B, 0x03, 0x00 }` → true; `"plain"u8` → false.
  - `DominantLineEnding_prefers_crlf_when_more_common` — `"a\r\nb\r\nc\n"` → `"\r\n"`.
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3:** Implement. Order in `Decode`: BOM (UTF-8, UTF-16 LE/BE) → strict UTF-8
  (`new UTF8Encoding(false, throwOnInvalidBytes: true)`) → legacy: `Encoding.RegisterProvider(CodePagesEncodingProvider.Instance)`
  once, `Encoding.GetEncoding(legacyCodePage ?? CultureInfo.CurrentCulture.TextInfo.ANSICodePage)`; if that throws
  (provider/code page unavailable, e.g. browser) decode as Latin-1 with `ReadOnly=true`. `Encode` writes the preamble
  only when `HasBom`.
- [ ] **Step 4:** Run → PASS. Commit "Add text codec that keeps encoding, BOM and line endings".

### Task 3: JSONC span reader

**Files:** Create `src/DeveloperTools/Tools/JsoncReader.cs`, `tests/DeveloperTools.Tests/JsoncReaderTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public enum JsonNodeKind { Object, Array, String, Number, True, False, Null }
  public sealed class JsonSpanNode {
      public JsonNodeKind Kind { get; }
      public string? Key { get; }                 // decoded key; null for array items and the root
      public int KeyStart { get; }  public int KeyLength { get; }       // -1/0 when no key; span includes quotes
      public int ValueStart { get; } public int ValueLength { get; }    // whole literal / {…} / […]
      public int MemberStart { get; } public int MemberEnd { get; }     // key (or value) start .. value end; excludes comma
      public JsonSpanNode? Parent { get; }
      public IReadOnlyList<JsonSpanNode> Children { get; }
      public string Path { get; }   // "$", "$.a", "$['a b']", "$.items[0]" (identifier keys use dot form)
      public int Index { get; }     // position among siblings
  }
  public sealed record JsoncParseResult(JsonSpanNode? Root, string? Error, int Line, int Column, int ErrorOffset, bool UsesTrailingCommas);
  public static class JsoncReader { public static JsoncParseResult Parse(string text); }
  ```

- [ ] **Step 1: Write the failing tests:**
  - `Parses_comments_and_trailing_commas` — text `{"a": 1, // c\n "b": [true, null,], /* x */}` → no error,
    `UsesTrailingCommas==true`, root children keys `["a","b"]`, `b` has 2 children kinds `[True, Null]`,
    `text.Substring(a.ValueStart, a.ValueLength)=="1"`, `text.Substring(a.KeyStart, a.KeyLength)=="\"a\""`.
  - `String_span_includes_quotes_and_escapes` — `{"s": "x\"y"}` → value substring `"\"x\\\"y\""`.
  - `Paths_use_dot_or_bracket_form` — `{"a b": {"c": [1]}}` → item path `"$['a b'].c[0]"`.
  - `Reports_error_line_and_column` — `"{\n  \"a\": }"` → `Error!=null`, `Line==2`, `Column==8`, `Root==null`.
  - `Strict_json_has_no_trailing_commas` — `{"a":[1,2]}` → `UsesTrailingCommas==false`.
  - `Unterminated_block_comment_is_an_error`.
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3:** Implement a hand-written recursive-descent reader over the string (whitespace + `//` + `/* */`
  skipped between tokens; strings with `\" \\ \/ \b \f \n \r \t \uXXXX`; numbers per JSON grammar; literals
  `true false null`). Depth limit 512 → error. Line/column are 1-based, counted on `\n`.
- [ ] **Step 4:** Run → PASS. Commit "Add JSONC reader that records text spans".

### Task 4: JSON edits (type-preserving, formatting-preserving)

**Files:** Create `src/DeveloperTools/Tools/JsonEdits.cs`, `tests/DeveloperTools.Tests/JsonEditsTests.cs`

**Interfaces:**
- Consumes: `JsonSpanNode`, `JsoncReader.Parse`, `TextEdit`.
- Produces:
  ```csharp
  public static class JsonEdits {
      public static TextEdit? SetValue(JsonSpanNode node, string input);      // null = input invalid for node's type
      public static TextEdit RenameKey(JsonSpanNode member, string newKey);
      public static TextEdit Add(string text, JsonSpanNode container, JsonSpanNode? after, string lineEnding);
      public static TextEdit Delete(string text, JsonSpanNode node, bool trailingCommas);
      public static TextEdit ChangeType(JsonSpanNode node, JsonNodeKind kind);
      public static string Apply(string text, TextEdit edit);
  }
  ```
  New object member: `"newKey": null` (`newKey2`, `newKey3`… if taken); new array item: `null`. ChangeType
  defaults: String `""`, Number `0`, True/False `false`, Null `null`, Object `{}`, Array `[]`.

- [ ] **Step 1: Write the failing tests** (each asserts the full resulting text via `Apply`):
  - `String_stays_string` — `{"v": "1"}`: `SetValue(v, "2")` → `{"v": "2"}`; `SetValue(v, "null")` → `{"v": "null"}`;
    `SetValue(v, "a\"b")` → `{"v": "a\"b"}` (quote escaped in the file).
  - `Number_requires_number` — `{"n": 1}` SetValue `abc` → null; `3.5` → `{"n": 3.5}`.
  - `Bool_accepts_true_false_only` — `{"b": true}` `false` → `{"b": false}`; `yes` → null.
  - `Rename_key_escapes` — `{"a": 1}` RenameKey `x "y"` → `{"x \"y\"": 1}`.
  - `Delete_middle_member_removes_its_line` — `"{\n  \"a\": 1,\n  \"b\": 2,\n  \"c\": 3\n}"` delete b →
    `"{\n  \"a\": 1,\n  \"c\": 3\n}"`.
  - `Delete_last_member_removes_previous_comma` — delete c from the same → `"{\n  \"a\": 1,\n  \"b\": 2\n}"`.
  - `Delete_keeps_comment_above_removes_same_line_comment` — `"{\n  // keep\n  \"a\": 1, // drop\n  \"b\": 2\n}"`
    delete a → `"{\n  // keep\n  \"b\": 2\n}"`.
  - `Delete_in_single_line_array` — `[1, 2, 3]` delete item 1 → `[1, 3]`.
  - `Add_copies_sibling_indentation` — `"{\n  \"a\": 1\n}"` add after a → `"{\n  \"a\": 1,\n  \"newKey\": null\n}"`;
    `{"a": 1}` → `{"a": 1, "newKey": null}`; `{}` root with `"\r\n"` → `"{\r\n  \"newKey\": null\r\n}"`;
    `[1, 2]` → `[1, 2, null]`; existing `newKey` → `newKey2`.
  - `Change_type_writes_default` — `{"v": "x"}` to Number → `{"v": 0}`; to Array → `{"v": []}`.
  - `Comments_elsewhere_survive_every_edit` — a JSONC doc with comments and CRLF; after SetValue on one node
    every other line is byte-identical.
- [ ] **Step 2:** Run → FAIL.
- [ ] **Step 3:** Implement. Strings are written with `JsonEncodedText`-equivalent escaping that keeps non-ASCII
  as-is (use `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` via `JsonSerializer`-free code: escape `" \\` and
  control chars only). Number validation: `double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture)`
  and JSON number grammar (no leading `+`, no `NaN`).
- [ ] **Step 4:** Run → PASS. Commit "Add JSON edits that keep formatting and value types".

### Task 5: CSV reader and edits

**Files:** Create `src/DeveloperTools/Tools/Csv.cs`, `tests/DeveloperTools.Tests/CsvTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public sealed record CsvRecord(int Start, int Length, IReadOnlyList<string> Fields, IReadOnlyList<bool> Quoted); // Length excludes the line break
  public sealed class CsvTable { public char Delimiter { get; } public IReadOnlyList<CsvRecord> Records { get; }
                                 public int ColumnCount { get; } public bool Truncated { get; } }
  public static class CsvReader { public const int MaxRows = 10_000;
      public static char DetectDelimiter(string text, string path);   // .tsv → '\t'; else most consistent of ',', ';', '\t' over first 20 records
      public static CsvTable Parse(string text, char delimiter); }
  public static class CsvEdits {
      public static TextEdit SetCell(string text, CsvTable t, int row, int column, string value);
      public static TextEdit AddRow(string text, CsvTable t, int afterRow, string lineEnding);
      public static TextEdit DeleteRow(string text, CsvTable t, int row);
      public static TextEdit AddColumn(string text, CsvTable t, int afterColumn);   // one edit covering all records
      public static TextEdit DeleteColumn(string text, CsvTable t, int column);
  }
  ```
  Row/column indices are 0-based over `Records` (row 0 = header row).

- [ ] **Step 1: Write the failing tests:**
  - `Parses_quotes_and_escaped_quotes` — `"a,b\n\"x,1\",\"he said \"\"hi\"\"\"\n"` → 2 records,
    record 1 fields `["x,1", "he said \"hi\""]`, `Quoted==[true,true]`.
  - `Quoted_field_may_span_lines` — `"a\n\"l1\nl2\"\n"` → record 1 field `"l1\nl2"`.
  - `Detects_semicolon_and_tab` — `"a;b;c\n1;2;3"` with `x.csv` → `';'`; anything with `x.tsv` → `'\t'`.
  - `SetCell_quotes_only_when_needed_and_keeps_other_quoting` — `"\"x\",y"` set (0,1) `z,w` → `"\"x\",\"z,w\""`;
    set (0,1) `q` → `"\"x\",q"`.
  - `DeleteRow_removes_line_break` — `"a\nb\nc\n"` delete row 1 → `"a\nc\n"`.
  - `AddRow_uses_file_line_ending` — `"a,b\r\n1,2"` add after row 1 with `"\r\n"` → `"a,b\r\n1,2\r\n,"`.
  - `Add_and_delete_column` — `"a,b\n1,2"` add after column 0 → `"a,,b\n1,,2"`; delete column 1 of original → `"a\n1"`.
  - `Truncates_after_max_rows` — 10,001 records → `Records.Count==10_000`, `Truncated==true`.
- [ ] **Step 2:** Run → FAIL. **Step 3:** Implement (RFC 4180; `\r\n`, `\n` and lone `\r` end records). **Step 4:** PASS.
- [ ] **Step 5:** Commit "Add CSV reader and edits".

### Task 6: Lazy file tree + Files view model (no UI yet)

**Files:**
- Create: `src/DeveloperTools/Services/FileTree.cs`, `src/DeveloperTools/ViewModels/FilesPageViewModel.cs`,
  `tests/DeveloperTools.Tests/FileTreeTests.cs`, `tests/DeveloperTools.Tests/FilesPageViewModelTests.cs`,
  `tests/DeveloperTools.Tests/Fakes.cs` (in-memory `IAppStorage`, scripted `IDialogService`)
- Modify: `src/DeveloperTools/Models/FileNode.cs` (add `IsNoise`, `IsPlaceholder`, `ChildrenLoaded`),
  `src/DeveloperTools/Models/AppSettings.cs` (add `public List<string> FileFolders { get; set; } = new();`),
  `src/DeveloperTools/Services/FileWatch.cs` (ctor gains `Func<string, bool>? isTreeRelevant = null`; null keeps
  today's Markdown rule exactly)

**Interfaces:**
- Consumes: `FileKinds`, `TextFileCodec`, `TextEdit` (Tasks 1–2).
- Produces:
  ```csharp
  public static class FileTree {
      public static IReadOnlySet<string> NoiseFolders { get; }
      public static FileNode CreateRoot(string path);                    // IsMissing when absent; else one placeholder child
      public static Task LoadChildrenAsync(FileNode folder);             // replaces placeholder; idempotent
      public static bool IsInsideNoise(string path, IEnumerable<string> roots);
  }
  public partial class FilesPageViewModel : PageViewModel {
      public FilesPageViewModel(SettingsService settings, IDialogService dialogs);
      ObservableCollection<FileNode> Roots; FileNode? SelectedNode; TextDocument Document;
      string? CurrentFilePath; FileKind Kind; string? Language; TextFormat? Format; bool IsDirty; bool IsReadOnly;
      ViewMode ViewMode; bool HasPreview; bool PreviewSuppressed /* > 2 MB */; string? Notice; byte[]? ImageBytes;
      string StatusText /* "JSON · UTF-8 · CRLF" */; bool IsExplorerVisible;
      Task<bool> OpenFileAsync(string path); Task<bool> SaveAsync(); Task<bool> ConfirmLeaveAsync();
      void ApplyEdit(TextEdit edit);                                     // Document.Replace; marks dirty
      Task AddFolderAsync(string path); Task<bool> RemoveFolderAsync(FileNode root); // asks first if the open file is inside Task RefreshAsync(); void CollapseAll();
      // RelayCommands: AddFolder, OpenExternal, Save, SaveAs, NewFile(FileNode?), Rename(FileNode), Delete(FileNode),
      // Reveal(FileNode), Refresh, CollapseAll, ToggleExplorer, ShowPreviewAnyway, ReloadFromDisk, KeepMine
      event EventHandler? DocumentLoaded;                                // view resets colours/previews
  }
  ```
  `Title` "Files", `Subtitle` "Open, view and edit any developer file". FileWatch is created only when
  `FileWatch.Supported && Avalonia.Application.Current is not null` (so tests run without a UI thread).

- [ ] **Step 1: Write the failing tests** (temp directories, cleaned up in `Dispose`):
  - `Children_sorted_folders_first_with_dotfiles` — create `src/`, `node_modules/`, `.github/`, `.gitignore`,
    `b.txt`, `A.json` → loaded names `[".github","node_modules","src",".gitignore","A.json","b.txt"]`,
    `node_modules.IsNoise`, every folder has one placeholder child until loaded.
  - `Noise_folders_are_not_read_until_loaded` — `node_modules` child still `IsPlaceholder` after loading the root.
  - `Missing_root_is_flagged` — `CreateRoot(nonexistent).IsMissing`.
  - VM (with `AppServices.Storage = new MemoryStorage()`): `Open_detects_kind_language_and_format` (CRLF JSON →
    `Kind==Json`, `Language=="json"`, `StatusText=="JSON · UTF-8 · CRLF"`);
    `Save_after_edit_changes_only_edited_bytes` (Windows-1254 file `47 FC 6C 0D 0A 78`, `ApplyEdit(new(5,1,"y"))`,
    save → bytes `47 FC 6C 0D 0A 79`; set `legacyCodePage` via an internal VM hook `LegacyCodePageForTests = 1254`);
    `Binary_file_shows_notice` (`Notice` set, `Document.TextLength==0`, `IsReadOnly`);
    `Too_large_file_is_refused` (21 MB sparse file → returns false, `Notice` set);
    `Large_file_suppresses_preview` (3 MB → `PreviewSuppressed`);
    `Switching_file_when_dirty_and_cancel_keeps_current` (dialog returns Cancel → `CurrentFilePath` unchanged);
    `Outside_change_while_dirty_does_not_reload` (write file on disk, call the VM's `OnFileChangedOnDisk()` →
    text unchanged, conflict notice shown; `ReloadFromDisk` then loads the disk text);
    `Remove_folder_updates_settings` (`FileFolders` no longer contains it; no file deleted);
    `Remove_folder_with_dirty_open_file_asks_first` (dialog Cancel → folder kept, file still open).
- [ ] **Step 2:** Run → FAIL. **Step 3:** Implement (reuse patterns from `MarkdownPageViewModel` for dialogs,
  rename/delete/new file, reveal, conflict handling, and the browser path: `OpenExternal` reads the picked
  `IStorageFile` through `StorageFiles`, `Save` writes back to it or downloads a copy exactly as Markdown does;
  extract nothing from it). The watcher is created with `isTreeRelevant: p => !FileTree.IsInsideNoise(p, roots)`
  and a tree event refreshes only folders whose children are loaded. **Step 4:** Run → PASS.
- [ ] **Step 5:** Commit "Add lazy file tree and Files view model".

### Task 7: Files page UI, registration, Markdown and image previews

**Files:**
- Create: `src/DeveloperTools/Views/FilesPage.axaml(.cs)`, `src/DeveloperTools/Views/Files/MarkdownPreview.cs`
  (renders with `MarkdownRenderer.Parse` + `RenderTopLevel` into a `StackPanel` in a `ScrollViewer`; task ticks call
  back with the `[ ]` offset), `src/DeveloperTools/Views/Files/ImagePreview.cs` (fit / 100% toggle)
- Modify: `MainWindowViewModel.cs` (lazy `Files` property, `Tools` entry after Markdown with key `files`, icon
  `Icon.FolderOpen`, `CurrentToolKey`, `IsFilesActive`, `ShowFilesCommand`, `NavigateTo("files")`, palette entries
  "Files", "Files: Open file", "Files: Add folder"), `MainView.axaml` (sidebar button after Markdown),
  `PageHost.cs` (`FilesPageViewModel => new FilesPage()`), `MainWindow.axaml.cs` `OnClosing` (also ask
  `FilesIfCreated?.ConfirmLeaveAsync()`), `tr.json`.

**Interfaces:**
- Consumes: Task 6 VM; `LineTokenColorizer` (in `JsonPage.axaml.cs`), `MarkdownRenderer`, `FileKinds`.
- Produces: `FilesPage` with a `PreviewHost` content slot that Tasks 8–9 fill: `Control CreatePreview(FileKind kind)`
  in `FilesPage.axaml.cs` returns the preview control for a kind.

- [ ] **Step 1:** Build the page per the spec layout: explorer (header buttons add folder / new-open menu / refresh /
  collapse all; tree with folder toggle on click, dimmed noise folders, context menu per spec; status line
  "{0} files in {1} folders" counting loaded files only), document toolbar (name, dirty dot, folder path,
  Edit|Split|Preview segmented control visible only when `HasPreview`), AvaloniaEdit editor (colours via
  `LineTokenColorizer` with `Language`, Markdown via existing `MarkdownHighlighting`, SearchPanel, word wrap and
  font size from settings, read-only when `IsReadOnly`), notice strip (`Notice`, conflict buttons), status bar
  (`StatusText`, `Ln {0}, Col {1}`), browser empty state "Open file". Shortcuts per spec.
- [ ] **Step 2:** Markdown preview live-updates (debounced 250 ms) and task ticks call `ApplyEdit`.
- [ ] **Step 3:** Image preview from `ImageBytes`.
- [ ] **Step 4: Verify:** `dotnet build src/DeveloperTools.Desktop` (0 warnings), run the app with `--page files`,
  add a folder containing `.md`, `.json`, `.sql`, `.png`, a binary and a CRLF file; check each opens correctly in
  light and dark, save keeps bytes (`fc /b` against a copy for the untouched CRLF file after a no-op save).
- [ ] **Step 5:** Commit "Add the Files page".

### Task 8: Editable JSON tree preview

**Files:** Create `src/DeveloperTools/Views/Files/JsonTreePreview.axaml(.cs)`,
`src/DeveloperTools/ViewModels/JsonTreeEditorViewModel.cs`, `tests/DeveloperTools.Tests/JsonTreeEditorTests.cs`

**Interfaces:**
- Consumes: `JsoncReader`, `JsonEdits`, `FilesPageViewModel.ApplyEdit`, `Document`.
- Produces: `JsonTreeEditorViewModel(Func<string> getText, Action<TextEdit> apply)` with `Refresh()`
  (re-parse; keeps expansion/selection by `Path`), `Error`, `ErrorLine`, `ErrorColumn`, `Roots`,
  `bool TryEditValue(JsonSpanNode node, string input)`, `Rename`, `Add`, `Delete`, `ChangeType`.

- [ ] **Step 1: Write the failing tests:** `Edit_goes_through_apply_and_reparses`;
  `Expansion_survives_edit` (expanded `$.a` stays expanded after editing `$.b`);
  `Stale_tree_edit_is_ignored` (text changes after `Refresh` without a new `Refresh` → `TryEditValue` re-parses,
  finds the node by `Path`; if the path no longer exists or the text is invalid it returns false and applies nothing);
  `Invalid_text_shows_error_not_tree`.
- [ ] **Step 2:** Run → FAIL. **Step 3:** Implement VM and view: tree like the JSON tool's (key in `Syntax.Property`,
  value preview by type colour), double-click/F2 edits value or key inline (Enter commits, Esc cancels, invalid input
  shows a red outline and keeps the box open), booleans toggle with one click, context menu Add / Delete /
  Change type ▸, "Go to error" moves the editor caret. Refresh is debounced 250 ms after text changes.
- [ ] **Step 4:** Run tests → PASS; manual check on a JSONC file with comments (edit, delete, add, Ctrl+Z).
- [ ] **Step 5:** Commit "Make the JSON preview editable".

### Task 9: Editable CSV table preview

**Files:** Create `src/DeveloperTools/Views/Files/CsvTablePreview.cs` (custom virtualised control: header row,
row numbers, cells drawn with `FormattedText`, only visible rows measured), `src/DeveloperTools/ViewModels/CsvTableEditorViewModel.cs`,
`tests/DeveloperTools.Tests/CsvTableEditorTests.cs`

**Interfaces:**
- Consumes: `CsvReader`, `CsvEdits`, `FilesPageViewModel.ApplyEdit`, `TextFileCodec.DominantLineEnding`.
- Produces: `CsvTableEditorViewModel(Func<string> getText, Func<string> getPath, Action<TextEdit> apply)` with
  `Refresh()`, `Table`, `SetCell(row, col, value)`, `AddRow(after)`, `DeleteRow(row)`, `AddColumn(after)`,
  `DeleteColumn(col)`, `SelectedRow`, `SelectedColumn`.

- [ ] **Step 1: Write the failing tests:** `SetCell_applies_one_edit_and_refreshes`; `Selection_clamps_after_delete`;
  `Truncated_table_reports_note`.
- [ ] **Step 2:** Run → FAIL. **Step 3:** Implement: click selects a cell; double-click / F2 / typing starts editing
  (overlay `TextBox`); Enter commits and moves down, Tab moves right, Esc cancels; context menu add/delete
  row/column; note "Showing the first 10,000 rows" when truncated; column widths fit content up to 320 px.
- [ ] **Step 4:** Run → PASS; manual check with a `;` CSV, a TSV and a Windows-1254 CSV (edit, save, bytes).
- [ ] **Step 5:** Commit "Make the CSV preview editable".

### Task 10: Markdown explorer folder fix

**Files:** Modify `src/DeveloperTools/Views/MarkdownPage.axaml(.cs)`, `src/DeveloperTools/ViewModels/MarkdownPageViewModel.cs`, `tr.json`

**Interfaces:** Produces `MarkdownPageViewModel.RemoveFolder(FileNode root)` (removes from `MarkdownFolders`,
saves settings, refreshes) and `CollapseAll()`.

- [ ] **Step 1:** Clicking a folder row toggles `IsExpanded` (pointer released on the row, not on the chevron, to
  avoid double toggling); root folders' context menu shows "Remove from explorer"; header gets a "Collapse all"
  button (`Icon` new `Icon.CollapseAll`, tooltip "Collapse all folders").
- [ ] **Step 2: Verify:** run the app, toggle folders by clicking names, remove a folder, collapse all; Settings →
  Markdown list reflects the removal.
- [ ] **Step 3:** Commit "Markdown explorer: click folders to fold them, remove folders in place".

### Task 11: Middle-click auto-scroll

**Files:** Create `src/DeveloperTools/Views/AutoScroll.cs`, `tests/DeveloperTools.Tests/AutoScrollTests.cs`;
Modify `src/DeveloperTools/Views/MainView.axaml.cs` (install once on the top level)

**Interfaces:**
- Produces: `public static class AutoScroll { public static void Install(TopLevel top);
  public static double Speed(double distance); }` — `Speed`: 0 inside a 12 px dead zone, then
  `(distance - 12) * 0.25` px per frame, capped at 80; sign follows direction.

- [ ] **Step 1: Write the failing tests:** `Speed_is_zero_in_dead_zone` (`Speed(10)==0`), `Speed_grows_with_distance`
  (`Speed(52)==10`), `Speed_is_capped` (`Speed(1000)==80`), `Speed_keeps_sign` (`Speed(-52)==-10`).
- [ ] **Step 2:** Run → FAIL. **Step 3:** Implement: tunnelling `PointerPressed` with middle button on the top level
  finds the nearest scrollable under the pointer (`ScrollViewer` with scrollable extent, or an AvaloniaEdit
  `TextEditor`'s inner `ScrollViewer`); click-and-release → shows an anchor glyph (adorner, `Fg.Secondary` circle with
  arrows) and scrolls each frame by `Speed(dx), Speed(dy)` (only directions that can scroll) until any button,
  key, or pointer leaving the window; press-and-drag → same while held, stops on release. Scrolls by setting
  `ScrollViewer.Offset`, so the diff panes stay synced through their existing handler.
- [ ] **Step 4:** Run → PASS; manual check in the Markdown preview, Files editor, JSON tree and side-by-side diff.
- [ ] **Step 5:** Commit "Middle-click auto-scroll, like in browsers".

### Task 12: Self-test, full verification, release

**Files:** Modify `src/DeveloperTools/SelfTest.cs`

- [ ] **Step 1:** Add a `"{t}: Files"` step per theme: write a temp JSONC file and a CSV, `OpenFileAsync` each,
  cycle `ViewMode`, apply one JSON edit and one CSV edit, assert the expected text, `SaveAsync()` so nothing is
  left dirty, then delete the temp files.
- [ ] **Step 2:** `dotnet test tests/DeveloperTools.Tests` → all pass. `dotnet build` desktop and browser → 0 errors,
  0 warnings. Debug self-test: `DeveloperTools.exe --selftest <scratch>\selftest.log` → exit 0, `failures: 0`.
- [ ] **Step 3:** Native AOT check: `dotnet publish src/DeveloperTools.Desktop -c Release -r win-x64 -o <scratch>\aot`
  → no trim/AOT warnings from new code; run its self-test → pass; open a Windows-1254 CSV in the AOT build and
  confirm it is editable (else confirm read-only notice, per spec).
- [ ] **Step 4:** Update `README.md` tool list with Files; bump `<Version>` to 1.4.0 in the three csproj files;
  commit "Files page: view and edit any developer file"; tag `v1.4.0`; push `master` and the tag; watch the release
  workflow to success.
