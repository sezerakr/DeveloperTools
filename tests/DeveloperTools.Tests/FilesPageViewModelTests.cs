using System.Text;
using DeveloperTools.Services;
using DeveloperTools.Tools;
using DeveloperTools.ViewModels;
using Xunit;

namespace DeveloperTools.Tests;

[Collection("AppServices")]
public class FilesPageViewModelTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dt-files-").FullName;
    readonly MemoryStorage _storage = new();
    readonly ScriptedDialogs _dialogs = new();
    readonly SettingsService _settings;

    public FilesPageViewModelTests()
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

    [Fact]
    public void Open_detects_kind_language_and_format() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var path = WriteFile("config.json", "{\r\n  \"a\": 1\r\n}\r\n");

        Assert.True(await vm.OpenFileAsync(path));

        Assert.Equal(path, vm.CurrentFilePath);
        Assert.Equal(FileKind.Json, vm.Kind);
        Assert.Equal("json", vm.Language);
        Assert.Equal("\r\n", vm.Format!.LineEnding);
        Assert.Equal("JSON · UTF-8 · CRLF", vm.StatusText);
        Assert.True(vm.HasPreview);
        Assert.False(vm.IsDirty);
        Assert.False(vm.IsReadOnly);
        Assert.Null(vm.Notice);
        Assert.Equal("{\r\n  \"a\": 1\r\n}\r\n", vm.Document.Text);
    });

    [Fact]
    public void Save_after_edit_changes_only_edited_bytes() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        vm.LegacyCodePageForTests = 1254;
        var path = WriteFile("names.csv", [0x47, 0xFC, 0x6C, 0x0D, 0x0A, 0x78]);
        Assert.True(await vm.OpenFileAsync(path));
        Assert.Equal("Gül\r\nx", vm.Document.Text);

        vm.ApplyEdit(new TextEdit(5, 1, "y"));
        Assert.True(vm.IsDirty);
        Assert.True(await vm.SaveAsync());

        Assert.Equal([0x47, 0xFC, 0x6C, 0x0D, 0x0A, 0x79], File.ReadAllBytes(path));
        Assert.False(vm.IsDirty);
    });

    [Fact]
    public void Binary_file_shows_notice() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var path = WriteFile("tool.bin", [0x4D, 0x5A, 0x00, 0x01, 0x02]);

        await vm.OpenFileAsync(path);

        Assert.NotNull(vm.Notice);
        Assert.Equal(0, vm.Document.TextLength);
        Assert.True(vm.IsReadOnly);
        Assert.False(vm.HasPreview);
        Assert.False(await vm.SaveAsync());
    });

    [Fact]
    public void Read_only_encoding_refuses_to_save() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        // A UTF-8 BOM followed by invalid UTF-8 cannot be written back unchanged.
        var path = WriteFile("broken.txt", [0xEF, 0xBB, 0xBF, 0x61, 0xFF, 0x62]);

        Assert.True(await vm.OpenFileAsync(path));

        Assert.True(vm.IsReadOnly);
        Assert.NotNull(vm.Notice);
        vm.ApplyEdit(new TextEdit(0, 1, "z"));
        Assert.False(vm.IsDirty);
        Assert.False(await vm.SaveAsync());
        Assert.Equal([0xEF, 0xBB, 0xBF, 0x61, 0xFF, 0x62], File.ReadAllBytes(path));
    });

    [Fact]
    public void Too_large_file_is_refused() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var path = Path.Combine(_dir, "huge.log");
        using (var stream = File.Create(path))
            stream.SetLength(21L * 1024 * 1024);

        Assert.False(await vm.OpenFileAsync(path));

        Assert.NotNull(vm.Notice);
        Assert.Null(vm.CurrentFilePath);
    });

    [Fact]
    public void Large_file_suppresses_preview() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var path = WriteFile("big.json", "[" + new string(' ', 3 * 1024 * 1024) + "]");

        Assert.True(await vm.OpenFileAsync(path));

        Assert.True(vm.HasPreview);
        Assert.True(vm.PreviewSuppressed);
        vm.ShowPreviewAnywayCommand.Execute(null);
        Assert.False(vm.PreviewSuppressed);
    });

    [Fact]
    public void Switching_file_when_dirty_and_cancel_keeps_current() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var a = WriteFile("a.txt", "alpha");
        var b = WriteFile("b.txt", "beta");
        await vm.OpenFileAsync(a);
        vm.ApplyEdit(new TextEdit(0, 0, "x"));
        _dialogs.UnsavedChoice = UnsavedChoice.Cancel;

        Assert.False(await vm.OpenFileAsync(b));

        Assert.Equal(1, _dialogs.UnsavedAsked);
        Assert.Equal(a, vm.CurrentFilePath);
        Assert.Equal("xalpha", vm.Document.Text);
        Assert.True(vm.IsDirty);
        Assert.Equal("alpha", File.ReadAllText(a));
    });

    [Fact]
    public void Switching_file_when_dirty_and_save_writes_first() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var a = WriteFile("a.txt", "alpha");
        var b = WriteFile("b.txt", "beta");
        await vm.OpenFileAsync(a);
        vm.ApplyEdit(new TextEdit(0, 0, "x"));
        _dialogs.UnsavedChoice = UnsavedChoice.Save;

        Assert.True(await vm.OpenFileAsync(b));

        Assert.Equal("xalpha", File.ReadAllText(a));
        Assert.Equal(b, vm.CurrentFilePath);
        Assert.Equal("beta", vm.Document.Text);
        Assert.False(vm.IsDirty);
    });

    [Fact]
    public void Outside_change_while_dirty_does_not_reload() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var path = WriteFile("a.txt", "one");
        await vm.OpenFileAsync(path);
        vm.ApplyEdit(new TextEdit(0, 3, "mine"));
        File.WriteAllText(path, "disk");

        await vm.OnFileChangedOnDisk();

        Assert.Equal("mine", vm.Document.Text);
        Assert.True(vm.IsDirty);
        Assert.True(vm.HasConflict);
        Assert.NotNull(vm.Notice);

        await vm.ReloadFromDiskCommand.ExecuteAsync(null);

        Assert.Equal("disk", vm.Document.Text);
        Assert.False(vm.IsDirty);
        Assert.False(vm.HasConflict);
        Assert.Null(vm.Notice);
    });

    [Fact]
    public void Outside_change_while_dirty_can_keep_mine() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var path = WriteFile("a.txt", "one");
        await vm.OpenFileAsync(path);
        vm.ApplyEdit(new TextEdit(0, 3, "mine"));
        File.WriteAllText(path, "disk");
        await vm.OnFileChangedOnDisk();

        vm.KeepMineCommand.Execute(null);

        Assert.False(vm.HasConflict);
        Assert.Null(vm.Notice);
        Assert.True(await vm.SaveAsync());
        Assert.Equal("mine", File.ReadAllText(path));
    });

    [Fact]
    public void Outside_change_while_clean_reloads() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var path = WriteFile("a.txt", "one");
        await vm.OpenFileAsync(path);
        File.WriteAllText(path, "two");

        await vm.OnFileChangedOnDisk();

        Assert.Equal("two", vm.Document.Text);
        Assert.False(vm.IsDirty);
        Assert.False(vm.HasConflict);
    });

    [Fact]
    public void Remove_folder_updates_settings() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var file = WriteFile(Path.Combine("proj", "a.txt"), "alpha");
        var folder = Path.Combine(_dir, "proj");
        await vm.AddFolderAsync(folder);
        Assert.Equal([folder], _settings.Current.FileFolders);
        Assert.Single(vm.Roots);
        Assert.Equal(["a.txt"], vm.Roots[0].Children.Select(c => c.Name));

        Assert.True(await vm.RemoveFolderAsync(vm.Roots[0]));

        Assert.Empty(_settings.Current.FileFolders);
        Assert.Empty(new SettingsService().Current.FileFolders); // saved
        Assert.Empty(vm.Roots);
        Assert.True(File.Exists(file));
    });

    [Fact]
    public void Remove_folder_with_dirty_open_file_asks_first() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var file = WriteFile(Path.Combine("proj", "a.txt"), "alpha");
        var folder = Path.Combine(_dir, "proj");
        await vm.AddFolderAsync(folder);
        await vm.OpenFileAsync(file);
        vm.ApplyEdit(new TextEdit(0, 0, "x"));
        _dialogs.UnsavedChoice = UnsavedChoice.Cancel;

        Assert.False(await vm.RemoveFolderAsync(vm.Roots[0]));

        Assert.Equal(1, _dialogs.UnsavedAsked);
        Assert.Equal([folder], _settings.Current.FileFolders);
        Assert.Single(vm.Roots);
        Assert.Equal(file, vm.CurrentFilePath);
        Assert.True(vm.IsDirty);
    });

    [Fact]
    public void Missing_folder_can_be_removed() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "gone")).FullName;
        await vm.AddFolderAsync(folder);
        Directory.Delete(folder);
        await vm.RefreshAsync();
        Assert.True(vm.Roots[0].IsMissing);

        Assert.True(await vm.RemoveFolderAsync(vm.Roots[0]));
        Assert.Empty(_settings.Current.FileFolders);
    });

    [Fact]
    public void Opening_a_file_in_a_folder_selects_and_expands_its_node() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var file = WriteFile(Path.Combine("proj", "src", "deep", "main.cs"), "class A {}");
        await vm.AddFolderAsync(Path.Combine(_dir, "proj"));

        await vm.OpenFileAsync(file);

        Assert.Equal(file, vm.SelectedNode?.FullPath);
        Assert.True(vm.SelectedNode!.Parent!.IsExpanded);
        Assert.True(vm.SelectedNode.Parent.Parent!.IsExpanded);
        Assert.Equal("cs", vm.Language);
    });

    [Fact]
    public void Relative_link_opens_the_target_file() => SingleThread.Run(async () =>
    {
        var vm = NewVm();
        var readme = WriteFile("README.md", "See [config](docs/my%20config.json#top).");
        var config = WriteFile(Path.Combine("docs", "my config.json"), "{}");
        await vm.OpenFileAsync(readme);

        await vm.FollowLinkAsync("docs/my%20config.json#top");
        Assert.Equal(config, vm.CurrentFilePath);
        Assert.Equal(FileKind.Json, vm.Kind);

        await vm.FollowLinkAsync("missing.txt");
        Assert.Equal(config, vm.CurrentFilePath);
        Assert.Equal("Link target not found: missing.txt", vm.StatusMessage);
    });
}
