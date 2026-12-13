using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Core;

namespace Mahakala.App.Views;

public sealed class ShortcutsWindow : Window
{
    private sealed record ShortcutItem(string Category, string Action, string Keys, string Description);

    private readonly TextBox _searchBox = new()
    {
        PlaceholderText = "Search shortcuts (e.g. build, debug, find, terminal, comment)...",
        FontSize = 12.5,
        Padding = new Thickness(10, 7)
    };
    private readonly StackPanel _rows = new() { Spacing = 6 };
    private readonly List<ShortcutItem> _items = [];

    public ShortcutsWindow(CommandRegistry commands)
    {
        Title = "Mahakala — Keyboard Shortcuts";
        Width = 720;
        Height = 560;
        MinWidth = 500;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#151820"));

        foreach (var cmd in commands.GetAll().Where(c => !string.IsNullOrWhiteSpace(c.Shortcut)))
            _items.Add(new ShortcutItem(cmd.Category, cmd.Title, cmd.Shortcut!, cmd.Description ?? string.Empty));

        // Add built-in editor shortcuts not registered as top-level commands
        _items.Add(new ShortcutItem("Editor", "Toggle Line Comment", "Ctrl+/", "Comment or uncomment selected lines"));
        _items.Add(new ShortcutItem("Editor", "Duplicate Current Line", "Ctrl+D", "Duplicate the line at the caret"));
        _items.Add(new ShortcutItem("Editor", "Move Line Up / Down", "Alt+Up / Alt+Down", "Move current line up or down"));
        _items.Add(new ShortcutItem("Editor", "Go to Line...", "Ctrl+G", "Jump directly to a line number"));
        _items.Add(new ShortcutItem("Navigation", "Quick Open File...", "Ctrl+P", "Fuzzy-find and open a file in the workspace"));

        _items.Sort((a, b) =>
        {
            var c = string.Compare(a.Category, b.Category, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : string.Compare(a.Action, b.Action, StringComparison.OrdinalIgnoreCase);
        });

        _searchBox.TextChanged += (_, _) => Render();

        var header = new StackPanel { Spacing = 6 };
        header.Children.Add(new TextBlock
        {
            Text = "Keyboard Shortcuts Reference",
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#D5A65A"))
        });
        header.Children.Add(_searchBox);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 12, Margin = new Thickness(18) };
        root.Children.Add(header);
        var scroll = new ScrollViewer { Content = _rows };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        Content = root;

        Render();
        Opened += (_, _) => _searchBox.Focus();
    }

    private void Render()
    {
        _rows.Children.Clear();
        var q = (_searchBox.Text ?? string.Empty).Trim();
        var filtered = _items.Where(i =>
            string.IsNullOrEmpty(q)
            || i.Category.Contains(q, StringComparison.OrdinalIgnoreCase)
            || i.Action.Contains(q, StringComparison.OrdinalIgnoreCase)
            || i.Keys.Contains(q, StringComparison.OrdinalIgnoreCase)
            || i.Description.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        if (filtered.Count == 0)
        {
            _rows.Children.Add(new TextBlock
            {
                Text = $"No shortcuts match '{q}'.",
                Foreground = new SolidColorBrush(Color.Parse("#8F96A3")),
                FontSize = 12.5
            });
            return;
        }

        string? lastCategory = null;
        foreach (var item in filtered)
        {
            if (!string.Equals(lastCategory, item.Category, StringComparison.OrdinalIgnoreCase))
            {
                lastCategory = item.Category;
                _rows.Children.Add(new TextBlock
                {
                    Text = lastCategory.ToUpperInvariant(),
                    FontSize = 10.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.Parse("#D5A65A")),
                    Margin = new Thickness(2, 8, 0, 2)
                });
            }

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
            var left = new StackPanel { Spacing = 2 };
            left.Children.Add(new TextBlock
            {
                Text = item.Action,
                FontSize = 12.5,
                FontWeight = FontWeight.Medium,
                Foreground = new SolidColorBrush(Color.Parse("#ECE9E2"))
            });
            if (!string.IsNullOrWhiteSpace(item.Description))
            {
                left.Children.Add(new TextBlock
                {
                    Text = item.Description,
                    FontSize = 11,
                    Foreground = new SolidColorBrush(Color.Parse("#8F96A3"))
                });
            }
            grid.Children.Add(left);

            var badge = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#252A34")),
                BorderBrush = new SolidColorBrush(Color.Parse("#3B4252")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = item.Keys,
                    FontSize = 11.5,
                    FontFamily = new FontFamily("Consolas, Menlo, Monospace"),
                    Foreground = new SolidColorBrush(Color.Parse("#E3C58F"))
                }
            };
            Grid.SetColumn(badge, 1);
            grid.Children.Add(badge);

            _rows.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#1C2029")),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 8),
                Child = grid
            });
        }
    }
}
