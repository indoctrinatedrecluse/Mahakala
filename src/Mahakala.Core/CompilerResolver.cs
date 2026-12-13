using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mahakala.Contracts;

namespace Mahakala.Core;

public sealed class CompilerResolver(IProcessRunner processRunner) : ICompilerResolver
{
    private readonly ConcurrentDictionary<string, CompilerResolution> _cache = new(StringComparer.OrdinalIgnoreCase);

    public void InvalidateCache() => _cache.Clear();

    public async Task<CompilerResolution> ResolveAsync(
        CompilerRequest request,
        CancellationToken cancellationToken = default)
    {
        var toolId = request.ToolId.Trim().ToLowerInvariant();
        var projectRoot = string.IsNullOrWhiteSpace(request.ProjectRoot) || !Directory.Exists(request.ProjectRoot)
            ? Environment.CurrentDirectory
            : Path.GetFullPath(request.ProjectRoot);

        var cacheKey = $"{toolId}|{projectRoot}|{Environment.GetEnvironmentVariable("MAHAKALA_SOLC_PATH")}|{Environment.GetEnvironmentVariable("SOLC_PATH")}|{Environment.GetEnvironmentVariable("DOTNET_ROOT")}";
        if (_cache.TryGetValue(cacheKey, out var cached) && IsFresh(cached.Toolchain))
            return cached;

        var candidates = FindCandidates(toolId, projectRoot).ToArray();
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(candidate.Path))
                continue;

            var version = await GetVersionAsync(candidate, projectRoot, cancellationToken);
            if (version is null)
                continue;

