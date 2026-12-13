using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Mahakala.App.Views;

public sealed class QuickOpenWindow : Window
{
    private readonly string _root;
    private readonly List<string> _files;
    private readonly Func<string, System.Threading.Tasks.Task> _openFile;
    private readonly TextBox _searchBox = new() { PlaceholderText = "Type a file name to open...", FontSize = 13 };
    private readonly ListBox _listBox = new() { Background = Brushes.Transparent };
    private List<string> _filtered = [];

    public QuickOpenWindow(string workspaceRoot, Func<string, System.Threading.Tasks.Task> openFile)
    {
        _root = workspaceRoot;
        _openFile = openFile;
        Title = "Quick Open File";
        Width = 620;
        Height = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#151820"));

        _files = DiscoverFiles(workspaceRoot);
        _searchBox.TextChanged += (_, _) => UpdateFilter();
        _searchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && _listBox.SelectedIndex >= 0 && _listBox.SelectedIndex < _filtered.Count)
            {
                e.Handled = true;
                var selected = _filtered[_listBox.SelectedIndex];
                Close();
                await _openFile(selected);
            }
            else if (e.Key == Key.Down && _filtered.Count > 0)
            {
                _listBox.SelectedIndex = Math.Min(_filtered.Count - 1, _listBox.SelectedIndex + 1);
            }
            else if (e.Key == Key.Up && _filtered.Count > 0)
            {
                _listBox.SelectedIndex = Math.Max(0, _listBox.SelectedIndex - 1);
            }
            else if (e.Key == Key.Escape)
            {
                Close();
            }
        };

        _listBox.DoubleTapped += async (_, _) =>
        {
            if (_listBox.SelectedIndex >= 0 && _listBox.SelectedIndex < _filtered.Count)
            {
                var selected = _filtered[_listBox.SelectedIndex];
                Close();
                await _openFile(selected);
            }
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8, Margin = new Thickness(12) };
        root.Children.Add(_searchBox);
        Grid.SetRow(_listBox, 1);
        root.Children.Add(_listBox);
        Content = root;

        UpdateFilter();
        Opened += (_, _) => _searchBox.Focus();
    }

    private void UpdateFilter()
    {
        var q = (_searchBox.Text ?? string.Empty).Trim();
        _filtered = _files
            .Where(f => string.IsNullOrEmpty(q) || Path.GetRelativePath(_root, f).Contains(q, StringComparison.OrdinalIgnoreCase))
            .Take(80)
            .ToList();

        _listBox.ItemsSource = _filtered.Select(f => Path.GetRelativePath(_root, f)).ToList();
        if (_filtered.Count > 0)
            _listBox.SelectedIndex = 0;
    }

    private static List<string> DiscoverFiles(string root)
    {
        if (!Directory.Exists(root))
            return [];

        var results = new List<string>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", new EnumerationOptions
                     {
                         RecurseSubdirectories = true,
                         IgnoreInaccessible = true
                     }))
            {
                if (file.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase)
                    || file.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase)
                    || file.Contains("\\.git\\", StringComparison.OrdinalIgnoreCase)
                    || file.Contains("\\node_modules\\", StringComparison.OrdinalIgnoreCase))
                    continue;
                results.Add(file);
                if (results.Count >= 1500)
                    break;
            }
        }
        catch { }
        return results;
    }
}
