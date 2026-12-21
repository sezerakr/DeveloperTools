using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using AvaloniaEdit.Document;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeveloperTools.Localization;
using DeveloperTools.Models;
using DeveloperTools.Services;
using DeveloperTools.Tools;

namespace DeveloperTools.ViewModels;

/// <summary>
/// The Files page: an explorer over the user's folders (read lazily) and one open file of any kind. Text is
/// decoded with <see cref="TextFileCodec"/> and saved back with the same encoding, BOM and line endings, so
/// only edited characters change on disk. Every edit (editor or preview) goes through <see cref="Document"/>.
/// </summary>
/// <remarks>
/// File reads run on background threads, but <see cref="Document"/> is only touched after awaiting on the
/// caller's context (the UI thread in the app), because AvaloniaEdit's document belongs to the thread that made it.
/// </remarks>
public partial class FilesPageViewModel : PageViewModel
{
    private static readonly string ScratchFolder = Path.Combine(Path.GetTempPath(), "developertools-files");

    private readonly SettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly FileWatch? _watch;

    /// <summary>
    /// Files opened through the file picker that have no local path (browser). Their bytes live in a scratch
    /// folder (the browser's in-memory file system) and are written back through the handle on save.
    /// </summary>
    private readonly Dictionary<string, IStorageFile> _handles = new(StringComparer.Ordinal);

    private string _folderSignature = "";
    private string[] _watchedRoots = [];
    private bool _suppressDirty;
    private bool _suppressSelection;
    private bool _shownOnce;

    /// <summary>The notice that belongs to the open file itself (binary, read-only), restored when an outside-change notice goes away.</summary>
    private string? _fileNotice;

    /// <summary>Length and SHA-256 of the bytes this page last read from, or wrote to, the open file: our own saves echo back as change events.</summary>
    private string? _diskSignature;

    /// <summary>The "deleted or moved" notice is showing, so a file coming back unchanged can clear it.</summary>
    private bool _deletedNoticeShown;

