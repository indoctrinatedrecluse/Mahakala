using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Mahakala.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.Rename;
using Microsoft.CodeAnalysis.Text;
using DiagnosticSeverity = Mahakala.Contracts.DiagnosticSeverity;

namespace Mahakala.Language.DotNet;

internal sealed class DotNetLanguageService : ILanguageServiceProvider, IDisposable
{
    private readonly SemaphoreSlim _workspaceLock = new(1, 1);
    private readonly ConcurrentDictionary<string, Solution> _solutionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly AdhocWorkspace _adhocWorkspace = new(MefHostServices.DefaultHost);

    public string LanguageId => "csharp";

    public async Task<IReadOnlyList<BuildDiagnostic>> GetDiagnosticsAsync(
        BuildRequest request,
        CancellationToken cancellationToken = default)
    {
        var document = await ResolveDocumentAsync(request, cancellationToken);
        if (document is null)
            return [];

        var compilation = await document.Project.GetCompilationAsync(cancellationToken);
        if (compilation is null)
            return [];

        return compilation.GetDiagnostics(cancellationToken)
            .Where(d => d.Severity is Microsoft.CodeAnalysis.DiagnosticSeverity.Error or Microsoft.CodeAnalysis.DiagnosticSeverity.Warning)
            .Where(d => d.Location.IsInSource && (d.Location.SourceTree?.FilePath is null || PathEquals(d.Location.SourceTree.FilePath, request.SourcePath)))
            .Select(d =>
            {
                var span = d.Location.GetLineSpan();
                return new BuildDiagnostic(
                    d.Id,
                    d.GetMessage(),
                    d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Warning ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error,
                    request.SourcePath,
                    span.StartLinePosition.Line,
                    span.StartLinePosition.Character,
                    span.EndLinePosition.Line,
                    span.EndLinePosition.Character);
            })
            .ToArray();
    }

    public async Task<IReadOnlyList<CompletionEntry>> GetCompletionsAsync(
        BuildRequest request,
        int offset,
        CancellationToken cancellationToken = default)
    {
        var document = await ResolveDocumentAsync(request, cancellationToken);
        if (document is null)
            return [];

        var completionService = CompletionService.GetService(document);
        if (completionService is null)
            return [];

        var safeOffset = Math.Clamp(offset, 0, request.SourceText.Length);
        var list = await completionService.GetCompletionsAsync(document, safeOffset, cancellationToken: cancellationToken);
        if (list is null)
            return [];

        return list.ItemsList
            .Take(80)
            .Select(item => new CompletionEntry(
                item.DisplayText,
                item.DisplayText,
                MapCompletionKind(item.Tags),
                item.InlineDescription))
            .ToArray();
    }

    public async Task<HoverInfo?> GetHoverAsync(
        BuildRequest request,
        int offset,
        CancellationToken cancellationToken = default)
    {
        var document = await ResolveDocumentAsync(request, cancellationToken);
        if (document is null)
            return null;

        var root = await document.GetSyntaxRootAsync(cancellationToken);
        var model = await document.GetSemanticModelAsync(cancellationToken);
        if (root is null || model is null || request.SourceText.Length == 0)
            return null;

        var safeOffset = Math.Clamp(offset, 0, request.SourceText.Length - 1);
        var token = root.FindToken(safeOffset);
        var node = token.Parent;
        if (node is null)
            return null;

        var symbol = model.GetDeclaredSymbol(node, cancellationToken)
                     ?? model.GetSymbolInfo(node, cancellationToken).Symbol
                     ?? model.GetTypeInfo(node, cancellationToken).Type;
        if (symbol is null)
            return null;

        var signature = symbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var summary = ExtractXmlSummary(symbol.GetDocumentationCommentXml(cancellationToken: cancellationToken));
        var content = string.IsNullOrWhiteSpace(summary) ? signature : $"{signature}\n\n{summary}";
        var lineSpan = token.GetLocation().GetLineSpan();

        return new HoverInfo(
            content,
            lineSpan.StartLinePosition.Line,
            lineSpan.StartLinePosition.Character,
            lineSpan.EndLinePosition.Line,
            lineSpan.EndLinePosition.Character);
    }

    public async Task<SourceLocationResult?> GetDefinitionAsync(
        BuildRequest request,
        int offset,
        CancellationToken cancellationToken = default)
    {
        var document = await ResolveDocumentAsync(request, cancellationToken);
        if (document is null)
            return null;

        var root = await document.GetSyntaxRootAsync(cancellationToken);
        var model = await document.GetSemanticModelAsync(cancellationToken);
        if (root is null || model is null || request.SourceText.Length == 0)
            return null;

        var safeOffset = Math.Clamp(offset, 0, request.SourceText.Length - 1);
        var token = root.FindToken(safeOffset);
        var node = token.Parent;
        if (node is null)
            return null;

        var symbol = model.GetSymbolInfo(node, cancellationToken).Symbol
                     ?? model.GetDeclaredSymbol(node, cancellationToken);
        var loc = symbol?.Locations.FirstOrDefault(l => l.IsInSource);
        if (loc is null)
            return null;

        var span = loc.GetLineSpan();
        var filePath = loc.SourceTree?.FilePath ?? request.SourcePath;
        return new SourceLocationResult(filePath, span.StartLinePosition.Line, span.StartLinePosition.Character);
    }

