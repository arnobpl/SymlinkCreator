namespace SymlinkCreator.Tests;

[TestClass]
public sealed class SymlinkOperationServiceTests
{
    private const int PrivilegeNotHeld = unchecked((int)0x80070522);

    [TestMethod]
    public void TryDeleteTemporaryFileLeavesLockedFileWithoutThrowing()
    {
        using var temporary = TemporaryDirectory.Create();
        string filePath = temporary.CreateFile("locked.tmp");
        using var lockStream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.None);

        Assert.IsFalse(ScriptWorkspace.TryDeleteTemporaryFile(filePath));

        Assert.IsTrue(File.Exists(filePath));
    }

    [TestMethod]
    public async Task ExecuteDeletesGeneratedScriptWhenRetentionIsDisabled()
    {
        using var temporary = TemporaryDirectory.Create();
        string sourcePath = temporary.CreateFile("source.txt");
        string destinationDirectory = temporary.CreateDirectory("destination");
        var runner = new FakeProcessRunner(new ProcessExecutionResult(0, string.Empty));
        SymlinkOperationService service = CreateService(temporary, runner);

        SymlinkOperationResult result = await service.ExecuteAsync(new SymlinkRequest(
            new[] { sourcePath },
            destinationDirectory,
            RetainScriptFile: false),
            CancellationToken.None);

        Assert.IsNull(result.RetainedScriptPath);
        Assert.HasCount(1, runner.Paths);
        Assert.IsFalse(File.Exists(runner.Paths.Single()));
        Assert.Contains("mklink", runner.Scripts.Single());
    }

    [TestMethod]
    public async Task ExecuteRetainsGeneratedScriptWhenRequested()
    {
        using var temporary = TemporaryDirectory.Create();
        string sourcePath = temporary.CreateFile("source.txt");
        string destinationDirectory = temporary.CreateDirectory("destination");
        var runner = new FakeProcessRunner(new ProcessExecutionResult(0, string.Empty));
        SymlinkOperationService service = CreateService(temporary, runner);

        SymlinkOperationResult result = await service.ExecuteAsync(new SymlinkRequest(
            new[] { sourcePath },
            destinationDirectory,
            RetainScriptFile: true),
            CancellationToken.None);

        Assert.IsTrue(File.Exists(result.RetainedScriptPath));
        Assert.StartsWith(Path.Combine(temporary.Root, "desktop"), result.RetainedScriptPath);
        Assert.AreEqual(runner.Scripts.Single(), File.ReadAllText(result.RetainedScriptPath));
        ScriptWorkspace.TryDeleteTemporaryFile(result.RetainedScriptPath);
    }

    [TestMethod]
    public async Task ExecuteForwardsCancellationTokenToProcessRunner()
    {
        using var temporary = TemporaryDirectory.Create();
        string sourcePath = temporary.CreateFile("source.txt");
        string destinationDirectory = temporary.CreateDirectory("destination");
        var runner = new FakeProcessRunner(new ProcessExecutionResult(0, string.Empty));
        SymlinkOperationService service = CreateService(temporary, runner);
        using var cancellation = new CancellationTokenSource();

        await service.ExecuteAsync(
            new SymlinkRequest(new[] { sourcePath }, destinationDirectory),
            cancellation.Token);

        Assert.AreEqual(cancellation.Token, runner.LastCancellationToken);
    }

    [TestMethod]
    public async Task ExecuteMapsCancellationProgressAndCleansUpNonRetainedScript()
    {
        using var temporary = TemporaryDirectory.Create();
        string sourcePath = temporary.CreateFile("source.txt");
        string destinationDirectory = temporary.CreateDirectory("destination");
        var runner = new FakeProcessRunner(new ProcessExecutionResult(
            -1,
            string.Join(
                Environment.NewLine,
                $"{SymlinkScriptProgressParser.EntryAttemptPrefix}1",
                $"{SymlinkScriptProgressParser.EntrySuccessPrefix}1"),
            WasCancelled: true));
        SymlinkOperationService service = CreateService(temporary, runner);

        SymlinkExecutionException exception = await Assert.ThrowsExactlyAsync<SymlinkExecutionException>(() =>
            service.ExecuteAsync(
                new SymlinkRequest(new[] { sourcePath }, destinationDirectory),
                CancellationToken.None));

        Assert.IsTrue(exception.WasCancelled);
        Assert.AreEqual(1, exception.Progress.SuccessfulEntryCount);
        Assert.AreEqual(1, exception.TotalEntryCount);
        Assert.AreEqual(string.Empty, exception.StandardError);
        Assert.IsFalse(File.Exists(runner.Paths.Single()));
    }

    [TestMethod]
    public async Task ExecuteParsesFailedLinkAndPartialSuccess()
    {
        using var temporary = TemporaryDirectory.Create();
        string firstSourcePath = temporary.CreateFile("first.txt");
        string secondSourcePath = temporary.CreateFile("second.txt");
        string destinationDirectory = temporary.CreateDirectory("destination");
        var runner = new FakeProcessRunner(new ProcessExecutionResult(
            7,
            string.Join(
                Environment.NewLine,
                $"{SymlinkScriptProgressParser.EntryAttemptPrefix}1",
                $"{SymlinkScriptProgressParser.EntrySuccessPrefix}1",
                $"{SymlinkScriptProgressParser.EntryAttemptPrefix}2",
                "target already exists")));
        SymlinkOperationService service = CreateService(temporary, runner);

        SymlinkExecutionException exception = await Assert.ThrowsExactlyAsync<SymlinkExecutionException>(() =>
            service.ExecuteAsync(
                new SymlinkRequest(new[] { firstSourcePath, secondSourcePath }, destinationDirectory),
                CancellationToken.None));

        Assert.AreEqual(Path.Combine(destinationDirectory, "second.txt"), exception.FailedLinkPath);
        Assert.AreEqual(1, exception.Progress.SuccessfulEntryCount);
        Assert.AreEqual(2, exception.TotalEntryCount);
        Assert.Contains("target already exists", exception.StandardError);
    }

    [TestMethod]
    public async Task ExecuteMapsNonZeroExitAndIncludesStandardError()
    {
        using var temporary = TemporaryDirectory.Create();
        string sourcePath = temporary.CreateFile("source.txt");
        string destinationDirectory = temporary.CreateDirectory("destination");
        var runner = new FakeProcessRunner(new ProcessExecutionResult(7, "target already exists"));
        SymlinkOperationService service = CreateService(temporary, runner);

        SymlinkExecutionException exception = await Assert.ThrowsExactlyAsync<SymlinkExecutionException>(() =>
            service.ExecuteAsync(
                new SymlinkRequest(new[] { sourcePath }, destinationDirectory),
                CancellationToken.None));

        Assert.AreEqual(7, exception.ExitCode);
        Assert.Contains("target already exists", exception.Message);
        Assert.IsFalse(File.Exists(runner.Paths.Single()));
    }

    [TestMethod]
    public async Task ExecuteCreatesAllLinksNativelyWithoutScriptsOrElevation()
    {
        using var temporary = TemporaryDirectory.Create();
        string file = temporary.CreateFile("source.txt");
        string directory = temporary.CreateDirectory("source");
        string destination = temporary.CreateDirectory("destination");
        var runner = new FakeProcessRunner(new ProcessExecutionResult(0, string.Empty));
        var nativeEntries = new List<SymlinkEntry>();
        SymlinkOperationService service = CreateService(temporary, runner, nativeEntries.Add);

        SymlinkOperationResult result = await service.ExecuteAsync(
            new SymlinkRequest([file, directory], destination),
            CancellationToken.None);

        Assert.AreSequenceEqual(result.Plan.Entries, nativeEntries);
        Assert.IsFalse(nativeEntries[0].IsDirectory);
        Assert.IsTrue(nativeEntries[1].IsDirectory);
        Assert.AreEqual(0, result.ProcessResult.ExitCode);
        Assert.IsNull(result.RetainedScriptPath);
        Assert.IsEmpty(runner.Paths);
        Assert.IsFalse(Directory.Exists(Path.Combine(temporary.Root, "scripts")));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ExecuteUsesNativeLinksWhenWindowsPermitsAndFallsBackOtherwise(bool useRelativePath)
    {
        using var temporary = TemporaryDirectory.Create();
        string sourceFile = temporary.CreateFile("source.txt", "file contents");
        string sourceDirectory = temporary.CreateDirectory("source");
        _ = temporary.CreateFile(Path.Combine("source", "nested.txt"), "nested file contents");
        string destination = temporary.CreateDirectory("destination");
        bool canCreateNativeLink = CanCreateNativeFileLink(sourceFile, destination);
        var runner = new FakeProcessRunner(new ProcessExecutionResult(0, string.Empty));
        var service = new SymlinkOperationService(
            new SymlinkPlanner(),
            new SymlinkScriptGenerator(),
            CreateWorkspace(temporary),
            runner);

        SymlinkOperationResult result = await service.ExecuteAsync(
            new SymlinkRequest([sourceFile, sourceDirectory], destination, UseRelativePath: useRelativePath),
            CancellationToken.None);

        SymlinkEntry fileEntry = result.Plan.Entries[0];
        SymlinkEntry directoryEntry = result.Plan.Entries[1];
        if (!canCreateNativeLink)
        {
            Assert.AreEqual(new SymlinkScriptGenerator().Generate(result.Plan), runner.Scripts.Single());
            Assert.IsFalse(File.Exists(runner.Paths.Single()));
            Assert.IsFalse(File.Exists(fileEntry.LinkPath));
            Assert.IsFalse(Directory.Exists(directoryEntry.LinkPath));
            return;
        }

        Assert.IsEmpty(runner.Paths);
        Assert.AreEqual(fileEntry.TargetPath, new FileInfo(fileEntry.LinkPath).LinkTarget);
        Assert.AreEqual(directoryEntry.TargetPath, new DirectoryInfo(directoryEntry.LinkPath).LinkTarget);
        Assert.AreEqual("file contents", File.ReadAllText(fileEntry.LinkPath));
        Assert.AreEqual("nested file contents", File.ReadAllText(Path.Combine(directoryEntry.LinkPath, "nested.txt")));
    }

    [TestMethod]
    public async Task ExecuteRetainsFullScriptWithoutElevationWhenNativeCreationSucceeds()
    {
        using var temporary = TemporaryDirectory.Create();
        string source = temporary.CreateFile("source.txt");
        string destination = temporary.CreateDirectory("destination");
        var runner = new FakeProcessRunner(new ProcessExecutionResult(0, string.Empty));
        var nativeEntries = new List<SymlinkEntry>();
        SymlinkOperationService service = CreateService(temporary, runner, nativeEntries.Add);

        SymlinkOperationResult result = await service.ExecuteAsync(
            new SymlinkRequest([source], destination, RetainScriptFile: true),
            CancellationToken.None);

        Assert.AreEqual(result.Plan.Entries.Single(), nativeEntries.Single());
        Assert.IsTrue(File.Exists(result.RetainedScriptPath));
        Assert.StartsWith(Path.Combine(temporary.Root, "desktop"), result.RetainedScriptPath);
        Assert.AreEqual(
            new SymlinkScriptGenerator().Generate(result.Plan),
            File.ReadAllText(result.RetainedScriptPath));
        Assert.IsEmpty(runner.Paths);
    }

    [TestMethod]
    public async Task ExecuteReportsNativeAccessDeniedWithPartialProgressWithoutElevation()
    {
        using var temporary = TemporaryDirectory.Create();
        string first = temporary.CreateFile("first.txt");
        string second = temporary.CreateFile("second.txt");
        string third = temporary.CreateFile("third.txt");
        string destination = temporary.CreateDirectory("destination");
        var runner = new FakeProcessRunner(new ProcessExecutionResult(0, string.Empty));
        var attemptedSources = new List<string>();
        SymlinkOperationService service = CreateService(temporary, runner, entry =>
        {
            attemptedSources.Add(entry.SourcePath);
            if (entry.SourcePath == second)
            {
                throw new UnauthorizedAccessException("Access denied to the second link.");
            }
        });

        SymlinkExecutionException exception = await Assert.ThrowsExactlyAsync<SymlinkExecutionException>(() =>
            service.ExecuteAsync(new SymlinkRequest([first, second, third], destination), CancellationToken.None));

        Assert.AreSequenceEqual(new[] { first, second }, attemptedSources);
        Assert.AreEqual(Path.Combine(destination, "second.txt"), exception.FailedLinkPath);
        Assert.AreEqual(1, exception.Progress.FailedEntryIndex);
        Assert.AreEqual(1, exception.Progress.SuccessfulEntryCount);
        Assert.AreEqual(3, exception.TotalEntryCount);
        Assert.Contains("Access denied to the second link.", exception.StandardError);
        Assert.IsEmpty(runner.Paths);
    }

    [TestMethod]
    public async Task ExecuteElevatesOnlyRemainingEntriesAndRetainsFullScript()
    {
        using var temporary = TemporaryDirectory.Create();
        string first = temporary.CreateFile("first.txt");
        string second = temporary.CreateFile("second.txt");
        string third = temporary.CreateFile("third.txt");
        string destination = temporary.CreateDirectory("destination");
        var runner = new FakeProcessRunner(new ProcessExecutionResult(
            7,
            string.Join(
                Environment.NewLine,
                $"{SymlinkScriptProgressParser.EntryAttemptPrefix}1",
                $"{SymlinkScriptProgressParser.EntrySuccessPrefix}1",
                $"{SymlinkScriptProgressParser.EntryAttemptPrefix}2",
                "target already exists")));
        var attemptedSources = new List<string>();
        SymlinkOperationService service = CreateService(temporary, runner, entry =>
        {
            attemptedSources.Add(entry.SourcePath);
            if (entry.SourcePath == second)
            {
                ThrowPrivilegeNotHeld(entry);
            }
        });

        SymlinkExecutionException exception = await Assert.ThrowsExactlyAsync<SymlinkExecutionException>(() =>
            service.ExecuteAsync(
                new SymlinkRequest([first, second, third], destination, RetainScriptFile: true),
                CancellationToken.None));

        Assert.AreSequenceEqual(new[] { first, second }, attemptedSources);
        Assert.AreEqual(Path.Combine(destination, "third.txt"), exception.FailedLinkPath);
        Assert.AreEqual(2, exception.Progress.FailedEntryIndex);
        Assert.AreEqual(2, exception.Progress.SuccessfulEntryCount);
        Assert.AreEqual(3, exception.TotalEntryCount);
        Assert.AreEqual("target already exists", exception.StandardError);

        string retainedScriptPath = Directory.GetFiles(Path.Combine(temporary.Root, "desktop")).Single();
        SymlinkPlan fullPlan = new SymlinkPlanner().CreatePlan([first, second, third], destination, useRelativePath: true);
        var generator = new SymlinkScriptGenerator();
        Assert.AreEqual(generator.Generate(fullPlan), File.ReadAllText(retainedScriptPath));
        SymlinkPlan suffixPlan = fullPlan with { Entries = fullPlan.Entries.Skip(1).ToArray() };
        Assert.AreEqual(generator.Generate(suffixPlan), runner.Scripts.Single());
        Assert.IsFalse(File.Exists(runner.Paths.Single()));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ExecuteRetainsNativeProgressWhenElevatedScriptDoesNotStart(bool wasCancelled)
    {
        using var temporary = TemporaryDirectory.Create();
        string first = temporary.CreateFile("first.txt");
        string second = temporary.CreateFile("second.txt");
        string destination = temporary.CreateDirectory("destination");
        var runner = new FakeProcessRunner(wasCancelled
            ? new ProcessExecutionResult(-1, ProcessExecutionResult.CancellationMessage, WasCancelled: true)
            : new ProcessExecutionResult(1260, "Elevation was blocked by policy."));
        SymlinkOperationService service = CreateService(temporary, runner, entry =>
        {
            if (entry.SourcePath == second)
            {
                ThrowPrivilegeNotHeld(entry);
            }
        });

        SymlinkExecutionException exception = await Assert.ThrowsExactlyAsync<SymlinkExecutionException>(() =>
            service.ExecuteAsync(new SymlinkRequest([first, second], destination), CancellationToken.None));

        Assert.AreEqual(wasCancelled, exception.WasCancelled);
        Assert.IsNull(exception.FailedLinkPath);
        Assert.IsFalse(exception.Progress.IsIncomplete);
        Assert.AreEqual(1, exception.Progress.SuccessfulEntryCount);
        Assert.AreEqual(2, exception.TotalEntryCount);
        Assert.IsFalse(File.Exists(runner.Paths.Single()));
    }

    [TestMethod]
    public async Task ExecuteReportsConfirmedLinksWhenElevatedCancellationInterruptsAnEntry()
    {
        using var temporary = TemporaryDirectory.Create();
        string first = temporary.CreateFile("first.txt");
        string second = temporary.CreateFile("second.txt");
        string third = temporary.CreateFile("third.txt");
        string destination = temporary.CreateDirectory("destination");
        var runner = new FakeProcessRunner(new ProcessExecutionResult(
            -1,
            string.Join(
                Environment.NewLine,
                $"{SymlinkScriptProgressParser.EntryAttemptPrefix}1",
                $"{SymlinkScriptProgressParser.EntrySuccessPrefix}1",
                $"{SymlinkScriptProgressParser.EntryAttemptPrefix}2"),
            WasCancelled: true));
        SymlinkOperationService service = CreateService(temporary, runner, entry =>
        {
            if (entry.SourcePath == second)
            {
                ThrowPrivilegeNotHeld(entry);
            }
        });

        SymlinkExecutionException exception = await Assert.ThrowsExactlyAsync<SymlinkExecutionException>(() =>
            service.ExecuteAsync(new SymlinkRequest([first, second, third], destination), CancellationToken.None));

        Assert.IsTrue(exception.WasCancelled);
        Assert.IsNull(exception.FailedLinkPath);
        Assert.IsNull(exception.Progress.FailedEntryIndex);
        Assert.IsTrue(exception.Progress.IsIncomplete);
        Assert.AreEqual(2, exception.Progress.SuccessfulEntryCount);
        Assert.AreEqual(3, exception.TotalEntryCount);
    }

    [TestMethod]
    [DataRow(0, 7, false)]
    [DataRow(1, 7, false)]
    [DataRow(1, -1, true)]
    public async Task ExecuteReportsOnlyConfirmedProgressWhenElevatedStandardErrorIsUnavailable(
        int nativeCount,
        int exitCode,
        bool wasCancelled)
    {
        using var temporary = TemporaryDirectory.Create();
        string first = temporary.CreateFile("first.txt");
        string second = temporary.CreateFile("second.txt");
        string destination = temporary.CreateDirectory("destination");
        const string diagnostic = "Could not read captured standard error.";
        var runner = new FakeProcessRunner(new ProcessExecutionResult(exitCode, string.Empty, wasCancelled)
        {
            StandardErrorReadError = diagnostic
        });
        SymlinkOperationService service = CreateService(temporary, runner, entry =>
        {
            if (nativeCount == 0 || entry.SourcePath == second)
            {
                ThrowPrivilegeNotHeld(entry);
            }
        });

        SymlinkExecutionException exception = await Assert.ThrowsExactlyAsync<SymlinkExecutionException>(() =>
            service.ExecuteAsync(new SymlinkRequest([first, second], destination), CancellationToken.None));

        Assert.AreEqual(exitCode, exception.ExitCode);
        Assert.AreEqual(wasCancelled, exception.WasCancelled);
        Assert.IsNull(exception.FailedLinkPath);
        Assert.IsNull(exception.Progress.FailedEntryIndex);
        Assert.IsTrue(exception.Progress.IsIncomplete);
        Assert.AreEqual(nativeCount, exception.Progress.SuccessfulEntryCount);
        Assert.AreEqual(2, exception.TotalEntryCount);
        if (!wasCancelled)
        {
            Assert.AreEqual(diagnostic, exception.StandardError);
        }
    }

    [TestMethod]
    public async Task ExecuteAcceptsSuccessfulExitWhenElevatedStandardErrorIsUnavailable()
    {
        using var temporary = TemporaryDirectory.Create();
        string source = temporary.CreateFile("source.txt");
        string destination = temporary.CreateDirectory("destination");
        var runner = new FakeProcessRunner(new ProcessExecutionResult(0, string.Empty)
        {
            StandardErrorReadError = "Could not read captured standard error."
        });
        SymlinkOperationService service = CreateService(temporary, runner);

        SymlinkOperationResult result = await service.ExecuteAsync(
            new SymlinkRequest([source], destination),
            CancellationToken.None);

        Assert.AreEqual(0, result.ProcessResult.ExitCode);
        Assert.IsFalse(result.ProcessResult.WasCancelled);
    }

    [TestMethod]
    public async Task ExecuteStopsBeforeElevationWhenCancelledAfterNativeProgress()
    {
        using var temporary = TemporaryDirectory.Create();
        using var cancellation = new CancellationTokenSource();
        string first = temporary.CreateFile("first.txt");
        string second = temporary.CreateFile("second.txt");
        string destination = temporary.CreateDirectory("destination");
        var runner = new FakeProcessRunner(new ProcessExecutionResult(0, string.Empty));
        SymlinkOperationService service = CreateService(temporary, runner, entry =>
        {
            if (entry.SourcePath == second)
            {
                cancellation.Cancel();
                ThrowPrivilegeNotHeld(entry);
            }
        });

        SymlinkExecutionException exception = await Assert.ThrowsExactlyAsync<SymlinkExecutionException>(() =>
            service.ExecuteAsync(new SymlinkRequest([first, second], destination), cancellation.Token));

        Assert.IsTrue(exception.WasCancelled);
        Assert.IsNull(exception.FailedLinkPath);
        Assert.AreEqual(1, exception.Progress.SuccessfulEntryCount);
        Assert.AreEqual(2, exception.TotalEntryCount);
        Assert.IsEmpty(runner.Paths);
        Assert.IsFalse(Directory.Exists(Path.Combine(temporary.Root, "scripts")));
    }

    private static SymlinkOperationService CreateService(
        TemporaryDirectory temporary,
        FakeProcessRunner runner,
        Action<SymlinkEntry>? createSymbolicLink = null)
    {
        return new SymlinkOperationService(
            new SymlinkPlanner(),
            new SymlinkScriptGenerator(),
            CreateWorkspace(temporary),
            runner,
            createSymbolicLink ?? ThrowPrivilegeNotHeld);
    }

    private static ScriptWorkspace CreateWorkspace(TemporaryDirectory temporary)
        => new(Path.Combine(temporary.Root, "scripts"), Path.Combine(temporary.Root, "desktop"));

    private static bool CanCreateNativeFileLink(string source, string destination)
    {
        string probePath = Path.Combine(destination, ".symlink-privilege-probe");
        try
        {
            _ = File.CreateSymbolicLink(probePath, source);
        }
        catch (IOException exception) when (exception.HResult == PrivilegeNotHeld)
        {
            return false;
        }

        File.Delete(probePath);
        return true;
    }

    private static void ThrowPrivilegeNotHeld(SymlinkEntry entry)
    {
        throw new IOException($"The current process cannot create a symbolic link at '{entry.LinkPath}'.", PrivilegeNotHeld);
    }

    private sealed class FakeProcessRunner(ProcessExecutionResult result) : IPrivilegedProcessRunner
    {
        private readonly ProcessExecutionResult _result = result;

        public List<string> Paths { get; } = [];

        public List<string> Scripts { get; } = [];

        public CancellationToken LastCancellationToken { get; private set; }

        public Task<ProcessExecutionResult> RunAsync(
            string scriptPath,
            CancellationToken cancellationToken)
        {
            LastCancellationToken = cancellationToken;
            Paths.Add(scriptPath);
            Scripts.Add(File.ReadAllText(scriptPath));
            return Task.FromResult(_result);
        }
    }
}
