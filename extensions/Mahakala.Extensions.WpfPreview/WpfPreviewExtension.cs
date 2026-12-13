using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Mahakala.Contracts;

namespace Mahakala.Extensions.WpfPreview;

public sealed class WpfPreviewExtension : IMahakalaExtension
{
    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        context.RegisterPanel(new PanelContribution(
            "WpfPreview",
            "WPF Preview",
            "Bottom",
            host => new WpfPreviewPanel(host, context.ProcessRunner, context.ExtensionDirectory)));
        context.Logger.Info("WPF Out-of-Process XAML Previewer extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class WpfPreviewPanel : UserControl
{
    private readonly IWorkspaceHostContext _host;
    private readonly IProcessRunner _runner;
    private readonly string _extensionDir;
    private readonly ComboBox _sizePicker = new()
    {
        ItemsSource = new[] { "900 × 600", "1280 × 720", "640 × 480" },
        SelectedIndex = 0,
        FontSize = 11.5
    };
    private readonly Image _previewImage = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _status = new()
    {
        Text = "Open a WPF .xaml file and click Render WPF XAML.",
        FontSize = 11.5,
        Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")),
        TextWrapping = TextWrapping.Wrap
    };

    public WpfPreviewPanel(IWorkspaceHostContext host, IProcessRunner runner, string extensionDir)
    {
        _host = host;
        _runner = runner;
        _extensionDir = extensionDir;

        var renderBtn = new Button
        {
            Content = "Render Active .xaml (WPF)",
            FontSize = 11.5,
            Padding = new Thickness(10, 5),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.Parse("#2B313D")),
            Foreground = new SolidColorBrush(Color.Parse("#4EC9B0"))
        };
        renderBtn.Click += async (_, _) => await RenderAsync();

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6 };
        toolbar.Children.Add(renderBtn);
        toolbar.Children.Add(_sizePicker);

        var frame = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#14171F")),
            BorderBrush = new SolidColorBrush(Color.Parse("#303644")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Child = _previewImage
        };

        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = frame
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = 8, Margin = new Thickness(8) };
        root.Children.Add(toolbar);
        Grid.SetRow(_status, 1);
        root.Children.Add(_status);
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);
        Content = root;

        _host.ActiveDocumentChanged += (_, _) => Dispatcher.UIThread.Post(async () =>
        {
            if (_host.ActiveFilePath is { } p && Path.GetExtension(p).Equals(".xaml", StringComparison.OrdinalIgnoreCase))
                await RenderAsync();
        });
    }

    private async Task RenderAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            _status.Text = "WPF out-of-process designer requires Windows (net11.0-windows).";
            return;
        }

        var path = _host.ActiveFilePath;
        var text = _host.ActiveDocumentText;
        if (string.IsNullOrWhiteSpace(text) || path is null || !Path.GetExtension(path).Equals(".xaml", StringComparison.OrdinalIgnoreCase))
        {
            _status.Text = "Open a WPF .xaml file to render.";
            return;
        }

        var previewerExe = Path.Combine(_extensionDir, "previewer", "Mahakala.WpfPreviewer.exe");
        if (!File.Exists(previewerExe))
        {
            _status.Text = $"WPF previewer host not found at {previewerExe}.";
            return;
        }

        var (w, h) = _sizePicker.SelectedIndex switch
        {
            1 => ("1280", "720"),
            2 => ("640", "480"),
            _ => ("900", "600")
        };

        var tempDir = Path.Combine(Path.GetTempPath(), "MahakalaWpfPreview");
        Directory.CreateDirectory(tempDir);
        var tempXaml = Path.Combine(tempDir, "input.xaml");
        var tempPng = Path.Combine(tempDir, "preview.png");
        await File.WriteAllTextAsync(tempXaml, text);

        _status.Text = $"Rendering WPF XAML for {Path.GetFileName(path)}...";
        try
        {
            var res = await _runner.RunAsync(new ProcessRequest(previewerExe,
                ["--input", tempXaml, "--output", tempPng, "--width", w, "--height", h],
                Path.GetDirectoryName(path)!));

            if (res.ExitCode == 0 && File.Exists(tempPng))
            {
                await using var fs = File.OpenRead(tempPng);
                _previewImage.Source = new Bitmap(fs);
                _status.Text = $"Rendered WPF preview ({w}×{h}) at {DateTime.Now:HH:mm:ss}.";
            }
            else
            {
                _status.Text = $"WPF render error: {(string.IsNullOrWhiteSpace(res.StandardError) ? res.StandardOutput : res.StandardError).Trim()}";
            }
        }
        catch (Exception ex)
        {
            _status.Text = $"WPF previewer failed: {ex.Message}";
        }
    }
}
