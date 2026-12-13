using System;
using System.Collections.Generic;
using System.Diagnostics;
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

namespace Mahakala.Extensions.PortMonitor;

public sealed class PortMonitorExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "PortMonitor",
            "Ports & Processes",
            "Bottom",
            _ => new PortMonitorPanel(context.ProcessRunner)));
        context.Logger.Info("Local Ports & Process Monitor extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Local Ports & Process Monitor extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

public sealed record ListeningPortRow(int Port, string Endpoint, int Pid, string ProcessName, double MemoryMb);

internal sealed class PortMonitorPanel : UserControl
{
    private readonly IProcessRunner _runner;
    private readonly TextBox _filterBox = new() { PlaceholderText = "Filter by port or process...", FontSize = 11, MinWidth = 200 };
    private readonly DataGrid _grid;
    private readonly TextBlock _statusText = new() { Text = "Click Refresh to inspect listening TCP ports.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };
    private List<ListeningPortRow> _allRows = [];

    public PortMonitorPanel(IProcessRunner runner)
    {
        _runner = runner;

        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserReorderColumns = true,
            CanUserResizeColumns = true,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            FontSize = 11,
            Background = Brushes.Transparent
        };
        _grid.Columns.Add(new DataGridTextColumn { Header = "Port", Binding = new Binding(nameof(ListeningPortRow.Port)), Width = new DataGridLength(75) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Endpoint", Binding = new Binding(nameof(ListeningPortRow.Endpoint)), Width = new DataGridLength(170) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "PID", Binding = new Binding(nameof(ListeningPortRow.Pid)), Width = new DataGridLength(75) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Process", Binding = new Binding(nameof(ListeningPortRow.ProcessName)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Memory (MB)", Binding = new Binding(nameof(ListeningPortRow.MemoryMb)), Width = new DataGridLength(100) });

        var refreshBtn = new Button { Content = "Refresh", FontSize = 11, Padding = new Thickness(10, 3) };
        refreshBtn.Click += async (_, _) => await RefreshAsync();

        var killBtn = new Button { Content = "Kill Selected Process", FontSize = 11, Padding = new Thickness(10, 3) };
        killBtn.Click += async (_, _) => await KillSelectedAsync();

        _filterBox.TextChanged += (_, _) => ApplyFilter();

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(6, 4) };
        toolbar.Children.Add(_filterBox);
        toolbar.Children.Add(refreshBtn);
        toolbar.Children.Add(killBtn);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        root.Children.Add(toolbar);
        Grid.SetRow(_statusText, 1);
        _statusText.Margin = new Thickness(6, 0, 6, 4);
        root.Children.Add(_statusText);
        Grid.SetRow(_grid, 2);
        root.Children.Add(_grid);
        Content = root;

        AttachedToVisualTree += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _statusText.Text = "Scanning listening TCP ports...";
        var rows = new List<ListeningPortRow>();
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var netstat = Path.Combine(Environment.SystemDirectory, "netstat.exe");
                var res = await _runner.RunAsync(new ProcessRequest(netstat, ["-ano", "-p", "TCP"], Environment.CurrentDirectory));
                var seen = new HashSet<(int Port, int Pid)>();

                foreach (var line in res.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 5 || !parts[0].Equals("TCP", StringComparison.OrdinalIgnoreCase) || !parts[3].Equals("LISTENING", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!int.TryParse(parts[4], out var pid))
                        continue;

                    var ep = parts[1];
                    var colon = ep.LastIndexOf(':');
                    if (colon < 0 || !int.TryParse(ep[(colon + 1)..], out var port))
                        continue;
                    if (!seen.Add((port, pid)))
                        continue;

                    var procName = "?";
                    double memMb = 0;
                    try
                    {
                        using var p = Process.GetProcessById(pid);
                        procName = p.ProcessName;
                        memMb = Math.Round(p.WorkingSet64 / (1024.0 * 1024.0), 1);
                    }
                    catch { }

                    rows.Add(new ListeningPortRow(port, ep, pid, procName, memMb));
                }
            }
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Scan error: {ex.Message}";
        }

        _allRows = rows.OrderBy(r => r.Port).ToList();
        ApplyFilter();
        _statusText.Text = $"{_allRows.Count} listening TCP port(s).";
    }

    private void ApplyFilter()
    {
        var q = _filterBox.Text?.Trim();
        _grid.ItemsSource = string.IsNullOrWhiteSpace(q)
            ? _allRows
            : _allRows.Where(r => r.Port.ToString().Contains(q, StringComparison.OrdinalIgnoreCase)
                                  || r.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private async Task KillSelectedAsync()
    {
        if (_grid.SelectedItem is not ListeningPortRow row) return;
        try
        {
            using var p = Process.GetProcessById(row.Pid);
            p.Kill(entireProcessTree: true);
            _statusText.Text = $"Terminated {row.ProcessName} (PID {row.Pid}).";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Could not kill PID {row.Pid}: {ex.Message}";
        }
    }
}
