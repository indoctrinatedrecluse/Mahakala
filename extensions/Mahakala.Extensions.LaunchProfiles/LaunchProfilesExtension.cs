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

namespace Mahakala.Extensions.LaunchProfiles;

public sealed class LaunchProfilesExtension : IMahakalaExtension
{
    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        context.RegisterPanel(new PanelContribution(
            "LaunchProfiles",
            "Launch & Secrets",
            "Bottom",
            host => new LaunchProfilesPanel(host, context.ProcessRunner)));
        context.Logger.Info("Launch Profiles & User Secrets Studio extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class LaunchProfilesPanel : UserControl
{
    private readonly IWorkspaceHostContext _host;
    private readonly IProcessRunner _runner;
    private readonly ComboBox _projPicker = new() { FontSize = 11.5, MinWidth = 200 };
    private readonly TextBox _launchEditor = new()
    {
        AcceptsReturn = true,
        FontFamily = new FontFamily("Consolas, Menlo, Monospace"),
        FontSize = 12,
        TextWrapping = TextWrapping.NoWrap
    };
    private readonly TextBox _secretKey = new() { PlaceholderText = "Secret Key (e.g. ApiKeys:OpenAI)", Width = 220, FontSize = 11.5 };
    private readonly TextBox _secretVal = new() { PlaceholderText = "Secret Value", Width = 220, FontSize = 11.5, PasswordChar = '•' };
    private readonly TextBlock _secretsOutput = new()
    {
        FontFamily = new FontFamily("Consolas, Menlo, Monospace"),
        FontSize = 11.5,
        Foreground = new SolidColorBrush(Color.Parse("#C9CDD6")),
        TextWrapping = TextWrapping.Wrap
    };
    private readonly TextBlock _status = new() { FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };
    private readonly List<string> _projects = [];
    private string? _selectedProject;

    public LaunchProfilesPanel(IWorkspaceHostContext host, IProcessRunner runner)
    {
        _host = host;
        _runner = runner;

        var scanBtn = new Button { Content = "Scan Projects", FontSize = 11.5, Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(6) };
        scanBtn.Click += (_, _) => ScanProjects();

        var saveLaunchBtn = new Button { Content = "Save launchSettings.json", FontSize = 11.5, Padding = new Thickness(10, 4), CornerRadius = new CornerRadius(6) };
        saveLaunchBtn.Click += async (_, _) => await SaveLaunchSettingsAsync();

        var initSecretsBtn = new Button { Content = "user-secrets init", FontSize = 11.5, Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(6) };
        initSecretsBtn.Click += async (_, _) => await RunSecretsAsync(["user-secrets", "init"]);

        var listSecretsBtn = new Button { Content = "List Secrets", FontSize = 11.5, Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(6) };
        listSecretsBtn.Click += async (_, _) => await RunSecretsAsync(["user-secrets", "list"]);

        var setSecretBtn = new Button { Content = "Set Secret", FontSize = 11.5, Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(6) };
        setSecretBtn.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_secretKey.Text)) return;
            await RunSecretsAsync(["user-secrets", "set", _secretKey.Text.Trim(), _secretVal.Text ?? string.Empty]);
            await RunSecretsAsync(["user-secrets", "list"]);
        };

        _projPicker.SelectionChanged += async (_, _) =>
        {
            if (_projPicker.SelectedIndex >= 0 && _projPicker.SelectedIndex < _projects.Count)
            {
                _selectedProject = _projects[_projPicker.SelectedIndex];
                LoadLaunchSettings();
                await RunSecretsAsync(["user-secrets", "list"]);
            }
        };

        var topBar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6 };
        topBar.Children.Add(_projPicker);
        topBar.Children.Add(scanBtn);
        topBar.Children.Add(saveLaunchBtn);
        topBar.Children.Add(initSecretsBtn);
        topBar.Children.Add(listSecretsBtn);

        var secretBar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6 };
        secretBar.Children.Add(_secretKey);
        secretBar.Children.Add(_secretVal);
        secretBar.Children.Add(setSecretBtn);

        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 10 };
        split.Children.Add(_launchEditor);
        var rightBox = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#14171F")),
            BorderBrush = new SolidColorBrush(Color.Parse("#2D3340")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10),
            Child = new ScrollViewer { Content = _secretsOutput }
        };
        Grid.SetColumn(rightBox, 1);
        split.Children.Add(rightBox);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(8) };
        root.Children.Add(topBar);
        Grid.SetRow(secretBar, 1);
        root.Children.Add(secretBar);
        Grid.SetRow(split, 2);
        root.Children.Add(split);
        Grid.SetRow(_status, 3);
        root.Children.Add(_status);
        Content = root;

        _host.WorkspaceChanged += (_, _) => ScanProjects();
        ScanProjects();
    }

    private void ScanProjects()
    {
        _projects.Clear();
        var root = _host.WorkspaceRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            _status.Text = "Open a .NET workspace to manage launchSettings.json and user-secrets.";
            return;
        }

        _projects.AddRange(Directory.EnumerateFiles(root, "*.csproj", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true
        }).Where(p => !p.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) && !p.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase)).Take(30));

        _projPicker.ItemsSource = _projects.Select(Path.GetFileName).ToList();
        if (_projects.Count > 0)
            _projPicker.SelectedIndex = 0;
        else
            _status.Text = "No .csproj files found in workspace.";
    }

    private void LoadLaunchSettings()
    {
        if (_selectedProject is null) return;
        var path = Path.Combine(Path.GetDirectoryName(_selectedProject)!, "Properties", "launchSettings.json");
        if (File.Exists(path))
        {
            _launchEditor.Text = File.ReadAllText(path);
            _status.Text = $"Loaded {path}";
        }
        else
        {
            _launchEditor.Text = "{\n  \"profiles\": {\n    \"Default\": {\n      \"commandName\": \"Project\",\n      \"dotnetRunMessages\": true,\n      \"environmentVariables\": {\n        \"ASPNETCORE_ENVIRONMENT\": \"Development\"\n      }\n    }\n  }\n}";
            _status.Text = "No Properties/launchSettings.json yet — edit and click Save to create.";
        }
    }

    private async Task SaveLaunchSettingsAsync()
    {
        if (_selectedProject is null) return;
        var propsDir = Path.Combine(Path.GetDirectoryName(_selectedProject)!, "Properties");
        Directory.CreateDirectory(propsDir);
        var path = Path.Combine(propsDir, "launchSettings.json");
        await File.WriteAllTextAsync(path, _launchEditor.Text ?? "{}");
        _status.Text = $"Saved {path}";
    }

    private async Task RunSecretsAsync(IReadOnlyList<string> args)
    {
        if (_selectedProject is null) return;
        try
        {
            var fullArgs = args.Concat(["--project", _selectedProject]).ToArray();
            var res = await _runner.RunAsync(new ProcessRequest("dotnet", fullArgs, Path.GetDirectoryName(_selectedProject)!));
            var output = string.IsNullOrWhiteSpace(res.StandardOutput) ? res.StandardError : res.StandardOutput;
            _secretsOutput.Text = string.IsNullOrWhiteSpace(output) ? "(no secrets or not initialized)" : output.Trim();
            _status.Text = $"dotnet {args[1]} exited with {res.ExitCode}";
        }
        catch (Exception ex)
        {
            _status.Text = $"User secrets error: {ex.Message}";
        }
    }
}
