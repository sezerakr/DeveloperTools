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
}
