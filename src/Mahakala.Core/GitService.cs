using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mahakala.Contracts;

namespace Mahakala.Core;

public enum GitChangeStatus
{
    Added,
    Modified,
    Deleted,
    Renamed,
    Copied,
    Untracked,
    Conflicted
}

public sealed record GitFileChange(
    string RelativePath,
    GitChangeStatus Status,
    bool IsStaged,
    string? OriginalPath = null);

public sealed record GitBranchInfo(
    string Name,
    bool IsCurrent,
    bool IsRemote,
    string? Upstream = null);

public sealed record GitCommitNode(
    string Hash,
    string ShortHash,
    string Author,
    string RelativeDate,
    string Subject,
    IReadOnlyList<string> ParentHashes,
    IReadOnlyList<string> Refs);

public sealed record GitRepositorySnapshot(
    bool IsRepository,
    string? RepoRoot,
    string? CurrentBranch,
    IReadOnlyList<GitFileChange> Changes,
    IReadOnlyList<GitBranchInfo> Branches,
    IReadOnlyList<GitCommitNode> Commits,
    string? ErrorMessage = null);

public sealed record GitOperationResult(bool Succeeded, string Output);

public sealed class GitService(IProcessRunner processRunner, IAppLogger logger)
{
    public static string? FindGitExecutable()
    {
        var exeName = OperatingSystem.IsWindows() ? "git.exe" : "git";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(dir.Trim('"'), exeName);
            if (File.Exists(candidate))
                return candidate;
        }

