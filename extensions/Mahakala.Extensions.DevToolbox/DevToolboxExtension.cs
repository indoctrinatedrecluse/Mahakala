using System;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.DevToolbox;

public sealed class DevToolboxExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "DevToolbox",
            "Dev Toolbox",
            "Bottom",
            _ => new DevToolboxPanel()));
        context.Logger.Info("Crypto, JWT & Encoding Toolbox extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Crypto, JWT & Encoding Toolbox extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class DevToolboxPanel : UserControl
{
    private readonly TextBox _inputBox = new() { PlaceholderText = "Paste text, Base64, JWT token, or Unix epoch...", AcceptsReturn = true, Height = 70, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 11 };
    private readonly TextBox _outputBox = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 11, Background = new SolidColorBrush(Color.Parse("#AA0E1014")) };

    public DevToolboxPanel()
    {
        Button MakeBtn(string label, Func<string, string> transform)
        {
            var b = new Button { Content = label, FontSize = 11, Padding = new Thickness(8, 3) };
            b.Click += (_, _) =>
            {
                try { _outputBox.Text = transform(_inputBox.Text ?? string.Empty); }
                catch (Exception ex) { _outputBox.Text = $"Error: {ex.Message}"; }
            };
            return b;
        }

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(6, 4) };
        toolbar.Children.Add(MakeBtn("Base64 Encode", s => Convert.ToBase64String(Encoding.UTF8.GetBytes(s))));
        toolbar.Children.Add(MakeBtn("Base64 Decode", s => Encoding.UTF8.GetString(Convert.FromBase64String(s.Trim()))));
        toolbar.Children.Add(MakeBtn("URL Encode", Uri.EscapeDataString));
        toolbar.Children.Add(MakeBtn("URL Decode", Uri.UnescapeDataString));
        toolbar.Children.Add(MakeBtn("Hex Encode", s => Convert.ToHexString(Encoding.UTF8.GetBytes(s))));
        toolbar.Children.Add(MakeBtn("SHA-256", s => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant()));
        toolbar.Children.Add(MakeBtn("SHA-512", s => Convert.ToHexString(SHA512.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant()));
        toolbar.Children.Add(MakeBtn("Decode JWT", DecodeJwt));
        toolbar.Children.Add(MakeBtn("Epoch -> ISO", s => DateTimeOffset.FromUnixTimeSeconds(long.Parse(s.Trim())).ToString("O")));
        toolbar.Children.Add(MakeBtn("Now Epoch", _ => $"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}  ({DateTimeOffset.UtcNow:O})"));
        toolbar.Children.Add(MakeBtn("5x UUID v4", _ => string.Join("\n", Enumerable.Range(0, 5).Select(_ => Guid.NewGuid().ToString()))));

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = 6, Margin = new Thickness(6) };
        root.Children.Add(toolbar);
        Grid.SetRow(_inputBox, 1);
        root.Children.Add(_inputBox);
        Grid.SetRow(_outputBox, 2);
        root.Children.Add(_outputBox);
        Content = root;
    }

    private static string DecodeJwt(string token)
    {
        var parts = token.Trim().Split('.');
        if (parts.Length < 2) return "Invalid JWT (expected header.payload.signature).";

        static string DecodeSegment(string seg)
        {
            var padded = seg.Replace('-', '+').Replace('_', '/');
            padded = padded.PadRight(padded.Length + (4 - padded.Length % 4) % 4, '=');
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            using var doc = JsonDocument.Parse(json);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true });
        }

        return $"--- HEADER ---\n{DecodeSegment(parts[0])}\n\n--- PAYLOAD ---\n{DecodeSegment(parts[1])}";
    }
}
