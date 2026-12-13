using System;
using Avalonia;

namespace Mahakala.Installer;

internal static class Program
{
    public static bool IsUpdateMode { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        IsUpdateMode = Array.Exists(args, a => a.Equals("--update", StringComparison.OrdinalIgnoreCase));
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<InstallerApp>()
            .UsePlatformDetect()
            .WithInterFont();
}
