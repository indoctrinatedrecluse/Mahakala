using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.SnippetStudio;

public sealed class SnippetStudioExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;

        foreach (var s in SnippetStore.Load())
            context.RegisterSnippet(s);

        context.RegisterPanel(new PanelContribution(
            "SnippetStudio",
            "Snippet Studio",
            "Bottom",
            host => new SnippetStudioPanel(host)));
        context.Logger.Info("Snippet & Live Template Studio extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Snippet & Live Template Studio extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal static class SnippetStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private static string StorePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Mahakala",
        "user-snippets.json");

    public static List<SnippetContribution> Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return [];
            return JsonSerializer.Deserialize<List<SnippetContribution>>(File.ReadAllText(StorePath), JsonOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public static void Save(IReadOnlyList<SnippetContribution> snippets)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        File.WriteAllText(StorePath, JsonSerializer.Serialize(snippets, JsonOptions));
    }
}

internal sealed class SnippetStudioPanel : UserControl
{
    private readonly IWorkspaceHostContext _host;
    private readonly ListBox _list = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 11, FontFamily = new FontFamily("Consolas, Menlo, Monospace") };
    private readonly TextBox _langBox = new() { PlaceholderText = "LanguageId (csharp, solidity)", Text = "csharp", FontSize = 11, Width = 140 };
    private readonly TextBox _prefixBox = new() { PlaceholderText = "Prefix (e.g. logerr)", FontSize = 11, Width = 140 };
    private readonly TextBox _descBox = new() { PlaceholderText = "Description", FontSize = 11, MinWidth = 180 };
    private readonly TextBox _bodyBox = new() { PlaceholderText = "Snippet body...", AcceptsReturn = true, Height = 90, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 12 };
    private readonly TextBlock _statusText = new() { Text = "Create custom snippets or inspect registered snippets.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };

    public SnippetStudioPanel(IWorkspaceHostContext host)
    {
        _host = host;

        var addBtn = new Button { Content = "+ Save Snippet", FontSize = 11, Padding = new Thickness(10, 4) };
        addBtn.Click += (_, _) => AddSnippet();

        var refreshBtn = new Button { Content = "↻", FontSize = 12, Padding = new Thickness(6, 2) };
        refreshBtn.Click += (_, _) => RefreshList();

        _list.SelectionChanged += (_, _) =>
        {
            if (_list.SelectedItem is SnippetItem item)
            {
                _langBox.Text = item.Snippet.LanguageId;
                _prefixBox.Text = item.Snippet.Prefix;
                _descBox.Text = item.Snippet.Description;
                _bodyBox.Text = item.Snippet.Body;
            }
        };

        var formTop = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4 };
        formTop.Children.Add(_langBox);
        formTop.Children.Add(_prefixBox);
        formTop.Children.Add(_descBox);
        formTop.Children.Add(addBtn);
        formTop.Children.Add(refreshBtn);

        var right = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = 6 };
        right.Children.Add(formTop);
        Grid.SetRow(_statusText, 1);
        right.Children.Add(_statusText);
        Grid.SetRow(_bodyBox, 2);
        right.Children.Add(_bodyBox);

        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("280,*"), ColumnSpacing = 10, Margin = new Thickness(6) };
        split.Children.Add(_list);
        Grid.SetColumn(right, 1);
        split.Children.Add(right);
        Content = split;

        AttachedToVisualTree += (_, _) => RefreshList();
    }

    private void RefreshList()
    {
        _list.Items.Clear();
        foreach (var s in _host.Snippets.OrderBy(x => x.LanguageId).ThenBy(x => x.Prefix))
            _list.Items.Add(new SnippetItem(s));
    }

    private void AddSnippet()
    {
        var lang = _langBox.Text?.Trim();
        var prefix = _prefixBox.Text?.Trim();
        var body = _bodyBox.Text ?? string.Empty;
        var desc = _descBox.Text?.Trim() ?? "Custom snippet";
        if (string.IsNullOrWhiteSpace(lang) || string.IsNullOrWhiteSpace(prefix) || string.IsNullOrWhiteSpace(body))
        {
            _statusText.Text = "LanguageId, Prefix, and Body are required.";
            return;
        }

        var snippet = new SnippetContribution(lang, prefix, body, desc);
        var userSnippets = SnippetStore.Load();
        userSnippets.RemoveAll(s => s.LanguageId.Equals(lang, StringComparison.OrdinalIgnoreCase) && s.Prefix.Equals(prefix, StringComparison.OrdinalIgnoreCase));
        userSnippets.Add(snippet);
        SnippetStore.Save(userSnippets);

        _host.RegisterDynamicSnippet(snippet);
        RefreshList();
        _statusText.Text = $"Saved snippet '{prefix}' for '{lang}' (available in Ctrl+Space completion).";
    }

    private sealed record SnippetItem(SnippetContribution Snippet)
    {
        public override string ToString() => $"[{Snippet.LanguageId}] {Snippet.Prefix} — {Snippet.Description}";
    }
}
