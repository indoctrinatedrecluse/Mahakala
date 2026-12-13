using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mahakala.Core;

namespace Mahakala.App.Views;

public sealed class NotificationToastOverlay : UserControl
{
    private const int MaxVisibleToasts = 3;
    private readonly StackPanel _stack = new()
    {
        Spacing = 8,
        Width = 360,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom
    };
    private readonly List<Guid> _visibleIds = [];

    public NotificationToastOverlay(NotificationService service)
    {
        IsHitTestVisible = true;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(0, 0, 14, 10);
        Content = _stack;

        service.NotificationAdded += (_, item) => Dispatcher.UIThread.Post(() => AddToast(item));
    }

    private void AddToast(IdeNotification item)
    {
        while (_stack.Children.Count >= MaxVisibleToasts)
        {
            _stack.Children.RemoveAt(0);
            if (_visibleIds.Count > 0) _visibleIds.RemoveAt(0);
        }

        var (accentHex, iconText) = item.Severity switch
        {
            NotificationSeverity.Success => ("#4EC9B0", "✓"),
            NotificationSeverity.Warning => ("#D5A65A", "⚠"),
            NotificationSeverity.Error => ("#E06C75", "✕"),
            _ => ("#61AFEF", "ℹ")
        };

        var card = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#EE1B1F27")),
            BorderBrush = new SolidColorBrush(Color.Parse(accentHex)),
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10),
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 14, OffsetY = 4, Color = Color.Parse("#80000000") })
        };

        var closeBtn = new Button
        {
            Content = "×",
            FontSize = 13,
            Padding = new Thickness(5, 0),
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.Parse("#8F96A3")),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Top
        };
        closeBtn.Click += (_, _) => RemoveToast(card, item.Id);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        header.Children.Add(new TextBlock
        {
            Text = iconText,
            Foreground = new SolidColorBrush(Color.Parse(accentHex)),
            FontWeight = FontWeight.Bold,
            FontSize = 13,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        var titleBlock = new TextBlock
        {
            Text = item.Title,
            FontWeight = FontWeight.SemiBold,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#ECE9E2")),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(titleBlock, 1);
        header.Children.Add(titleBlock);
        Grid.SetColumn(closeBtn, 2);
        header.Children.Add(closeBtn);

        var body = new StackPanel { Spacing = 5 };
        body.Children.Add(header);
        body.Children.Add(new TextBlock
        {
            Text = item.Message,
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.Parse("#BFC5D0")),
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3
        });

        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        footer.Children.Add(new TextBlock
        {
            Text = $"{item.Source} · {item.Timestamp:HH:mm:ss}",
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.Parse("#7B8290")),
            VerticalAlignment = VerticalAlignment.Center
        });

        if (!string.IsNullOrWhiteSpace(item.ActionLabel) && item.Action is not null)
        {
            var actionBtn = new Button
            {
                Content = item.ActionLabel,
                FontSize = 11,
                Padding = new Thickness(8, 3),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.Parse("#2B313D")),
                Foreground = new SolidColorBrush(Color.Parse("#D5A65A"))
            };
            Grid.SetColumn(actionBtn, 1);
            actionBtn.Click += (_, _) =>
            {
                try { item.Action(); } catch { }
                RemoveToast(card, item.Id);
            };
            footer.Children.Add(actionBtn);
        }
        body.Children.Add(footer);
        card.Child = body;

        _visibleIds.Add(item.Id);
        _stack.Children.Add(card);

        if (item.Severity != NotificationSeverity.Error)
        {
            var delay = item.Severity == NotificationSeverity.Warning ? TimeSpan.FromSeconds(8) : TimeSpan.FromSeconds(5);
            DispatcherTimer.RunOnce(() => RemoveToast(card, item.Id), delay);
        }
    }

    private void RemoveToast(Border card, Guid id)
    {
        _stack.Children.Remove(card);
        _visibleIds.Remove(id);
    }
}

