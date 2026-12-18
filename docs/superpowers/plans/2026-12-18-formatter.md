# Format Menu Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Finish the Files page UI and add a Format menu that formats the open file: built-in whitespace-only
formatters everywhere (HTML, XML, JSON/JSONC, CSS, SQL, C-family re-indenter), and installed tools (CSharpier,
clang-format, Prettier, gofmt, rustfmt, Ruff/Black, shfmt) on the desktop in folders the user trusts.

**Architecture:** Formatters are pure functions in `src/DeveloperTools/Tools/Formatting/` (`text → FormatResult`),
unit-tested without UI. External tools sit behind `IProcessRunner` in `Services/ExternalFormatters.cs` so detection
and invocation are testable with fakes. `FilesPageViewModel.FormatDocumentAsync` picks the formatter, runs it off
the UI thread (desktop), and applies the result as line edits inside one `Document.BeginUpdate/EndUpdate` (one undo
step).

**Tech Stack:** .NET 11, Avalonia 12.2, AvaloniaEdit 12.0, CommunityToolkit.Mvvm 8.4, xUnit 2.9.2; native AOT
(desktop) and WebAssembly (browser).

**Spec:** `docs/superpowers/specs/2026-12-17-formatter-design.md` (builds on
`docs/superpowers/specs/2026-12-09-files-page-design.md`; that page's plan is
`docs/superpowers/plans/2026-12-09-files-page.md`, Tasks 1–6 done).

**Order:** Task 1 below *is* Files-page Task 7. Then Tasks 2–9 (formatter). Then Files-page Tasks 8–11 as written in
their plan, then Task 10 below (replaces Files-page Task 12).

## Global Constraints

- Everything from the Files-page plan's Global Constraints applies (AOT/trimming, compiled bindings, `Loc.T`/`Loc.F`
  + Turkish entry in `src/DeveloperTools/Assets/Lang/tr.json` in the same task, theme resources only).
