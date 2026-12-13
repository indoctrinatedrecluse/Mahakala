using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mahakala.Contracts;

namespace Mahakala.Core;

public sealed record GitHubWorkflowRun(
    long DatabaseId,
    string Name,
    string DisplayTitle,
    string Status,
    string Conclusion,
    string HeadBranch,
    string Event,
    string CreatedAt,
    string Url);

public sealed record GitHubPullRequest(
    int Number,
    string Title,
    string State,
    string Author,
    string HeadRefName,
    string BaseRefName,
    string Url);

public sealed record GitHubSnapshot(
    bool IsAvailable,
    bool IsAuthenticated,
    bool HasGitHubRemote,
    string? RepoNameWithOwner,
    IReadOnlyList<GitHubWorkflowRun> WorkflowRuns,
    IReadOnlyList<GitHubPullRequest> PullRequests,
    string? StatusMessage = null);

public sealed class GitHubService(IProcessRunner processRunner, IAppLogger logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static string? FindGhExecutable()
    {
        var exeName = OperatingSystem.IsWindows() ? "gh.exe" : "gh";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(dir.Trim('"'), exeName);
            if (File.Exists(candidate))
                return candidate;
        }

        if (OperatingSystem.IsWindows())
        {
            const string defaultInstall = @"C:\Program Files\GitHub CLI\gh.exe";
            if (File.Exists(defaultInstall))
                return defaultInstall;
        }
        return null;
    }

    public async Task<GitHubSnapshot> GetSnapshotAsync(string repoRoot, CancellationToken ct = default)
    {
        var gh = FindGhExecutable();
        if (gh is null)
            return new GitHubSnapshot(false, false, false, null, [], [], "GitHub CLI (gh) was not found on PATH.");

        if (string.IsNullOrWhiteSpace(repoRoot) || !Directory.Exists(repoRoot))
            return new GitHubSnapshot(true, false, false, null, [], [], "Open a Git repository to inspect GitHub workflows.");

        try
        {
            var auth = await processRunner.RunAsync(new Contracts.ProcessRequest(gh, ["auth", "status"], repoRoot), cancellationToken: ct);
            if (auth.ExitCode != 0)
                return new GitHubSnapshot(true, false, false, null, [], [], "Not authenticated with GitHub CLI. Run 'gh auth login' in Terminal.");

            var repoResult = await processRunner.RunAsync(
                new Contracts.ProcessRequest(gh, ["repo", "view", "--json", "nameWithOwner"], repoRoot),
                cancellationToken: ct);
            if (repoResult.ExitCode != 0)
                return new GitHubSnapshot(true, true, false, null, [], [], "No GitHub remote repository detected.");

            string? repoName = null;
            using (var doc = JsonDocument.Parse(repoResult.StandardOutput))
            {
                if (doc.RootElement.TryGetProperty("nameWithOwner", out var prop))
                    repoName = prop.GetString();
            }

            var runsResult = await processRunner.RunAsync(
                new Contracts.ProcessRequest(gh,
                    ["run", "list", "--limit", "20", "--json", "databaseId,name,displayTitle,status,conclusion,headBranch,event,createdAt,url"],
                    repoRoot),
                cancellationToken: ct);
            var runs = runsResult.ExitCode == 0 ? ParseRuns(runsResult.StandardOutput) : [];

            var prResult = await processRunner.RunAsync(
                new Contracts.ProcessRequest(gh,
                    ["pr", "list", "--limit", "15", "--json", "number,title,state,author,headRefName,baseRefName,url"],
                    repoRoot),
                cancellationToken: ct);
            var prs = prResult.ExitCode == 0 ? ParsePullRequests(prResult.StandardOutput) : [];

            return new GitHubSnapshot(true, true, true, repoName, runs, prs, $"Connected to {repoName}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.Log(LogLevel.Error, "GitHubService", $"GitHub CLI query failed: {ex.Message}");
            return new GitHubSnapshot(true, false, false, null, [], [], ex.Message);
        }
    }

    public async Task<GitOperationResult> RerunWorkflowAsync(string repoRoot, long runId, CancellationToken ct = default)
    {
        var gh = FindGhExecutable();
        if (gh is null)
            return new GitOperationResult(false, "GitHub CLI (gh) was not found.");

        var result = await processRunner.RunAsync(
            new Contracts.ProcessRequest(gh, ["run", "rerun", runId.ToString()], repoRoot),
            cancellationToken: ct);
        return new GitOperationResult(result.ExitCode == 0,
            string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError);
    }

    private static IReadOnlyList<GitHubWorkflowRun> ParseRuns(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<GitHubWorkflowRun>>(json, JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static IReadOnlyList<GitHubPullRequest> ParsePullRequests(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            var list = new List<GitHubPullRequest>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var number = item.TryGetProperty("number", out var n) ? n.GetInt32() : 0;
                var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                var state = item.TryGetProperty("state", out var s) ? s.GetString() ?? "" : "";
                var head = item.TryGetProperty("headRefName", out var h) ? h.GetString() ?? "" : "";
                var baseRef = item.TryGetProperty("baseRefName", out var b) ? b.GetString() ?? "" : "";
                var url = item.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                var author = item.TryGetProperty("author", out var a) && a.TryGetProperty("login", out var l)
                    ? l.GetString() ?? ""
                    : "";
                list.Add(new GitHubPullRequest(number, title, state, author, head, baseRef, url));
            }
            return list;
        }
        catch
        {
            return [];
        }
    }
}
