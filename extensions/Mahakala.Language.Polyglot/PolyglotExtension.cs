using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Mahakala.Contracts;

namespace Mahakala.Language.Polyglot;

public sealed class PolyglotExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;

        Register(context, "rust", "Rust", [".rs"], "cargo", (req, tool) =>
            File.Exists(Path.Combine(req.ProjectRoot, "Cargo.toml"))
                ? (tool.ExecutablePath, ["check", "--message-format=short"])
                : (tool.ExecutablePath, ["check", req.SourcePath]));
        Register(context, "go", "Go", [".go"], "go", (req, tool) => (tool.ExecutablePath, ["vet", req.SourcePath]));
        Register(context, "python", "Python", [".py"], "python", (req, tool) => (tool.ExecutablePath, ["-m", "py_compile", req.SourcePath]));
        Register(context, "typescript", "TypeScript", [".ts", ".tsx"], "tsc", (req, tool) => (tool.ExecutablePath, ["--noEmit", req.SourcePath]));
        Register(context, "javascript", "JavaScript", [".js", ".mjs", ".cjs"], "node", (req, tool) => (tool.ExecutablePath, ["--check", req.SourcePath]));
        Register(context, "c", "C", [".c", ".h"], "gcc", (req, tool) => (tool.ExecutablePath, ["-fsyntax-only", req.SourcePath]));
        Register(context, "cpp", "C++", [".cpp", ".cc", ".cxx", ".hpp"], "clang", (req, tool) => (tool.ExecutablePath, ["-fsyntax-only", req.SourcePath]));
        Register(context, "zig", "Zig", [".zig"], "zig", (req, tool) => (tool.ExecutablePath, ["ast-check", req.SourcePath]));
        Register(context, "java", "Java", [".java"], "javac", (req, tool) => (tool.ExecutablePath, ["-Xlint", req.SourcePath]));
        Register(context, "dart", "Dart", [".dart"], "dart", (req, tool) => (tool.ExecutablePath, ["analyze", req.SourcePath]));
        Register(context, "ruby", "Ruby", [".rb"], "ruby", (req, tool) => (tool.ExecutablePath, ["-c", req.SourcePath]));
        Register(context, "powershell", "PowerShell", [".ps1", ".psm1"], "pwsh", (req, tool) => (tool.ExecutablePath, ["-NoProfile", "-Command", $"[System.Management.Automation.Language.Parser]::ParseFile('{req.SourcePath.Replace("'", "''")}', [ref]$null, [ref]$null)"]));

        // Markup / Data / Scripting languages (syntax + snippets)
        context.RegisterLanguage(new LanguageContribution("shellscript", "Shell / Bash", [".sh", ".bash"]));
        context.RegisterLanguage(new LanguageContribution("sql", "SQL", [".sql"]));
        context.RegisterLanguage(new LanguageContribution("json", "JSON", [".json"]));
        context.RegisterLanguage(new LanguageContribution("yaml", "YAML", [".yml", ".yaml"]));
        context.RegisterLanguage(new LanguageContribution("markdown", "Markdown", [".md"]));
        context.RegisterLanguage(new LanguageContribution("xml", "XML / AXAML / MSBuild", [".xml", ".axaml", ".csproj", ".props", ".targets", ".slnx"]));
        context.RegisterLanguage(new LanguageContribution("html", "HTML", [".html", ".htm"]));
        context.RegisterLanguage(new LanguageContribution("css", "CSS", [".css", ".scss"]));
        context.RegisterLanguage(new LanguageContribution("toml", "TOML", [".toml"]));
        context.RegisterLanguage(new LanguageContribution("dockerfile", "Dockerfile", [".dockerfile"]));
        context.RegisterLanguage(new LanguageContribution("proto", "Protocol Buffers", [".proto"]));

        // Snippets
        context.RegisterSnippet(new SnippetContribution("rust", "fn", "fn main() {\n    println!(\"Hello\");\n}", "Rust main function"));
        context.RegisterSnippet(new SnippetContribution("go", "func", "func main() {\n\tfmt.Println(\"Hello\")\n}", "Go main function"));
        context.RegisterSnippet(new SnippetContribution("python", "def", "def main():\n    pass\n\nif __name__ == \"__main__\":\n    main()", "Python main entrypoint"));
        context.RegisterSnippet(new SnippetContribution("zig", "fn", "const std = @import(\"std\");\npub fn main() void {\n    std.debug.print(\"Hello\\n\", .{});\n}", "Zig main function"));
        context.RegisterSnippet(new SnippetContribution("typescript", "fn", "export async function run(): Promise<void> {\n  \n}", "TypeScript async function"));
        context.RegisterSnippet(new SnippetContribution("cpp", "main", "#include <iostream>\nint main() {\n    std::cout << \"Hello\\n\";\n    return 0;\n}", "C++ main entrypoint"));
        context.RegisterSnippet(new SnippetContribution("dart", "main", "void main() {\n  print('Hello');\n}", "Dart main entrypoint"));

        context.Logger.Info("Polyglot Language Pack activated (18+ languages, compilers, and snippets).");
        return ValueTask.CompletedTask;
    }

    private static void Register(
        IExtensionContext context,
        string id,
        string displayName,
        IReadOnlyList<string> extensions,
        string toolId,
        Func<BuildRequest, ResolvedToolchain, (string Exe, IReadOnlyList<string> Args)> buildCmd)
    {
        context.RegisterLanguage(new LanguageContribution(id, displayName, extensions));
        context.RegisterBuildProvider(new PolyglotBuildProvider(id, toolId, buildCmd, context.CompilerResolver, context.ProcessRunner));
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Polyglot Language Pack stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class PolyglotBuildProvider(
    string languageId,
    string toolId,
    Func<BuildRequest, ResolvedToolchain, (string Exe, IReadOnlyList<string> Args)> buildCmd,
    ICompilerResolver resolver,
    IProcessRunner runner) : ILanguageBuildProvider
{
    private static readonly Regex LineColRegex = new(
        @"^(?<file>[^:\r\n]+):(?<line>\d+):(?<col>\d+):\s*(?<sev>error|warning|note)?\s*:?\s*(?<msg>.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public string LanguageId => languageId;

    public async Task<BuildResult> BuildAsync(
        BuildRequest request,
        IProgress<ProcessOutputLine>? output = null,
        CancellationToken cancellationToken = default)
    {
        var root = Directory.Exists(request.ProjectRoot)
            ? request.ProjectRoot
            : Path.GetDirectoryName(request.SourcePath)!;

        var resolution = await resolver.ResolveAsync(new CompilerRequest(toolId, root), cancellationToken);
        if (!resolution.IsResolved || resolution.Toolchain is null)
        {
            return new BuildResult(false, resolution.Message,
                [new BuildDiagnostic("MAH-TOOL", resolution.Message, DiagnosticSeverity.Error, request.SourcePath)], null);
        }

        var (exe, args) = buildCmd(request, resolution.Toolchain);
        var res = await runner.RunAsync(new ProcessRequest(exe, args, root), output, cancellationToken);
        var combined = (res.StandardOutput + "\n" + res.StandardError).Trim();
        var diagnostics = new List<BuildDiagnostic>();

        foreach (var line in combined.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var m = LineColRegex.Match(line);
            if (!m.Success) continue;
            var sev = m.Groups["sev"].Value.Equals("warning", StringComparison.OrdinalIgnoreCase)
                ? DiagnosticSeverity.Warning
                : DiagnosticSeverity.Error;
            var file = Path.IsPathRooted(m.Groups["file"].Value)
                ? m.Groups["file"].Value
                : Path.GetFullPath(Path.Combine(root, m.Groups["file"].Value));
            diagnostics.Add(new BuildDiagnostic(
                toolId.ToUpperInvariant(),
                m.Groups["msg"].Value.Trim(),
                sev,
                file,
                Math.Max(0, int.Parse(m.Groups["line"].Value) - 1),
                Math.Max(0, int.Parse(m.Groups["col"].Value) - 1)));
        }

        return new BuildResult(res.ExitCode == 0, combined, diagnostics, $"{toolId} ({resolution.Toolchain.Version})");
    }
}
