using DeveloperTools.Models;
using DeveloperTools.Services;
using Xunit;

namespace DeveloperTools.Tests;

public class FileTreeTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("dt-filetree-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    void MakeSample()
    {
        foreach (var d in new[] { "src", "node_modules", ".github" })
            Directory.CreateDirectory(Path.Combine(_dir, d));
        File.WriteAllText(Path.Combine(_dir, "node_modules", "pkg.json"), "{}");
        foreach (var f in new[] { ".gitignore", "b.txt", "A.json" })
            File.WriteAllText(Path.Combine(_dir, f), "");
    }

    static bool HasOnlyPlaceholder(FileNode folder) => folder.Children.Count == 1 && folder.Children[0].IsPlaceholder;

    static FileNode Child(FileNode folder, string name) => folder.Children.Single(c => c.Name == name);

    [Fact]
    public async Task Children_sorted_folders_first_with_dotfiles()
    {
        MakeSample();
        var root = FileTree.CreateRoot(_dir);
        Assert.True(HasOnlyPlaceholder(root));
        Assert.False(root.ChildrenLoaded);

        await FileTree.LoadChildrenAsync(root);

        Assert.True(root.ChildrenLoaded);
        Assert.Equal([".github", "node_modules", "src", ".gitignore", "A.json", "b.txt"], root.Children.Select(c => c.Name));
        Assert.True(Child(root, "node_modules").IsNoise);
        Assert.False(Child(root, "src").IsNoise);
        Assert.False(Child(root, ".github").IsNoise);
        Assert.All(root.Children.Where(c => c.IsDirectory), d => Assert.True(HasOnlyPlaceholder(d)));
        Assert.All(root.Children.Where(c => c.IsFile), f => Assert.Empty(f.Children));
    }

    [Fact]
    public async Task Noise_folders_are_not_read_until_loaded()
    {
        MakeSample();
        var root = FileTree.CreateRoot(_dir);
        await FileTree.LoadChildrenAsync(root);

        var modules = Child(root, "node_modules");
        Assert.True(HasOnlyPlaceholder(modules));
        Assert.False(modules.ChildrenLoaded);

        await FileTree.LoadChildrenAsync(modules);
        Assert.Equal(["pkg.json"], modules.Children.Select(c => c.Name));
    }

    [Fact]
    public void Missing_root_is_flagged()
    {
        var root = FileTree.CreateRoot(Path.Combine(_dir, "nope"));
        Assert.True(root.IsMissing);
        Assert.Empty(root.Children);
    }

    [Fact]
    public async Task Loading_twice_keeps_the_same_nodes()
    {
        MakeSample();
        var root = FileTree.CreateRoot(_dir);
        await Task.WhenAll(FileTree.LoadChildrenAsync(root), FileTree.LoadChildrenAsync(root));
        var first = root.Children.ToList();

        await FileTree.LoadChildrenAsync(root);

        Assert.Equal(6, first.Count);
        Assert.Equal(first, root.Children);
    }

    [Fact]
    public async Task Refresh_keeps_loaded_nodes_and_picks_up_changes()
    {
        MakeSample();
        var root = FileTree.CreateRoot(_dir);
        await FileTree.LoadChildrenAsync(root);
        var src = Child(root, "src");
        src.IsExpanded = true;
        await FileTree.LoadChildrenAsync(src);
        File.WriteAllText(Path.Combine(_dir, "src", "main.cs"), "");
        File.WriteAllText(Path.Combine(_dir, "c.txt"), "");
        File.Delete(Path.Combine(_dir, "b.txt"));

        await FileTree.RefreshAsync(root);

        Assert.Equal([".github", "node_modules", "src", ".gitignore", "A.json", "c.txt"], root.Children.Select(c => c.Name));
        Assert.Same(src, Child(root, "src"));
        Assert.True(src.IsExpanded);
        Assert.Equal(["main.cs"], src.Children.Select(c => c.Name));
        Assert.True(HasOnlyPlaceholder(Child(root, "node_modules"))); // not loaded, so not read
    }

    [Fact]
    public void Inside_noise_looks_only_below_the_root()
    {
        var root = Path.Combine(_dir, "build"); // a root may itself have a noise name
        string[] roots = [root];
        Assert.True(FileTree.IsInsideNoise(Path.Combine(root, "node_modules", "x", "y.js"), roots));
        Assert.True(FileTree.IsInsideNoise(Path.Combine(root, "src", "OBJ", "a.dll"), roots));
        Assert.False(FileTree.IsInsideNoise(Path.Combine(root, "node_modules"), roots)); // the folder itself shows in the tree
        Assert.False(FileTree.IsInsideNoise(Path.Combine(root, "src", "a.cs"), roots));
        Assert.False(FileTree.IsInsideNoise(Path.Combine(_dir, "other", "bin", "a.dll"), roots));
    }
}
