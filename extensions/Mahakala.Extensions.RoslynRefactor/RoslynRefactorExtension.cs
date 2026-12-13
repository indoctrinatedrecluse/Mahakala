using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Mahakala.Extensions.RoslynRefactor;

public sealed class RoslynRefactorExtension : IMahakalaExtension
{
    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        context.RegisterPanel(new PanelContribution(
            "RoslynRefactor",
            "Roslyn Refactor",
            "Bottom",
            host => new RoslynRefactorPanel(host)));
        context.Logger.Info("Roslyn Analyzers & Refactoring Studio extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed record RoslynMetricRow(string Kind, string Symbol, int Line, int LinesOfCode, int Complexity, string Finding);

internal sealed class RoslynRefactorPanel : UserControl
{
    private readonly IWorkspaceHostContext _host;
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
    };
    private readonly TextBlock _summary = new() { FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };

    public RoslynRefactorPanel(IWorkspaceHostContext host)
    {
        _host = host;

        _grid.Columns.Add(new DataGridTextColumn { Header = "Kind", Binding = new Binding(nameof(RoslynMetricRow.Kind)), Width = new DataGridLength(90) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Symbol", Binding = new Binding(nameof(RoslynMetricRow.Symbol)), Width = new DataGridLength(220) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Line", Binding = new Binding(nameof(RoslynMetricRow.Line)), Width = new DataGridLength(65) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "LOC", Binding = new Binding(nameof(RoslynMetricRow.LinesOfCode)), Width = new DataGridLength(65) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Complexity", Binding = new Binding(nameof(RoslynMetricRow.Complexity)), Width = new DataGridLength(95) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Analyzer Finding", Binding = new Binding(nameof(RoslynMetricRow.Finding)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

        _grid.DoubleTapped += async (_, _) =>
        {
            if (_grid.SelectedItem is RoslynMetricRow row && _host.ActiveFilePath is { } path)
                await _host.OpenFileAsync(path, row.Line, 1);
        };

        var analyzeBtn = new Button { Content = "Analyze Active C# File", FontSize = 11.5, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6) };
        analyzeBtn.Click += (_, _) => AnalyzeActive();

        var sortUsingsBtn = new Button { Content = "Sort & Deduplicate usings", FontSize = 11.5, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6) };
        sortUsingsBtn.Click += async (_, _) => await SortUsingsAsync();

        var fileScopedBtn = new Button { Content = "Convert to File-Scoped Namespace", FontSize = 11.5, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6) };
        fileScopedBtn.Click += async (_, _) => await ConvertToFileScopedNamespaceAsync();

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6 };
        toolbar.Children.Add(analyzeBtn);
        toolbar.Children.Add(sortUsingsBtn);
        toolbar.Children.Add(fileScopedBtn);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(8) };
        root.Children.Add(toolbar);
        Grid.SetRow(_grid, 1);
        root.Children.Add(_grid);
        Grid.SetRow(_summary, 2);
        root.Children.Add(_summary);
        Content = root;

