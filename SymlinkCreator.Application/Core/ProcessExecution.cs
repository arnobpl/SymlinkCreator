using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace SymlinkCreator.Application.Core;

public sealed record ProcessExecutionResult(
    int ExitCode,
    string StandardError,
    bool WasCancelled = false)
{
    public const string CancellationMessage = "The elevation request was canceled.";

    public string? StandardErrorReadError { get; init; }
}

public interface IPrivilegedProcessRunner
{
    public Task<ProcessExecutionResult> RunAsync(
        string scriptPath,
        CancellationToken cancellationToken);
}

public sealed class ElevatedScriptRunner(ScriptWorkspace workspace) : IPrivilegedProcessRunner
{
    private const int ErrorCancelled = 1223;
    private readonly ScriptWorkspace _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));

    public async Task<ProcessExecutionResult> RunAsync(
        string scriptPath,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptPath);

        if (cancellationToken.IsCancellationRequested)
        {
            return CreateCancelledResult();
        }

        // "runas" requires shell execution, so standard-error cannot be redirected
        // through ProcessStartInfo. The temporary elevated batch wrapper performs
        // that redirection and forwards the generated script's exit code.
        string? wrapperPath = null;
        string? standardErrorPath = null;
        Process? process = null;

        try
        {
            wrapperPath = _workspace.CreateTemporaryPath("_wrapper.cmd");
            standardErrorPath = _workspace.CreateTemporaryPath("_stderr.txt");
            // The wrapper selects code page 65001 explicitly; omit a UTF-8 BOM so cmd.exe
            // sees the first batch command exactly as emitted.
            await File.WriteAllTextAsync(
                standardErrorPath,
                string.Empty,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken);
            await File.WriteAllTextAsync(
                wrapperPath,
                CreateWrapperScript(scriptPath, standardErrorPath),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            process = Process.Start(new ProcessStartInfo
            {
                FileName = wrapperPath,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = _workspace.RootDirectory
            });

            if (process is null)
            {
                return new ProcessExecutionResult(-1, "The elevated script process could not be started.");
            }

            // If cancellation interrupts the wait, the catch block stops the elevated child
            // before the per-run wrapper files are removed in finally.
            await process.WaitForExitAsync(cancellationToken);

            return await ReadExecutionResultAsync(process, standardErrorPath);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (process is null)
            {
                return CreateCancelledResult();
            }

            ProcessTerminationResult termination = await StopProcessAsync(process);
            ProcessExecutionResult actualResult = await ReadExecutionResultAsync(process, standardErrorPath!);
            return termination == ProcessTerminationResult.Killed
                ? actualResult with { ExitCode = -1, WasCancelled = true }
                : actualResult;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return CreateCancelledResult();
        }
        catch (Exception ex) when (process is null && ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            // Setup or launch failed before the elevated batch could create any links.
            int errorCode = ex is Win32Exception win32Exception ? win32Exception.NativeErrorCode : ex.HResult;
            return new ProcessExecutionResult(errorCode, ex.Message);
        }
        finally
        {
            process?.Dispose();
            if (wrapperPath is not null)
            {
                ScriptWorkspace.TryDeleteTemporaryFile(wrapperPath);
            }

            if (standardErrorPath is not null)
            {
                ScriptWorkspace.TryDeleteTemporaryFile(standardErrorPath);
            }
        }
    }

    private static ProcessExecutionResult CreateCancelledResult()
    {
        return new ProcessExecutionResult(
            -1,
            ProcessExecutionResult.CancellationMessage,
            WasCancelled: true);
    }

    private enum ProcessTerminationResult
    {
        AlreadyExited,
        Killed,
        StopFailed
    }

    internal static async Task<ProcessExecutionResult> ReadExecutionResultAsync(Process process, string standardErrorPath)
    {
        int exitCode = process.ExitCode;
        try
        {
            return new ProcessExecutionResult(exitCode, await File.ReadAllTextAsync(standardErrorPath));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The batch has already exited. Losing its diagnostics does not change the exit code.
            return new ProcessExecutionResult(exitCode, string.Empty)
            {
                StandardErrorReadError = exception.Message,
            };
        }
    }

    private static async Task<ProcessTerminationResult> StopProcessAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                // Cleanup must not be canceled with the caller's token; otherwise the child
                // could remain running after RunAsync has reported cancellation.
                await process.WaitForExitAsync(CancellationToken.None);
                return ProcessTerminationResult.Killed;
            }

            return ProcessTerminationResult.AlreadyExited;
        }
        catch (InvalidOperationException)
        {
            // The process can exit between HasExited and Kill.
            return ProcessTerminationResult.AlreadyExited;
        }
        catch (Win32Exception)
        {
            // A non-elevated caller may not be allowed to terminate an elevated process.
            // The process must finish before the wrapper and stderr files are deleted; otherwise
            // the still-running elevated child can fail to read its script or write its stderr.
            await WaitForExitBeforeCleanupAsync(process);
            return ProcessTerminationResult.StopFailed;
        }
    }

    private static async Task WaitForExitBeforeCleanupAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync(CancellationToken.None);
        }
        catch (InvalidOperationException)
        {
            // The process can exit or lose its handle between the failed Kill and this wait.
        }
    }

    internal static string CreateWrapperScript(string scriptPath, string standardErrorPath)
    {
        return string.Join(
            Environment.NewLine,
            "@echo off",
            "setlocal DisableDelayedExpansion",
            "chcp 65001 >NUL",
            // Invoke the generated batch directly. CALL performs another expansion pass, and
            // redirection is unsupported on CALL commands; direct invocation also makes the
            // generated script's exit code the wrapper process's exit code.
            $"{Quote(scriptPath)} 2> {Quote(standardErrorPath)}",
            string.Empty);
    }

    private static string Quote(string path)
    {
        return BatchScriptSyntax.TryQuote(path, out string quotedPath)
            ? quotedPath
            : throw new ArgumentException("A batch path contains invalid characters.", nameof(path));
    }
}
