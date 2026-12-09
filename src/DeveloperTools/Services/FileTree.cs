using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using DeveloperTools.Models;

namespace DeveloperTools.Services;

/// <summary>
/// Lazy explorer tree for the Files page: every file and folder is listed (dotfiles included), but a folder's
/// contents are read only when it is first expanded (on a background thread), so large repos stay fast.
/// Unread folders hold one placeholder child so the tree shows an expander. Reparse points (symlinks,
/// junctions) to folders are not listed, so nothing outside the folder is followed.
/// </summary>
public static class FileTree
{
    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "packages", "dist", "target", "build", "out",
        ".git", ".vs", ".idea", "__pycache__", "venv"
    };

    private static readonly EnumerationOptions ListOptions = new()
    {
        AttributesToSkip = 0, // hidden and system entries are listed too
        IgnoreInaccessible = true,
        RecurseSubdirectories = false
    };

    /// <summary>Loads in progress, so expanding twice quickly reads the folder once.</summary>
    private static readonly ConditionalWeakTable<FileNode, Task> Loading = new();

    /// <summary>Build and dependency folders: dimmed, never expanded automatically, ignored by the watcher.</summary>
    public static IReadOnlySet<string> NoiseFolders => Noise;

    /// <summary>A top folder: flagged <see cref="FileNode.IsMissing"/> when absent, otherwise not read yet.</summary>
    public static FileNode CreateRoot(string path)
    {
        var root = new FileNode(path, isDirectory: true);
        if (Directory.Exists(path))
            AddPlaceholder(root);
        else
            root.IsMissing = true;
        Track(root);
        return root;
    }

    /// <summary>Reads the folder's children, replacing the placeholder. Does nothing once loaded.</summary>
    public static Task LoadChildrenAsync(FileNode folder)
    {
        if (!folder.IsDirectory || folder.IsMissing || folder.ChildrenLoaded)
            return Task.CompletedTask;
        if (Loading.TryGetValue(folder, out var running))
            return running;

        var task = LoadCoreAsync(folder);
        if (!task.IsCompleted)
            Loading.AddOrUpdate(folder, task);
        return task;
    }

    private static async Task LoadCoreAsync(FileNode folder)
    {
        try
        {
            var entries = await Task.Run(() => ReadEntries(folder.FullPath));
            if (folder.ChildrenLoaded)
                return;
            folder.Children.Clear();
            foreach (var (path, isDirectory) in entries)
                folder.Children.Add(CreateChild(path, isDirectory, folder));
            folder.ChildrenLoaded = true;
        }
        finally
        {
            Loading.Remove(folder);
        }
    }

    /// <summary>
    /// Re-reads a loaded folder and every loaded folder below it. Existing nodes are kept (with their expansion
    /// and loaded children); new entries are added, removed ones dropped. Unread folders are not touched.
    /// </summary>
    public static async Task RefreshAsync(FileNode folder)
    {
        if (!folder.IsDirectory || !folder.ChildrenLoaded)
            return;

        var entries = await Task.Run(() => ReadEntries(folder.FullPath));
        var existing = new Dictionary<(string, bool), FileNode>();
        foreach (var child in folder.Children)
            if (!child.IsPlaceholder)
                existing[(child.FullPath, child.IsDirectory)] = child;

        var children = entries
            .Select(e => existing.TryGetValue(e, out var node) ? node : CreateChild(e.Path, e.IsDirectory, folder))
            .ToList();
        Sync(folder.Children, children);

        foreach (var child in children)
            if (child.ChildrenLoaded)
                await RefreshAsync(child);
    }

    /// <summary>True when a path lies inside a noise folder below one of the roots (the noise folder itself is not inside).</summary>
    public static bool IsInsideNoise(string path, IEnumerable<string> roots)
    {
        foreach (var root in roots)
        {
            var prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            var parts = path[prefix.Length..].Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length - 1; i++) // the last part is the entry itself
                if (Noise.Contains(parts[i]))
                    return true;
        }
        return false;
    }

    /// <summary>Makes <paramref name="target"/> hold <paramref name="desired"/> in order, moving as few items as possible.</summary>
    internal static void Sync(ObservableCollection<FileNode> target, IReadOnlyList<FileNode> desired)
    {
        var keep = new HashSet<FileNode>(desired);
        for (var i = target.Count - 1; i >= 0; i--)
            if (!keep.Contains(target[i]))
                target.RemoveAt(i);

        for (var i = 0; i < desired.Count; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], desired[i]))
                continue;
            var at = target.IndexOf(desired[i]);
            if (at >= 0)
                target.Move(at, i);
            else
                target.Insert(i, desired[i]);
        }
    }

    /// <summary>Folders first, then files, each in case-insensitive order. Empty when the folder cannot be read.</summary>
    private static List<(string Path, bool IsDirectory)> ReadEntries(string folder)
    {
        var dirs = new List<string>();
        var files = new List<string>();
        try
        {
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", ListOptions))
            {
                if (entry is DirectoryInfo)
                {
                    if (!entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        dirs.Add(entry.FullName);
                }
                else
                {
                    files.Add(entry.FullName);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }

        static string NameOf(string p) => Path.GetFileName(p);
        return dirs.OrderBy(NameOf, StringComparer.OrdinalIgnoreCase).Select(d => (d, true))
            .Concat(files.OrderBy(NameOf, StringComparer.OrdinalIgnoreCase).Select(f => (f, false)))
            .ToList();
    }

    private static FileNode CreateChild(string path, bool isDirectory, FileNode parent)
    {
        var node = new FileNode(path, isDirectory, parent) { IsNoise = isDirectory && Noise.Contains(Path.GetFileName(path)) };
        if (isDirectory)
        {
            AddPlaceholder(node);
            Track(node);
        }
        return node;
    }

    private static void AddPlaceholder(FileNode folder) =>
        folder.Children.Add(new FileNode(Path.Combine(folder.FullPath, "…"), isDirectory: false, folder) { IsPlaceholder = true });

    /// <summary>Expanding an unread folder (in the view or from code) reads it.</summary>
    private static void Track(FileNode folder) => folder.PropertyChanged += OnFolderPropertyChanged;

    private static void OnFolderPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileNode.IsExpanded) && sender is FileNode { IsExpanded: true } folder)
            _ = LoadChildrenAsync(folder); // never throws: unreadable folders just come back empty
    }
}
