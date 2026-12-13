using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.PackageManager;

internal sealed class PackageManagerPanel : UserControl
{
    private static readonly HttpClient Http = CreateHttpClient();

    private readonly ICompilerResolver _compilerResolver;
    private readonly IProcessRunner _processRunner;
    private readonly IExtensionLogger _logger;
    private readonly IWorkspaceHostContext _host;

    private readonly ComboBox _channelCombo;
    private readonly ComboBox _projectCombo;
    private readonly TextBox _searchBox;
    private readonly TextBlock _statusText;
    private readonly StackPanel _resultsPanel;
    private readonly Button _installedBtn;

    public PackageManagerPanel(
        ICompilerResolver compilerResolver,
        IProcessRunner processRunner,
        IExtensionLogger logger,
        IWorkspaceHostContext host)
    {
        _compilerResolver = compilerResolver;
        _processRunner = processRunner;
        _logger = logger;
        _host = host;

        _channelCombo = new ComboBox
        {
            ItemsSource = new[] { "NuGet (.NET)", "npm (JS / Solidity)", "PyPI (Python)", "crates.io (Rust)" },
            SelectedIndex = 0,
            MinWidth = 155,
            FontSize = 11
        };

        _projectCombo = new ComboBox
        {
            MinWidth = 170,
            FontSize = 11
        };

        _searchBox = new TextBox
        {
            PlaceholderText = "Search packages (e.g. Newtonsoft.Json, @openzeppelin/contracts, requests, serde)...",
            FontSize = 12,
            MinWidth = 260
        };
        _searchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                await SearchAsync();
                e.Handled = true;
            }
        };

        var searchBtn = new Button { Content = "Search", FontSize = 11, Padding = new Thickness(10, 4) };
        searchBtn.Click += async (_, _) => await SearchAsync();

        _installedBtn = new Button { Content = "Installed (.NET)", FontSize = 11, Padding = new Thickness(8, 4) };
        _installedBtn.Click += async (_, _) => await ListInstalledDotNetAsync();

        var refreshProjectsBtn = new Button { Content = "↻", FontSize = 12, Padding = new Thickness(6, 2) };
        refreshProjectsBtn.Click += (_, _) => RefreshProjects();

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6, Margin = new Thickness(6, 4) };
        toolbar.Children.Add(_channelCombo);
        toolbar.Children.Add(_projectCombo);
        toolbar.Children.Add(refreshProjectsBtn);
        toolbar.Children.Add(_searchBox);
        toolbar.Children.Add(searchBtn);
        toolbar.Children.Add(_installedBtn);

        _statusText = new TextBlock
        {
            Text = "Select an official channel and search for packages.",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#8D929E")),
            Margin = new Thickness(6, 0, 6, 4)
        };

        _resultsPanel = new StackPanel { Spacing = 6, Margin = new Thickness(6) };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        root.Children.Add(toolbar);
        Grid.SetRow(_statusText, 1);
        root.Children.Add(_statusText);
        Grid.SetRow(_resultsPanel, 2);
        root.Children.Add(new ScrollViewer { Content = _resultsPanel });

        Content = root;
        AttachedToVisualTree += (_, _) => RefreshProjects();
    }

    private void RefreshProjects()
    {
        var projects = new List<string>();
        var root = _host.WorkspaceRoot;
        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
        {
            try
            {
                projects.AddRange(Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories)
                    .Where(p => !p.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase)
                                && !p.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase))
                    .Select(p => Path.GetRelativePath(root, p))
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
            }
            catch { }
        }

        _projectCombo.ItemsSource = projects.Count > 0 ? projects : new[] { "(no .csproj in workspace)" };
        _projectCombo.SelectedIndex = 0;
    }

    private string? GetSelectedCsprojFullPath()
    {
        if (_host.WorkspaceRoot is null || _projectCombo.SelectedItem is not string rel || rel.StartsWith('('))
            return null;
        var full = Path.GetFullPath(Path.Combine(_host.WorkspaceRoot, rel));
        return File.Exists(full) ? full : null;
    }

    private async Task SearchAsync()
    {
        var query = _searchBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            _statusText.Text = "Enter a package name or keyword to search.";
            return;
        }

        _resultsPanel.Children.Clear();
        var channelIndex = _channelCombo.SelectedIndex;
        _statusText.Text = $"Searching {_channelCombo.SelectedItem} for '{query}'...";

        try
        {
            switch (channelIndex)
            {
                case 0:
                    await SearchNuGetAsync(query);
                    break;
                case 1:
                    await SearchNpmAsync(query);
                    break;
                case 2:
                    await SearchPyPiAsync(query);
                    break;
                case 3:
                    await SearchCratesAsync(query);
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"Package search failed: {ex.Message}");
            _statusText.Text = $"Search failed: {ex.Message}";
        }
    }

    private async Task SearchNuGetAsync(string query)
    {
        var url = $"https://azuresearch-usnc.nuget.org/query?q={Uri.EscapeDataString(query)}&take=20&prerelease=false";
        var json = await Http.GetStringAsync(url);
        using var doc = JsonDocument.Parse(json);
        var data = doc.RootElement.GetProperty("data");

        var count = 0;
        foreach (var item in data.EnumerateArray())
        {
            count++;
            var id = item.GetProperty("id").GetString() ?? "";
            var version = item.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
            var desc = item.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
            var downloads = item.TryGetProperty("totalDownloads", out var dl) ? dl.GetInt64().ToString("N0") : "0";
            var nugetUrl = $"https://www.nuget.org/packages/{Uri.EscapeDataString(id)}";

            _resultsPanel.Children.Add(BuildPackageCard(
                id,
                $"v{version} · {downloads} downloads",
                desc,
                nugetUrl,
                installLabel: "Install to .csproj",
                onInstall: () => InstallNuGetPackageAsync(id, version)));
        }
        _statusText.Text = $"NuGet: {count} package(s) found for '{query}'.";
    }

    private async Task SearchNpmAsync(string query)
    {
        var url = $"https://registry.npmjs.org/-/v1/search?text={Uri.EscapeDataString(query)}&size=20";
        var json = await Http.GetStringAsync(url);
        using var doc = JsonDocument.Parse(json);
        var objects = doc.RootElement.GetProperty("objects");

        var count = 0;
        foreach (var entry in objects.EnumerateArray())
        {
            count++;
            var pkg = entry.GetProperty("package");
            var name = pkg.GetProperty("name").GetString() ?? "";
            var version = pkg.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
            var desc = pkg.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
            var npmUrl = $"https://www.npmjs.com/package/{name}";

            _resultsPanel.Children.Add(BuildPackageCard(
                name,
                $"v{version}",
                desc,
                npmUrl,
                installLabel: "npm install",
                onInstall: () => InstallNpmPackageAsync(name)));
        }
        _statusText.Text = $"npm: {count} package(s) found for '{query}'.";
    }

    private async Task SearchPyPiAsync(string query)
    {
        var url = $"https://pypi.org/pypi/{Uri.EscapeDataString(query)}/json";
        using var response = await Http.GetAsync(url);
        if (!response.IsSuccessStatusCode)
        {
            _statusText.Text = $"PyPI: No exact package named '{query}' (PyPI JSON lookup uses exact package name).";
            return;
        }
        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var info = doc.RootElement.GetProperty("info");
        var name = info.GetProperty("name").GetString() ?? query;
        var version = info.TryGetProperty("version", out var v) ? v.GetString() ?? "" : "";
        var summary = info.TryGetProperty("summary", out var s) ? s.GetString() ?? "" : "";
        var license = info.TryGetProperty("license", out var l) ? l.GetString() ?? "" : "";
        var pageUrl = $"https://pypi.org/project/{Uri.EscapeDataString(name)}/";

        _resultsPanel.Children.Add(BuildPackageCard(
            name,
            $"v{version}" + (string.IsNullOrWhiteSpace(license) ? "" : $" · {license}"),
            summary,
            pageUrl,
            installLabel: null,
            onInstall: null));
        _statusText.Text = $"PyPI: Found '{name}' v{version}.";
    }

    private async Task SearchCratesAsync(string query)
    {
        var url = $"https://crates.io/api/v1/crates?q={Uri.EscapeDataString(query)}&per_page=20";
        var json = await Http.GetStringAsync(url);
        using var doc = JsonDocument.Parse(json);
        var crates = doc.RootElement.GetProperty("crates");

        var count = 0;
        foreach (var crate in crates.EnumerateArray())
        {
            count++;
            var name = crate.GetProperty("id").GetString() ?? "";
            var version = crate.TryGetProperty("max_version", out var v) ? v.GetString() ?? "" : "";
            var desc = crate.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
            var downloads = crate.TryGetProperty("downloads", out var dl) ? dl.GetInt64().ToString("N0") : "0";
            var crateUrl = $"https://crates.io/crates/{Uri.EscapeDataString(name)}";

            _resultsPanel.Children.Add(BuildPackageCard(
                name,
                $"v{version} · {downloads} downloads",
                desc,
                crateUrl,
                installLabel: null,
                onInstall: null));
        }
        _statusText.Text = $"crates.io: {count} crate(s) found for '{query}'.";
    }

    private async Task ListInstalledDotNetAsync()
    {
        RefreshProjects();
        var csproj = GetSelectedCsprojFullPath();
        if (csproj is null)
        {
            _statusText.Text = "Open a workspace containing a .csproj to inspect installed NuGet packages.";
            return;
        }

        var resolution = await _compilerResolver.ResolveAsync(new CompilerRequest("dotnet", Path.GetDirectoryName(csproj)!));
        if (!resolution.IsResolved || resolution.Toolchain is null)
        {
            _statusText.Text = resolution.Message;
            return;
        }

        _resultsPanel.Children.Clear();
        _statusText.Text = $"Listing packages in {Path.GetFileName(csproj)}...";
        var result = await _processRunner.RunAsync(new ProcessRequest(
            resolution.Toolchain.ExecutablePath,
            ["list", csproj, "package"],
            Path.GetDirectoryName(csproj)!));

        var lines = result.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith('>'))
                continue;
            var parts = trimmed[1..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
                continue;

            var pkgId = parts[0];
            var version = parts[^1];
            _resultsPanel.Children.Add(BuildPackageCard(
                pkgId,
                $"Installed: v{version}",
                $"Referenced in {Path.GetFileName(csproj)}",
                $"https://www.nuget.org/packages/{Uri.EscapeDataString(pkgId)}",
                installLabel: "Remove",
                onInstall: () => RemoveNuGetPackageAsync(csproj, pkgId)));
        }

        _statusText.Text = $"Installed packages loaded for {Path.GetFileName(csproj)}.";
    }

    private async Task InstallNuGetPackageAsync(string packageId, string version)
    {
        var csproj = GetSelectedCsprojFullPath();
        if (csproj is null)
        {
            _statusText.Text = "Open a workspace with a .csproj file to install NuGet packages.";
            return;
        }

        var resolution = await _compilerResolver.ResolveAsync(new CompilerRequest("dotnet", Path.GetDirectoryName(csproj)!));
        if (!resolution.IsResolved || resolution.Toolchain is null)
        {
            _statusText.Text = resolution.Message;
            return;
        }

        _statusText.Text = $"Installing {packageId} ({version}) into {Path.GetFileName(csproj)}...";
        var result = await _processRunner.RunAsync(new ProcessRequest(
            resolution.Toolchain.ExecutablePath,
            ["add", csproj, "package", packageId],
            Path.GetDirectoryName(csproj)!));

        _statusText.Text = result.ExitCode == 0
            ? $"Installed {packageId} into {Path.GetFileName(csproj)}."
            : $"Install failed: {result.StandardError.Trim()}";
        _host.SetStatusMessage(_statusText.Text);
        await _host.RefreshWorkspaceAsync();
    }

    private async Task RemoveNuGetPackageAsync(string csproj, string packageId)
    {
        var resolution = await _compilerResolver.ResolveAsync(new CompilerRequest("dotnet", Path.GetDirectoryName(csproj)!));
        if (!resolution.IsResolved || resolution.Toolchain is null)
            return;

        _statusText.Text = $"Removing {packageId}...";
        var result = await _processRunner.RunAsync(new ProcessRequest(
            resolution.Toolchain.ExecutablePath,
            ["remove", csproj, "package", packageId],
            Path.GetDirectoryName(csproj)!));

        _statusText.Text = result.ExitCode == 0
            ? $"Removed {packageId} from {Path.GetFileName(csproj)}."
            : $"Remove failed: {result.StandardError.Trim()}";
        await ListInstalledDotNetAsync();
    }

    private async Task InstallNpmPackageAsync(string packageName)
    {
        var root = _host.WorkspaceRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            _statusText.Text = "Open a workspace folder to run npm install.";
            return;
        }

        var resolution = await _compilerResolver.ResolveAsync(new CompilerRequest("npm", root));
        if (!resolution.IsResolved || resolution.Toolchain is null)
        {
            _statusText.Text = resolution.Message;
            return;
        }

        _statusText.Text = $"Running npm install {packageName}...";
        var result = await _processRunner.RunAsync(new ProcessRequest(
            resolution.Toolchain.ExecutablePath,
            ["install", packageName],
            root));

        _statusText.Text = result.ExitCode == 0
            ? $"Installed npm package {packageName}."
            : $"npm install failed: {result.StandardError.Trim()}";
        await _host.RefreshWorkspaceAsync();
    }

    private Control BuildPackageCard(
        string title,
        string meta,
        string description,
        string url,
        string? installLabel,
        Func<Task>? onInstall)
    {
        var openBtn = new Button { Content = "Open Web", FontSize = 11, Padding = new Thickness(8, 3) };
        openBtn.Click += (_, _) => OpenUrl(url);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (installLabel is not null && onInstall is not null)
        {
            var installBtn = new Button { Content = installLabel, FontSize = 11, Padding = new Thickness(8, 3) };
            installBtn.Click += async (_, _) => await onInstall();
            actions.Children.Add(installBtn);
        }
        actions.Children.Add(openBtn);

        var info = new StackPanel { Spacing = 3 };
        info.Children.Add(new TextBlock { Text = $"{title}  ·  {meta}", FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#ECE9E2")) });
        if (!string.IsNullOrWhiteSpace(description))
            info.Children.Add(new TextBlock { Text = description, FontSize = 11, TextWrapping = TextWrapping.Wrap, MaxLines = 2, Foreground = new SolidColorBrush(Color.Parse("#9AA0AC")) });

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        grid.Children.Add(info);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        return new Border
        {
            Background = new SolidColorBrush(Color.Parse("#CC1A1E26")),
            BorderBrush = new SolidColorBrush(Color.Parse("#30343D")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(10, 8),
            Child = grid
        };
    }

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { _logger.Warning($"Could not open '{url}': {ex.Message}"); }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mahakala-IDE/0.1");
        return client;
    }
}
