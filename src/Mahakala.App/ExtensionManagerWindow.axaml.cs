using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Mahakala.Contracts;
using Mahakala.ExtensionHost;

namespace Mahakala.App;

public partial class ExtensionManagerWindow : Window
{
    private readonly ExtensionManager _manager;

    public ExtensionManagerWindow(ExtensionManager manager)
    {
        _manager = manager;
        InitializeComponent();
        ExtensionRootText.Text = $"Extensions are loaded from: {_manager.Snapshot.Extensions.FirstOrDefault()?.Directory ?? "<application>/extensions"}";
        RenderExtensions();
    }

    private async void Refresh_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        await _manager.RefreshAsync();
        RenderExtensions();
    }

    private void RenderExtensions()
    {
        ExtensionRows.Children.Clear();
        if (_manager.Snapshot.Extensions.Count == 0)
        {
            ExtensionRows.Children.Add(new TextBlock
            {
                Text = "No extensions were discovered. Add an extension folder containing extension.json and its assembly, then rescan.",
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        foreach (var extension in _manager.Snapshot.Extensions)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Avalonia.Thickness(12) };
            var details = new StackPanel { Spacing = 5 };
            details.Children.Add(new TextBlock
            {
                Text = $"{extension.Name}  ·  {extension.Version}",
                FontWeight = FontWeight.SemiBold
            });
            details.Children.Add(new TextBlock
            {
                Text = $"{extension.State}: {extension.Message}",
                TextWrapping = TextWrapping.Wrap,
                Foreground = extension.State switch
                {
                    ExtensionState.Active => Brushes.LightGreen,
                    ExtensionState.Failed or ExtensionState.Conflict => Brushes.OrangeRed,
                    _ => Brushes.LightGray
                }
            });
            details.Children.Add(new TextBlock { Text = extension.Id, FontSize = 11, Foreground = Brushes.Gray });
            row.Children.Add(details);

            if (extension.State is ExtensionState.Active or ExtensionState.Disabled)
            {
                var button = new Button
                {
                    Content = extension.State == ExtensionState.Disabled ? "Enable" : "Disable",
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    Margin = new Avalonia.Thickness(12, 0, 0, 0)
                };
                Grid.SetColumn(button, 1);
                button.Click += async (_, _) =>
                {
                    await _manager.SetEnabledAsync(extension.Id, extension.State == ExtensionState.Disabled);
                    RenderExtensions();
                };
                row.Children.Add(button);
            }

            ExtensionRows.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#20242C")),
                CornerRadius = new Avalonia.CornerRadius(6),
                Child = row
            });
        }

        if (_manager.Snapshot.Conflicts.Count > 0)
        {
            ExtensionRows.Children.Add(new TextBlock
            {
                Text = "CONFLICT & OVERRIDE REPORTS",
                FontSize = 11,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brushes.Orange,
                Margin = new Avalonia.Thickness(0, 10, 0, 2)
            });

            foreach (var report in _manager.Snapshot.Conflicts)
            {
                ExtensionRows.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.Parse("#2A1D1F")),
                    CornerRadius = new Avalonia.CornerRadius(6),
                    Padding = new Avalonia.Thickness(10),
                    Child = new TextBlock
                    {
                        Text = $"[{report.Policy}] {report.Kind} '{report.Key}': {report.Outcome}",
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = Brushes.LightCoral
                    }
                });
            }
        }
    }
}
