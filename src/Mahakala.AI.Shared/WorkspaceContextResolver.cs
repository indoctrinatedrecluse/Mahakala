using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Mahakala.Contracts;

namespace Mahakala.AI.Shared;

public static class WorkspaceContextResolver
{
    private const int MaxFileChars = 24_000;
    private static readonly Regex MentionRegex = new(@"(?:^|\s)@(?<path>[A-Za-z0-9_.\-\\/]+)", RegexOptions.Compiled);
    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", "bin", "obj", "node_modules"
    };

    public static IReadOnlyList<string> ListMentionCandidates(IWorkspaceHostContext host, string filter)
    {
        var results = new List<string>();
        if (!string.IsNullOrWhiteSpace(host.ActiveFilePath))
            results.Add("active");

        var root = host.WorkspaceRoot;
        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0 && results.Count < 200)
            {
                var dir = stack.Pop();
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        if (!IgnoredDirs.Contains(Path.GetFileName(sub)))
                            stack.Push(sub);
                    }
                    foreach (var file in Directory.EnumerateFiles(dir))
                    {
                        results.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
                        if (results.Count >= 200)
                            break;
                    }
                }
                catch { }
            }
        }

        if (string.IsNullOrWhiteSpace(filter))
            return results.Take(25).ToArray();

        return results
            .Where(r => r.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.StartsWith(filter, StringComparison.OrdinalIgnoreCase))
            .Take(25)
            .ToArray();
    }

    public static string ResolveMentions(string prompt, IWorkspaceHostContext host)
    {
        var sb = new StringBuilder();
        var root = host.WorkspaceRoot;
        if (!string.IsNullOrWhiteSpace(root))
            sb.AppendLine($"Workspace Root: {root}");
        if (!string.IsNullOrWhiteSpace(host.ActiveFilePath))
            sb.AppendLine($"Active File: {host.ActiveFilePath}");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in MentionRegex.Matches(prompt))
        {
            var token = match.Groups["path"].Value.Trim();
            string? resolvedPath = null;
            if (token.Equals("active", StringComparison.OrdinalIgnoreCase))
                resolvedPath = host.ActiveFilePath;
            else if (!string.IsNullOrWhiteSpace(root))
            {
                var candidate = Path.GetFullPath(Path.Combine(root, token));
                if (File.Exists(candidate))
                    resolvedPath = candidate;
            }

            if (resolvedPath is null || !File.Exists(resolvedPath) || !seen.Add(resolvedPath))
                continue;

            try
            {
                var content = File.ReadAllText(resolvedPath);
                if (content.Length > MaxFileChars)
                    content = content[..MaxFileChars] + "\n... (truncated)";
                sb.AppendLine($"\n--- File: {resolvedPath} ---");
                sb.AppendLine(content);
            }
            catch { }
        }

        return sb.ToString();
    }
}
