using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.NuGetAudit;

public sealed class NuGetAuditExtension : IMahakalaExtension
{
    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        context.RegisterPanel(new PanelContribution(
            "NuGetAudit",
            "NuGet Audit",
            "Bottom",
            host => new NuGetAuditPanel(host, context.ProcessRunner)));
        context.Logger.Info("NuGet Vulnerability & Outdated Audit extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed record NuGetAuditRow(
    string Project,
    string ProjectPath,
    string PackageId,
    string ResolvedVersion,
    string Detail,
    string Category);

internal sealed class NuGetAuditPanel : UserControl
{
    private readonly IWorkspaceHostContext _host;
    private readonly IProcessRunner _runner;
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false,
        IsReadOnly = true,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal
    };
    private readonly TextBlock _status = new() { FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };

    public NuGetAuditPanel(IWorkspaceHostContext host, IProcessRunner runner)
    {
        _host = host;
        _runner = runner;

        _grid.Columns.Add(new DataGridTextColumn { Header = "Category", Binding = new Binding(nameof(NuGetAuditRow.Category)), Width = new DataGridLength(105) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Project", Binding = new Binding(nameof(NuGetAuditRow.Project)), Width = new DataGridLength(180) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Package", Binding = new Binding(nameof(NuGetAuditRow.PackageId)), Width = new DataGridLength(220) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Resolved", Binding = new Binding(nameof(NuGetAuditRow.ResolvedVersion)), Width = new DataGridLength(110) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Latest / Advisory", Binding = new Binding(nameof(NuGetAuditRow.Detail)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

        var vulnBtn = new Button { Content = "Scan Vulnerable", FontSize = 11.5, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6) };
        vulnBtn.Click += async (_, _) => await ScanAsync("--vulnerable", "Vulnerable");

        var outdatedBtn = new Button { Content = "Scan Outdated", FontSize = 11.5, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6) };
        outdatedBtn.Click += async (_, _) => await ScanAsync("--outdated", "Outdated");

        var depBtn = new Button { Content = "Scan Deprecated", FontSize = 11.5, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(6) };
        depBtn.Click += async (_, _) => await ScanAsync("--deprecated", "Deprecated");

        var upgradeBtn = new Button
        {
            Content = "Upgrade Selected",
            FontSize = 11.5,
            Padding = new Thickness(10, 5),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.Parse("#2B313D")),
            Foreground = new SolidColorBrush(Color.Parse("#4EC9B0"))
        };
        upgradeBtn.Click += async (_, _) => await UpgradeSelectedAsync();

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6 };
        toolbar.Children.Add(vulnBtn);
        toolbar.Children.Add(outdatedBtn);
        toolbar.Children.Add(depBtn);
        toolbar.Children.Add(upgradeBtn);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(8) };
        root.Children.Add(toolbar);
        Grid.SetRow(_grid, 1);
        root.Children.Add(_grid);
        Grid.SetRow(_status, 2);
        root.Children.Add(_status);
        Content = root;

        _status.Text = "Click a scan mode to run `dotnet list package` against the active workspace.";
    }

    private async Task ScanAsync(string flag, string category)
    {
        var root = _host.WorkspaceRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            _status.Text = "Open a .NET workspace or solution first.";
            return;
        }

        _status.Text = $"Running dotnet list package {flag}...";
        try
        {
            var res = await _runner.RunAsync(new ProcessRequest("dotnet", ["list", "package", flag, "--format", "json"], root));
            if (string.IsNullOrWhiteSpace(res.StandardOutput))
            {
                _status.Text = string.IsNullOrWhiteSpace(res.StandardError) ? "No output returned." : res.StandardError.Trim();
                return;
            }

            var rows = ParseNuGetJson(res.StandardOutput, category);
            _grid.ItemsSource = rows;
            _status.Text = $"{category} scan complete: {rows.Count} package finding(s).";
        }
        catch (Exception ex)
        {
            _status.Text = $"Scan failed: {ex.Message}";
        }
    }

    private async Task UpgradeSelectedAsync()
    {
        if (_grid.SelectedItem is not NuGetAuditRow row || string.IsNullOrWhiteSpace(row.ProjectPath))
            return;

        _status.Text = $"Upgrading {row.PackageId} in {row.Project}...";
        try
        {
            var res = await _runner.RunAsync(new ProcessRequest("dotnet", ["add", row.ProjectPath, "package", row.PackageId],
                Path.GetDirectoryName(row.ProjectPath)!));
            _status.Text = res.ExitCode == 0
                ? $"Upgraded {row.PackageId} in {row.Project}."
                : $"Upgrade failed: {res.StandardError.Trim()}";
        }
        catch (Exception ex)
        {
            _status.Text = $"Upgrade failed: {ex.Message}";
        }
    }

    private static List<NuGetAuditRow> ParseNuGetJson(string json, string category)
    {
        var rows = new List<NuGetAuditRow>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("projects", out var projects))
                return rows;

            foreach (var proj in projects.EnumerateArray())
            {
                var path = proj.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
                var projName = Path.GetFileNameWithoutExtension(path);
                if (!proj.TryGetProperty("frameworks", out var fws)) continue;

                foreach (var fw in fws.EnumerateArray())
                {
                    if (!fw.TryGetProperty("topLevelPackages", out var pkgs)) continue;
                    foreach (var pkg in pkgs.EnumerateArray())
                    {
                        var id = pkg.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                        var resolved = pkg.TryGetProperty("resolvedVersion", out var rv) ? rv.GetString() ?? "" : "";
                        var detail = pkg.TryGetProperty("latestVersion", out var lv) ? $"Latest: {lv.GetString()}" : "";
                        if (string.IsNullOrEmpty(detail) && pkg.TryGetProperty("vulnerabilities", out var vulns) && vulns.GetArrayLength() > 0)
                        {
                            var first = vulns[0];
                            var sev = first.TryGetProperty("severity", out var s) ? s.GetString() : "Unknown";
                            var url = first.TryGetProperty("advisoryurl", out var u) ? u.GetString() : "";
                            detail = $"{sev}: {url}";
                        }
                        rows.Add(new NuGetAuditRow(projName, path, id, resolved, detail, category));
                    }
                }
            }
        }
        catch { }
        return rows;
    }
}
