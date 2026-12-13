using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Mahakala.Contracts;

namespace Mahakala.Extensions.AvaloniaPreview;

public sealed class AvaloniaPreviewExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "AvaloniaPreview",
            "AXAML Preview",
            "Bottom",
            host => new AvaloniaPreviewPanel(host)));
        context.Logger.Info("Avalonia XAML Live Previewer extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Avalonia XAML Live Previewer extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class AvaloniaPreviewPanel : UserControl
{
    private readonly IWorkspaceHostContext _host;
    private readonly CheckBox _autoRefresh = new() { Content = "Auto-Refresh", IsChecked = true, FontSize = 11.5 };
    private readonly ComboBox _viewportPicker = new()
    {
        ItemsSource = new[] { "Responsive Fit", "Desktop (1280×800)", "Tablet (800×1024)", "Mobile (390×844)" },
        SelectedIndex = 0,
        FontSize = 11.5
    };
    private readonly Slider _zoomSlider = new() { Minimum = 0.5, Maximum = 1.5, Value = 1.0, Width = 100, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _zoomLabel = new() { Text = "100%", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _statusText = new()
    {
        Text = "Open an .axaml file to preview.",
        FontSize = 11.5,
        Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")),
        TextWrapping = TextWrapping.Wrap
    };
    private readonly Border _previewHost = new()
    {
        Background = new SolidColorBrush(Color.Parse("#14171F")),
        BorderBrush = new SolidColorBrush(Color.Parse("#303644")),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(14),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top
    };
    private readonly DispatcherTimer _debounceTimer;
    private AssemblyLoadContext? _projectAlc;

    public AvaloniaPreviewPanel(IWorkspaceHostContext host)
    {
        _host = host;
        _debounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            if (_autoRefresh.IsChecked == true)
                RenderCurrent();
        };

        var renderBtn = new Button
        {
            Content = "Render Active .axaml",
            FontSize = 11.5,
            Padding = new Thickness(10, 5),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.Parse("#2B313D")),
            Foreground = new SolidColorBrush(Color.Parse("#4EC9B0"))
        };
        renderBtn.Click += (_, _) => RenderCurrent();

        _viewportPicker.SelectionChanged += (_, _) => ApplyViewport();
        _zoomSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty)
            {
                _zoomLabel.Text = $"{Math.Round(_zoomSlider.Value * 100)}%";
                _previewHost.RenderTransform = new ScaleTransform(_zoomSlider.Value, _zoomSlider.Value);
                _previewHost.RenderTransformOrigin = new RelativePoint(0.5, 0, RelativeUnit.Relative);
            }
        };

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6 };
        toolbar.Children.Add(renderBtn);
        toolbar.Children.Add(_autoRefresh);
        toolbar.Children.Add(_viewportPicker);
        toolbar.Children.Add(_zoomSlider);
        toolbar.Children.Add(_zoomLabel);

        var scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(4),
            Content = _previewHost
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = 8, Margin = new Thickness(8) };
        root.Children.Add(toolbar);
        Grid.SetRow(_statusText, 1);
        root.Children.Add(_statusText);
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);
        Content = root;

        _host.ActiveDocumentChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_autoRefresh.IsChecked == true)
            {
                _debounceTimer.Stop();
                _debounceTimer.Start();
            }
        });

        ApplyViewport();
        RenderCurrent();
    }

    private void ApplyViewport()
    {
        switch (_viewportPicker.SelectedIndex)
        {
            case 1:
                _previewHost.Width = 1280;
                _previewHost.Height = 800;
                _previewHost.HorizontalAlignment = HorizontalAlignment.Center;
                break;
            case 2:
                _previewHost.Width = 800;
                _previewHost.Height = 1024;
                _previewHost.HorizontalAlignment = HorizontalAlignment.Center;
                break;
            case 3:
                _previewHost.Width = 390;
                _previewHost.Height = 844;
                _previewHost.HorizontalAlignment = HorizontalAlignment.Center;
                break;
            default:
                _previewHost.Width = double.NaN;
                _previewHost.Height = double.NaN;
                _previewHost.HorizontalAlignment = HorizontalAlignment.Stretch;
                break;
        }
    }

    private void RenderCurrent()
    {
        var path = _host.ActiveFilePath;
        var text = _host.ActiveDocumentText;
        if (string.IsNullOrWhiteSpace(text) || path is null || !Path.GetExtension(path).Equals(".axaml", StringComparison.OrdinalIgnoreCase))
        {
            _statusText.Text = "Open an .axaml file to preview Avalonia UI.";
            return;
        }

        try
        {
            TryPrepareProjectAssemblyContext(path);
            var sanitized = Regex.Replace(text, "\\s+x:Class=\"[^\"]*\"", string.Empty);
            sanitized = Regex.Replace(sanitized, "\\s+x:DataType=\"[^\"]*\"", string.Empty);

            var obj = AvaloniaRuntimeXamlLoader.Load(sanitized);
            if (obj is Window win)
            {
                _previewHost.Child = win.Content as Control ?? new TextBlock { Text = $"Window: {win.Title}" };
                win.Content = null;
            }
            else if (obj is Control ctrl)
            {
                _previewHost.Child = ctrl;
            }
            else
            {
                _previewHost.Child = new TextBlock
                {
                    Text = $"Loaded resource/object: {obj?.GetType().Name ?? "null"}",
                    Foreground = new SolidColorBrush(Color.Parse("#D5A65A"))
                };
            }
            _statusText.Text = $"Rendered AXAML preview for {Path.GetFileName(path)} at {DateTime.Now:HH:mm:ss}.";
        }
        catch (Exception ex)
        {
            _statusText.Text = $"AXAML preview error: {ex.Message}";
            _previewHost.Child = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#2A1B1E")),
                BorderBrush = new SolidColorBrush(Color.Parse("#E06C75")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Child = new TextBlock
                {
                    Text = ex.Message,
                    Foreground = new SolidColorBrush(Color.Parse("#F2A3A9")),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12
                }
            };
        }
    }

    private void TryPrepareProjectAssemblyContext(string axamlPath)
    {
        _projectAlc?.Unload();
        _projectAlc = null;

        var dir = Path.GetDirectoryName(axamlPath);
        while (dir is not null)
        {
            if (Directory.EnumerateFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly).Any())
            {
                var binDir = Path.Combine(dir, "bin");
                if (Directory.Exists(binDir))
                {
                    var dlls = Directory.EnumerateFiles(binDir, "*.dll", SearchOption.AllDirectories)
                        .Where(d => !Path.GetFileName(d).StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase)
                                    && !Path.GetFileName(d).StartsWith("System.", StringComparison.OrdinalIgnoreCase))
                        .Take(12)
                        .ToList();
                    if (dlls.Count > 0)
                    {
                        _projectAlc = new AssemblyLoadContext("AxamlPreviewProject", isCollectible: true);
                        foreach (var dll in dlls)
                        {
                            try { _projectAlc.LoadFromAssemblyPath(dll); } catch { }
                        }
                    }
                }
                break;
            }
            dir = Path.GetDirectoryName(dir);
        }
    }
}