            var packagePaths = FindPackagePaths(projectRoot);
            var toolchain = new ResolvedToolchain(toolId, candidate.Path, candidate.PrefixArguments, version, candidate.Source, packagePaths);
            var resolved = new CompilerResolution(true, toolchain, $"Using {version} from {candidate.Source}.");
            _cache[cacheKey] = resolved;
            return resolved;
        }

        var missingMessage = toolId switch
        {
            "solc" => "Solidity compiler not found. Set MAHAKALA_SOLC_PATH or SOLC_PATH, add solc to PATH, or install it in node_modules/.bin.",
            "dotnet" => ".NET SDK CLI (dotnet) was not found. Install the .NET SDK or set DOTNET_ROOT.",
            _ => $"Toolchain '{request.ToolId}' was not found on PATH or standard install locations."
        };
        var missing = new CompilerResolution(false, null, missingMessage);
        _cache[cacheKey] = missing;
        return missing;
    }

    private static IEnumerable<Candidate> FindCandidates(string toolId, string projectRoot)
    {
        return toolId switch
        {
            "solc" => FindSolcCandidates(projectRoot),
            "dotnet" => FindDotNetCandidates(),
            "node" => FindStandardToolCandidates("node", [@"C:\Program Files\nodejs\node.exe"]),
            "npm" => FindStandardToolCandidates("npm", [@"C:\Program Files\nodejs\npm.cmd"]),
            "git" => FindStandardToolCandidates("git", [@"C:\Program Files\Git\cmd\git.exe", @"C:\Program Files\Git\bin\git.exe"]),
            "gh" => FindStandardToolCandidates("gh", [@"C:\Program Files\GitHub CLI\gh.exe"]),
            "rustc" => FindStandardToolCandidates("rustc", [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cargo", "bin", "rustc.exe")]),
            "cargo" => FindStandardToolCandidates("cargo", [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cargo", "bin", "cargo.exe")]),
            "go" => FindStandardToolCandidates("go", [@"C:\Program Files\Go\bin\go.exe"]),
            "python" => FindStandardToolCandidates("python", [@"C:\Python313\python.exe", @"C:\Python312\python.exe", @"C:\Python311\python.exe"])
                .Concat(FindStandardToolCandidates("python3", []))
                .Concat(FindStandardToolCandidates("py", [])),
            "zig" => FindStandardToolCandidates("zig", []),
            "gcc" => FindStandardToolCandidates("gcc", [@"C:\cygwin64\bin\gcc.exe"]),
            "g++" => FindStandardToolCandidates("g++", [@"C:\cygwin64\bin\g++.exe"]),
            "clang" => FindStandardToolCandidates("clang", [@"C:\Program Files\LLVM\bin\clang.exe"]),
            "clang++" => FindStandardToolCandidates("clang++", [@"C:\Program Files\LLVM\bin\clang++.exe"]),
            "tsc" => FindStandardToolCandidates("tsc", []),
            "javac" => FindStandardToolCandidates("javac", []),
            "dart" => FindStandardToolCandidates("dart", []),
            "ruby" => FindStandardToolCandidates("ruby", []),
            "pwsh" => FindStandardToolCandidates("pwsh", [@"C:\Program Files\PowerShell\7\pwsh.exe"]),
            _ => FindStandardToolCandidates(toolId, [])
        };
    }

    private static IEnumerable<Candidate> FindSolcCandidates(string projectRoot)
    {
        foreach (var configured in new[]
        {
            Environment.GetEnvironmentVariable("MAHAKALA_SOLC_PATH"),
            Environment.GetEnvironmentVariable("SOLC_PATH")
        })
        {
            if (!string.IsNullOrWhiteSpace(configured))
                yield return CandidateFor(Path.GetFullPath(configured), "configured path");
        }

        var roots = Ancestors(projectRoot).ToArray();
        foreach (var root in roots)
        {
            var localSolc = Path.Combine(root, ".mahakala", "tools", OperatingSystem.IsWindows() ? "solc.exe" : "solc");
            yield return CandidateFor(localSolc, "project toolchain");

            var bin = Path.Combine(root, "node_modules", ".bin");
            if (OperatingSystem.IsWindows())
            {
                var command = Path.Combine(bin, "solc.cmd");
                var script = Path.Combine(root, "node_modules", "solc", "solc.js");
                var node = FindOnPath("node.exe") ?? FindOnPath("node");
                if (File.Exists(script) && node is not null)
                    yield return new Candidate(node, [script], "project npm package");
                else
                    yield return CandidateFor(command, "project npm package");
                yield return CandidateFor(Path.Combine(bin, "solc.exe"), "project npm package");
            }
            else
            {
                yield return CandidateFor(Path.Combine(bin, "solc"), "project npm package");
            }
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var svmDir = Path.Combine(home, ".svm");
        if (Directory.Exists(svmDir))
        {
            foreach (var versionDir in Directory.EnumerateDirectories(svmDir).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var exe = Path.Combine(versionDir, OperatingSystem.IsWindows() ? "solc.exe" : "solc");
                yield return CandidateFor(exe, "svm cache");
            }
        }

        foreach (var name in OperatingSystem.IsWindows() ? new[] { "solc.exe", "solc.cmd", "solc.bat" } : new[] { "solc" })
        {
            var path = FindOnPath(name);
            if (path is not null)
                yield return CandidateFor(path, "PATH");
        }
    }

    private static IEnumerable<Candidate> FindDotNetCandidates()
    {
        var exeName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        if (Environment.ProcessPath is { } procPath
            && Path.GetFileName(procPath).Equals(exeName, StringComparison.OrdinalIgnoreCase))
        {
            yield return CandidateFor(procPath, "host process");
        }

        if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { } dotnetRoot && !string.IsNullOrWhiteSpace(dotnetRoot))
            yield return CandidateFor(Path.Combine(dotnetRoot, exeName), "DOTNET_ROOT");

        if (FindOnPath(exeName) is { } onPath)
            yield return CandidateFor(onPath, "PATH");

        if (OperatingSystem.IsWindows())
            yield return CandidateFor(@"C:\Program Files\dotnet\dotnet.exe", "Program Files");
    }

    private static IEnumerable<Candidate> FindStandardToolCandidates(string name, IReadOnlyList<string> windowsFallbacks)
    {
        var names = OperatingSystem.IsWindows()
            ? new[] { $"{name}.exe", $"{name}.cmd", $"{name}.bat" }
            : [name];
        foreach (var n in names)
        {
            if (FindOnPath(n) is { } onPath)
                yield return CandidateFor(onPath, "PATH");
        }
        if (OperatingSystem.IsWindows())
        {
            foreach (var fallback in windowsFallbacks)
                yield return CandidateFor(fallback, "standard install");
        }
    }

    private async Task<string?> GetVersionAsync(Candidate candidate, string projectRoot, CancellationToken cancellationToken)
    {
        try
        {
            var args = candidate.PrefixArguments.Concat(["--version"]).ToArray();
            var result = await processRunner.RunAsync(new ProcessRequest(candidate.Path, args, projectRoot), cancellationToken: cancellationToken);
            if (result.ExitCode != 0)
                return null;
            var output = string.IsNullOrWhiteSpace(result.StandardOutput) ? result.StandardError : result.StandardOutput;
            return output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyList<string> FindPackagePaths(string projectRoot)
    {
        var paths = new List<string>();
        foreach (var root in Ancestors(projectRoot))
        {
            foreach (var relative in new[] { "node_modules", "lib", "vendor" })
            {
                var path = Path.Combine(root, relative);
                if (Directory.Exists(path) && !paths.Contains(path, StringComparer.OrdinalIgnoreCase))
                    paths.Add(path);
            }
        }
        return paths;
    }

    private static IEnumerable<string> Ancestors(string path)
    {
        var current = new DirectoryInfo(path);
        while (current is not null)
        {
            yield return current.FullName;
            current = current.Parent;
        }
    }

    private static string? FindOnPath(string executableName)
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var path = Path.Combine(directory.Trim('"'), executableName);
            if (File.Exists(path))
                return path;
        }
        return null;
    }

    private static Candidate CandidateFor(string path, string source) => new(path, [], source);

    private static bool IsFresh(ResolvedToolchain? toolchain) =>
        toolchain is not null && File.Exists(toolchain.ExecutablePath);

    private sealed record Candidate(string Path, IReadOnlyList<string> PrefixArguments, string Source);
}
