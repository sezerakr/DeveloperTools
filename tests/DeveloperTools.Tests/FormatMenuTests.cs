using System.Text;
using DeveloperTools.Localization;
using DeveloperTools.Services;
using DeveloperTools.ViewModels;
using Xunit;

namespace DeveloperTools.Tests;

/// <summary>What the Format menu and Settings › Formatting show, and that the two pages stay in step.</summary>
[Collection("AppServices")]
public class FormatMenuTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dt-formatmenu-").FullName;
    readonly SettingsService _settings;

    sealed class QuietRunner : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, string workingDirectory,
            string? stdin, TimeSpan timeout, CancellationToken ct = default) =>
            Task.FromResult(new ProcessResult(0, stdin ?? "csharpier 1.0\n", "", false));
    }

    public FormatMenuTests()
    {
        AppServices.Storage = new MemoryStorage();
        _settings = new SettingsService();
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    static ToolEnvironment WithCSharpier() => new(@"C:\t", ".EXE", @"C:\home", true,
        p => string.Equals(p, @"C:\t\csharpier.exe", StringComparison.OrdinalIgnoreCase));

    static ExternalFormatters Tools() => new(new QuietRunner(), WithCSharpier());

    FilesPageViewModel NewFiles(ExternalFormatters? tools = null) => new(_settings, new ScriptedDialogs(), tools);

    SettingsPageViewModel NewSettings(ExternalFormatters? tools = null) =>
        new(_settings, new ScriptedDialogs(), new UpdateService(_settings), tools);

    async Task<FilesPageViewModel> OpenAsync(string name, string text, ExternalFormatters? tools = null)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        var vm = NewFiles(tools);
        await vm.OpenFileAsync(path);
        await vm.RefreshFormatterAsync();
        return vm;
    }

    static async Task<bool> WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(10);
        return condition();
    }

    [Fact]
    public void Label_names_the_formatter_or_is_disabled_with_a_tip() => SingleThread.Run(async () =>
    {
        var cs = await OpenAsync("a.cs", "class A {}\n");
        Assert.Equal(Loc.F("Format document · {0}", Loc.T("built-in")), cs.FormatDocumentLabel);
        Assert.Null(cs.FormatDocumentTip);
        Assert.True(cs.ShowFormatMenu);

        var yaml = await OpenAsync("a.yaml", "a: 1\n");
        Assert.Equal(Loc.T("Format document"), yaml.FormatDocumentLabel);
        Assert.Equal(Loc.T("No formatter for this file type"), yaml.FormatDocumentTip);
        Assert.False(yaml.FormatDocumentCommand.CanExecute(null));
    });

    [Fact]
    public void Menu_hidden_without_a_document_and_disabled_when_read_only() => SingleThread.Run(async () =>
    {
        var empty = NewFiles();
        Assert.False(empty.ShowFormatMenu);

        var vm = await OpenAsync("a.cs", "class A {}\n");
        Assert.True(vm.CanOpenFormatMenu);
        vm.IsReadOnly = true;
        Assert.False(vm.CanOpenFormatMenu);
        Assert.True(vm.ShowFormatMenu); // disabled, not hidden
    });

    [Fact]
    public void Menu_hidden_for_binary_files() => SingleThread.Run(async () =>
    {
        var path = Path.Combine(_dir, "a.bin");
        File.WriteAllBytes(path, [0, 1, 2, 0, 0, 255, 0, 0, 0, 1]);
        var vm = NewFiles();
        await vm.OpenFileAsync(path);
        Assert.False(vm.ShowFormatMenu);
    });

    [Fact]
    public void Indent_radio_items_follow_the_setting_and_write_it() => SingleThread.Run(async () =>
    {
        var vm = NewFiles();
        Assert.True(vm.IsIndentDetect);

        vm.IsIndent4 = true;
        Assert.Equal("4", _settings.Current.FormatIndent);
        Assert.True(vm.IsIndent4);
        Assert.False(vm.IsIndentDetect);

        vm.IsIndentTab = true;
        Assert.Equal("tab", _settings.Current.FormatIndent);
        await Task.CompletedTask;
    });

    [Fact]
    public void Settings_page_indent_choice_reaches_the_files_page() => SingleThread.Run(async () =>
    {
        var files = NewFiles();
        var settings = NewSettings();
        var raised = new List<string?>();
        files.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        settings.FormatIndentChoice = "2 spaces";

        Assert.Equal("2", files.FormatIndent);
        Assert.True(files.IsIndent2);
        Assert.Contains(nameof(FilesPageViewModel.FormatIndent), raised);
        Assert.Contains(nameof(FilesPageViewModel.IsIndent2), raised);

        files.IsIndentTab = true; // and back, without a write loop
        Assert.Equal("Tabs", settings.FormatIndentChoice);
        await Task.CompletedTask;
    });

    [Fact]
    public void Turning_off_installed_formatters_in_settings_updates_the_files_menu() => SingleThread.Run(async () =>
    {
        var tools = Tools();
        var files = await OpenAsync("a.cs", "class A {}\n", tools);
        _settings.Current.TrustedFormatFolders.Add(Path.GetFullPath(_dir));
        Assert.Equal("CSharpier", files.FormatterName);
        var settings = NewSettings(tools);

        settings.UseExternalFormatters = false;

        Assert.False(files.UseExternalFormatters);
        Assert.True(await WaitFor(() => files.FormatterName == Loc.T("built-in")));
        Assert.True(files.CanFormat);
    });

    [Fact]
    public void Removing_an_untrusted_folder_in_settings_brings_the_tool_back() => SingleThread.Run(async () =>
    {
        var tools = Tools();
        _settings.Current.UntrustedFormatFolders.Add(Path.GetFullPath(_dir));
        var files = await OpenAsync("a.cs", "class A {}\n", tools);
        Assert.Equal(Loc.T("built-in"), files.FormatterName);
        var settings = NewSettings(tools);
        var row = Assert.Single(settings.UntrustedFormatFolders);

        row.RemoveCommand.Execute(null);

        Assert.Empty(_settings.Current.UntrustedFormatFolders);
        Assert.Empty(settings.UntrustedFormatFolders);
        Assert.True(settings.HasNoUntrustedFolders);
        Assert.True(await WaitFor(() => files.FormatterName == "CSharpier"));
    });

    [Fact]
    public void Trust_answer_given_on_the_files_page_shows_in_settings() => SingleThread.Run(async () =>
    {
        var settings = NewSettings(Tools());
        Assert.True(settings.HasNoTrustedFolders);

        _settings.Current.TrustedFormatFolders.Add(Path.GetFullPath(_dir));
        _settings.Save();

        Assert.Single(settings.TrustedFormatFolders);
        Assert.False(settings.HasNoTrustedFolders);
        await Task.CompletedTask;
    });

    [Fact]
    public void Settings_lists_installed_tools_when_the_tab_opens_and_has_none_in_the_browser() => SingleThread.Run(async () =>
    {
        var settings = NewSettings(Tools());
        Assert.Empty(settings.InstalledTools);

        settings.ShowFormatting();

        Assert.True(await WaitFor(() => settings.InstalledTools.Count == 1));
        Assert.Equal("CSharpier", settings.InstalledTools[0].Name);
        Assert.Equal(@"C:\t\csharpier.exe", settings.InstalledTools[0].Path);
        Assert.Equal("1.0", settings.InstalledTools[0].Version.Replace("csharpier ", "").Trim());
        Assert.True(settings.CanUseExternalTools);

        Assert.False(NewSettings().CanUseExternalTools);
    });

    [Fact]
    public void Open_formatter_settings_raises_the_request() => SingleThread.Run(async () =>
    {
        var files = NewFiles();
        var raised = 0;
        files.OpenFormatterSettingsRequested += (_, _) => raised++;

        files.OpenFormatterSettingsCommand.Execute(null);

        Assert.Equal(1, raised);
        await Task.CompletedTask;
    });
}
