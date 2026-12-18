using System.Text;
using DeveloperTools.Localization;
using DeveloperTools.Services;
using DeveloperTools.ViewModels;
using Xunit;

namespace DeveloperTools.Tests;

[Collection("AppServices")]
public class FormatDocumentTests : IDisposable
{
    const string Flat = "class A\n{\nvoid M()\n{\nint x=1;\n}\n}\n";

    readonly string _dir = Directory.CreateTempSubdirectory("dt-format-").FullName;
    readonly MemoryStorage _storage = new();
    readonly ScriptedDialogs _dialogs = new();
    readonly SettingsService _settings;
    readonly FakeRunner _runner = new();

    sealed class FakeRunner : IProcessRunner
    {
        public int FormatCalls { get; private set; }
        public Func<string?, ProcessResult> OnFormat { get; set; } = text => new ProcessResult(0, text ?? "", "", false);
        public Action? Before { get; set; }

        public Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, string workingDirectory,
            string? stdin, TimeSpan timeout, CancellationToken ct = default)
        {
            if (stdin is null)
                return Task.FromResult(new ProcessResult(0, "csharpier 1.0\n", "", false)); // the --version probe
            FormatCalls++;
            Before?.Invoke();
            return Task.FromResult(OnFormat(stdin));
        }
    }

    public FormatDocumentTests()
    {
        AppServices.Storage = _storage;
        _settings = new SettingsService();
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    static ToolEnvironment WithCSharpier() => new(@"C:\t", ".EXE", @"C:\home", true,
        p => string.Equals(p, @"C:\t\csharpier.exe", StringComparison.OrdinalIgnoreCase));

    FilesPageViewModel NewVm(bool withTool = false) =>
        new(_settings, _dialogs, withTool ? new ExternalFormatters(_runner, WithCSharpier()) : null);

    string WriteFile(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    static string Root(string dir) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));

    async Task<FilesPageViewModel> OpenAsync(string name, string text, bool withTool = false)
    {
        var vm = NewVm(withTool);
        await vm.OpenFileAsync(WriteFile(name, text));
        await vm.RefreshFormatterAsync();
        return vm;
    }

    [Fact]
    public void Builtin_format_is_one_undo_step() => SingleThread.Run(async () =>
    {
        var vm = await OpenAsync("a.cs", Flat);
        Assert.Equal(Loc.T("built-in"), vm.FormatterName);

        await vm.FormatDocumentAsync();

        Assert.NotEqual(Flat, vm.Document.Text);
        Assert.True(vm.IsDirty);
        vm.Document.UndoStack.Undo();
        Assert.Equal(Flat, vm.Document.Text);
    });

    [Fact]
    public void Caret_line_kept_on_unchanged_line() => SingleThread.Run(async () =>
    {
        const string text = "class A\n{\nvoid M(){int x=1;}\n}\n";
        var vm = await OpenAsync("a.cs", text);
        var caret = vm.Document.GetOffset(1, 3); // inside "class A", which stays as it is
        var anchor = new AvaloniaEdit.Document.TextAnchor[] { vm.Document.CreateAnchor(caret) };

        await vm.FormatDocumentAsync();

        Assert.NotEqual(text, vm.Document.Text);
        Assert.Equal(caret, anchor[0].Offset);
        Assert.StartsWith("class A\n", vm.Document.Text.Replace("\r\n", "\n"));
    });

    [Fact]
    public void Already_formatted_makes_no_edit() => SingleThread.Run(async () =>
    {
        var vm = await OpenAsync("a.json", "{\n  \"a\": 1\n}\n");

        await vm.FormatDocumentAsync();

        Assert.False(vm.IsDirty);
        Assert.Equal(Loc.T("Already formatted"), vm.Notice);
    });

    [Fact]
    public void Format_error_sets_notice_line() => SingleThread.Run(async () =>
    {
        var vm = await OpenAsync("a.cs", "class A { void M() { }\n}}\n");
        Assert.NotNull(vm.FormatterName);

        await vm.FormatDocumentAsync();

        Assert.NotNull(vm.Notice);
        Assert.Equal(2, vm.NoticeLine);
        Assert.Equal("class A { void M() { }\n}}\n", vm.Document.Text.Replace("\r\n", "\n"));
        Assert.False(vm.IsDirty);
    });

    [Fact]
    public void Go_to_notice_line_raises_the_event() => SingleThread.Run(async () =>
    {
        var vm = await OpenAsync("a.cs", "class A { void M() { }\n}}\n");
        await vm.FormatDocumentAsync();
        (int Line, int Column)? raised = null;
        vm.GoToLineRequested += (_, e) => raised = e;

        vm.GoToNoticeLineCommand.Execute(null);

        Assert.Equal(vm.NoticeLine, raised?.Line);
    });

    [Fact]
    public void Format_disabled_for_read_only() => SingleThread.Run(async () =>
    {
        var vm = await OpenAsync("a.cs", Flat);
        Assert.True(vm.CanFormat);

        vm.IsReadOnly = true;
        await vm.RefreshFormatterAsync();

        Assert.False(vm.CanFormat);
        Assert.False(vm.FormatDocumentCommand.CanExecute(null));
    });

    [Fact]
    public void Format_disabled_when_no_formatter() => SingleThread.Run(async () =>
    {
        var vm = await OpenAsync("a.yaml", "a:   1\n");

        Assert.Null(vm.FormatterName);
        Assert.False(vm.CanFormat);
    });

    [Fact]
    public void Trust_prompt_asked_once_per_root() => SingleThread.Run(async () =>
    {
        _settings.Current.FileFolders.Add(Root(_dir));
        _dialogs.ChooseAnswers.Enqueue(0);
        var vm = await OpenAsync("a.cs", Flat, withTool: true);
        _runner.OnFormat = _ => new ProcessResult(0, "class A { }\n", "", false);

        await vm.FormatDocumentAsync();
        Assert.Equal(1, _dialogs.ChooseAsked);
        Assert.Equal(1, _runner.FormatCalls);
        Assert.Contains(Root(_dir), _settings.Current.TrustedFormatFolders);

        await vm.OpenFileAsync(WriteFile(Path.Combine("sub", "b.cs"), Flat));
        await vm.RefreshFormatterAsync();
        await vm.FormatDocumentAsync();

        Assert.Equal(1, _dialogs.ChooseAsked);
        Assert.Equal(2, _runner.FormatCalls);
    });

    [Fact]
    public void Untrusted_folder_uses_builtin() => SingleThread.Run(async () =>
    {
        _dialogs.ChooseAnswers.Enqueue(1);
        var vm = await OpenAsync("a.cs", Flat, withTool: true);

        await vm.FormatDocumentAsync();

        Assert.Equal(0, _runner.FormatCalls);
        Assert.NotEqual(Flat, vm.Document.Text);
        Assert.Contains(Root(_dir), _settings.Current.UntrustedFormatFolders);
        Assert.Equal(Loc.T("built-in"), vm.FormatterName);
    });

    [Fact]
    public void Dismissed_trust_prompt_stores_nothing() => SingleThread.Run(async () =>
    {
        _dialogs.ChooseAnswers.Enqueue(null);
        var vm = await OpenAsync("a.cs", Flat, withTool: true);

        await vm.FormatDocumentAsync();

        Assert.Empty(_settings.Current.TrustedFormatFolders);
        Assert.Empty(_settings.Current.UntrustedFormatFolders);
        Assert.Equal(0, _runner.FormatCalls);
        Assert.NotEqual(Flat, vm.Document.Text);
    });

    [Fact]
    public void Tool_failure_offers_builtin() => SingleThread.Run(async () =>
    {
        _settings.Current.TrustedFormatFolders.Add(Root(_dir));
        _runner.OnFormat = _ => new ProcessResult(1, "", "boom", false);
        var vm = await OpenAsync("a.cs", Flat, withTool: true);
        Assert.Equal("CSharpier", vm.FormatterName);

        await vm.FormatDocumentAsync();

        Assert.Equal(Flat, vm.Document.Text);
        Assert.True(vm.CanUseBuiltInInstead);
        Assert.Contains("CSharpier", vm.Notice);
        Assert.Contains("boom", vm.Notice);

        await vm.FormatDocumentAsync(true);

        Assert.NotEqual(Flat, vm.Document.Text);
        Assert.False(vm.CanUseBuiltInInstead);
        Assert.Equal(1, _runner.FormatCalls);
    });

    [Fact]
    public void Result_is_discarded_if_text_changed_while_formatting() => SingleThread.Run(async () =>
    {
        _settings.Current.TrustedFormatFolders.Add(Root(_dir));
        var vm = await OpenAsync("a.cs", Flat, withTool: true);
        _runner.Before = () => vm.Document.Insert(0, "X");
        _runner.OnFormat = _ => new ProcessResult(0, "class Formatted { }\n", "", false);

        await vm.FormatDocumentAsync();

        Assert.Equal("X" + Flat, vm.Document.Text);
    });

    [Fact]
    public void External_disabled_setting_uses_builtin() => SingleThread.Run(async () =>
    {
        _settings.Current.TrustedFormatFolders.Add(Root(_dir));
        _settings.Current.UseExternalFormatters = false;
        var vm = await OpenAsync("a.cs", Flat, withTool: true);
        Assert.Equal(Loc.T("built-in"), vm.FormatterName);

        await vm.FormatDocumentAsync();

        Assert.Equal(0, _runner.FormatCalls);
        Assert.NotEqual(Flat, vm.Document.Text);
    });

    [Fact]
    public void Remove_folder_drops_trust() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        await vm.AddFolderAsync(_dir);
        var root = Root(_dir);
        _settings.Current.TrustedFormatFolders.Add(root);
        _settings.Current.UntrustedFormatFolders.Add(root);

        await vm.RemoveFolderAsync(vm.Roots.Single());

        Assert.Empty(_settings.Current.TrustedFormatFolders);
        Assert.Empty(_settings.Current.UntrustedFormatFolders);
    });

    [Fact]
    public void TrustScopeFor_prefers_containing_root()
    {
        var root = Root(_dir);
        var file = Path.Combine(root, "sub", "a.cs");
        var other = Path.Combine(Path.GetTempPath(), "dt-elsewhere", "b.cs");

        Assert.Equal(root, FilesPageViewModel.TrustScopeFor(file, [root]));
        Assert.Equal(Path.GetDirectoryName(other), FilesPageViewModel.TrustScopeFor(other, [root]));
    }
}
