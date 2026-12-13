using System;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LibVLCSharp.Avalonia;
using LibVLCSharp.Shared;
using Mahakala.Core;
using LogLevel = Mahakala.Core.LogLevel;

namespace Mahakala.App.Views;

public enum BackgroundMode
{
    Video,
    StillImage,
    Solid
}

/// <summary>
/// Manages the cinematic background layer: hardware-accelerated LibVLC looping video
/// in a synchronized borderless backdrop window behind MainWindow, with seamless
/// still-image and solid-obsidian fallbacks.
/// </summary>
public sealed class BackgroundController : IDisposable
{
    private readonly Window _owner;
    private readonly Image _stillImageControl;
    private readonly Border _scrimBorder;
    private readonly IAppLogger _logger;

    private readonly string _videoPath;
    private readonly string _imagePath;

    private LibVLC? _libVlc;
    private MediaPlayer? _mediaPlayer;
    private Media? _media;
    private BackdropVideoWindow? _videoWindow;
    private Bitmap? _stillBitmap;
    private BackgroundMode _mode = BackgroundMode.Video;
    private double _dimOpacity = 0.58;
    private bool _disposed;

    public BackgroundController(Window owner, Image stillImageControl, Border scrimBorder, IAppLogger logger)
    {
        _owner = owner;
        _stillImageControl = stillImageControl;
        _scrimBorder = scrimBorder;
        _logger = logger;

        var bgDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Backgrounds");
        _videoPath = Path.Combine(bgDir, "mahakala-bg.mp4");
        _imagePath = Path.Combine(bgDir, "mahakala-bg.png");

        LoadStillImage();
        ApplyDimOpacity(_dimOpacity);

        _owner.Opened += (_, _) => ApplyMode(_mode);
        _owner.PositionChanged += (_, _) => SyncVideoWindowBounds();
        _owner.SizeChanged += (_, _) => SyncVideoWindowBounds();
        _owner.PropertyChanged += (_, args) =>
        {
            if (args.Property == Window.WindowStateProperty)
                SyncVideoWindowVisibility();
        };
    }

    public BackgroundMode CurrentMode => _mode;
    public double DimOpacity => _dimOpacity;

    public void ApplyMode(BackgroundMode mode)
    {
        if (_disposed)
            return;

        _mode = mode;

        if (mode == BackgroundMode.Solid)
        {
            StopVideo();
            _stillImageControl.IsVisible = false;
            _scrimBorder.Background = new SolidColorBrush(Color.Parse("#111318"));
            return;
        }

        if (mode == BackgroundMode.StillImage)
        {
            StopVideo();
            ShowStillImage();
            return;
        }

        // Video mode: try LibVLC hardware playback, fall back to still image if unavailable.
        if (File.Exists(_videoPath) && TryStartVideo())
        {
            _stillImageControl.IsVisible = false;
            ApplyDimOpacity(_dimOpacity);
        }
        else
        {
            _logger.Log(LogLevel.Warning, "Background", "Video playback unavailable; falling back to still image.");
            _mode = BackgroundMode.StillImage;
            ShowStillImage();
        }
    }

    public void ApplyDimOpacity(double opacity)
    {
        _dimOpacity = Math.Clamp(opacity, 0.25, 0.95);
        if (_mode == BackgroundMode.Solid)
            return;

        var alpha = (byte)Math.Round(_dimOpacity * 255);
        _scrimBorder.Background = new SolidColorBrush(Color.FromArgb(alpha, 14, 16, 22));
    }

