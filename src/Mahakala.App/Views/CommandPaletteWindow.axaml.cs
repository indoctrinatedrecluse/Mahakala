using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Mahakala.Core;

namespace Mahakala.App.Views;

public partial class CommandPaletteWindow : Window
{
    private readonly CommandRegistry _registry;

    public CommandPaletteWindow(CommandRegistry registry)
    {
        _registry = registry;
        InitializeComponent();

        SearchBox.TextChanged += (_, _) => RefreshResults();
        Opened += (_, _) =>
        {
            RefreshResults();
            SearchBox.Focus();
        };
    }

    private void RefreshResults()
    {
        var matches = _registry.Search(SearchBox.Text)
            .Select(c => new CommandPaletteItem(c))
            .ToArray();
        ResultsList.ItemsSource = matches;
        if (matches.Length > 0)
            ResultsList.SelectedIndex = 0;
    }

    private async void ExecuteSelected()
    {
        if (ResultsList.SelectedItem is not CommandPaletteItem item)
            return;
        Close();
        await _registry.TryExecuteAsync(item.Command.Id);
    }

    private void SearchBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            if (ResultsList.ItemCount > 0)
                ResultsList.SelectedIndex = Math.Min(ResultsList.SelectedIndex + 1, ResultsList.ItemCount - 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            if (ResultsList.ItemCount > 0)
                ResultsList.SelectedIndex = Math.Max(ResultsList.SelectedIndex - 1, 0);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            ExecuteSelected();
            e.Handled = true;
        }
    }

    private void ResultsList_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ExecuteSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void ResultsList_OnDoubleTapped(object? sender, TappedEventArgs e) => ExecuteSelected();
}

public sealed class CommandPaletteItem(AppCommand command)
{
    public AppCommand Command { get; } = command;
    public string Header => $"{Command.Category}: {Command.Title}";
    public string Description => Command.Description ?? string.Empty;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Command.Description);
    public string Shortcut => Command.Shortcut ?? string.Empty;
    public bool HasShortcut => !string.IsNullOrWhiteSpace(Command.Shortcut);
}
