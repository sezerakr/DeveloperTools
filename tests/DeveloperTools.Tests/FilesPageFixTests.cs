using System.Text;
using DeveloperTools.Services;
using DeveloperTools.Tools;
using DeveloperTools.ViewModels;
using Xunit;

namespace DeveloperTools.Tests;

/// <summary>Regression tests for the final whole-branch review of the Files page.</summary>
[Collection("AppServices")]
public class FilesPageFixTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dt-filesfix-").FullName;
    readonly MemoryStorage _storage = new();
    readonly ScriptedDialogs _dialogs = new();
    readonly SettingsService _settings;

    public FilesPageFixTests()
    {
        AppServices.Storage = _storage;
        _settings = new SettingsService();
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    FilesPageViewModel NewVm() => new(_settings, _dialogs);

    string WriteFile(string name, string text) => WriteFile(name, Encoding.UTF8.GetBytes(text));

    string WriteFile(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // ---------------------------------------------------------------- I1: characters the encoding cannot store

    static readonly byte[] Turkish1254 = [0x47, 0xFC, 0x6C, 0x0A, 0x61, 0x0A, 0x62, 0x0A]; // "Gül\na\nb\n"

    async Task<(FilesPageViewModel Vm, string Path)> Open1254Async()
    {
        var vm = NewVm();
        vm.LegacyCodePageForTests = 1254;
        var path = WriteFile("names.csv", Turkish1254);
        Assert.True(await vm.OpenFileAsync(path));
        return (vm, path);
    }

    [Fact]
    public void Save_refuses_a_character_the_encoding_cannot_store() => SingleThread.Run(async () =>
    {
        var (vm, path) = await Open1254Async();
        var offset = vm.Document.GetOffset(3, 1); // line 3 is "b"
        vm.ApplyEdit(new TextEdit(offset, 0, "→"));

        Assert.False(await vm.SaveAsync());

        Assert.Equal(Turkish1254, File.ReadAllBytes(path));
        Assert.True(vm.IsDirty);
        Assert.True(vm.CanSaveAsUtf8);
        Assert.Contains("Windows-1254", vm.Notice);
        Assert.Contains("→", vm.Notice);
        Assert.Contains("3", vm.Notice);
        Assert.Contains("Nothing was saved", vm.Notice);
    });

    [Fact]
    public void Save_refuses_a_surrogate_pair_and_names_it_whole() => SingleThread.Run(async () =>
    {
        var (vm, path) = await Open1254Async();
        vm.ApplyEdit(new TextEdit(0, 0, "😀"));

        Assert.False(await vm.SaveAsync());

        Assert.Equal(Turkish1254, File.ReadAllBytes(path));
        Assert.Contains("😀", vm.Notice);
    });

    [Fact]
    public void Save_as_utf8_rewrites_the_file_and_says_the_encoding_changed() => SingleThread.Run(async () =>
    {
        var (vm, path) = await Open1254Async();
        vm.ApplyEdit(new TextEdit(vm.Document.GetOffset(3, 1), 0, "→"));
        Assert.False(await vm.SaveAsync());

        await vm.SaveAsUtf8Command.ExecuteAsync(null);

        Assert.Equal(Encoding.UTF8.GetBytes("Gül\na\n→b\n"), File.ReadAllBytes(path));
        Assert.False(vm.IsDirty);
        Assert.False(vm.CanSaveAsUtf8);
        Assert.Contains("UTF-8", vm.StatusText);
        Assert.IsType<UTF8Encoding>(vm.Format!.Encoding);
        Assert.False(vm.Format.HasBom);
        Assert.Contains("UTF-8", vm.StatusMessage);
    });

    [Fact]
    public void Encodable_turkish_edits_still_save_byte_exact() => SingleThread.Run(async () =>
    {
        var (vm, path) = await Open1254Async();
        vm.ApplyEdit(new TextEdit(vm.Document.GetOffset(2, 1), 1, "ş"));

        Assert.True(await vm.SaveAsync());

        Assert.Equal([0x47, 0xFC, 0x6C, 0x0A, 0xFE, 0x0A, 0x62, 0x0A], File.ReadAllBytes(path));
        Assert.False(vm.CanSaveAsUtf8);
    });

    [Fact]
    public void Utf8_files_take_any_character() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var path = WriteFile("u.txt", "abc");
        await vm.OpenFileAsync(path);
        vm.ApplyEdit(new TextEdit(0, 0, "→Ж😀"));

        Assert.True(await vm.SaveAsync());

        Assert.Equal("→Ж😀abc", File.ReadAllText(path));
    });

    // ---------------------------------------------------------------- I2: a pending conflict outlives formatting

    async Task<(FilesPageViewModel Vm, string Path, string ConflictNotice)> OpenInConflictAsync(string text, TextEdit edit)
    {
        var vm = NewVm();
        var path = WriteFile("a.cs", text);
        Assert.True(await vm.OpenFileAsync(path));
        vm.ApplyEdit(edit);
        File.WriteAllText(path, "// changed outside\n");
        await vm.OnFileChangedOnDisk();
        Assert.True(vm.HasConflict);
        return (vm, path, vm.Notice!);
    }

    void AssertConflictStillOffered(FilesPageViewModel vm, string conflictNotice)
    {
        Assert.True(vm.HasConflict);
        Assert.Equal(conflictNotice, vm.Notice);
        Assert.Null(vm.NoticeLine);
        Assert.False(vm.CanUseBuiltInInstead);
    }

    [Fact]
    public void Format_success_keeps_the_conflict_notice() => SingleThread.Run(async () =>
    {
        var (vm, _, conflict) = await OpenInConflictAsync("class A\n{\nvoid M()\n{\nint x=1;\n}\n}\n", new TextEdit(6, 1, "B"));

        await vm.FormatDocumentAsync();
        AssertConflictStillOffered(vm, conflict);
        Assert.Contains("    void M()", vm.Document.Text);

        await vm.FormatDocumentAsync(); // already formatted now
        AssertConflictStillOffered(vm, conflict);
        Assert.Equal("Already formatted", vm.StatusMessage);
    });

    [Fact]
    public void Format_error_keeps_the_conflict_notice() => SingleThread.Run(async () =>
    {
        var (vm, _, conflict) = await OpenInConflictAsync("class A { void M() { }\n}}\n", new TextEdit(6, 1, "B"));

        await vm.FormatDocumentAsync();

        AssertConflictStillOffered(vm, conflict);
        Assert.False(string.IsNullOrEmpty(vm.StatusMessage));
    });

    [Fact]
    public void Conflict_choice_still_decides_what_save_overwrites() => SingleThread.Run(async () =>
    {
        var (vm, path, _) = await OpenInConflictAsync("class A\n{\n}\n", new TextEdit(6, 1, "B"));
        await vm.FormatDocumentAsync();

        vm.KeepMineCommand.Execute(null);

        Assert.False(vm.HasConflict);
        Assert.Null(vm.Notice);
        Assert.True(await vm.SaveAsync());
        Assert.Equal("class B\n{\n}\n", File.ReadAllText(path));
    });

    [Fact]
    public void Conflict_arriving_after_a_format_message_replaces_its_buttons() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var path = WriteFile("a.cs", "class A { void M() { }\n}}\n");
        await vm.OpenFileAsync(path);
        await vm.FormatDocumentAsync();
        Assert.NotNull(vm.NoticeLine);
        vm.ApplyEdit(new TextEdit(6, 1, "B"));
        File.WriteAllText(path, "// changed outside\n");

        await vm.OnFileChangedOnDisk();

        Assert.True(vm.HasConflict);
        Assert.Null(vm.NoticeLine);
    });

    // ---------------------------------------------------------------- I3: our own save is not an outside change

    [Fact]
    public void Typing_right_after_a_save_is_not_a_conflict() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var path = WriteFile("a.txt", "one");
        await vm.OpenFileAsync(path);
        vm.ApplyEdit(new TextEdit(0, 3, "two"));
        Assert.True(await vm.SaveAsync());
        vm.ApplyEdit(new TextEdit(3, 0, "!")); // typed before the watcher got to read the file

        await vm.OnFileChangedOnDisk();

        Assert.False(vm.HasConflict);
        Assert.Null(vm.Notice);
        Assert.Equal("two!", vm.Document.Text);
        Assert.True(vm.IsDirty);
    });

    [Fact]
    public void A_real_outside_change_after_a_save_still_conflicts() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var path = WriteFile("a.txt", "one");
        await vm.OpenFileAsync(path);
        vm.ApplyEdit(new TextEdit(0, 3, "two"));
        Assert.True(await vm.SaveAsync());
        File.WriteAllText(path, "outside");
        vm.ApplyEdit(new TextEdit(3, 0, "!"));

        await vm.OnFileChangedOnDisk();

        Assert.True(vm.HasConflict);
    });

    [Fact]
    public void A_real_outside_change_after_a_save_reloads_when_clean() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var path = WriteFile("a.txt", "one");
        await vm.OpenFileAsync(path);
        vm.ApplyEdit(new TextEdit(0, 3, "two"));
        Assert.True(await vm.SaveAsync());
        File.WriteAllText(path, "outside");

        await vm.OnFileChangedOnDisk();

        Assert.Equal("outside", vm.Document.Text);
        Assert.Contains("Reloaded", vm.StatusMessage);
    });

    [Fact]
    public void Saving_that_flips_the_majority_line_ending_does_not_reload() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var path = WriteFile("a.txt", "a\r\nb\r\nc\n"); // CRLF is the majority
        await vm.OpenFileAsync(path);
        Assert.Equal("\r\n", vm.Format!.LineEnding);
        vm.ApplyEdit(new TextEdit(1, 2, "\n")); // now LF is the majority
        Assert.True(await vm.SaveAsync());

        await vm.OnFileChangedOnDisk();

        Assert.False(vm.HasConflict);
        Assert.DoesNotContain("Reloaded", vm.StatusMessage);
        Assert.Equal("a\nb\r\nc\n", vm.Document.Text);
    });

    [Fact]
    public void Identical_text_in_a_different_line_ending_majority_is_not_a_change() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var path = WriteFile("a.txt", "a\r\nb\r\nc\n");
        await vm.OpenFileAsync(path);
        vm.ApplyEdit(new TextEdit(1, 2, "\n"));
        Assert.True(await vm.SaveAsync()); // Format still says CRLF, the text is LF-majority now
        await vm.OnFileChangedOnDisk();
        vm.StatusMessage = null;
        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, .. "a\nb\r\nc\n"u8]); // same text, but a BOM is a real change

        await vm.OnFileChangedOnDisk();

        Assert.Contains("Reloaded", vm.StatusMessage);
    });

    // ---------------------------------------------------------------- I4: the editor indents the way the file does

    [Theory]
    [InlineData("Makefile", "all:\n    echo hi\n", null, "detect", true, 4)]
    [InlineData("build.mk", "all:\n    echo hi\n", null, "2", true, 4)]
    [InlineData("main.go", "package a\n\nfunc A() {\n    x()\n}\n", "go", "detect", true, 4)]
    [InlineData("A.cs", "class A\n{\n    int x;\n    void M()\n    {\n        x = 1;\n    }\n}\n", "cs", "detect", false, 4)]
    [InlineData("a.json", "{\n  \"a\": {\n    \"b\": 1\n  }\n}\n", "json", "detect", false, 2)]
    [InlineData("empty.cs", "", "cs", "detect", false, 4)]
    [InlineData("a.ts", "let a = 1;\n", "ts", "tab", true, 4)]
    [InlineData("a.ts", "let a = 1;\n", "ts", "2", false, 2)]
    [InlineData("tabs.cs", "class A\n{\n\tint x;\n\tint y;\n}\n", "cs", "detect", true, 4)]
    public void Editor_indent_follows_the_file_and_the_setting(string fileName, string text, string? language, string setting, bool useTabs, int size)
    {
        var indent = FilesPageViewModel.EditorIndent(text, language, fileName, setting);

        Assert.Equal((useTabs, size), indent);
    }

    // ---------------------------------------------------------------- I6: the trust question names the folder it is about

    static ToolEnvironment LocalPrettierEnv(string project, string bin) => new(bin, ".EXE;.CMD", @"C:\home", true, p =>
        p.Equals(Path.Combine(project, "node_modules", ".bin", "prettier.cmd"), StringComparison.OrdinalIgnoreCase)
        || p.Equals(Path.Combine(project, "node_modules", "prettier", "bin", "prettier.cjs"), StringComparison.OrdinalIgnoreCase)
        || p.Equals(Path.Combine(bin, "node.exe"), StringComparison.OrdinalIgnoreCase));

    sealed class EchoRunner : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, string workingDirectory,
            string? stdin, TimeSpan timeout, CancellationToken ct = default) =>
            Task.FromResult(new ProcessResult(0, stdin ?? "", "", false));
    }

    [Fact]
    public void Trust_scope_moves_up_to_a_node_modules_folder_above_the_explorer_root()
    {
        var project = Path.Combine(_dir, "project");
        var root = Path.Combine(project, "packages", "web");
        var file = Path.Combine(root, "src", "a.css");

        Assert.Equal(root, FilesPageViewModel.TrustScopeFor(file, [root]));
        Assert.Equal(project, FilesPageViewModel.TrustScopeFor(file, [root], project)); // node_modules above the root
        Assert.Equal(root, FilesPageViewModel.TrustScopeFor(file, [root], root)); // at the root
        Assert.Equal(root, FilesPageViewModel.TrustScopeFor(file, [root], Path.Combine(root, "src"))); // below the root
    }

    [Fact]
    public void Trust_prompt_names_the_folder_defaults_to_built_in_and_scopes_to_the_prettier_project() => SingleThread.Run(async () =>
    {
        var project = Path.Combine(_dir, "project");
        var root = Path.Combine(project, "web");
        var bin = Path.Combine(_dir, "bin");
        var file = WriteFile(Path.Combine("project", "web", "a.css"), "a{}\n");
        _settings.Current.FileFolders.Add(root);
        _dialogs.ChooseAnswers.Enqueue(0);
        var vm = new FilesPageViewModel(_settings, _dialogs, new ExternalFormatters(new EchoRunner(), LocalPrettierEnv(project, bin)));
        await vm.OpenFileAsync(file);
        await vm.RefreshFormatterAsync();

        await vm.FormatDocumentAsync();

        Assert.Equal(1, _dialogs.ChooseAsked);
        Assert.Contains(project, _dialogs.ChooseMessage);
        Assert.Equal(1, _dialogs.ChooseDefault); // "Use built-in only": Enter never grants trust
        Assert.Equal([project], _settings.Current.TrustedFormatFolders);
    });

    // ---------------------------------------------------------------- M3: hand-edited trust entries

    [Fact]
    public void Corrupt_trust_and_folder_entries_are_skipped() => SingleThread.Run(async () =>
    {
        Assert.Equal(_dir, FilesPageViewModel.TrustScopeFor(Path.Combine(_dir, "a.cs"), ["bad\0root"]));
        _settings.Current.TrustedFormatFolders.Add("bad\0trusted");
        _settings.Current.UntrustedFormatFolders.Add("bad\0untrusted");
        _settings.Current.FileFolders.Add("bad\0folder");
        var vm = NewVm();
        await vm.OpenFileAsync(WriteFile("a.cs", "class A\n{\nvoid M()\n{\n}\n}\n"));

        await vm.RefreshFormatterAsync();
        await vm.FormatDocumentAsync();

        Assert.Contains("    void M()", vm.Document.Text);
    });

    // ---------------------------------------------------------------- M1: a crafted link must not crash

    [Fact]
    public void Following_a_link_with_an_invalid_path_only_shows_a_message() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        await vm.OpenFileAsync(WriteFile("a.md", "[x](a%00b)"));

        await vm.FollowLinkAsync("a%00b");

        Assert.Equal("This link can't be opened", vm.StatusMessage);
        Assert.Equal("a.md", vm.CurrentFileName);
    });
}
