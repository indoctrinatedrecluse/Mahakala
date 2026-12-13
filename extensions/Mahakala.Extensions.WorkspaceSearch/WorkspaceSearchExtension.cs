using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.WorkspaceSearch;

public sealed class WorkspaceSearchExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "WorkspaceSearch",
            "Find in Files",
            "Bottom",
            host => new WorkspaceSearchPanel(host)));
        context.Logger.Info("Workspace Search extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Workspace Search extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class WorkspaceSearchPanel : UserControl
{
    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", "bin", "obj", "node_modules"
    };

    private readonly IWorkspaceHostContext _host;
    private readonly TextBox _queryBox;
    private readonly TextBox _replaceBox;
    private readonly TextBox _extFilterBox;
    private readonly CheckBox _caseCheck;
    private readonly CheckBox _wholeWordCheck;
    private readonly CheckBox _regexCheck;
    private readonly ListBox _resultsList;
    private readonly TextBlock _statusText;

    public WorkspaceSearchPanel(IWorkspaceHostContext host)
    {
        _host = host;
        _queryBox = new TextBox { PlaceholderText = "Find in workspace files...", FontSize = 12, MinWidth = 220 };
        _replaceBox = new TextBox { PlaceholderText = "Replace with...", FontSize = 12, MinWidth = 180 };
        _extFilterBox = new TextBox { PlaceholderText = "Extensions (e.g. .cs,.sol)", FontSize = 11, Width = 160 };
        _caseCheck = new CheckBox { Content = "Match Case", FontSize = 11 };
        _wholeWordCheck = new CheckBox { Content = "Whole Word", FontSize = 11 };
        _regexCheck = new CheckBox { Content = "Regex", FontSize = 11 };
        var searchBtn = new Button { Content = "Find", FontSize = 11, Padding = new Thickness(10, 4) };
        searchBtn.Click += async (_, _) => await SearchAsync();
        var replaceAllBtn = new Button { Content = "Replace All", FontSize = 11, Padding = new Thickness(10, 4) };
        replaceAllBtn.Click += async (_, _) => await ReplaceAllInWorkspaceAsync();
        _queryBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                await SearchAsync();
                e.Handled = true;
            }
        };

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(6, 4) };
        toolbar.Children.Add(_queryBox);
        toolbar.Children.Add(_replaceBox);
        toolbar.Children.Add(_extFilterBox);
        toolbar.Children.Add(_caseCheck);
        toolbar.Children.Add(_wholeWordCheck);
        toolbar.Children.Add(_regexCheck);
        toolbar.Children.Add(searchBtn);
        toolbar.Children.Add(replaceAllBtn);

        _statusText = new TextBlock { Text = "Open a folder and search across files.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#8D929E")), Margin = new Thickness(6, 0, 6, 4) };
        _resultsList = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontFamily = new FontFamily("Consolas, Menlo, Monospace"),
            FontSize = 12
        };
        _resultsList.DoubleTapped += async (_, _) =>
        {
            if (_resultsList.SelectedItem is SearchHit hit)
                await _host.OpenFileAsync(hit.FilePath, hit.Line, hit.Column);
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        root.Children.Add(toolbar);
        Grid.SetRow(_statusText, 1);
        root.Children.Add(_statusText);
        Grid.SetRow(_resultsList, 2);
        root.Children.Add(_resultsList);
        Content = root;
    }

    private async Task SearchAsync()
    {
        var root = _host.WorkspaceRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            _statusText.Text = "Open a workspace folder first.";
            return;
        }

        var query = _queryBox.Text;
        if (string.IsNullOrEmpty(query))
            return;

        var caseSensitive = _caseCheck.IsChecked == true;
        var wholeWord = _wholeWordCheck.IsChecked == true;
        var useRegex = _regexCheck.IsChecked == true;
        var extFilters = (_extFilterBox.Text ?? string.Empty)
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(e => e.StartsWith('.') ? e : "." + e)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Regex? regex = null;
        if (useRegex || wholeWord)
        {
            try
            {
                var pattern = useRegex ? query : Regex.Escape(query);
                if (wholeWord) pattern = $@"\b{pattern}\b";
                regex = new Regex(pattern, caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
            }
            catch (Exception ex)
            {
                _statusText.Text = $"Invalid regex: {ex.Message}";
                return;
            }
        }

        _resultsList.Items.Clear();
        _statusText.Text = "Searching...";

        var hits = await Task.Run(() =>
        {
            var found = new List<SearchHit>();
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0 && found.Count < 500)
            {
                var dir = stack.Pop();
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        if (!IgnoredDirs.Contains(Path.GetFileName(sub)))
                            stack.Push(sub);
                    }
                    foreach (var file in Directory.EnumerateFiles(dir))
                    {
                        if (extFilters.Count > 0 && !extFilters.Contains(Path.GetExtension(file)))
                            continue;
                        if (new FileInfo(file).Length > 2 * 1024 * 1024)
                            continue;

                        var rel = Path.GetRelativePath(root, file);
                        var lineNum = 0;
                        foreach (var line in File.ReadLines(file))
                        {
                            lineNum++;
                            var col = -1;
                            if (regex is not null)
                            {
                                var m = regex.Match(line);
                                if (m.Success) col = m.Index + 1;
                            }
                            else
                            {
                                var idx = line.IndexOf(query, caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
                                if (idx >= 0) col = idx + 1;
                            }

                            if (col >= 1)
                            {
                                found.Add(new SearchHit(file, rel, lineNum, col, line.Trim()));
                                if (found.Count >= 500)
                                    break;
                            }
                        }
                    }
                }
                catch { }
            }
            return found;
        });

        foreach (var hit in hits)
            _resultsList.Items.Add(hit);
        _statusText.Text = hits.Count >= 500
            ? "Showing first 500 matches (double-click to open)."
            : $"{hits.Count} match(es) found (double-click to open).";
    }

    private async Task ReplaceAllInWorkspaceAsync()
    {
        var root = _host.WorkspaceRoot;
        var query = _queryBox.Text;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root) || string.IsNullOrEmpty(query))
            return;

        var replacement = _replaceBox.Text ?? string.Empty;
        var caseSensitive = _caseCheck.IsChecked == true;
        var wholeWord = _wholeWordCheck.IsChecked == true;
        var useRegex = _regexCheck.IsChecked == true;
        var extFilters = (_extFilterBox.Text ?? string.Empty)
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(e => e.StartsWith('.') ? e : "." + e)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var pattern = useRegex ? query : Regex.Escape(query);
        if (wholeWord) pattern = $@"\b{pattern}\b";
        var regex = new Regex(pattern, caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);

        var filesModified = 0;
        var totalReplacements = 0;
        await Task.Run(() =>
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                        if (!IgnoredDirs.Contains(Path.GetFileName(sub))) stack.Push(sub);
                    foreach (var file in Directory.EnumerateFiles(dir))
                    {
                        if (extFilters.Count > 0 && !extFilters.Contains(Path.GetExtension(file))) continue;
                        if (new FileInfo(file).Length > 2 * 1024 * 1024) continue;
                        var text = File.ReadAllText(file);
                        var count = regex.Matches(text).Count;
                        if (count > 0)
                        {
                            File.WriteAllText(file, regex.Replace(text, replacement));
                            filesModified++;
                            totalReplacements += count;
                        }
                    }
                }
                catch { }
            }
        });

        await _host.RefreshWorkspaceAsync();
        await SearchAsync();
        _statusText.Text = $"Replaced {totalReplacements} occurrence(s) across {filesModified} file(s).";
    }

    private sealed record SearchHit(string FilePath, string RelativePath, int Line, int Column, string Preview)
    {
        public override string ToString() => $"{RelativePath}({Line},{Column}): {Preview}";
    }
}
