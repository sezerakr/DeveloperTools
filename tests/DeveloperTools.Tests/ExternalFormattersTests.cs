using DeveloperTools.Services;
using Xunit;

namespace DeveloperTools.Tests;

public class ExternalFormattersTests
{
    sealed record Call(string Exe, IReadOnlyList<string> Args, string WorkingDirectory, string? Stdin, TimeSpan Timeout);

    sealed class FakeRunner : IProcessRunner
    {
        public List<Call> Calls { get; } = new();
        public Func<Call, ProcessResult> Script { get; set; } = _ => new ProcessResult(0, "", "", false);

        public Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, string workingDirectory,
            string? stdin, TimeSpan timeout, CancellationToken ct = default)
        {
            var call = new Call(exe, args, workingDirectory, stdin, timeout);
            lock (Calls) Calls.Add(call);
            return Task.FromResult(Script(call));
        }
    }

    static ToolEnvironment WinEnv(string path, params string[] files)
    {
        var set = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
        return new ToolEnvironment(path, ".COM;.EXE;.BAT;.CMD", @"C:\Users\u", true, set.Contains);
    }

    static ToolEnvironment UnixEnv(string path, params string[] files)
    {
        var set = new HashSet<string>(files, StringComparer.Ordinal);
        return new ToolEnvironment(path, "", "/home/u", false, set.Contains);
    }

    [Fact]
    public async Task Detects_tools_on_path_with_pathext()
    {
        var runner = new FakeRunner { Script = _ => new ProcessResult(0, "clang-format version 18\n", "", false) };
        var env = WinEnv(@"C:\t;C:\other", @"C:\t\clang-format.exe");
        var found = await new ExternalFormatters(runner, env).DetectAsync();
        var tool = Assert.Single(found);
        Assert.Equal("clang-format", tool.Name);
        Assert.Equal(@"C:\t\clang-format.exe", tool.Executable);
        Assert.Equal("clang-format version 18", tool.Version);
    }

    [Fact]
    public async Task Cmd_and_bat_are_never_executables()
    {
        var env = WinEnv(@"C:\t", @"C:\t\gofmt.cmd", @"C:\t\shfmt.bat");
        var found = await new ExternalFormatters(new FakeRunner(), env).DetectAsync();
        Assert.Empty(found);
    }

    [Fact]
    public async Task Concurrent_detect_callers_share_one_detection()
    {
        var probes = 0;
        var env = new ToolEnvironment("/bin", "", "/home/u", false, p => { Interlocked.Increment(ref probes); return p == "/bin/gofmt"; });
        var fmt = new ExternalFormatters(new FakeRunner(), env);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => fmt.DetectAsync()));
        Assert.All(results, r => Assert.Same(results[0], r));
        var once = probes;
        await fmt.DetectAsync();
        Assert.Equal(once, probes);
    }

    [Fact]
    public async Task Relative_path_entries_are_skipped()
    {
        var env = UnixEnv(".:rel/bin:/bin", "./gofmt", "rel/bin/gofmt", "/bin/shfmt");
        var found = await new ExternalFormatters(new FakeRunner(), env).DetectAsync();
        Assert.Equal("shfmt", Assert.Single(found).Name);
    }

    [Fact]
    public async Task Only_exe_and_com_are_executables_on_windows()
    {
        var env = new ToolEnvironment(@"C:\t", ".VBS;.JS;.MSC;.WSF;.CMD;.COM", @"C:\Users\u", true,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\t\gofmt.vbs", @"C:\t\rustfmt.js", @"C:\t\shfmt.com" }.Contains);
        var tool = Assert.Single(await new ExternalFormatters(new FakeRunner(), env).DetectAsync());
        Assert.Equal(@"C:\t\shfmt.com", tool.Executable);
        var defaults = new ToolEnvironment(@"C:\t", "", @"C:\Users\u", true, p => p == @"C:\t\gofmt.exe");
        Assert.Single(await new ExternalFormatters(new FakeRunner(), defaults).DetectAsync());
    }

    [Fact]
    public async Task Shim_prefix_args_come_before_tool_args()
    {
        var env = WinEnv(@"C:\nodejs", @"C:\r\node_modules\.bin\prettier.cmd",
            @"C:\r\node_modules\prettier\bin\prettier.cjs", @"C:\nodejs\node.exe");
        var runner = new FakeRunner { Script = _ => new ProcessResult(0, "x", "", false) };
        var fmt = new ExternalFormatters(runner, env);
        var tool = (await fmt.ForFileAsync(@"C:\r\a.css"))!;
        await fmt.RunAsync(tool, @"C:\r\a.css", "y");
        Assert.Equal(new[] { @"C:\r\node_modules\prettier\bin\prettier.cjs", "--stdin-filepath", @"C:\r\a.css" }, runner.Calls[0].Args);
    }

    [Fact]
    public async Task Detection_is_cached_until_forced()
    {
        var runner = new FakeRunner();
        var fmt = new ExternalFormatters(runner, UnixEnv("/bin", "/bin/gofmt"));
        await fmt.DetectAsync();
        var n = runner.Calls.Count;
        await fmt.DetectAsync();
        Assert.Equal(n, runner.Calls.Count);
        await fmt.DetectAsync(force: true);
        Assert.Equal(n * 2, runner.Calls.Count);
    }

    [Fact]
    public async Task Failing_version_probe_gives_null_version()
    {
        var runner = new FakeRunner { Script = _ => new ProcessResult(1, "", "boom", false) };
        var found = await new ExternalFormatters(runner, UnixEnv("/bin", "/bin/gofmt")).DetectAsync();
        Assert.Null(Assert.Single(found).Version);
    }

    [Fact]
    public async Task Prefers_project_local_prettier()
    {
        var env = UnixEnv("/bin", "/r/node_modules/.bin/prettier", "/bin/prettier");
        var fmt = new ExternalFormatters(new FakeRunner(), env);
        var tool = await fmt.ForFileAsync("/r/src/a.ts");
        Assert.Equal("Prettier", tool!.Name);
        Assert.Equal("/r/node_modules/.bin/prettier", tool.Executable);
        var elsewhere = await fmt.ForFileAsync("/other/a.ts");
        Assert.Equal("/bin/prettier", elsewhere!.Executable);
    }

    [Fact]
    public async Task Windows_shim_resolved_to_node()
    {
        var env = WinEnv(@"C:\nodejs", @"C:\r\node_modules\.bin\prettier.cmd",
            @"C:\r\node_modules\prettier\bin\prettier.cjs", @"C:\nodejs\node.exe");
        var tool = await new ExternalFormatters(new FakeRunner(), env).ForFileAsync(@"C:\r\src\a.css");
        Assert.NotNull(tool);
        Assert.EndsWith("node.exe", tool!.Executable);
        Assert.EndsWith("prettier.cjs", tool.PrefixArgs[0]);
    }

    [Fact]
    public async Task Global_windows_shim_resolved_to_node()
    {
        var env = WinEnv(@"C:\Users\u\AppData\Roaming\npm;C:\nodejs", @"C:\Users\u\AppData\Roaming\npm\prettier.cmd",
            @"C:\Users\u\AppData\Roaming\npm\node_modules\prettier\bin\prettier.cjs", @"C:\nodejs\node.exe");
        var found = await new ExternalFormatters(new FakeRunner(), env).DetectAsync();
        var tool = Assert.Single(found);
        Assert.Equal(@"C:\nodejs\node.exe", tool.Executable);
        Assert.Equal(@"C:\Users\u\AppData\Roaming\npm\node_modules\prettier\bin\prettier.cjs", tool.PrefixArgs[0]);
    }

    [Fact]
    public async Task Shim_without_node_is_missing()
    {
        var env = WinEnv(@"C:\nodejs", @"C:\r\node_modules\.bin\prettier.cmd",
            @"C:\r\node_modules\prettier\bin\prettier.cjs");
        var fmt = new ExternalFormatters(new FakeRunner(), env);
        Assert.Null(await fmt.ForFileAsync(@"C:\r\src\a.css"));
        Assert.Empty(await fmt.DetectAsync());
    }

    [Fact]
    public async Task First_table_row_wins()
    {
        var env = UnixEnv("/bin", "/bin/csharpier", "/bin/clang-format");
        var fmt = new ExternalFormatters(new FakeRunner(), env);
        Assert.Equal("CSharpier", (await fmt.ForFileAsync("/p/A.cs"))!.Name);
        Assert.Equal("clang-format", (await fmt.ForFileAsync("/p/a.H"))!.Name);
        Assert.Null(await fmt.ForFileAsync("/p/a.go"));
    }

    [Fact]
    public async Task Runs_with_argument_list_and_file_folder()
    {
        var runner = new FakeRunner { Script = _ => new ProcessResult(0, "out", "", false) };
        var fmt = new ExternalFormatters(runner, UnixEnv("/bin", "/bin/prettier"));
        var tool = (await fmt.ForFileAsync("/p/my dir/a.json"))!;
        runner.Calls.Clear();
        var r = await fmt.RunAsync(tool, "/p/my dir/a.json", "in");
        Assert.True(r.IsOk);
        var call = Assert.Single(runner.Calls);
        Assert.Equal("/bin/prettier", call.Exe);
        Assert.Equal(new[] { "--stdin-filepath", "/p/my dir/a.json" }, call.Args);
        Assert.Equal("/p/my dir", call.WorkingDirectory);
        Assert.Equal("in", call.Stdin);
        Assert.Equal(ExternalFormatters.Timeout, call.Timeout);
    }

    [Fact]
    public async Task Untitled_file_uses_name_only_and_home_folder()
    {
        var runner = new FakeRunner { Script = _ => new ProcessResult(0, "out", "", false) };
        var fmt = new ExternalFormatters(runner, UnixEnv("/bin", "/bin/prettier"));
        var tool = (await fmt.ForFileAsync("Untitled.json"))!;
        runner.Calls.Clear();
        await fmt.RunAsync(tool, "Untitled.json", "in");
        var call = runner.Calls[0];
        Assert.Equal(new[] { "--stdin-filepath", "Untitled.json" }, call.Args);
        Assert.Equal("/home/u", call.WorkingDirectory);
    }

    [Theory]
    [InlineData("csharpier", "A.cs", "format --stdin-path /p/A.cs")]
    [InlineData("clang-format", "a.c", "--assume-filename=/p/a.c")]
    [InlineData("gofmt", "a.go", "")]
    [InlineData("rustfmt", "a.rs", "--emit stdout")]
    [InlineData("ruff", "a.py", "format --stdin-filename /p/a.py -")]
    [InlineData("black", "a.py", "-q --stdin-filename /p/a.py -")]
    [InlineData("shfmt", "a.sh", "--filename /p/a.sh")]
    public async Task Tool_arguments_follow_the_table(string exe, string file, string expected)
    {
        var runner = new FakeRunner { Script = _ => new ProcessResult(0, "out", "", false) };
        var fmt = new ExternalFormatters(runner, UnixEnv("/bin", "/bin/" + exe));
        var tool = (await fmt.ForFileAsync("/p/" + file))!;
        runner.Calls.Clear();
        await fmt.RunAsync(tool, "/p/" + file, "in");
        Assert.Equal(expected, string.Join(' ', runner.Calls[0].Args));
    }

    [Fact]
    public async Task Output_converted_to_file_line_ending()
    {
        var runner = new FakeRunner { Script = _ => new ProcessResult(0, "a\nb\n", "", false) };
        var fmt = new ExternalFormatters(runner, UnixEnv("/bin", "/bin/gofmt"));
        var tool = (await fmt.ForFileAsync("/p/a.go"))!;
        var r = await fmt.RunAsync(tool, "/p/a.go", "a\r\nb\r\n");
        Assert.Equal("a\r\nb\r\n", r.Text);
        var lf = await fmt.RunAsync(tool, "/p/a.go", "a\nb");
        Assert.Equal("a\nb\n", lf.Text);
    }

    [Fact]
    public async Task Timeout_is_reported_and_text_unchanged()
    {
        var runner = new FakeRunner { Script = _ => new ProcessResult(-1, "", "", true) };
        var fmt = new ExternalFormatters(runner, UnixEnv("/bin", "/bin/gofmt"));
        var tool = (await fmt.ForFileAsync("/p/a.go"))!;
        var r = await fmt.RunAsync(tool, "/p/a.go", "x");
        Assert.False(r.IsOk);
        Assert.Contains("gofmt", r.Error);
        Assert.Contains("10", r.Error);
    }

    [Fact]
    public async Task Nonzero_exit_reports_first_stderr_lines()
    {
        var stderr = string.Join("\n", Enumerable.Range(1, 8).Select(i => "err" + i));
        var runner = new FakeRunner { Script = _ => new ProcessResult(2, "", stderr + "\n", false) };
        var fmt = new ExternalFormatters(runner, UnixEnv("/bin", "/bin/gofmt"));
        var tool = (await fmt.ForFileAsync("/p/a.go"))!;
        var r = await fmt.RunAsync(tool, "/p/a.go", "x");
        Assert.False(r.IsOk);
        Assert.Contains("gofmt couldn't format this file:", r.Error);
        Assert.Contains("err5", r.Error);
        Assert.DoesNotContain("err6", r.Error);
    }

    [Fact]
    public async Task Nonzero_exit_falls_back_to_stdout_when_stderr_empty()
    {
        var runner = new FakeRunner { Script = _ => new ProcessResult(1, "bad syntax\n", "  \n", false) };
        var fmt = new ExternalFormatters(runner, UnixEnv("/bin", "/bin/gofmt"));
        var tool = (await fmt.ForFileAsync("/p/a.go"))!;
        var r = await fmt.RunAsync(tool, "/p/a.go", "x");
        Assert.Contains("bad syntax", r.Error);
    }

    [Fact]
    public async Task Empty_output_for_nonempty_file_is_failure()
    {
        var runner = new FakeRunner { Script = _ => new ProcessResult(0, "", "", false) };
        var fmt = new ExternalFormatters(runner, UnixEnv("/bin", "/bin/gofmt"));
        var tool = (await fmt.ForFileAsync("/p/a.go"))!;
        Assert.False((await fmt.RunAsync(tool, "/p/a.go", "package a")).IsOk);
        Assert.True((await fmt.RunAsync(tool, "/p/a.go", "")).IsOk);
    }

    [Fact]
    public async Task ProcessRunner_runs_dotnet_version()
    {
        var r = await new ProcessRunner().RunAsync("dotnet", ["--version"], Environment.CurrentDirectory, null, TimeSpan.FromSeconds(30));
        Assert.Equal(0, r.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(r.StdOut));
    }

    [Fact]
    public async Task ProcessRunner_times_out()
    {
        var r = await new ProcessRunner().RunAsync("dotnet", ["--info"], Environment.CurrentDirectory, null, TimeSpan.FromMilliseconds(1));
        Assert.True(r.TimedOut);
    }

    [Fact]
    public async Task ProcessRunner_missing_executable_is_a_failed_result()
    {
        var r = await new ProcessRunner().RunAsync("no-such-tool-xyz", [], Environment.CurrentDirectory, null, TimeSpan.FromSeconds(5));
        Assert.Equal(-1, r.ExitCode);
        Assert.False(string.IsNullOrEmpty(r.StdErr));
    }
}
