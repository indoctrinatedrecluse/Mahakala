using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Core;

namespace Mahakala.App.Views;

public sealed class LicenseWindow : Window
{
    private readonly LicenseService _licenseService;
    private readonly string _appVersion;
    private readonly bool _isLockout;

    private readonly LicenseBadgeControl _badge = new();
    private readonly TextBlock _statusText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly TextBlock _detailsText = new() { FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _keyDisplay = new() { FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _revealBtn = new() { Content = "Reveal", FontSize = 11, Padding = new Thickness(8, 3), CornerRadius = new CornerRadius(8) };
    private readonly Button _removeBtn = new() { Content = "Remove License", FontSize = 11, Padding = new Thickness(8, 3), CornerRadius = new CornerRadius(8) };

    private readonly TextBox _keyInput = new() { PlaceholderText = "ADM-XXXX-XXXX-XXXX / DEV-XXXX-... / USER-XXXX-...", FontSize = 12, CornerRadius = new CornerRadius(8) };
    private readonly TextBox _userInput = new() { PlaceholderText = "Username assigned to license", FontSize = 12, CornerRadius = new CornerRadius(8) };
    private readonly TextBox _passInput = new() { PlaceholderText = "Password (required for USER & DEV; optional for ADM)", PasswordChar = '•', FontSize = 12, CornerRadius = new CornerRadius(8) };
    private readonly TextBlock _actionFeedback = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };

    private bool _keyRevealed;

    public LicenseWindow(LicenseService licenseService, string appVersion, bool isLockout = false)
    {
        _licenseService = licenseService;
        _appVersion = appVersion;
        _isLockout = isLockout;

        Title = isLockout ? "Mahakala — License Required" : "Mahakala — License & Agreement";
        Width = 680;
        Height = 660;
        MinWidth = 580;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#151820"));

        if (_isLockout)
        {
            Closing += (_, e) =>
            {
                if (_licenseService.Current.IsLockedOut)
                    e.Cancel = true;
            };
        }

        _revealBtn.Click += (_, _) =>
        {
            _keyRevealed = !_keyRevealed;
            _revealBtn.Content = _keyRevealed ? "Hide" : "Reveal";
            RenderCurrentState();
        };

        _removeBtn.Click += async (_, _) =>
        {
            _actionFeedback.Text = "Removing & deactivating seat...";
            var msg = await _licenseService.RemoveLicenseAsync(_passInput.Text);
            _actionFeedback.Text = msg;
            _keyRevealed = false;
            _revealBtn.Content = "Reveal";
            RenderCurrentState();
        };

        _keyInput.TextChanged += (_, _) =>
        {
            var isAdm = (_keyInput.Text ?? string.Empty).Trim().StartsWith("ADM-", StringComparison.OrdinalIgnoreCase);
            _passInput.IsEnabled = !isAdm;
            _passInput.PlaceholderText = isAdm
                ? "Password not required for ADM- licenses"
                : "Password (required for USER & DEV)";
        };

        var activateBtn = new Button
        {
            Content = "Activate License",
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 6),
            Background = new SolidColorBrush(Color.Parse("#D5A65A")),
            Foreground = new SolidColorBrush(Color.Parse("#14161C")),
            FontWeight = FontWeight.SemiBold
        };
        activateBtn.Click += async (_, _) =>
        {
            _actionFeedback.Text = "Activating via Licensor...";
            _actionFeedback.Foreground = new SolidColorBrush(Color.Parse("#E3C58F"));
            var (ok, msg) = await _licenseService.ActivateAsync(_keyInput.Text ?? "", _userInput.Text ?? "", _passInput.Text, _appVersion);
            _actionFeedback.Text = msg;
            _actionFeedback.Foreground = new SolidColorBrush(Color.Parse(ok ? "#73C991" : "#F14C4C"));
            RenderCurrentState();
        };

        var validateBtn = new Button { Content = "Validate / Heartbeat", CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 6) };
        validateBtn.Click += async (_, _) =>
        {
            var (valid, msg) = await _licenseService.ValidateHeartbeatAsync();
            _actionFeedback.Text = msg;
            _actionFeedback.Foreground = new SolidColorBrush(Color.Parse(valid ? "#73C991" : "#F14C4C"));
            RenderCurrentState();
        };

        var keyBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        keyBar.Children.Add(_keyDisplay);
        keyBar.Children.Add(_revealBtn);
        keyBar.Children.Add(_removeBtn);

        var currentCard = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#1D222D")),
            BorderBrush = new SolidColorBrush(Color.Parse("#303644")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { _badge, _statusText } },
                    _detailsText,
                    keyBar
                }
            }
        };

        var activateBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        activateBtns.Children.Add(activateBtn);
        activateBtns.Children.Add(validateBtn);

        var activateCard = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#1D222D")),
            BorderBrush = new SolidColorBrush(Color.Parse("#303644")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "Activate Paid License (ADM / DEV / USER)", FontWeight = FontWeight.SemiBold, FontSize = 13, Foreground = new SolidColorBrush(Color.Parse("#D5A65A")) },
                    _keyInput,
                    _userInput,
                    _passInput,
                    activateBtns,
                    _actionFeedback
                }
            }
        };

        var licenseBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Text = LoadLicenseAgreementText(),
            FontFamily = new FontFamily("Consolas, Menlo, Monospace"),
            FontSize = 11,
            Height = 190,
            Background = new SolidColorBrush(Color.Parse("#0F1116")),
            Foreground = new SolidColorBrush(Color.Parse("#C9CDD6"))
        };

        var mainStack = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(16),
            Children =
            {
                currentCard,
                activateCard,
                new TextBlock { Text = "SOFTWARE LICENSE AGREEMENT", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#8D929E")) },
                licenseBox
            }
        };

        Content = new ScrollViewer { Content = mainStack };
        RenderCurrentState();
    }

    private void RenderCurrentState()
    {
        var snap = _licenseService.Current;
        _badge.Update(snap);
        _statusText.Text = snap.StatusMessage;
        _statusText.Foreground = new SolidColorBrush(Color.Parse(snap.IsLockedOut ? "#F14C4C" : "#ECE9E2"));
        _detailsText.Text = $"User: {snap.Username}   ·   HWID: {snap.Hwid}   ·   Remaining: {(snap.ExpiresAt.HasValue ? $"{snap.DaysRemaining} day(s)" : "Perpetual")}";
        _keyDisplay.Text = _keyRevealed ? snap.RawKey : snap.MaskedKey;
        _removeBtn.IsVisible = snap.Tier != LicenseTier.Trial;
    }

    private static string LoadLicenseAgreementText()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "LICENSE"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "LICENSE"))
        };
        foreach (var path in candidates)
        {
            if (File.Exists(path))
                return File.ReadAllText(path);
        }
        return "Copyright (c) 2026 Abhishek Mitra (indoctrinatedrecluse). All Rights Reserved.\nContact abmitra1999@gmail.com for written permission to modify, redistribute, or sell.";
    }
}
