using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.ProjectEditor;

public sealed class ProjectEditorExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "ProjectEditor",
            "Project Properties",
            "Bottom",
            host => new ProjectEditorPanel(host)));
        context.Logger.Info(".NET Project & CPM Editor extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info(".NET Project & CPM Editor extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class ProjectEditorPanel : UserControl
{
    private readonly IWorkspaceHostContext _host;
    private readonly ComboBox _projectCombo = new() { MinWidth = 220, FontSize = 11 };
    private readonly TextBox _tfmBox = new() { FontSize = 12, MinWidth = 110 };
    private readonly TextBox _outputTypeBox = new() { FontSize = 12, MinWidth = 110 };
    private readonly TextBox _langVerBox = new() { FontSize = 12, MinWidth = 110 };
    private readonly CheckBox _nullableCheck = new() { Content = "Nullable", FontSize = 11 };
    private readonly CheckBox _implicitCheck = new() { Content = "ImplicitUsings", FontSize = 11 };
    private readonly ListBox _refsList = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 11, FontFamily = new FontFamily("Consolas, Menlo, Monospace") };
    private readonly TextBlock _statusText = new() { Text = "Select a .csproj to edit properties.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };

    public ProjectEditorPanel(IWorkspaceHostContext host)
    {
        _host = host;

        _projectCombo.SelectionChanged += (_, _) => LoadSelectedProject();

        var saveBtn = new Button { Content = "Save .csproj", FontSize = 11, Padding = new Thickness(10, 4) };
        saveBtn.Click += async (_, _) => await SaveSelectedProjectAsync();

        var cpmBtn = new Button { Content = "Create Directory.Packages.props", FontSize = 11, Padding = new Thickness(10, 4) };
        cpmBtn.Click += async (_, _) => await CreateCpmAsync();

        var refreshBtn = new Button { Content = "↻", FontSize = 12, Padding = new Thickness(6, 2) };
        refreshBtn.Click += (_, _) => RefreshProjects();

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 4, Margin = new Thickness(6, 4) };
        toolbar.Children.Add(_projectCombo);
        toolbar.Children.Add(refreshBtn);
        toolbar.Children.Add(saveBtn);
        toolbar.Children.Add(cpmBtn);

        var propsRow = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 10, LineSpacing = 6, Margin = new Thickness(6, 4) };
        propsRow.Children.Add(new TextBlock { Text = "TFM:", VerticalAlignment = VerticalAlignment.Center, FontSize = 11 });
        propsRow.Children.Add(_tfmBox);
        propsRow.Children.Add(new TextBlock { Text = "OutputType:", VerticalAlignment = VerticalAlignment.Center, FontSize = 11 });
        propsRow.Children.Add(_outputTypeBox);
        propsRow.Children.Add(new TextBlock { Text = "LangVersion:", VerticalAlignment = VerticalAlignment.Center, FontSize = 11 });
        propsRow.Children.Add(_langVerBox);
        propsRow.Children.Add(_nullableCheck);
        propsRow.Children.Add(_implicitCheck);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*"), Margin = new Thickness(6) };
        root.Children.Add(toolbar);
        Grid.SetRow(_statusText, 1);
        root.Children.Add(_statusText);
        Grid.SetRow(propsRow, 2);
        root.Children.Add(propsRow);
        Grid.SetRow(_refsList, 3);
        root.Children.Add(_refsList);
        Content = root;

        AttachedToVisualTree += (_, _) => RefreshProjects();
    }

    private void RefreshProjects()
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(_host.WorkspaceRoot) && Directory.Exists(_host.WorkspaceRoot))
        {
            list.AddRange(Directory.EnumerateFiles(_host.WorkspaceRoot, "*.csproj", SearchOption.AllDirectories)
                .Where(p => !p.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) && !p.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase))
                .Select(p => Path.GetRelativePath(_host.WorkspaceRoot, p)));
        }
        _projectCombo.ItemsSource = list.Count > 0 ? list : new[] { "(no .csproj found)" };
        _projectCombo.SelectedIndex = 0;
    }

    private string? SelectedCsproj()
    {
        if (_host.WorkspaceRoot is null || _projectCombo.SelectedItem is not string rel || rel.StartsWith('(')) return null;
        return Path.GetFullPath(Path.Combine(_host.WorkspaceRoot, rel));
    }

    private void LoadSelectedProject()
    {
        var path = SelectedCsproj();
        if (path is null || !File.Exists(path)) return;

        var doc = XDocument.Load(path);
        var pg = doc.Root?.Elements("PropertyGroup").FirstOrDefault();
        _tfmBox.Text = pg?.Element("TargetFramework")?.Value ?? "";
        _outputTypeBox.Text = pg?.Element("OutputType")?.Value ?? "Library";
        _langVerBox.Text = pg?.Element("LangVersion")?.Value ?? "default";
        _nullableCheck.IsChecked = string.Equals(pg?.Element("Nullable")?.Value, "enable", StringComparison.OrdinalIgnoreCase);
        _implicitCheck.IsChecked = string.Equals(pg?.Element("ImplicitUsings")?.Value, "enable", StringComparison.OrdinalIgnoreCase);

        _refsList.Items.Clear();
        foreach (var pr in doc.Descendants("ProjectReference"))
            _refsList.Items.Add($"[Project] {pr.Attribute("Include")?.Value}");
        foreach (var pkg in doc.Descendants("PackageReference"))
            _refsList.Items.Add($"[Package] {pkg.Attribute("Include")?.Value} ({pkg.Attribute("Version")?.Value ?? "CPM"})");

        _statusText.Text = $"Loaded {Path.GetFileName(path)}.";
    }

    private async Task SaveSelectedProjectAsync()
    {
        var path = SelectedCsproj();
        if (path is null || !File.Exists(path)) return;

        var doc = XDocument.Load(path);
        var pg = doc.Root?.Elements("PropertyGroup").FirstOrDefault();
        if (pg is null && doc.Root is not null)
        {
            pg = new XElement("PropertyGroup");
            doc.Root.AddFirst(pg);
        }
        if (pg is null) return;

        SetOrRemove(pg, "TargetFramework", _tfmBox.Text);
        SetOrRemove(pg, "OutputType", _outputTypeBox.Text == "Library" ? "" : _outputTypeBox.Text);
        SetOrRemove(pg, "LangVersion", _langVerBox.Text == "default" ? "" : _langVerBox.Text);
        SetOrRemove(pg, "Nullable", _nullableCheck.IsChecked == true ? "enable" : "disable");
        SetOrRemove(pg, "ImplicitUsings", _implicitCheck.IsChecked == true ? "enable" : "disable");

        doc.Save(path);
        await _host.RefreshWorkspaceAsync();
        _statusText.Text = $"Saved {Path.GetFileName(path)}.";
    }

    private async Task CreateCpmAsync()
    {
        if (string.IsNullOrWhiteSpace(_host.WorkspaceRoot)) return;
        var cpmPath = Path.Combine(_host.WorkspaceRoot, "Directory.Packages.props");
        if (!File.Exists(cpmPath))
        {
            await File.WriteAllTextAsync(cpmPath, """
                <Project>
                  <PropertyGroup>
                    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
                  </PropertyGroup>
                  <ItemGroup>
                  </ItemGroup>
                </Project>
                """);
            await _host.RefreshWorkspaceAsync();
        }
        await _host.OpenFileAsync(cpmPath);
        _statusText.Text = "Opened Directory.Packages.props.";
    }

    private static void SetOrRemove(XElement pg, string name, string? value)
    {
        var el = pg.Element(name);
        if (string.IsNullOrWhiteSpace(value))
            el?.Remove();
        else if (el is null)
            pg.Add(new XElement(name, value.Trim()));
        else
            el.Value = value.Trim();
    }
}
