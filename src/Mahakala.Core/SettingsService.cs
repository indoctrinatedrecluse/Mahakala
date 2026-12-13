using System;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace Mahakala.Core;

public sealed class IdeSettings
{
    public double EditorFontSize { get; set; } = 14;
    public int TabSize { get; set; } = 4;
    public bool WordWrap { get; set; }
    public bool AutoSaveOnFocusLoss { get; set; }
    public bool AutoSaveAiEdits { get; set; } = true;
    public bool RestoreSessionOnStartup { get; set; } = true;
    public bool ShowWhitespace { get; set; }
    public bool ShowColumnRuler { get; set; }
    public string EditorTheme { get; set; } = "DarkPlus";
    public string BackgroundMode { get; set; } = "Video";
    public double BackgroundDimOpacity { get; set; } = 0.58;
    public string DefaultTerminalProfile { get; set; } = "pwsh";
    public string? LastWorkspace { get; set; }
    public System.Collections.Generic.List<string> LastOpenFiles { get; set; } = [];
    public System.Collections.Generic.List<string> RecentFiles { get; set; } = [];
    public System.Collections.Generic.List<string> RecentWorkspaces { get; set; } = [];
}

public sealed class SettingsService
{
    private const string RegistrySubKey = @"Software\Mahakala\Settings";
    private const string RegistryValueName = "Preferences";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string _fallbackPath;

    public SettingsService()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mahakala");
        Directory.CreateDirectory(dir);
        _fallbackPath = Path.Combine(dir, "settings.json");
        Current = Load();
    }

    public IdeSettings Current { get; private set; }
    public event EventHandler<IdeSettings>? Changed;

    public void Update(IdeSettings updated)
    {
        Current = updated;
        Save(updated);
        Changed?.Invoke(this, updated);
    }

    public void RecordRecentFile(string path)
    {
        Current.RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        Current.RecentFiles.Insert(0, path);
        if (Current.RecentFiles.Count > 15)
            Current.RecentFiles.RemoveRange(15, Current.RecentFiles.Count - 15);
        Save(Current);
    }

    public void RecordRecentWorkspace(string path)
    {
        Current.LastWorkspace = path;
        Current.RecentWorkspaces.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        Current.RecentWorkspaces.Insert(0, path);
        if (Current.RecentWorkspaces.Count > 10)
            Current.RecentWorkspaces.RemoveRange(10, Current.RecentWorkspaces.Count - 10);
        Save(Current);
    }

    public void SaveSessionFiles(System.Collections.Generic.IEnumerable<string> openFiles)
    {
        Current.LastOpenFiles = new System.Collections.Generic.List<string>(openFiles);
        Save(Current);
    }

    private IdeSettings Load()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RegistrySubKey);
                if (key?.GetValue(RegistryValueName) is string json && !string.IsNullOrWhiteSpace(json))
                    return JsonSerializer.Deserialize<IdeSettings>(json, JsonOptions) ?? new IdeSettings();
            }
            catch { }
        }

        try
        {
            if (File.Exists(_fallbackPath))
                return JsonSerializer.Deserialize<IdeSettings>(File.ReadAllText(_fallbackPath), JsonOptions) ?? new IdeSettings();
        }
        catch { }

        return new IdeSettings();
    }

    private void Save(IdeSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RegistrySubKey);
                key.SetValue(RegistryValueName, json, RegistryValueKind.String);
            }
            catch { }
        }

        try { File.WriteAllText(_fallbackPath, json); } catch { }
    }
}
