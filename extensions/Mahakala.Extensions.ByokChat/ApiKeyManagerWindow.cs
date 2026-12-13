using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Mahakala.Extensions.ByokChat;

public sealed class ApiKeyManagerWindow : Window
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };
    private readonly ProviderConfigStore _store;

    public ApiKeyManagerWindow(ProviderConfigStore store)
    {
        _store = store;
        Title = "Mahakala — AI Provider API Keys & Endpoints";
        Width = 760;
        Height = 620;
        MinWidth = 640;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#151820"));

        var rows = new StackPanel { Spacing = 10, Margin = new Thickness(14) };
        var bindings = new List<(ProviderConfigEntry Entry, TextBox KeyBox, TextBox UrlBox, TextBlock Status)>();

        foreach (var provider in _store.Providers)
        {
            var keyBox = new TextBox
            {
                Text = provider.ApiKey,
                PasswordChar = '•',
                PlaceholderText = provider.Kind == ByokProviderKind.Ollama ? "(optional for local Ollama)" : "Paste API key...",
                FontSize = 12,
                CornerRadius = new CornerRadius(8)
            };

            var revealBtn = new Button
            {
                Content = "Reveal",
                FontSize = 11,
                Padding = new Thickness(10, 4),
                CornerRadius = new CornerRadius(8)
            };
            revealBtn.Click += (_, _) =>
            {
                var hidden = keyBox.PasswordChar != '\0';
                keyBox.PasswordChar = hidden ? '\0' : '•';
                revealBtn.Content = hidden ? "Hide" : "Reveal";
            };

            var urlBox = new TextBox
            {
                Text = string.IsNullOrWhiteSpace(provider.EndpointUrl) ? provider.DefaultEndpoint : provider.EndpointUrl,
                PlaceholderText = provider.DefaultEndpoint,
                FontSize = 11,
                CornerRadius = new CornerRadius(8)
            };

            var statusText = new TextBlock
            {
                Text = provider.QueriedModels.Count > 0
                    ? $"{provider.QueriedModels.Count} queried model(s) cached"
                    : "Not tested",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.Parse("#8D929E"))
            };

            var testBtn = new Button
            {
                Content = "Test Connection",
                FontSize = 11,
                Padding = new Thickness(10, 4),
                CornerRadius = new CornerRadius(8)
            };
            testBtn.Click += async (_, _) =>
            {
                provider.ApiKey = keyBox.Text?.Trim() ?? string.Empty;
                provider.EndpointUrl = string.IsNullOrWhiteSpace(urlBox.Text) ? provider.DefaultEndpoint : urlBox.Text.Trim();
                statusText.Text = "Testing & querying models...";
                statusText.Foreground = new SolidColorBrush(Color.Parse("#E3C58F"));

                var (ok, message, models) = await TestAndQueryModelsAsync(provider);
                if (ok)
                {
                    if (models.Count > 0)
                        provider.QueriedModels = models;
                    _store.Save();
                    statusText.Text = $"{message} ({models.Count} model(s) added)";
                    statusText.Foreground = new SolidColorBrush(Color.Parse("#73C991"));
                }
                else
                {
                    statusText.Text = message;
                    statusText.Foreground = new SolidColorBrush(Color.Parse("#F14C4C"));
                }
            };

            var keyRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
            keyRow.Children.Add(keyBox);
            Grid.SetColumn(revealBtn, 1);
            keyRow.Children.Add(revealBtn);

            var urlRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
            urlRow.Children.Add(urlBox);
            Grid.SetColumn(testBtn, 1);
            urlRow.Children.Add(testBtn);

            rows.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#1D222D")),
                BorderBrush = new SolidColorBrush(Color.Parse("#303644")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 10),
                Child = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = provider.DisplayName, FontWeight = FontWeight.SemiBold, FontSize = 13, Foreground = new SolidColorBrush(Color.Parse("#D5A65A")) },
                        keyRow,
                        urlRow,
                        statusText
                    }
                }
            });

            bindings.Add((provider, keyBox, urlBox, statusText));
        }

        var saveBtn = new Button
        {
            Content = "Save & Close",
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 6),
            Background = new SolidColorBrush(Color.Parse("#D5A65A")),
            Foreground = new SolidColorBrush(Color.Parse("#14161C")),
            FontWeight = FontWeight.SemiBold
        };
        saveBtn.Click += (_, _) =>
        {
            foreach (var (entry, keyBox, urlBox, _) in bindings)
            {
                entry.ApiKey = keyBox.Text?.Trim() ?? string.Empty;
                entry.EndpointUrl = string.IsNullOrWhiteSpace(urlBox.Text) ? entry.DefaultEndpoint : urlBox.Text.Trim();
            }
            _store.Save();
            Close();
        };

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(14, 8)
        };
        footer.Children.Add(saveBtn);

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        root.Children.Add(new ScrollViewer { Content = rows });
        Grid.SetRow(footer, 1);
        root.Children.Add(footer);
        Content = root;
    }

    private static async Task<(bool Ok, string Message, List<string> Models)> TestAndQueryModelsAsync(ProviderConfigEntry provider)
    {
        var baseUrl = (string.IsNullOrWhiteSpace(provider.EndpointUrl) ? provider.DefaultEndpoint : provider.EndpointUrl).TrimEnd('/');
        try
        {
            if (provider.Kind == ByokProviderKind.Gemini)
            {
                var url = $"{baseUrl}/models?key={Uri.EscapeDataString(provider.ApiKey)}";
                using var res = await Http.GetAsync(url);
                var body = await res.Content.ReadAsStringAsync();
                if (!res.IsSuccessStatusCode)
                    return (false, $"HTTP {(int)res.StatusCode}: {res.ReasonPhrase}", []);
                using var doc = JsonDocument.Parse(body);
                var models = doc.RootElement.TryGetProperty("models", out var arr)
                    ? arr.EnumerateArray()
                        .Select(m => m.TryGetProperty("name", out var n) ? n.GetString()?.Replace("models/", "", StringComparison.Ordinal) : null)
                        .Where(n => !string.IsNullOrWhiteSpace(n))
                        .Cast<string>()
                        .Take(25)
                        .ToList()
                    : [];
                return (true, "Connected to Gemini", models);
            }

            if (provider.Kind == ByokProviderKind.Anthropic)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/v1/models");
                req.Headers.Add("x-api-key", provider.ApiKey);
                req.Headers.Add("anthropic-version", "2023-06-01");
                using var res = await Http.SendAsync(req);
                var body = await res.Content.ReadAsStringAsync();
                if (!res.IsSuccessStatusCode)
                    return (false, $"HTTP {(int)res.StatusCode}: {res.ReasonPhrase}", []);
                using var doc = JsonDocument.Parse(body);
                var models = doc.RootElement.TryGetProperty("data", out var arr)
                    ? arr.EnumerateArray()
                        .Select(m => m.TryGetProperty("id", out var id) ? id.GetString() : null)
                        .Where(n => !string.IsNullOrWhiteSpace(n))
                        .Cast<string>()
                        .Take(25)
                        .ToList()
                    : [];
                return (true, "Connected to Anthropic", models);
            }

            // OpenAI, OpenAI-Compatible, OpenRouter, DeepSeek, Ollama
            using var openReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/models");
            if (!string.IsNullOrWhiteSpace(provider.ApiKey))
                openReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.ApiKey);
            using var openRes = await Http.SendAsync(openReq);
            var openBody = await openRes.Content.ReadAsStringAsync();
            if (!openRes.IsSuccessStatusCode)
                return (false, $"HTTP {(int)openRes.StatusCode}: {openRes.ReasonPhrase}", []);

            using var openDoc = JsonDocument.Parse(openBody);
            var list = new List<string>();
            if (openDoc.RootElement.TryGetProperty("data", out var dataArr))
            {
                foreach (var m in dataArr.EnumerateArray())
                {
                    if (m.TryGetProperty("id", out var id) && id.GetString() is { } s)
                        list.Add(s);
                }
            }
            return (true, $"Connected to {provider.DisplayName}", list.Take(30).ToList());
        }
        catch (Exception ex)
        {
            return (false, $"Connection error: {ex.Message}", []);
        }
    }
}
