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

namespace Mahakala.Extensions.GitBlameDiff;

public sealed class GitBlameDiffExtension : IMahakalaExtension
{
    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        context.RegisterPanel(new PanelContribution(
            "GitBlameDiff",
            "Git Blame",
            "Bottom",
            host => new GitBlameDiffPanel(host, context.ProcessRunner)));
        context.Logger.Info("Git Blame & File History extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed record BlameLineRow(int Line, string Commit, string Author, string Code);

internal sealed class GitBlameDiffPanel : UserControl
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

    public GitBlameDiffPanel(IWorkspaceHostContext host, IProcessRunner runner)
    {
        _host = host;
        _runner = runner;

        _grid.Columns.Add(new DataGridTextColumn { Header = "Line", Binding = new Binding(nameof(BlameLineRow.Line)), Width = new DataGridLength(60) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Commit", Binding = new Binding(nameof(BlameLineRow.Commit)), Width = new DataGridLength(90) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Author", Binding = new Binding(nameof(BlameLineRow.Author)), Width = new DataGridLength(140) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Source", Binding = new Binding(nameof(BlameLineRow.Code)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

        _grid.DoubleTapped += async (_, _) =>
        {
            if (_grid.SelectedItem is BlameLineRow row && _host.ActiveFilePath is { } file)
                await _host.OpenFileAsync(file, row.Line, 1);
        };

        var refreshBtn = new Button { Content = "Blame Active File", FontSize = 11.5, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6) };
        refreshBtn.Click += async (_, _) => await LoadBlameAsync();

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(8) };
        root.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { refreshBtn } });
        Grid.SetRow(_grid, 1);
        root.Children.Add(_grid);
        Grid.SetRow(_status, 2);
        root.Children.Add(_status);
        Content = root;

        _host.ActiveDocumentChanged += async (_, _) => await LoadBlameAsync();
    }

    private async Task LoadBlameAsync()
    {
        var file = _host.ActiveFilePath;
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            _grid.ItemsSource = Array.Empty<BlameLineRow>();
            _status.Text = "Open a tracked file in a Git repository to view git blame.";
            return;
        }

        var dir = Path.GetDirectoryName(file)!;
        try
        {
            var res = await _runner.RunAsync(new ProcessRequest("git", ["blame", "--line-porcelain", file], dir));
            if (res.ExitCode != 0)
            {
                _grid.ItemsSource = Array.Empty<BlameLineRow>();
                _status.Text = string.IsNullOrWhiteSpace(res.StandardError) ? "File is not tracked by Git." : res.StandardError.Trim();
                return;
            }

            var rows = ParsePorcelain(res.StandardOutput);
            _grid.ItemsSource = rows;
            _status.Text = $"{Path.GetFileName(file)} · {rows.Count} blamed line(s) (double-click to jump)";
        }
        catch (Exception ex)
        {
            _status.Text = $"Git blame failed: {ex.Message}";
        }
    }

    private static List<BlameLineRow> ParsePorcelain(string output)
    {
        var rows = new List<BlameLineRow>();
        var currentSha = "";
        var currentAuthor = "";
        var lineNum = 0;

        foreach (var raw in output.Split(['\r', '\n'], StringSplitOptions.None))
        {
            if (raw.StartsWith('\t'))
            {
                rows.Add(new BlameLineRow(lineNum, currentSha, currentAuthor, raw[1..]));
                continue;
            }
            if (raw.Length > 40 && raw[40] == ' ' && !raw.StartsWith("author", StringComparison.Ordinal))
            {
                var parts = raw.Split(' ');
                if (parts.Length >= 3 && int.TryParse(parts[2], out var ln))
                {
                    currentSha = parts[0][..8];
                    lineNum = ln;
                }
            }
            else if (raw.StartsWith("author ", StringComparison.Ordinal))
            {
                currentAuthor = raw[7..].Trim();
            }
        }
        return rows;
    }
}
