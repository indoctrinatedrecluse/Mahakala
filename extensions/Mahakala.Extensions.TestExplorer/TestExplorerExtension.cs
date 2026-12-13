using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.TestExplorer;

public sealed class TestExplorerExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "TestExplorer",
            "Test Explorer",
            "Bottom",
            host => new TestExplorerPanel(context.CompilerResolver, context.ProcessRunner, host)));
        context.Logger.Info("Visual Test Explorer extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Visual Test Explorer extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class TestExplorerPanel : UserControl
{
    private readonly ICompilerResolver _resolver;
    private readonly IProcessRunner _runner;
    private readonly IWorkspaceHostContext _host;

    private readonly ComboBox _targetCombo = new() { MinWidth = 220, FontSize = 11 };
    private readonly TextBlock _summaryText = new() { Text = "Click Discover to list .NET tests.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };
    private readonly ListBox _testsList = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 12, FontFamily = new FontFamily("Consolas, Menlo, Monospace") };
    private readonly TextBox _detailBox = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 11, Background = new SolidColorBrush(Color.Parse("#AA0E1014")) };

    private readonly List<TestCaseItem> _cases = [];

    public TestExplorerPanel(ICompilerResolver resolver, IProcessRunner runner, IWorkspaceHostContext host)
    {
        _resolver = resolver;
        _runner = runner;
        _host = host;

        var discoverBtn = new Button { Content = "Discover Tests", FontSize = 11, Padding = new Thickness(8, 3) };
        discoverBtn.Click += async (_, _) => await DiscoverAsync();

        var runAllBtn = new Button { Content = "▶ Run All", FontSize = 11, Padding = new Thickness(10, 3) };
        runAllBtn.Click += async (_, _) => await RunTestsAsync(filterName: null);

        var runSelBtn = new Button { Content = "▶ Run Selected", FontSize = 11, Padding = new Thickness(8, 3) };
        runSelBtn.Click += async (_, _) =>
        {
            if (_testsList.SelectedItem is TestCaseItem item)
                await RunTestsAsync(item.FullyQualifiedName);
        };

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(6, 4) };
        toolbar.Children.Add(_targetCombo);
        toolbar.Children.Add(discoverBtn);
        toolbar.Children.Add(runAllBtn);
        toolbar.Children.Add(runSelBtn);

        _testsList.SelectionChanged += (_, _) =>
        {
            if (_testsList.SelectedItem is TestCaseItem item)
                _detailBox.Text = item.Details;
        };

        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 8, Margin = new Thickness(6) };
        split.Children.Add(_testsList);
        Grid.SetColumn(_detailBox, 1);
        split.Children.Add(_detailBox);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        root.Children.Add(toolbar);
        Grid.SetRow(_summaryText, 1);
        _summaryText.Margin = new Thickness(6, 0, 6, 4);
        root.Children.Add(_summaryText);
        Grid.SetRow(split, 2);
        root.Children.Add(split);
        Content = root;

        AttachedToVisualTree += (_, _) => RefreshTargets();
    }

    private void RefreshTargets()
    {
        var targets = new List<string>();
        if (!string.IsNullOrWhiteSpace(_host.WorkspaceRoot) && Directory.Exists(_host.WorkspaceRoot))
        {
            targets.AddRange(Directory.EnumerateFiles(_host.WorkspaceRoot, "*.slnx", SearchOption.TopDirectoryOnly)
                .Concat(Directory.EnumerateFiles(_host.WorkspaceRoot, "*.sln", SearchOption.TopDirectoryOnly))
                .Concat(Directory.EnumerateFiles(_host.WorkspaceRoot, "*.csproj", SearchOption.AllDirectories)
                    .Where(p => !p.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) && !p.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase)))
                .Select(p => Path.GetRelativePath(_host.WorkspaceRoot, p)));
        }
        _targetCombo.ItemsSource = targets.Count > 0 ? targets : new[] { "(no .sln/.csproj in workspace)" };
        _targetCombo.SelectedIndex = 0;
    }

    private string? GetSelectedTarget()
    {
        if (_host.WorkspaceRoot is null || _targetCombo.SelectedItem is not string rel || rel.StartsWith('('))
            return null;
        return Path.GetFullPath(Path.Combine(_host.WorkspaceRoot, rel));
    }

    private async Task DiscoverAsync()
    {
        RefreshTargets();
        var target = GetSelectedTarget();
        if (target is null) { _summaryText.Text = "Open a .NET workspace first."; return; }

        var dotnet = await _resolver.ResolveAsync(new CompilerRequest("dotnet", Path.GetDirectoryName(target)!));
        if (!dotnet.IsResolved || dotnet.Toolchain is null) { _summaryText.Text = dotnet.Message; return; }

        _summaryText.Text = $"Discovering tests in {Path.GetFileName(target)}...";
        _cases.Clear();
        _testsList.Items.Clear();

        var res = await _runner.RunAsync(new ProcessRequest(
            dotnet.Toolchain.ExecutablePath,
            ["test", target, "--list-tests", "--nologo"],
            Path.GetDirectoryName(target)!));

        var inList = false;
        foreach (var raw in res.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw.Contains("The following Tests are available:", StringComparison.OrdinalIgnoreCase))
            {
                inList = true;
                continue;
            }
            if (inList && raw.StartsWith("    ", StringComparison.Ordinal))
            {
                var fqn = raw.Trim();
                var item = new TestCaseItem(fqn, "○", "Not run yet");
                _cases.Add(item);
                _testsList.Items.Add(item);
            }
        }
        _summaryText.Text = $"Discovered {_cases.Count} test(s).";
    }

    private async Task RunTestsAsync(string? filterName)
    {
        var target = GetSelectedTarget();
        if (target is null) return;

        var dotnet = await _resolver.ResolveAsync(new CompilerRequest("dotnet", Path.GetDirectoryName(target)!));
        if (!dotnet.IsResolved || dotnet.Toolchain is null) { _summaryText.Text = dotnet.Message; return; }

        var trxDir = Path.Combine(Path.GetTempPath(), "MahakalaTrx", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(trxDir);
        var trxFile = Path.Combine(trxDir, "results.trx");

        var args = new List<string> { "test", target, "--nologo", "--logger", $"trx;LogFileName={trxFile}" };
        if (!string.IsNullOrWhiteSpace(filterName))
        {
            args.Add("--filter");
            args.Add($"FullyQualifiedName~{filterName}");
        }

        _summaryText.Text = filterName is null ? "Running all tests..." : $"Running {filterName}...";
        var res = await _runner.RunAsync(new ProcessRequest(dotnet.Toolchain.ExecutablePath, args, Path.GetDirectoryName(target)!));

        if (File.Exists(trxFile))
            ApplyTrxResults(trxFile);
        else
            _detailBox.Text = res.StandardOutput + "\n" + res.StandardError;

        try { Directory.Delete(trxDir, true); } catch { }
    }

    private void ApplyTrxResults(string trxPath)
    {
        var doc = XDocument.Load(trxPath);
        XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
        var results = doc.Descendants(ns + "UnitTestResult").ToArray();
        var passed = 0;
        var failed = 0;
        var skipped = 0;

        foreach (var r in results)
        {
            var name = r.Attribute("testName")?.Value ?? "";
            var outcome = r.Attribute("outcome")?.Value ?? "Unknown";
            var duration = r.Attribute("duration")?.Value ?? "";
            var msg = r.Descendants(ns + "Message").FirstOrDefault()?.Value ?? "";
            var stack = r.Descendants(ns + "StackTrace").FirstOrDefault()?.Value ?? "";

            var badge = outcome switch
            {
                "Passed" => "✓",
                "Failed" => "✗",
                _ => "○"
            };
            if (outcome == "Passed") passed++;
            else if (outcome == "Failed") failed++;
            else skipped++;

            var details = $"{name}\nOutcome: {outcome}\nDuration: {duration}\n{msg}\n{stack}".Trim();
            var existing = _cases.FirstOrDefault(c => c.FullyQualifiedName.EndsWith(name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                existing.Badge = badge;
                existing.Details = details;
            }
            else
            {
                _cases.Add(new TestCaseItem(name, badge, details));
            }
        }

        _testsList.Items.Clear();
        foreach (var c in _cases)
            _testsList.Items.Add(c);
        _summaryText.Text = $"Results: {passed} Passed, {failed} Failed, {skipped} Skipped";
    }

    private sealed class TestCaseItem(string fqn, string badge, string details)
    {
        public string FullyQualifiedName { get; } = fqn;
        public string Badge { get; set; } = badge;
        public string Details { get; set; } = details;
        public override string ToString() => $"{Badge}  {FullyQualifiedName}";
    }
}
