using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DeveloperTools.Services;

/// <summary>Outcome of a finished (or killed) process. A process that could not start has ExitCode -1 and the reason in StdErr.</summary>
public sealed record ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);

public interface IProcessRunner
{
    /// <summary>
    /// Runs a program with the arguments as a list (never a command string) and optional text on stdin.
    /// A timeout kills the process tree and returns <c>TimedOut = true</c>. Cancelling through
    /// <paramref name="ct"/> also kills the tree, then throws <see cref="OperationCanceledException"/>.
    /// </summary>
    Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, string workingDirectory,
        string? stdin, TimeSpan timeout, CancellationToken ct = default);
}

/// <summary>Starts real processes (desktop only; in the browser every start fails with a failed result).</summary>
public sealed class ProcessRunner : IProcessRunner
{
    // No BOM: a byte order mark on stdin breaks several formatters.
    private static readonly UTF8Encoding Utf8 = new(false);

    public async Task<ProcessResult> RunAsync(string exe, IReadOnlyList<string> args, string workingDirectory,
        string? stdin, TimeSpan timeout, CancellationToken ct = default)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };
        if (!string.IsNullOrEmpty(workingDirectory)) info.WorkingDirectory = workingDirectory;
        foreach (var a in args) info.ArgumentList.Add(a);

        Process process;
        try
        {
            var started = Process.Start(info);
            if (started is null) return new ProcessResult(-1, "", "Could not start " + exe, false);
            process = started;
        }
        catch (Exception e) when (e is Win32Exception or PlatformNotSupportedException or InvalidOperationException or IOException)
        {
            return new ProcessResult(-1, "", e.Message, false);
        }

        using (process)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);

            // Read both pipes while writing stdin, otherwise a big file can fill a pipe and deadlock.
            var outTask = process.StandardOutput.ReadToEndAsync();
            var errTask = process.StandardError.ReadToEndAsync();
            try
            {
                if (stdin is not null) await process.StandardInput.WriteAsync(stdin.AsMemory(), limit.Token);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // The tool exited before reading everything; its exit code and output tell the story.
            }
            catch (OperationCanceledException) { }

            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception) { }
                try { await process.WaitForExitAsync(CancellationToken.None); } catch (Exception) { }
                if (ct.IsCancellationRequested) throw;
                return new ProcessResult(-1, await Safe(outTask), await Safe(errTask), true);
            }

            return new ProcessResult(process.ExitCode, await outTask, await errTask, false);
        }
    }

    private static async Task<string> Safe(Task<string> read)
    {
        try { return await read; }
        catch (Exception) { return ""; }
    }
}
