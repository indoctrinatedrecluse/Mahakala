using System;
using System.Collections.Generic;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Mahakala.Contracts;
using Mahakala.Core;

namespace Mahakala.App.Views;

public sealed class ProblemsView : UserControl
{
    private readonly ListBox _list;

    public ProblemsView()
    {
        _list = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontFamily = new FontFamily("Consolas, Menlo, Monospace"),
            FontSize = 12
        };
        _list.DoubleTapped += (_, _) =>
        {
            if (_list.SelectedItem is ProblemItem item)
                DiagnosticActivated?.Invoke(this, item.Diagnostic);
        };
        Content = _list;
    }

    public event EventHandler<BuildDiagnostic>? DiagnosticActivated;

    public void SetDiagnostics(IReadOnlyList<BuildDiagnostic> diagnostics)
    {
        _list.Items.Clear();
        foreach (var d in diagnostics)
            _list.Items.Add(new ProblemItem(d));
    }

    private sealed class ProblemItem(BuildDiagnostic diagnostic)
    {
        public BuildDiagnostic Diagnostic { get; } = diagnostic;

        public override string ToString()
        {
            var tag = Diagnostic.Severity switch
            {
                DiagnosticSeverity.Error => "[ERROR]",
                DiagnosticSeverity.Warning => "[WARN]",
                _ => "[INFO]"
            };
            var loc = Diagnostic.FilePath is null
                ? string.Empty
                : $" ({Path.GetFileName(Diagnostic.FilePath)}:{Diagnostic.StartLine + 1}:{Diagnostic.StartColumn + 1})";
            return $"{tag} {Diagnostic.Code}: {Diagnostic.Message}{loc}";
        }
    }
}

public sealed class BuildOutputView : UserControl
{
    private readonly ListBox _list;

    public BuildOutputView()
    {
        _list = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontFamily = new FontFamily("Consolas, Menlo, Monospace"),
            FontSize = 12
        };
        _list.DoubleTapped += (_, _) =>
        {
            if (_list.SelectedItem is string line)
                LineActivated?.Invoke(this, line);
        };
        Content = _list;
    }

    public event EventHandler<string>? LineActivated;

    public void Clear() => _list.Items.Clear();

    public void AddLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;
        _list.Items.Add(line);
        while (_list.Items.Count > 1500)
            _list.Items.RemoveAt(0);
        _list.SelectedIndex = _list.Items.Count - 1;
        _list.ScrollIntoView(line);
    }
}

public sealed class LogsView : UserControl
{
    private readonly ListBox _list;

    public LogsView(IAppLogger logger)
    {
        _list = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            FontFamily = new FontFamily("Consolas, Menlo, Monospace"),
            FontSize = 11
        };

        foreach (var entry in logger.GetRecentEntries())
            _list.Items.Add(entry.Formatted);

        logger.EntryAdded += (_, entry) =>
            Dispatcher.UIThread.Post(() =>
            {
                _list.Items.Add(entry.Formatted);
                while (_list.Items.Count > 1000)
                    _list.Items.RemoveAt(0);
                _list.ScrollIntoView(entry.Formatted);
            });

        var header = new TextBlock
        {
            Text = $"Log file: {logger.LogFilePath}",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#8D929E")),
            Margin = new Thickness(6, 4)
        };

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(header);
        Grid.SetRow(_list, 1);
        grid.Children.Add(_list);
        Content = grid;
    }
}
