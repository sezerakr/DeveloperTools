using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DeveloperTools.Models;

/// <summary>A folder or file in an explorer tree (Markdown page, Files page).</summary>
public partial class FileNode : ObservableObject
{
    public FileNode(string fullPath, bool isDirectory, FileNode? parent = null)
    {
        FullPath = fullPath;
        IsDirectory = isDirectory;
        Parent = parent;
        var name = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        Name = string.IsNullOrEmpty(name) ? fullPath : name;
    }

    public string Name { get; }
    public string FullPath { get; }
    public bool IsDirectory { get; }
    public bool IsFile => !IsDirectory;
    public FileNode? Parent { get; }
    public bool IsRoot => Parent is null;
    public bool IsMissing { get; set; }

    /// <summary>A build or dependency folder (node_modules, bin, …): shown dimmed, never expanded automatically.</summary>
    public bool IsNoise { get; init; }

    /// <summary>Stand-in child of a folder whose contents were not read yet (gives the folder its expander).</summary>
    public bool IsPlaceholder { get; init; }

    /// <summary>The folder's real children were read (lazy trees only).</summary>
    public bool ChildrenLoaded { get; set; }

    public ObservableCollection<FileNode> Children { get; } = new();

    [ObservableProperty]
    private bool _isExpanded;

    public string DirectoryPath => IsDirectory ? FullPath : Path.GetDirectoryName(FullPath)!;
}