        _host.ActiveDocumentChanged += (_, _) => AnalyzeActive();
        AnalyzeActive();
    }

    private void AnalyzeActive()
    {
        var path = _host.ActiveFilePath;
        var text = _host.ActiveDocumentText;
        if (string.IsNullOrWhiteSpace(text) || (path is not null && !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)))
        {
            _grid.ItemsSource = Array.Empty<RoslynMetricRow>();
            _summary.Text = "Open a C# (.cs) file to inspect Roslyn metrics & refactorings.";
            return;
        }

        var tree = CSharpSyntaxTree.ParseText(text);
        var root = tree.GetCompilationUnitRoot();
        var rows = new List<RoslynMetricRow>();

        var seenUsings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in root.Usings)
        {
            var name = u.Name?.ToString() ?? u.ToString();
            if (!seenUsings.Add(name))
            {
                var line = u.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                rows.Add(new RoslynMetricRow("Using", name, line, 1, 0, "Duplicate using directive"));
            }
        }

        foreach (var ns in root.DescendantNodes().OfType<NamespaceDeclarationSyntax>())
        {
            var line = ns.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            rows.Add(new RoslynMetricRow("Namespace", ns.Name.ToString(), line, 1, 0, "Block-scoped namespace (can convert to file-scoped)"));
        }

        foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            var span = method.GetLocation().GetLineSpan();
            var line = span.StartLinePosition.Line + 1;
            var loc = span.EndLinePosition.Line - span.StartLinePosition.Line + 1;
            var complexity = 1 + method.DescendantNodes().Count(n => n is
                IfStatementSyntax or ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or
                DoStatementSyntax or SwitchSectionSyntax or CatchClauseSyntax or ConditionalExpressionSyntax);

            var findings = new List<string>();
            if (method.Modifiers.Any(m => m.IsKind(SyntaxKind.AsyncKeyword))
                && method.ReturnType.ToString() == "void")
                findings.Add("Avoid async void");
            if (loc > 40)
                findings.Add($"Long method ({loc} lines)");
            if (complexity > 10)
                findings.Add($"High cyclomatic complexity ({complexity})");

            rows.Add(new RoslynMetricRow("Method", method.Identifier.Text, line, loc, complexity,
                findings.Count == 0 ? "OK" : string.Join("; ", findings)));
        }

        foreach (var c in root.DescendantNodes().OfType<CatchClauseSyntax>())
        {
            if (c.Block.Statements.Count == 0)
            {
                var line = c.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                rows.Add(new RoslynMetricRow("Catch", "catch", line, 1, 1, "Empty catch block swallows exceptions"));
            }
        }

        _grid.ItemsSource = rows;
        var diagCount = tree.GetDiagnostics().Count(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
        _summary.Text = $"{rows.Count} symbol/finding row(s) · {diagCount} syntax error(s)";
    }

    private async Task SortUsingsAsync()
    {
        var path = _host.ActiveFilePath;
        var text = _host.ActiveDocumentText;
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(text) || !File.Exists(path))
            return;

        var tree = CSharpSyntaxTree.ParseText(text);
        var root = tree.GetCompilationUnitRoot();
        if (root.Usings.Count == 0) return;

        var unique = root.Usings
            .GroupBy(u => u.Name?.ToString() ?? u.ToString(), StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(u => u.Name?.ToString() ?? u.ToString(), StringComparer.Ordinal)
            .ToArray();

        var updated = root.WithUsings(SyntaxFactory.List(unique)).NormalizeWhitespace();
        await File.WriteAllTextAsync(path, updated.ToFullString());
        await _host.OpenFileAsync(path);
        _host.SetStatusMessage("Sorted & deduplicated using directives.");
    }

    private async Task ConvertToFileScopedNamespaceAsync()
    {
        var path = _host.ActiveFilePath;
        var text = _host.ActiveDocumentText;
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(text) || !File.Exists(path))
            return;

        var tree = CSharpSyntaxTree.ParseText(text);
        var root = tree.GetCompilationUnitRoot();
        var ns = root.Members.OfType<NamespaceDeclarationSyntax>().FirstOrDefault();
        if (ns is null || root.Members.Count != 1)
        {
            _host.SetStatusMessage("Requires a single top-level block namespace.");
            return;
        }

        var fileScoped = SyntaxFactory.FileScopedNamespaceDeclaration(ns.Name)
            .WithExterns(ns.Externs)
            .WithUsings(ns.Usings)
            .WithMembers(ns.Members);

        var updated = root.WithMembers(SyntaxFactory.SingletonList<MemberDeclarationSyntax>(fileScoped)).NormalizeWhitespace();
        await File.WriteAllTextAsync(path, updated.ToFullString());
        await _host.OpenFileAsync(path);
        _host.SetStatusMessage("Converted to file-scoped namespace.");
    }
}
