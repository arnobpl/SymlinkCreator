namespace SymlinkCreator.Application.Core;

public sealed record SymlinkOperationResult(
    SymlinkPlan Plan,
    string? RetainedScriptPath,
    ProcessExecutionResult ProcessResult);

public sealed class SymlinkOperationService : ISymlinkOperationService
{
    private const int PrivilegeNotHeldHResult = unchecked((int)0x80070522); // ERROR_PRIVILEGE_NOT_HELD (1314)
    private readonly ISymlinkPlanner _planner;
    private readonly ISymlinkScriptGenerator _scriptGenerator;
    private readonly ScriptWorkspace _workspace;
    private readonly IPrivilegedProcessRunner _processRunner;
    private readonly Action<SymlinkEntry> _createSymbolicLink;

    public SymlinkOperationService(
        ISymlinkPlanner planner,
        ISymlinkScriptGenerator scriptGenerator,
        ScriptWorkspace workspace,
        IPrivilegedProcessRunner processRunner)
        : this(planner, scriptGenerator, workspace, processRunner, CreateSymbolicLink)
    {
    }

    internal SymlinkOperationService(
        ISymlinkPlanner planner,
        ISymlinkScriptGenerator scriptGenerator,
        ScriptWorkspace workspace,
        IPrivilegedProcessRunner processRunner,
        Action<SymlinkEntry> createSymbolicLink)
    {
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _scriptGenerator = scriptGenerator ?? throw new ArgumentNullException(nameof(scriptGenerator));
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _createSymbolicLink = createSymbolicLink ?? throw new ArgumentNullException(nameof(createSymbolicLink));
    }

    public async Task<SymlinkOperationResult> ExecuteAsync(
        SymlinkRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        SymlinkPlan plan = await Task.Run(
            () => _planner.CreatePlan(request.SourcePaths, request.DestinationDirectory, request.UseRelativePath),
            cancellationToken);
        string? retainedScriptPath = request.RetainScriptFile
            ? await WriteScriptAsync(plan, retainScript: true, cancellationToken)
            : null;

        int createdCount = await Task.Run(
            () => CreateWithoutElevation(plan, cancellationToken),
            cancellationToken);
        if (createdCount == plan.Entries.Count)
        {
            return new SymlinkOperationResult(plan, retainedScriptPath, new ProcessExecutionResult(0, string.Empty));
        }

        // Entries created before the privilege error are already on disk. Only run the remaining batch.
        ProcessExecutionResult result = await CreateWithElevationAsync(plan, createdCount, retainedScriptPath, cancellationToken);
        return new SymlinkOperationResult(plan, retainedScriptPath, result);
    }

    private int CreateWithoutElevation(SymlinkPlan plan, CancellationToken cancellationToken)
    {
        for (int index = 0; index < plan.Entries.Count; index++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                if (index > 0)
                {
                    throw CreatePartialCancellation(index, plan.Entries.Count);
                }

                cancellationToken.ThrowIfCancellationRequested();
            }

            SymlinkEntry entry = plan.Entries[index];
            try
            {
                _createSymbolicLink(entry);
            }
            catch (IOException exception) when (exception.HResult == PrivilegeNotHeldHResult)
            {
                return index;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new SymlinkExecutionException(
                    exception.Message,
                    GetErrorCode(exception),
                    wasCancelled: false,
                    entry.LinkPath,
                    new SymlinkScriptProgress(index, index),
                    plan.Entries.Count);
            }
        }

