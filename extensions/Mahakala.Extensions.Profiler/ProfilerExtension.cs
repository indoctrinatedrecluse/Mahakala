using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mahakala.Contracts;

namespace Mahakala.Extensions.Profiler;

public sealed class ProfilerExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "Profiler",
            "Live Profiler",
            "Bottom",
            _ => new ProfilerPanel()));
        context.Logger.Info("Live Performance & Memory Profiler extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Live Performance & Memory Profiler extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class ProfilerPanel : UserControl
{
    private readonly ComboBox _processCombo = new() { MinWidth = 240, FontSize = 11 };
    private readonly TextBlock _metricsText = new() { FontSize = 12, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), Foreground = new SolidColorBrush(Color.Parse("#ECE9E2")) };
    private readonly ProfilerChartCanvas _chart = new();
    private CancellationTokenSource? _cts;
    private List<ProcessItem> _processes = [];

    public ProfilerPanel()
    {
        var refreshBtn = new Button { Content = "Refresh Processes", FontSize = 11, Padding = new Thickness(8, 3) };
        refreshBtn.Click += (_, _) => LoadProcesses();

        var startBtn = new Button { Content = "▶ Sample Live", FontSize = 11, Padding = new Thickness(10, 3) };
        startBtn.Click += (_, _) => StartSampling();

        var stopBtn = new Button { Content = "■ Stop", FontSize = 11, Padding = new Thickness(8, 3) };
        stopBtn.Click += (_, _) => _cts?.Cancel();

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(6, 4) };
        toolbar.Children.Add(_processCombo);
        toolbar.Children.Add(refreshBtn);
        toolbar.Children.Add(startBtn);
        toolbar.Children.Add(stopBtn);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), Margin = new Thickness(6) };
        root.Children.Add(toolbar);
        Grid.SetRow(_metricsText, 1);
        root.Children.Add(_metricsText);
        Grid.SetRow(_chart, 2);
        root.Children.Add(_chart);
        Content = root;

        AttachedToVisualTree += (_, _) => LoadProcesses();
        DetachedFromVisualTree += (_, _) => _cts?.Cancel();
    }

    private void LoadProcesses()
    {
        var selfPid = Environment.ProcessId;
        _processes = Process.GetProcesses()
            .Where(p => p.Id == selfPid || p.ProcessName.Contains("dotnet", StringComparison.OrdinalIgnoreCase)
                                         || p.ProcessName.Contains("Mahakala", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.Id == selfPid)
            .ThenBy(p => p.ProcessName, StringComparer.OrdinalIgnoreCase)
            .Select(p => new ProcessItem(p.Id, p.ProcessName))
            .ToList();
        _processCombo.ItemsSource = _processes;
        _processCombo.SelectedIndex = 0;
    }

    private void StartSampling()
    {
        _cts?.Cancel();
        if (_processCombo.SelectedItem is not ProcessItem item) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _chart.Clear();

        _ = Task.Run(async () =>
        {
            TimeSpan? prevCpu = null;
            var prevTime = DateTime.UtcNow;

            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var proc = Process.GetProcessById(item.Pid);
                    proc.Refresh();
                    var now = DateTime.UtcNow;
                    var cpuTime = proc.TotalProcessorTime;
                    var cpuPct = 0.0;
                    if (prevCpu is not null)
                    {
                        var elapsedMs = (now - prevTime).TotalMilliseconds;
                        if (elapsedMs > 0)
                            cpuPct = ((cpuTime - prevCpu.Value).TotalMilliseconds / (elapsedMs * Environment.ProcessorCount)) * 100.0;
                    }
                    prevCpu = cpuTime;
                    prevTime = now;

                    var memMb = proc.WorkingSet64 / (1024.0 * 1024.0);
                    var threads = proc.Threads.Count;
                    var gcText = item.Pid == Environment.ProcessId
                        ? $"  |  GC Heap: {GC.GetTotalMemory(false) / (1024.0 * 1024.0):F1} MB (Gen0:{GC.CollectionCount(0)} Gen1:{GC.CollectionCount(1)} Gen2:{GC.CollectionCount(2)})"
                        : string.Empty;

                    Dispatcher.UIThread.Post(() =>
                    {
                        _metricsText.Text = $"PID {item.Pid} ({item.Name})  |  CPU: {cpuPct:F1}%  |  Working Set: {memMb:F1} MB  |  Threads: {threads}{gcText}";
                        _chart.AddSample(memMb, cpuPct);
                    });
                }
                catch (Exception ex)
                {
                    Dispatcher.UIThread.Post(() => _metricsText.Text = $"Sampling ended: {ex.Message}");
                    break;
                }
                await Task.Delay(750, token);
            }
        }, token);
    }

    private sealed record ProcessItem(int Pid, string Name)
    {
        public override string ToString() => $"{Name} (PID {Pid})";
    }

    private sealed class ProfilerChartCanvas : Control
    {
        private readonly List<(double MemMb, double CpuPct)> _samples = [];

        public void Clear() { _samples.Clear(); InvalidateVisual(); }

        public void AddSample(double memMb, double cpuPct)
        {
            _samples.Add((memMb, cpuPct));
            if (_samples.Count > 100) _samples.RemoveAt(0);
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            context.FillRectangle(new SolidColorBrush(Color.Parse("#AA0E1014")), new Rect(Bounds.Size));
            if (_samples.Count < 2 || Bounds.Width < 20 || Bounds.Height < 20) return;

            var maxMem = Math.Max(64.0, _samples.Max(s => s.MemMb) * 1.15);
            var memPen = new Pen(new SolidColorBrush(Color.Parse("#D5A65A")), 2.0);
            var cpuPen = new Pen(new SolidColorBrush(Color.Parse("#56B6C2")), 1.6);

            for (var i = 1; i < _samples.Count; i++)
            {
                var x1 = ((i - 1) / 99.0) * Bounds.Width;
                var x2 = (i / 99.0) * Bounds.Width;

                var my1 = Bounds.Height - (_samples[i - 1].MemMb / maxMem) * (Bounds.Height - 16) - 8;
                var my2 = Bounds.Height - (_samples[i].MemMb / maxMem) * (Bounds.Height - 16) - 8;
                context.DrawLine(memPen, new Point(x1, my1), new Point(x2, my2));

                var cy1 = Bounds.Height - (Math.Clamp(_samples[i - 1].CpuPct, 0, 100) / 100.0) * (Bounds.Height - 16) - 8;
                var cy2 = Bounds.Height - (Math.Clamp(_samples[i].CpuPct, 0, 100) / 100.0) * (Bounds.Height - 16) - 8;
                context.DrawLine(cpuPen, new Point(x1, cy1), new Point(x2, cy2));
            }

            var legend = new FormattedText($"Gold: Working Set (max {maxMem:F0} MB)   Cyan: CPU %",
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11,
                new SolidColorBrush(Color.Parse("#8D929E")));
            context.DrawText(legend, new Point(8, 6));
        }
    }
}
