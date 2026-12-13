using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.EndpointsExplorer;

public sealed class EndpointsExplorerExtension : IMahakalaExtension
{
    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        context.RegisterPanel(new PanelContribution(
            "EndpointsExplorer",
            "Endpoints",
            "Bottom",
            host => new EndpointsExplorerPanel(host)));
        context.Logger.Info("ASP.NET Core Endpoints Explorer extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed record EndpointRow(string Method, string Route, string Handler, string FilePath, int Line);

internal sealed class EndpointsExplorerPanel : UserControl
{
    private static readonly Regex MinimalApiRegex = new(
        @"\.Map(?<verb>Get|Post|Put|Delete|Patch)\s*\(\s*""(?<route>[^""]+)""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex ControllerAttrRegex = new(
        @"\[Http(?<verb>Get|Post|Put|Delete|Patch)(?:\s*\(\s*""(?<route>[^""]*)""\s*\))?\]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex RoutePrefixRegex = new(
        @"\[Route\s*\(\s*""(?<prefix>[^""]+)""\s*\)\]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly IWorkspaceHostContext _host;
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
    };
    private readonly TextBlock _status = new() { FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };

    public EndpointsExplorerPanel(IWorkspaceHostContext host)
    {
        _host = host;

        _grid.Columns.Add(new DataGridTextColumn { Header = "Verb", Binding = new Binding(nameof(EndpointRow.Method)), Width = new DataGridLength(80) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Route", Binding = new Binding(nameof(EndpointRow.Route)), Width = new DataGridLength(260) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Handler", Binding = new Binding(nameof(EndpointRow.Handler)), Width = new DataGridLength(180) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "File", Binding = new Binding(nameof(EndpointRow.FilePath)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

        _grid.DoubleTapped += async (_, _) =>
        {
            if (_grid.SelectedItem is EndpointRow row)
                await _host.OpenFileAsync(row.FilePath, row.Line, 1);
        };

        var scanBtn = new Button { Content = "Scan ASP.NET Endpoints", FontSize = 11.5, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6) };
        scanBtn.Click += (_, _) => Scan();

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(8) };
        root.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { scanBtn } });
        Grid.SetRow(_grid, 1);
        root.Children.Add(_grid);
        Grid.SetRow(_status, 2);
        root.Children.Add(_status);
        Content = root;

        _host.WorkspaceChanged += (_, _) => Scan();
        Scan();
    }

    private void Scan()
    {
        var root = _host.WorkspaceRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            _grid.ItemsSource = Array.Empty<EndpointRow>();
            _status.Text = "Open an ASP.NET Core workspace to scan Minimal API & Controller endpoints.";
            return;
        }

        var rows = new List<EndpointRow>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            if (file.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase) || file.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var text = File.ReadAllText(file);
                var lines = text.Split(['\r', '\n']);
                var prefixMatch = RoutePrefixRegex.Match(text);
                var prefix = prefixMatch.Success ? "/" + prefixMatch.Groups["prefix"].Value.Trim('/') : string.Empty;

                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i];
                    var mMin = MinimalApiRegex.Match(line);
                    if (mMin.Success)
                    {
                        rows.Add(new EndpointRow(mMin.Groups["verb"].Value.ToUpperInvariant(), mMin.Groups["route"].Value,
                            "Minimal API", file, i + 1));
                    }

                    var mAttr = ControllerAttrRegex.Match(line);
                    if (mAttr.Success)
                    {
                        var sub = mAttr.Groups["route"].Value.Trim('/');
                        var route = string.IsNullOrEmpty(sub) ? (string.IsNullOrEmpty(prefix) ? "/" : prefix) : $"{prefix}/{sub}";
                        var handler = i + 1 < lines.Length ? lines[i + 1].Trim() : "Controller Action";
                        rows.Add(new EndpointRow(mAttr.Groups["verb"].Value.ToUpperInvariant(), route, handler, file, i + 1));
                    }
                }
            }
            catch { }
        }

        _grid.ItemsSource = rows;
        _status.Text = $"Found {rows.Count} ASP.NET Core endpoint(s) (double-click to jump to source).";
    }
}
