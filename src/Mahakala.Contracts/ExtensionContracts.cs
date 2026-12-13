using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Mahakala.Contracts;

public sealed record ExtensionManifest
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Version { get; init; }
    public required int ApiVersion { get; init; }
    public required string Assembly { get; init; }
    public required string EntryPoint { get; init; }
    public string[] Capabilities { get; init; } = [];
    public string[] Dependencies { get; init; } = [];
    public string[] Overrides { get; init; } = [];
}

public enum ExtensionState
{
    Discovered,
    Validated,
    Active,
    Disabled,
    Conflict,
    Failed
}

public enum ConflictResolutionPolicy
{
    RejectConflicting,
    OverrideDeclared
}

public sealed record ConflictReport(
    string ExtensionId,
    string ConflictingExtensionId,
    string Kind,
    string Key,
    ConflictResolutionPolicy Policy,
    string Outcome);

public sealed record ExtensionStatus(
    string Id,
    string Name,
    string Version,
    ExtensionState State,
    string Message,
    string Directory);

public sealed record LanguageContribution(
    string Id,
    string DisplayName,
    IReadOnlyList<string> FileExtensions,
    string? TextMatePackagePath = null,
    string? TextMateScopeName = null);

public sealed record SnippetContribution(
    string LanguageId,
    string Prefix,
    string Body,
    string Description);

public sealed record CommandContribution(
    string Id,
    string Title,
    string Category,
    string? Shortcut,
    string? Description,
    Func<CancellationToken, Task> ExecuteAsync);

public interface IWorkspaceHostContext
{
    string? WorkspaceRoot { get; }
    string? ActiveFilePath { get; }
    string? ActiveDocumentText { get; }
    int ActiveCaretOffset { get; }
    event EventHandler? WorkspaceChanged;
    event EventHandler? ActiveDocumentChanged;
    IReadOnlyList<ILanguageServiceProvider> LanguageServices { get; }
    IReadOnlyList<SnippetContribution> Snippets { get; }
    IReadOnlyDictionary<string, IReadOnlySet<int>> GetAllBreakpoints();
    void ToggleBreakpoint(string filePath, int line);
    void RegisterDynamicSnippet(SnippetContribution snippet);
    Task OpenFileAsync(string path, int? line = null, int? column = null);
    Task RefreshWorkspaceAsync();
    void SetStatusMessage(string message);
}

public sealed record PanelContribution(
    string Id,
    string Title,
    string PreferredDock,
    Func<IWorkspaceHostContext, object> CreateView);

public sealed record BuildRequest(string SourcePath, string SourceText, string ProjectRoot);

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error
}

public sealed record BuildDiagnostic(
    string Code,
    string Message,
    DiagnosticSeverity Severity,
    string? FilePath = null,
    int StartLine = 0,
    int StartColumn = 0,
    int EndLine = 0,
    int EndColumn = 0);

public sealed record BuildResult(
    bool Succeeded,
    string Output,
    IReadOnlyList<BuildDiagnostic> Diagnostics,
    string? Toolchain = null);

public enum CompletionItemKind
{
    Keyword,
    Method,
    Property,
    Field,
    Class,
    Struct,
    Interface,
    Enum,
    Namespace,
    Snippet,
    Variable,
    Constant,
    Text
}

public sealed record CompletionEntry(
    string Label,
    string InsertText,
    CompletionItemKind Kind,
    string? Detail = null,
    string? Documentation = null);

public sealed record HoverInfo(
    string Content,
    int StartLine = 0,
    int StartColumn = 0,
    int EndLine = 0,
    int EndColumn = 0);

public sealed record SourceLocationResult(string FilePath, int Line, int Column);

public sealed record OutlineSymbol(
    string Name,
    string Kind,
    int Line,
    int Column,
    IReadOnlyList<OutlineSymbol> Children);

public sealed record RenameFileEdit(string FilePath, string NewContent);

public sealed record CodeActionItem(string Title, string UpdatedContent);

public sealed record SymbolSearchResult(string Name, string Kind, string Container, string FilePath, int Line, int Column);

public sealed record CompilerRequest(string ToolId, string ProjectRoot);

public sealed record ResolvedToolchain(
    string ToolId,
    string ExecutablePath,
    IReadOnlyList<string> PrefixArguments,
    string Version,
    string Source,
    IReadOnlyList<string> PackagePaths);

public sealed record CompilerResolution(
    bool IsResolved,
    ResolvedToolchain? Toolchain,
    string Message);

public sealed record ProcessRequest(
    string ExecutablePath,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    string? StandardInput = null,
    IReadOnlyDictionary<string, string?>? Environment = null);

public sealed record ProcessOutputLine(bool IsError, string Text);

public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(
        ProcessRequest request,
        IProgress<ProcessOutputLine>? output = null,
        CancellationToken cancellationToken = default);
}

public interface ICompilerResolver
{
    Task<CompilerResolution> ResolveAsync(
        CompilerRequest request,
        CancellationToken cancellationToken = default);

    void InvalidateCache();
}

public interface ILanguageBuildProvider
{
    string LanguageId { get; }

    Task<BuildResult> BuildAsync(
        BuildRequest request,
        IProgress<ProcessOutputLine>? output = null,
        CancellationToken cancellationToken = default);
}

public interface ILanguageServiceProvider
{
    string LanguageId { get; }

    Task<IReadOnlyList<BuildDiagnostic>> GetDiagnosticsAsync(
        BuildRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CompletionEntry>> GetCompletionsAsync(
        BuildRequest request,
        int offset,
        CancellationToken cancellationToken = default);

    Task<HoverInfo?> GetHoverAsync(
        BuildRequest request,
        int offset,
        CancellationToken cancellationToken = default);

    Task<SourceLocationResult?> GetDefinitionAsync(
        BuildRequest request,
        int offset,
        CancellationToken cancellationToken = default);

    Task<string?> FormatDocumentAsync(
        BuildRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SourceLocationResult>> FindReferencesAsync(
        BuildRequest request,
        int offset,
        CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SourceLocationResult>>([]);

    Task<IReadOnlyList<RenameFileEdit>> RenameSymbolAsync(
        BuildRequest request,
        int offset,
        string newName,
        CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<RenameFileEdit>>([]);

    Task<IReadOnlyList<OutlineSymbol>> GetOutlineSymbolsAsync(
        BuildRequest request,
        CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<OutlineSymbol>>([]);

    Task<IReadOnlyList<CodeActionItem>> GetCodeActionsAsync(
        BuildRequest request,
        int offset,
        CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<CodeActionItem>>([]);

    Task<IReadOnlyList<SymbolSearchResult>> SearchSymbolsAsync(
        string workspaceRoot,
        string query,
        CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<SymbolSearchResult>>([]);

    Task<string?> GetSignatureHelpAsync(
        BuildRequest request,
        int offset,
        CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
}

public interface IExtensionLogger
{
    void Info(string message);
    void Warning(string message);
    void Error(string message);
}

public interface IExtensionContext
{
    string ExtensionId { get; }
    string ExtensionDirectory { get; }
    ICompilerResolver CompilerResolver { get; }
    IProcessRunner ProcessRunner { get; }
    IExtensionLogger Logger { get; }

    void RegisterLanguage(LanguageContribution language);
    void RegisterBuildProvider(ILanguageBuildProvider buildProvider);
    void RegisterLanguageService(ILanguageServiceProvider languageService);
    void RegisterSnippet(SnippetContribution snippet);
    void RegisterCommand(CommandContribution command);
    void RegisterPanel(PanelContribution panel);
}

public interface IMahakalaExtension : IAsyncDisposable
{
    ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken);
}
