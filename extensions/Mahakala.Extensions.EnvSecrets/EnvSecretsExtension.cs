using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.EnvSecrets;

public sealed class EnvSecretsExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "EnvSecrets",
            ".env Auditor",
            "Bottom",
            host => new EnvSecretsPanel(host)));
        context.Logger.Info("Workspace .env & Secrets Auditor extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Workspace .env & Secrets Auditor extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class EnvSecretsPanel : UserControl
{
    private readonly IWorkspaceHostContext _host;
    private readonly ComboBox _fileCombo = new() { MinWidth = 220, FontSize = 11 };
    private readonly StackPanel _rowsPanel = new() { Spacing = 6, Margin = new Thickness(6) };
    private readonly TextBlock _auditText = new() { Text = "Open a workspace to inspect .env files.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };
    private readonly List<(TextBox KeyBox, TextBox ValBox)> _editors = [];
    private bool _revealed;

    public EnvSecretsPanel(IWorkspaceHostContext host)
    {
        _host = host;
        _fileCombo.SelectionChanged += (_, _) => LoadSelectedEnv();

        var scanBtn = new Button { Content = "Rescan .env*", FontSize = 11, Padding = new Thickness(8, 3) };
        scanBtn.Click += (_, _) => ScanEnvFiles();

        var revealBtn = new Button { Content = "Reveal Values", FontSize = 11, Padding = new Thickness(8, 3) };
        revealBtn.Click += (_, _) =>
        {
            _revealed = !_revealed;
            revealBtn.Content = _revealed ? "Hide Values" : "Reveal Values";
            foreach (var (_, valBox) in _editors)
                valBox.PasswordChar = _revealed ? '\0' : '•';
        };

        var addRowBtn = new Button { Content = "+ Add Key", FontSize = 11, Padding = new Thickness(8, 3) };
        addRowBtn.Click += (_, _) => AddEditorRow("NEW_KEY", "");

        var saveBtn = new Button { Content = "Save .env", FontSize = 11, Padding = new Thickness(10, 3) };
        saveBtn.Click += async (_, _) => await SaveSelectedEnvAsync();

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(6, 4) };
        toolbar.Children.Add(_fileCombo);
        toolbar.Children.Add(scanBtn);
        toolbar.Children.Add(revealBtn);
        toolbar.Children.Add(addRowBtn);
        toolbar.Children.Add(saveBtn);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        root.Children.Add(toolbar);
        Grid.SetRow(_auditText, 1);
        _auditText.Margin = new Thickness(6, 0, 6, 4);
        root.Children.Add(_auditText);
        Grid.SetRow(_rowsPanel, 2);
        root.Children.Add(new ScrollViewer { Content = _rowsPanel });
        Content = root;

        AttachedToVisualTree += (_, _) => ScanEnvFiles();
    }

    private void ScanEnvFiles()
    {
        var files = new List<string>();
        if (!string.IsNullOrWhiteSpace(_host.WorkspaceRoot) && Directory.Exists(_host.WorkspaceRoot))
        {
            files.AddRange(Directory.EnumerateFiles(_host.WorkspaceRoot, ".env*", SearchOption.AllDirectories)
                .Where(p => !p.Contains("\\node_modules\\", StringComparison.OrdinalIgnoreCase) && !p.Contains("\\.git\\", StringComparison.OrdinalIgnoreCase))
                .Select(p => Path.GetRelativePath(_host.WorkspaceRoot, p)));
        }
        _fileCombo.ItemsSource = files.Count > 0 ? files : new[] { "(no .env* files in workspace)" };
        _fileCombo.SelectedIndex = 0;
    }

    private string? SelectedPath()
    {
        if (_host.WorkspaceRoot is null || _fileCombo.SelectedItem is not string rel || rel.StartsWith('(')) return null;
        return Path.GetFullPath(Path.Combine(_host.WorkspaceRoot, rel));
    }

    private void LoadSelectedEnv()
    {
        _rowsPanel.Children.Clear();
        _editors.Clear();
        var path = SelectedPath();
        if (path is null || !File.Exists(path)) return;

        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicates = new List<string>();

        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#')) continue;
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var k = line[..eq].Trim();
            var v = line[(eq + 1)..].Trim();
            if (!keys.Add(k)) duplicates.Add(k);
            AddEditorRow(k, v);
        }

        // Compare against .env.example if present in same folder
        var example = Path.Combine(Path.GetDirectoryName(path)!, ".env.example");
        var missing = new List<string>();
        if (File.Exists(example) && !path.Equals(example, StringComparison.OrdinalIgnoreCase))
        {
            foreach (var raw in File.ReadAllLines(example))
            {
                var eq = raw.IndexOf('=');
                if (eq > 0 && !raw.TrimStart().StartsWith('#'))
                {
                    var exKey = raw[..eq].Trim();
                    if (!keys.Contains(exKey)) missing.Add(exKey);
                }
            }
        }

        _auditText.Text = $"{keys.Count} key(s)"
            + (duplicates.Count > 0 ? $" · Duplicates: {string.Join(", ", duplicates)}" : "")
            + (missing.Count > 0 ? $" · Missing vs .env.example: {string.Join(", ", missing)}" : "");
    }

    private void AddEditorRow(string key, string value)
    {
        var kBox = new TextBox { Text = key, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 11, Width = 200 };
        var vBox = new TextBox { Text = value, PasswordChar = _revealed ? '\0' : '•', FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 11 };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        row.Children.Add(kBox);
        Grid.SetColumn(vBox, 1);
        row.Children.Add(vBox);
        _editors.Add((kBox, vBox));
        _rowsPanel.Children.Add(row);
    }

    private async Task SaveSelectedEnvAsync()
    {
        var path = SelectedPath();
        if (path is null) return;
        var lines = _editors
            .Where(e => !string.IsNullOrWhiteSpace(e.KeyBox.Text))
            .Select(e => $"{e.KeyBox.Text!.Trim()}={e.ValBox.Text ?? string.Empty}");
        await File.WriteAllLinesAsync(path, lines);
        await _host.RefreshWorkspaceAsync();
        _auditText.Text = $"Saved {Path.GetFileName(path)}.";
    }
}
