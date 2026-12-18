namespace DeveloperTools.Tools.Formatting;

/// <summary>Registry of built-in formatters and the options they share.</summary>
public static class Formatters
{
    /// <summary>The built-in formatter for a highlighter language alias, or null when there is none.</summary>
    public static IFormatter? BuiltInFor(string? language, FileKind kind) => language switch
    {
        _ => null
    };

    public static string DefaultIndent(string? language) => language switch
    {
        "go" or "makefile" => "\t",
        "json" or "css" or "scss" or "html" or "xml" or "js" or "ts" or "yaml" => "  ",
        _ => "    "
    };

    /// <summary>Indent from the setting ("2", "4", "8", "tab", otherwise detect) and the file's own newline style.</summary>
    public static FormatOptions OptionsFor(string text, string? language, string formatIndentSetting)
    {
        var indent = formatIndentSetting switch
        {
            "2" => "  ",
            "4" => "    ",
            "8" => "        ",
            "tab" => "\t",
            _ => FormatCore.DetectIndent(text, DefaultIndent(language))
        };
        return new FormatOptions(indent, text.Contains("\r\n") ? "\r\n" : "\n");
    }
}
