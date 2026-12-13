using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mahakala.Contracts;

namespace Mahakala.Extensions.HotReload;

public sealed class HotReloadExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "HotReload",
            "Run / Hot Reload",
            "Bottom",
            host => new HotReloadPanel(context.CompilerResolver, context.ProcessRunner, host)));
        context.Logger.Info(".NET Run & Watch (Hot Reload) extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info(".NET Run & Watch (Hot Reload) extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class HotReloadPanel : UserControl
{
    private readonly ICompilerResolver _resolver;
    private readonly IProcessRunner _runner;
    private readonly IWorkspaceHostContext _host;

    private readonly ComboBox _projectCombo = new() { MinWidth = 200, FontSize = 11 };
    private readonly ComboBox _profileCombo = new() { MinWidth = 150, FontSize = 11 };
    private readonly CheckBox _watchCheck = new() { Content = "dotnet watch (Hot Reload)", IsChecked = true, FontSize = 11 };
    private readonly ListBox _outputList = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 11, FontFamily = new FontFamily("Consolas, Menlo, Monospace") };
    private readonly TextBlock _statusText = new() { Text = "Select a runnable .csproj and launch profile.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };

    private CancellationTokenSource? _runCts;

    public HotReloadPanel(ICompilerResolver resolver, IProcessRunner runner, IWorkspaceHostContext host)
    {
        _resolver = resolver;
        _runner = runner;
        _host = host;

        _projectCombo.SelectionChanged += (_, _) => LoadLaunchProfiles();

        var runBtn = new Button { Content = "▶ Run / Watch", FontSize = 11, Padding = new Thickness(10, 3) };
        runBtn.Click += async (_, _) => await StartAsync();

        var stopBtn = new Button { Content = "■ Stop", FontSize = 11, Padding = new Thickness(8, 3) };
        stopBtn.Click += (_, _) => _runCts?.Cancel();

        var refreshBtn = new Button { Content = "↻", FontSize = 12, Padding = new Thickness(6, 2) };
        refreshBtn.Click += (_, _) => RefreshProjects();

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(6, 4) };
        toolbar.Children.Add(_projectCombo);
        toolbar.Children.Add(_profileCombo);
        toolbar.Children.Add(refreshBtn);
        toolbar.Children.Add(_watchCheck);
        toolbar.Children.Add(runBtn);
        toolbar.Children.Add(stopBtn);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        root.Children.Add(toolbar);
        Grid.SetRow(_statusText, 1);
        _statusText.Margin = new Thickness(6, 0, 6, 4);
        root.Children.Add(_statusText);
        Grid.SetRow(_outputList, 2);
        root.Children.Add(_outputList);
        Content = root;

        AttachedToVisualTree += (_, _) => RefreshProjects();
    }

    private void RefreshProjects()
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(_host.WorkspaceRoot) && Directory.Exists(_host.WorkspaceRoot))
        {
            list.AddRange(Directory.EnumerateFiles(_host.WorkspaceRoot, "*.csproj", SearchOption.AllDirectories)
                .Where(p => !p.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) && !p.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase))
                .Select(p => Path.GetRelativePath(_host.WorkspaceRoot, p)));
        }
        _projectCombo.ItemsSource = list.Count > 0 ? list : new[] { "(no .csproj found)" };
        _projectCombo.SelectedIndex = 0;
    }

    private void LoadLaunchProfiles()
    {
        var profiles = new List<string> { "(default)" };
        if (_host.WorkspaceRoot is not null && _projectCombo.SelectedItem is string rel && !rel.StartsWith('('))
        {
            var projDir = Path.GetDirectoryName(Path.GetFullPath(Path.Combine(_host.WorkspaceRoot, rel)))!;
            var launchJson = Path.Combine(projDir, "Properties", "launchSettings.json");
            if (File.Exists(launchJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(launchJson));
                    if (doc.RootElement.TryGetProperty("profiles", out var profs))
                    {
                        foreach (var prop in profs.EnumerateObject())
                            profiles.Add(prop.Name);
                    }
                }
                catch { }
            }
        }
        _profileCombo.ItemsSource = profiles;
        _profileCombo.SelectedIndex = 0;
    }

    private async Task StartAsync()
    {
        if (_runCts is not null)
            _runCts.Cancel();

        if (_host.WorkspaceRoot is null || _projectCombo.SelectedItem is not string rel || rel.StartsWith('('))
        {
            _statusText.Text = "Open a workspace with a .csproj first.";
            return;
        }

        var csproj = Path.GetFullPath(Path.Combine(_host.WorkspaceRoot, rel));
        var projDir = Path.GetDirectoryName(csproj)!;
        var dotnet = await _resolver.ResolveAsync(new CompilerRequest("dotnet", projDir));
        if (!dotnet.IsResolved || dotnet.Toolchain is null)
        {
            _statusText.Text = dotnet.Message;
            return;
        }

        _outputList.Items.Clear();
        _runCts = new CancellationTokenSource();
        var args = new List<string>();
        if (_watchCheck.IsChecked == true)
            args.Add("watch");
        args.Add("run");
        args.Add("--project");
        args.Add(csproj);
        if (_profileCombo.SelectedItem is string prof && prof != "(default)")
        {
            args.Add("--launch-profile");
            args.Add(prof);
        }

        _statusText.Text = $"Running dotnet {string.Join(' ', args)}";
        var progress = new Progress<ProcessOutputLine>(line => Dispatcher.UIThread.Post(() =>
        {
            _outputList.Items.Add((line.IsError ? "[stderr] " : "") + line.Text);
            while (_outputList.Items.Count > 1000) _outputList.Items.RemoveAt(0);
            _outputList.ScrollIntoView(_outputList.Items[^1]!);
        }));

        try
        {
            var res = await _runner.RunAsync(new ProcessRequest(dotnet.Toolchain.ExecutablePath, args, projDir), progress, _runCts.Token);
            _statusText.Text = $"Exited with code {res.ExitCode}";
        }
        catch (OperationCanceledException)
        {
            _statusText.Text = "Stopped.";
        }
        finally
        {
            _runCts?.Dispose();
            _runCts = null;
        }
    }
}
