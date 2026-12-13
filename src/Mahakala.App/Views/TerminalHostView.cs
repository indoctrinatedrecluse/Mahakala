using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mahakala.Core;

namespace Mahakala.App.Views;

public sealed class TerminalHostView : UserControl, IAsyncDisposable
{
    private readonly IAppLogger _logger;
    private readonly IReadOnlyList<TerminalProfile> _profiles;
    private readonly ComboBox _profileCombo;
    private readonly StackPanel _tabStrip;
    private readonly Grid _surfaceHost;
    private readonly List<TerminalTab> _tabs = [];
    private TerminalTab? _activeTab;
    private string _workingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public TerminalHostView(IAppLogger logger)
    {
        _logger = logger;
        _profiles = TerminalProfileDetector.DetectProfiles();

        _profileCombo = new ComboBox
        {
            ItemsSource = _profiles.Select(p => p.Name).ToArray(),
            SelectedIndex = _profiles.Count > 0 ? 0 : -1,
            MinWidth = 150,
            FontSize = 11
        };

        var newBtn = new Button { Content = "+ New", FontSize = 11, Padding = new Thickness(8, 3) };
        newBtn.Click += (_, _) => OpenNewTerminal();

        var clearBtn = new Button { Content = "Clear", FontSize = 11, Padding = new Thickness(8, 3) };
        clearBtn.Click += (_, _) => _activeTab?.Surface.Clear();

        var killBtn = new Button { Content = "Kill", FontSize = 11, Padding = new Thickness(8, 3) };
        killBtn.Click += async (_, _) => await CloseActiveTerminalAsync();

        _tabStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        _surfaceHost = new Grid { Background = new SolidColorBrush(Color.Parse("#0D0F14")) };

        var toolbar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"),
            ColumnSpacing = 6,
            Margin = new Thickness(6, 4)
        };
        toolbar.Children.Add(_profileCombo);
        Grid.SetColumn(newBtn, 1);
        toolbar.Children.Add(newBtn);
        Grid.SetColumn(new ScrollViewer
        {
            Content = _tabStrip,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        }, 2);
        Grid.SetColumn(clearBtn, 3);
        toolbar.Children.Add(clearBtn);
        Grid.SetColumn(killBtn, 4);
        toolbar.Children.Add(killBtn);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        root.Children.Add(toolbar);
        Grid.SetRow(_surfaceHost, 1);
        root.Children.Add(_surfaceHost);
        Content = root;
    }

    public void SetWorkingDirectory(string? directory)
    {
        if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            _workingDirectory = directory;
    }

    public void EnsureStarted()
    {
        if (_tabs.Count == 0 && _profiles.Count > 0)
            OpenNewTerminal();
    }

    public void OpenNewTerminal(string? overrideDirectory = null, string? profileId = null)
    {
        if (_profiles.Count == 0)
        {
            _logger.Log(LogLevel.Warning, "Terminal", "No shell profiles were detected on this system.");
            return;
        }

        var profile = profileId is not null
            ? _profiles.FirstOrDefault(p => p.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase)) ?? _profiles[0]
            : (_profileCombo.SelectedIndex >= 0 && _profileCombo.SelectedIndex < _profiles.Count
                ? _profiles[_profileCombo.SelectedIndex]
                : _profiles[0]);

        var cwd = !string.IsNullOrWhiteSpace(overrideDirectory) && Directory.Exists(overrideDirectory)
            ? overrideDirectory
            : _workingDirectory;

        try
        {
            var surface = new TerminalSurfaceControl();
            var session = TerminalProfileDetector.StartSession(profile, cwd, surface.Columns, surface.Rows, _logger);
            var tab = new TerminalTab(profile, session, surface);

            session.OutputReceived += (_, text) => Dispatcher.UIThread.Post(() => surface.AppendOutput(text));
            session.Exited += (_, code) => Dispatcher.UIThread.Post(() =>
                surface.AppendOutput($"\r\n[Process exited with code {code}]\r\n"));

            surface.InputTyped += async (_, text) =>
            {
                try { await session.WriteAsync(text); }
                catch (Exception ex) { _logger.Log(LogLevel.Warning, "Terminal", ex.Message); }
            };
            surface.Resized += (_, size) =>
            {
                try { session.Resize(size.Cols, size.Rows); }
                catch { }
            };

            _tabs.Add(tab);
            SwitchToTab(tab);
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, "Terminal", $"Failed to start {profile.Name}: {ex.Message}");
        }
    }

    private void SwitchToTab(TerminalTab tab)
    {
        _activeTab = tab;
        _surfaceHost.Children.Clear();
        _surfaceHost.Children.Add(tab.Surface);
        RenderTabStrip();
        tab.Surface.Focus();
    }

    private async Task CloseActiveTerminalAsync()
    {
        if (_activeTab is null)
            return;
        var toClose = _activeTab;
        var idx = _tabs.IndexOf(toClose);
        _tabs.Remove(toClose);
        await toClose.Session.DisposeAsync();

        if (_tabs.Count > 0)
            SwitchToTab(_tabs[Math.Clamp(idx - 1, 0, _tabs.Count - 1)]);
        else
        {
            _activeTab = null;
            _surfaceHost.Children.Clear();
            RenderTabStrip();
        }
    }

    private void RenderTabStrip()
    {
        _tabStrip.Children.Clear();
        foreach (var tab in _tabs)
        {
            var isActive = ReferenceEquals(tab, _activeTab);
            var btn = new Button
            {
                Content = tab.Profile.Name,
                FontSize = 11,
                Padding = new Thickness(8, 2),
                Background = new SolidColorBrush(Color.Parse(isActive ? "#252932" : "Transparent")),
                BorderBrush = new SolidColorBrush(Color.Parse(isActive ? "#D5A65A" : "#30343D")),
                BorderThickness = new Thickness(0, 0, 0, isActive ? 2 : 0)
            };
            btn.Click += (_, _) => SwitchToTab(tab);
            _tabStrip.Children.Add(btn);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var tab in _tabs)
            await tab.Session.DisposeAsync();
        _tabs.Clear();
    }

    private sealed record TerminalTab(TerminalProfile Profile, ITerminalSession Session, TerminalSurfaceControl Surface);
}

