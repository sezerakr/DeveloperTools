using DeveloperTools.Services;
using DeveloperTools.ViewModels;
using Xunit;

namespace DeveloperTools.Tests;

[Collection("AppServices")]
public class MarkdownExplorerTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dt-md-").FullName;
    readonly MemoryStorage _storage = new();
    readonly SettingsService _settings;

    public MarkdownExplorerTests()
    {
        AppServices.Storage = _storage;
        _settings = new SettingsService();
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    string MakeFolder(string name, params string[] files)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, name)).FullName;
        foreach (var file in files)
        {
            var path = Path.Combine(folder, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "# " + file);
        }
        return folder;
    }

    [Fact]
    public void RemoveFolder_drops_it_from_settings_tree_and_settings_page() => SingleThread.Run(async () =>
    {
        var keep = MakeFolder("keep", "k.md");
        var drop = MakeFolder("drop", "d.md");
        _settings.Current.MarkdownFolders.AddRange([keep, drop]);
        var dialogs = new ScriptedDialogs();
        var vm = new MarkdownPageViewModel(_settings, dialogs);
        var settingsPage = new SettingsPageViewModel(_settings, dialogs, new UpdateService(_settings));
        await vm.RefreshAsync();
        Assert.Equal(2, vm.Roots.Count);
        Assert.Equal(2, settingsPage.Folders.Count);

        var saves = 0;
        _settings.Changed += (_, _) => saves++;

        await vm.RemoveFolder(vm.Roots[1]);

        Assert.Equal([keep], _settings.Current.MarkdownFolders);
        Assert.Equal(1, saves); // saved (once: the page refreshes itself, no second pass)
        Assert.Equal([keep], vm.Roots.Select(r => r.FullPath));
        Assert.Equal([keep], settingsPage.Folders.Select(f => f.Path));
        Assert.True(File.Exists(Path.Combine(drop, "d.md"))); // nothing deleted on disk
    });

    [Fact]
    public void RemoveFolder_keeps_an_open_document_with_its_edits() => SingleThread.Run(async () =>
    {
        var folder = MakeFolder("docs", "a.md");
        var file = Path.Combine(folder, "a.md");
        _settings.Current.MarkdownFolders.Add(folder);
        var vm = new MarkdownPageViewModel(_settings, new ScriptedDialogs());
        await vm.RefreshAsync();
        await vm.OpenFileAsync(file);
        vm.Document.Insert(0, "x");
        Assert.True(vm.IsDirty);

        await vm.RemoveFolder(vm.Roots[0]);

        Assert.Empty(vm.Roots);
        Assert.Equal(file, vm.CurrentFilePath);
        Assert.True(vm.IsDirty);
        Assert.StartsWith("x", vm.Document.Text);
    });

    [Fact]
    public void CollapseAll_folds_every_folder() => SingleThread.Run(async () =>
    {
        var folder = MakeFolder("docs", "a.md", Path.Combine("sub", "deep", "b.md"));
        _settings.Current.MarkdownFolders.Add(folder);
        var vm = new MarkdownPageViewModel(_settings, new ScriptedDialogs());
        await vm.RefreshAsync();
        foreach (var node in MarkdownTree.Flatten(vm.Roots).Where(n => n.IsDirectory))
            node.IsExpanded = true;

        vm.CollapseAll();

        Assert.All(MarkdownTree.Flatten(vm.Roots).Where(n => n.IsDirectory),
            n => Assert.False(n.IsExpanded));
        Assert.NotEmpty(vm.Roots);
    });
}
