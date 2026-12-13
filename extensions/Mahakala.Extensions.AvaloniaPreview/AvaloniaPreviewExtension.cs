using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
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
    private readonly TextBlock _statusText = new() { Text = "Open an .axaml file and click Render Preview.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };
    private readonly Border _previewHost = new()
    {
        Background = new SolidColorBrush(Color.Parse("#AA14171F")),
        BorderBrush = new SolidColorBrush(Color.Parse("#303644")),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12)
    };

    public AvaloniaPreviewPanel(IWorkspaceHostContext host)
    {
        _host = host;
        var renderBtn = new Button { Content = "Render Active .axaml", FontSize = 11, Padding = new Thickness(10, 4), Margin = new Thickness(6, 4) };
        renderBtn.Click += (_, _) => RenderCurrent();

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        root.Children.Add(renderBtn);
        Grid.SetRow(_statusText, 1);
        _statusText.Margin = new Thickness(6, 0, 6, 4);
        root.Children.Add(_statusText);
        Grid.SetRow(_previewHost, 2);
        _previewHost.Margin = new Thickness(6);
        root.Children.Add(new ScrollViewer { Content = _previewHost });
        Content = root;

        _host.ActiveDocumentChanged += (_, _) => Dispatcher.UIThread.Post(RenderCurrent);
    }

    private void RenderCurrent()
    {
        var path = _host.ActiveFilePath;
        var text = _host.ActiveDocumentText;
        if (string.IsNullOrWhiteSpace(text) || path is null || !Path.GetExtension(path).Equals(".axaml", StringComparison.OrdinalIgnoreCase))
        {
            _statusText.Text = "Active document is not an .axaml file.";
            return;
        }

        try
        {
            // Strip x:Class so standalone XAML markup can be instantiated dynamically without compiled code-behind.
            var sanitized = System.Text.RegularExpressions.Regex.Replace(text, "\\s+x:Class=\"[^\"]*\"", string.Empty);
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
            _statusText.Text = $"Rendered preview for {Path.GetFileName(path)}.";
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Preview error: {ex.Message}";
        }
    }
}
