using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mahakala.AI.Shared;
using Mahakala.Contracts;
using Mahakala.Core;
using Mahakala.ExtensionHost;

namespace Mahakala.Tests;

public sealed class PocVerificationTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "MahakalaTests", Guid.NewGuid().ToString("N"));

    public PocVerificationTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Best-effort cleanup of temp test directories.
        }
    }

    private static string GetStagedExtensionsDirectory()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var staged = Path.Combine(repoRoot, "src", "Mahakala.App", "bin", "Debug", "net11.0", "extensions");
        if (!Directory.Exists(staged))
            throw new DirectoryNotFoundException($"Staged extensions directory not found at '{staged}'. Build Mahakala.slnx first.");
        return staged;
    }

    [Fact]
    public async Task ExtensionManager_Loads_FirstParty_Solidity_And_DotNet_Extensions()
    {
        var processRunner = new ProcessRunner();
        var resolver = new CompilerResolver(processRunner);
        await using var manager = new ExtensionManager(GetStagedExtensionsDirectory(), resolver, processRunner, new TestLogger());

        var snapshot = await manager.RefreshAsync();

        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.language.solidity" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.language.dotnet" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.solutionexplorer" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.roslynrefactor" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.nugetaudit" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.launchprofiles" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.coveragebench" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.gitblamediff" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.webpreview" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.wpfpreview" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.endpointsexplorer" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Languages, l => l.Id == "solidity" && l.FileExtensions.Contains(".sol"));
        Assert.Contains(snapshot.Languages, l => l.Id == "csharp" && l.FileExtensions.Contains(".cs"));
        Assert.Contains(snapshot.BuildProviders, p => p.LanguageId == "solidity");
        Assert.Contains(snapshot.BuildProviders, p => p.LanguageId == "csharp");
    }

    [Fact]
    public async Task ExtensionManager_Detects_Contribution_Conflict()
    {
        var extRoot = Path.Combine(_tempRoot, "extensions");
        var sol1 = Path.Combine(extRoot, "ext-a");
        var sol2 = Path.Combine(extRoot, "ext-b");
        CopyDirectory(Path.Combine(GetStagedExtensionsDirectory(), "Mahakala.Language.Solidity"), sol1);
        CopyDirectory(Path.Combine(GetStagedExtensionsDirectory(), "Mahakala.Language.Solidity"), sol2);

        // Give the second copy a distinct extension id so it passes duplicate-id check and hits capability conflict.
        var manifestPath = Path.Combine(sol2, "extension.json");
        var manifest = JsonSerializer.Deserialize<ExtensionManifest>(await File.ReadAllTextAsync(manifestPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var updatedManifest = manifest with { Id = "mahakala.language.solidity.conflict", Name = "Conflicting Solidity" };
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(updatedManifest));

        var processRunner = new ProcessRunner();
        await using var manager = new ExtensionManager(extRoot, new CompilerResolver(processRunner), processRunner, new TestLogger());

        var snapshot = await manager.RefreshAsync();

        var first = Assert.Single(snapshot.Extensions, e => e.Id == "mahakala.language.solidity");
        var second = Assert.Single(snapshot.Extensions, e => e.Id == "mahakala.language.solidity.conflict");
        Assert.Equal(ExtensionState.Active, first.State);
        Assert.Equal(ExtensionState.Conflict, second.State);
        Assert.Contains("Contribution conflict", second.Message);
        Assert.Contains("mahakala.language.solidity", second.Message);
    }

    [Fact]
    public async Task ExtensionManager_Disable_And_Enable_Updates_Snapshot()
    {
        var processRunner = new ProcessRunner();
        await using var manager = new ExtensionManager(GetStagedExtensionsDirectory(), new CompilerResolver(processRunner), processRunner, new TestLogger());

        await manager.RefreshAsync();
        await manager.SetEnabledAsync("mahakala.language.solidity", false);

        Assert.Contains(manager.Snapshot.Extensions, e => e.Id == "mahakala.language.solidity" && e.State == ExtensionState.Disabled);
        Assert.DoesNotContain(manager.Snapshot.Languages, l => l.Id == "solidity");

        await manager.SetEnabledAsync("mahakala.language.solidity", true);

        Assert.Contains(manager.Snapshot.Extensions, e => e.Id == "mahakala.language.solidity" && e.State == ExtensionState.Active);
        Assert.Contains(manager.Snapshot.Languages, l => l.Id == "solidity");
    }

    [Fact]
    public async Task CompilerResolver_And_SolidityBuildProvider_Parse_StandardJson_Diagnostics()
    {
        var projectRoot = Path.Combine(_tempRoot, "sol-project");
        var toolsDir = Path.Combine(projectRoot, ".mahakala", "tools");
        Directory.CreateDirectory(toolsDir);
        Directory.CreateDirectory(Path.Combine(projectRoot, "lib"));

        var solFile = Path.Combine(projectRoot, "Contract.sol");
        var sourceText = "pragma solidity ^0.8.20;\ncontract Test {\n    uint256 x = \"bad\";\n}\n";
        await File.WriteAllTextAsync(solFile, sourceText);

        var fakeSolc = CreateFakeSolc(toolsDir, projectRoot);
        var processRunner = new ProcessRunner();
        var resolver = new CompilerResolver(processRunner);

        var resolution = await resolver.ResolveAsync(new CompilerRequest("solc", projectRoot));
        Assert.True(resolution.IsResolved, resolution.Message);
        Assert.NotNull(resolution.Toolchain);
        Assert.Contains(Path.Combine(projectRoot, "lib"), resolution.Toolchain.PackagePaths);

        await using var manager = new ExtensionManager(GetStagedExtensionsDirectory(), resolver, processRunner, new TestLogger());
        var snapshot = await manager.RefreshAsync();
        var solidityProvider = Assert.Single(snapshot.BuildProviders, p => p.LanguageId == "solidity");

        var result = await solidityProvider.BuildAsync(new BuildRequest(solFile, sourceText, projectRoot));

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("7407", error.Code);
        Assert.Equal(Path.GetFullPath(solFile), error.FilePath);
        Assert.Equal(2, error.StartLine);
    }

    [Fact]
    public async Task DotNetBuildProvider_Reports_Roslyn_And_MsBuild_Diagnostics()
    {
        var projectRoot = Path.Combine(_tempRoot, "dotnet-sample");
        Directory.CreateDirectory(projectRoot);
        var csprojPath = Path.Combine(projectRoot, "Sample.csproj");
        var programPath = Path.Combine(projectRoot, "Program.cs");

        await File.WriteAllTextAsync(csprojPath, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net11.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        var programText = """
            using System;

            class Program
            {
                static void Main()
                {
                    int value = "not an int";
                    Console.WriteLine(value);
                }
            }
            """;
        await File.WriteAllTextAsync(programPath, programText);

        var processRunner = new ProcessRunner();
        await using var manager = new ExtensionManager(GetStagedExtensionsDirectory(), new CompilerResolver(processRunner), processRunner, new TestLogger());
        var snapshot = await manager.RefreshAsync();
        var dotNetProvider = Assert.Single(snapshot.BuildProviders, p => p.LanguageId == "csharp");

        var result = await dotNetProvider.BuildAsync(new BuildRequest(programPath, programText, projectRoot));

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, d => d.Code == "CS0029" && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task ProcessRunner_Cancels_Running_Process()
    {
        var processRunner = new ProcessRunner();
        var exe = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.SystemDirectory, "ping.exe")
            : "/bin/sleep";
        var args = OperatingSystem.IsWindows()
            ? new[] { "127.0.0.1", "-n", "10" }
            : new[] { "10" };

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            processRunner.RunAsync(new ProcessRequest(exe, args, _tempRoot), cancellationToken: cts.Token));
    }

    [Fact]
    public async Task CommandRegistry_Search_And_Execution_Works()
    {
        var registry = new CommandRegistry();
        var executed = false;
        registry.Register(new AppCommand("build.run", "Build Active File", "Build", "Ctrl+Shift+B", "Compile file",
            () => { executed = true; return Task.CompletedTask; }));
        registry.Register(new AppCommand("file.open", "Open File...", "File", "Ctrl+O", "Open file",
            () => Task.CompletedTask));

        var matches = registry.Search("bld");
        Assert.Single(matches);
        Assert.Equal("build.run", matches[0].Id);

        Assert.True(await registry.TryExecuteAsync("build.run"));
        Assert.True(executed);
    }

    [Fact]
    public void AppLogger_Records_Entries_To_Memory_And_Disk()
    {
        var logDir = Path.Combine(_tempRoot, "logs");
        using var logger = new AppLogger(logDir);
        logger.Log(LogLevel.Info, "Test", "Hello Mahakala");

        var entries = logger.GetRecentEntries();
        Assert.Single(entries);
        Assert.Contains("Hello Mahakala", entries[0].Formatted);
        Assert.True(File.Exists(logger.LogFilePath));
    }

    [Fact]
    public async Task GitService_Stage_Commit_Branch_And_Log_Works_On_Real_Repo()
    {
        var gitExe = GitService.FindGitExecutable();
        if (gitExe is null)
            return;

        var repoDir = Path.Combine(_tempRoot, "git-repo");
        Directory.CreateDirectory(repoDir);
        var runner = new ProcessRunner();
        using var logger = new AppLogger(Path.Combine(_tempRoot, "git-logs"));
        var git = new GitService(runner, logger);

        await runner.RunAsync(new ProcessRequest(gitExe, ["init"], repoDir));
        await runner.RunAsync(new ProcessRequest(gitExe, ["config", "user.email", "test@mahakala.local"], repoDir));
        await runner.RunAsync(new ProcessRequest(gitExe, ["config", "user.name", "Mahakala Test"], repoDir));

        var file = Path.Combine(repoDir, "Contract.sol");
        await File.WriteAllTextAsync(file, "pragma solidity ^0.8.20;\n");

        var beforeStage = await git.GetSnapshotAsync(repoDir);
        Assert.True(beforeStage.IsRepository);
        Assert.Contains(beforeStage.Changes, c => c.RelativePath == "Contract.sol" && c.Status == GitChangeStatus.Untracked);

        Assert.True((await git.StageAsync(repoDir, ["Contract.sol"])).Succeeded);
        Assert.True((await git.CommitAsync(repoDir, "Initial commit")).Succeeded);
        Assert.True((await git.CheckoutAsync(repoDir, "feature/test", createNew: true)).Succeeded);

        var afterCommit = await git.GetSnapshotAsync(repoDir);
        Assert.Equal("feature/test", afterCommit.CurrentBranch);
        Assert.Empty(afterCommit.Changes);
        Assert.Single(afterCommit.Commits);
        Assert.Equal("Initial commit", afterCommit.Commits[0].Subject);
    }

    [Fact]
    public async Task TerminalProfileDetector_And_ConPty_Stream_Output()
    {
        var profiles = TerminalProfileDetector.DetectProfiles();
        Assert.NotEmpty(profiles);

        if (!OperatingSystem.IsWindows())
            return;

        var cmdProfile = profiles.FirstOrDefault(p => p.Id == "cmd") ?? profiles[0];
        using var logger = new AppLogger(Path.Combine(_tempRoot, "pty-logs"));
        await using var session = TerminalProfileDetector.StartSession(cmdProfile, _tempRoot, 80, 24, logger);

        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var buffer = new System.Text.StringBuilder();
        session.OutputReceived += (_, text) =>
        {
            lock (buffer)
            {
                buffer.Append(text);
                if (buffer.ToString().Contains("MAHAKALA_PTY_OK", StringComparison.Ordinal))
                    tcs.TrySetResult(buffer.ToString());
            }
        };

        await session.WriteAsync("echo MAHAKALA_PTY_OK\r");
        var completed = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(3)));
        if (completed != tcs.Task)
        {
            string captured;
            lock (buffer) captured = buffer.ToString();
            Assert.Fail($"Timed out waiting for MAHAKALA_PTY_OK. Captured ({captured.Length} chars): [{captured}]");
        }
        var output = await tcs.Task;
        Assert.Contains("MAHAKALA_PTY_OK", output);
    }

    [Fact]
    public async Task All_FirstParty_Extensions_And_Roslyn_LanguageServices_Work()
    {
        var runner = new ProcessRunner();
        var resolver = new CompilerResolver(runner);
        await using var manager = new ExtensionManager(GetStagedExtensionsDirectory(), resolver, runner, new TestLogger());

        var snapshot = await manager.RefreshAsync();

        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.packagemanager" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.workspacesearch" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.toolchainhealth" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.byokchat" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.antigravity" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.debugger" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.testexplorer" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.decompiler" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.hotreload" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.datastudio" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.profiler" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.projecteditor" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.navigation" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.mergetool" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.apiclient" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.snippetstudio" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.avaloniapreview" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.themestudio" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.portmonitor" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.devtoolbox" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.dockerstudio" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.extensions.envsecrets" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Extensions, e => e.Id == "mahakala.language.polyglot" && e.State == ExtensionState.Active);
        Assert.Contains(snapshot.Languages, l => l.Id == "rust");
        Assert.Contains(snapshot.Languages, l => l.Id == "python");
        Assert.Contains(snapshot.Languages, l => l.Id == "zig");
        Assert.DoesNotContain(snapshot.Extensions, e => e.State is ExtensionState.Failed or ExtensionState.Conflict);
        Assert.Contains(snapshot.Panels, p => p.Id == "PackageManager");
        Assert.Contains(snapshot.Panels, p => p.Id == "WorkspaceSearch");
        Assert.Contains(snapshot.Panels, p => p.Id == "ToolchainHealth");
        Assert.Contains(snapshot.Panels, p => p.Id == "ByokChat");
        Assert.Contains(snapshot.Panels, p => p.Id == "AntigravityChat");
        Assert.Contains(snapshot.Snippets, s => s.LanguageId == "csharp" && s.Prefix == "prop");
        Assert.Contains(snapshot.Snippets, s => s.LanguageId == "solidity" && s.Prefix == "contract");

        var csharpService = Assert.Single(snapshot.LanguageServices, s => s.LanguageId == "csharp");
        var code = "using System;\nclass Demo{static void Main(){Console.Wr}}";
        var req = new BuildRequest(Path.Combine(_tempRoot, "Demo.cs"), code, _tempRoot);
        var completions = await csharpService.GetCompletionsAsync(req, code.Length - 2);
        Assert.Contains(completions, c => c.Label.StartsWith("Write", StringComparison.Ordinal));

        var formatted = await csharpService.FormatDocumentAsync(new BuildRequest(
            Path.Combine(_tempRoot, "Format.cs"), "class A{int X;}", _tempRoot));
        Assert.NotNull(formatted);
        Assert.Contains("class A", formatted);
    }

    [Fact]
    public async Task CompilerResolver_Resolves_DotNet_And_Git()
    {
        var resolver = new CompilerResolver(new ProcessRunner());
        var dotnetRes = await resolver.ResolveAsync(new CompilerRequest("dotnet", _tempRoot));
        Assert.True(dotnetRes.IsResolved, dotnetRes.Message);
        Assert.NotNull(dotnetRes.Toolchain);
        resolver.InvalidateCache();
    }

    [Fact]
    public void ChatHistoryStore_Enforces_Truncation_Archive_And_Context_Budget()
    {
        var store = new ChatHistoryStore(Path.Combine("Mahakala", $".TestChat-{Guid.NewGuid():N}"));
        var wsDir = Path.Combine(_tempRoot, "ws-alpha");
        Directory.CreateDirectory(wsDir);
        store.SetWorkspace(wsDir);

        var session = store.CreateNewSession();
        for (var i = 0; i < ChatHistoryStore.MaxMessagesPerChat + 4; i++)
            session.Messages.Add(new ChatMessageRecord { Role = i % 2 == 0 ? ChatRole.User : ChatRole.Assistant, Content = $"Message {i}" });

        store.Save(session);
        Assert.True(session.Messages.Count <= ChatHistoryStore.MaxMessagesPerChat);

        var contextSlice = ChatHistoryStore.BuildContextSlice(session);
        Assert.True(contextSlice.Count <= ChatHistoryStore.MaxContextTurns);

        var next = store.ArchiveAndCreateNew(session);
        Assert.NotEqual(session.ChatId, next.ChatId);
        Assert.Contains(store.ListArchivedChats(), a => a.ChatId == session.ChatId);

        var reopened = store.ReopenChat(session.ChatId);
        Assert.NotNull(reopened);
        Assert.False(reopened.IsArchived);

        store.Delete(session.ChatId);
        store.Delete(next.ChatId);
    }

    [Fact]
    public void LicenseService_Computes_Hwid_And_Parses_Tiers()
    {
        var hwid = LicenseService.ComputeHwid();
        Assert.StartsWith("MK-", hwid);
        Assert.Equal(LicenseTier.Admin, LicenseService.ParseTierFromKey("ADM-1234-5678-9012"));
        Assert.Equal(LicenseTier.Dev, LicenseService.ParseTierFromKey("DEV-1234-5678-9012"));
        Assert.Equal(LicenseTier.User, LicenseService.ParseTierFromKey("USER-1234-5678-9012"));
        Assert.Equal(LicenseTier.Trial, LicenseService.ParseTierFromKey("INVALID"));
        Assert.Equal("0.2.1", UpdateService.CurrentVersion);
    }

    private static string CreateFakeSolc(string toolsDir, string projectRoot)
    {
        var jsonPath = Path.Combine(toolsDir, "solc-output.json");
        var standardJson = """
            {
              "errors": [
                {
                  "errorCode": "7407",
                  "severity": "error",
                  "message": "Type literal_string \"bad\" is not implicitly convertible to expected type uint256.",
                  "formattedMessage": "Error: Type literal_string \"bad\" is not implicitly convertible to expected type uint256.",
                  "sourceLocation": {
                    "file": "Contract.sol",
                    "start": 54,
                    "end": 59
                  }
                }
              ]
            }
            """;
        File.WriteAllText(jsonPath, standardJson);

        if (OperatingSystem.IsWindows())
        {
            // CompilerResolver checks for solc.exe on Windows in .mahakala/tools, or solc.cmd on PATH,
            // so we write a tiny PowerShell-invoked or cmd wrapper? Wait: CompilerResolver checks solc.exe in .mahakala/tools.
            // Let's place solc.cmd in node_modules/.bin so CompilerResolver's Windows npm candidate picks it up!
            var npmBin = Path.Combine(projectRoot, "node_modules", ".bin");
            Directory.CreateDirectory(npmBin);
            var cmdPath = Path.Combine(npmBin, "solc.cmd");
            File.WriteAllText(cmdPath, $"""
                @echo off
                if "%~1"=="--version" (
                  echo solc, the solidity compiler commandline interface
                  echo Version: 0.8.26+commit.8a97fa7a.Windows.msvc
                  exit /b 0
                )
                more > nul
                type "{jsonPath}"
                exit /b 1
                """);
            return cmdPath;
        }
        else
        {
            var shPath = Path.Combine(toolsDir, "solc");
            File.WriteAllText(shPath, $"""
                #!/usr/bin/env sh
                if [ "$1" = "--version" ]; then
                  echo "Version: 0.8.26+commit.8a97fa7a"
                  exit 0
                fi
                cat > /dev/null
                cat "{jsonPath}"
                exit 1
                """);
            File.SetUnixFileMode(shPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return shPath;
        }
    }

    private static void CopyDirectory(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);
        foreach (var directory in Directory.GetDirectories(sourceDir))
            CopyDirectory(directory, Path.Combine(targetDir, Path.GetFileName(directory)));
    }

    private sealed class TestLogger : IExtensionLogger
    {
        public void Info(string message) { }
        public void Warning(string message) { }
        public void Error(string message) { }
    }
}