        return plan.Entries.Count;
    }

    private async Task<ProcessExecutionResult> CreateWithElevationAsync(
        SymlinkPlan plan,
        int createdCount,
        string? retainedScriptPath,
        CancellationToken cancellationToken)
    {
        SymlinkPlan remainingPlan = createdCount == 0
            ? plan
            : plan with { Entries = [.. plan.Entries.Skip(createdCount)] };
        string? scriptPath = createdCount == 0 ? retainedScriptPath : null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            scriptPath ??= await WriteScriptAsync(remainingPlan, retainScript: false, cancellationToken);
            ProcessExecutionResult rawProcessResult = await _processRunner.RunAsync(
                scriptPath,
                cancellationToken);
            (string standardError, SymlinkScriptProgress progress) = SymlinkScriptProgressParser.Parse(
                rawProcessResult.ExitCode,
                rawProcessResult.StandardError,
                remainingPlan.Entries.Count);
            if (rawProcessResult.ExitCode == 0)
            {
                return rawProcessResult with { StandardError = standardError };
            }

            string? standardErrorReadError = rawProcessResult.StandardErrorReadError;
            // Cancellation can stop the batch after mklink succeeds but before its success marker.
            bool isIncomplete = standardErrorReadError is not null ||
                (rawProcessResult.WasCancelled && progress.FailedEntryIndex is not null);
            int? failedIndex = isIncomplete ? null : progress.FailedEntryIndex + createdCount;
            int? successfulCount = standardErrorReadError is not null
                ? createdCount
                : progress.SuccessfulEntryCount + createdCount;
            if (successfulCount is null && createdCount > 0)
            {
                successfulCount = createdCount;
            }

            throw new SymlinkExecutionException(
                standardErrorReadError ?? standardError,
                rawProcessResult.ExitCode,
                rawProcessResult.WasCancelled,
                !rawProcessResult.WasCancelled && failedIndex is int index ? plan.Entries[index].LinkPath : null,
                new SymlinkScriptProgress(failedIndex, successfulCount) { IsIncomplete = isIncomplete },
                plan.Entries.Count);
        }
        catch (OperationCanceledException) when (createdCount > 0 && cancellationToken.IsCancellationRequested)
        {
            throw CreatePartialCancellation(createdCount, plan.Entries.Count);
        }
        catch (Exception exception) when (createdCount > 0 && scriptPath is null &&
            exception is IOException or UnauthorizedAccessException)
        {
            throw new SymlinkExecutionException(
                exception.Message,
                GetErrorCode(exception),
                wasCancelled: false,
                progress: new SymlinkScriptProgress(SuccessfulEntryCount: createdCount),
                totalEntryCount: plan.Entries.Count);
        }
        finally
        {
            if (scriptPath is not null && scriptPath != retainedScriptPath)
            {
                ScriptWorkspace.TryDeleteTemporaryFile(scriptPath);
            }
        }
    }

    private async Task<string> WriteScriptAsync(
        SymlinkPlan plan,
        bool retainScript,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string script = _scriptGenerator.Generate(plan);
        string scriptPath = _workspace.CreateScriptPath(retainScript);
        try
        {
            await _workspace.WriteScriptAsync(scriptPath, script, cancellationToken);
            return scriptPath;
        }
        catch
        {
            ScriptWorkspace.TryDeleteTemporaryFile(scriptPath);
            throw;
        }
    }

    private static SymlinkExecutionException CreatePartialCancellation(int createdCount, int totalEntryCount)
        => new(string.Empty, -1, wasCancelled: true,
            progress: new SymlinkScriptProgress(SuccessfulEntryCount: createdCount),
            totalEntryCount: totalEntryCount);

    private static int GetErrorCode(Exception exception)
    {
        // Show the original Win32 code for HRESULT_FROM_WIN32 errors.
        int code = exception.HResult;
        return unchecked((uint)code) >> 16 == 0x8007 ? code & 0xFFFF : code;
    }

    private static void CreateSymbolicLink(SymlinkEntry entry)
    {
        if (entry.IsDirectory)
        {
            _ = Directory.CreateSymbolicLink(entry.LinkPath, entry.TargetPath);
        }
        else
        {
            _ = File.CreateSymbolicLink(entry.LinkPath, entry.TargetPath);
        }
    }
}
