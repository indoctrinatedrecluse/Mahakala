using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Core;

namespace Mahakala.App.Views;

public sealed class GitStudioView : UserControl
{
    private readonly GitService _git;
    private readonly GitHubService _gitHub;
    private readonly IAppLogger _logger;

    private readonly TextBlock _statusLabel;
    private readonly ComboBox _branchCombo;
    private readonly TextBox _newBranchBox;
    private readonly TextBox _commitMessageBox;
    private readonly StackPanel _stagedList;
    private readonly StackPanel _changesList;
    private readonly TextBox _diffViewer;
    private readonly StackPanel _ghRunsList;
    private readonly StackPanel _ghPrsList;
    private readonly TextBlock _ghStatusText;
    private readonly Control _gitContent;
    private readonly Control _ghContent;
    private readonly Button _gitTabBtn;
    private readonly Button _ghTabBtn;

    private string? _workingDirectory;
    private GitRepositorySnapshot? _currentSnapshot;
    private bool _suppressBranchSelection;

    public GitStudioView(GitService git, GitHubService gitHub, IAppLogger logger)
    {
        _git = git;
        _gitHub = gitHub;
        _logger = logger;

        _statusLabel = new TextBlock { Text = "No repository loaded", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#8D929E")) };
        _branchCombo = new ComboBox { MinWidth = 130, FontSize = 11 };
        _branchCombo.SelectionChanged += async (_, _) => await OnBranchSelectedAsync();

        _newBranchBox = new TextBox { PlaceholderText = "new branch...", FontSize = 11, MinWidth = 100 };
        var createBranchBtn = new Button { Content = "+", FontSize = 11, Padding = new Thickness(7, 3) };
        createBranchBtn.Click += async (_, _) => await CreateBranchAsync();

        var fetchBtn = new Button { Content = "Fetch", FontSize = 11, Padding = new Thickness(6, 3) };
        fetchBtn.Click += async (_, _) => await RunRepoActionAsync(r => _git.FetchAsync(r), "Fetched");
        var pullBtn = new Button { Content = "Pull", FontSize = 11, Padding = new Thickness(6, 3) };
        pullBtn.Click += async (_, _) => await RunRepoActionAsync(r => _git.PullAsync(r), "Pulled");
        var pushBtn = new Button { Content = "Push", FontSize = 11, Padding = new Thickness(6, 3) };
        pushBtn.Click += async (_, _) => await RunRepoActionAsync(r => _git.PushAsync(r), "Pushed");
        var stashBtn = new Button { Content = "Stash", FontSize = 11, Padding = new Thickness(6, 3) };
        stashBtn.Click += async (_, _) => await RunRepoActionAsync(r => _git.StashAsync(r), "Stashed changes");
        var popStashBtn = new Button { Content = "Pop", FontSize = 11, Padding = new Thickness(6, 3) };
        popStashBtn.Click += async (_, _) => await RunRepoActionAsync(r => _git.PopStashAsync(r), "Popped stash");
        var refreshBtn = new Button { Content = "↻", FontSize = 12, Padding = new Thickness(6, 2) };
        refreshBtn.Click += async (_, _) => await RefreshAsync();

        var actionRow = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 4, LineSpacing = 4 };
        actionRow.Children.Add(_branchCombo);
        actionRow.Children.Add(_newBranchBox);
        actionRow.Children.Add(createBranchBtn);
        actionRow.Children.Add(fetchBtn);
        actionRow.Children.Add(pullBtn);
        actionRow.Children.Add(pushBtn);
        actionRow.Children.Add(stashBtn);
        actionRow.Children.Add(popStashBtn);
        actionRow.Children.Add(refreshBtn);

        _gitTabBtn = new Button { Content = "Changes", FontSize = 11, Padding = new Thickness(10, 4), FontWeight = FontWeight.SemiBold };
        _ghTabBtn = new Button { Content = "GitHub (gh)", FontSize = 11, Padding = new Thickness(10, 4) };
        _gitTabBtn.Click += (_, _) => ShowSubTab(gitTab: true);
        _ghTabBtn.Click += async (_, _) => { ShowSubTab(gitTab: false); await RefreshGitHubAsync(); };

        var subTabBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        subTabBar.Children.Add(_gitTabBtn);
        subTabBar.Children.Add(_ghTabBtn);

        _commitMessageBox = new TextBox
        {
            PlaceholderText = "Commit message...",
            AcceptsReturn = true,
            Height = 56,
            FontSize = 12
        };
        var commitBtn = new Button { Content = "Commit Staged", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Stretch };
        commitBtn.Click += async (_, _) => await CommitAsync();

        var stageAllBtn = new Button { Content = "Stage All", FontSize = 10, Padding = new Thickness(6, 2) };
        stageAllBtn.Click += async (_, _) => await RunRepoActionAsync(r => _git.StageAsync(r, []), "Staged all");
        var unstageAllBtn = new Button { Content = "Unstage All", FontSize = 10, Padding = new Thickness(6, 2) };
        unstageAllBtn.Click += async (_, _) => await RunRepoActionAsync(r => _git.UnstageAsync(r, []), "Unstaged all");

        var bulkRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        bulkRow.Children.Add(stageAllBtn);
        bulkRow.Children.Add(unstageAllBtn);

        _stagedList = new StackPanel { Spacing = 2 };
        _changesList = new StackPanel { Spacing = 2 };
        _diffViewer = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas, Menlo, Monospace"),
            FontSize = 11,
            Height = 140,
            Background = new SolidColorBrush(Color.Parse("#0E1014")),
            Foreground = new SolidColorBrush(Color.Parse("#C9CDD6")),
            PlaceholderText = "Click a changed file to inspect its diff..."
        };

