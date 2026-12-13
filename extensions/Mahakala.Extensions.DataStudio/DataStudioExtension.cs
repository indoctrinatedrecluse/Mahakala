using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Mahakala.Contracts;
using Microsoft.Data.Sqlite;

namespace Mahakala.Extensions.DataStudio;

public sealed class DataStudioExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "DataStudio",
            "Data & EF Studio",
            "Bottom",
            host => new DataStudioPanel(context.CompilerResolver, context.ProcessRunner, host)));
        context.Logger.Info("Database & EF Core Studio extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Database & EF Core Studio extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class DataStudioPanel : UserControl
{
    private readonly ICompilerResolver _resolver;
    private readonly IProcessRunner _runner;
    private readonly IWorkspaceHostContext _host;

    private readonly TextBox _dbPathBox = new() { PlaceholderText = "SQLite .db/.sqlite path...", FontSize = 11, MinWidth = 220 };
    private readonly TextBox _sqlBox = new() { Text = "SELECT name, type FROM sqlite_master WHERE type IN ('table','view');", AcceptsReturn = true, Height = 56, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 12 };
    private readonly ListBox _tablesList = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 11, FontFamily = new FontFamily("Consolas, Menlo, Monospace") };
    private readonly TextBox _resultsBox = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 11, Background = new SolidColorBrush(Color.Parse("#AA0E1014")) };
    private readonly TextBlock _statusText = new() { Text = "Open a SQLite database or run EF Core migrations.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };

    public DataStudioPanel(ICompilerResolver resolver, IProcessRunner runner, IWorkspaceHostContext host)
    {
        _resolver = resolver;
        _runner = runner;
        _host = host;

        var browseBtn = new Button { Content = "Open .db...", FontSize = 11, Padding = new Thickness(8, 3) };
        browseBtn.Click += async (_, _) => await BrowseDbAsync();

        var schemaBtn = new Button { Content = "Load Schema", FontSize = 11, Padding = new Thickness(8, 3) };
        schemaBtn.Click += (_, _) => LoadSchema();

        var runSqlBtn = new Button { Content = "▶ Run SQL", FontSize = 11, Padding = new Thickness(10, 3) };
        runSqlBtn.Click += (_, _) => RunQuery();

        var efListBtn = new Button { Content = "EF Migrations List", FontSize = 11, Padding = new Thickness(8, 3) };
        efListBtn.Click += async (_, _) => await RunEfAsync(["ef", "migrations", "list"]);

        var efUpdateBtn = new Button { Content = "EF Database Update", FontSize = 11, Padding = new Thickness(8, 3) };
        efUpdateBtn.Click += async (_, _) => await RunEfAsync(["ef", "database", "update"]);

        _tablesList.DoubleTapped += (_, _) =>
        {
            if (_tablesList.SelectedItem is string tbl)
            {
                _sqlBox.Text = $"SELECT * FROM \"{tbl}\" LIMIT 100;";
                RunQuery();
            }
        };

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(6, 4) };
        toolbar.Children.Add(_dbPathBox);
        toolbar.Children.Add(browseBtn);
        toolbar.Children.Add(schemaBtn);
        toolbar.Children.Add(runSqlBtn);
        toolbar.Children.Add(efListBtn);
        toolbar.Children.Add(efUpdateBtn);

        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("200,*"), ColumnSpacing = 8, Margin = new Thickness(6) };
        split.Children.Add(_tablesList);
        Grid.SetColumn(_resultsBox, 1);
        split.Children.Add(_resultsBox);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*") };
        root.Children.Add(toolbar);
        Grid.SetRow(_statusText, 1);
        _statusText.Margin = new Thickness(6, 0, 6, 4);
        root.Children.Add(_statusText);
        Grid.SetRow(_sqlBox, 2);
        _sqlBox.Margin = new Thickness(6, 0, 6, 4);
        root.Children.Add(_sqlBox);
        Grid.SetRow(split, 3);
        root.Children.Add(split);
        Content = root;
    }

    private async Task BrowseDbAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open SQLite Database",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("SQLite DB") { Patterns = ["*.db", "*.sqlite", "*.sqlite3"] }, new FilePickerFileType("All") { Patterns = ["*.*"] }]
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } p)
        {
            _dbPathBox.Text = p;
            LoadSchema();
        }
    }

    private void LoadSchema()
    {
        var path = _dbPathBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            _statusText.Text = "Select an existing SQLite database file.";
            return;
        }
        try
        {
            _tablesList.Items.Clear();
            using var conn = new SqliteConnection($"Data Source={path}");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                _tablesList.Items.Add(reader.GetString(0));
            _statusText.Text = $"Loaded {_tablesList.Items.Count} table(s) from {Path.GetFileName(path)}.";
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Schema error: {ex.Message}";
        }
    }

    private void RunQuery()
    {
        var path = _dbPathBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            _statusText.Text = "Select an existing SQLite database file first.";
            return;
        }
        try
        {
            using var conn = new SqliteConnection($"Data Source={path}");
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = _sqlBox.Text ?? string.Empty;
            using var reader = cmd.ExecuteReader();

            var sb = new StringBuilder();
            var cols = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
            if (cols.Length > 0)
            {
                sb.AppendLine(string.Join(" | ", cols));
                sb.AppendLine(new string('-', Math.Min(120, cols.Length * 16)));
            }
            var rowCount = 0;
            while (reader.Read() && rowCount < 500)
            {
                rowCount++;
                var vals = Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? "NULL" : reader.GetValue(i).ToString());
                sb.AppendLine(string.Join(" | ", vals));
            }
            _resultsBox.Text = sb.ToString();
            _statusText.Text = $"Query returned {rowCount} row(s).";
        }
        catch (Exception ex)
        {
            _resultsBox.Text = ex.Message;
            _statusText.Text = "SQL query failed.";
        }
    }

    private async Task RunEfAsync(IReadOnlyList<string> args)
    {
        var root = _host.WorkspaceRoot;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            _statusText.Text = "Open a .NET workspace first.";
            return;
        }
        var dotnet = await _resolver.ResolveAsync(new CompilerRequest("dotnet", root));
        if (!dotnet.IsResolved || dotnet.Toolchain is null) { _statusText.Text = dotnet.Message; return; }

        _statusText.Text = $"Running dotnet {string.Join(' ', args)}...";
        var res = await _runner.RunAsync(new ProcessRequest(dotnet.Toolchain.ExecutablePath, args, root));
        _resultsBox.Text = string.IsNullOrWhiteSpace(res.StandardOutput) ? res.StandardError : res.StandardOutput;
        _statusText.Text = res.ExitCode == 0 ? "EF Core command succeeded." : $"EF Core exited with {res.ExitCode}.";
    }
}
