using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.DockerStudio;

public sealed class DockerStudioExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "DockerStudio",
            "Docker Containers",
            "Bottom",
            host => new DockerStudioPanel(context.CompilerResolver, context.ProcessRunner, host)));
        context.Logger.Info("Docker & Container Workbench extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Docker & Container Workbench extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

public sealed record ContainerRow(string Id, string Names, string Image, string State, string Status, string Ports);

internal sealed class DockerStudioPanel : UserControl
{
    private readonly ICompilerResolver _resolver;
    private readonly IProcessRunner _runner;
    private readonly IWorkspaceHostContext _host;
    private readonly DataGrid _grid;
    private readonly TextBox _logsBox = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 11, Background = new SolidColorBrush(Color.Parse("#AA0E1014")) };
    private readonly TextBlock _statusText = new() { Text = "Click Refresh to query Docker/Podman containers.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };

    public DockerStudioPanel(ICompilerResolver resolver, IProcessRunner runner, IWorkspaceHostContext host)
    {
        _resolver = resolver;
        _runner = runner;
        _host = host;

        _grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            CanUserResizeColumns = true,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            FontSize = 11,
            Background = Brushes.Transparent
        };
        _grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = new Binding(nameof(ContainerRow.Names)), Width = new DataGridLength(150) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Image", Binding = new Binding(nameof(ContainerRow.Image)), Width = new DataGridLength(170) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "State", Binding = new Binding(nameof(ContainerRow.State)), Width = new DataGridLength(85) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Status", Binding = new Binding(nameof(ContainerRow.Status)), Width = new DataGridLength(150) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Ports", Binding = new Binding(nameof(ContainerRow.Ports)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

        var refreshBtn = new Button { Content = "Refresh", FontSize = 11, Padding = new Thickness(8, 3) };
        refreshBtn.Click += async (_, _) => await RefreshAsync();
        var startBtn = new Button { Content = "▶ Start", FontSize = 11, Padding = new Thickness(8, 3) };
        startBtn.Click += async (_, _) => await RunContainerCmdAsync("start");
        var stopBtn = new Button { Content = "■ Stop", FontSize = 11, Padding = new Thickness(8, 3) };
        stopBtn.Click += async (_, _) => await RunContainerCmdAsync("stop");
        var logsBtn = new Button { Content = "Tail Logs", FontSize = 11, Padding = new Thickness(8, 3) };
        logsBtn.Click += async (_, _) => await FetchLogsAsync();

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(6, 4) };
        toolbar.Children.Add(refreshBtn);
        toolbar.Children.Add(startBtn);
        toolbar.Children.Add(stopBtn);
        toolbar.Children.Add(logsBtn);

        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 8, Margin = new Thickness(6) };
        split.Children.Add(_grid);
        Grid.SetColumn(_logsBox, 1);
        split.Children.Add(_logsBox);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        root.Children.Add(toolbar);
        Grid.SetRow(_statusText, 1);
        _statusText.Margin = new Thickness(6, 0, 6, 4);
        root.Children.Add(_statusText);
        Grid.SetRow(split, 2);
        root.Children.Add(split);
        Content = root;

        AttachedToVisualTree += async (_, _) => await RefreshAsync();
    }

    private async Task<string?> ResolveDockerExeAsync()
    {
        var root = _host.WorkspaceRoot ?? Environment.CurrentDirectory;
        var res = await _resolver.ResolveAsync(new CompilerRequest("docker", root));
        if (res.IsResolved && res.Toolchain is not null) return res.Toolchain.ExecutablePath;
        var podman = await _resolver.ResolveAsync(new CompilerRequest("podman", root));
        return podman.IsResolved ? podman.Toolchain?.ExecutablePath : null;
    }

    private async Task RefreshAsync()
    {
        var exe = await ResolveDockerExeAsync();
        if (exe is null)
        {
            _statusText.Text = "Docker / Podman CLI was not found on PATH.";
            return;
        }

        var res = await _runner.RunAsync(new ProcessRequest(exe, ["ps", "-a", "--format", "{{json .}}"], Environment.CurrentDirectory));
        if (res.ExitCode != 0)
        {
            _statusText.Text = string.IsNullOrWhiteSpace(res.StandardError) ? "Docker daemon not running." : res.StandardError.Trim();
            return;
        }

        var rows = new List<ContainerRow>();
        foreach (var line in res.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                rows.Add(new ContainerRow(
                    r.TryGetProperty("ID", out var id) ? id.GetString() ?? "" : "",
                    r.TryGetProperty("Names", out var nm) ? nm.GetString() ?? "" : "",
                    r.TryGetProperty("Image", out var im) ? im.GetString() ?? "" : "",
                    r.TryGetProperty("State", out var st) ? st.GetString() ?? "" : "",
                    r.TryGetProperty("Status", out var su) ? su.GetString() ?? "" : "",
                    r.TryGetProperty("Ports", out var po) ? po.GetString() ?? "" : ""));
            }
            catch { }
        }
        _grid.ItemsSource = rows;
        _statusText.Text = $"{rows.Count} container(s) found.";
    }

    private async Task RunContainerCmdAsync(string subCmd)
    {
        if (_grid.SelectedItem is not ContainerRow row) return;
        var exe = await ResolveDockerExeAsync();
        if (exe is null) return;

        var res = await _runner.RunAsync(new ProcessRequest(exe, [subCmd, row.Id], Environment.CurrentDirectory));
        _statusText.Text = res.ExitCode == 0 ? $"{subCmd} {row.Names} succeeded." : res.StandardError.Trim();
        await RefreshAsync();
    }

    private async Task FetchLogsAsync()
    {
        if (_grid.SelectedItem is not ContainerRow row) return;
        var exe = await ResolveDockerExeAsync();
        if (exe is null) return;

        var res = await _runner.RunAsync(new ProcessRequest(exe, ["logs", "--tail", "150", row.Id], Environment.CurrentDirectory));
        _logsBox.Text = string.IsNullOrWhiteSpace(res.StandardOutput) ? res.StandardError : res.StandardOutput;
    }
}
