using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.CoverageBench;

public sealed class CoverageBenchExtension : IMahakalaExtension
{
    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        context.RegisterPanel(new PanelContribution(
            "CoverageBench",
            "Coverage & Bench",
            "Bottom",
            host => new CoverageBenchPanel(host, context.ProcessRunner)));
        context.Logger.Info("Code Coverage & Benchmark Runner extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed record CoverageRow(string ClassName, string FileName, string LineRate, string BranchRate);

internal sealed class CoverageBenchPanel : UserControl
{
    private readonly IWorkspaceHostContext _host;
    private readonly IProcessRunner _runner;
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
    };
    private readonly TextBlock _status = new() { FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };

    public CoverageBenchPanel(IWorkspaceHostContext host, IProcessRunner runner)
    {
        _host = host;
        _runner = runner;

        _grid.Columns.Add(new DataGridTextColumn { Header = "Class", Binding = new Binding(nameof(CoverageRow.ClassName)), Width = new DataGridLength(240) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Line %", Binding = new Binding(nameof(CoverageRow.LineRate)), Width = new DataGridLength(90) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Branch %", Binding = new Binding(nameof(CoverageRow.BranchRate)), Width = new DataGridLength(95) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Source File", Binding = new Binding(nameof(CoverageRow.FileName)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

        _grid.DoubleTapped += async (_, _) =>
        {
            if (_grid.SelectedItem is CoverageRow row && !string.IsNullOrWhiteSpace(row.FileName))
            {
                var full = Path.IsPathRooted(row.FileName) ? row.FileName
                    : _host.WorkspaceRoot is not null ? Path.Combine(_host.WorkspaceRoot, row.FileName) : row.FileName;
                if (File.Exists(full))
                    await _host.OpenFileAsync(full);
            }
        };

        var covBtn = new Button { Content = "Collect XPlat Code Coverage", FontSize = 11.5, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6) };
        covBtn.Click += async (_, _) => await CollectCoverageAsync();

        var benchBtn = new Button { Content = "Find [Benchmark] Classes", FontSize = 11.5, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6) };
        benchBtn.Click += (_, _) => ScanBenchmarks();

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6 };
        toolbar.Children.Add(covBtn);
        toolbar.Children.Add(benchBtn);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(8) };
        root.Children.Add(toolbar);
        Grid.SetRow(_grid, 1);
        root.Children.Add(_grid);
        Grid.SetRow(_status, 2);
        root.Children.Add(_status);
        Content = root;

        _status.Text = "Run `dotnet test --collect:\"XPlat Code Coverage\"` or scan for [Benchmark] classes.";
    }

    private async Task CollectCoverageAsync()
    {
        var root = _host.WorkspaceRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            _status.Text = "Open a .NET workspace first.";
            return;
        }

        var resultsDir = Path.Combine(Path.GetTempPath(), "MahakalaCoverage", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(resultsDir);
        _status.Text = "Running dotnet test with XPlat Code Coverage...";
        try
        {
            var res = await _runner.RunAsync(new ProcessRequest("dotnet",
                ["test", "--collect:XPlat Code Coverage", "--results-directory", resultsDir], root));

            var cobertura = Directory.EnumerateFiles(resultsDir, "coverage.cobertura.xml", SearchOption.AllDirectories).FirstOrDefault();
            if (cobertura is null)
            {
                _status.Text = $"dotnet test exited {res.ExitCode} without producing coverage.cobertura.xml (add coverlet.collector to test project).";
                return;
            }

            var doc = XDocument.Load(cobertura);
            var rows = doc.Descendants("class")
                .Select(c =>
                {
                    var name = c.Attribute("name")?.Value ?? "?";
                    var file = c.Attribute("filename")?.Value ?? "";
                    var lr = double.TryParse(c.Attribute("line-rate")?.Value, CultureInfo.InvariantCulture, out var l) ? $"{l * 100:F1}%" : "-";
                    var br = double.TryParse(c.Attribute("branch-rate")?.Value, CultureInfo.InvariantCulture, out var b) ? $"{b * 100:F1}%" : "-";
                    return new CoverageRow(name, file, lr, br);
                })
                .OrderBy(r => r.ClassName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _grid.ItemsSource = rows;
            _status.Text = $"Parsed {rows.Count} class(es) from Cobertura coverage report.";
        }
        catch (Exception ex)
        {
            _status.Text = $"Coverage failed: {ex.Message}";
        }
    }

    private void ScanBenchmarks()
    {
        var root = _host.WorkspaceRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            return;

        var rows = new List<CoverageRow>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            if (file.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) || file.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var txt = File.ReadAllText(file);
                if (txt.Contains("[Benchmark", StringComparison.Ordinal))
                    rows.Add(new CoverageRow(Path.GetFileNameWithoutExtension(file), file, "Benchmark", "Release"));
            }
            catch { }
        }
        _grid.ItemsSource = rows;
        _status.Text = $"Found {rows.Count} BenchmarkDotNet file(s).";
    }
}
