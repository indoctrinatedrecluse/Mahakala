using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.SolutionExplorer;

public sealed class SolutionExplorerExtension : IMahakalaExtension
{
    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        context.RegisterPanel(new PanelContribution(
            "SolutionExplorer",
            "Solution",
            "Left",
            host => new SolutionExplorerPanel(host, context.ProcessRunner)));
        context.Logger.Info("Solution & Dependency Explorer extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class SolutionExplorerPanel : UserControl
{
    private static readonly Regex SlnProjRegex = new(
        @"^Project\(""(?<type>\{[^}]+\})""\)\s*=\s*""(?<name>[^""]+)""\s*,\s*""(?<path>[^""]+)""\s*,",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private readonly IWorkspaceHostContext _host;
    private readonly IProcessRunner _runner;
    private readonly ComboBox _slnPicker = new() { FontSize = 11.5, MinWidth = 180 };
    private readonly TreeView _tree = new() { Background = Brushes.Transparent };
    private readonly TextBlock _status = new() { FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };
    private readonly List<string> _solutions = [];
    private string? _selectedTarget;

    public SolutionExplorerPanel(IWorkspaceHostContext host, IProcessRunner runner)
    {
        _host = host;
        _runner = runner;

        var refreshBtn = new Button { Content = "Scan", FontSize = 11, Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(6) };
        refreshBtn.Click += (_, _) => ScanWorkspace();

        var buildBtn = new Button
        {
            Content = "dotnet build",
            FontSize = 11,
            Padding = new Thickness(8, 4),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.Parse("#2B313D")),
            Foreground = new SolidColorBrush(Color.Parse("#4EC9B0"))
        };
        buildBtn.Click += async (_, _) => await RunDotNetAsync("build");

        var restoreBtn = new Button { Content = "restore", FontSize = 11, Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(6) };
        restoreBtn.Click += async (_, _) => await RunDotNetAsync("restore");

        _slnPicker.SelectionChanged += (_, _) =>
        {
            if (_slnPicker.SelectedIndex >= 0 && _slnPicker.SelectedIndex < _solutions.Count)
            {
                _selectedTarget = _solutions[_slnPicker.SelectedIndex];
                RenderTree(_selectedTarget);
            }
        };

        _tree.DoubleTapped += async (_, _) =>
        {
            if (_tree.SelectedItem is TreeViewItem { Tag: string filePath } && File.Exists(filePath))
                await _host.OpenFileAsync(filePath);
        };

        var openCsprojItem = new MenuItem { Header = "Open Project File" };
        openCsprojItem.Click += async (_, _) =>
        {
            if (_tree.SelectedItem is TreeViewItem { Tag: string filePath } && File.Exists(filePath))
                await _host.OpenFileAsync(filePath);
        };
        var buildProjItem = new MenuItem { Header = "Build Selected Project" };
        buildProjItem.Click += async (_, _) =>
        {
            if (_tree.SelectedItem is TreeViewItem { Tag: string filePath } && File.Exists(filePath))
            {
                _status.Text = $"Building {Path.GetFileName(filePath)}...";
                var res = await _runner.RunAsync(new ProcessRequest("dotnet", ["build", filePath], Path.GetDirectoryName(filePath)!));
                _status.Text = res.ExitCode == 0 ? $"Built {Path.GetFileName(filePath)}." : $"Build failed (exit {res.ExitCode}).";
            }
        };
        var cleanProjItem = new MenuItem { Header = "Clean Selected Project" };
        cleanProjItem.Click += async (_, _) =>
        {
            if (_tree.SelectedItem is TreeViewItem { Tag: string filePath } && File.Exists(filePath))
            {
                var res = await _runner.RunAsync(new ProcessRequest("dotnet", ["clean", filePath], Path.GetDirectoryName(filePath)!));
                _status.Text = res.ExitCode == 0 ? $"Cleaned {Path.GetFileName(filePath)}." : $"Clean failed (exit {res.ExitCode}).";
            }
        };
        _tree.ContextMenu = new ContextMenu { Items = { openCsprojItem, buildProjItem, cleanProjItem } };

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        toolbar.Children.Add(_slnPicker);
        toolbar.Children.Add(refreshBtn);
        toolbar.Children.Add(buildBtn);
        toolbar.Children.Add(restoreBtn);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(8) };
        root.Children.Add(toolbar);
        Grid.SetRow(_tree, 1);
        root.Children.Add(_tree);
        Grid.SetRow(_status, 2);
        root.Children.Add(_status);
        Content = root;

        _host.WorkspaceChanged += (_, _) => ScanWorkspace();
        ScanWorkspace();
    }

    private void ScanWorkspace()
    {
        _solutions.Clear();
        _tree.ItemsSource = null;
        var root = _host.WorkspaceRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            _status.Text = "Open a folder or .NET solution to inspect projects.";
            return;
        }

        try
        {
            foreach (var ext in new[] { "*.slnx", "*.sln", "*.csproj", "*.fsproj", "*.vbproj" })
            {
                _solutions.AddRange(Directory.EnumerateFiles(root, ext, new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true
                }).Where(p => !p.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) && !p.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase))
                  .Take(30));
            }

            _slnPicker.ItemsSource = _solutions.Select(p => Path.GetRelativePath(root, p)).ToList();
            if (_solutions.Count > 0)
            {
                _slnPicker.SelectedIndex = 0;
            }
            else
            {
                _status.Text = "No .sln, .slnx, or .*proj files found in workspace.";
            }
        }
        catch (Exception ex)
        {
            _status.Text = $"Scan error: {ex.Message}";
        }
    }

    private void RenderTree(string targetPath)
    {
        var dir = Path.GetDirectoryName(targetPath)!;
        var ext = Path.GetExtension(targetPath).ToLowerInvariant();
        var projectFiles = new List<string>();

        try
        {
            if (ext == ".slnx")
            {
                var doc = XDocument.Load(targetPath);
                foreach (var el in doc.Descendants("Project"))
                {
                    var rel = el.Attribute("Path")?.Value;
                    if (!string.IsNullOrWhiteSpace(rel))
                        projectFiles.Add(Path.GetFullPath(Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar))));
                }
            }
            else if (ext == ".sln")
            {
                var txt = File.ReadAllText(targetPath);
                foreach (Match m in SlnProjRegex.Matches(txt))
                {
                    if (m.Groups["type"].Value.Equals("{2150E333-8FDC-42A3-9474-1A3956D46DE8}", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var rel = m.Groups["path"].Value.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
                    if (rel.EndsWith("proj", StringComparison.OrdinalIgnoreCase))
                        projectFiles.Add(Path.GetFullPath(Path.Combine(dir, rel)));
                }
            }
            else
            {
                projectFiles.Add(targetPath);
            }
        }
        catch (Exception ex)
        {
            _status.Text = $"Parse error: {ex.Message}";
            return;
        }

        var nodes = new List<TreeViewItem>();
        foreach (var projPath in projectFiles.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            nodes.Add(BuildProjectNode(projPath));
        }

        _tree.ItemsSource = nodes;
        _status.Text = $"{Path.GetFileName(targetPath)} · {nodes.Count} project(s) (double-click to open)";
    }

    private static TreeViewItem BuildProjectNode(string projPath)
    {
        var name = Path.GetFileNameWithoutExtension(projPath);
        var children = new List<TreeViewItem>();
        var tfm = "";
        var output = "Library";

        try
        {
            var doc = XDocument.Load(projPath);
            var root = doc.Root;
            if (root is not null)
            {
                tfm = root.Descendants("TargetFramework").FirstOrDefault()?.Value?.Trim()
                      ?? root.Descendants("TargetFrameworks").FirstOrDefault()?.Value?.Trim()
                      ?? "";
                output = root.Descendants("OutputType").FirstOrDefault()?.Value?.Trim() ?? output;

                var projRefs = root.Descendants("ProjectReference")
                    .Select(e => e.Attribute("Include")?.Value)
                    .Where(v => !string.IsNullOrWhiteSpace(v))
                    .Select(v => new TreeViewItem { Header = $"↳ {Path.GetFileNameWithoutExtension(v)}", Tag = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(projPath)!, v!)) })
                    .ToList();
                if (projRefs.Count > 0)
                    children.Add(new TreeViewItem { Header = $"Project References ({projRefs.Count})", ItemsSource = projRefs });

                var pkgRefs = root.Descendants("PackageReference")
                    .Select(e =>
                    {
                        var id = e.Attribute("Include")?.Value ?? "?";
                        var ver = e.Attribute("Version")?.Value ?? e.Element("Version")?.Value ?? "";
                        return new TreeViewItem { Header = string.IsNullOrEmpty(ver) ? id : $"{id} ({ver})" };
                    })
                    .ToList();
                if (pkgRefs.Count > 0)
                    children.Add(new TreeViewItem { Header = $"NuGet Packages ({pkgRefs.Count})", ItemsSource = pkgRefs });
            }
        }
        catch { }

        var badge = string.IsNullOrEmpty(tfm) ? output : $"{tfm} · {output}";
        return new TreeViewItem
        {
            Header = $"◈ {name}  [{badge}]",
            Tag = projPath,
            IsExpanded = true,
            ItemsSource = children
        };
    }

    private async Task RunDotNetAsync(string verb)
    {
        if (string.IsNullOrWhiteSpace(_selectedTarget))
            return;
        _status.Text = $"Running dotnet {verb}...";
        try
        {
            var res = await _runner.RunAsync(new ProcessRequest("dotnet", [verb, _selectedTarget], Path.GetDirectoryName(_selectedTarget)!));
            _status.Text = res.ExitCode == 0 ? $"dotnet {verb} succeeded." : $"dotnet {verb} failed (exit {res.ExitCode}).";
        }
        catch (Exception ex)
        {
            _status.Text = $"Error: {ex.Message}";
        }
    }
}
