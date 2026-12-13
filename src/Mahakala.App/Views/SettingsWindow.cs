using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Core;

namespace Mahakala.App.Views;

public sealed class SettingsWindow : Window
{
    public SettingsWindow(SettingsService settingsService)
    {
        Title = "Mahakala — Preferences & Settings";
        Width = 520;
        Height = 460;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#151820"));

        var cur = settingsService.Current;
        var fontSizeBox = new NumericUpDown { Minimum = 10, Maximum = 28, Value = (decimal)cur.EditorFontSize, Increment = 1 };
        var tabSizeBox = new NumericUpDown { Minimum = 2, Maximum = 8, Value = cur.TabSize, Increment = 2 };
        var wordWrapCheck = new CheckBox { Content = "Enable Word Wrap in Editor", IsChecked = cur.WordWrap };
        var autoSaveCheck = new CheckBox { Content = "Auto-save dirty files when window loses focus", IsChecked = cur.AutoSaveOnFocusLoss };
        var autoSaveAiCheck = new CheckBox { Content = "Auto-save AI (BYOK / Antigravity) edits without dirty prompts", IsChecked = cur.AutoSaveAiEdits };
        var restoreSessionCheck = new CheckBox { Content = "Restore last workspace and open tabs on startup", IsChecked = cur.RestoreSessionOnStartup };
        var whitespaceCheck = new CheckBox { Content = "Show Whitespace (Spaces & Tabs)", IsChecked = cur.ShowWhitespace };
        var rulerCheck = new CheckBox { Content = "Show 120-Column Vertical Ruler", IsChecked = cur.ShowColumnRuler };

        var bgCombo = new ComboBox
        {
            ItemsSource = new[] { "Video", "StillImage", "Solid" },
            SelectedItem = cur.BackgroundMode
        };
        var dimSlider = new Slider { Minimum = 0.25, Maximum = 0.95, Value = cur.BackgroundDimOpacity };
        var themeCombo = new ComboBox
        {
            ItemsSource = new[] { "DarkPlus", "Monokai", "SolarizedDark", "Dark", "LightPlus" },
            SelectedItem = cur.EditorTheme
        };

        var saveBtn = new Button
        {
            Content = "Save & Apply",
            Padding = new Thickness(14, 6),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.Parse("#D5A65A")),
            Foreground = new SolidColorBrush(Color.Parse("#14161C")),
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        saveBtn.Click += (_, _) =>
        {
            settingsService.Update(new IdeSettings
            {
                EditorFontSize = (double)(fontSizeBox.Value ?? 14),
                TabSize = (int)(tabSizeBox.Value ?? 4),
                WordWrap = wordWrapCheck.IsChecked == true,
                AutoSaveOnFocusLoss = autoSaveCheck.IsChecked == true,
                AutoSaveAiEdits = autoSaveAiCheck.IsChecked == true,
                RestoreSessionOnStartup = restoreSessionCheck.IsChecked == true,
                ShowWhitespace = whitespaceCheck.IsChecked == true,
                ShowColumnRuler = rulerCheck.IsChecked == true,
                BackgroundMode = bgCombo.SelectedItem?.ToString() ?? "Video",
                BackgroundDimOpacity = dimSlider.Value,
                EditorTheme = themeCombo.SelectedItem?.ToString() ?? "DarkPlus",
                DefaultTerminalProfile = cur.DefaultTerminalProfile,
                LastWorkspace = cur.LastWorkspace,
                LastOpenFiles = cur.LastOpenFiles,
                RecentFiles = cur.RecentFiles,
                RecentWorkspaces = cur.RecentWorkspaces
            });
            Close();
        };

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(18),
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "IDE Preferences", FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#D5A65A")) },
                    new TextBlock { Text = "Editor Font Size", FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) },
                    fontSizeBox,
                    new TextBlock { Text = "Tab Size (Spaces)", FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) },
                    tabSizeBox,
                    wordWrapCheck,
                    autoSaveCheck,
                    autoSaveAiCheck,
                    restoreSessionCheck,
                    whitespaceCheck,
                    rulerCheck,
                    new TextBlock { Text = "Editor Theme", FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) },
                    themeCombo,
                    new TextBlock { Text = "Background Mode", FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) },
                    bgCombo,
                    new TextBlock { Text = "Background Dimming Opacity", FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) },
                    dimSlider,
                    saveBtn
                }
            }
        };
    }
}