    public FilesPageViewModel(SettingsService settings, IDialogService dialogs, ExternalFormatters? external = null)
    {
        _settings = settings;
        _dialogs = dialogs;
        _external = external;
        InitFormat();

        Document.TextChanged += (_, _) =>
        {
            if (!_suppressDirty)
                IsDirty = true;
        };

        _settings.Changed += async (_, _) =>
        {
            OnPropertyChanged(nameof(EditorFontSize));
            OnPropertyChanged(nameof(WordWrap));
            OnFormatSettingsChanged();
            if (FolderSignature() != _folderSignature)
                await RefreshAsync();
        };

        // Changes made outside the app: refresh loaded folders, reload (or flag) the open file. The watcher
        // needs the UI dispatcher, so it is left out where there is no application (unit tests).
        if (FileWatch.Supported && Avalonia.Application.Current is not null)
        {
            _watch = new FileWatch(
                () => _ = RefreshAsync(),
                () => _ = OnFileChangedOnDisk(),
                path => !FileTree.IsInsideNoise(path, _watchedRoots));
            PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(CurrentFilePath))
                    _watch.WatchFile(CurrentFilePath);
            };
        }
    }

    public override string Title => Loc.T("Files");
    public override string Subtitle => Loc.T("Open, view and edit any developer file");

    public override void OnShown()
    {
        if (_shownOnce)
            return;
        _shownOnce = true;
        _ = RefreshAsync();
    }

    /// <summary>Raised after a file was loaded, reloaded or closed, so the view can reset colours and previews.</summary>
    public event EventHandler? DocumentLoaded;

    /// <summary>Test hook: the legacy code page used when a file is not valid UTF-8 (default: the system's).</summary>
    internal int? LegacyCodePageForTests { get; set; }

    public ObservableCollection<FileNode> Roots { get; } = new();
    public TextDocument Document { get; } = new();
    public int EditorFontSize => _settings.Current.EditorFontSize;
    public bool WordWrap => _settings.Current.WordWrap;

    [ObservableProperty]
    private FileNode? _selectedNode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDocument), nameof(HasNoDocument), nameof(CurrentFileName), nameof(CurrentFileDirectory))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(SaveAsCommand))]
    private string? _currentFilePath;

    [ObservableProperty]
    private FileKind _kind;

    /// <summary>CodeHighlighter alias for the editor colours (null: plain text or Markdown).</summary>
    [ObservableProperty]
    private string? _language;

    /// <summary>Encoding, BOM and line ending of the open text file (null for images and binary files).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(SaveAsCommand))]
    private TextFormat? _format;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _isDirty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(SaveAsCommand))]
    private bool _isReadOnly;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreviewMode), nameof(IsEditMode), nameof(IsSplitMode))]
    private ViewMode _viewMode = ViewMode.Split;

    /// <summary>The open file's kind has a preview (Markdown, JSON, CSV, image).</summary>
    [ObservableProperty]
    private bool _hasPreview;

    /// <summary>The file is above 2 MB, so the preview stays off until <see cref="ShowPreviewAnywayCommand"/>.</summary>
    [ObservableProperty]
    private bool _previewSuppressed;

    /// <summary>A message about the open file (binary, read-only, too large, changed outside the app).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string? _notice;

    /// <summary>The last save was refused because the file's encoding cannot store a character: offer "Save as UTF-8".</summary>
    [ObservableProperty]
    private bool _canSaveAsUtf8;

    /// <summary>The file changed on disk while there are unsaved edits: offer Reload / Keep mine.</summary>
    [ObservableProperty]
    private bool _hasConflict;

    [ObservableProperty]
    private byte[]? _imageBytes;

    /// <summary>"JSON · UTF-8 · CRLF".</summary>
    [ObservableProperty]
    private string _statusText = "";

    /// <summary>The explorer pane is shown (never in the browser, which has no folders).</summary>
    [ObservableProperty]
    private bool _isExplorerVisible = !AppServices.IsBrowser;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private bool _isLoading;

    public bool HasNotice => Notice is not null;
    public bool HasDocument => CurrentFilePath is not null;
    public bool HasNoDocument => CurrentFilePath is null;
    public string? CurrentFileName => Path.GetFileName(CurrentFilePath);
    public string? CurrentFileDirectory => CurrentFilePath is null ? null : Path.GetDirectoryName(CurrentFilePath);

    public bool HasFolders => _settings.Current.FileFolders.Count > 0;
    public bool ShowFolderHint => !HasFolders && !AppServices.IsBrowser;
    public bool ShowBrowserHint => AppServices.IsBrowser && !HasDocument;

    /// <summary>Folders need a real file system (desktop only).</summary>
    public bool CanAddFolders => !AppServices.IsBrowser;

    public bool IsPreviewMode
    {
        get => ViewMode == ViewMode.Preview;
        set { if (value) ViewMode = ViewMode.Preview; }
    }

    public bool IsEditMode
    {
        get => ViewMode == ViewMode.Edit;
        set { if (value) ViewMode = ViewMode.Edit; }
    }

    public bool IsSplitMode
    {
        get => ViewMode == ViewMode.Split;
        set { if (value) ViewMode = ViewMode.Split; }
    }

    partial void OnSelectedNodeChanged(FileNode? value)
    {
        if (_suppressSelection || value is not { IsFile: true, IsPlaceholder: false })
            return;
        if (string.Equals(value.FullPath, CurrentFilePath, StringComparison.OrdinalIgnoreCase))
            return;
        _ = OpenFromSelectionAsync(value.FullPath);
    }

    private async Task OpenFromSelectionAsync(string path)
    {
        try
        {
            await OpenFileAsync(path);
        }
        catch (Exception e)
        {
            // Never let a failure here disappear silently (fire-and-forget call).
            StatusMessage = Loc.F("Could not open {0}: {1}", Path.GetFileName(path), e.Message);
            System.Diagnostics.Trace.WriteLine(e);
        }
    }

    // ---------------------------------------------------------------- folders

    [RelayCommand]
    private async Task AddFolder()
    {
        var picked = await _dialogs.PickFolderAsync(Loc.T("Add folder"));
        if (picked is not null)
            await AddFolderAsync(picked);
    }

    public async Task AddFolderAsync(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (_settings.Current.FileFolders.Any(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase)))
        {
            StatusMessage = Loc.F("{0} is already in the explorer.", Path.GetFileName(path));
            return;
        }
        if (!Directory.Exists(path))
        {
            StatusMessage = Loc.F("Folder not found: {0}", path);
            return;
        }

        _settings.Current.FileFolders.Add(path);
        SaveFolders();
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task RemoveFolder(FileNode? root)
    {
        if (root is not null)
            await RemoveFolderAsync(root);
    }

    /// <summary>
    /// Removes a top folder from the explorer (nothing is deleted on disk). When the open file is inside it,
    /// unsaved edits are offered for saving first; Cancel keeps everything as it was.
    /// </summary>
    public async Task<bool> RemoveFolderAsync(FileNode root)
    {
        if (CurrentFilePath is { } open && IsUnder(open, root.FullPath))
        {
            if (!await ConfirmLeaveAsync())
                return false;
            CloseDocument();
        }

        _settings.Current.FileFolders.RemoveAll(f => string.Equals(f, root.FullPath, StringComparison.OrdinalIgnoreCase));
        ForgetTrust(root.FullPath);
        SaveFolders();
        await RefreshAsync();
        return true;
    }

    /// <summary>Saves the folder list; this page refreshes itself, so the settings event must not start a second refresh.</summary>
    private void SaveFolders()
    {
        _folderSignature = FolderSignature();
        _settings.Save();
    }

    /// <summary>
    /// Brings the tree in line with the folder list and the disk. Known folders keep their nodes (expansion,
    /// selection); only folders whose children were already read are read again. New folders open expanded.
    /// </summary>
    public async Task RefreshAsync()
    {
        _folderSignature = FolderSignature();
        OnPropertyChanged(nameof(HasFolders));
        OnPropertyChanged(nameof(ShowFolderHint));

        var folders = _settings.Current.FileFolders.ToList();
        _watchedRoots = folders.ToArray();
        IsLoading = true;
        try
        {
            var present = await Task.Run(() => folders.Select(Directory.Exists).ToArray());
            var roots = new List<FileNode>();
            for (var i = 0; i < folders.Count; i++)
            {
                var old = Roots.FirstOrDefault(r => string.Equals(r.FullPath, folders[i], StringComparison.OrdinalIgnoreCase));
                if (old is not null && old.IsMissing != present[i])
                {
                    await FileTree.RefreshAsync(old);
                    roots.Add(old);
                    continue;
                }

                var root = FileTree.CreateRoot(folders[i]);
                await FileTree.LoadChildrenAsync(root);
                root.IsExpanded = !root.IsMissing;
                roots.Add(root);
            }

            _suppressSelection = true;
            FileTree.Sync(Roots, roots);
            SelectedNode = CurrentFilePath is null ? null : FindNode(CurrentFilePath);
            _suppressSelection = false;
        }
        finally
        {
            IsLoading = false;
        }

        _watch?.WatchFolders(folders);
    }

    [RelayCommand]
    private Task Refresh() => RefreshAsync();

    [RelayCommand]
    public void CollapseAll()
    {
        foreach (var node in MarkdownTree.Flatten(Roots))
            if (node.IsDirectory)
                node.IsExpanded = false;
    }

    [RelayCommand]
    private void ToggleExplorer() => IsExplorerVisible = !IsExplorerVisible && !AppServices.IsBrowser;

    // ---------------------------------------------------------------- opening

    /// <summary>
    /// Opens a file: refuses files above 20 MB, asks about unsaved edits, then shows text, an image, or a
    /// "binary file" notice. Returns false when nothing was opened (too large, cancelled, unreadable).
    /// </summary>
    public async Task<bool> OpenFileAsync(string path)
    {
        long size;
        try
        {
            size = await Task.Run(() => new FileInfo(path).Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusMessage = Loc.F("Could not open {0}: {1}", Path.GetFileName(path), e.Message);
            RestoreSelection();
            return false;
        }

        if (size > TextFileCodec.MaxBytes)
        {
            Notice = TooLarge(Path.GetFileName(path), size);
            RestoreSelection();
            return false;
        }

        if (!await ConfirmLeaveAsync())
        {
            RestoreSelection();
            return false;
        }

        LoadedFile file;
        try
        {
            file = await ReadAsync(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusMessage = Loc.F("Could not open {0}: {1}", Path.GetFileName(path), e.Message);
            RestoreSelection();
            return false;
        }

        Show(file, keepUndo: false);
        StatusMessage = null;

        if (await LocateAsync(path) is { } node)
        {
            for (var p = node.Parent; p is not null; p = p.Parent)
                p.IsExpanded = true;
            _suppressSelection = true;
            SelectedNode = node;
            _suppressSelection = false;
        }
        return true;
    }

    [RelayCommand]
    private async Task OpenExternal()
    {
        if (!await ConfirmLeaveAsync())
            return;
        var file = await _dialogs.OpenFileAsync(Loc.T("Open file"), Loc.T("All files"), "*.*");
        if (file is null)
            return;

        if (file.TryGetLocalPath() is { } local)
        {
            IsDirty = false; // already confirmed above
            await OpenFileAsync(local);
            return;
        }

        try
        {
            if (await StorageFiles.SizeAsync(file) is { } size && size > TextFileCodec.MaxBytes)
            {
                Notice = TooLarge(file.Name, size);
                return;
            }
            Directory.CreateDirectory(ScratchFolder);
            var path = Path.Combine(ScratchFolder, file.Name);
            await File.WriteAllBytesAsync(path, await StorageFiles.ReadBytesAsync(file));
            _handles[path] = file;
            IsDirty = false;
            await OpenFileAsync(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            StatusMessage = Loc.F("Could not open {0}: {1}", file.Name, e.Message);
        }
    }

    /// <summary>Asks to save pending changes. Returns false when the user cancels.</summary>
    public async Task<bool> ConfirmLeaveAsync()
    {
        if (!IsDirty || CurrentFileName is null)
            return true;

        return await _dialogs.ConfirmUnsavedAsync(CurrentFileName) switch
        {
            UnsavedChoice.Save => await SaveAsync(),
            UnsavedChoice.Discard => true,
            _ => false
        };
    }

    // ---------------------------------------------------------------- editing and saving

    /// <summary>Applies one edit from a preview (one undo step); ignored when the file is read-only or the span is out of range.</summary>
    public void ApplyEdit(TextEdit edit)
    {
        if (CurrentFilePath is null || IsReadOnly)
            return;
        if (edit.Offset < 0 || edit.Length < 0 || edit.Offset + edit.Length > Document.TextLength)
            return;
        Document.Replace(edit.Offset, edit.Length, edit.Text); // TextChanged marks the file dirty
    }

    private bool CanSave() => HasDocument && IsDirty && !IsReadOnly;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task Save() => SaveAsync();

    /// <summary>Writes the text back with the file's own encoding, BOM and line endings. Refuses read-only files.</summary>
    public async Task<bool> SaveAsync()
    {
        if (CurrentFilePath is not { } path || Format is not { } format || IsReadOnly)
            return false;
        if (!TextFileCodec.TryEncode(Document.Text, format, out var bytes, out var unencodable))
        {
            ShowCannotEncode(format, unencodable!);
            return false;
        }
        try
        {
            await File.WriteAllBytesAsync(path, bytes);
            if (_handles.TryGetValue(path, out var handle))
                await StorageFiles.WriteBytesAsync(handle, bytes); // browser: back to the picked file
            else if (AppServices.IsBrowser)
            {
                // Not linked to a file on the computer yet: ask where to save it.
                IsDirty = false;
                await SaveAs();
                return !IsDirty;
            }
            _diskSignature = SignatureOf(bytes);
            IsDirty = false;
            ClearOutsideNotice();
            StatusMessage = Loc.F("Saved {0}", DateTime.Now.ToString("HH:mm:ss"));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            StatusMessage = Loc.F("Save failed: {0}", e.Message);
            return false;
        }
    }

    /// <summary>Nothing is written: the file's encoding would replace a character with something else.</summary>
    private void ShowCannotEncode(TextFormat format, Unencodable failure) =>
        ShowActionNotice(Loc.F("This file's encoding ({0}) can't store “{1}” (line {2}). Nothing was saved.",
            TextFileCodec.Describe(format), failure.Character, failure.Line), saveAsUtf8: true);

    /// <summary>Switches the open file to UTF-8 (no BOM) and saves it, so characters its old encoding cannot store are kept.</summary>
    [RelayCommand]
    private async Task SaveAsUtf8()
    {
        if (CurrentFilePath is null || Format is not { } old || IsReadOnly)
            return;
        var was = TextFileCodec.Describe(old);
        Format = TextFileCodec.AsUtf8(old);
        StatusText = StatusFor(Format);
        CanSaveAsUtf8 = false;
        if (await SaveAsync())
            StatusMessage = Loc.F("Saved as UTF-8: the file's encoding changed from {0}.", was);
        else
        {
            Format = old; // nothing was written: the file is still in its old encoding
            StatusText = StatusFor(old);
        }
    }

    private string StatusFor(TextFormat format) =>
        $"{KindName()} · {TextFileCodec.Describe(format)} · {(format.LineEnding == "\r\n" ? "CRLF" : "LF")}";

    private bool CanSaveAs() => HasDocument && Format is not null && !IsReadOnly;

    [RelayCommand(CanExecute = nameof(CanSaveAs))]
    private async Task SaveAs()
    {
        if (CurrentFilePath is not { } path || Format is not { } format || IsReadOnly)
            return;
        if (!TextFileCodec.TryEncode(Document.Text, format, out _, out var unencodable))
        {
            ShowCannotEncode(format, unencodable!);
            return;
        }
        var extension = Path.GetExtension(path).TrimStart('.');
        var file = await _dialogs.SaveFileAsync(Loc.T("Save file as"), CurrentFileName ?? "untitled.txt",
            extension.Length > 0 ? extension : "txt", KindName());
        if (file is null)
            return;
        try
        {
            var bytes = TextFileCodec.Encode(Document.Text, format); // checked above
            await StorageFiles.WriteBytesAsync(file, bytes);
            if (file.TryGetLocalPath() is { } local)
            {
                IsDirty = false;
                await RefreshAsync();
                await OpenFileAsync(local);
            }
            else
            {
                _handles[path] = file;
                await File.WriteAllBytesAsync(path, bytes);
                _diskSignature = SignatureOf(bytes);
                IsDirty = false;
            }
            StatusMessage = Loc.F("Saved {0}", file.Name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            StatusMessage = Loc.F("Save failed: {0}", e.Message);
        }
    }

    [RelayCommand]
    private void ShowPreviewAnyway() => PreviewSuppressed = false;

    /// <summary>
    /// A link clicked in the Markdown preview: web links open in the browser, relative links open the file here
    /// (any kind) or show a folder in the file manager. In-page anchors (#…) are handled by the preview.
    /// </summary>
    public async Task FollowLinkAsync(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https" or "mailto")
        {
            await _dialogs.OpenUrlAsync(url);
            return;
        }

        var target = url.Split('#', '?')[0];
        if (CurrentFileDirectory is not { } folder || target.Length == 0)
            return;
        string path;
        try
        {
            path = Path.GetFullPath(Path.Combine(folder, Uri.UnescapeDataString(target)));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or UriFormatException)
        {
            StatusMessage = Loc.T("This link can't be opened"); // e.g. [x](a%00b): not a path at all
            return;
        }

        if (File.Exists(path))
            await OpenFileAsync(path);
        else if (Directory.Exists(path) && !AppServices.IsBrowser)
            _dialogs.RevealInExplorer(path);
        else
            StatusMessage = Loc.F("Link target not found: {0}", target);
    }

    /// <summary>The link handler of the preview is async void, so a failure while following a link is reported here.</summary>
    public void ReportLinkFailure(Exception e)
    {
        StatusMessage = Loc.F("Could not open the link: {0}", e.Message);
        System.Diagnostics.Trace.WriteLine(e);
    }

    // ---------------------------------------------------------------- outside changes

    /// <summary>
    /// The open file changed on disk: reload it when there are no unsaved edits (Ctrl+Z brings back the
    /// previous text), otherwise offer Reload / Keep mine. Our own saves are ignored because nothing differs.
    /// </summary>
    public async Task OnFileChangedOnDisk()
    {
        if (CurrentFilePath is not { } path)
            return;
        if (!File.Exists(path))
        {
            HasConflict = false;
            _deletedNoticeShown = true;
            Notice = Loc.T("This file was deleted or moved outside the app. Save to write it back.");
            return;
        }

        LoadedFile file;
        try
        {
            if (new FileInfo(path).Length > TextFileCodec.MaxBytes)
                return; // grew past the limit: keep what is shown; saving would write it back
            file = await ReadAsync(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return; // still being written; the next change event tries again
        }

        if (path != CurrentFilePath)
            return;
        if (file.Signature == _diskSignature || ShowsSameContent(file))
        {
            // Nothing differs from what this page last read or wrote (typically our own save echoing back). A prompt
            // about an outside change that has since been undone goes away; anything else is left alone.
            if (HasConflict || _deletedNoticeShown)
                ClearOutsideNotice();
            return;
        }

        if (!IsDirty)
        {
            Show(file, keepUndo: true);
            StatusMessage = Loc.T("Reloaded: the file was changed outside the app.");
            return;
        }

        ResetActionNotice(); // its buttons would sit next to the Reload / Keep mine prompt
        HasConflict = true;
        Notice = Loc.T("This file was changed outside the app, and you have unsaved edits here.");
    }

    [RelayCommand]
    private async Task ReloadFromDisk()
    {
        if (CurrentFilePath is not { } path || !File.Exists(path))
            return;
        try
        {
            Show(await ReadAsync(path), keepUndo: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusMessage = Loc.F("Could not open {0}: {1}", Path.GetFileName(path), e.Message);
        }
    }

    /// <summary>Keep the edits made here; the next save overwrites the outside version.</summary>
    [RelayCommand]
    private void KeepMine() => ClearOutsideNotice();

    private void ClearOutsideNotice()
    {
        HasConflict = false;
        _deletedNoticeShown = false;
        ResetActionNotice();
        Notice = _fileNotice;
    }

    /// <summary>
    /// A message about something the user just did (format, save). It never replaces a pending Reload / Keep mine
    /// prompt: while <see cref="HasConflict"/> is set the message goes to the status bar instead.
    /// </summary>
    private void ShowActionNotice(string message, int? line = null, int? column = null, bool saveAsUtf8 = false)
    {
        if (HasConflict)
        {
            StatusMessage = message;
            return;
        }
        Notice = message;
        NoticeLine = line;
        NoticeColumn = column;
        CanUseBuiltInInstead = false;
        CanSaveAsUtf8 = saveAsUtf8;
        _formatNoticeShown = true;
    }

    /// <summary>Forgets an action message and the buttons that belong to it (go to line, built-in formatter, save as UTF-8).</summary>
    private void ResetActionNotice()
    {
        _formatNoticeShown = false;
        NoticeLine = NoticeColumn = null;
        CanUseBuiltInInstead = false;
        CanSaveAsUtf8 = false;
    }

    private bool ShowsSameContent(LoadedFile file) => file.Text is { } decoded
        ? Format is not null && decoded.Format.HasBom == Format.HasBom
            && decoded.Format.Encoding.CodePage == Format.Encoding.CodePage && decoded.Text == Document.Text
        : file.Image is { } image && ImageBytes is { } shown && image.AsSpan().SequenceEqual(shown);

    // ---------------------------------------------------------------- file operations

    [RelayCommand]
    private async Task NewFile(FileNode? node)
    {
        if (AppServices.IsBrowser)
            Directory.CreateDirectory(ScratchFolder);
        var folder = node is { IsPlaceholder: false } ? node.DirectoryPath
            : SelectedNode is { IsPlaceholder: false } selected ? selected.DirectoryPath
            : CurrentFileDirectory
              ?? Roots.FirstOrDefault(r => !r.IsMissing)?.FullPath
              ?? (AppServices.IsBrowser ? ScratchFolder : null);
        if (folder is null || !Directory.Exists(folder))
        {
            StatusMessage = Loc.T("Add a folder to the explorer first.");
            return;
        }

        if (!await ConfirmLeaveAsync())
            return;

        var name = await _dialogs.PromptAsync(
            Loc.T("New file"),
            AppServices.IsBrowser ? Loc.T("Use Save to store it on your computer.") : Loc.F("Create in {0}", folder),
            "untitled.txt",
            Loc.T("Create"),
            input => ValidateName(folder, null, input));
        if (name is null)
            return;

        var path = Path.Combine(folder, name.Trim());
        try
        {
            await using (new FileStream(path, FileMode.CreateNew, FileAccess.Write)) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusMessage = Loc.F("Could not create file: {0}", e.Message);
            return;
        }

        IsDirty = false; // already confirmed above
        await RefreshAsync();
        await OpenFileAsync(path);
    }

    [RelayCommand]
    private Task Rename(FileNode? node) =>
        node is { IsFile: true, IsPlaceholder: false } ? RenameFileAsync(node.FullPath) : Task.CompletedTask;

    /// <summary>Renames a file; pending edits are saved first and a renamed open file stays open.</summary>
    public async Task RenameFileAsync(string path)
    {
        if (!File.Exists(path))
            return;
        var folder = Path.GetDirectoryName(path)!;
        var oldName = Path.GetFileName(path);

        var name = await _dialogs.PromptAsync(
            Loc.T("Rename file"),
            Loc.T("Enter a new name for the file."),
            oldName,
            Loc.T("Rename"),
            input => ValidateName(folder, oldName, input));
        name = name?.Trim();
        if (name is null || name == oldName)
            return;

        var isCurrent = string.Equals(CurrentFilePath, path, StringComparison.OrdinalIgnoreCase);
        if (isCurrent && IsDirty && !await SaveAsync())
            return;

        var target = Path.Combine(folder, name);
        try
        {
            File.Move(path, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            StatusMessage = Loc.F("Rename failed: {0}", e.Message);
            return;
        }

        await RefreshAsync();
        if (isCurrent)
            await OpenFileAsync(target); // the kind, colours and preview may change with the extension
        StatusMessage = Loc.F("Renamed to {0}", name);
    }

    [RelayCommand]
    private Task Delete(FileNode? node)
    {
        var path = node is { IsFile: true, IsPlaceholder: false } ? node.FullPath : node is null ? CurrentFilePath : null;
        return path is null ? Task.CompletedTask : DeleteFileAsync(path);
    }

    /// <summary>Deletes a file (Recycle Bin on Windows) after confirmation.</summary>
    public async Task DeleteFileAsync(string path)
    {
        var recycle = OperatingSystem.IsWindows();
        var ok = await _dialogs.ConfirmAsync(
            Loc.T("Delete file"),
            recycle
                ? Loc.F("Move \"{0}\" to the Recycle Bin?", Path.GetFileName(path))
                : Loc.F("Permanently delete \"{0}\"? This cannot be undone.", Path.GetFileName(path)),
            Loc.T("Delete"),
            danger: true);
        if (!ok)
            return;

        try
        {
            if (recycle)
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else
                File.Delete(path);
        }
        catch (Exception e)
        {
            StatusMessage = Loc.F("Delete failed: {0}", e.Message);
            return;
        }

        if (string.Equals(CurrentFilePath, path, StringComparison.OrdinalIgnoreCase))
            CloseDocument();
        await RefreshAsync();
        StatusMessage = Loc.F("Deleted {0}", Path.GetFileName(path));
    }

    /// <summary>Shows a file or folder (default: the open file) in the system file manager.</summary>
    [RelayCommand]
    private void Reveal(FileNode? node)
    {
        if ((node is { IsPlaceholder: false } ? node.FullPath : CurrentFilePath) is { } path)
            _dialogs.RevealInExplorer(path);
    }

    private static string? ValidateName(string folder, string? oldName, string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return Loc.T("Enter a file name.");
        if (input.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || input.Trim('.', ' ').Length == 0)
            return Loc.T("The name contains characters that are not allowed in file names.");
        var sameFile = string.Equals(input, oldName, StringComparison.OrdinalIgnoreCase); // case-only rename is fine
        var target = Path.Combine(folder, input.Trim());
        if (!sameFile && (File.Exists(target) || Directory.Exists(target)))
            return Loc.T("A file or folder with this name already exists here.");
        return null;
    }

    // ---------------------------------------------------------------- loading helpers

    /// <summary>What was read from disk: an image, a binary file, or decoded text.</summary>
    private sealed record LoadedFile(string Path, long Size, FileKind Kind, byte[]? Image, DecodedText? Text, string Signature);

    private static string SignatureOf(byte[] bytes) =>
        bytes.Length + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));

    /// <summary>Reads and decodes on a background thread; the caller's context resumes afterwards.</summary>
    private Task<LoadedFile> ReadAsync(string path)
    {
        var codePage = LegacyCodePageForTests;
        return Task.Run(() =>
        {
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var memory = new MemoryStream())
            {
                stream.CopyTo(memory);
                bytes = memory.ToArray();
            }

            var signature = SignatureOf(bytes);
            var kind = FileKinds.KindOf(path);
            if (kind == FileKind.Image)
                return new LoadedFile(path, bytes.Length, kind, bytes, null, signature);
            if (TextFileCodec.LooksBinary(bytes))
                return new LoadedFile(path, bytes.Length, kind, null, null, signature);
            return new LoadedFile(path, bytes.Length, kind, null, TextFileCodec.Decode(bytes, codePage), signature);
        });
    }

    /// <summary>Shows a loaded file. <paramref name="keepUndo"/>: replace the text as one undo step (reload).</summary>
    private void Show(LoadedFile file, bool keepUndo)
    {
        var text = file.Text?.Text ?? "";
        _suppressDirty = true;
        if (keepUndo)
        {
            Document.Replace(0, Document.TextLength, text);
        }
        else
        {
            Document.Text = text;
            Document.UndoStack.ClearAll();
        }
        _suppressDirty = false;
        _diskSignature = file.Signature;

        var isBinary = file.Kind != FileKind.Image && file.Text is null;
        CurrentFilePath = file.Path;
        Kind = file.Kind;
        Language = file.Text is null ? null : FileKinds.LanguageOf(file.Path);
        Format = file.Text?.Format;
        ImageBytes = file.Image;
        IsReadOnly = file.Text is null || file.Text.Format.ReadOnly;
        HasPreview = !isBinary && FileKinds.HasPreview(file.Kind);
        PreviewSuppressed = HasPreview && file.Kind != FileKind.Image && file.Size > TextFileCodec.PreviewMaxBytes;
        IsDirty = false;

        _fileNotice = isBinary
            ? Loc.F("This is a binary file ({0}), so it can't be shown as text.", FormatSize(file.Size))
            : file.Text is { Format.ReadOnly: true }
                ? Loc.T("Opened read-only: the file's encoding could not be read exactly, so saving could damage it.")
                : null;
        ClearOutsideNotice();

        StatusText = file.Text is { } decoded
            ? StatusFor(decoded.Format)
            : $"{(isBinary ? Loc.T("Binary file") : KindName())} · {FormatSize(file.Size)}";

        OnPropertyChanged(nameof(ShowBrowserHint));
        DocumentLoaded?.Invoke(this, EventArgs.Empty);
    }

    private void CloseDocument()
    {
        _suppressDirty = true;
        Document.Text = "";
        Document.UndoStack.ClearAll();
        _suppressDirty = false;

        CurrentFilePath = null;
        Kind = FileKind.Text;
        Language = null;
        Format = null;
        ImageBytes = null;
        IsReadOnly = false;
        HasPreview = false;
        PreviewSuppressed = false;
        IsDirty = false;
        _fileNotice = null;
        _diskSignature = null;
        ClearOutsideNotice();
        StatusText = "";

        OnPropertyChanged(nameof(ShowBrowserHint));
        DocumentLoaded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Finds the file's node, reading the folders on the way (they are loaded lazily).</summary>
    private async Task<FileNode?> LocateAsync(string path)
    {
        var node = Roots.FirstOrDefault(r => !r.IsMissing && IsUnder(path, r.FullPath));
        if (node is null)
            return null;

        var parts = Path.GetRelativePath(node.FullPath, path)
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            await FileTree.LoadChildrenAsync(node);
            node = node.Children.FirstOrDefault(c => !c.IsPlaceholder && string.Equals(c.Name, part, StringComparison.OrdinalIgnoreCase));
            if (node is null)
                return null;
        }
        return node;
    }

    private FileNode? FindNode(string path) =>
        MarkdownTree.Flatten(Roots).FirstOrDefault(n => !n.IsPlaceholder && string.Equals(n.FullPath, path, StringComparison.OrdinalIgnoreCase));

    private void RestoreSelection()
    {
        _suppressSelection = true;
        SelectedNode = CurrentFilePath is null ? null : FindNode(CurrentFilePath);
        _suppressSelection = false;
    }

    private static bool IsUnder(string path, string folder) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private string FolderSignature() => string.Join("|", _settings.Current.FileFolders);

    /// <summary>Name of the open file's type for the status bar ("JSON", "SQL", "Plain text").</summary>
    private string KindName() => Kind switch
    {
        FileKind.Json => "JSON",
        FileKind.Csv => string.Equals(Path.GetExtension(CurrentFilePath), ".tsv", StringComparison.OrdinalIgnoreCase) ? "TSV" : "CSV",
        FileKind.Markdown => "Markdown",
        FileKind.Image => Loc.T("Image"),
        _ => Language switch
        {
            null => Loc.T("Plain text"),
            { Length: <= 4 } abbreviation => abbreviation.ToUpperInvariant(),
            var name => char.ToUpperInvariant(name[0]) + name[1..]
        }
    };

    private static string TooLarge(string name, long size) =>
        Loc.F("{0} is too large to open ({1}). Files up to 20 MB can be opened.", name, FormatSize(size));

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / 1024.0 / 1024.0:0.#} MB"
    };
}