        if (OperatingSystem.IsWindows())
        {
            foreach (var fallback in new[]
            {
                @"C:\Program Files\Git\cmd\git.exe",
                @"C:\Program Files\Git\bin\git.exe",
                @"C:\Program Files (x86)\Git\cmd\git.exe"
            })
            {
                if (File.Exists(fallback))
                    return fallback;
            }
        }
        return null;
    }

    public async Task<GitRepositorySnapshot> GetSnapshotAsync(string workingDirectory, CancellationToken ct = default)
    {
        var git = FindGitExecutable();
        if (git is null)
            return new GitRepositorySnapshot(false, null, null, [], [], [], "Git CLI (git) was not found on PATH.");

        if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
            return new GitRepositorySnapshot(false, null, null, [], [], [], "Open a folder to inspect Git status.");

        try
        {
            var topResult = await processRunner.RunAsync(
                new Contracts.ProcessRequest(git, ["rev-parse", "--show-toplevel"], workingDirectory),
                cancellationToken: ct);
            if (topResult.ExitCode != 0 || string.IsNullOrWhiteSpace(topResult.StandardOutput))
                return new GitRepositorySnapshot(false, null, null, [], [], [], "This folder is not a Git repository.");

            var repoRoot = Path.GetFullPath(topResult.StandardOutput.Trim());
            var branchResult = await processRunner.RunAsync(
                new Contracts.ProcessRequest(git, ["rev-parse", "--abbrev-ref", "HEAD"], repoRoot),
                cancellationToken: ct);
            var currentBranch = branchResult.ExitCode == 0 ? branchResult.StandardOutput.Trim() : null;

            var statusResult = await processRunner.RunAsync(
                new Contracts.ProcessRequest(git, ["status", "--porcelain=v1", "-z", "-uall"], repoRoot),
                cancellationToken: ct);
            var changes = ParseStatusPorcelainZ(statusResult.StandardOutput);

            var branchesResult = await processRunner.RunAsync(
                new Contracts.ProcessRequest(git, ["branch", "-a", "--format=%(HEAD)|%(refname:short)|%(upstream:short)"], repoRoot),
                cancellationToken: ct);
            var branches = ParseBranches(branchesResult.StandardOutput);

            var logResult = await processRunner.RunAsync(
                new Contracts.ProcessRequest(git, ["log", "--all", "--max-count=80", "--date=relative", "--format=%H%x1f%h%x1f%an%x1f%ar%x1f%s%x1f%P%x1f%D%x1e"], repoRoot),
                cancellationToken: ct);
            var commits = logResult.ExitCode == 0 ? ParseCommits(logResult.StandardOutput) : [];

            return new GitRepositorySnapshot(true, repoRoot, currentBranch, changes, branches, commits);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.Log(LogLevel.Error, "GitService", $"Failed to read repository snapshot: {ex.Message}");
            return new GitRepositorySnapshot(false, null, null, [], [], [], ex.Message);
        }
    }

    public async Task<string> GetDiffAsync(string repoRoot, string relativePath, bool staged, CancellationToken ct = default)
    {
        var git = FindGitExecutable();
        if (git is null)
            return "Git CLI not found.";

        var args = staged
            ? new[] { "diff", "--cached", "--", relativePath }
            : new[] { "diff", "--", relativePath };
        var result = await processRunner.RunAsync(new Contracts.ProcessRequest(git, args, repoRoot), cancellationToken: ct);
        if (!string.IsNullOrWhiteSpace(result.StandardOutput))
            return result.StandardOutput;
        return string.IsNullOrWhiteSpace(result.StandardError)
            ? "(No textual diff available — file may be untracked or binary.)"
            : result.StandardError;
    }

    public Task<GitOperationResult> StageAsync(string repoRoot, IReadOnlyList<string> relativePaths, CancellationToken ct = default)
    {
        var args = relativePaths.Count == 0
            ? new[] { "add", "-A" }
            : new[] { "add", "--" }.Concat(relativePaths).ToArray();
        return RunGitCommandAsync(repoRoot, args, ct);
    }

    public Task<GitOperationResult> UnstageAsync(string repoRoot, IReadOnlyList<string> relativePaths, CancellationToken ct = default)
    {
        var args = relativePaths.Count == 0
            ? new[] { "reset", "HEAD" }
            : new[] { "reset", "HEAD", "--" }.Concat(relativePaths).ToArray();
        return RunGitCommandAsync(repoRoot, args, ct);
    }

    public async Task<GitOperationResult> DiscardAsync(string repoRoot, string relativePath, bool isUntracked, CancellationToken ct = default)
    {
        if (isUntracked)
            return await RunGitCommandAsync(repoRoot, ["clean", "-fd", "--", relativePath], ct);
        return await RunGitCommandAsync(repoRoot, ["checkout", "--", relativePath], ct);
    }

    public Task<GitOperationResult> CommitAsync(string repoRoot, string message, CancellationToken ct = default) =>
        RunGitCommandAsync(repoRoot, ["commit", "-m", message], ct);

    public Task<GitOperationResult> CheckoutAsync(string repoRoot, string branchName, bool createNew = false, CancellationToken ct = default) =>
        createNew
            ? RunGitCommandAsync(repoRoot, ["checkout", "-b", branchName], ct)
            : RunGitCommandAsync(repoRoot, ["checkout", branchName], ct);

    public Task<GitOperationResult> FetchAsync(string repoRoot, CancellationToken ct = default) =>
        RunGitCommandAsync(repoRoot, ["fetch", "--all", "--prune"], ct);

    public Task<GitOperationResult> PullAsync(string repoRoot, CancellationToken ct = default) =>
        RunGitCommandAsync(repoRoot, ["pull"], ct);

    public Task<GitOperationResult> PushAsync(string repoRoot, CancellationToken ct = default) =>
        RunGitCommandAsync(repoRoot, ["push"], ct);

    public Task<GitOperationResult> StashAsync(string repoRoot, CancellationToken ct = default) =>
        RunGitCommandAsync(repoRoot, ["stash", "push", "-u"], ct);

    public Task<GitOperationResult> PopStashAsync(string repoRoot, CancellationToken ct = default) =>
        RunGitCommandAsync(repoRoot, ["stash", "pop"], ct);

    private async Task<GitOperationResult> RunGitCommandAsync(string repoRoot, IReadOnlyList<string> args, CancellationToken ct)
    {
        var git = FindGitExecutable();
        if (git is null)
            return new GitOperationResult(false, "Git CLI (git) was not found.");

        try
        {
            var result = await processRunner.RunAsync(new Contracts.ProcessRequest(git, args, repoRoot), cancellationToken: ct);
            var combined = string.Join(Environment.NewLine,
                new[] { result.StandardOutput.Trim(), result.StandardError.Trim() }.Where(s => !string.IsNullOrEmpty(s)));
            if (result.ExitCode != 0)
                logger.Log(LogLevel.Warning, "GitService", $"git {string.Join(' ', args)} exited {result.ExitCode}: {combined}");
            else
                logger.Log(LogLevel.Info, "GitService", $"git {string.Join(' ', args)} succeeded.");
            return new GitOperationResult(result.ExitCode == 0, combined);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.Log(LogLevel.Error, "GitService", ex.Message);
            return new GitOperationResult(false, ex.Message);
        }
    }

    private static IReadOnlyList<GitFileChange> ParseStatusPorcelainZ(string output)
    {
        var list = new List<GitFileChange>();
        if (string.IsNullOrEmpty(output))
            return list;

        var tokens = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < tokens.Length; i++)
        {
            var entry = tokens[i];
            if (entry.Length < 4)
                continue;

            var x = entry[0];
            var y = entry[1];
            var path = entry[3..];
            string? originalPath = null;
            if (x is 'R' or 'C' && i + 1 < tokens.Length)
            {
                originalPath = tokens[++i];
            }

            if (x == '?' && y == '?')
            {
                list.Add(new GitFileChange(path, GitChangeStatus.Untracked, false));
                continue;
            }

            if (x == 'U' || y == 'U' || (x == 'A' && y == 'A') || (x == 'D' && y == 'D'))
            {
                list.Add(new GitFileChange(path, GitChangeStatus.Conflicted, false, originalPath));
                continue;
            }

            if (x != ' ' && x != '?')
                list.Add(new GitFileChange(path, MapStatus(x), true, originalPath));

            if (y != ' ' && y != '?')
                list.Add(new GitFileChange(path, MapStatus(y), false, originalPath));
        }
        return list;
    }

    private static GitChangeStatus MapStatus(char code) => code switch
    {
        'A' => GitChangeStatus.Added,
        'D' => GitChangeStatus.Deleted,
        'R' => GitChangeStatus.Renamed,
        'C' => GitChangeStatus.Copied,
        _ => GitChangeStatus.Modified
    };

    private static IReadOnlyList<GitBranchInfo> ParseBranches(string output)
    {
        var branches = new List<GitBranchInfo>();
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('|');
            if (parts.Length < 2)
                continue;
            var isCurrent = parts[0].Trim() == "*";
            var name = parts[1].Trim();
            if (string.IsNullOrEmpty(name) || name.Contains("HEAD detached", StringComparison.OrdinalIgnoreCase))
                continue;
            var upstream = parts.Length >= 3 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2].Trim() : null;
            var isRemote = name.StartsWith("origin/", StringComparison.OrdinalIgnoreCase)
                           || name.StartsWith("remotes/", StringComparison.OrdinalIgnoreCase);
            branches.Add(new GitBranchInfo(name, isCurrent, isRemote, upstream));
        }
        return branches;
    }

    private static IReadOnlyList<GitCommitNode> ParseCommits(string output)
    {
        var commits = new List<GitCommitNode>();
        foreach (var record in output.Split('\x1e', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = record.Trim('\r', '\n');
            if (string.IsNullOrEmpty(trimmed))
                continue;
            var fields = trimmed.Split('\x1f');
            if (fields.Length < 6)
                continue;

            var parents = fields[5].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var refs = fields.Length >= 7
                ? fields[6].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : [];
            commits.Add(new GitCommitNode(
                fields[0],
                fields[1],
                fields[2],
                fields[3],
                fields[4],
                parents,
                refs));
        }
        return commits;
    }
}
