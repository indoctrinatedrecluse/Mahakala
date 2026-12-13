using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Mahakala.AI.Shared;
using Mahakala.Contracts;

namespace Mahakala.Extensions.Antigravity;

internal sealed class AntigravityPanel : UserControl
{
    private readonly AgyAcpBackend _backend;
    private readonly IWorkspaceHostContext _host;
    private readonly ChatHistoryStore _history;

    public AntigravityPanel(AgyAcpBackend backend, IWorkspaceHostContext host)
    {
        _backend = backend;
        _host = host;
        _history = new ChatHistoryStore(Path.Combine(".Mahakala", ".Antigravity"));

        Content = new TextBlock
        {
            Text = "Checking Antigravity CLI (agy acp)...",
            Margin = new Thickness(14),
            Foreground = new SolidColorBrush(Color.Parse("#AEB3BD"))
        };

        AttachedToVisualTree += async (_, _) => await RefreshStateAsync();
    }

    public async Task RefreshStateAsync()
    {
        var status = await _backend.CheckStatusAsync();
        if (status.IsInstalled && status.IsLoggedIn)
        {
            // Replace setup UI completely with the live ACP chat interface.
            Content = new AiChatPanelControl(_backend, _history, _host);
            return;
        }

        Content = BuildSetupUi(status);
    }

    private Control BuildSetupUi(AgyEnvironmentStatus status)
    {
        var title = new TextBlock
        {
            Text = status.IsInstalled ? "Sign in to Antigravity" : "Antigravity CLI (agy acp) Setup",
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#D5A65A"))
        };

        var detail = new TextBlock
        {
            Text = status.StatusMessage,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#ECE9E2"))
        };

        var feedback = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };

        // Manual executable path selector (available both when missing/corrupted and when unconfigured/installed)
        var manualPathBox = new TextBox
        {
            Text = _backend.CustomExecutablePath ?? status.ExecutablePath ?? string.Empty,
            Watermark = "Path to agy.exe / agy...",
            FontSize = 11.5,
            MinWidth = 240
        };
        var browseBtn = new Button { Content = "Browse...", CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5), FontSize = 11.5 };
        browseBtn.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner)
                return;
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Select agy executable",
                AllowMultiple = false
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
            {
                manualPathBox.Text = path;
                if (await _backend.SetAndValidateExecutableAsync(path))
                    await RefreshStateAsync();
                else
                    feedback.Text = $"'{path}' failed ACP validation (not a valid agy CLI).";
            }
        };
        var setReloadBtn = new Button { Content = "Set Path & Reload", CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5), FontSize = 11.5 };
        setReloadBtn.Click += async (_, _) =>
        {
            var path = manualPathBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(path))
            {
                feedback.Text = "Enter or browse to the agy executable path first.";
                return;
            }
            if (await _backend.SetAndValidateExecutableAsync(path))
                await RefreshStateAsync();
            else
                feedback.Text = $"'{path}' failed ACP validation (not a valid agy CLI).";
        };

        var manualRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
        manualRow.Children.Add(manualPathBox);
        Grid.SetColumn(browseBtn, 1);
        manualRow.Children.Add(browseBtn);
        Grid.SetColumn(setReloadBtn, 2);
        manualRow.Children.Add(setReloadBtn);

        var actions = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };

        if (!status.IsInstalled)
        {
            var installBtn = new Button { Content = "Install Antigravity CLI & Add to PATH", CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 6) };
            installBtn.Click += async (_, _) =>
            {
                feedback.Text = "Installing @google/antigravity via npm...";
                var (ok, msg) = await _backend.InstallCliAsync();
                feedback.Text = msg;
                if (ok) await RefreshStateAsync();
            };
            actions.Children.Add(installBtn);
        }
        else
        {
            var loginBtn = new Button
            {
                Content = "Sign In with Google (agy acp --login)",
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 6),
                Background = new SolidColorBrush(Color.Parse("#D5A65A")),
                Foreground = new SolidColorBrush(Color.Parse("#14161C")),
                FontWeight = FontWeight.SemiBold
            };
            loginBtn.Click += (_, _) => _backend.LaunchInteractiveLogin();
            actions.Children.Add(loginBtn);
        }

        var refreshBtn = new Button { Content = "Refresh Status", CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 6) };
        refreshBtn.Click += async (_, _) => await RefreshStateAsync();
        actions.Children.Add(refreshBtn);

        // Minimizable manual sign-in guide
        var guideExpander = new Expander
        {
            Header = "Manual Sign-In Guide (agy acp)",
            IsExpanded = status.IsInstalled,
            Content = new TextBlock
            {
                Text = "1. Ensure Antigravity CLI (agy) is installed or selected above.\n" +
                       "2. Click 'Sign In with Google (agy acp --login)' (or run `agy acp --login` in your terminal).\n" +
                       "3. Complete Google OAuth using your personal or business Google account that holds an active Antigravity / Google AI subscription.\n" +
                       "4. Return to Mahakala and click 'Refresh Status' — the panel will automatically switch to the live ACP chat UI.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.Parse("#B4BAC6"))
            }
        };

        var stack = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                title,
                detail,
                new TextBlock { Text = "Manual Executable Path", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#8D929E")) },
                manualRow,
                actions,
                guideExpander,
                feedback
            }
        };

        return new ScrollViewer
        {
            Content = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#CC191D26")),
                BorderBrush = new SolidColorBrush(Color.Parse("#303644")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Margin = new Thickness(12),
                Padding = new Thickness(16),
                Child = stack
            }
        };
    }
}
