using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.MergeTool;

public sealed class MergeToolExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "MergeTool",
            "Merge Conflicts",
            "Bottom",
            host => new MergeToolPanel(host)));
        context.Logger.Info("Visual Merge Conflict Resolver extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Visual Merge Conflict Resolver extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class MergeToolPanel : UserControl
{
    private readonly IWorkspaceHostContext _host;
    private readonly StackPanel _hunksPanel = new() { Spacing = 8, Margin = new Thickness(6) };
    private readonly TextBlock _statusText = new() { Text = "Click Scan Conflicts to inspect merge markers.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };

    public MergeToolPanel(IWorkspaceHostContext host)
    {
        _host = host;

        var scanBtn = new Button { Content = "Scan Active File / Workspace for Conflicts", FontSize = 11, Padding = new Thickness(10, 4), Margin = new Thickness(6, 4) };
        scanBtn.Click += (_, _) => ScanConflicts();

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        root.Children.Add(scanBtn);
        Grid.SetRow(_statusText, 1);
        _statusText.Margin = new Thickness(6, 0, 6, 4);
        root.Children.Add(_statusText);
        Grid.SetRow(_hunksPanel, 2);
        root.Children.Add(new ScrollViewer { Content = _hunksPanel });
        Content = root;

        AttachedToVisualTree += (_, _) => ScanConflicts();
    }

    private void ScanConflicts()
    {
        _hunksPanel.Children.Clear();
        var targets = new List<string>();
        if (_host.ActiveFilePath is not null && File.Exists(_host.ActiveFilePath))
            targets.Add(_host.ActiveFilePath);

        if (!string.IsNullOrWhiteSpace(_host.WorkspaceRoot) && Directory.Exists(_host.WorkspaceRoot))
        {
            foreach (var f in Directory.EnumerateFiles(_host.WorkspaceRoot, "*.*", SearchOption.AllDirectories))
            {
                if (f.Contains("\\.git\\", StringComparison.OrdinalIgnoreCase) || f.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase) || f.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (new FileInfo(f).Length < 1024 * 1024 && !targets.Contains(f, StringComparer.OrdinalIgnoreCase))
                    targets.Add(f);
            }
        }

        var totalHunks = 0;
        foreach (var file in targets)
        {
            var hunks = ParseConflictHunks(file);
            foreach (var hunk in hunks)
            {
                totalHunks++;
                _hunksPanel.Children.Add(BuildHunkCard(hunk));
            }
        }

        _statusText.Text = totalHunks == 0
            ? "No Git merge conflict markers (<<<<<<< / ======= / >>>>>>>) found."
            : $"Found {totalHunks} merge conflict hunk(s).";
    }

    private Control BuildHunkCard(ConflictHunk hunk)
    {
        var currentBtn = new Button { Content = "Accept Current", FontSize = 11, Padding = new Thickness(8, 3) };
        currentBtn.Click += async (_, _) => await ResolveHunkAsync(hunk, hunk.CurrentText);

        var incomingBtn = new Button { Content = "Accept Incoming", FontSize = 11, Padding = new Thickness(8, 3) };
        incomingBtn.Click += async (_, _) => await ResolveHunkAsync(hunk, hunk.IncomingText);

        var bothBtn = new Button { Content = "Accept Both", FontSize = 11, Padding = new Thickness(8, 3) };
        bothBtn.Click += async (_, _) => await ResolveHunkAsync(hunk, hunk.CurrentText + "\n" + hunk.IncomingText);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        btns.Children.Add(currentBtn);
        btns.Children.Add(incomingBtn);
        btns.Children.Add(bothBtn);

        var preview = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 8 };
        preview.Children.Add(new TextBox { IsReadOnly = true, AcceptsReturn = true, Text = hunk.CurrentText, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 11, MaxHeight = 140 });
        var incBox = new TextBox { IsReadOnly = true, AcceptsReturn = true, Text = hunk.IncomingText, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 11, MaxHeight = 140 };
        Grid.SetColumn(incBox, 1);
        preview.Children.Add(incBox);

        return new Border
        {
            Background = new SolidColorBrush(Color.Parse("#CC1B2029")),
            BorderBrush = new SolidColorBrush(Color.Parse("#D5A65A")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = $"{Path.GetFileName(hunk.FilePath)} (Line {hunk.StartLine + 1})", FontWeight = FontWeight.SemiBold, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#D5A65A")) },
                    preview,
                    btns
                }
            }
        };
    }

    private async Task ResolveHunkAsync(ConflictHunk hunk, string replacement)
    {
        var lines = (await File.ReadAllLinesAsync(hunk.FilePath)).ToList();
        lines.RemoveRange(hunk.StartLine, hunk.EndLine - hunk.StartLine + 1);
        lines.InsertRange(hunk.StartLine, replacement.Split('\n'));
        await File.WriteAllLinesAsync(hunk.FilePath, lines);
        await _host.RefreshWorkspaceAsync();
        await _host.OpenFileAsync(hunk.FilePath, hunk.StartLine + 1, 1);
        ScanConflicts();
    }

    private static List<ConflictHunk> ParseConflictHunks(string filePath)
    {
        var list = new List<ConflictHunk>();
        string[] lines;
        try { lines = File.ReadAllLines(filePath); } catch { return list; }

        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("<<<<<<<", StringComparison.Ordinal))
                continue;
            var start = i;
            var mid = -1;
            var end = -1;
            for (var j = i + 1; j < lines.Length; j++)
            {
                if (mid < 0 && lines[j].StartsWith("=======", StringComparison.Ordinal)) mid = j;
                else if (mid >= 0 && lines[j].StartsWith(">>>>>>>", StringComparison.Ordinal)) { end = j; break; }
            }
            if (mid > start && end > mid)
            {
                var cur = string.Join("\n", lines[(start + 1)..mid]);
                var inc = string.Join("\n", lines[(mid + 1)..end]);
                list.Add(new ConflictHunk(filePath, start, end, cur, inc));
                i = end;
            }
        }
        return list;
    }

    private sealed record ConflictHunk(string FilePath, int StartLine, int EndLine, string CurrentText, string IncomingText);
}