internal sealed class TerminalSurfaceControl : Control
{
    private const double FontSizePx = 13.0;
    private static readonly Color DefaultFg = Color.Parse("#D8D6D0");
    private static readonly Color DefaultBg = Color.Parse("#C00D0F14");

    private readonly Typeface _typeface = new("Consolas, Menlo, Monospace");
    private readonly AnsiTerminalBuffer _buffer = new(100, 28);
    private double _charWidth = 7.8;
    private double _lineHeight = 17.0;
    private int _scrollOffset;

    public TerminalSurfaceControl()
    {
        Focusable = true;
        ClipToBounds = true;
        MeasureCharMetrics();
    }

    public short Columns => (short)_buffer.Cols;
    public short Rows => (short)_buffer.Rows;

    public event EventHandler<string>? InputTyped;
    public event EventHandler<(short Cols, short Rows)>? Resized;

    public void AppendOutput(string text)
    {
        _buffer.Process(text);
        _scrollOffset = 0;
        InvalidateVisual();
    }

    public void Clear()
    {
        _buffer.ClearAll();
        _scrollOffset = 0;
        InvalidateVisual();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        MeasureCharMetrics();
        var cols = (short)Math.Max(20, (int)((e.NewSize.Width - 12) / _charWidth));
        var rows = (short)Math.Max(5, (int)((e.NewSize.Height - 8) / _lineHeight));
        if (cols != _buffer.Cols || rows != _buffer.Rows)
        {
            _buffer.Resize(cols, rows);
            Resized?.Invoke(this, (cols, rows));
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var delta = e.Delta.Y > 0 ? 3 : -3;
        _scrollOffset = Math.Clamp(_scrollOffset + delta, 0, _buffer.ScrollbackCount);
        InvalidateVisual();
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (!string.IsNullOrEmpty(e.Text))
        {
            InputTyped?.Invoke(this, e.Text);
            e.Handled = true;
        }
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);

        if (ctrl && e.Key == Key.V)
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                var data = await clipboard.TryGetDataAsync();
                var text = data is null ? null : await data.TryGetTextAsync();
                if (!string.IsNullOrEmpty(text))
                    InputTyped?.Invoke(this, text);
            }
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key is >= Key.A and <= Key.Z)
        {
            var ctrlChar = (char)(e.Key - Key.A + 1);
            InputTyped?.Invoke(this, ctrlChar.ToString());
            e.Handled = true;
            return;
        }

        var seq = e.Key switch
        {
            Key.Enter => "\r",
            Key.Back => "\x7f",
            Key.Tab => "\t",
            Key.Escape => "\x1b",
            Key.Up => "\x1b[A",
            Key.Down => "\x1b[B",
            Key.Right => "\x1b[C",
            Key.Left => "\x1b[D",
            Key.Home => "\x1b[H",
            Key.End => "\x1b[F",
            Key.Delete => "\x1b[3~",
            Key.PageUp => "\x1b[5~",
            Key.PageDown => "\x1b[6~",
            _ => null
        };

        if (seq is not null)
        {
            InputTyped?.Invoke(this, seq);
            e.Handled = true;
        }
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(new SolidColorBrush(DefaultBg), new Rect(Bounds.Size));

        var snapshot = _buffer.GetVisibleRows(_scrollOffset);
        var fgCache = new Dictionary<Color, SolidColorBrush>();
        var bgCache = new Dictionary<Color, SolidColorBrush>();

        SolidColorBrush GetBrush(Dictionary<Color, SolidColorBrush> cache, Color color)
        {
            if (!cache.TryGetValue(color, out var b))
                cache[color] = b = new SolidColorBrush(color);
            return b;
        }

        for (var r = 0; r < snapshot.Length; r++)
        {
            var row = snapshot[r];
            var y = 4 + r * _lineHeight;
            var runStart = 0;

            while (runStart < row.Length)
            {
                var cell = row[runStart];
                var runEnd = runStart + 1;
                while (runEnd < row.Length && row[runEnd].Fg == cell.Fg && row[runEnd].Bg == cell.Bg)
                    runEnd++;

                if (cell.Bg != DefaultBg)
                {
                    context.FillRectangle(
                        GetBrush(bgCache, cell.Bg),
                        new Rect(6 + runStart * _charWidth, y, (runEnd - runStart) * _charWidth, _lineHeight));
                }

                var sb = new StringBuilder(runEnd - runStart);
                var hasNonSpace = false;
                for (var c = runStart; c < runEnd; c++)
                {
                    var ch = row[c].Char == '\0' ? ' ' : row[c].Char;
                    if (ch != ' ')
                        hasNonSpace = true;
                    sb.Append(ch);
                }

                if (hasNonSpace)
                {
                    var ft = new FormattedText(sb.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        _typeface, FontSizePx, GetBrush(fgCache, cell.Fg));
                    context.DrawText(ft, new Point(6 + runStart * _charWidth, y));
                }

                runStart = runEnd;
            }
        }

        if (_scrollOffset == 0 && IsFocused)
        {
            var cx = 6 + _buffer.CursorCol * _charWidth;
            var cy = 4 + _buffer.CursorRow * _lineHeight;
            context.FillRectangle(new SolidColorBrush(Color.FromArgb(160, 213, 166, 90)),
                new Rect(cx, cy, _charWidth, _lineHeight));
        }
    }

    private void MeasureCharMetrics()
    {
        var ft = new FormattedText("M", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            _typeface, FontSizePx, Brushes.White);
        _charWidth = Math.Max(6.0, ft.Width);
        _lineHeight = Math.Max(14.0, ft.Height + 2.0);
    }
}