- Work and commit on the current branch `feature/files-page`; commit messages are a plain sentence ending with
  `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Built-in formatters change **whitespace only**: never string/comment contents, identifiers, keyword case, quotes,
  semicolons. Enforced by `FormatCore.OnlyWhitespaceChanged`.
- Unterminated string/comment or unbalanced brackets/tags → `FormatResult.Fail` with line/column, nothing changes.
- Language default indents (when the file has no indented lines): 4 spaces for C#, C, C++, Java, Kotlin, Swift,
  Dart, Rust, SQL; tab for Go; 2 spaces for HTML, XML, JSON, CSS, JS, TS.
- Output newline = `TextFileCodec.DominantLineEnding(original)`; trailing whitespace removed; runs of blank lines
  collapsed to one; final newline present iff the original had one (built-in). External: converted to the dominant
  ending, final newline as the tool wrote it.
- External tools: desktop only, `UseShellExecute = false`, `CreateNoWindow = true`, args only via `ArgumentList`,
  working dir = file's folder, stdin/stdout UTF-8, 10 s timeout then kill. `.cmd` shims never started.
- Browser: format on the UI thread, refuse `Document.TextLength > 1_000_000` with "This file is too large to format
  in the browser".
- New settings: `FormatIndent` (`"detect" | "2" | "4" | "tab"`, default `"detect"`), `UseExternalFormatters`
  (`true`), `TrustedFormatFolders`, `UntrustedFormatFolders` (`List<string>`).

## Review Focus

1. **User keeps typing while a slow external tool runs** → the stale result is discarded, the typing is kept.
   Test: Task 8 `Result_is_discarded_if_text_changed_while_formatting`.
2. **A tool hangs or prints an error** → killed after 10 s / error shown, file unchanged, "Use built-in formatter"
   offered when one exists. Tests: Task 7 `Timeout_is_reported_and_text_unchanged`,
   `Nonzero_exit_reports_first_stderr_lines`; Task 8 `Tool_failure_offers_builtin`.
3. **File already formatted** → no edit, file not marked dirty, notice "Already formatted". Test: Task 8
   `Already_formatted_makes_no_edit`.
4. **CRLF file, or a file without a final newline** → stays CRLF / stays without final newline after a built-in
   format; CRLF stays CRLF after Prettier outputs LF. Tests: Task 2 `Normalize_keeps_missing_final_newline`,
   `Normalize_uses_given_newline`; Task 7 `Output_converted_to_file_line_ending`.
5. **Trust prompt dismissed with Esc, or a read-only (lossy-decoded) file** → dismissing stores nothing and uses
   built-in this once; read-only disables Format. Tests: Task 8 `Dismissed_trust_prompt_stores_nothing`,
   `Format_disabled_for_read_only`.

---

### Task 1: Files page UI (= Files-page plan Task 7)

Execute **Task 7** of `docs/superpowers/plans/2026-12-09-files-page.md` exactly as written there (page,
registration, Markdown and image previews), with one addition: in the document toolbar, between the file name/path
and the Edit|Split|Preview control, leave an empty `ContentControl x:Name="FormatMenuHost"` that Task 9 fills.
Commit "Add the Files page".

### Task 2: Formatting core

**Files:**
- Create: `src/DeveloperTools/Tools/Formatting/FormatCore.cs`, `src/DeveloperTools/Tools/Formatting/Formatters.cs`
- Test: `tests/DeveloperTools.Tests/Formatting/FormatCoreTests.cs`

**Interfaces:**
- Consumes: `TextEdit` (`Tools/FileKinds.cs`), `DiffEngine.SplitLines`, `DiffEngine.LineDiff`, `FileKind`.
- Produces:
  ```csharp
  namespace DeveloperTools.Tools.Formatting;
  public sealed record FormatOptions(string IndentUnit, string NewLine);
  public readonly record struct FormatResult(string? Text, string? Error, int Line, int Column) {
      public bool IsOk => Text is not null;
      public static FormatResult Ok(string text);
      public static FormatResult Fail(string error, int line, int column);   // 1-based
  }
  public interface IFormatter { FormatResult Format(string text, FormatOptions options); }
  public static class FormatCore {
      public static string DetectIndent(string text, string fallback);        // "\t", "  ", "    "…
      public static string Normalize(string formatted, string original, string newLine);
      public static bool OnlyWhitespaceChanged(string before, string after);
      public static IReadOnlyList<TextEdit>? LineEdits(string oldText, string newText); // null if the diff timed out
      public static (int Line, int Column) LineColumn(string text, int offset); // 1-based, for errors
  }
  public static class Formatters {
      public static IFormatter? BuiltInFor(string? language, FileKind kind);  // null: none (Tasks 3–6 register)
      public static string DefaultIndent(string? language);
      public static FormatOptions OptionsFor(string text, string? language, string formatIndentSetting);
  }
  ```

- [ ] **Step 1: Write the failing tests:**
  - `DetectIndent_finds_tabs` (`"a\n\tb\n\t\tc"` → `"\t"`), `DetectIndent_finds_four_spaces`
    (`"a\n    b\n        c\n    d"` → `"    "`), `DetectIndent_uses_fallback_when_flat` (`"a\nb"`, `"  "` → `"  "`).
  - `Normalize_trims_trailing_whitespace_and_collapses_blank_lines` (`"a  \n\n\n\nb\n"` → `"a\n\nb\n"`).
  - `Normalize_keeps_missing_final_newline` (formatted `"a\nb\n"`, original `"a\nb"` → `"a\nb"`).
  - `Normalize_uses_given_newline` (`"a\nb\n"`, newline `"\r\n"` → `"a\r\nb\r\n"`).
  - `OnlyWhitespaceChanged_true_for_reindent` / `_false_when_a_character_changes` (`"if(x){y;}"` vs `"if(x){z;}"`).
  - `LineEdits_apply_to_new_text` (apply returned edits back-to-front to old → equals new) and
    `LineEdits_empty_when_equal`.
  - `OptionsFor_respects_setting` (`"4"` → `"    "`, `"tab"` → `"\t"`, `"detect"` on flat C# → `"    "`, on flat
    Go → `"\t"`).
- [ ] **Step 2:** Run `dotnet test tests/DeveloperTools.Tests --filter FullyQualifiedName~FormatCoreTests` → FAIL
  (types missing).
- [ ] **Step 3:** Implement. `DetectIndent`: tabs if most indented lines start with a tab, else the GCD of leading
  space counts among indented lines (2 or 4 → that; other → fallback). `LineEdits`: hash lines, call
  `DiffEngine.LineDiff` with a 2 s `Stopwatch`, return `null` on `timedOut`, otherwise merge runs of deleted/inserted
  lines into one `TextEdit` per hunk, offsets in the old text. `Formatters.BuiltInFor` is a switch on the language
  alias that Tasks 3–6 extend.
- [ ] **Step 4:** Run the same filter → PASS.
- [ ] **Step 5:** Commit "Add formatting core: options, normalisation, safety check, line edits".

### Task 3: C-family re-indenter

**Files:**
- Create: `src/DeveloperTools/Tools/Formatting/CLexer.cs`, `src/DeveloperTools/Tools/Formatting/CFamilyFormatter.cs`
- Modify: `src/DeveloperTools/Tools/Formatting/Formatters.cs` (register)
- Test: `tests/DeveloperTools.Tests/Formatting/CFamilyFormatterTests.cs`

**Interfaces:**
- Consumes: Task 2.
- Produces:
  ```csharp
  public enum CLanguage { CSharp, C, Cpp, Java, JavaScript, TypeScript, Kotlin, Go, Rust, Swift, Dart }
  public enum CTokenKind { Code, String, Char, LineComment, BlockComment, Preprocessor, Open, Close, NewLine }
  public readonly record struct CToken(CTokenKind Kind, int Start, int Length);
  public static class CLexer { public static IReadOnlyList<CToken> Tokenize(string text, CLanguage lang, out FormatResult? error); }
  public sealed class CFamilyFormatter(CLanguage lang) : IFormatter { … }
  ```
  Registration: `cs`→CSharp; `c`,`h`→C; `cpp`,`hpp`,`cc`,`c++`→Cpp; `java`; `js`,`mjs`,`cjs`,`javascript`→JavaScript;
  `ts`,`typescript`→TypeScript; `kt`→Kotlin; `go`; `rs`,`rust`→Rust; `swift`; `dart`. **Not** `jsx`/`tsx`.
  (Check that `FileKinds.LanguageOf` returns these aliases, e.g. `"cpp"` for `.hpp`, and add `LanguageByExtension`
  entries where it does not.)

- [ ] **Step 1: Write the failing tests.** A helper `F(string code, CLanguage lang, string indent = "    ")` runs the
  formatter with `"\n"`. Each "unchanged" test asserts `F(x) == x` (idempotent on well-formatted code); each "fixes"
  test gives flat input and the expected output.
  - `Unchanged_well_formatted_csharp` (file-scoped and block namespace, class, method, `switch` with `case` bodies,
    `#region`, braceless `if`, method chain `.Where(…)\n    .Select(…)`, `Task.Run(() =>\n{\n…\n});`, raw string
    `"""…"""` with odd indentation inside, verbatim `@"a\n  b"`, interpolated `$"{x}"`, arguments aligned under the
    first argument).
  - `Unchanged_well_formatted_cpp` (`namespace a {` contents not indented, `public:` at class level, `#include`,
    `R"x(  y)x"`, `\` macro continuation).
  - `Unchanged_well_formatted_java`, `_js` (template literal with `${}` across lines, `foo(function () {\n…\n});`),
    `_ts`, `_kotlin` (`when` block, `"""` string), `_go` (tabs), `_rust` (`r#"…"#`), `_swift`, `_dart`.
  - `Fixes_flat_csharp`: `"class A\n{\nvoid M()\n{\nif (x)\ny();\n}\n}\n"` →
    `"class A\n{\n    void M()\n    {\n        if (x)\n            y();\n    }\n}\n"`.
  - `Fixes_over_indented_lines`, `Closer_takes_opener_level` (`foo(() => {\n  bar();\n    });` → `});` at col 0).
  - `Two_openers_on_one_line_indent_once`.
  - `Block_comment_star_lines_realigned` (`"    /**\n * a\n */"` reindented to the comment's opening level + 1 space).
  - `Unbalanced_brace_fails_with_line` (`"class A {\n  void M() {\n}"` → `!IsOk`, `Line == 1`).
  - `Unterminated_string_fails`.
  - `Output_passes_whitespace_check` (for every sample above, `FormatCore.OnlyWhitespaceChanged(in, out)`).
- [ ] **Step 2:** Run `--filter FullyQualifiedName~CFamilyFormatterTests` → FAIL.
- [ ] **Step 3:** Implement per spec § "C-family re-indenter": table-driven lexer (string forms per language), then
  a line pass. Per line: `scope` = level stack where a line that leaves ≥1 bracket open pushes **one** level; a line
  starting with a closer pops to the opener line's level; continuation (+1 max) per the spec's rules; inside an open
  `(`/`[` the line keeps its current indent if that is already ≥ statement level + 1, else gets exactly +1. Lines
  that start inside a multi-line string/comment are copied (except `*`-lines of block comments). Preprocessor lines
  and lines after `\` keep their indentation. `case`/`default` one level inside `switch`, their body one more. C/C++
  `namespace … {` and `extern "C" {` push no level; `public:`/`private:`/`protected:` outdent one level.
- [ ] **Step 4:** Run → PASS.
- [ ] **Step 5:** Commit "Add the built-in C-family re-indenter".

### Task 4: JSON/JSONC and CSS formatters

**Files:**
- Create: `src/DeveloperTools/Tools/Formatting/JsonFormatter.cs`, `src/DeveloperTools/Tools/Formatting/CssFormatter.cs`
- Modify: `Formatters.cs` (register `json`, `jsonc`; `css`, `scss`, `less` — not `sass`)
- Test: `tests/DeveloperTools.Tests/Formatting/JsonFormatterTests.cs`, `.../CssFormatterTests.cs`

**Interfaces:** Consumes Task 2. Produces `JsonFormatter : IFormatter`, `CssFormatter : IFormatter` (public,
parameterless; HTML in Task 5 uses `CssFormatter`).

- [ ] **Step 1: Write the failing tests:**
  - JSON: `Lays_out_objects_and_arrays` (`{"a":1,"b":[1,2],"c":{}}` with `"  "` →
    `"{\n  \"a\": 1,\n  \"b\": [\n    1,\n    2\n  ],\n  \"c\": {}\n}"`); `Keeps_comments_in_place`
    (`// x` before a member stays on its own line before it; `/* y */` after a value stays after it on that line);
    `Keeps_trailing_commas_when_used`; `Strings_untouched` (`"a  b\"c"`); `Invalid_fails_with_line_column`.
  - CSS: `One_declaration_per_line` (`a{color:red;margin:0}` → `"a {\n  color: red;\n  margin: 0\n}"`; one space
    after a declaration's `:` is added, the missing final `;` is not); `Blank_line_between_rules`;
    `Nested_rules_and_media_indented`; `Selector_list_kept_on_one_line`; `Comments_kept`;
    `Strings_and_urls_untouched` (`url( "a b.png" )` unchanged inside); `Missing_semicolon_on_last_declaration_not_added`
    (adding `;` is not whitespace — keep as written).
- [ ] **Step 2:** Run → FAIL. **Step 3:** Implement as token writers (JSON: reuse nothing from `JsonTools`, which drops
  comments; CSS: tokens = strings, comments, `{ } ; :` , other). **Step 4:** Run → PASS.
- [ ] **Step 5:** Commit "Add JSON/JSONC and CSS formatters".

### Task 5: XML and HTML formatters

**Files:**
- Create: `src/DeveloperTools/Tools/Formatting/MarkupLexer.cs`, `.../XmlFormatter.cs`, `.../HtmlFormatter.cs`
- Modify: `Formatters.cs` (register `xml` alias — which `FileKinds` uses for csproj, props, targets, xaml, axaml,
  svg, resx, config, nuspec, plist — and `html`, `htm`)
- Test: `tests/DeveloperTools.Tests/Formatting/XmlFormatterTests.cs`, `.../HtmlFormatterTests.cs`

**Interfaces:** Consumes Tasks 2–4 (`CFamilyFormatter(CLanguage.JavaScript)`, `CssFormatter`). Produces
`XmlFormatter`, `HtmlFormatter` (`IFormatter`, parameterless).

- [ ] **Step 1: Write the failing tests:**
  - XML: `Elements_one_per_line_children_indented`; `Text_only_element_stays_on_one_line`
    (`<Version>1.4.0</Version>`); `Mixed_content_copied`; `Xml_space_preserve_copied`;
    `Comments_cdata_pi_kept`; `Attributes_as_written` (multi-line attribute list unchanged); `Unclosed_element_fails`.
  - HTML: `Block_children_indented` (`<div><p>a</p></div>` → `"<div>\n  <p>a</p>\n</div>"`);
    `Inline_elements_stay_in_flow` (`<p>Hi <b>there</b> <a href="#">x</a></p>` unchanged);
    `Void_elements_need_no_close` (`<br>`, `<img src=x>`, `<meta charset=utf-8>`);
    `Optional_closing_tags_inferred` (`<ul><li>a<li>b</ul>` → two `<li>` lines at the same level);
    `Pre_and_textarea_copied_byte_for_byte`; `Script_body_reindented_as_js`;
    `Non_js_script_type_copied` (`type="text/template"`); `Style_body_formatted_as_css`; `Doctype_and_comments_kept`;
    `Attribute_values_untouched`; `Stray_closing_tag_fails_with_line`.
- [ ] **Step 2:** Run → FAIL. **Step 3:** Implement: shared `MarkupLexer` (tags with attribute spans, text,
  comments, doctype, CDATA, PI; raw-text elements `script`/`style`/`pre`/`textarea` read to their closing tag).
  Inline and void element lists from the spec; optional-close inference per spec list. **Step 4:** Run → PASS.
- [ ] **Step 5:** Commit "Add XML and HTML formatters".

### Task 6: SQL formatter

**Files:**
- Create: `src/DeveloperTools/Tools/Formatting/SqlLexer.cs`, `.../SqlFormatter.cs`
- Modify: `Formatters.cs` (register `sql`)
- Test: `tests/DeveloperTools.Tests/Formatting/SqlFormatterTests.cs`

**Interfaces:** Consumes Task 2. Produces `SqlFormatter : IFormatter`.

- [ ] **Step 1: Write the failing tests** (indent `"    "`):
  - `Select_laid_out`: `"select a, b from t where x = 1 and y = 2 order by a;"` →
    `"select\n    a,\n    b\nfrom t\nwhere x = 1\n    and y = 2\norder by a;"`.
  - `Keyword_case_kept` (mixed `Select … FROM` keeps each word's case).
  - `Joins_and_on`, `Subquery_indented`, `In_list_and_function_calls_stay_inline`,
    `Case_when_on_own_lines` and `Short_case_stays_inline` (≤ 80 chars),
    `Multi_row_values_one_row_per_line`, `Create_table_one_column_per_line`, `Update_set_one_assignment_per_line`,
    `With_cte_laid_out`.
  - `Other_statements_keep_breaks_fix_indent` (`DECLARE`/`IF … BEGIN … END` block: line breaks unchanged, body
    indented one level).
  - `Go_lines_kept`, `Statements_separated_by_one_blank_line`, `Dollar_quoted_body_copied`,
    `Strings_quoted_identifiers_and_comments_untouched` (`'a  b'`, `[my col]`, `` `x` ``, `"y"`, `-- c` ends its line),
    `Unterminated_string_fails`.
- [ ] **Step 2:** Run → FAIL. **Step 3:** Implement: lexer (strings, quoted identifiers, `--`/`/* */`, `$tag$…$tag$`,
  words, punctuation); split into statements on `;` and `GO` lines; query statements (first keyword `SELECT WITH
  INSERT UPDATE DELETE MERGE`, or `CREATE TABLE`/`CREATE VIEW`) re-flowed per spec; others line-preserving with
  `BEGIN…END`/paren depth. **Step 4:** Run → PASS.
- [ ] **Step 5:** Commit "Add the SQL formatter".

### Task 7: External formatters (desktop)

**Files:**
- Create: `src/DeveloperTools/Services/ExternalFormatters.cs`, `src/DeveloperTools/Services/ProcessRunner.cs`
- Test: `tests/DeveloperTools.Tests/ExternalFormattersTests.cs`

**Interfaces:**
- Consumes: Task 2 (`FormatResult`), `TextFileCodec.DominantLineEnding`.
- Produces:
  ```csharp
  public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);
  public interface IProcessRunner {
      Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, string workingDirectory,
                                   string? stdin, TimeSpan timeout, CancellationToken ct = default);
  }
  public sealed class ProcessRunner : IProcessRunner { }        // real; kills the process tree on timeout
  public sealed record ToolEnvironment(string PathVariable, string PathExt, string HomeDirectory,
                                       bool IsWindows, Func<string, bool> FileExists) {
      public static ToolEnvironment Current { get; }
  }
  public sealed record FoundTool(string Name, string Executable, IReadOnlyList<string> PrefixArgs, string? Version);
  public sealed class ExternalFormatters(IProcessRunner runner, ToolEnvironment env) {
      public static readonly TimeSpan Timeout;                    // 10 s
      public Task<IReadOnlyList<FoundTool>> DetectAsync(bool force = false);   // cached unless force
      public Task<FoundTool?> ForFileAsync(string filePath);      // project-local prettier first, then table order
      public Task<FormatResult> RunAsync(FoundTool tool, string filePath, string text, CancellationToken ct = default);
  }
  ```
  Tool table (extensions → tool, first row wins) and args exactly as in the spec's table. `PrefixArgs` holds
  `[entry.cjs]` when a Prettier shim was resolved to `node`.

- [ ] **Step 1: Write the failing tests** (fake runner records calls and returns scripted results; fake env with an
  in-memory set of existing files):
  - `Detects_tools_on_path_with_pathext` (env `IsWindows`, PATH `C:\t`, file `C:\t\clang-format.exe` → found).
  - `Prefers_project_local_prettier` (`/r/node_modules/.bin/prettier` and global prettier exist; file
    `/r/src/a.ts` → local).
  - `Windows_shim_resolved_to_node` (`.bin\prettier.cmd` + `node_modules\prettier\bin\prettier.cjs` + `node.exe` on
    PATH → `Executable` ends with `node.exe`, `PrefixArgs[0]` ends with `prettier.cjs`); `Shim_without_node_is_missing`.
  - `First_table_row_wins` (`.cs` with CSharpier and clang-format → CSharpier).
  - `Runs_with_argument_list_and_file_folder` (prettier: args contain `--stdin-filepath` and the path as separate
    items; working dir = file's folder; stdin = text).
  - `Output_converted_to_file_line_ending` (text CRLF, tool returns LF → result CRLF).
  - `Timeout_is_reported_and_text_unchanged` (runner returns `TimedOut` → `!IsOk`, error names the tool).
  - `Nonzero_exit_reports_first_stderr_lines` (at most 5 lines).
  - `Empty_output_for_nonempty_file_is_failure`.
  - Real runner: `ProcessRunner_runs_dotnet_version` (`dotnet --version` → exit 0, non-empty stdout) and
    `ProcessRunner_times_out` (`dotnet --info`, timeout 1 ms → `TimedOut`).
- [ ] **Step 2:** Run `--filter FullyQualifiedName~ExternalFormattersTests` → FAIL.
- [ ] **Step 3:** Implement. Well-known folders: `~/.dotnet/tools`, Windows `%APPDATA%\npm`, Unix
  `~/.npm-global/bin`, `~/.local/bin`, `~/.cargo/bin`, `~/go/bin`. Version via `--version` during detection (2 s
  timeout, ignore failure). Verify CSharpier's stdin flags against `csharpier --help` of the current release before
  hard-coding them (spec leaves flags to the builder). Never return a `.cmd`/`.bat` as `Executable`.
- [ ] **Step 4:** Run → PASS.
- [ ] **Step 5:** Commit "Find and run installed formatters".

### Task 8: Format document in the Files view model (trust, apply, notices)

**Files:**
- Modify: `src/DeveloperTools/ViewModels/FilesPageViewModel.cs`, `src/DeveloperTools/Models/AppSettings.cs`,
  `src/DeveloperTools/Services/IDialogService.cs`, `src/DeveloperTools/Services/DialogService.cs`,
  `src/DeveloperTools/Views/DialogView.axaml(.cs)` (if needed for N buttons), `tests/DeveloperTools.Tests/Fakes.cs`,
  `src/DeveloperTools/ViewModels/MainWindowViewModel.cs` (pass `ExternalFormatters` on desktop)
- Test: `tests/DeveloperTools.Tests/FormatDocumentTests.cs`

**Interfaces:**
- Consumes: Tasks 2–7.
- Produces:
  ```csharp
  // IDialogService
  Task<int?> ChooseAsync(string title, string message, params string[] buttons);  // index, null when dismissed
  // AppSettings
  public string FormatIndent { get; set; } = "detect";
  public bool UseExternalFormatters { get; set; } = true;
  public List<string> TrustedFormatFolders { get; set; } = new();
  public List<string> UntrustedFormatFolders { get; set; } = new();
  // FilesPageViewModel
  public FilesPageViewModel(SettingsService settings, IDialogService dialogs, ExternalFormatters? external = null);
  public string? FormatterName { get; }     // "Prettier", Loc.T("built-in"), or null
  public bool CanFormat { get; }             // HasDocument && !IsReadOnly && Kind != Image && a formatter exists
  public string FormatIndent { get; set; }   // writes settings
  public bool UseExternalFormatters { get; set; }
  public Task RefreshFormatterAsync();        // recomputes FormatterName/CanFormat; called after DocumentLoaded
  public Task FormatDocumentAsync(bool forceBuiltIn = false);  // FormatDocumentCommand, FormatWithBuiltInCommand
  public int? NoticeLine { get; }  public int? NoticeColumn { get; }  public bool CanUseBuiltInInstead { get; }
  public event EventHandler<(int Line, int Column)>? GoToLineRequested;   // GoToNoticeLineCommand raises it
  internal static string TrustScopeFor(string filePath, IEnumerable<string> roots); // root containing it, else its folder
  ```
  `RemoveFolderAsync` also removes that root from both trust lists.

- [ ] **Step 1: Write the failing tests** (`MemoryStorage`, scripted dialogs, fake `IProcessRunner`, temp files):
  - `Builtin_format_is_one_undo_step` (flat C# → formatted; `Document.UndoStack.Undo()` once → original text).
  - `Caret_line_kept_on_unchanged_line` (caret offset on an unchanged first line stays the same).
  - `Already_formatted_makes_no_edit` (`IsDirty` false, `Notice == Loc.T("Already formatted")`).
  - `Format_error_sets_notice_line` (unbalanced brace → `NoticeLine == 1`, text unchanged).
  - `Format_disabled_for_read_only` and `Format_disabled_when_no_formatter` (`.yaml` with no tools → `!CanFormat`).
  - `Trust_prompt_asked_once_per_root` (two files in one root; dialog answered "Trust" (0) once → second format asks
    nothing; `TrustedFormatFolders` contains the root).
  - `Untrusted_folder_uses_builtin` (answer 1 → runner never called, built-in result applied).
  - `Dismissed_trust_prompt_stores_nothing` (answer null → both lists empty, built-in used).
  - `Tool_failure_offers_builtin` (runner exit 1 → text unchanged, `CanUseBuiltInInstead`; `FormatDocumentAsync(true)`
    applies built-in).
  - `Result_is_discarded_if_text_changed_while_formatting` (fake runner inserts a char into `Document` before
    returning → that char kept, formatted result not applied).
  - `External_disabled_setting_uses_builtin`.
  - `Remove_folder_drops_trust`.
  - `TrustScopeFor_prefers_containing_root`.
- [ ] **Step 2:** Run `--filter FullyQualifiedName~FormatDocumentTests` → FAIL.
- [ ] **Step 3:** Implement. Order inside `FormatDocumentAsync`: guard `CanFormat`; browser size cap; pick tool
  (`UseExternalFormatters && !forceBuiltIn && external != null` → `ForFileAsync`; then trust check via
  `ChooseAsync(Loc.T("Trust this folder?"), Loc.T("Formatting here may run code from this folder (for example Prettier config files and plugins). Trust this folder?"), Loc.T("Trust"), Loc.T("Use built-in only"))`);
  snapshot `Document.Text` + `Document.Version`; run (desktop: built-in inside `Task.Run`); built-in → `Normalize`
  then `OnlyWhitespaceChanged` (fail → notice "Formatting stopped: it would have changed more than whitespace");
  discard if version changed; equal → "Already formatted"; else `LineEdits` (null → one full `Replace`) applied
  back-to-front between `Document.BeginUpdate()`/`EndUpdate()`. Tool failure notice: `Loc.F("{0} couldn't format this file:", name)` + stderr lines.
- [ ] **Step 4:** Run → PASS; also run the whole suite `dotnet test tests/DeveloperTools.Tests` → all pass.
- [ ] **Step 5:** Commit "Format document on the Files page, with folder trust".

### Task 9: Format menu, shortcut, palette, Settings › Formatting

**Files:**
- Modify: `src/DeveloperTools/Views/FilesPage.axaml(.cs)` (fill `FormatMenuHost`), `MainWindowViewModel.cs`
  (palette entry), `src/DeveloperTools/ViewModels/SettingsPageViewModel.cs`, `src/DeveloperTools/Views/SettingsPage.axaml`,
  `src/DeveloperTools/Assets/Lang/tr.json`

**Interfaces:** Consumes Task 8 VM members and `ExternalFormatters.DetectAsync`. Produces nothing new for later
tasks.

- [ ] **Step 1:** Format menu per the spec's sketch: a `DropDownButton` "Format" with a `MenuFlyout`:
  "Format document · {FormatterName}" (`Shift+Alt+F` gesture text, bound to `FormatDocumentCommand`, disabled with
  tooltip "No formatter for this file type" when `!CanFormat`), Indentation ▸ four radio items bound to
  `FormatIndent`, "Use installed formatters" check item (hidden in the browser), "Installed formatters…" (navigates
  to Settings › Formatting). Hidden for images/binary. Notice strip: "Go to line" button when `NoticeLine` is set
  (moves the editor caret via `GoToLineRequested`), "Use built-in formatter" when `CanUseBuiltInInstead`.
  `Shift+Alt+F` `KeyBinding` on the page. Palette entry "Files: Format document".
- [ ] **Step 2:** Settings › Formatting section: indentation choice, "Use installed formatters", installed tools list
  (name, path, version) with "Check again" (`DetectAsync(force: true)`), trusted/untrusted folders each with a remove
  button. The tool and folder parts are hidden in the browser.
- [ ] **Step 3:** Add every new string to `tr.json`.
- [ ] **Step 4: Verify:** `dotnet build src/DeveloperTools.Desktop` and `dotnet build src/DeveloperTools.Browser`
  → 0 errors, 0 warnings. Run the desktop app with `--page files` on a folder with `.html`, `.cs`, `.cpp`, `.sql`,
  `.json`, `.css`, `.xml`, `.ts`, `.yaml`; format each, Ctrl+Z each, check light and dark. If Prettier or
  clang-format is installed, confirm the trust prompt appears once and the menu label names the tool.
- [ ] **Step 5:** Commit "Add the Format menu and formatting settings".

### Then: Files-page Tasks 8–11

Execute Tasks 8, 9, 10 and 11 of `docs/superpowers/plans/2026-12-09-files-page.md` as written.

### Task 10: Self-test, full verification, release (replaces Files-page Task 12)

Execute Files-page Task 12 as written, with these changes:
- [ ] **Step 1 addition:** the `"{t}: Files"` self-test step also writes a temp `.html` (`<div><p>a</p></div>`) and
  a flat `.cs` file, opens each, calls `FormatDocumentAsync(forceBuiltIn: true)`, asserts the expected formatted
  text, undoes once and asserts the original text, then saves and deletes them.
- [ ] **Step 3 addition:** in the native AOT build, format a `.cs` file with an installed tool if one is present
  (confirms `Process` works under AOT); otherwise note that it was skipped.
- [ ] **Step 4 change:** README's Files section also describes the Format menu (built-in formatters, installed
  tools on desktop, folder trust); version 1.4.0 as planned. Tagging/pushing stays as in Files-page Task 12 but only
  after the user confirms, since this branch is `feature/files-page`, not `master`.