public sealed class NotificationCenterWindow : Window
{
    private readonly NotificationService _service;
    private readonly StackPanel _list = new() { Spacing = 8 };
    private NotificationSeverity? _filter;

    public NotificationCenterWindow(NotificationService service)
    {
        _service = service;
        Title = "Mahakala — Notifications";
        Width = 620;
        Height = 480;
        MinWidth = 460;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#151820"));

        var filterCombo = new ComboBox
        {
            ItemsSource = new[] { "All", "Errors", "Warnings", "Success", "Info" },
            SelectedIndex = 0,
            FontSize = 12,
            Width = 130
        };
        filterCombo.SelectionChanged += (_, _) =>
        {
            _filter = filterCombo.SelectedIndex switch
            {
                1 => NotificationSeverity.Error,
                2 => NotificationSeverity.Warning,
                3 => NotificationSeverity.Success,
                4 => NotificationSeverity.Info,
                _ => null
            };
            Render();
        };

        var markReadBtn = new Button { Content = "Mark All Read", FontSize = 11.5, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(8) };
        markReadBtn.Click += (_, _) => { _service.MarkAllRead(); Render(); };

        var clearBtn = new Button { Content = "Clear All", FontSize = 11.5, Padding = new Thickness(10, 5), CornerRadius = new CornerRadius(8) };
        clearBtn.Click += (_, _) => { _service.ClearHistory(); Render(); };

        var topBar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 8 };
        topBar.Children.Add(filterCombo);
        var markWrap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { markReadBtn, clearBtn } };
        Grid.SetColumn(markWrap, 2);
        topBar.Children.Add(markWrap);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 10, Margin = new Thickness(14) };
        root.Children.Add(topBar);
        var scroll = new ScrollViewer { Content = _list };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        Content = root;

        _service.MarkAllRead();
        _service.HistoryChanged += (_, _) => Dispatcher.UIThread.Post(Render);
        Render();
    }

    private void Render()
    {
        _list.Children.Clear();
        var items = _service.History.Where(n => _filter is null || n.Severity == _filter).ToList();
        if (items.Count == 0)
        {
            _list.Children.Add(new TextBlock
            {
                Text = "No notifications to display.",
                Foreground = new SolidColorBrush(Color.Parse("#8F96A3")),
                FontSize = 12,
                Margin = new Thickness(4, 12)
            });
            return;
        }

        foreach (var n in items)
        {
            var accent = n.Severity switch
            {
                NotificationSeverity.Success => "#4EC9B0",
                NotificationSeverity.Warning => "#D5A65A",
                NotificationSeverity.Error => "#E06C75",
                _ => "#61AFEF"
            };

            var row = new StackPanel { Spacing = 4 };
            var hdr = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            hdr.Children.Add(new TextBlock
            {
                Text = $"[{n.Severity}] {n.Title}",
                FontWeight = FontWeight.SemiBold,
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.Parse(accent))
            });
            var ts = new TextBlock
            {
                Text = $"{n.Source} · {n.Timestamp:HH:mm:ss}",
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.Parse("#8F96A3"))
            };
            Grid.SetColumn(ts, 1);
            hdr.Children.Add(ts);
            row.Children.Add(hdr);
            row.Children.Add(new TextBlock
            {
                Text = n.Message,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#D8D6D0")),
                TextWrapping = TextWrapping.Wrap
            });

            if (!string.IsNullOrWhiteSpace(n.ActionLabel) && n.Action is not null)
            {
                var btn = new Button
                {
                    Content = n.ActionLabel,
                    FontSize = 11,
                    Padding = new Thickness(10, 4),
                    CornerRadius = new CornerRadius(6),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                btn.Click += (_, _) => { try { n.Action(); } catch { } };
                row.Children.Add(btn);
            }

            _list.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#1F232C")),
                BorderBrush = new SolidColorBrush(Color.Parse("#2E3440")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                Child = row
            });
        }
    }
}
