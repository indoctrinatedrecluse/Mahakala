using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.ApiClient;

public sealed class ApiClientExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "ApiClient",
            "HTTP Client",
            "Bottom",
            host => new ApiClientPanel(host)));
        context.Logger.Info("HTTP & REST Client extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("HTTP & REST Client extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class ApiClientPanel : UserControl
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly IWorkspaceHostContext _host;
    private readonly ComboBox _methodCombo = new() { ItemsSource = new[] { "GET", "POST", "PUT", "PATCH", "DELETE" }, SelectedIndex = 0, Width = 90, FontSize = 11 };
    private readonly TextBox _urlBox = new() { PlaceholderText = "https://api.github.com/zen", Text = "https://api.github.com/zen", FontSize = 12, MinWidth = 280 };
    private readonly TextBox _headersBox = new() { PlaceholderText = "Headers (one per line: Key: Value)", AcceptsReturn = true, Height = 56, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 11 };
    private readonly TextBox _bodyBox = new() { PlaceholderText = "Request Body (JSON/Text)", AcceptsReturn = true, Height = 56, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 11 };
    private readonly TextBox _responseBox = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 11, Background = new SolidColorBrush(Color.Parse("#AA0E1014")) };
    private readonly TextBlock _statusText = new() { Text = "Enter URL or load from active .http file.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };

    public ApiClientPanel(IWorkspaceHostContext host)
    {
        _host = host;

        var sendBtn = new Button { Content = "▶ Send", FontSize = 11, Padding = new Thickness(12, 4) };
        sendBtn.Click += async (_, _) => await SendAsync();

        var fromHttpBtn = new Button { Content = "Parse Active .http", FontSize = 11, Padding = new Thickness(8, 4) };
        fromHttpBtn.Click += (_, _) => ParseActiveHttpFile();

        var topBar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 6, Margin = new Thickness(6, 4) };
        topBar.Children.Add(_methodCombo);
        Grid.SetColumn(_urlBox, 1);
        topBar.Children.Add(_urlBox);
        Grid.SetColumn(sendBtn, 2);
        topBar.Children.Add(sendBtn);
        Grid.SetColumn(fromHttpBtn, 3);
        topBar.Children.Add(fromHttpBtn);

        var reqGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 8, Margin = new Thickness(6, 2) };
        reqGrid.Children.Add(_headersBox);
        Grid.SetColumn(_bodyBox, 1);
        reqGrid.Children.Add(_bodyBox);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*") };
        root.Children.Add(topBar);
        Grid.SetRow(_statusText, 1);
        _statusText.Margin = new Thickness(6, 0, 6, 2);
        root.Children.Add(_statusText);
        Grid.SetRow(reqGrid, 2);
        root.Children.Add(reqGrid);
        Grid.SetRow(_responseBox, 3);
        _responseBox.Margin = new Thickness(6);
        root.Children.Add(_responseBox);
        Content = root;
    }

    private void ParseActiveHttpFile()
    {
        var text = _host.ActiveDocumentText;
        if (string.IsNullOrWhiteSpace(text)) return;

        var lines = text.Replace("\r\n", "\n").Split('\n');
        var headers = new StringBuilder();
        var body = new StringBuilder();
        var inBody = false;
        var foundMethod = false;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (!foundMethod && (line.StartsWith("GET ", StringComparison.OrdinalIgnoreCase)
                                 || line.StartsWith("POST ", StringComparison.OrdinalIgnoreCase)
                                 || line.StartsWith("PUT ", StringComparison.OrdinalIgnoreCase)
                                 || line.StartsWith("PATCH ", StringComparison.OrdinalIgnoreCase)
                                 || line.StartsWith("DELETE ", StringComparison.OrdinalIgnoreCase)))
            {
                var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                _methodCombo.SelectedItem = parts[0].ToUpperInvariant();
                if (parts.Length > 1) _urlBox.Text = parts[1].Trim();
                foundMethod = true;
                continue;
            }
            if (!foundMethod) continue;
            if (!inBody && string.IsNullOrWhiteSpace(line)) { inBody = true; continue; }
            if (inBody) body.AppendLine(line);
            else headers.AppendLine(line);
        }

        _headersBox.Text = headers.ToString().TrimEnd();
        _bodyBox.Text = body.ToString().TrimEnd();
    }

    private async Task SendAsync()
    {
        var url = _urlBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(url)) return;

        var method = new HttpMethod(_methodCombo.SelectedItem?.ToString() ?? "GET");
        using var req = new HttpRequestMessage(method, url);

        foreach (var line in (_headersBox.Text ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = line.IndexOf(':');
            if (colon > 0)
                req.Headers.TryAddWithoutValidation(line[..colon].Trim(), line[(colon + 1)..].Trim());
        }

        if (method != HttpMethod.Get && !string.IsNullOrWhiteSpace(_bodyBox.Text))
            req.Content = new StringContent(_bodyBox.Text, Encoding.UTF8, "application/json");

        _statusText.Text = $"Sending {method} {url}...";
        var sw = Stopwatch.StartNew();
        try
        {
            using var res = await Http.SendAsync(req);
            sw.Stop();
            var rawBody = await res.Content.ReadAsStringAsync();
            var formatted = TryPrettyJson(rawBody);
            _statusText.Text = $"HTTP {(int)res.StatusCode} {res.ReasonPhrase}  ·  {sw.ElapsedMilliseconds} ms";
            _responseBox.Text = $"{res.Headers}\n{formatted}";
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Request failed: {ex.Message}";
            _responseBox.Text = ex.ToString();
        }
    }

    private static string TryPrettyJson(string raw)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true });
        }
        catch
        {
            return raw;
        }
    }
}
