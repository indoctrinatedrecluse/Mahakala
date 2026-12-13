using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Win32;

namespace Mahakala.Installer;

public sealed class InstallerWindow : Window
{
    private const string AppVersion = "0.2.1";
    private static readonly string[] RomanNumerals = ["I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "XI", "XII"];

    private readonly TextBox _installDirBox;
    private readonly CheckBox _desktopShortcutCheck = new() { Content = "Create Desktop Shortcut", IsChecked = true, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#ECE9E2")) };
    private readonly CheckBox _startMenuCheck = new() { Content = "Pin to Start Menu", IsChecked = true, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#ECE9E2")) };
    private readonly CheckBox _taskbarPinCheck = new() { Content = "Pin to Taskbar", IsChecked = true, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#ECE9E2")) };
    private readonly CheckBox _launchAfterCheck = new() { Content = "Launch Mahakala after install", IsChecked = true, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#ECE9E2")) };
    private readonly ProgressBar _progressBar = new() { Minimum = 0, Maximum = 100, Height = 10 };
    private readonly TextBlock _romanText = new() { Text = "I", FontSize = 22, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse("#D5A65A")), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _statusText = new() { Text = $"Ready to install Mahakala v{AppVersion}.", FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };
    private readonly Button _installBtn;
    private readonly DispatcherTimer _romanTimer;
    private int _romanIndex;

    public InstallerWindow(bool isUpdateMode)
    {
        Title = $"Mahakala Setup v{AppVersion}";
        Width = 640;
        Height = 540;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.Parse("#0E1016"));

        try
        {
            using var iconStream = AssetLoader.Open(new Uri("avares://Mahakala.Setup/Assets/mahakala.ico"));
            Icon = new WindowIcon(iconStream);
        }
        catch { }

        var defaultDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "Mahakala");
        _installDirBox = new TextBox { Text = defaultDir, FontSize = 12, CornerRadius = new CornerRadius(8) };

        var browseBtn = new Button { Content = "Browse...", CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 5) };
        browseBtn.Click += async (_, _) =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose Install Directory" });
            if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } p)
                _installDirBox.Text = p;
        };

