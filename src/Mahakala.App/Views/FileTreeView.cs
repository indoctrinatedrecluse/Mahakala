using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mahakala.Core;

namespace Mahakala.App.Views;

public sealed class FileTreeView : UserControl
{
    private static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", "node_modules", "bin", "obj"
    };

    private readonly IAppLogger _logger;
    private readonly TextBlock _headerPath;
    private readonly TreeView _tree;
    private readonly ObservableCollection<FileTreeNode> _roots = [];
    private Dictionary<string, GitChangeStatus> _gitStatusMap = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _debounceCts;
    private string? _workspaceRoot;

    public FileTreeView(IAppLogger logger)
    {
        _logger = logger;

        _headerPath = new TextBlock
        {
            Text = "No folder open",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(6, 4)
        };

        var refreshBtn = new Button { Content = "↻", FontSize = 12, Padding = new Thickness(6, 2) };
        refreshBtn.Click += (_, _) => Refresh();
        var openFolderBtn = new Button { Content = "Open Folder...", FontSize = 11, Padding = new Thickness(8, 2) };
        openFolderBtn.Click += (_, _) => OpenFolderRequested?.Invoke(this, EventArgs.Empty);

        var toolbar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            Margin = new Thickness(4, 4, 4, 2)
        };
        toolbar.Children.Add(_headerPath);
        Grid.SetColumn(openFolderBtn, 1);
        toolbar.Children.Add(openFolderBtn);
        Grid.SetColumn(refreshBtn, 2);
        toolbar.Children.Add(refreshBtn);

        _tree = new TreeView
        {
            ItemsSource = _roots,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            ItemTemplate = new FuncTreeDataTemplate<FileTreeNode>(
                (node, _) => BuildNodeControl(node),
                node => node.Children)
        };
        _tree.ContainerPrepared += (_, e) =>
        {
            if (e.Container is TreeViewItem tvi && tvi.DataContext is FileTreeNode node)
            {
                tvi.IsExpanded = node.IsExpanded;
                tvi.PropertyChanged += (_, args) =>
                {
                    if (args.Property == TreeViewItem.IsExpandedProperty)
                        node.IsExpanded = tvi.IsExpanded;
                };
            }
        };

        _tree.DoubleTapped += (_, _) =>
        {
            if (_tree.SelectedItem is FileTreeNode { IsDirectory: false } node)
                FileOpenRequested?.Invoke(this, node.FullPath);
        };
        _tree.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _tree.SelectedItem is FileTreeNode { IsDirectory: false } node)
            {
                FileOpenRequested?.Invoke(this, node.FullPath);
                e.Handled = true;
            }
        };
        _tree.ContextMenu = BuildContextMenu();

        var rootGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        rootGrid.Children.Add(toolbar);
        Grid.SetRow(_tree, 1);
        rootGrid.Children.Add(_tree);

        Content = rootGrid;
    }

    public event EventHandler<string>? FileOpenRequested;
    public event EventHandler? OpenFolderRequested;
    public event EventHandler<string>? OpenInTerminalRequested;
    public event EventHandler? WorkspaceFilesChanged;

    public void SetWorkspaceRoot(string? root)
    {
        _workspaceRoot = root is null ? null : Path.GetFullPath(root);
        _headerPath.Text = _workspaceRoot is null ? "No folder open" : Path.GetFileName(_workspaceRoot);
        SetupWatcher(_workspaceRoot);
        Refresh();
    }

    public void UpdateGitStatuses(string? repoRoot, IReadOnlyList<GitFileChange> changes)
    {
        var map = new Dictionary<string, GitChangeStatus>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (repoRoot is not null)
        {
            foreach (var change in changes)
            {
                var full = Path.GetFullPath(Path.Combine(repoRoot, change.RelativePath));
                map[full] = change.Status;
            }
        }
        _gitStatusMap = map;
        ApplyGitStatusRecursive(_roots);
    }

    public void Refresh()
    {
        var expandedPaths = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        CollectExpandedPaths(_roots, expandedPaths);

        _roots.Clear();
        if (_workspaceRoot is null || !Directory.Exists(_workspaceRoot))
            return;

        try
        {
            PopulateDirectory(_workspaceRoot, _roots, expandedPaths);
            ApplyGitStatusRecursive(_roots);
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, "FileTree", $"Failed to enumerate workspace: {ex.Message}");
        }
    }

    private static void CollectExpandedPaths(IEnumerable<FileTreeNode> nodes, HashSet<string> expandedPaths)
    {
        foreach (var node in nodes)
        {
            if (node.IsDirectory && node.IsExpanded)
            {
                expandedPaths.Add(node.FullPath);
                CollectExpandedPaths(node.Children, expandedPaths);
            }
        }
    }

    private void PopulateDirectory(string dirPath, ObservableCollection<FileTreeNode> target, HashSet<string> expandedPaths)
    {
        try
        {
            var dirs = Directory.EnumerateDirectories(dirPath)
                .Where(d => !IgnoredFolders.Contains(Path.GetFileName(d)))
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase);

            foreach (var dir in dirs)
            {
                var node = new FileTreeNode(Path.GetFileName(dir), dir, isDirectory: true)
                {
                    IsExpanded = expandedPaths.Contains(dir)
                };
                PopulateDirectory(dir, node.Children, expandedPaths);
                target.Add(node);
            }

            var files = Directory.EnumerateFiles(dirPath)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                target.Add(new FileTreeNode(Path.GetFileName(file), file, isDirectory: false));
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    private void ApplyGitStatusRecursive(IEnumerable<FileTreeNode> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.IsDirectory)
            {
                ApplyGitStatusRecursive(node.Children);
                var hasChildChange = node.Children.Any(c => !string.IsNullOrEmpty(c.GitBadge));
                node.SetGitBadge(hasChildChange ? "•" : string.Empty, "#E2C08D");
            }
            else if (_gitStatusMap.TryGetValue(node.FullPath, out var status))
            {
                var (badge, color) = status switch
                {
                    GitChangeStatus.Added => ("A", "#73C991"),
                    GitChangeStatus.Untracked => ("U", "#73C991"),
                    GitChangeStatus.Deleted => ("D", "#F14C4C"),
                    GitChangeStatus.Renamed => ("R", "#73C991"),
                    GitChangeStatus.Conflicted => ("!", "#F14C4C"),
                    _ => ("M", "#E2C08D")
                };
                node.SetGitBadge(badge, color);
            }
            else
            {
                node.SetGitBadge(string.Empty, "#AEB3BD");
            }
        }
    }

    private Control BuildNodeControl(FileTreeNode node)
    {
        var icon = new TextBlock
        {
            Text = node.IsDirectory ? "▸" : "•",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse(node.IsDirectory ? "#D5A65A" : "#7F848E")),
            VerticalAlignment = VerticalAlignment.Center
        };
        var name = new TextBlock
        {
            Text = node.Name,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse(node.IsDirectory ? "#E6E2DA" : "#C9CDD6")),
            VerticalAlignment = VerticalAlignment.Center
        };
        var badge = new TextBlock
        {
            Text = node.GitBadge,
            FontSize = 11,
            FontWeight = FontWeight.Bold,
            Foreground = new SolidColorBrush(Color.Parse(node.GitBadgeColor)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 4, 0)
        };
        node.BadgeTextBlock = badge;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
        grid.Children.Add(icon);
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        Grid.SetColumn(badge, 2);
        grid.Children.Add(badge);
        return grid;
    }

    private ContextMenu BuildContextMenu()
    {
        var openItem = new MenuItem { Header = "Open" };
        openItem.Click += (_, _) =>
        {
            if (_tree.SelectedItem is FileTreeNode { IsDirectory: false } node)
                FileOpenRequested?.Invoke(this, node.FullPath);
        };

        var newFileItem = new MenuItem { Header = "New File..." };
        newFileItem.Click += async (_, _) => await CreateEntryAsync(isDirectory: false);

        var newFolderItem = new MenuItem { Header = "New Folder..." };
        newFolderItem.Click += async (_, _) => await CreateEntryAsync(isDirectory: true);

        var renameItem = new MenuItem { Header = "Rename..." };
        renameItem.Click += async (_, _) => await RenameSelectedAsync();

        var deleteItem = new MenuItem { Header = "Delete" };
        deleteItem.Click += async (_, _) => await DeleteSelectedAsync();

        var terminalItem = new MenuItem { Header = "Open in Terminal" };
        terminalItem.Click += (_, _) =>
        {
            var dir = GetTargetDirectory();
            if (dir is not null)
                OpenInTerminalRequested?.Invoke(this, dir);
        };

        var revealItem = new MenuItem { Header = "Reveal in File Explorer" };
        revealItem.Click += (_, _) =>
        {
            var target = (_tree.SelectedItem as FileTreeNode)?.FullPath ?? _workspaceRoot;
            if (target is not null && OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{target}\"") { UseShellExecute = true });
        };

        var refreshItem = new MenuItem { Header = "Refresh" };
        refreshItem.Click += (_, _) => Refresh();

        return new ContextMenu
        {
            Items =
            {
                openItem,
                new Separator(),
                newFileItem,
                newFolderItem,
                renameItem,
                deleteItem,
                new Separator(),
                terminalItem,
                revealItem,
                refreshItem
            }
        };
    }

    private string? GetTargetDirectory()
    {
        if (_tree.SelectedItem is FileTreeNode node)
            return node.IsDirectory ? node.FullPath : Path.GetDirectoryName(node.FullPath);
        return _workspaceRoot;
    }

    private async Task CreateEntryAsync(bool isDirectory)
    {
        var targetDir = GetTargetDirectory();
        if (targetDir is null)
            return;

        var name = await PromptTextAsync(
            isDirectory ? "New Folder" : "New File",
            isDirectory ? "Enter folder name:" : "Enter file name (e.g. Token.sol):",
            string.Empty);
        if (string.IsNullOrWhiteSpace(name))
            return;

        try
        {
            var fullPath = Path.Combine(targetDir, name.Trim());
            if (isDirectory)
                Directory.CreateDirectory(fullPath);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                await File.WriteAllTextAsync(fullPath, string.Empty);
                FileOpenRequested?.Invoke(this, fullPath);
            }
            Refresh();
            WorkspaceFilesChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, "FileTree", $"Could not create '{name}': {ex.Message}");
        }
    }

    private async Task RenameSelectedAsync()
    {
        if (_tree.SelectedItem is not FileTreeNode node)
            return;
        var newName = await PromptTextAsync("Rename", "Enter new name:", node.Name);
        if (string.IsNullOrWhiteSpace(newName) || newName == node.Name)
            return;

        try
        {
            var parent = Path.GetDirectoryName(node.FullPath)!;
            var destination = Path.Combine(parent, newName.Trim());
            if (node.IsDirectory)
                Directory.Move(node.FullPath, destination);
            else
                File.Move(node.FullPath, destination);
            Refresh();
            WorkspaceFilesChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, "FileTree", $"Could not rename '{node.Name}': {ex.Message}");
        }
    }

    private async Task DeleteSelectedAsync()
    {
        if (_tree.SelectedItem is not FileTreeNode node)
            return;
        var confirmed = await ConfirmAsync("Delete", $"Delete '{node.Name}'?");
        if (!confirmed)
            return;

        try
        {
            if (node.IsDirectory)
                Directory.Delete(node.FullPath, recursive: true);
            else
                File.Delete(node.FullPath);
            Refresh();
            WorkspaceFilesChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, "FileTree", $"Could not delete '{node.Name}': {ex.Message}");
        }
    }

    private async Task<string?> PromptTextAsync(string title, string prompt, string initialValue)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return null;

        var box = new TextBox { Text = initialValue, MinWidth = 300 };
        string? result = null;
        var dialog = new Window
        {
            Title = title,
            Width = 380,
            Height = 150,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Background = new SolidColorBrush(Color.Parse("#191C23"))
        };

        var okBtn = new Button { Content = "OK", IsDefault = true };
        okBtn.Click += (_, _) => { result = box.Text; dialog.Close(); };
        var cancelBtn = new Button { Content = "Cancel", IsCancel = true };
        cancelBtn.Click += (_, _) => dialog.Close();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(okBtn);

        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = prompt, Foreground = Brushes.White });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        dialog.Content = panel;

        await dialog.ShowDialog(owner);
        return result;
    }

    private async Task<bool> ConfirmAsync(string title, string message)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return false;

        var confirmed = false;
        var dialog = new Window
        {
            Title = title,
            Width = 360,
            Height = 135,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Background = new SolidColorBrush(Color.Parse("#191C23"))
        };

        var okBtn = new Button { Content = "Delete", IsDefault = true };
        okBtn.Click += (_, _) => { confirmed = true; dialog.Close(); };
        var cancelBtn = new Button { Content = "Cancel", IsCancel = true };
        cancelBtn.Click += (_, _) => dialog.Close();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(okBtn);

        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 14 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White });
        panel.Children.Add(buttons);
        dialog.Content = panel;

        await dialog.ShowDialog(owner);
        return confirmed;
    }

    private void SetupWatcher(string? root)
    {
        _watcher?.Dispose();
        _watcher = null;
        if (root is null || !Directory.Exists(root))
            return;

        try
        {
            _watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
            };
            FileSystemEventHandler handler = (_, e) =>
            {
                if (e.FullPath.Contains("\\.git\\", StringComparison.OrdinalIgnoreCase)
                    || e.FullPath.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase)
                    || e.FullPath.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase)
                    || e.FullPath.Contains("\\node_modules\\", StringComparison.OrdinalIgnoreCase))
                    return;

                ScheduleDebouncedRefresh();
            };
            _watcher.Created += handler;
            _watcher.Deleted += handler;
            _watcher.Renamed += (s, e) => handler(s, e);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Warning, "FileTree", $"FileSystemWatcher unavailable: {ex.Message}");
        }
    }

    private void ScheduleDebouncedRefresh()
    {
        _debounceCts?.Cancel();
        _debounceCts = new CancellationTokenSource();
        var token = _debounceCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, token);
                Dispatcher.UIThread.Post(() =>
                {
                    Refresh();
                    WorkspaceFilesChanged?.Invoke(this, EventArgs.Empty);
                });
            }
            catch (OperationCanceledException) { }
        }, token);
    }

    public sealed class FileTreeNode(string name, string fullPath, bool isDirectory)
    {
        public string Name { get; } = name;
        public string FullPath { get; } = fullPath;
        public bool IsDirectory { get; } = isDirectory;
        public bool IsExpanded { get; set; }
        public ObservableCollection<FileTreeNode> Children { get; } = [];
        public string GitBadge { get; private set; } = string.Empty;
        public string GitBadgeColor { get; private set; } = "#AEB3BD";
        internal TextBlock? BadgeTextBlock { get; set; }

        public void SetGitBadge(string badge, string color)
        {
            GitBadge = badge;
            GitBadgeColor = color;
            if (BadgeTextBlock is not null)
            {
                BadgeTextBlock.Text = badge;
                BadgeTextBlock.Foreground = new SolidColorBrush(Color.Parse(color));
            }
        }
    }
}
