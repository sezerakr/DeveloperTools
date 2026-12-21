using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeveloperTools.Localization;
using DeveloperTools.Services;
using DeveloperTools.Tools;
using DeveloperTools.Tools.Formatting;

namespace DeveloperTools.ViewModels;

/// <summary>Format document: which formatter runs, folder trust for external tools, and applying the result.</summary>
public partial class FilesPageViewModel
{
    private const int BrowserMaxFormatLength = 1_000_000;

    private readonly ExternalFormatters? _external;

    /// <summary>Counts every change to <see cref="Document"/>; a result that arrives after a change is stale.</summary>
    private int _documentChanges;
    private int _refreshId;
    private bool _formatting;
    private bool _formatNoticeShown;

    /// <summary>"Prettier", "built-in", or null when nothing can format the open file.</summary>
    [ObservableProperty]
    private string? _formatterName;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FormatDocumentCommand))]
    private bool _canFormat;

    [ObservableProperty]
    private int? _noticeLine;

    [ObservableProperty]
    private int? _noticeColumn;

    /// <summary>The external tool failed and a built-in formatter exists for this file.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FormatWithBuiltInCommand))]
    private bool _canUseBuiltInInstead;

    /// <summary>Raised by <see cref="GoToNoticeLineCommand"/>: the 1-based line and column of the formatting error.</summary>
    public event EventHandler<(int Line, int Column)>? GoToLineRequested;

    /// <summary>"detect", "2", "4" or "tab".</summary>
    public string FormatIndent
    {
        get => _settings.Current.FormatIndent;
        set
        {
            if (_settings.Current.FormatIndent == value)
                return;
            _settings.Current.FormatIndent = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public bool UseExternalFormatters
    {
        get => _settings.Current.UseExternalFormatters;
        set
        {
            if (_settings.Current.UseExternalFormatters == value)
                return;
            _settings.Current.UseExternalFormatters = value;
            _settings.Save();
            OnPropertyChanged();
            _ = RefreshFormatterAsync();
        }
    }

    public bool IsIndentDetect { get => FormatIndent == "detect"; set { if (value) FormatIndent = "detect"; } }
    public bool IsIndent2 { get => FormatIndent == "2"; set { if (value) FormatIndent = "2"; } }
    public bool IsIndent4 { get => FormatIndent == "4"; set { if (value) FormatIndent = "4"; } }
    public bool IsIndentTab { get => FormatIndent == "tab"; set { if (value) FormatIndent = "tab"; } }

    /// <summary>The Format menu shows for open text files (not for images or binary files).</summary>
    public bool ShowFormatMenu => CurrentFilePath is not null && Kind != FileKind.Image && Format is not null;

    /// <summary>Read-only files keep the menu but cannot be formatted.</summary>
    public bool CanOpenFormatMenu => !IsReadOnly;

    /// <summary>Installed tools exist on the desktop only.</summary>
    public bool CanUseExternalTools => !AppServices.IsBrowser;

    /// <summary>"Format document · Prettier", or plain "Format document" when nothing can format the file.</summary>
    public string FormatDocumentLabel => FormatterName is { } name ? Loc.F("Format document · {0}", name) : Loc.T("Format document");

    public string? FormatDocumentTip => FormatterName is null ? Loc.T("No formatter for this file type") : null;

    /// <summary>
    /// What a Tab keypress inserts in the editor: tabs (shown 4 wide) or N spaces. Makefiles and Go always use tabs; other
    /// files follow the formatter's rule (the Format indent setting, else the file's own indentation, else the language default).
    /// </summary>
    public static (bool UseTabs, int Size) EditorIndent(string text, string? language, string? fileName, string formatIndentSetting)
    {
        var name = fileName is null ? "" : Path.GetFileName(fileName);
        if (language is "go" or "makefile"
            || name.Equals("Makefile", StringComparison.OrdinalIgnoreCase)
            || name.Equals("GNUmakefile", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".mk", StringComparison.OrdinalIgnoreCase))
            return (true, 4);

        var sample = text.Length > 200_000 ? text[..200_000] : text;
        var unit = Formatters.OptionsFor(sample, language, formatIndentSetting).IndentUnit;
        return unit.Contains('\t') ? (true, 4) : (false, Math.Max(1, unit.Length));
    }

    /// <summary>The indent for the open file, from its current text and the Format indent setting.</summary>
    public (bool UseTabs, int Size) CurrentEditorIndent => EditorIndent(Document.Text, Language, CurrentFilePath, FormatIndent);

    /// <summary>Raised by "Installed formatters…": the window shows Settings, Formatting section.</summary>
    public event EventHandler? OpenFormatterSettingsRequested;

    [RelayCommand]
    private void OpenFormatterSettings() => OpenFormatterSettingsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Settings changed (here or on the Settings page): re-read what the menu shows and look again for a formatter.</summary>
    private void OnFormatSettingsChanged()
    {
        OnPropertyChanged(nameof(FormatIndent));
        OnPropertyChanged(nameof(UseExternalFormatters));
        NotifyIndentChoices();
        _ = RefreshFormatterAsync();
    }

    private void NotifyIndentChoices()
    {
        OnPropertyChanged(nameof(IsIndentDetect));
        OnPropertyChanged(nameof(IsIndent2));
        OnPropertyChanged(nameof(IsIndent4));
        OnPropertyChanged(nameof(IsIndentTab));
    }

    private void InitFormat()
    {
        Document.TextChanged += (_, _) => _documentChanges++;
        PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(CurrentFilePath):
                case nameof(Kind):
                case nameof(Format):
                    OnPropertyChanged(nameof(ShowFormatMenu));
                    break;
                case nameof(IsReadOnly):
                    OnPropertyChanged(nameof(CanOpenFormatMenu));
                    break;
                case nameof(FormatterName):
                    OnPropertyChanged(nameof(FormatDocumentLabel));
                    OnPropertyChanged(nameof(FormatDocumentTip));
                    break;
                case nameof(FormatIndent):
                    NotifyIndentChoices();
                    break;
            }
        };
        DocumentLoaded += (_, _) =>
        {
            _formatNoticeShown = false;
            NoticeLine = NoticeColumn = null;
            CanUseBuiltInInstead = false;
            _ = RefreshFormatterAsync();
        };
    }

    // ---------------------------------------------------------------- trust

    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string NormalizePath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    /// <summary>Settings can be edited by hand: an entry that is not a valid path is skipped (null) instead of throwing.</summary>
    private static string? TryNormalizePath(string path)
    {
        try { return NormalizePath(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>
    /// The folder trust is asked about and stored for: the explorer root that contains the file, else the file's own
    /// folder. A project-local tool whose <c>node_modules</c> lies above that (<paramref name="toolFolder"/>, the folder
    /// holding it) would run code from outside the folder the user trusts, so that folder is the scope instead.
    /// </summary>
    internal static string TrustScopeFor(string filePath, IEnumerable<string> roots, string? toolFolder = null)
    {
        var file = NormalizePath(filePath);
        string? best = null;
        foreach (var root in roots.Select(TryNormalizePath).OfType<string>())
        {
            if (file.StartsWith(root + Path.DirectorySeparatorChar, PathComparison) && (best is null || root.Length > best.Length))
                best = root;
        }
        var scope = best ?? Path.GetDirectoryName(file) ?? file;

        if (toolFolder is not null && TryNormalizePath(toolFolder) is { } tool
            && !string.Equals(tool, scope, PathComparison)
            && !tool.StartsWith(scope + Path.DirectorySeparatorChar, PathComparison)
            && file.StartsWith(tool + Path.DirectorySeparatorChar, PathComparison))
            return tool;
        return scope;
    }

    private string TrustScope(string filePath, FoundTool tool) =>
        TrustScopeFor(filePath, _settings.Current.FileFolders, tool.ProjectFolder);

    private static bool ListHas(List<string> list, string scope) =>
        list.Any(f => string.Equals(TryNormalizePath(f), scope, PathComparison));

    private void ForgetTrust(string folder)
    {
        if (TryNormalizePath(folder) is not { } scope)
            return;
        _settings.Current.TrustedFormatFolders.RemoveAll(f => string.Equals(TryNormalizePath(f), scope, PathComparison));
        _settings.Current.UntrustedFormatFolders.RemoveAll(f => string.Equals(TryNormalizePath(f), scope, PathComparison));
    }

    // ---------------------------------------------------------------- which formatter

    private bool FormattableDocument => CurrentFilePath is not null && !IsReadOnly && Kind != FileKind.Image && Format is not null;

    /// <summary>Recomputes <see cref="FormatterName"/> and <see cref="CanFormat"/> without asking anything.</summary>
    public async Task RefreshFormatterAsync()
    {
        var id = ++_refreshId;
        string? name = null;
        if (FormattableDocument && CurrentFilePath is { } path)
        {
            var language = Language;
            var kind = Kind;
            if (UseExternalFormatters && _external is not null && await _external.ForFileAsync(path) is { } tool
                && !ListHas(_settings.Current.UntrustedFormatFolders, TrustScope(path, tool)))
                name = tool.Name;
            name ??= Formatters.BuiltInFor(language, kind) is not null ? Loc.T("built-in") : null;
        }

        if (id != _refreshId)
            return; // a newer refresh (another file) is in charge
        FormatterName = name;
        CanFormat = name is not null && FormattableDocument;
    }

    // ---------------------------------------------------------------- format

    [RelayCommand(CanExecute = nameof(CanFormat))]
    private Task FormatDocument() => FormatDocumentAsync();

    [RelayCommand(CanExecute = nameof(CanUseBuiltInInstead))]
    private Task FormatWithBuiltIn() => FormatDocumentAsync(forceBuiltIn: true);

    [RelayCommand]
    private void GoToNoticeLine()
    {
        if (NoticeLine is { } line)
            GoToLineRequested?.Invoke(this, (line, NoticeColumn ?? 1));
    }

    /// <summary>
    /// Formats the open document with an installed tool (when allowed and trusted) or the built-in formatter, and applies
    /// the result as one undo step. A second call while one runs is ignored; a result for text that changed meanwhile is
    /// dropped without a message.
    /// </summary>
    public async Task FormatDocumentAsync(bool forceBuiltIn = false)
    {
        if (_formatting)
            return;
        _formatting = true;
        try
        {
            await FormatCoreAsync(forceBuiltIn);
        }
        finally
        {
            _formatting = false;
        }
    }

    private async Task FormatCoreAsync(bool forceBuiltIn)
    {
        await RefreshFormatterAsync();
        if (!CanFormat || CurrentFilePath is not { } path)
            return;

        if (AppServices.IsBrowser && Document.TextLength > BrowserMaxFormatLength)
        {
            ShowFormatNotice(Loc.T("This file is too large to format in the browser"));
            return;
        }

        var language = Language;
        var builtIn = Formatters.BuiltInFor(language, Kind);
        var tool = await ChooseToolAsync(path, forceBuiltIn);
        if (CurrentFilePath != path)
            return; // another file was opened while the trust question was open
        if (tool is null && builtIn is null)
        {
            ShowFormatNotice(Loc.T("No formatter for this file type"));
            return;
        }

        var text = Document.Text;
        var changes = _documentChanges;
        var options = Formatters.OptionsFor(text, language, FormatIndent);
        FormatResult result;
        try
        {
            if (tool is not null)
                result = await _external!.RunAsync(tool, path, text);
            else if (AppServices.IsBrowser)
                result = builtIn!.Format(text, options);
            else
                result = await Task.Run(() => builtIn!.Format(text, options));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            result = FormatResult.Fail(e.Message, 0, 0);
        }

        if (_documentChanges != changes || CurrentFilePath != path)
            return; // the text moved on: this result no longer fits

        if (!result.IsOk)
        {
            ShowFormatNotice(result.Error ?? "", result.Line > 0 ? result.Line : null, result.Line > 0 ? result.Column : null);
            CanUseBuiltInInstead = !HasConflict && tool is not null && builtIn is not null;
            return;
        }

        if (tool is null && !FormatCore.OnlyWhitespaceChanged(text, result.Text!))
        {
            ShowFormatNotice(Loc.T("Formatting stopped: it would have changed more than whitespace"));
            return;
        }

        if (result.Text == text)
        {
            ShowFormatNotice(Loc.T("Already formatted"));
            return;
        }

        if (_formatNoticeShown && !HasConflict)
            Notice = _fileNotice;
        ResetActionNotice();
        ApplyFormatted(text, result.Text!);
    }

    /// <summary>The external tool to run, or null for the built-in formatter. Asks about trust once per folder.</summary>
    private async Task<FoundTool?> ChooseToolAsync(string path, bool forceBuiltIn)
    {
        if (forceBuiltIn || !UseExternalFormatters || _external is null)
            return null;
        var tool = await _external.ForFileAsync(path);
        if (tool is null)
            return null;

        var scope = TrustScope(path, tool);
        if (ListHas(_settings.Current.UntrustedFormatFolders, scope))
            return null;
        if (ListHas(_settings.Current.TrustedFormatFolders, scope))
            return tool;

        var answer = await _dialogs.ChooseAsync(
            Loc.T("Trust this folder?"),
            Loc.F("Formatting here may run code from this folder (for example Prettier config files and plugins):\n{0}\nTrust this folder?", scope),
            [Loc.T("Trust"), Loc.T("Use built-in only")],
            defaultButton: 1); // Enter must never grant trust
        if (answer == 0)
        {
            _settings.Current.TrustedFormatFolders.Add(scope);
            _settings.Save();
            return tool;
        }
        if (answer == 1)
        {
            _settings.Current.UntrustedFormatFolders.Add(scope);
            _settings.Save();
            await RefreshFormatterAsync();
        }
        return null; // dismissed: nothing is remembered, the built-in formatter is used this once
    }

    private void ShowFormatNotice(string message, int? line = null, int? column = null) =>
        ShowActionNotice(message, line, column);

    /// <summary>Replaces only the changed line hunks (back to front), inside one update so Undo takes it back in one step.</summary>
    private void ApplyFormatted(string oldText, string newText)
    {
        var edits = FormatCore.LineEdits(oldText, newText);
        Document.BeginUpdate();
        try
        {
            if (edits is null)
                Document.Replace(0, Document.TextLength, newText);
            else
                foreach (var edit in edits.OrderByDescending(e => e.Offset))
                    Document.Replace(edit.Offset, edit.Length, edit.Text);
        }
        finally
        {
            Document.EndUpdate();
        }
    }
}
