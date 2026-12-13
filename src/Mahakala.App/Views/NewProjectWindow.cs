using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Mahakala.Contracts;

namespace Mahakala.App.Views;

public sealed class NewProjectWindow : Window
{
    private sealed record TemplateInfo(string Name, string ShortName, string Tags);

    private readonly IProcessRunner _runner;
    private readonly Func<string, Task> _openCreatedFolder;
    private readonly TextBox _filterBox = new() { PlaceholderText = "Filter templates (e.g. console, webapi, blazor, classlib, xunit)...", FontSize = 12 };
    private readonly ListBox _templateList = new() { Height = 200 };
    private readonly TextBox _nameBox = new() { Text = "MyApp", PlaceholderText = "Project Name", FontSize = 12 };
    private readonly TextBox _dirBox = new() { Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), FontSize = 12 };
    private readonly TextBlock _status = new() { FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")), TextWrapping = TextWrapping.Wrap };
    private readonly List<TemplateInfo> _allTemplates = [];
    private List<TemplateInfo> _filtered = [];

    public NewProjectWindow(IProcessRunner runner, string? initialDir, Func<string, Task> openCreatedFolder)
    {
        _runner = runner;
        _openCreatedFolder = openCreatedFolder;
        if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
            _dirBox.Text = initialDir;

        Title = "New .NET Project / Solution";
        Width = 640;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#151820"));

        _filterBox.TextChanged += (_, _) => ApplyFilter();

        var browseBtn = new Button { Content = "Browse...", Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(8) };
        browseBtn.Click += async (_, _) =>
        {
            var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Select Parent Folder" });
            if (dirs.Count > 0 && dirs[0].TryGetLocalPath() is { } p)
                _dirBox.Text = p;
        };

        var createBtn = new Button
        {
            Content = "Create Project",
            Padding = new Thickness(14, 6),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.Parse("#D5A65A")),
            Foreground = new SolidColorBrush(Color.Parse("#14161C")),
            FontWeight = FontWeight.SemiBold
        };
        createBtn.Click += async (_, _) => await CreateAsync(createBtn);

        var dirRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        dirRow.Children.Add(_dirBox);
        Grid.SetColumn(browseBtn, 1);
        dirRow.Children.Add(browseBtn);

        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        footer.Children.Add(_status);
        Grid.SetColumn(createBtn, 1);
        footer.Children.Add(createBtn);

        var root = new StackPanel
        {
            Spacing = 10,
            Margin = new Thickness(16),
            Children =
            {
                new TextBlock { Text = "Create New .NET Project (dotnet new)", FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#D5A65A")) },
                _filterBox,
                _templateList,
                new TextBlock { Text = "Project Name", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#8F96A3")) },
                _nameBox,
                new TextBlock { Text = "Parent Directory", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#8F96A3")) },
                dirRow,
                footer
            }
        };
        Content = root;
        Opened += async (_, _) => await LoadTemplatesAsync();
    }

    private async Task LoadTemplatesAsync()
    {
        _status.Text = "Loading installed dotnet templates...";
        try
        {
            var res = await _runner.RunAsync(new ProcessRequest("dotnet", ["new", "list"], Environment.CurrentDirectory));
            if (res.ExitCode == 0)
            {
                var started = false;
                foreach (var line in res.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.StartsWith("---", StringComparison.Ordinal))
                    {
                        started = true;
                        continue;
                    }
                    if (!started) continue;
                    var parts = line.Split(["  "], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (parts.Length >= 2)
                        _allTemplates.Add(new TemplateInfo(parts[0], parts[1].Split(',')[0].Trim(), parts.Length >= 4 ? parts[3] : ""));
                }
            }
        }
        catch { }

        if (_allTemplates.Count == 0)
        {
            _allTemplates.AddRange([
                new("Console App", "console", "C#/Common"),
                new("Class Library", "classlib", "C#/Common"),
                new("ASP.NET Core Web API", "webapi", "Web/API"),
                new("Blazor Web App", "blazor", "Web/Blazor"),
                new("xUnit Test Project", "xunit", "Test"),
                new("Solution File", "sln", "Solution")
            ]);
        }

        _status.Text = $"Loaded {_allTemplates.Count} template(s).";
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var q = (_filterBox.Text ?? string.Empty).Trim();
        _filtered = _allTemplates
            .Where(t => string.IsNullOrEmpty(q)
                        || t.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || t.ShortName.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
        _templateList.ItemsSource = _filtered.Select(t => $"{t.Name}  [{t.ShortName}]").ToList();
        if (_filtered.Count > 0)
            _templateList.SelectedIndex = 0;
    }

    private async Task CreateAsync(Button btn)
    {
        if (_templateList.SelectedIndex < 0 || _templateList.SelectedIndex >= _filtered.Count)
            return;
        var tpl = _filtered[_templateList.SelectedIndex];
        var name = _nameBox.Text?.Trim();
        var parentDir = _dirBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(parentDir))
        {
            _status.Text = "Provide a valid project name and directory.";
            return;
        }

        var targetDir = Path.Combine(parentDir, name);
        btn.IsEnabled = false;
        _status.Text = $"Running dotnet new {tpl.ShortName} -n {name}...";
        try
        {
            var res = await _runner.RunAsync(new ProcessRequest("dotnet", ["new", tpl.ShortName, "-n", name, "-o", targetDir], parentDir));
            if (res.ExitCode == 0)
            {
                Close();
                await _openCreatedFolder(targetDir);
            }
            else
            {
                _status.Text = $"Failed: {res.StandardError.Trim()}";
                btn.IsEnabled = true;
            }
        }
        catch (Exception ex)
        {
            _status.Text = $"Error: {ex.Message}";
            btn.IsEnabled = true;
        }
    }
}
