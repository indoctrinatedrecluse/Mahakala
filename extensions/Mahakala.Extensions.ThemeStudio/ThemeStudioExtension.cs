using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mahakala.Contracts;

namespace Mahakala.Extensions.ThemeStudio;

public sealed class ThemeStudioExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "ThemeStudio",
            "Theme Studio",
            "Bottom",
            host => new ThemeStudioPanel(host)));
        context.Logger.Info("Harmonic Duality Visual Studio extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Harmonic Duality Visual Studio extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class ThemeStudioPanel : UserControl
{
    private readonly EmberMandalaCanvas _canvas = new();

    public ThemeStudioPanel(IWorkspaceHostContext host)
    {
        var toggleEmbers = new CheckBox { Content = "Animate Harmonic Duality Embers", IsChecked = true, FontSize = 11 };
        toggleEmbers.IsCheckedChanged += (_, _) => _canvas.SetRunning(toggleEmbers.IsChecked == true);

        var accentPicker = new ColorPicker
        {
            Color = Color.Parse("#D5A65A"),
            IsAlphaVisible = false
        };
        accentPicker.ColorChanged += (_, e) => _canvas.SetAccentColor(e.NewColor);

        var paletteInfo = new TextBlock
        {
            Text = "Accent Color:",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#D5A65A")),
            VerticalAlignment = VerticalAlignment.Center
        };

        var top = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 6, Margin = new Thickness(8, 6) };
        top.Children.Add(toggleEmbers);
        top.Children.Add(paletteInfo);
        top.Children.Add(accentPicker);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        root.Children.Add(top);
        Grid.SetRow(_canvas, 1);
        root.Children.Add(_canvas);
        Content = root;
    }

    private sealed class EmberMandalaCanvas : Control
    {
        private readonly DispatcherTimer _timer;
        private readonly List<(double X, double Y, double Vy, double Size, bool Crimson)> _sparks = [];
        private readonly Random _rng = new();
        private double _angle;
        private Color _accent = Color.Parse("#D5A65A");

        public void SetAccentColor(Color c) { _accent = c; InvalidateVisual(); }

        public EmberMandalaCanvas()
        {
            for (var i = 0; i < 36; i++)
                _sparks.Add((_rng.NextDouble(), _rng.NextDouble(), 0.002 + _rng.NextDouble() * 0.004, 1.5 + _rng.NextDouble() * 2.5, i % 4 == 0));

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
            _timer.Tick += (_, _) =>
            {
                _angle += 0.4;
                for (var i = 0; i < _sparks.Count; i++)
                {
                    var s = _sparks[i];
                    var ny = s.Y - s.Vy;
                    if (ny < 0) ny = 1.0;
                    _sparks[i] = (s.X, ny, s.Vy, s.Size, s.Crimson);
                }
                InvalidateVisual();
            };
            _timer.Start();
        }

        public void SetRunning(bool run)
        {
            if (run) _timer.Start();
            else _timer.Stop();
        }

        public override void Render(DrawingContext context)
        {
            context.FillRectangle(new SolidColorBrush(Color.Parse("#AA0F1116")), new Rect(Bounds.Size));
            if (Bounds.Width < 20 || Bounds.Height < 20) return;

            var cx = Bounds.Width / 2;
            var cy = Bounds.Height / 2;
            var r = Math.Min(Bounds.Width, Bounds.Height) * 0.36;

            var ringPen = new Pen(new SolidColorBrush(Color.FromArgb(95, _accent.R, _accent.G, _accent.B)), 1.4);
            context.DrawEllipse(null, ringPen, new Point(cx, cy), r, r);

            for (var i = 0; i < 8; i++)
            {
                var rad = (_angle + i * 45) * Math.PI / 180.0;
                var px = cx + Math.Cos(rad) * r;
                var py = cy + Math.Sin(rad) * r;
                context.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(45, _accent.R, _accent.G, _accent.B)), 1.0), new Point(cx, cy), new Point(px, py));
            }

            foreach (var s in _sparks)
            {
                var brush = new SolidColorBrush(s.Crimson ? Color.FromArgb(180, 212, 83, 59) : Color.FromArgb(180, _accent.R, _accent.G, _accent.B));
                context.DrawEllipse(brush, null, new Point(s.X * Bounds.Width, s.Y * Bounds.Height), s.Size, s.Size);
            }
        }
    }
}
