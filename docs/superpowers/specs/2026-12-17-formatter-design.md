# Format menu: format any open file on the Files page

Date: 2026-12-17
Status: approved
Builds on: `docs/superpowers/specs/2026-12-09-files-page-design.md` (the Files page, partly built on
`feature/files-page`; Tasks 1–6 of its plan are done)

## Intent

The user wants the Files page ("folders like Markdown, but for all files: SQL scripts, Markdown, HTML, …") finished,
plus a **Format** menu that tidies the open file whatever its type: HTML, C#, C++, "everything". It should work in
the browser build too, and on the desktop it should give professional results when the user already has the
"real" formatters installed.

## Goals

- A **Format** menu in the Files page document toolbar with **Format document** (Shift+Alt+F, also in the command
  palette as "Files: Format document").
- **Built-in formatters** (pure C#, run everywhere, including the browser):
  - HTML, XML family, JSON / JSONC, CSS / SCSS / LESS, SQL: real formatters that lay the code out.
  - C-family languages (C#, C, C++, Java, JavaScript, TypeScript, Kotlin, Go, Rust, Swift, Dart): a re-indenter
    that fixes indentation by bracket depth and tidies whitespace, without moving braces or rewrapping lines.
- **External formatters on the desktop:** if a known tool is installed (clang-format, CSharpier, Prettier, …), it
  is used instead of the built-in one, with the tool's own config files (`.clang-format`, `.prettierrc`,
  `.csharpierrc`, `.editorconfig`) applying as they would on the command line.
- The menu always says which formatter will run ("Format document · Prettier" / "· built-in").
- A format is **one Ctrl+Z step**, and the caret/scroll stay on unchanged lines.

## Non-goals (this version)

- Format selection, format on save, format on paste.
- Formatting languages where indentation carries meaning with the built-in formatters: Python, YAML, Markdown,
  shell, PowerShell, Dockerfile, plain text. (An installed external tool may still format them on desktop, e.g.
  Prettier for YAML/Markdown, Ruff/Black for Python, shfmt for shell.)
- An HTML preview (still a non-goal, as in the Files page spec); HTML gets colours and the formatter only.
- Reading `.editorconfig` in the built-in formatters.
- Downloading or installing tools, or running them through `npx`/`dotnet tool run` (which can download).
- A Format menu on other pages.

## Anti-goals (a failure even if it works)

- A built-in format that changes anything except whitespace: no changed string contents, comments, identifiers,
  keyword case, quote style or semicolons.
- Formatting a file that the formatter did not understand into a mess (unbalanced brackets, unterminated string or
  comment) instead of refusing with a clear message.
- Freezing the UI on a big file or a hung external tool.
- Changing the file's encoding, BOM or dominant line ending (the Files page anti-goal still holds).
- Starting a tool through a shell, or in a way that lets the file name or contents inject arguments.
- Running code from a folder (for example a project's Prettier config or plugins) before the user has said they
  trust that folder.

## Constraints

- Same as the Files page: native AOT + WebAssembly (no reflection), `Loc.T` / `Loc.F` with Turkish entries,
  theme resources only, `SelfTest` coverage.
- External tools only where `!AppServices.IsBrowser`.

## Approaches considered

- **A. Built-in only:** works everywhere; C-family results stop at "correct indentation", not full style.
- **B. External tools only:** exact, configurable results; desktop only, and nothing unless tools are installed.
- **A + B, chosen by the user:** built-in is the default everywhere; on the desktop an installed tool takes over
  for the languages it covers. Built-in fills the gaps, the tools give exact results where the user has them.

## Design

### Where it lives

- Pure logic in `src/DeveloperTools/Tools/Formatting/`: one formatter per family behind a small interface, e.g.
  `IFormatter { string Name; FormatResult Format(string text, FormatOptions options); }`, where `FormatResult` is
  either the formatted text or an error with line and column. A `Formatters` registry maps a highlighter language
  alias (from `FileKinds.LanguageOf`, or `FileKind.Markdown`) to the built-in formatter, if any.
- External tools in `src/DeveloperTools/Services/ExternalFormatters.cs` (desktop only).
- `FilesPageViewModel` gets `FormatDocumentCommand`, `FormatterName` (for the menu label), `CanFormat`.
- Unit tests in `tests/DeveloperTools.Tests/Formatting/`.

### Menu

```
[ Format ▾ ]
  Format document · built-in        Shift+Alt+F
  ──────────────
  Indentation ▸  ● Detect from file
                   2 spaces
                   4 spaces
                   Tabs
  ──────────────
  Use installed formatters   ☑      (desktop only)
  Installed formatters…              → Settings › Formatting
```

When no formatter (built-in or installed) covers the file type, "Format document" is disabled with the tooltip
"No formatter for this file type". The menu is hidden for images and binary files, and disabled when the file is
read-only.

### Options shared by built-in formatters

- **Indent unit:** "Detect from file" (default) uses the file's existing dominant indent (tabs, or the most common
  space step among indented lines); if the file has no indented lines, the language default applies: 4 spaces for
  C#, C, C++, Java, Kotlin, Swift, Dart, Rust, SQL; tabs for Go; 2 spaces for HTML, XML, JSON, CSS, JS, TS. The
  menu choice is remembered in settings (`FormatIndent`: `detect | 2 | 4 | tab`).
- **Line ending:** output uses the file's dominant line ending (`TextFileCodec.DominantLineEnding`).
- **Always:** trailing whitespace removed; runs of blank lines collapsed to one (*Claude's call*); the file
  ends with exactly one newline if it ended with one before, and none if it had none.

### Built-in formatters

Each formatter starts with a tokenizer that knows the language's strings and comments, so whitespace inside them is
never touched. If the tokenizer hits an unterminated string or comment, or brackets/tags do not balance, the
formatter returns an error ("Can't format: `{` opened on line 12 is never closed") and nothing changes. The notice
strip offers "Go to line".

- **C-family re-indenter** (cs, c, cpp, h, hpp, cc, java, js, mjs, cjs, ts, kt, go, rs, swift, dart).
  *(Claude's call)* `jsx` / `tsx` are **not** covered by the built-in formatter: nesting there follows tags, and
  JSX text such as `don't` would look like an unterminated string. They get Prettier on the desktop when it is
  installed, and no formatter otherwise.
  Tokenizes strings (C# verbatim `@""`, raw `"""…"""`, interpolated `$"{…}"`, JS/TS template literals with
  `${}`, C++ raw `R"x(…)x"`, Rust raw `r#"…"#`, Kotlin `"""`, Go backtick strings), char literals and comments.
  **Guiding rule (Claude's call):** code that is already well indented in the common styles (Rider/VS defaults for
  C#, clang-format defaults for C/C++, Prettier-like JS/TS, IntelliJ defaults for Java/Kotlin, gofmt, rustfmt)
  comes out unchanged; the formatter fixes code that is not. Indentation is computed per line as
  `scope level × unit` plus at most one continuation level:
  - **Scope level** goes up by one per *line* that leaves brackets open, not per bracket: `Task.Run(() => {` or
    `foo(function () {` indents its body one level, and the closing `});` returns to the opening line's level. A line
    that starts with a closer takes the level of the line that opened it.
  - **Continuation (+1, never more than one):** a line inside an unclosed `(` or `[` opened on an earlier line; the
    single statement of a braceless `if` / `else` / `for` / `foreach` / `while` / `do` / `using` / `lock`; and a line
    that continues the previous statement, i.e. the previous code line did not end with `;`, `{`, `}`, `,` inside a
    brace initializer, or a label, *and* the current line starts with `.`, `?.`, `?`, `:`, `=>`, a binary operator,
    `where`, `extends`, `implements` or `throws`, or the previous line ends with a binary operator, `=`, `=>` or `(`.
    Method chains (`.Where(…)` on its own line) therefore keep one extra level.
  - Inside a parenthesised continuation the formatter only enforces "at least one level deeper than the statement";
    extra alignment the user chose (e.g. arguments lined up under the first argument) is kept.
  - C# `namespace X {` contents are indented one level (file-scoped `namespace X;` adds none). In C / C++ the
    contents of `namespace X {` follow the file: already-indented contents stay indented, flat input stays at the
    namespace's own level (clang-format default); `public:` / `private:` / `protected:` labels sit at the class's
    level, members one level in.
  - `case` / `default` labels are one level inside `switch`, their bodies one more (C#, Java, JS, TS, Dart; `when`
    branches in Kotlin follow the brace rule). Swift `case` labels sit at the `switch`'s level (Xcode style), and Go
    labels and `case`s follow gofmt. In C / C++ `case` labels follow the file (flat input → clang-format default,
    level with `switch`).
  - *Amended during build (guiding rule):* +2 continuation levels are tolerated for Java / Kotlin (IntelliJ's
    8-space continuation) and C / C++ braced initializer lists; C / C++ continuation width is clang-format's
    4 columns. One nested level is allowed under a ternary branch line, an expression-body (`=>`) line, and C#
    `or` / `and` pattern lines. Kept alignment targets are a token right after an opener, a binary operator or
    `=` / `=>`, the first operand after `return` / `=`, or an operator lined up under an operator on the line above
    (`??` under `??`, `:` under `?`).
  - Preprocessor lines (`#if`, `#region`, `#include`, `#define` …) keep their current indentation. A `\` line
    continuation keeps the following lines as they are.
  - Lines inside multi-line strings and block comments keep their content. The lines of a block comment whose lines
    begin with `*` are re-aligned with the comment's opening line.
  - Braces stay on the line they are on (no Allman ↔ K&R conversion); spacing inside a line is not changed.
- **HTML** (html, htm). Tokenizes tags, attributes (quoted values untouched), comments, `<!DOCTYPE>`, text.
  - Block elements go on their own lines, children indented one level. Inline elements (`a abbr b bdi bdo br cite
    code data dfn em i kbd mark q s samp small span strong sub sup time u var img input label select button
    textarea`) stay in the text flow.
  - Void elements (`area base br col embed hr img input link meta source track wbr`) and self-closing tags need no
    closing tag. Optional closing tags (`li p td th tr option dt dd thead tbody tfoot`) are inferred so missing ones
    don't break the indentation.
  - `<pre>`, `<textarea>` and their contents are copied byte for byte.
  - `<script>` contents are re-indented with the C-family formatter (JS) when the type is empty or a JS type,
    otherwise copied as they are; `<style>` contents use the CSS formatter; both are indented one level inside the
    tag.
  - Text is not reflowed; runs of whitespace inside text are left as they are (they can matter in inline layout).
  - Attributes stay on the tag line as written.
- **XML family** (xml, csproj, props, targets, xaml, axaml, svg, resx, config, nuspec, plist). Elements one per line,
  children indented; elements containing only text stay on one line (`<Version>1.4.0</Version>`); mixed content
  (text and elements together) and anything under `xml:space="preserve"` is copied as it is; comments, CDATA and
  processing instructions are kept; attributes as written.
- **JSON / JSONC** (json, jsonc). Lays out objects and arrays one member per line (empty `{}` / `[]` stay inline),
  `"key": value` with one space after the colon; keeps comments in place and keeps trailing commas when the file
  uses them. Uses its own token-based writer rather than `JsonTools.Format`, which drops comments.
- **CSS / SCSS / LESS** (css, scss, less). One declaration per line, `selector {` on one line, closing brace on its
  own line, a blank line between rules, comments kept, nested rules (SCSS / LESS / CSS nesting, `@media`)
  indented. Selector lists stay on one line as written. `sass` (indented syntax) is not formatted.
- **SQL** (sql). Strings, quoted identifiers (`"x"`, `[x]`, `` `x` ``) and comments untouched; **keyword case kept as
  written** (anti-goal). *(Claude's call)* Two modes per statement: **query statements** it understands (`SELECT`,
  `WITH`, `INSERT`, `UPDATE`, `DELETE`, `MERGE`, and `CREATE TABLE` / `CREATE VIEW … AS SELECT`) are fully laid out
  (whitespace between tokens re-flowed); **every other statement** (`DECLARE`, `IF`, `WHILE`, `ALTER`, `GRANT`,
  `EXEC`, procedure/function headers, unknown dialect syntax) keeps the user's line breaks and only has its
  indentation fixed (by `BEGIN … END` / parenthesis depth). Comments inside a laid-out statement stay attached to
  the token after them; a `--` comment always ends its line. Layout rules for query statements: major clauses start a new line at the statement's indent: `SELECT FROM WHERE GROUP BY
  HAVING ORDER BY LIMIT OFFSET UNION [ALL] EXCEPT INTERSECT INSERT INTO VALUES UPDATE SET DELETE FROM WITH
  RETURNING`, plus `JOIN` variants and `ON`. Select-list items and `SET` assignments go one per line, indented
  under their clause; `AND` / `OR` in `WHERE` / `ON` / `HAVING` start new indented lines. A parenthesised subquery
  (`(` followed by `SELECT` / `WITH`) is indented one level; other parentheses (function calls, `IN (…)`) stay
  inline. `CASE` puts each `WHEN` / `ELSE` on its own line one level in, with `END` lined up with `CASE` (short
  `CASE` expressions that fit in 80 characters stay on one line). Multi-row `VALUES` puts one row per line.
  `CREATE TABLE` puts one column / constraint per line inside its parentheses. Statements are separated by one blank line after `;`. T-SQL `GO` lines and `BEGIN … END` blocks are
  respected (`BEGIN … END` indents like braces). Dialect-specific bodies (`$$ … $$` in PostgreSQL) are copied as
  they are.

**Safety check (built-in only):** before applying, compare the input and output with all whitespace removed. They
must be equal; otherwise the format is refused with "Formatting stopped: it would have changed more than
whitespace" (which would mean a formatter bug). External tools are exempt because they change more than
whitespace on purpose.

### External formatters (desktop)

| Tool | Executables looked for | Languages | Invocation (stdin → stdout) |
|------|------------------------|-----------|------------------------------|
| CSharpier | `csharpier`, `dotnet-csharpier` | cs | `format --write-stdout` reading stdin, with the file path for config lookup (exact flags checked against the installed version) |
| clang-format | `clang-format` | c, cpp, h, hpp, cc | `--assume-filename=<path>` |
| Prettier | `prettier`, also `node_modules/.bin/prettier` searched upward from the file | html, htm, vue, css, scss, less, js, jsx, mjs, cjs, ts, tsx, json, jsonc, yaml, yml, md | `--stdin-filepath <path>` |
| gofmt | `gofmt` | go | stdin |
| rustfmt | `rustfmt` | rs | `--emit stdout` (edition from the nearest `Cargo.toml` via its own lookup) |
| Ruff / Black | `ruff`, `black` | py | `ruff format --stdin-filename <path> -` / `black -q --stdin-filename <path> -` |
| shfmt | `shfmt` | sh, bash | `--filename <path>` |

- **Detection:** search `PATH` (with `PATHEXT` on Windows) and a few well-known folders (`~/.dotnet/tools`, the
  user's global npm folder), once per session when the Format menu is first opened, then cached. Settings ›
  Formatting lists what was found (name, path, version from `--version`) with a "Check again" button.
- **Which runs:** if "Use installed formatters" is on (default) and a tool covers the language, the tool runs;
  otherwise the built-in formatter, if any. When several tools cover a language, the first row in the table wins.
- **Running:** `ProcessStartInfo` with `UseShellExecute = false`, `CreateNoWindow = true`, arguments only through
  `ArgumentList` (never a command string), working directory = the file's folder (so config files are found),
  text passed on stdin and read from stdout as UTF-8. 10-second timeout, after which the process is killed.
- **Folder trust (user's choice):** some tools run code from the project (Prettier loads JS config files and
  plugins). The first time an external tool would run for a file under an explorer root folder, the app asks once:
  "Formatting here may run code from this folder (for example Prettier config files and plugins). Trust this
  folder?" with **Trust** / **Use built-in only**. The answer is stored per root folder in settings
  (`TrustedFormatFolders`, `UntrustedFormatFolders`), shown and changeable in Settings › Formatting, and dropped
  when the folder is removed from the explorer. Files outside any explorer folder (opened with Open file) ask for
  their own folder the same way. An untrusted folder uses the built-in formatter, or shows "No formatter for this
  file type" when there is none. The question applies to all external tools, not only Prettier (one simple rule).
- **Windows npm shims** *(Claude's call)*: `prettier.cmd` is never started (that would go through `cmd.exe`).
  The shim is resolved to `node` plus Prettier's JS entry point (`node_modules/prettier/bin/prettier.cjs` next to
  the shim); if `node` is not on `PATH`, Prettier counts as not installed.
- **Line endings** *(Claude's call)*: the tool's output is converted back to the file's dominant line ending, so a
  CRLF file stays CRLF even when the tool defaults to LF (Prettier's `endOfLine: lf`). The final newline is left
  as the tool writes it.
- **Failure:** non-zero exit, timeout or empty output with a non-empty file → nothing changes; the notice strip
  shows "Prettier couldn't format this file:" plus the first lines of its error output, and offers "Use built-in
  formatter" when one exists for the language. There is no silent fallback (a syntax error reported by the tool is
  useful to see).
- **Untitled / browser-opened files** (no real path) use a temp-free invocation: the path arguments get only a
  file name (for language detection), and the working directory is the user's home folder.

### Applying the result

- On the desktop, formatting runs off the UI thread. If the document changed while it ran, the result is
  discarded. The browser build has no WebAssembly threads, so *(Claude's call)* it formats on the UI thread and
  refuses files over 1 MB with "This file is too large to format in the browser".
- The new text is applied as line-level changes computed with `DiffEngine.LineDiff`, inside
  `Document.BeginUpdate()` / `EndUpdate()`, so it is a single undo step and the caret, selection and scroll
  position stay on lines that didn't change. If the diff times out, the whole text is replaced in one `Replace`.
- If the output equals the input, nothing is applied and the notice says "Already formatted".
- The previews (Markdown, JSON tree, CSV) refresh from the text as they do after any edit.

### Settings

`AppSettings`: `FormatIndent` (`"detect"` default), `UseExternalFormatters` (`true` default),
`TrustedFormatFolders` and `UntrustedFormatFolders` (lists of paths). A **Formatting** section on the Settings
page: the two options, the list of installed formatters, and the trusted / untrusted folders with a remove button
each (desktop only).

## Order of work

The Files page has to exist before its menu does. Suggested order: Files page Task 7 (page UI) → formatter logic
(each family with tests, independent of the UI) → Format menu, external tools and settings → remaining Files page
tasks (8–12). The self-test in Task 12 also formats a small HTML file and a C# file with the built-in formatters
and checks the text.

## Left to the builder

- Class names and internal structure of the tokenizers and formatters; how much tokenizer code the C-family
  languages share (one table-driven tokenizer is expected).
- The exact HTML inline / block element lists beyond those named, and the edge cases of optional closing tags.
- Exact SQL keyword list per dialect beyond the clauses named.
- Exact flags per external tool version (verify against each tool's `--help`), and where else to look for them.
- Wording of new strings and their Turkish translations.