internal sealed class AnsiTerminalBuffer
{
    private const int MaxScrollback = 1000;
    private static readonly Color DefaultFg = Color.Parse("#D8D6D0");
    private static readonly Color DefaultBg = Color.Parse("#C00D0F14");
    private static readonly Color[] StandardPalette =
    [
        Color.Parse("#1E222A"), Color.Parse("#E06C75"), Color.Parse("#98C379"), Color.Parse("#E5C07B"),
        Color.Parse("#61AFEF"), Color.Parse("#C678DD"), Color.Parse("#56B6C2"), Color.Parse("#ABB2BF"),
        Color.Parse("#5C6370"), Color.Parse("#F14C4C"), Color.Parse("#73C991"), Color.Parse("#CCA700"),
        Color.Parse("#3794FF"), Color.Parse("#D670D6"), Color.Parse("#29B8DB"), Color.Parse("#FFFFFF")
    ];

    private readonly List<TerminalCell[]> _scrollback = [];
    private TerminalCell[][] _screen;
    private ParserState _state = ParserState.Normal;
    private readonly StringBuilder _escapeBuffer = new();
    private Color _currentFg = DefaultFg;
    private Color _currentBg = DefaultBg;

    public AnsiTerminalBuffer(int cols, int rows)
    {
        Cols = cols;
        Rows = rows;
        _screen = CreateEmptyScreen(cols, rows);
    }

    public int Cols { get; private set; }
    public int Rows { get; private set; }
    public int CursorRow { get; private set; }
    public int CursorCol { get; private set; }
    public int ScrollbackCount => _scrollback.Count;

