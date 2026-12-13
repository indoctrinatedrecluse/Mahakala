using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mahakala.Core;

namespace Mahakala.App.Views;

public sealed class UpdaterWindow : Window
{
    private readonly UpdateService _updater;
    private readonly TextBlock _versionHeader = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#D5A65A")) };
    private readonly TextBlock _statusText = new() { FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#ECE9E2")), TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _notesHost = new() { Spacing = 6 };
    private readonly ProgressBar _progressBar = new() { Minimum = 0, Maximum = 100, Height = 12, IsVisible = false };
    private readonly Button _installBtn = new()
    {
        Content = "Download & Install Update",
        IsVisible = false,
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(14, 6),
        Background = new SolidColorBrush(Color.Parse("#D5A65A")),
        Foreground = new SolidColorBrush(Color.Parse("#14161C")),
        FontWeight = FontWeight.SemiBold
    };

    private UpdateCheckResult? _latestResult;
    private CancellationTokenSource? _cts;

    public UpdaterWindow(UpdateService updater, UpdateCheckResult? initialResult = null)
    {
        _updater = updater;
        Title = "Mahakala — Software Updates";
        Width = 600;
        Height = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#151820"));

        var checkBtn = new Button { Content = "Check Again", CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 6) };
        checkBtn.Click += async (_, _) => await CheckAsync();

        _installBtn.Click += async (_, _) => await DownloadAndInstallAsync();

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        footer.Children.Add(checkBtn);
        footer.Children.Add(_installBtn);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto"), RowSpacing = 10, Margin = new Thickness(16) };
        root.Children.Add(_versionHeader);
        Grid.SetRow(_statusText, 1);
        root.Children.Add(_statusText);
        Grid.SetRow(_notesHost, 2);
        root.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.Parse("#0F1116")),
            BorderBrush = new SolidColorBrush(Color.Parse("#303644")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10),
            Child = new ScrollViewer { Content = _notesHost }
        });
        Grid.SetRow(_progressBar, 3);
        root.Children.Add(_progressBar);
        Grid.SetRow(footer, 4);
        root.Children.Add(footer);
        Content = root;

        Closing += (_, _) => _cts?.Cancel();

        if (initialResult is not null)
            ApplyResult(initialResult);
        else
            Opened += async (_, _) => await CheckAsync();
    }

    private async Task CheckAsync()
    {
        _versionHeader.Text = $"Mahakala v{UpdateService.CurrentVersion}";
        _statusText.Text = "Checking for updates...";
        _installBtn.IsVisible = false;
        var result = await _updater.CheckForUpdatesAsync();
        ApplyResult(result);
    }

    private void ApplyResult(UpdateCheckResult res)
    {
        _latestResult = res;
        if (res.UpdateAvailable)
        {
            _versionHeader.Text = $"Update Available: v{res.CurrentVersion}  →  v{res.LatestVersion}";
            _statusText.Text = res.DownloadUrl is not null
                ? $"Ready to download {res.AssetName}."
                : "New version found, but no Windows installer asset was attached.";
            _installBtn.IsVisible = res.DownloadUrl is not null;
            RenderMarkdownNotes(res.ReleaseNotesMarkdown);
        }
        else
        {
            _versionHeader.Text = $"Mahakala v{res.CurrentVersion}";
            _statusText.Text = string.IsNullOrWhiteSpace(res.ErrorMessage)
                ? "You are running the latest version."
                : $"Could not check updates: {res.ErrorMessage}";
            _installBtn.IsVisible = false;
            RenderMarkdownNotes(string.IsNullOrWhiteSpace(res.ReleaseNotesMarkdown) ? "_No newer release notes._" : res.ReleaseNotesMarkdown);
        }
    }

    private async Task DownloadAndInstallAsync()
    {
        if (_latestResult?.DownloadUrl is null || _latestResult.AssetName is null)
            return;

        _cts = new CancellationTokenSource();
        _installBtn.IsEnabled = false;
        _progressBar.IsVisible = true;
        _progressBar.Value = 0;

        var progress = new Progress<DownloadProgress>(p => Dispatcher.UIThread.Post(() =>
        {
            _progressBar.Value = p.Percent;
            var mb = p.BytesReceived / (1024.0 * 1024.0);
            _statusText.Text = p.TotalBytes is > 0
                ? $"Downloading {_latestResult.AssetName}... {mb:F1} / {p.TotalBytes.Value / (1024.0 * 1024.0):F1} MB ({p.Percent:F0}%)"
                : $"Downloading {_latestResult.AssetName}... {mb:F1} MB";
        }));

        try
        {
            var path = await _updater.DownloadUpdateAsync(_latestResult.DownloadUrl, _latestResult.AssetName, progress, _cts.Token);
            _statusText.Text = "Download complete. Launching installer...";
            _updater.LaunchInstallerAndExit(path);
            Close();
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Download failed: {ex.Message}";
            _installBtn.IsEnabled = true;
        }
    }

    private void RenderMarkdownNotes(string markdown)
    {
        _notesHost.Children.Clear();
        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.StartsWith("### ", StringComparison.Ordinal))
                _notesHost.Children.Add(new TextBlock { Text = raw[4..], FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#E3C58F")), TextWrapping = TextWrapping.Wrap });
            else if (raw.StartsWith("## ", StringComparison.Ordinal))
                _notesHost.Children.Add(new TextBlock { Text = raw[3..], FontSize = 14, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse("#D5A65A")), TextWrapping = TextWrapping.Wrap });
            else if (raw.StartsWith("# ", StringComparison.Ordinal))
                _notesHost.Children.Add(new TextBlock { Text = raw[2..], FontSize = 15, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse("#F1D08A")), TextWrapping = TextWrapping.Wrap });
            else if (!string.IsNullOrWhiteSpace(raw))
                _notesHost.Children.Add(new SelectableTextBlock { Text = raw, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#D8D6D0")), TextWrapping = TextWrapping.Wrap });
        }
    }
}
