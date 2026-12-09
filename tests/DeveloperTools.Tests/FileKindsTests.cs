using DeveloperTools.Markdown;
using DeveloperTools.Tools;
using Xunit;

namespace DeveloperTools.Tests;

public class FileKindsTests
{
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

    [Fact]
    public void Every_language_is_supported_by_the_highlighter() =>
        Assert.All(new[] { "q.sql", "Dockerfile", "app.csproj", "ci.yml", "x.ps1", "a.tsx" },
                   p => Assert.True(CodeHighlighter.IsSupported(FileKinds.LanguageOf(p))));
}
