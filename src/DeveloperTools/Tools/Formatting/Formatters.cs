namespace DeveloperTools.Tools.Formatting;

/// <summary>Registry of built-in formatters and the options they share.</summary>
public static class Formatters
{
    /// <summary>The built-in formatter for a highlighter language alias, or null when there is none.</summary>
    public static IFormatter? BuiltInFor(string? language, FileKind kind) => language switch
    {
        "cs" => new CFamilyFormatter(CLanguage.CSharp),
        "c" or "h" => new CFamilyFormatter(CLanguage.C),
        "cpp" or "hpp" or "cc" or "c++" => new CFamilyFormatter(CLanguage.Cpp),
        "java" => new CFamilyFormatter(CLanguage.Java),
        "js" or "mjs" or "cjs" or "javascript" => new CFamilyFormatter(CLanguage.JavaScript),
        "ts" or "typescript" => new CFamilyFormatter(CLanguage.TypeScript),
        "kt" => new CFamilyFormatter(CLanguage.Kotlin),
        "go" => new CFamilyFormatter(CLanguage.Go),
        "rs" or "rust" => new CFamilyFormatter(CLanguage.Rust),
        "swift" => new CFamilyFormatter(CLanguage.Swift),
        "dart" => new CFamilyFormatter(CLanguage.Dart),
        "json" or "jsonc" => new JsonFormatter(),
        "css" or "scss" or "less" => new CssFormatter(),
        "xml" => new XmlFormatter(),
        "sql" => new SqlFormatter(),
        "html" or "htm" => new HtmlFormatter(),
        _ => null
    };

    public static string DefaultIndent(string? language) => language switch
    {
        "go" or "makefile" => "\t",
        "json" or "css" or "scss" or "html" or "htm" or "xml" or "js" or "mjs" or "cjs" or "jsx" or "javascript"
            or "ts" or "tsx" or "typescript" or "yaml" => "  ",
        _ => "    "
    };

    /// <summary>Indent from the setting ("2", "4", "tab"; anything else detects) and the file's own newline style.</summary>
    public static FormatOptions OptionsFor(string text, string? language, string formatIndentSetting)
    {
        var indent = formatIndentSetting switch
        {
            "2" => "  ",
            "4" => "    ",
            "tab" => "\t",
            _ => FormatCore.DetectIndent(text, DefaultIndent(language))
        };
        return new FormatOptions(indent, TextFileCodec.DominantLineEnding(text));
    }
}
