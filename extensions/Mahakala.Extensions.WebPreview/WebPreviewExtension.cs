using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mahakala.Contracts;

namespace Mahakala.Extensions.WebPreview;

public sealed class WebPreviewExtension : IMahakalaExtension
{
    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        context.RegisterPanel(new PanelContribution(
            "WebPreview",
            "Web Preview",
            "Bottom",
            host => new WebPreviewPanel(host)));
        context.Logger.Info("Web, Blazor & HTML Live Preview extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class WebPreviewPanel : UserControl
{
    private readonly IWorkspaceHostContext _host;
    private readonly NativeWebView _webView;
    private readonly TextBox _urlBox = new() { Text = "http://localhost:5000", FontSize = 11.5, MinWidth = 240 };
    private readonly CheckBox _autoSync = new() { Content = "Auto-Preview HTML/MD", IsChecked = true, FontSize = 11.5 };
    private readonly TextBlock _status = new()
    {
        Text = "Enter a localhost URL (ASP.NET / Blazor / Vite) or open an .html / .md file.",
        FontSize = 11,
        Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")),
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    public WebPreviewPanel(IWorkspaceHostContext host)
    {
        _host = host;
        _webView = new NativeWebView();

        var backBtn = new Button { Content = "◀", FontSize = 11, Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(6) };
        backBtn.Click += (_, _) => { try { _webView.GoBack(); } catch { } };

        var fwdBtn = new Button { Content = "▶", FontSize = 11, Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(6) };
        fwdBtn.Click += (_, _) => { try { _webView.GoForward(); } catch { } };

        var reloadBtn = new Button { Content = "↻", FontSize = 12, Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(6) };
        reloadBtn.Click += (_, _) => { try { _webView.Refresh(); } catch { } };

        var goBtn = new Button
        {
            Content = "Navigate",
            FontSize = 11.5,
            Padding = new Thickness(10, 4),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.Parse("#2B313D")),
            Foreground = new SolidColorBrush(Color.Parse("#4EC9B0"))
        };
        goBtn.Click += (_, _) => NavigateUrl();

        var activeBtn = new Button { Content = "Preview Active File", FontSize = 11.5, Padding = new Thickness(10, 4), CornerRadius = new CornerRadius(6) };
        activeBtn.Click += (_, _) => PreviewActiveDocument(force: true);

        _urlBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                NavigateUrl();
            }
        };

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        toolbar.Children.Add(backBtn);
        toolbar.Children.Add(fwdBtn);
        toolbar.Children.Add(reloadBtn);
        toolbar.Children.Add(_urlBox);
        toolbar.Children.Add(goBtn);
        toolbar.Children.Add(activeBtn);
        toolbar.Children.Add(_autoSync);

        var frame = new Border
        {
            BorderBrush = new SolidColorBrush(Color.Parse("#303644")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Child = _webView
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8, Margin = new Thickness(8) };
        root.Children.Add(toolbar);
        Grid.SetRow(frame, 1);
        root.Children.Add(frame);
        Grid.SetRow(_status, 2);
        root.Children.Add(_status);
        Content = root;

        _host.ActiveDocumentChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_autoSync.IsChecked == true)
                PreviewActiveDocument(force: false);
        });
    }

    private void NavigateUrl()
    {
        var raw = (_urlBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(raw)) return;
        if (!raw.Contains("://", StringComparison.Ordinal))
            raw = "http://" + raw;

        try
        {
            var uri = new Uri(raw);
            _webView.Navigate(uri);
            _status.Text = $"Navigated to {uri}";
        }
        catch (Exception ex)
        {
            _status.Text = $"Navigation error: {ex.Message}";
        }
    }

    private void PreviewActiveDocument(bool force)
    {
        var path = _host.ActiveFilePath;
        var text = _host.ActiveDocumentText;
        if (string.IsNullOrWhiteSpace(path) || text is null)
        {
            if (force) _status.Text = "No active HTML/Markdown file to preview.";
            return;
        }

        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".html" or ".htm")
        {
            try
            {
                var baseUri = new Uri(Path.GetDirectoryName(path)! + Path.DirectorySeparatorChar);
                _webView.NavigateToString(text, baseUri);
                _urlBox.Text = new Uri(path).AbsoluteUri;
                _status.Text = $"Previewing HTML: {Path.GetFileName(path)}";
            }
            catch (Exception ex)
            {
                _status.Text = $"HTML preview error: {ex.Message}";
            }
        }
        else if (ext == ".md")
        {
            try
            {
                var html = WrapMarkdownAsHtml(path, text);
                _webView.NavigateToString(html, new Uri(Path.GetDirectoryName(path)! + Path.DirectorySeparatorChar));
                _status.Text = $"Previewing Markdown: {Path.GetFileName(path)}";
            }
            catch (Exception ex)
            {
                _status.Text = $"Markdown preview error: {ex.Message}";
            }
        }
        else if (force)
        {
            _status.Text = $"'{ext}' is not static HTML/Markdown. Run your Blazor/ASP.NET app (Ctrl+F5) and navigate to its localhost URL.";
        }
    }

    private static string WrapMarkdownAsHtml(string path, string md)
    {
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html><head><meta charset='utf-8'><style>");
        sb.Append("body{background:#12151C;color:#E6E3DC;font-family:-apple-system,Segoe UI,sans-serif;padding:24px;line-height:1.6;max-width:860px;margin:auto;}");
        sb.Append("h1,h2,h3{color:#D5A65A;border-bottom:1px solid #2C313C;padding-bottom:4px;}");
        sb.Append("code,pre{background:#1C2029;border-radius:6px;padding:2px 6px;font-family:Consolas,monospace;color:#98C379;}");
        sb.Append("pre{padding:12px;overflow:auto;}");
        sb.Append("</style></head><body>");
        var inCode = false;
        foreach (var raw in md.Split(['\r', '\n']))
        {
            if (raw.StartsWith("```"))
            {
                sb.Append(inCode ? "</pre>" : "<pre>");
                inCode = !inCode;
                continue;
            }
            if (inCode)
            {
                sb.AppendLine(WebUtility.HtmlEncode(raw));
                continue;
            }
            if (raw.StartsWith("### ")) sb.Append("<h3>").Append(WebUtility.HtmlEncode(raw[4..])).Append("</h3>");
            else if (raw.StartsWith("## ")) sb.Append("<h2>").Append(WebUtility.HtmlEncode(raw[3..])).Append("</h2>");
            else if (raw.StartsWith("# ")) sb.Append("<h1>").Append(WebUtility.HtmlEncode(raw[2..])).Append("</h1>");
            else if (raw.StartsWith("- ") || raw.StartsWith("* ")) sb.Append("<li>").Append(WebUtility.HtmlEncode(raw[2..])).Append("</li>");
            else if (string.IsNullOrWhiteSpace(raw)) sb.Append("<br/>");
            else sb.Append("<p>").Append(WebUtility.HtmlEncode(raw)).Append("</p>");
        }
        if (inCode) sb.Append("</pre>");
        sb.Append("</body></html>");
        return sb.ToString();
    }
}
