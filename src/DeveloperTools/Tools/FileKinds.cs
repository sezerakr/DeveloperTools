using System;
using System.Collections.Generic;
using System.IO;
using DeveloperTools.Markdown;

namespace DeveloperTools.Tools;

public enum FileKind { Text, Markdown, Json, Csv, Image }

/// <summary>A single replacement in a text buffer: <paramref name="Length"/> characters at <paramref name="Offset"/> become <paramref name="Text"/>.</summary>
public readonly record struct TextEdit(int Offset, int Length, string Text);

/// <summary>Classifies files by name for the Files page: preview kind and syntax-highlighter language.</summary>
public static class FileKinds
{
    static readonly HashSet<string> JsonExtensions = new(StringComparer.OrdinalIgnoreCase) { "json", "jsonc" };
    static readonly HashSet<string> CsvExtensions = new(StringComparer.OrdinalIgnoreCase) { "csv", "tsv" };
    static readonly HashSet<string> MarkdownExtensions = new(StringComparer.OrdinalIgnoreCase) { "md", "markdown" };
    static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { "png", "jpg", "jpeg", "gif", "bmp", "webp", "ico" };

    // Extensions whose highlighter alias differs from the extension itself.
    static readonly Dictionary<string, string> LanguageByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        ["csproj"] = "xml", ["props"] = "xml", ["targets"] = "xml", ["xaml"] = "xml", ["axaml"] = "xml", ["xml"] = "xml",
        ["svg"] = "xml", ["resx"] = "xml", ["config"] = "xml", ["nuspec"] = "xml", ["plist"] = "xml",
        ["yml"] = "yaml",
        ["htm"] = "html",
        ["ps1"] = "powershell", ["psm1"] = "powershell", ["psd1"] = "powershell",
    };

    static string Extension(string path) => Path.GetExtension(path).TrimStart('.');

    public static FileKind KindOf(string path)
    {
        var ext = Extension(path);
        if (JsonExtensions.Contains(ext)) return FileKind.Json;
        if (CsvExtensions.Contains(ext)) return FileKind.Csv;
        if (MarkdownExtensions.Contains(ext)) return FileKind.Markdown;
        if (ImageExtensions.Contains(ext)) return FileKind.Image;
        return FileKind.Text;
    }

    /// <summary>CodeHighlighter alias for the file, or null for plain text (Markdown uses its own highlighter).</summary>
    public static string? LanguageOf(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Equals("Dockerfile", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Containerfile", StringComparison.OrdinalIgnoreCase))
            return "dockerfile";

        var ext = Extension(path).ToLowerInvariant();
        if (ext.Length == 0 || MarkdownExtensions.Contains(ext)) return null;
        if (LanguageByExtension.TryGetValue(ext, out var mapped)) return mapped;
        return CodeHighlighter.IsSupported(ext) ? ext : null;
    }

    public static bool HasPreview(FileKind kind) => kind is FileKind.Markdown or FileKind.Json or FileKind.Csv or FileKind.Image;
}