    public async Task<string?> FormatDocumentAsync(
        BuildRequest request,
        CancellationToken cancellationToken = default)
    {
        var document = await ResolveDocumentAsync(request, cancellationToken);
        if (document is null)
            return null;

        var formatted = await Formatter.FormatAsync(document, cancellationToken: cancellationToken);
        var text = await formatted.GetTextAsync(cancellationToken);
        return text.ToString();
    }

    public async Task<IReadOnlyList<SourceLocationResult>> FindReferencesAsync(
        BuildRequest request,
        int offset,
        CancellationToken cancellationToken = default)
    {
        var document = await ResolveDocumentAsync(request, cancellationToken);
        if (document is null)
            return [];

        var root = await document.GetSyntaxRootAsync(cancellationToken);
        var model = await document.GetSemanticModelAsync(cancellationToken);
        if (root is null || model is null || request.SourceText.Length == 0)
            return [];

        var safeOffset = Math.Clamp(offset, 0, request.SourceText.Length - 1);
        var node = root.FindToken(safeOffset).Parent;
        if (node is null)
            return [];

        var symbol = model.GetDeclaredSymbol(node, cancellationToken)
                     ?? model.GetSymbolInfo(node, cancellationToken).Symbol;
        if (symbol is null)
            return [];

        var refs = await SymbolFinder.FindReferencesAsync(symbol, document.Project.Solution, cancellationToken);
        var results = new List<SourceLocationResult>();
        foreach (var refSymbol in refs)
        {
            foreach (var loc in refSymbol.Locations)
            {
                var span = loc.Location.GetLineSpan();
                var file = loc.Document.FilePath ?? request.SourcePath;
                results.Add(new SourceLocationResult(file, span.StartLinePosition.Line, span.StartLinePosition.Character));
            }
        }
        return results;
    }

    public async Task<IReadOnlyList<RenameFileEdit>> RenameSymbolAsync(
        BuildRequest request,
        int offset,
        string newName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(newName))
            return [];

        var document = await ResolveDocumentAsync(request, cancellationToken);
        if (document is null)
            return [];

        var root = await document.GetSyntaxRootAsync(cancellationToken);
        var model = await document.GetSemanticModelAsync(cancellationToken);
        if (root is null || model is null || request.SourceText.Length == 0)
            return [];

        var safeOffset = Math.Clamp(offset, 0, request.SourceText.Length - 1);
        var node = root.FindToken(safeOffset).Parent;
        if (node is null)
            return [];

        var symbol = model.GetDeclaredSymbol(node, cancellationToken)
                     ?? model.GetSymbolInfo(node, cancellationToken).Symbol;
        if (symbol is null)
            return [];