    public void Resize(int cols, int rows)
    {
        var next = CreateEmptyScreen(cols, rows);
        var copyRows = Math.Min(Rows, rows);
        var copyCols = Math.Min(Cols, cols);
        for (var r = 0; r < copyRows; r++)
            Array.Copy(_screen[r], next[r], copyCols);
        _screen = next;
        Cols = cols;
        Rows = rows;
        CursorRow = Math.Clamp(CursorRow, 0, Rows - 1);
        CursorCol = Math.Clamp(CursorCol, 0, Cols - 1);
    }

    public void ClearAll()
    {
        _scrollback.Clear();
        _screen = CreateEmptyScreen(Cols, Rows);
        CursorRow = 0;
        CursorCol = 0;
    }

    public TerminalCell[][] GetVisibleRows(int scrollOffset)
    {
        if (scrollOffset <= 0 || _scrollback.Count == 0)
            return _screen;

        var result = new TerminalCell[Rows][];
        var total = _scrollback.Count + Rows;
        var start = Math.Max(0, total - Rows - scrollOffset);
        for (var r = 0; r < Rows; r++)
        {
            var idx = start + r;
            var source = idx < _scrollback.Count ? _scrollback[idx] : _screen[idx - _scrollback.Count];
            var line = CreateEmptyRow(Cols);
            Array.Copy(source, line, Math.Min(source.Length, Cols));
            result[r] = line;
        }
        return result;
    }

    public void Process(string text)
    {
        foreach (var ch in text)
        {
            switch (_state)
            {
                case ParserState.Normal:
                    ProcessNormalChar(ch);
                    break;
                case ParserState.Escape:
                    if (ch == '[')
                    {
                        _state = ParserState.Csi;
                        _escapeBuffer.Clear();
                    }
                    else if (ch == ']')
                    {
                        _state = ParserState.Osc;
                        _escapeBuffer.Clear();
                    }
                    else
                    {
                        _state = ParserState.Normal;
                    }
                    break;
                case ParserState.Csi:
                    if (ch is >= (char)0x40 and <= (char)0x7E)
                    {
                        ExecuteCsi(_escapeBuffer.ToString(), ch);
                        _state = ParserState.Normal;
                    }
                    else
                    {
                        _escapeBuffer.Append(ch);
                    }
                    break;
                case ParserState.Osc:
                    if (ch == '\x07')
                        _state = ParserState.Normal;
                    else if (ch == '\x1b')
                        _state = ParserState.OscEsc;
                    break;
                case ParserState.OscEsc:
                    _state = ch == '\\' ? ParserState.Normal : ParserState.Osc;
                    break;
            }
        }
    }

    private void ProcessNormalChar(char ch)
    {
        switch (ch)
        {
            case '\x1b':
                _state = ParserState.Escape;
                break;
            case '\r':
                CursorCol = 0;
                break;
            case '\n':
                LineFeed();
                break;
            case '\b':
                if (CursorCol > 0) CursorCol--;
                break;
            case '\t':
                CursorCol = Math.Min(Cols - 1, ((CursorCol / 4) + 1) * 4);
                break;
            case '\x07':
                break;
            default:
                if (ch >= ' ')
                {
                    if (CursorCol >= Cols)
                    {
                        CursorCol = 0;
                        LineFeed();
                    }
                    _screen[CursorRow][CursorCol] = new TerminalCell(ch, _currentFg, _currentBg);
                    CursorCol++;
                }
                break;
        }
    }

    private void LineFeed()
    {
        if (CursorRow < Rows - 1)
        {
            CursorRow++;
            return;
        }
        _scrollback.Add(_screen[0]);
        if (_scrollback.Count > MaxScrollback)
            _scrollback.RemoveAt(0);
        for (var r = 1; r < Rows; r++)
            _screen[r - 1] = _screen[r];
        _screen[Rows - 1] = CreateEmptyRow(Cols);
    }