        var gitScrollPanel = new StackPanel { Spacing = 8, Margin = new Thickness(4) };
        gitScrollPanel.Children.Add(_commitMessageBox);
        gitScrollPanel.Children.Add(commitBtn);
        gitScrollPanel.Children.Add(bulkRow);
        gitScrollPanel.Children.Add(new TextBlock { Text = "STAGED CHANGES", FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#8D929E")) });
        gitScrollPanel.Children.Add(_stagedList);
        gitScrollPanel.Children.Add(new TextBlock { Text = "CHANGES", FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#8D929E")), Margin = new Thickness(0, 4, 0, 0) });
        gitScrollPanel.Children.Add(_changesList);
        gitScrollPanel.Children.Add(new TextBlock { Text = "DIFF PREVIEW", FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#8D929E")), Margin = new Thickness(0, 4, 0, 0) });
        gitScrollPanel.Children.Add(_diffViewer);

        _gitContent = new ScrollViewer { Content = gitScrollPanel };

        _ghStatusText = new TextBlock { Text = "Click 'GitHub (gh)' to query workflow runs & PRs.", FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };
        _ghRunsList = new StackPanel { Spacing = 6 };
        _ghPrsList = new StackPanel { Spacing = 6 };

        var ghRefreshBtn = new Button { Content = "Refresh GitHub CLI", FontSize = 11, Padding = new Thickness(8, 3) };
        ghRefreshBtn.Click += async (_, _) => await RefreshGitHubAsync();

        var ghPanel = new StackPanel { Spacing = 8, Margin = new Thickness(4) };
        ghPanel.Children.Add(ghRefreshBtn);
        ghPanel.Children.Add(_ghStatusText);
        ghPanel.Children.Add(new TextBlock { Text = "WORKFLOW RUNS", FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#8D929E")), Margin = new Thickness(0, 4, 0, 0) });
        ghPanel.Children.Add(_ghRunsList);
        ghPanel.Children.Add(new TextBlock { Text = "PULL REQUESTS", FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#8D929E")), Margin = new Thickness(0, 4, 0, 0) });
        ghPanel.Children.Add(_ghPrsList);
        _ghContent = new ScrollViewer { Content = ghPanel, IsVisible = false };

        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*"),
            RowSpacing = 6,
            Margin = new Thickness(6)
        };
        root.Children.Add(_statusLabel);
        Grid.SetRow(actionRow, 1);
        root.Children.Add(actionRow);
        Grid.SetRow(subTabBar, 2);
        root.Children.Add(subTabBar);
        Grid.SetRow(_gitContent, 3);
        root.Children.Add(_gitContent);
        Grid.SetRow(_ghContent, 3);
        root.Children.Add(_ghContent);

        Content = root;
    }

    public event EventHandler<GitRepositorySnapshot>? SnapshotUpdated;
    public event EventHandler<string>? StatusMessage;
    public event EventHandler<string>? OpenFileRequested;

    public async Task SetWorkingDirectoryAsync(string? path)
    {
        _workingDirectory = path;
        await RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (string.IsNullOrWhiteSpace(_workingDirectory))
        {
            _statusLabel.Text = "Open a folder to use Source Control.";
            return;
        }

        var snapshot = await _git.GetSnapshotAsync(_workingDirectory);
        _currentSnapshot = snapshot;
        SnapshotUpdated?.Invoke(this, snapshot);

        if (!snapshot.IsRepository || snapshot.RepoRoot is null)
        {
            _statusLabel.Text = snapshot.ErrorMessage ?? "Not a Git repository.";
            _stagedList.Children.Clear();
            _changesList.Children.Clear();
            _branchCombo.ItemsSource = Array.Empty<string>();
            return;
        }

        _statusLabel.Text = $"{Path.GetFileName(snapshot.RepoRoot)} · {snapshot.CurrentBranch ?? "HEAD"} · {snapshot.Changes.Count} change(s)";

        _suppressBranchSelection = true;
        var localBranches = snapshot.Branches.Where(b => !b.IsRemote).Select(b => b.Name).ToArray();
        _branchCombo.ItemsSource = localBranches;
        _branchCombo.SelectedItem = snapshot.CurrentBranch;
        _suppressBranchSelection = false;

        RenderChanges(snapshot);
    }

    private void RenderChanges(GitRepositorySnapshot snapshot)
    {
        _stagedList.Children.Clear();
        _changesList.Children.Clear();

        foreach (var change in snapshot.Changes.Where(c => c.IsStaged))
            _stagedList.Children.Add(BuildChangeRow(snapshot.RepoRoot!, change));

        foreach (var change in snapshot.Changes.Where(c => !c.IsStaged))
            _changesList.Children.Add(BuildChangeRow(snapshot.RepoRoot!, change));

        if (_stagedList.Children.Count == 0)
            _stagedList.Children.Add(new TextBlock { Text = "(none)", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#6B707B")) });
        if (_changesList.Children.Count == 0)
            _changesList.Children.Add(new TextBlock { Text = "(working tree clean)", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#6B707B")) });
    }

    private Control BuildChangeRow(string repoRoot, GitFileChange change)
    {
        var (badge, color) = change.Status switch
        {
            GitChangeStatus.Added => ("A", "#73C991"),
            GitChangeStatus.Untracked => ("?", "#73C991"),
            GitChangeStatus.Deleted => ("D", "#F14C4C"),
            GitChangeStatus.Renamed => ("R", "#73C991"),
            GitChangeStatus.Conflicted => ("!", "#F14C4C"),
            _ => ("M", "#E2C08D")
        };

        var fileBtn = new Button
        {
            Content = change.RelativePath,
            FontSize = 11,
            Padding = new Thickness(4, 2),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
        fileBtn.Click += async (_, _) =>
        {
            _diffViewer.Text = await _git.GetDiffAsync(repoRoot, change.RelativePath, change.IsStaged);
            var fullPath = Path.Combine(repoRoot, change.RelativePath);
            if (File.Exists(fullPath))
                OpenFileRequested?.Invoke(this, fullPath);
        };

        var actionPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        if (change.IsStaged)
        {
            var unstageBtn = new Button { Content = "-", FontSize = 11, Padding = new Thickness(6, 1) };
            unstageBtn.Click += async (_, _) => await RunRepoActionAsync(r => _git.UnstageAsync(r, [change.RelativePath]), $"Unstaged {change.RelativePath}");
            actionPanel.Children.Add(unstageBtn);
        }
        else
        {
            var stageBtn = new Button { Content = "+", FontSize = 11, Padding = new Thickness(6, 1) };
            stageBtn.Click += async (_, _) => await RunRepoActionAsync(r => _git.StageAsync(r, [change.RelativePath]), $"Staged {change.RelativePath}");
            var discardBtn = new Button { Content = "↺", FontSize = 11, Padding = new Thickness(5, 1) };
            discardBtn.Click += async (_, _) => await RunRepoActionAsync(
                r => _git.DiscardAsync(r, change.RelativePath, change.Status == GitChangeStatus.Untracked),
                $"Discarded {change.RelativePath}");
            actionPanel.Children.Add(stageBtn);
            actionPanel.Children.Add(discardBtn);
        }

        var badgeText = new TextBlock
        {
            Text = badge,
            FontSize = 11,
            FontWeight = FontWeight.Bold,
            Foreground = new SolidColorBrush(Color.Parse(color)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0)
        };

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 4 };
        row.Children.Add(fileBtn);
        Grid.SetColumn(actionPanel, 1);
        row.Children.Add(actionPanel);
        Grid.SetColumn(badgeText, 2);
        row.Children.Add(badgeText);
        return row;
    }

    private async Task CommitAsync()
    {
        if (_currentSnapshot?.RepoRoot is not { } repoRoot)
            return;
        var message = _commitMessageBox.Text?.Trim();
        if (string.IsNullOrEmpty(message))
        {
            StatusMessage?.Invoke(this, "Enter a commit message first.");
            return;
        }
        var result = await _git.CommitAsync(repoRoot, message);
        if (result.Succeeded)
        {
            _commitMessageBox.Text = string.Empty;
            StatusMessage?.Invoke(this, "Committed staged changes.");
            await RefreshAsync();
        }
        else
        {
            StatusMessage?.Invoke(this, $"Commit failed: {result.Output}");
        }
    }

    private async Task OnBranchSelectedAsync()
    {
        if (_suppressBranchSelection || _currentSnapshot?.RepoRoot is not { } repoRoot)
            return;
        if (_branchCombo.SelectedItem is not string branch || branch == _currentSnapshot.CurrentBranch)
            return;

        var result = await _git.CheckoutAsync(repoRoot, branch);
        StatusMessage?.Invoke(this, result.Succeeded ? $"Switched to {branch}" : $"Checkout failed: {result.Output}");
        await RefreshAsync();
    }

    private async Task CreateBranchAsync()
    {
        if (_currentSnapshot?.RepoRoot is not { } repoRoot)
            return;
        var name = _newBranchBox.Text?.Trim();
        if (string.IsNullOrEmpty(name))
            return;

        var result = await _git.CheckoutAsync(repoRoot, name, createNew: true);
        if (result.Succeeded)
            _newBranchBox.Text = string.Empty;
        StatusMessage?.Invoke(this, result.Succeeded ? $"Created & switched to {name}" : $"Branch failed: {result.Output}");
        await RefreshAsync();
    }

    private async Task RunRepoActionAsync(Func<string, Task<GitOperationResult>> action, string successMsg)
    {
        if (_currentSnapshot?.RepoRoot is not { } repoRoot)
            return;
        var result = await action(repoRoot);
        StatusMessage?.Invoke(this, result.Succeeded ? successMsg : result.Output);
        await RefreshAsync();
    }

    private void ShowSubTab(bool gitTab)
    {
        _gitContent.IsVisible = gitTab;
        _ghContent.IsVisible = !gitTab;
        _gitTabBtn.FontWeight = gitTab ? FontWeight.SemiBold : FontWeight.Normal;
        _ghTabBtn.FontWeight = gitTab ? FontWeight.Normal : FontWeight.SemiBold;
    }

    public async Task RefreshGitHubAsync()
    {
        var root = _currentSnapshot?.RepoRoot ?? _workingDirectory;
        if (string.IsNullOrWhiteSpace(root))
        {
            _ghStatusText.Text = "Open a Git repository first.";
            return;
        }

        _ghStatusText.Text = "Querying GitHub CLI (gh)...";
        var snap = await _gitHub.GetSnapshotAsync(root);
        _ghStatusText.Text = snap.StatusMessage ?? string.Empty;
        _ghRunsList.Children.Clear();
        _ghPrsList.Children.Clear();

        foreach (var run in snap.WorkflowRuns)
        {
            var icon = run.Conclusion switch
            {
                "success" => "✓",
                "failure" => "✗",
                _ => "●"
            };
            var color = run.Conclusion switch
            {
                "success" => "#73C991",
                "failure" => "#F14C4C",
                _ => "#E2C08D"
            };

            var rerunBtn = new Button { Content = "Re-run", FontSize = 10, Padding = new Thickness(6, 2) };
            rerunBtn.Click += async (_, _) =>
            {
                var res = await _gitHub.RerunWorkflowAsync(root, run.DatabaseId);
                StatusMessage?.Invoke(this, res.Succeeded ? $"Re-run triggered for #{run.DatabaseId}" : res.Output);
                await RefreshGitHubAsync();
            };

            var openBtn = new Button { Content = "Web", FontSize = 10, Padding = new Thickness(6, 2) };
            openBtn.Click += (_, _) => OpenUrl(run.Url);

            var card = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#1D2129")),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
                    ColumnSpacing = 6,
                    Children =
                    {
                        new TextBlock { Text = icon, Foreground = new SolidColorBrush(Color.Parse(color)), FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center },
                        SetCol(new StackPanel
                        {
                            Children =
                            {
                                new TextBlock { Text = $"{run.Name}: {run.DisplayTitle}", FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis },
                                new TextBlock { Text = $"{run.HeadBranch} · {run.Event} · {run.Status}/{run.Conclusion}", FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#8D929E")) }
                            }
                        }, 1),
                        SetCol(rerunBtn, 2),
                        SetCol(openBtn, 3)
                    }
                }
            };
            _ghRunsList.Children.Add(card);
        }

        foreach (var pr in snap.PullRequests)
        {
            var openBtn = new Button { Content = "Web", FontSize = 10, Padding = new Thickness(6, 2) };
            openBtn.Click += (_, _) => OpenUrl(pr.Url);

            _ghPrsList.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#1D2129")),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    ColumnSpacing = 6,
                    Children =
                    {
                        new StackPanel
                        {
                            Children =
                            {
                                new TextBlock { Text = $"#{pr.Number} {pr.Title}", FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis },
                                new TextBlock { Text = $"{pr.HeadRefName} -> {pr.BaseRefName} · {pr.Author}", FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#8D929E")) }
                            }
                        },
                        SetCol(openBtn, 1)
                    }
                }
            });
        }
    }

    private static Control SetCol(Control control, int col)
    {
        Grid.SetColumn(control, col);
        return control;
    }

    private void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Warning, "GitHub", $"Could not open URL '{url}': {ex.Message}");
        }
    }
}
