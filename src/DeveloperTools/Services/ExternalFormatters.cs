using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DeveloperTools.Localization;
using DeveloperTools.Tools;
using DeveloperTools.Tools.Formatting;

namespace DeveloperTools.Services;

/// <summary>Where to look for tools. Injected so tests can use an in-memory file system.</summary>
public sealed record ToolEnvironment(string PathVariable, string PathExt, string HomeDirectory,
    bool IsWindows, Func<string, bool> FileExists)
{
    /// <summary>The running machine, read on access (nothing happens at type load, which keeps the browser build safe).</summary>
    public static ToolEnvironment Current => new(
        Environment.GetEnvironmentVariable("PATH") ?? "",
        Environment.GetEnvironmentVariable("PATHEXT") ?? "",
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        OperatingSystem.IsWindows(),
        File.Exists);
}

/// <summary>An installed formatter. <c>PrefixArgs</c> goes before the tool's own arguments (Prettier run through node).</summary>
/// <param name="ProjectFolder">For a project-local tool (Prettier in a <c>node_modules</c> folder): the folder that contains that <c>node_modules</c>.</param>
public sealed record FoundTool(string Name, string Executable, IReadOnlyList<string> PrefixArgs, string? Version, string? ProjectFolder = null);

/// <summary>
/// Finds installed formatter programs and runs them stdin to stdout. Detection only looks at files; the only
/// programs started are <c>--version</c> probes and the formatting itself.
/// </summary>
public sealed class ExternalFormatters(IProcessRunner runner, ToolEnvironment env)
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(2);
    private const int MaxErrorLines = 5;

    private sealed record Row(string Name, string[] Executables, string[] Extensions);

    private static readonly string[] PrettierExtensions =
        ["html", "htm", "vue", "css", "scss", "less", "js", "jsx", "mjs", "cjs", "ts", "tsx", "json", "jsonc", "yaml", "yml", "md"];

    // Table order is priority order: for a language the first installed row wins.
    private static readonly Row[] Table =
    [
        new("CSharpier", ["csharpier", "dotnet-csharpier"], ["cs"]),
        new("clang-format", ["clang-format"], ["c", "cpp", "h", "hpp", "cc"]),
        new("Prettier", ["prettier"], PrettierExtensions),
        new("gofmt", ["gofmt"], ["go"]),
        new("rustfmt", ["rustfmt"], ["rs"]),
        new("Ruff", ["ruff"], ["py"]),
        new("Black", ["black"], ["py"]),
        new("shfmt", ["shfmt"], ["sh", "bash"]),
    ];

    private readonly object _gate = new();
    private Task<IReadOnlyList<FoundTool>>? _detected;

    /// <summary>Installed tools in table order, cached; <paramref name="force"/> looks again.</summary>
    public Task<IReadOnlyList<FoundTool>> DetectAsync(bool force = false)
    {
        lock (_gate)
        {
            if (force || _detected is null) _detected = Task.Run(DetectCoreAsync);
            return _detected;
        }
    }

    private async Task<IReadOnlyList<FoundTool>> DetectCoreAsync()
    {
        var dirs = SearchDirectories();
        var found = new List<FoundTool>();
        foreach (var row in Table)
        {
            foreach (var exe in row.Executables)
            {
                var tool = row.Name == "Prettier" ? FindPrettier(dirs) : FindExecutable(dirs, exe, row.Name);
                if (tool is null) continue;
                found.Add(tool);
                break;
            }
        }

        // Probe all versions at once so detection takes about 2 s at worst, not 2 s per tool.
        var versions = await Task.WhenAll(found.Select(ProbeVersionAsync));
        return found.Select((t, i) => t with { Version = versions[i] }).ToList();
    }

    private async Task<string?> ProbeVersionAsync(FoundTool tool)
    {
        try
        {
            var args = tool.PrefixArgs.Concat(["--version"]).ToList();
            var r = await runner.RunAsync(tool.Executable, args, env.HomeDirectory, null, VersionTimeout);
            if (r.TimedOut || r.ExitCode != 0) return null;
            var line = FirstLine(r.StdOut) ?? FirstLine(r.StdErr);
            return line;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The tool to format this file with, or null. A project-local Prettier beats everything for its languages.</summary>
    public async Task<FoundTool?> ForFileAsync(string filePath)
    {
        var ext = ExtensionOf(filePath);
        if (ext.Length == 0) return null;

        if (PrettierExtensions.Contains(ext) && IsRooted(filePath))
        {
            // File probing can stall on a dead network folder, so keep it off the caller's (UI) thread.
            var local = await Task.Run(() => FindLocalPrettier(filePath));
            if (local is not null) return local;
        }

        var found = await DetectAsync();
        foreach (var row in Table)
        {
            if (!row.Extensions.Contains(ext)) continue;
            var tool = found.FirstOrDefault(t => t.Name == row.Name);
            if (tool is not null) return tool;
        }
        return null;
    }

    /// <summary>
    /// Formats <paramref name="text"/>. Failures (timeout, non-zero exit, empty output) come back as a failed
    /// result with the tool's name; cancelling throws <see cref="OperationCanceledException"/>.
    /// </summary>
    public async Task<FormatResult> RunAsync(FoundTool tool, string filePath, string text, CancellationToken ct = default)
    {
        var rooted = IsRooted(filePath);
        var pathArg = rooted ? filePath : FileNameOf(filePath);
        var workingDirectory = rooted ? (ParentOf(filePath) ?? env.HomeDirectory) : env.HomeDirectory;
        var args = tool.PrefixArgs.Concat(ToolArguments(tool, pathArg)).ToList();

        var r = await runner.RunAsync(tool.Executable, args, workingDirectory, text, Timeout, ct);

        if (r.TimedOut)
            return FormatResult.Fail(Loc.F("{0} took longer than {1} seconds and was stopped.", tool.Name, (int)Timeout.TotalSeconds), 0, 0);

        if (r.ExitCode != 0)
        {
            var lines = ErrorLines(r.StdErr);
            if (lines.Count == 0) lines = ErrorLines(r.StdOut);
            var message = Loc.F("{0} couldn't format this file:", tool.Name);
            if (lines.Count > 0) message += "\n" + string.Join("\n", lines);
            return FormatResult.Fail(message, 0, 0);
        }

        if (r.StdOut.Length == 0 && !string.IsNullOrWhiteSpace(text))
            return FormatResult.Fail(Loc.F("{0} returned no text for this file.", tool.Name), 0, 0);

        var eol = TextFileCodec.DominantLineEnding(text);
        var output = r.StdOut.Replace("\r\n", "\n");
        if (eol == "\r\n") output = output.Replace("\n", "\r\n");
        return FormatResult.Ok(output);
    }

    private static IEnumerable<string> ToolArguments(FoundTool tool, string path)
    {
        switch (tool.Name)
        {
            case "CSharpier":
                // 1.x: "csharpier format --stdin-path <path>" (no paths means stdin). The old 0.x
                // "dotnet-csharpier" has no "format" command and reads stdin with --write-stdout.
                return IsOldCSharpier(tool.Executable) ? ["--write-stdout"] : ["format", "--stdin-path", path];
            case "clang-format": return ["--assume-filename=" + path];
            case "Prettier": return ["--stdin-filepath", path];
            case "rustfmt": return ["--emit", "stdout"];
            case "Ruff": return ["format", "--stdin-filename", path, "-"];
            case "Black": return ["-q", "--stdin-filename", path, "-"];
            case "shfmt": return ["--filename", path];
            default: return [];
        }
    }

    private static bool IsOldCSharpier(string executable)
    {
        var name = FileNameOf(executable);
        var dot = name.LastIndexOf('.');
        if (dot > 0) name = name[..dot];
        return name.Equals("dotnet-csharpier", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> ErrorLines(string output) =>
        output.Split('\n').Select(l => l.TrimEnd('\r').TrimEnd()).Where(l => l.Trim().Length > 0).Take(MaxErrorLines).ToList();

    private static string? FirstLine(string text)
    {
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        return line;
    }

    // ---- finding files (string-based paths so the environment decides the separator) ----

    private char Sep => env.IsWindows ? '\\' : '/';

    private string Join(string dir, string name) =>
        dir.Length == 0 ? name : dir.EndsWith('/') || dir.EndsWith('\\') ? dir + name : dir + Sep + name;

    private List<string> SearchDirectories()
    {
        var dirs = new List<string>();
        var splitter = env.IsWindows ? ';' : ':';
        foreach (var d in env.PathVariable.Split(splitter, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = d.Trim().Trim('"');
            // A relative entry such as "." would resolve against the (possibly untrusted) project folder.
            if (IsRooted(dir) && !dirs.Contains(dir)) dirs.Add(dir);
        }

        var home = env.HomeDirectory;
        if (home.Length > 0)
        {
            var wellKnown = new List<string> { Join(Join(home, ".dotnet"), "tools") };
            if (env.IsWindows) wellKnown.Add(Join(Join(Join(home, "AppData"), "Roaming"), "npm"));
            else wellKnown.Add(Join(Join(home, ".npm-global"), "bin"));
            wellKnown.Add(Join(Join(home, ".local"), "bin"));
            wellKnown.Add(Join(Join(home, ".cargo"), "bin"));
            wellKnown.Add(Join(Join(home, "go"), "bin"));
            foreach (var d in wellKnown) if (!dirs.Contains(d)) dirs.Add(d);
        }
        return dirs;
    }

    private List<string>? _suffixes;

    /// <summary>
    /// Extensions an executable may have. Only .exe and .com can be started without a shell: .cmd and .bat go
    /// through cmd.exe, and scripts (.vbs, .js, .wsf, ...) need a shell association. PATHEXT order is kept.
    /// </summary>
    private List<string> ExecutableSuffixes() => _suffixes ??= ComputeSuffixes();

    private List<string> ComputeSuffixes()
    {
        if (!env.IsWindows) return [""];
        var list = new List<string>();
        foreach (var e in env.PathExt.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var ext = e.Trim().ToLowerInvariant();
            if (ext is (".exe" or ".com") && !list.Contains(ext)) list.Add(ext);
        }
        if (list.Count == 0) list.AddRange([".exe", ".com"]);
        return list;
    }

    private string? FindInDirectory(string dir, string name)
    {
        foreach (var suffix in ExecutableSuffixes())
        {
            var candidate = Join(dir, name + suffix);
            if (env.FileExists(candidate)) return candidate;
        }
        return null;
    }

    private FoundTool? FindExecutable(List<string> dirs, string exe, string name)
    {
        foreach (var dir in dirs)
        {
            var path = FindInDirectory(dir, exe);
            if (path is not null) return new FoundTool(name, path, [], null);
        }
        return null;
    }

    private string? FindNode(List<string> dirs)
    {
        foreach (var dir in dirs)
        {
            var path = FindInDirectory(dir, "node");
            if (path is not null) return path;
        }
        return null;
    }

    private FoundTool? FindPrettier(List<string> dirs)
    {
        foreach (var dir in dirs)
        {
            var direct = FindInDirectory(dir, "prettier");
            if (direct is not null) return new FoundTool("Prettier", direct, [], null);
            if (env.IsWindows)
            {
                var shim = ResolveShim(dirs, Join(dir, "prettier.cmd"), Join(dir, "node_modules"));
                if (shim is not null) return shim;
            }
        }
        return null;
    }

    /// <summary>
    /// Turns an npm .cmd shim into node plus Prettier's JS entry point. Null when the shim, the entry point
    /// or node is missing (Prettier then counts as not installed here).
    /// </summary>
    private FoundTool? ResolveShim(List<string> dirs, string shimPath, string nodeModulesDir)
    {
        if (!env.FileExists(shimPath)) return null;
        var entry = Join(Join(Join(nodeModulesDir, "prettier"), "bin"), "prettier.cjs");
        if (!env.FileExists(entry)) return null;
        var node = FindNode(dirs);
        return node is null ? null : new FoundTool("Prettier", node, [entry], null);
    }

    private FoundTool? FindLocalPrettier(string filePath)
    {
        var dirs = SearchDirectories();
        for (var dir = ParentOf(filePath); dir is not null; dir = ParentOf(dir))
        {
            var nodeModules = Join(dir, "node_modules");
            var bin = Join(nodeModules, ".bin");
            if (env.IsWindows)
            {
                var shim = ResolveShim(dirs, Join(bin, "prettier.cmd"), nodeModules);
                if (shim is not null) return shim with { ProjectFolder = dir };
            }
            else
            {
                var path = Join(bin, "prettier");
                if (env.FileExists(path)) return new FoundTool("Prettier", path, [], null, dir);
            }
        }
        return null;
    }

    private static bool IsRooted(string path) =>
        path.StartsWith('/') || path.StartsWith('\\') || (path.Length >= 2 && path[1] == ':');

    private static string FileNameOf(string path)
    {
        var i = path.LastIndexOfAny(['/', '\\']);
        return i < 0 ? path : path[(i + 1)..];
    }

    private static string ExtensionOf(string path)
    {
        var name = FileNameOf(path);
        var dot = name.LastIndexOf('.');
        return dot < 0 ? "" : name[(dot + 1)..].ToLowerInvariant();
    }

    /// <summary>The containing folder, or null at the root.</summary>
    private string? ParentOf(string path)
    {
        var i = path.LastIndexOfAny(['/', '\\']);
        if (i < 0) return null;
        var parent = i == 0 ? path[..1] : path[..i];
        if (parent.EndsWith(':')) parent += Sep;
        return parent == path ? null : parent;
    }
}
