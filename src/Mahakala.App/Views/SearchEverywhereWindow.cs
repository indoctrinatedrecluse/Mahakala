using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.App.Views;

public sealed class SearchEverywhereWindow : Window
{
    private readonly string _root;
    private readonly IReadOnlyList<ILanguageServiceProvider> _services;
    private readonly Func<string, int?, int?, Task> _openLocation;
    private readonly TextBox _searchBox = new() { PlaceholderText = "Search types, methods, properties, or files...", FontSize = 13 };
    private readonly ListBox _listBox = new() { Background = Brushes.Transparent };
    private List<SymbolSearchResult> _results = [];

    public SearchEverywhereWindow(
        string workspaceRoot,
        IReadOnlyList<ILanguageServiceProvider> services,
        Func<string, int?, int?, Task> openLocation)
    {
        _root = workspaceRoot;
        _services = services;
        _openLocation = openLocation;

        Title = "Search Everywhere (Types, Symbols & Files)";
        Width = 680;
        Height = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#151820"));

        _searchBox.TextChanged += async (_, _) => await SearchAsync();
        _searchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && _listBox.SelectedIndex >= 0 && _listBox.SelectedIndex < _results.Count)
            {
                e.Handled = true;
                var sel = _results[_listBox.SelectedIndex];
                Close();
                await _openLocation(sel.FilePath, sel.Line, sel.Column);
            }
            else if (e.Key == Key.Down && _results.Count > 0)
            {
                _listBox.SelectedIndex = Math.Min(_results.Count - 1, _listBox.SelectedIndex + 1);
            }
            else if (e.Key == Key.Up && _results.Count > 0)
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
            if (_listBox.SelectedIndex >= 0 && _listBox.SelectedIndex < _results.Count)
            {
                var sel = _results[_listBox.SelectedIndex];
                Close();
                await _openLocation(sel.FilePath, sel.Line, sel.Column);
            }
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8, Margin = new Thickness(12) };
        root.Children.Add(_searchBox);
        Grid.SetRow(_listBox, 1);
        root.Children.Add(_listBox);
        Content = root;

        Opened += async (_, _) =>
        {
            _searchBox.Focus();
            await SearchAsync();
        };
    }

    private async Task SearchAsync()
    {
        var q = (_searchBox.Text ?? string.Empty).Trim();
        var merged = new List<SymbolSearchResult>();

        foreach (var svc in _services)
        {
            try
            {
                merged.AddRange(await svc.SearchSymbolsAsync(_root, q));
            }
            catch { }
        }

        if (Directory.Exists(_root))
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(_root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    if (f.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase)
                        || f.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase)
                        || f.Contains("\\.git\\", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var name = Path.GetFileName(f);
                    if (string.IsNullOrEmpty(q) || name.Contains(q, StringComparison.OrdinalIgnoreCase))
                    {
                        merged.Add(new SymbolSearchResult(name, "File", Path.GetRelativePath(_root, Path.GetDirectoryName(f) ?? _root), f, 1, 1));
                        if (merged.Count >= 140) break;
                    }
                }
            }
            catch { }
        }

        _results = merged.Take(120).ToList();
        _listBox.ItemsSource = _results.Select(r => $"[{r.Kind}] {r.Name}  —  {r.Container} (Ln {r.Line})").ToList();
        if (_results.Count > 0)
            _listBox.SelectedIndex = 0;
    }
}
