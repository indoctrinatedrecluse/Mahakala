using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Mahakala.Contracts;

namespace Mahakala.Language.Solidity;

internal sealed class SolidityBuildProvider(
    ICompilerResolver compilerResolver,
    IProcessRunner processRunner,
    IExtensionLogger logger) : ILanguageBuildProvider
{
    private static readonly Regex ImportRegex = new(
        "\\bimport\\s+(?:(?:[^\\\"']*?\\s+from\\s*)?)['\\\"](?<path>[^'\\\"]+)['\\\"]\\s*;",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public string LanguageId => "solidity";

    public async Task<BuildResult> BuildAsync(
        BuildRequest request,
        IProgress<ProcessOutputLine>? output = null,
        CancellationToken cancellationToken = default)
    {
        var root = Directory.Exists(request.ProjectRoot) ? Path.GetFullPath(request.ProjectRoot) : Path.GetDirectoryName(Path.GetFullPath(request.SourcePath))!;
        var resolution = await compilerResolver.ResolveAsync(new CompilerRequest("solc", root), cancellationToken);
        if (!resolution.IsResolved || resolution.Toolchain is null)
        {
            return new BuildResult(false, resolution.Message,
                [new BuildDiagnostic("MAH-SOLC", resolution.Message, DiagnosticSeverity.Error, request.SourcePath)], null);
        }

        var toolchain = resolution.Toolchain;
        output?.Report(new ProcessOutputLine(false, resolution.Message));
        var sourcePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sourceContents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var diagnostics = new List<BuildDiagnostic>();

        await AddSourceAsync(request.SourcePath, request.SourceText, root, toolchain.PackagePaths,
            sourcePaths, sourceContents, diagnostics, cancellationToken);
        if (diagnostics.Count > 0)
            return new BuildResult(false, "One or more imported source files could not be resolved.", diagnostics, toolchain.Version);

        var sources = sourceContents.ToDictionary(pair => pair.Key, pair => new { content = pair.Value });
        var standardInput = JsonSerializer.Serialize(new
        {
            language = "Solidity",
            sources,
            settings = new
            {
                outputSelection = new Dictionary<string, Dictionary<string, string[]>>
                {
                    ["*"] = new Dictionary<string, string[]> { [""] = ["ast"], ["*"] = ["abi"] }
                }
            }
        });

        try
        {
            var arguments = toolchain.PrefixArguments.Concat(["--standard-json"]).ToArray();
            var processResult = await processRunner.RunAsync(new ProcessRequest(
                toolchain.ExecutablePath, arguments, root, standardInput), output, cancellationToken);
            var parsed = ParseCompilerOutput(processResult.StandardOutput, processResult.StandardError,
                sourcePaths, sourceContents);
            var success = processResult.ExitCode == 0 && parsed.Diagnostics.All(d => d.Severity != DiagnosticSeverity.Error);
            logger.Info($"Solidity build completed with exit code {processResult.ExitCode}.");
            return new BuildResult(success, parsed.Output, parsed.Diagnostics, toolchain.Version);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.Error($"Solidity compiler invocation failed: {exception}");
            return new BuildResult(false, exception.Message,
                [new BuildDiagnostic("MAH-SOLC-RUN", exception.Message, DiagnosticSeverity.Error, request.SourcePath)], toolchain.Version);
        }
    }

    private static async Task AddSourceAsync(
        string path,
        string? unsavedContent,
        string projectRoot,
        IReadOnlyList<string> packagePaths,
        Dictionary<string, string> sourcePaths,
        Dictionary<string, string> sourceContents,
        List<BuildDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(path);
        var sourceName = ToSourceName(fullPath, projectRoot);
        if (sourceContents.ContainsKey(sourceName))
            return;

        string content;
        try
        {
            content = unsavedContent ?? await File.ReadAllTextAsync(fullPath, cancellationToken);
        }
        catch (Exception exception)
        {
            diagnostics.Add(new BuildDiagnostic("MAH-IMPORT", $"Could not read '{fullPath}': {exception.Message}",
                DiagnosticSeverity.Error, fullPath));
            return;
        }

        sourcePaths[sourceName] = fullPath;
        sourceContents[sourceName] = content;

        foreach (Match match in ImportRegex.Matches(content))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var importPath = match.Groups["path"].Value;
            var resolvedPath = ResolveImport(importPath, fullPath, projectRoot, packagePaths);
            if (resolvedPath is null)
            {
                var (line, column) = GetPosition(content, match.Index);
                diagnostics.Add(new BuildDiagnostic("MAH-IMPORT", $"Import '{importPath}' could not be resolved.",
                    DiagnosticSeverity.Error, fullPath, line, column, line, column + match.Length));
                continue;
            }

            await AddSourceAsync(resolvedPath, null, projectRoot, packagePaths,
                sourcePaths, sourceContents, diagnostics, cancellationToken);
        }
    }

    private static string? ResolveImport(string importPath, string importingFile, string projectRoot, IReadOnlyList<string> packagePaths)
    {
        var candidates = new List<string>();
        if (Path.IsPathRooted(importPath))
            candidates.Add(importPath);
        else
        {
            candidates.Add(Path.Combine(Path.GetDirectoryName(importingFile)!, importPath));
            candidates.Add(Path.Combine(projectRoot, importPath));
            foreach (var packagePath in packagePaths)
                candidates.Add(Path.Combine(packagePath, importPath));
        }

        return candidates.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
    }

    private static string ToSourceName(string fullPath, string projectRoot)
    {
        var relative = Path.GetRelativePath(projectRoot, fullPath);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            relative = Path.GetFileName(fullPath);
        return relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    private static (int Line, int Column) GetPosition(string content, int offset)
    {
        var line = 0;
        var lineStart = 0;
        for (var index = 0; index < Math.Min(offset, content.Length); index++)
        {
            if (content[index] != '\n')
                continue;
            line++;
            lineStart = index + 1;
        }
        return (line, offset - lineStart);
    }

    private static ParsedOutput ParseCompilerOutput(
        string stdout,
        string stderr,
        IReadOnlyDictionary<string, string> sourcePaths,
        IReadOnlyDictionary<string, string> sourceContents)
    {
        var firstBrace = stdout.IndexOf('{');
        if (firstBrace < 0)
        {
            var message = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            return new ParsedOutput(message.Trim(),
                [new BuildDiagnostic("MAH-SOLC-OUTPUT", string.IsNullOrWhiteSpace(message) ? "Compiler returned no JSON output." : message.Trim(), DiagnosticSeverity.Error)]);
        }

        try
        {
            using var document = JsonDocument.Parse(stdout[firstBrace..]);
            if (!document.RootElement.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array)
                return new ParsedOutput("Compiler completed; no diagnostics were reported.", []);

            var diagnostics = new List<BuildDiagnostic>();
            foreach (var error in errors.EnumerateArray())
            {
                var severityText = error.TryGetProperty("severity", out var severityValue) ? severityValue.GetString() : "error";
                var severity = severityText switch
                {
                    "warning" => DiagnosticSeverity.Warning,
                    "info" => DiagnosticSeverity.Info,
                    _ => DiagnosticSeverity.Error
                };
                var message = error.TryGetProperty("formattedMessage", out var formatted)
                    ? formatted.GetString() ?? "Solidity compiler diagnostic."
                    : error.TryGetProperty("message", out var plain) ? plain.GetString() ?? "Solidity compiler diagnostic." : "Solidity compiler diagnostic.";
                var code = error.TryGetProperty("errorCode", out var codeValue) ? codeValue.ToString() : "SOLC";
                string? filePath = null;
                var startLine = 0;
                var startColumn = 0;
                var endLine = 0;
                var endColumn = 0;
                if (error.TryGetProperty("sourceLocation", out var location)
                    && location.ValueKind == JsonValueKind.Object
                    && location.TryGetProperty("file", out var source)
                    && sourcePaths.TryGetValue(source.GetString() ?? string.Empty, out var mappedPath))
                {
                    filePath = mappedPath;
                    if (location.TryGetProperty("start", out var startValue)
                        && sourceContents.TryGetValue(source.GetString() ?? string.Empty, out var sourceText))
                    {
                        (startLine, startColumn) = GetPosition(sourceText, startValue.GetInt32());
                        var endValue = location.TryGetProperty("end", out var end) ? end.GetInt32() : startValue.GetInt32();
                        (endLine, endColumn) = GetPosition(sourceText, endValue);
                    }
                }
                diagnostics.Add(new BuildDiagnostic(code, message, severity, filePath,
                    startLine, startColumn, endLine, endColumn));
            }

            var summary = diagnostics.Count == 0
                ? "Compilation succeeded."
                : $"Compilation produced {diagnostics.Count} diagnostic(s): {diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error)} error(s), {diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning)} warning(s).";
            return new ParsedOutput(summary, diagnostics);
        }
        catch (JsonException exception)
        {
            var message = $"Could not parse compiler JSON output: {exception.Message}";
            return new ParsedOutput(message, [new BuildDiagnostic("MAH-SOLC-JSON", message, DiagnosticSeverity.Error)]);
        }
    }

    private sealed record ParsedOutput(string Output, IReadOnlyList<BuildDiagnostic> Diagnostics);
}
