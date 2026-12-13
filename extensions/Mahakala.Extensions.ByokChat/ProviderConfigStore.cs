using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Mahakala.Extensions.ByokChat;

public enum ByokProviderKind
{
    OpenAI,
    OpenAICompatible,
    OpenRouter,
    DeepSeek,
    Gemini,
    Anthropic,
    Ollama
}

public sealed class ProviderConfigEntry
{
    public ByokProviderKind Kind { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string DefaultEndpoint { get; set; } = string.Empty;
    public string EndpointUrl { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public List<string> DefaultModels { get; set; } = [];
    public List<string> QueriedModels { get; set; } = [];
}

public sealed class ProviderConfigStore
{
    private const string RegistrySubKey = @"Software\Mahakala\ByokKeys";
    private const string RegistryValueName = "Vault";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly string _storagePath;

    public ProviderConfigStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Mahakala",
            ".AIChat");
        Directory.CreateDirectory(dir);
        _storagePath = Path.Combine(dir, "providers.dat");
        Providers = CreateDefaults();
        Load();
    }

    public List<ProviderConfigEntry> Providers { get; private set; }

    public event EventHandler? Updated;

    public IReadOnlyList<string> BuildModelPickerEntries()
    {
        var list = new List<string>();
        foreach (var p in Providers)
        {
            foreach (var q in p.QueriedModels)
                list.Add($"{p.Kind}: {q} [Queried]");
            foreach (var d in p.DefaultModels)
            {
                if (!p.QueriedModels.Contains(d, StringComparer.OrdinalIgnoreCase))
                    list.Add($"{p.Kind}: {d}");
            }
        }
        return list;
    }

    public (ProviderConfigEntry Provider, string ModelId)? ParseModelSelection(string selection)
    {
        if (string.IsNullOrWhiteSpace(selection))
            return null;
        var clean = selection.Replace(" [Queried]", string.Empty, StringComparison.Ordinal).Trim();
        var colon = clean.IndexOf(':');
        if (colon <= 0)
            return null;
        var kindStr = clean[..colon].Trim();
        var modelId = clean[(colon + 1)..].Trim();
        if (!Enum.TryParse<ByokProviderKind>(kindStr, ignoreCase: true, out var kind))
            return null;
        var provider = Providers.FirstOrDefault(p => p.Kind == kind);
        return provider is null ? null : (provider, modelId);
    }

    public void Save()
    {
        var json = JsonSerializer.Serialize(Providers, JsonOptions);
        var bytes = Encoding.UTF8.GetBytes(json);
        if (OperatingSystem.IsWindows())
        {
            var protectedBytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RegistrySubKey);
                key.SetValue(RegistryValueName, Convert.ToBase64String(protectedBytes), Microsoft.Win32.RegistryValueKind.String);
            }
            catch { }
            File.WriteAllBytes(_storagePath, protectedBytes);
        }
        else
        {
            File.WriteAllBytes(_storagePath, bytes);
        }
        Updated?.Invoke(this, EventArgs.Empty);
    }

    private void Load()
    {
        byte[]? raw = null;
        var loadedFromRegistry = false;

        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RegistrySubKey);
                if (key?.GetValue(RegistryValueName) is string b64 && !string.IsNullOrWhiteSpace(b64))
                {
                    raw = Convert.FromBase64String(b64);
                    loadedFromRegistry = true;
                }
            }
            catch { }
        }

        if (raw is null && File.Exists(_storagePath))
        {
            try { raw = File.ReadAllBytes(_storagePath); } catch { }
        }

        if (raw is null)
            return;

        try
        {
            if (OperatingSystem.IsWindows())
                raw = ProtectedData.Unprotect(raw, null, DataProtectionScope.CurrentUser);
            var loaded = JsonSerializer.Deserialize<List<ProviderConfigEntry>>(Encoding.UTF8.GetString(raw), JsonOptions);
            if (loaded is null)
                return;

            foreach (var def in Providers)
            {
                var match = loaded.FirstOrDefault(x => x.Kind == def.Kind);
                if (match is null)
                    continue;
                def.ApiKey = match.ApiKey;
                def.EndpointUrl = string.IsNullOrWhiteSpace(match.EndpointUrl) ? def.DefaultEndpoint : match.EndpointUrl;
                def.QueriedModels = match.QueriedModels ?? [];
            }

            // Migrate legacy file-only DPAPI store into HKCU Registry so keys survive uninstall/reinstall.
            if (OperatingSystem.IsWindows() && !loadedFromRegistry)
                Save();
        }
        catch
        {
            // Ignore corrupted/unreadable key store and fall back to defaults.
        }
    }

    private static List<ProviderConfigEntry> CreateDefaults() =>
    [
        new()
        {
            Kind = ByokProviderKind.OpenAI,
            DisplayName = "OpenAI",
            DefaultEndpoint = "https://api.openai.com/v1",
            EndpointUrl = "https://api.openai.com/v1",
            DefaultModels = ["gpt-4o", "gpt-4.1", "o3-mini"]
        },
        new()
        {
            Kind = ByokProviderKind.OpenAICompatible,
            DisplayName = "OpenAI-Compatible (Custom)",
            DefaultEndpoint = "https://api.openai.com/v1",
            EndpointUrl = "https://api.openai.com/v1",
            DefaultModels = ["gpt-4o-mini"]
        },
        new()
        {
            Kind = ByokProviderKind.OpenRouter,
            DisplayName = "OpenRouter",
            DefaultEndpoint = "https://openrouter.ai/api/v1",
            EndpointUrl = "https://openrouter.ai/api/v1",
            DefaultModels = ["openai/gpt-4o", "anthropic/claude-sonnet-4", "google/gemini-2.5-pro"]
        },
        new()
        {
            Kind = ByokProviderKind.DeepSeek,
            DisplayName = "DeepSeek",
            DefaultEndpoint = "https://api.deepseek.com/v1",
            EndpointUrl = "https://api.deepseek.com/v1",
            DefaultModels = ["deepseek-chat", "deepseek-reasoner"]
        },
        new()
        {
            Kind = ByokProviderKind.Gemini,
            DisplayName = "Google Gemini (AI Studio)",
            DefaultEndpoint = "https://generativelanguage.googleapis.com/v1beta",
            EndpointUrl = "https://generativelanguage.googleapis.com/v1beta",
            DefaultModels = ["gemini-2.5-pro", "gemini-2.5-flash"]
        },
        new()
        {
            Kind = ByokProviderKind.Anthropic,
            DisplayName = "Anthropic Claude",
            DefaultEndpoint = "https://api.anthropic.com",
            EndpointUrl = "https://api.anthropic.com",
            DefaultModels = ["claude-sonnet-4-20250514", "claude-3-7-sonnet-latest"]
        },
        new()
        {
            Kind = ByokProviderKind.Ollama,
            DisplayName = "Ollama (Local)",
            DefaultEndpoint = "http://localhost:11434/v1",
            EndpointUrl = "http://localhost:11434/v1",
            DefaultModels = ["llama3.2", "qwen2.5-coder:7b"]
        }
    ];
}
