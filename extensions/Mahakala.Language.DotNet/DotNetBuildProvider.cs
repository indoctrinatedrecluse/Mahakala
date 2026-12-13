using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Mahakala.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.Text;
using DiagnosticSeverity = Mahakala.Contracts.DiagnosticSeverity;

namespace Mahakala.Language.DotNet;

internal sealed class DotNetBuildProvider(
    ICompilerResolver compilerResolver,
    IProcessRunner processRunner,
    IExtensionLogger logger) : ILanguageBuildProvider
{
    private static readonly Regex BuildDiagnosticRegex = new(
        "^(?<file>.+?)\\((?<line>\\d+),(?<column>\\d+)\\):\\s+(?<severity>warning|error)\\s+(?<code>[A-Za-z]+\\d+):\\s+(?<message>.*?)(?:\\s+\\[.*\\])?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public string LanguageId => "csharp";

    public async Task<BuildResult> BuildAsync(
        BuildRequest request,
        IProgress<ProcessOutputLine>? output = null,
        CancellationToken cancellationToken = default)
    {
        var projectPath = FindBuildTarget(request.SourcePath);
        if (projectPath is null)
            return await AnalyzeStandaloneAsync(request, cancellationToken);

        var diagnostics = new List<BuildDiagnostic>();
        var outputLines = new List<string>();
        await CollectRoslynDiagnosticsAsync(projectPath, request.SourcePath, request.SourceText, diagnostics, outputLines, cancellationToken);

        try
        {
            var root = Path.GetDirectoryName(projectPath)!;
            var resolution = await compilerResolver.ResolveAsync(new CompilerRequest("dotnet", root), cancellationToken);
            if (!resolution.IsResolved || resolution.Toolchain is null)
            {
                diagnostics.Add(new BuildDiagnostic("MAH-DOTNET-CLI", resolution.Message, DiagnosticSeverity.Error, projectPath));
                return new BuildResult(false, resolution.Message, Deduplicate(diagnostics), "dotnet SDK / Roslyn");
            }
            var result = await processRunner.RunAsync(new ProcessRequest(
                resolution.Toolchain.ExecutablePath,
                ["build", projectPath, "--nologo", "--verbosity", "minimal"],
                root), output, cancellationToken);

            foreach (var line in (result.StandardOutput + Environment.NewLine + result.StandardError)
                         .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                outputLines.Add(line);
                var match = BuildDiagnosticRegex.Match(line);
                if (match.Success)
                {
                    var path = Path.GetFullPath(match.Groups["file"].Value, root);
                    diagnostics.Add(new BuildDiagnostic(
                        match.Groups["code"].Value,
                        match.Groups["message"].Value,
                        match.Groups["severity"].Value.Equals("warning", StringComparison.OrdinalIgnoreCase)
                            ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error,
                        path,
                        Math.Max(0, int.Parse(match.Groups["line"].Value) - 1),
                        Math.Max(0, int.Parse(match.Groups["column"].Value) - 1)));
                }
            }

            var success = result.ExitCode == 0 && diagnostics.All(d => d.Severity != DiagnosticSeverity.Error);
            logger.Info($".NET build of '{projectPath}' completed with exit code {result.ExitCode}.");
            return new BuildResult(success, string.Join(Environment.NewLine, outputLines), Deduplicate(diagnostics), "dotnet SDK / Roslyn");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            diagnostics.Add(new BuildDiagnostic("MAH-DOTNET-BUILD", exception.Message, DiagnosticSeverity.Error, projectPath));
            return new BuildResult(false, exception.Message, Deduplicate(diagnostics), "dotnet SDK / Roslyn");
        }
    }

    private static async Task CollectRoslynDiagnosticsAsync(
        string projectPath,
        string sourcePath,
        string sourceText,
        List<BuildDiagnostic> diagnostics,
        List<string> output,
        CancellationToken cancellationToken)
    {
        try
        {
            using var workspace = MSBuildWorkspace.Create();
            workspace.RegisterWorkspaceFailedHandler(args => output.Add($"MSBuildWorkspace: {args.Diagnostic.Message}"));
            var isSolution = Path.GetExtension(projectPath).Equals(".sln", StringComparison.OrdinalIgnoreCase)
                || Path.GetExtension(projectPath).Equals(".slnx", StringComparison.OrdinalIgnoreCase);
            var solution = isSolution
                ? await workspace.OpenSolutionAsync(projectPath, cancellationToken: cancellationToken)
                : (await workspace.OpenProjectAsync(projectPath, cancellationToken: cancellationToken)).Solution;

            var targetProject = solution.Projects.FirstOrDefault(project => project.Documents.Any(document =>
                PathEquals(document.FilePath, sourcePath)));
            if (targetProject is null)
            {
                output.Add($"Roslyn workspace did not find '{sourcePath}' in '{projectPath}'.");
                return;
            }

            var targetDocument = targetProject.Documents.First(document => PathEquals(document.FilePath, sourcePath));
            solution = solution.WithDocumentText(targetDocument.Id, SourceText.From(sourceText));
            targetProject = solution.GetProject(targetProject.Id)!;

            var compilation = await targetProject.GetCompilationAsync(cancellationToken);
            if (compilation is null)
                return;

            foreach (var diagnostic in compilation.GetDiagnostics(cancellationToken)
                         .Where(d => d.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Error or Microsoft.CodeAnalysis.DiagnosticSeverity.Warning))
            {
                var location = diagnostic.Location;
                var span = location.GetLineSpan();
                var path = string.IsNullOrWhiteSpace(location.SourceTree?.FilePath) ? sourcePath : location.SourceTree.FilePath;
                diagnostics.Add(new BuildDiagnostic(
                    diagnostic.Id,
                    diagnostic.GetMessage(),
                    diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Warning ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error,
                    path,
                    span.StartLinePosition.Line,
                    span.StartLinePosition.Character,
                    span.EndLinePosition.Line,
                    span.EndLinePosition.Character));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            output.Add($"Roslyn analysis was unavailable: {exception.Message}");
        }
    }

    private static async Task<BuildResult> AnalyzeStandaloneAsync(BuildRequest request, CancellationToken cancellationToken)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(request.SourceText, path: request.SourcePath, cancellationToken: cancellationToken);
        var references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))?
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToArray() ?? [];
        var compilation = CSharpCompilation.Create(
            "Mahakala.Scratch",
            [syntaxTree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var diagnostics = compilation.GetDiagnostics(cancellationToken)
            .Where(d => d.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Error or Microsoft.CodeAnalysis.DiagnosticSeverity.Warning)
            .Select(d =>
            {
                var span = d.Location.GetLineSpan();
                return new BuildDiagnostic(d.Id, d.GetMessage(),
                    d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Warning ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error,
                    request.SourcePath,
                    span.StartLinePosition.Line,
                    span.StartLinePosition.Character,
                    span.EndLinePosition.Line,
                    span.EndLinePosition.Character);
            }).ToArray();
        await Task.CompletedTask;
        return new BuildResult(diagnostics.All(d => d.Severity != DiagnosticSeverity.Error),
            "Analyzed C# source with Roslyn. Open a .csproj to build a complete project.", diagnostics, "Roslyn");
    }

    internal static string? FindBuildTarget(string sourcePath)
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(sourcePath))!);
        while (directory is not null)
        {
            var solution = directory.GetFiles("*.slnx").FirstOrDefault() ?? directory.GetFiles("*.sln").FirstOrDefault();
            if (solution is not null)
                return solution.FullName;
            var project = directory.GetFiles("*.csproj").FirstOrDefault();
            if (project is not null)
                return project.FullName;
            directory = directory.Parent;
        }
        return null;
    }

    private static IReadOnlyList<BuildDiagnostic> Deduplicate(IEnumerable<BuildDiagnostic> diagnostics) =>
        diagnostics.GroupBy(d => (d.Code, d.FilePath, d.StartLine, d.StartColumn, d.Message)).Select(g => g.First()).ToArray();

    private static bool PathEquals(string? left, string right) =>
        !string.IsNullOrWhiteSpace(left) && string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string? ResolveDotNetExecutable()
    {
        var exeName = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        if (Environment.ProcessPath is { } processPath
            && Path.GetFileName(processPath).Equals(exeName, StringComparison.OrdinalIgnoreCase)
            && File.Exists(processPath))
            return processPath;

        if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { } dotnetRoot)
        {
            var candidate = Path.Combine(dotnetRoot, exeName);
            if (File.Exists(candidate))
                return candidate;
        }

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(directory.Trim('"'), exeName);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }
}