    private void ExecuteCsi(string paramText, char command)
    {
        var clean = paramText.TrimStart('?', '>', '!');
        var parts = clean.Length == 0
            ? []
            : clean.Split(';').Select(s => int.TryParse(s, out var v) ? v : 0).ToArray();
        int P(int i, int def = 0) => i < parts.Length && parts[i] > 0 ? parts[i] : def;

        switch (command)
        {
            case 'm':
                ApplySgr(parts);
                break;
            case 'A':
                CursorRow = Math.Max(0, CursorRow - P(0, 1));
                break;
            case 'B':
                CursorRow = Math.Min(Rows - 1, CursorRow + P(0, 1));
                break;
            case 'C':
                CursorCol = Math.Min(Cols - 1, CursorCol + P(0, 1));
                break;
            case 'D':
                CursorCol = Math.Max(0, CursorCol - P(0, 1));
                break;
            case 'G':
                CursorCol = Math.Clamp(P(0, 1) - 1, 0, Cols - 1);
                break;
            case 'H':
            case 'f':
                CursorRow = Math.Clamp(P(0, 1) - 1, 0, Rows - 1);
                CursorCol = Math.Clamp(P(1, 1) - 1, 0, Cols - 1);
                break;
            case 'J':
                var modeJ = parts.Length > 0 ? parts[0] : 0;
                if (modeJ is 2 or 3)
                {
                    _screen = CreateEmptyScreen(Cols, Rows);
                    CursorRow = 0;
                    CursorCol = 0;
                }
                else if (modeJ == 0)
                {
                    ClearRowRange(CursorRow, CursorCol, Cols);
                    for (var r = CursorRow + 1; r < Rows; r++)
                        _screen[r] = CreateEmptyRow(Cols);
                }
                break;
            case 'K':
                var modeK = parts.Length > 0 ? parts[0] : 0;
                if (modeK == 0) ClearRowRange(CursorRow, CursorCol, Cols);
                else if (modeK == 1) ClearRowRange(CursorRow, 0, Math.Min(Cols, CursorCol + 1));
                else if (modeK == 2) _screen[CursorRow] = CreateEmptyRow(Cols);
                break;
        }
    }

    private void ApplySgr(int[] codes)
    {
        if (codes.Length == 0)
        {
            _currentFg = DefaultFg;
            _currentBg = DefaultBg;
            return;
        }

        for (var i = 0; i < codes.Length; i++)
        {
            var code = codes[i];
            switch (code)
            {
                case 0:
                    _currentFg = DefaultFg;
                    _currentBg = DefaultBg;
                    break;
                case >= 30 and <= 37:
                    _currentFg = StandardPalette[code - 30];
                    break;
                case 39:
                    _currentFg = DefaultFg;
                    break;
                case >= 40 and <= 47:
                    _currentBg = StandardPalette[code - 40];
                    break;
                case 49:
                    _currentBg = DefaultBg;
                    break;
                case >= 90 and <= 97:
                    _currentFg = StandardPalette[code - 90 + 8];
                    break;
                case >= 100 and <= 107:
                    _currentBg = StandardPalette[code - 100 + 8];
                    break;
                case 38 when i + 2 < codes.Length && codes[i + 1] == 5:
                    _currentFg = Color256(codes[i + 2]);
                    i += 2;
                    break;
                case 38 when i + 4 < codes.Length && codes[i + 1] == 2:
                    _currentFg = Color.FromRgb((byte)codes[i + 2], (byte)codes[i + 3], (byte)codes[i + 4]);
                    i += 4;
                    break;
                case 48 when i + 2 < codes.Length && codes[i + 1] == 5:
                    _currentBg = Color256(codes[i + 2]);
                    i += 2;
                    break;
                case 48 when i + 4 < codes.Length && codes[i + 1] == 2:
                    _currentBg = Color.FromRgb((byte)codes[i + 2], (byte)codes[i + 3], (byte)codes[i + 4]);
                    i += 4;
                    break;
            }
        }
    }

    private static Color Color256(int index)
    {
        if (index < 16)
            return StandardPalette[Math.Clamp(index, 0, 15)];
        if (index < 232)
        {
            var n = index - 16;
            var r = (n / 36) * 51;
            var g = ((n / 6) % 6) * 51;
            var b = (n % 6) * 51;
            return Color.FromRgb((byte)r, (byte)g, (byte)b);
        }
        var gray = (byte)Math.Clamp((index - 232) * 10 + 8, 0, 255);
        return Color.FromRgb(gray, gray, gray);
    }

    private void ClearRowRange(int row, int startCol, int endCol)
    {
        for (var c = Math.Max(0, startCol); c < Math.Min(Cols, endCol); c++)
            _screen[row][c] = new TerminalCell(' ', DefaultFg, DefaultBg);
    }

    private static TerminalCell[][] CreateEmptyScreen(int cols, int rows)
    {
        var screen = new TerminalCell[rows][];
        for (var r = 0; r < rows; r++)
            screen[r] = CreateEmptyRow(cols);
        return screen;
    }

    private static TerminalCell[] CreateEmptyRow(int cols)
    {
        var row = new TerminalCell[cols];
        for (var c = 0; c < cols; c++)
            row[c] = new TerminalCell(' ', DefaultFg, DefaultBg);
        return row;
    }

    private enum ParserState { Normal, Escape, Csi, Osc, OscEsc }
    internal readonly record struct TerminalCell(char Char, Color Fg, Color Bg);
}