        _installBtn = new Button
        {
            Content = isUpdateMode ? "Update Mahakala" : "Install Mahakala",
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 8),
            Background = new SolidColorBrush(Color.Parse("#D5A65A")),
            Foreground = new SolidColorBrush(Color.Parse("#14161C")),
            FontWeight = FontWeight.SemiBold
        };
        _installBtn.Click += async (_, _) => await RunInstallAsync();

        var cancelBtn = new Button { Content = "Cancel", CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 8) };
        cancelBtn.Click += (_, _) => Close();

        _romanTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
        _romanTimer.Tick += (_, _) =>
        {
            _romanIndex = (_romanIndex + 1) % RomanNumerals.Length;
            _romanText.Text = RomanNumerals[_romanIndex];
        };

        var logo = new Image { Width = 54, Height = 54 };
        try
        {
            using var pngStream = AssetLoader.Open(new Uri("avares://Mahakala.Setup/Assets/mahakala.png"));
            logo.Source = new Bitmap(pngStream);
        }
        catch { }

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            Children =
            {
                logo,
                new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = "MAHAKALA", FontSize = 20, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse("#F1D08A")) },
                        new TextBlock { Text = $"Harmonic Duality IDE  ·  Setup v{AppVersion}", FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) }
                    }
                }
            }
        };

        var dirRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        dirRow.Children.Add(_installDirBox);
        Grid.SetColumn(browseBtn, 1);
        dirRow.Children.Add(browseBtn);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 10 };
        footer.Children.Add(cancelBtn);
        footer.Children.Add(_installBtn);

        var card = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#CC191C23")),
            BorderBrush = new SolidColorBrush(Color.Parse("#55D5A65A")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(20),
            Child = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    header,
                    new TextBlock { Text = "Install Location", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#D5A65A")) },
                    dirRow,
                    new WrapPanel
                    {
                        Orientation = Orientation.Horizontal,
                        ItemSpacing = 18,
                        LineSpacing = 8,
                        Children =
                        {
                            _desktopShortcutCheck,
                            _startMenuCheck,
                            _taskbarPinCheck,
                            _launchAfterCheck
                        }
                    },
                    _romanText,
                    _progressBar,
                    _statusText,
                    footer
                }
            }
        };

        var rootGrid = new Grid();
        try
        {
            using var bgStream = AssetLoader.Open(new Uri("avares://Mahakala.Setup/Assets/mahakala-bg.png"));
            rootGrid.Children.Add(new Image
            {
                Source = new Bitmap(bgStream),
                Stretch = Stretch.UniformToFill,
                IsHitTestVisible = false
            });
        }
        catch { }

        rootGrid.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.Parse("#9E0E1016")),
            IsHitTestVisible = false
        });
        rootGrid.Children.Add(new Grid { Margin = new Thickness(18), Children = { card } });
        Content = rootGrid;

        if (isUpdateMode)
            Opened += async (_, _) => await RunInstallAsync();
    }

    private async Task RunInstallAsync()
    {
        var targetDir = _installDirBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            _statusText.Text = "Please choose a valid installation directory.";
            return;
        }

        _installBtn.IsEnabled = false;
        _romanTimer.Start();
        _progressBar.Value = 10;
        _statusText.Text = "Preparing installation directory...";

        try
        {
            await Task.Run(() =>
            {
                foreach (var proc in Process.GetProcessesByName("Mahakala.App"))
                {
                    try { proc.Kill(entireProcessTree: true); proc.WaitForExit(3000); } catch { }
                }

                Directory.CreateDirectory(targetDir);
                using var payloadStream = OpenPayloadStream();
                if (payloadStream is null)
                    throw new FileNotFoundException("Installer payload (mahakala-payload.zip) was not found.");

                using var archive = new ZipArchive(payloadStream, ZipArchiveMode.Read);
                var total = Math.Max(1, archive.Entries.Count);
                var count = 0;

                foreach (var entry in archive.Entries)
                {
                    count++;
                    var destPath = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));
                    if (!destPath.StartsWith(Path.GetFullPath(targetDir), StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        Directory.CreateDirectory(destPath);
                    }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                        if (File.Exists(destPath))
                            File.SetAttributes(destPath, FileAttributes.Normal);
                        entry.ExtractToFile(destPath, overwrite: true);
                    }

                    var pct = 10 + (count * 80.0 / total);
                    Dispatcher.UIThread.Post(() => _progressBar.Value = pct);
                }
            });

            var appExe = Path.Combine(targetDir, "Mahakala.App.exe");
            var icoPath = Path.Combine(targetDir, "Assets", "mahakala.ico");

            if (_desktopShortcutCheck.IsChecked == true)
            {
                var desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Mahakala.lnk");
                CreateShortcut(desktopLnk, appExe, targetDir, icoPath);
            }

            if (_startMenuCheck.IsChecked == true)
            {
                var startDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", "Mahakala");
                Directory.CreateDirectory(startDir);
                CreateShortcut(Path.Combine(startDir, "Mahakala.lnk"), appExe, targetDir, icoPath);
            }

            if (_taskbarPinCheck.IsChecked == true && OperatingSystem.IsWindows())
            {
                PinToTaskbar(appExe, targetDir, icoPath);
            }

            RegisterUninstallEntry(targetDir, appExe, icoPath);
            _progressBar.Value = 100;
            _romanText.Text = "XII";
            _statusText.Text = $"Mahakala v{AppVersion} installed successfully.";

            if (_launchAfterCheck.IsChecked == true && File.Exists(appExe))
            {
                Process.Start(new ProcessStartInfo(appExe) { WorkingDirectory = targetDir, UseShellExecute = true });
                Close();
            }
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Installation failed: {ex.Message}";
            _installBtn.IsEnabled = true;
        }
        finally
        {
            _romanTimer.Stop();
        }
    }

    private static Stream? OpenPayloadStream()
    {
        var asm = Assembly.GetExecutingAssembly();
        var resName = Array.Find(asm.GetManifestResourceNames(), n => n.EndsWith("mahakala-payload.zip", StringComparison.OrdinalIgnoreCase));
        if (resName is not null)
            return asm.GetManifestResourceStream(resName);

        var sidecar = Path.Combine(AppContext.BaseDirectory, "mahakala-payload.zip");
        return File.Exists(sidecar) ? File.OpenRead(sidecar) : null;
    }

    private static void RegisterUninstallEntry(string installDir, string appExe, string icoPath)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\Mahakala");
            key.SetValue("DisplayName", "Mahakala IDE");
            key.SetValue("DisplayVersion", AppVersion);
            key.SetValue("Publisher", "Abhishek Mitra (indoctrinatedrecluse)");
            key.SetValue("InstallLocation", installDir);
            key.SetValue("DisplayIcon", File.Exists(icoPath) ? icoPath : appExe);
        }
        catch { }
    }

    private static void CreateShortcut(string shortcutPath, string targetExe, string workingDir, string iconPath)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = targetExe;
            shortcut.WorkingDirectory = workingDir;
            shortcut.Description = "Mahakala IDE";
            if (File.Exists(iconPath))
                shortcut.IconLocation = iconPath;
            shortcut.Save();
        }
        catch { }
    }

    private static void PinToTaskbar(string targetExe, string workingDir, string iconPath)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var taskbarDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");
            Directory.CreateDirectory(taskbarDir);
            var lnkPath = Path.Combine(taskbarDir, "Mahakala.lnk");
            CreateShortcut(lnkPath, targetExe, workingDir, iconPath);

            // Also invoke Shell taskbarpin verb when supported on the host OS
            var shellAppType = Type.GetTypeFromProgID("Shell.Application");
            if (shellAppType is not null)
            {
                dynamic shellApp = Activator.CreateInstance(shellAppType)!;
                dynamic folder = shellApp.NameSpace(taskbarDir);
                dynamic item = folder?.ParseName("Mahakala.lnk");
                if (item is not null)
                {
                    foreach (dynamic verb in item.Verbs())
                    {
                        string name = ((string?)verb.Name ?? string.Empty).Replace("&", string.Empty);
                        if (name.Contains("Pin to taskbar", StringComparison.OrdinalIgnoreCase))
                        {
                            verb.DoIt();
                            break;
                        }
                    }
                }
            }
        }
        catch { }
    }
}