        var newSolution = await Renamer.RenameSymbolAsync(document.Project.Solution, symbol, new SymbolRenameOptions(), newName, cancellationToken);
        var changes = newSolution.GetChanges(document.Project.Solution);
        var edits = new List<RenameFileEdit>();
        foreach (var projectChanges in changes.GetProjectChanges())
        {
            foreach (var changedDocId in projectChanges.GetChangedDocuments())
            {
                var updatedDoc = newSolution.GetDocument(changedDocId);
                if (updatedDoc?.FilePath is null)
                    continue;
                var text = await updatedDoc.GetTextAsync(cancellationToken);
                edits.Add(new RenameFileEdit(updatedDoc.FilePath, text.ToString()));
            }
        }
        return edits;
    }

    public async Task<IReadOnlyList<OutlineSymbol>> GetOutlineSymbolsAsync(
        BuildRequest request,
        CancellationToken cancellationToken = default)
    {
        var tree = CSharpSyntaxTree.ParseText(request.SourceText, cancellationToken: cancellationToken);
        var root = await tree.GetRootAsync(cancellationToken);
        return ExtractOutline(root);
    }

    private static IReadOnlyList<OutlineSymbol> ExtractOutline(SyntaxNode node)
    {
        var list = new List<OutlineSymbol>();
        foreach (var child in node.ChildNodes())
        {
            switch (child)
            {
                case BaseNamespaceDeclarationSyntax ns:
                    list.Add(MakeSymbol(ns.Name.ToString(), "Namespace", ns, ExtractOutline(ns)));
                    break;
                case TypeDeclarationSyntax td:
                    list.Add(MakeSymbol(td.Identifier.Text, td.Kind().ToString().Replace("Declaration", ""), td, ExtractOutline(td)));
                    break;
                case EnumDeclarationSyntax ed:
                    list.Add(MakeSymbol(ed.Identifier.Text, "Enum", ed, ExtractOutline(ed)));
                    break;
                case MethodDeclarationSyntax md:
                    list.Add(MakeSymbol(md.Identifier.Text, "Method", md, []));
                    break;
                case ConstructorDeclarationSyntax cd:
                    list.Add(MakeSymbol(cd.Identifier.Text, "Constructor", cd, []));
                    break;
                case PropertyDeclarationSyntax pd:
                    list.Add(MakeSymbol(pd.Identifier.Text, "Property", pd, []));
                    break;
            }
        }
        return list;
    }

    private static OutlineSymbol MakeSymbol(string name, string kind, SyntaxNode node, IReadOnlyList<OutlineSymbol> children)
    {
        var span = node.GetLocation().GetLineSpan();
        return new OutlineSymbol(name, kind, span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1, children);
    }

    private async Task<Document?> ResolveDocumentAsync(BuildRequest request, CancellationToken cancellationToken)
    {
        var projectTarget = DotNetBuildProvider.FindBuildTarget(request.SourcePath);
        if (projectTarget is not null)
        {
            var solution = await GetOrOpenSolutionAsync(projectTarget, cancellationToken);
            if (solution is not null)
            {
                var doc = solution.Projects
                    .SelectMany(p => p.Documents)
                    .FirstOrDefault(d => PathEquals(d.FilePath, request.SourcePath));
                if (doc is not null)
                    return doc.WithText(SourceText.From(request.SourceText));
            }
        }

        return CreateAdhocDocument(request.SourcePath, request.SourceText);
    }

    private async Task<Solution?> GetOrOpenSolutionAsync(string targetPath, CancellationToken cancellationToken)
    {
        if (_solutionCache.TryGetValue(targetPath, out var cached))
            return cached;

        await _workspaceLock.WaitAsync(cancellationToken);
        try
        {
            if (_solutionCache.TryGetValue(targetPath, out cached))
                return cached;

            using var workspace = MSBuildWorkspace.Create();
            var isSolution = Path.GetExtension(targetPath).Equals(".sln", StringComparison.OrdinalIgnoreCase)
                             || Path.GetExtension(targetPath).Equals(".slnx", StringComparison.OrdinalIgnoreCase);
            var solution = isSolution
                ? await workspace.OpenSolutionAsync(targetPath, cancellationToken: cancellationToken)
                : (await workspace.OpenProjectAsync(targetPath, cancellationToken: cancellationToken)).Solution;
            _solutionCache[targetPath] = solution;
            return solution;
        }
        catch
        {
            return null;
        }
        finally
        {
            _workspaceLock.Release();
        }
    }

    private Document CreateAdhocDocument(string sourcePath, string sourceText)
    {
        var references = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))?
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToArray() ?? [];

        var projectInfo = ProjectInfo.Create(
            ProjectId.CreateNewId(),
            VersionStamp.Create(),
            "Mahakala.Scratch",
            "Mahakala.Scratch",
            LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            metadataReferences: references);

        var solution = _adhocWorkspace.CurrentSolution.AddProject(projectInfo);
        var docId = DocumentId.CreateNewId(projectInfo.Id);
        solution = solution.AddDocument(docId, Path.GetFileName(sourcePath), SourceText.From(sourceText), filePath: sourcePath);
        return solution.GetDocument(docId)!;
    }

    private static CompletionItemKind MapCompletionKind(System.Collections.Immutable.ImmutableArray<string> tags)
    {
        if (tags.Contains("Keyword")) return CompletionItemKind.Keyword;
        if (tags.Contains("Method") || tags.Contains("ExtensionMethod")) return CompletionItemKind.Method;
        if (tags.Contains("Property")) return CompletionItemKind.Property;
        if (tags.Contains("Field")) return CompletionItemKind.Field;
        if (tags.Contains("Class")) return CompletionItemKind.Class;
        if (tags.Contains("Structure")) return CompletionItemKind.Struct;
        if (tags.Contains("Interface")) return CompletionItemKind.Interface;
        if (tags.Contains("Enum")) return CompletionItemKind.Enum;
        if (tags.Contains("Namespace")) return CompletionItemKind.Namespace;
        if (tags.Contains("Local") || tags.Contains("Parameter")) return CompletionItemKind.Variable;
        if (tags.Contains("Constant")) return CompletionItemKind.Constant;
        return CompletionItemKind.Text;
    }

    private static string? ExtractXmlSummary(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return null;
        try
        {
            var doc = XDocument.Parse($"<root>{xml}</root>");
            var summary = doc.Descendants("summary").FirstOrDefault()?.Value;
            return string.IsNullOrWhiteSpace(summary)
                ? null
                : string.Join(" ", summary.Split(['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
        }
        catch
        {
            return null;
        }
    }

    private static bool PathEquals(string? left, string right) =>
        !string.IsNullOrWhiteSpace(left) && string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public void Dispose()
    {
        _adhocWorkspace.Dispose();
        _workspaceLock.Dispose();
    }
}
