using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeveloperTools.Models;
using DeveloperTools.Services;

using DeveloperTools.Localization;

namespace DeveloperTools.ViewModels;

public partial class SettingsPageViewModel : PageViewModel
{
    private readonly SettingsService _settings;
    private readonly IDialogService _dialogs;
    private readonly UpdateService _updates;
    private readonly ExternalFormatters? _external;

    public SettingsPageViewModel(SettingsService settings, IDialogService dialogs, UpdateService updates,
        ExternalFormatters? external = null)
    {
        _settings = settings;
        _external = external;
        _dialogs = dialogs;
        _updates = updates;
        updates.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(UpdateStatus));
            OnPropertyChanged(nameof(IsCheckingUpdates));
        };
        _theme = settings.Current.Theme;
        _defaultViewMode = settings.Current.DefaultViewMode;
        _editorFontSize = settings.Current.EditorFontSize;
        _wordWrap = settings.Current.WordWrap;
        _autoSave = settings.Current.AutoSave;
        foreach (var path in settings.Current.MarkdownFolders)
            Folders.Add(new FolderItem(path, RemoveFolder));
        SyncFormatFolders();
        settings.Changed += (_, _) =>
        {
            OnPropertyChanged(nameof(JsonIndent)); // also changed from the JSON toolbar
            SyncFolders();                         // folders can also be added from the Markdown explorer
            OnPropertyChanged(nameof(FormatIndentChoice)); // also changed from the Files page's Format menu
            OnPropertyChanged(nameof(UseExternalFormatters));
            SyncFormatFolders();                   // trust answers are given on the Files page
        };
    }

    private void SyncFolders()
    {
        var current = _settings.Current.MarkdownFolders;
        if (current.Count == Folders.Count && current.Zip(Folders).All(p => p.First == p.Second.Path))
            return;
        Folders.Clear();
        foreach (var path in current)
            Folders.Add(new FolderItem(path, RemoveFolder));
        OnPropertyChanged(nameof(HasNoFolders));
    }

    public override string Title => Loc.T("Settings");
    public override string Subtitle => Loc.T("General preferences and per-tool settings");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneralTab), nameof(IsMarkdownTab), nameof(IsJsonTab), nameof(IsFormattingTab))]
    private string _tab = "General";

    partial void OnTabChanged(string value)
    {
        if (value == "Formatting")
            _ = LoadToolsAsync(force: false);
    }

    /// <summary>Opens the Formatting tab (the Files page's "Installed formatters…").</summary>
    public void ShowFormatting() => Tab = "Formatting";

    public bool IsFormattingTab
    {
        get => Tab == "Formatting";
        set { if (value) Tab = "Formatting"; }
    }

    public bool IsGeneralTab
    {
        get => Tab == "General";
        set { if (value) Tab = "General"; }
    }

    public bool IsMarkdownTab
    {
        get => Tab == "Markdown";
        set { if (value) Tab = "Markdown"; }
    }

    public bool IsJsonTab
    {
        get => Tab == "JSON";
        set { if (value) Tab = "JSON"; }
    }

    // JSON tool
    public IReadOnlyList<string> JsonIndents { get; } = ["2 spaces", "4 spaces", "Tab"];

    public string JsonIndent
    {
        get => _settings.Current.JsonIndent switch { 4 => "4 spaces", 0 => "Tab", _ => "2 spaces" };
        set
        {
            var size = value switch { "4 spaces" => 4, "Tab" => 0, _ => 2 };
            if (size == _settings.Current.JsonIndent)
                return;
            _settings.Current.JsonIndent = size;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    // ------------------------------------------------------------------ formatting

    private static readonly (string Value, string Label)[] FormatIndentOptions =
        [("detect", "Detect from file"), ("2", "2 spaces"), ("4", "4 spaces"), ("tab", "Tabs")];

    public IReadOnlyList<string> FormatIndentChoices { get; } = FormatIndentOptions.Select(o => o.Label).ToArray();

    public string FormatIndentChoice
    {
        get => FormatIndentOptions.FirstOrDefault(o => o.Value == _settings.Current.FormatIndent, FormatIndentOptions[0]).Label;
        set
        {
            var option = FormatIndentOptions.FirstOrDefault(o => o.Label == value);
            if (option.Value is null || option.Value == _settings.Current.FormatIndent)
                return;
            _settings.Current.FormatIndent = option.Value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public bool UseExternalFormatters
    {
        get => _settings.Current.UseExternalFormatters;
        set
        {
            if (value == _settings.Current.UseExternalFormatters)
                return;
            _settings.Current.UseExternalFormatters = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Tools and trusted folders need the desktop app.</summary>
    public bool CanUseExternalTools => _external is not null;

    public ObservableCollection<FormatterRow> InstalledTools { get; } = new();
    public ObservableCollection<FolderItem> TrustedFormatFolders { get; } = new();
    public ObservableCollection<FolderItem> UntrustedFormatFolders { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoTools))]
    private bool _isDetecting;

    private bool _toolsLoaded;

    public bool HasNoTools => _toolsLoaded && !IsDetecting && InstalledTools.Count == 0;
    public bool HasNoTrustedFolders => TrustedFormatFolders.Count == 0;
    public bool HasNoUntrustedFolders => UntrustedFormatFolders.Count == 0;

    private async Task LoadToolsAsync(bool force)
    {
        if (_external is null || IsDetecting || (_toolsLoaded && !force))
            return;
        IsDetecting = true;
        try
        {
            var found = await _external.DetectAsync(force);
            InstalledTools.Clear();
            foreach (var tool in found)
                InstalledTools.Add(new FormatterRow(tool.Name, tool.PrefixArgs.Count > 0 ? tool.PrefixArgs[0] : tool.Executable, tool.Version ?? ""));
        }
        catch (Exception)
        {
            InstalledTools.Clear(); // detection failed: show it as "none found"
        }
        finally
        {
            _toolsLoaded = true;
            IsDetecting = false;
            OnPropertyChanged(nameof(HasNoTools));
        }
    }

    [RelayCommand]
    private Task CheckToolsAgain() => LoadToolsAsync(force: true);

    private void SyncFormatFolders()
    {
        Fill(TrustedFormatFolders, _settings.Current.TrustedFormatFolders, path => _settings.Current.TrustedFormatFolders.RemoveAll(f => SamePath(f, path)));
        Fill(UntrustedFormatFolders, _settings.Current.UntrustedFormatFolders, path => _settings.Current.UntrustedFormatFolders.RemoveAll(f => SamePath(f, path)));
        OnPropertyChanged(nameof(HasNoTrustedFolders));
        OnPropertyChanged(nameof(HasNoUntrustedFolders));

        void Fill(ObservableCollection<FolderItem> target, List<string> source, Func<string, int> remove)
        {
            if (source.Count == target.Count && source.Zip(target).All(p => p.First == p.Second.Path))
                return;
            target.Clear();
            foreach (var path in source)
                target.Add(new FolderItem(path, item =>
                {
                    remove(item.Path);
                    _settings.Save(); // the Files page picks the change up from here
                }));
        }
    }

    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ updates

    public string VersionText => $"Version {UpdateService.CurrentVersion.ToString(3)}";

    public bool CanUpdate => UpdateService.Enabled;

    public bool AutoUpdate
    {
        get => _settings.Current.AutoUpdate;
        set
        {
            if (value == _settings.Current.AutoUpdate)
                return;
            _settings.Current.AutoUpdate = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public bool IsCheckingUpdates => _updates.State is UpdateState.Checking or UpdateState.Downloading;

    public string UpdateStatus => _updates.Status.Length > 0
        ? _updates.Status
        : _settings.Current.LastUpdateCheck is { } last
            ? Loc.F("Last checked {0:d MMM yyyy, HH:mm}.", last.ToLocalTime())
            : "Not checked yet.";

    [RelayCommand]
    private Task CheckForUpdates() => _updates.CheckAsync(manual: true);

    // ------------------------------------------------------------------ language

    private IReadOnlyList<LanguageInfo>? _languages;

    /// <summary>Read when first needed (reading the language files needs the running app's assets).</summary>
    public IReadOnlyList<LanguageInfo> Languages => _languages ??= Loc.Available();

    private LanguageInfo? _language;

    public LanguageInfo? Language
    {
        get => _language ??= Languages.FirstOrDefault(l => l.Code == _settings.Current.Language) ?? Languages[0];
        set
        {
            if (value is null || value.Code == _settings.Current.Language)
                return;
            _language = value;
            _settings.Current.Language = value.Code;
            _settings.Save();
            OnPropertyChanged();
            LanguageNeedsRestart = true;
        }
    }

    /// <summary>The new language is used after a restart (views are translated once when created).</summary>
    [ObservableProperty]
    private bool _languageNeedsRestart;

    public bool CanEditTranslations => !AppServices.IsBrowser;

    /// <summary>Copies the language file to the user's lang folder (if needed) and shows it for editing.</summary>
    [RelayCommand]
    private void EditTranslations()
    {
        var code = Language?.Code is { } c && c != "System" ? c : Loc.Code;
        if (Loc.ExportForEditing(code) is { } path)
            _dialogs.RevealInExplorer(path);
    }

    /// <summary>Raised to restart the app (language change) or to close it (uninstall).</summary>
    public event EventHandler? RestartRequested;
    public event EventHandler? QuitRequested;

    [RelayCommand]
    private void RestartNow() => RestartRequested?.Invoke(this, EventArgs.Empty);

    // ------------------------------------------------------------------ uninstall

    public bool CanUninstall => UninstallService.IsAvailable;

    [RelayCommand]
    private void Uninstall()
    {
        UninstallService.StartUninstaller();
        QuitRequested?.Invoke(this, EventArgs.Empty);
    }

    public bool DetectClipboard
    {
        get => _settings.Current.DetectClipboard;
        set
        {
            if (value == _settings.Current.DetectClipboard)
                return;
            _settings.Current.DetectClipboard = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    public bool JsonFormatOnPaste
    {
        get => _settings.Current.JsonFormatOnPaste;
        set
        {
            if (value == _settings.Current.JsonFormatOnPaste)
                return;
            _settings.Current.JsonFormatOnPaste = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    [ObservableProperty]
    private bool _wordWrap;

    [ObservableProperty]
    private bool _autoSave;

    partial void OnWordWrapChanged(bool value)
    {
        _settings.Current.WordWrap = value;
        _settings.Save();
    }

    partial void OnAutoSaveChanged(bool value)
    {
        _settings.Current.AutoSave = value;
        _settings.Save();
    }

    public ObservableCollection<FolderItem> Folders { get; } = new();
    public bool HasNoFolders => Folders.Count == 0;

    public IReadOnlyList<string> Themes { get; } = ["System", "Light", "Dark"];
    public IReadOnlyList<ViewMode> ViewModes { get; } = Enum.GetValues<ViewMode>();
    public IReadOnlyList<int> FontSizes { get; } = [11, 12, 13, 14, 15, 16, 18, 20, 22];

    public string SettingsFile => SettingsService.Location;
    public bool CanRevealSettings => SettingsService.LocalPath is not null && !AppServices.IsBrowser;
    public bool IsBrowser => AppServices.IsBrowser;
    public bool IsDesktop => !AppServices.IsBrowser;

    [ObservableProperty]
    private string? _folderError;

    [ObservableProperty]
    private string _theme;

    [ObservableProperty]
    private ViewMode _defaultViewMode;

    [ObservableProperty]
    private int _editorFontSize;

    partial void OnThemeChanged(string value)
    {
        _settings.Current.Theme = value;
        _settings.Save();
        App.ApplyTheme(value);
    }

    partial void OnDefaultViewModeChanged(ViewMode value)
    {
        _settings.Current.DefaultViewMode = value;
        _settings.Save();
    }

    partial void OnEditorFontSizeChanged(int value)
    {
        _settings.Current.EditorFontSize = value;
        _settings.Save();
    }

    [RelayCommand]
    private async Task AddFolder()
    {
        FolderError = null;
        var path = await _dialogs.PickFolderAsync("Select a markdown folder");
        if (path is null)
            return;

        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (_settings.Current.MarkdownFolders.Any(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase)))
        {
            FolderError = Loc.T("That folder is already in the list.");
            return;
        }

        _settings.Current.MarkdownFolders.Add(path);
        _settings.Save();
        Folders.Add(new FolderItem(path, RemoveFolder));
        OnPropertyChanged(nameof(HasNoFolders));
    }

    private void RemoveFolder(FolderItem item)
    {
        FolderError = null;
        _settings.Current.MarkdownFolders.RemoveAll(f => string.Equals(f, item.Path, StringComparison.OrdinalIgnoreCase));
        _settings.Save();
        Folders.Remove(item);
        OnPropertyChanged(nameof(HasNoFolders));
    }

    [RelayCommand]
    private void OpenSettingsFolder()
    {
        if (SettingsService.LocalPath is { } path)
            _dialogs.RevealInExplorer(path);
    }
}

/// <summary>A found formatter on the Settings page: name, where it is, and its version.</summary>
public sealed record FormatterRow(string Name, string Path, string Version);

public partial class FolderItem(string path, Action<FolderItem> remove) : ObservableObject
{
    public string Path { get; } = path;
    public string Name { get; } = System.IO.Path.GetFileName(path) is { Length: > 0 } n ? n : path;
    public bool Exists { get; } = Directory.Exists(path);
    public bool IsMissing => !Exists;

    [RelayCommand]
    private void Remove() => remove(this);
}