    private void LoadStillImage()
    {
        try
        {
            if (File.Exists(_imagePath))
            {
                _stillBitmap = new Bitmap(_imagePath);
                _stillImageControl.Source = _stillBitmap;
            }
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Warning, "Background", $"Could not load still background '{_imagePath}': {ex.Message}");
        }
    }

    private void ShowStillImage()
    {
        _stillImageControl.IsVisible = _stillBitmap is not null;
        ApplyDimOpacity(_dimOpacity);
    }

    private bool TryStartVideo()
    {
        try
        {
            if (_libVlc is null)
            {
                LibVLCSharp.Shared.Core.Initialize();
                _libVlc = new LibVLC(
                    "--no-audio",
                    "--no-osd",
                    "--no-spu",
                    "--quiet",
                    "--input-repeat=65535");
                _mediaPlayer = new MediaPlayer(_libVlc)
                {
                    Mute = true
                };
                _mediaPlayer.EndReached += (_, _) =>
                {
                    if (_disposed || _mode != BackgroundMode.Video || _mediaPlayer is null || _media is null)
                        return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        try
                        {
                            _mediaPlayer?.Play(_media);
                        }
                        catch { }
                    });
                };
            }

            if (_videoWindow is null)
            {
                _videoWindow = new BackdropVideoWindow(_mediaPlayer!);
                _videoWindow.Show();
                SyncVideoWindowBounds();
            }
            else
            {
                _videoWindow.Show();
                SyncVideoWindowBounds();
            }

            _media ??= new Media(_libVlc, _videoPath, FromType.FromPath);
            _mediaPlayer!.Play(_media);
            _logger.Log(LogLevel.Info, "Background", $"Playing looping background video: {_videoPath}");
            return true;
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, "Background", $"LibVLC initialization failed: {ex.Message}");
            StopVideo();
            return false;
        }
    }

    private void StopVideo()
    {
        try
        {
            _mediaPlayer?.Stop();
            _videoWindow?.Hide();
        }
        catch { }
    }

    private void SyncVideoWindowVisibility()
    {
        if (_videoWindow is null || _mode != BackgroundMode.Video)
            return;

        if (_owner.WindowState == WindowState.Minimized)
        {
            try { _mediaPlayer?.SetPause(true); } catch { }
            _videoWindow.Hide();
            return;
        }

        _stillImageControl.IsVisible = false;
        _videoWindow.Show();
        try { _mediaPlayer?.SetPause(false); } catch { }
        SyncVideoWindowBounds();

        // Re-sync after Windows finishes restoring/maximizing the owner window bounds and DWM z-order
        Dispatcher.UIThread.Post(SyncVideoWindowBounds, DispatcherPriority.Render);
        DispatcherTimer.RunOnce(SyncVideoWindowBounds, TimeSpan.FromMilliseconds(160));
    }

    private void SyncVideoWindowBounds()
    {
        if (_videoWindow is null || !_videoWindow.IsVisible || _owner.WindowState == WindowState.Minimized)
            return;

        if (_owner.ClientSize.Width < 100 || _owner.ClientSize.Height < 100)
            return;

        var pos = _owner.Position;
        var width = _owner.ClientSize.Width;
        var height = _owner.ClientSize.Height;

        _videoWindow.Position = pos;
        _videoWindow.Width = width;
        _videoWindow.Height = height;

        if (OperatingSystem.IsWindows())
            KeepBehindOwnerOnWindows();
    }

    private void KeepBehindOwnerOnWindows()
    {
        var ownerHandle = _owner.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        var videoHandle = _videoWindow?.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (ownerHandle == IntPtr.Zero || videoHandle == IntPtr.Zero)
            return;

        const uint swpNoMove = 0x0002;
        const uint swpNoSize = 0x0001;
        const uint swpNoActivate = 0x0010;
        SetWindowPos(videoHandle, ownerHandle, 0, 0, 0, 0, swpNoMove | swpNoSize | swpNoActivate);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        try { _mediaPlayer?.Stop(); } catch { }
        try { _videoWindow?.Close(); } catch { }
        try { _media?.Dispose(); } catch { }
        try { _mediaPlayer?.Dispose(); } catch { }
        try { _libVlc?.Dispose(); } catch { }
        try { _stillBitmap?.Dispose(); } catch { }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    private sealed class BackdropVideoWindow : Window
    {
        public BackdropVideoWindow(MediaPlayer mediaPlayer)
        {
            WindowDecorations = WindowDecorations.None;
            ShowInTaskbar = false;
            CanResize = false;
            IsHitTestVisible = false;
            Focusable = false;
            Background = Brushes.Black;

            Content = new VideoView
            {
                MediaPlayer = mediaPlayer,
                IsHitTestVisible = false
            };

            Opened += (_, _) =>
            {
                if (OperatingSystem.IsWindows() && TryGetPlatformHandle()?.Handle is { } hwnd && hwnd != IntPtr.Zero)
                {
                    const int gwlExStyle = -20;
                    const int wsExTransparent = 0x00000020;
                    const int wsExNoActivate = 0x08000000;
                    const int wsExToolWindow = 0x00000080;
                    var exStyle = GetWindowLongPtr(hwnd, gwlExStyle).ToInt64();
                    SetWindowLongPtr(hwnd, gwlExStyle, new IntPtr(exStyle | wsExTransparent | wsExNoActivate | wsExToolWindow));
                }
            };
        }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
    }
}
