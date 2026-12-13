using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Mahakala.Core;

public enum LicenseTier
{
    Trial,
    User,
    Dev,
    Admin
}

public sealed class StoredLicenseRecord
{
    public string LicenseKey { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public LicenseTier Tier { get; set; } = LicenseTier.Trial;
    public string Hwid { get; set; } = string.Empty;
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset TrialStartedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastValidatedUtc { get; set; }
    public string Status { get; set; } = "trial";
    public string Message { get; set; } = "60-day evaluation trial active.";
}

public sealed record LicenseSnapshot(
    LicenseTier Tier,
    bool IsPaid,
    bool IsLockedOut,
    string MaskedKey,
    string RawKey,
    string Username,
    string Hwid,
    int DaysRemaining,
    DateTimeOffset? ExpiresAt,
    string StatusMessage);

public sealed class LicenseService
{
    public const string LicensorBaseUrl = "https://licensor-h5zdysrkqa-uc.a.run.app";
    public const string ProductId = "mahakala";
    public const int TrialDays = 60;
    private const string RegistrySubKey = @"Software\Mahakala\License";
    private const string RegistryValueName = "Vault";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly IAppLogger _logger;
    private readonly string _fallbackFile;
    private StoredLicenseRecord _record;

    public LicenseService(IAppLogger logger)
    {
        _logger = logger;
        _fallbackFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Mahakala",
            "license.dat");
        _record = LoadOrInitialize();
    }

    public event EventHandler<LicenseSnapshot>? LicenseChanged;

    public LicenseSnapshot Current => ToSnapshot(_record);

    public static string ComputeHwid()
    {
        var machineGuid = string.Empty;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
                machineGuid = key?.GetValue("MachineGuid")?.ToString() ?? string.Empty;
            }
            catch { }
        }
        var raw = $"{machineGuid}|{Environment.MachineName}|{RuntimeInformation.OSDescription}|{RuntimeInformation.OSArchitecture}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..20];
        return $"MK-{hash}";
    }

    public static LicenseTier ParseTierFromKey(string key)
    {
        var upper = key.Trim().ToUpperInvariant();
        if (upper.StartsWith("ADM-", StringComparison.Ordinal)) return LicenseTier.Admin;
        if (upper.StartsWith("DEV-", StringComparison.Ordinal)) return LicenseTier.Dev;
        if (upper.StartsWith("USER-", StringComparison.Ordinal)) return LicenseTier.User;
        return LicenseTier.Trial;
    }

    public async Task<(bool Success, string Message)> ActivateAsync(
        string licenseKey,
        string username,
        string? password,
        string appVersion,
        CancellationToken ct = default)
    {
        licenseKey = licenseKey.Trim().ToUpperInvariant();
        username = username.Trim();
        var tier = ParseTierFromKey(licenseKey);
        if (tier == LicenseTier.Trial)
            return (false, "License key must begin with ADM-, DEV-, or USER-.");
        if (string.IsNullOrWhiteSpace(username))
            return (false, "Username is required.");
        if (tier != LicenseTier.Admin && string.IsNullOrWhiteSpace(password))
            return (false, "Password is required for USER and DEV licenses.");

        var hwid = ComputeHwid();
        var payload = new
        {
            license_key = licenseKey,
            product_id = ProductId,
            username,
            password = tier == LicenseTier.Admin ? string.Empty : (password ?? string.Empty),
            hwid,
            machine_name = Environment.MachineName,
            platform = $"{(OperatingSystem.IsWindows() ? "windows" : "unix")}-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}",
            app_version = appVersion
        };

        try
        {
            using var res = await Http.PostAsJsonAsync($"{LicensorBaseUrl}/api/v1/license/activate", payload, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);

            if (!res.IsSuccessStatusCode)
            {
                var err = doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : res.ReasonPhrase;
                return (false, $"Activation failed ({(int)res.StatusCode}): {err}");
            }

            DateTimeOffset? expiresAt = null;
            if (doc.RootElement.TryGetProperty("expires_at", out var exp) && exp.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(exp.GetString(), out var parsedExp))
            {
                expiresAt = parsedExp;
            }

            _record.LicenseKey = licenseKey;
            _record.Username = username;
            _record.Tier = tier;
            _record.Hwid = hwid;
            _record.ExpiresAt = expiresAt;
            _record.LastValidatedUtc = DateTimeOffset.UtcNow;
            _record.Status = "active";
            _record.Message = doc.RootElement.TryGetProperty("message", out var msg) ? msg.GetString() ?? "Activated" : "Activated";

            Save(_record);
            LicenseChanged?.Invoke(this, Current);
            _logger.Log(LogLevel.Info, "License", $"Activated {tier} license for '{username}'.");
            return (true, _record.Message);
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, "License", $"Activation error: {ex.Message}");
            return (false, $"Network/activation error: {ex.Message}");
        }
    }

    public async Task<(bool Valid, string Message)> ValidateHeartbeatAsync(CancellationToken ct = default)
    {
        if (_record.Tier == LicenseTier.Trial || string.IsNullOrWhiteSpace(_record.LicenseKey))
            return (!Current.IsLockedOut, Current.StatusMessage);

        var payload = new
        {
            license_key = _record.LicenseKey,
            product_id = ProductId,
            hwid = ComputeHwid(),
            username = _record.Username
        };

        try
        {
            using var res = await Http.PostAsJsonAsync($"{LicensorBaseUrl}/api/v1/license/validate", payload, ct);
            var body = await res.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);

            var valid = doc.RootElement.TryGetProperty("valid", out var v) && v.GetBoolean();
            var status = doc.RootElement.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "";
            var message = doc.RootElement.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";

            _record.Status = valid ? "active" : status;
            _record.Message = message;
            _record.LastValidatedUtc = DateTimeOffset.UtcNow;
            if (doc.RootElement.TryGetProperty("expires_at", out var exp) && exp.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(exp.GetString(), out var parsedExp))
            {
                _record.ExpiresAt = parsedExp;
            }

            Save(_record);
            LicenseChanged?.Invoke(this, Current);
            return (valid, message);
        }
        catch (Exception ex)
        {
            // Offline grace: do not lock out immediately on transient network error if not expired.
            _logger.Log(LogLevel.Warning, "License", $"Heartbeat skipped (offline): {ex.Message}");
            return (!Current.IsLockedOut, "Offline grace active.");
        }
    }

    public async Task<string> RemoveLicenseAsync(string? password = null, CancellationToken ct = default)
    {
        if (_record.Tier != LicenseTier.Trial && !string.IsNullOrWhiteSpace(_record.LicenseKey))
        {
            try
            {
                var payload = new
                {
                    license_key = _record.LicenseKey,
                    product_id = ProductId,
                    hwid = ComputeHwid(),
                    username = _record.Username,
                    password = _record.Tier == LicenseTier.Admin ? string.Empty : (password ?? string.Empty)
                };
                await Http.PostAsJsonAsync($"{LicensorBaseUrl}/api/v1/license/deactivate", payload, ct);
            }
            catch (Exception ex)
            {
                _logger.Log(LogLevel.Warning, "License", $"Remote deactivate warning: {ex.Message}");
            }
        }

        _record.LicenseKey = string.Empty;
        _record.Username = string.Empty;
        _record.Tier = LicenseTier.Trial;
        _record.ExpiresAt = null;
        _record.Status = "trial";
        _record.Message = "Reverted to 60-day evaluation trial.";
        Save(_record);
        LicenseChanged?.Invoke(this, Current);
        return _record.Message;
    }

    private LicenseSnapshot ToSnapshot(StoredLicenseRecord rec)
    {
        var hwid = string.IsNullOrWhiteSpace(rec.Hwid) ? ComputeHwid() : rec.Hwid;
        if (rec.Tier == LicenseTier.Trial || string.IsNullOrWhiteSpace(rec.LicenseKey))
        {
            var elapsed = (DateTimeOffset.UtcNow - rec.TrialStartedUtc).TotalDays;
            var remaining = Math.Max(0, (int)Math.Ceiling(TrialDays - elapsed));
            var locked = remaining <= 0;
            return new LicenseSnapshot(
                LicenseTier.Trial,
                IsPaid: false,
                IsLockedOut: locked,
                MaskedKey: "TRIAL-60D-EVAL",
                RawKey: "TRIAL-60D-EVAL",
                Username: "Evaluation User",
                Hwid: hwid,
                DaysRemaining: remaining,
                ExpiresAt: rec.TrialStartedUtc.AddDays(TrialDays),
                StatusMessage: locked
                    ? "60-day evaluation trial expired. Enter a valid license key to unlock Mahakala."
                    : $"60-day evaluation trial ({remaining} day(s) remaining)");
        }

        var expired = rec.ExpiresAt.HasValue && rec.ExpiresAt.Value <= DateTimeOffset.UtcNow;
        var invalidStatus = rec.Status is "expired" or "suspended" or "revoked" or "not_found" or "unassigned" or "product_mismatch" or "username_mismatch";
        var daysLeft = rec.ExpiresAt.HasValue
            ? Math.Max(0, (int)Math.Ceiling((rec.ExpiresAt.Value - DateTimeOffset.UtcNow).TotalDays))
            : 9999;

        return new LicenseSnapshot(
            rec.Tier,
            IsPaid: !expired && !invalidStatus,
            IsLockedOut: expired || invalidStatus,
            MaskedKey: MaskKey(rec.LicenseKey),
            RawKey: rec.LicenseKey,
            Username: rec.Username,
            Hwid: hwid,
            DaysRemaining: daysLeft,
            ExpiresAt: rec.ExpiresAt,
            StatusMessage: expired || invalidStatus
                ? $"License locked ({rec.Status}): {rec.Message}"
                : $"{rec.Tier.ToString().ToUpperInvariant()} license active ({rec.Username})");
    }

    private static string MaskKey(string key)
    {
        if (key.Length <= 8) return new string('•', key.Length);
        return $"{key[..4]}-••••-••••-{key[^4..]}";
    }

    private StoredLicenseRecord LoadOrInitialize()
    {
        var loaded = TryReadEncrypted();
        if (loaded is not null)
        {
            if (loaded.TrialStartedUtc == default)
                loaded.TrialStartedUtc = DateTimeOffset.UtcNow;
            return loaded;
        }

        var fresh = new StoredLicenseRecord
        {
            Tier = LicenseTier.Trial,
            Hwid = ComputeHwid(),
            TrialStartedUtc = DateTimeOffset.UtcNow,
            Status = "trial",
            Message = "60-day evaluation trial active."
        };
        Save(fresh);
        return fresh;
    }

    private StoredLicenseRecord? TryReadEncrypted()
    {
        try
        {
            byte[]? cipher = null;
            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.CurrentUser.OpenSubKey(RegistrySubKey);
                if (key?.GetValue(RegistryValueName) is byte[] regBytes)
                    cipher = regBytes;
            }
            if (cipher is null && File.Exists(_fallbackFile))
                cipher = File.ReadAllBytes(_fallbackFile);
            if (cipher is null)
                return null;

            var plain = OperatingSystem.IsWindows()
                ? ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser)
                : cipher;
            return JsonSerializer.Deserialize<StoredLicenseRecord>(Encoding.UTF8.GetString(plain), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private void Save(StoredLicenseRecord record)
    {
        try
        {
            var json = JsonSerializer.Serialize(record, JsonOptions);
            var plain = Encoding.UTF8.GetBytes(json);
            var cipher = OperatingSystem.IsWindows()
                ? ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser)
                : plain;

            if (OperatingSystem.IsWindows())
            {
                using var key = Registry.CurrentUser.CreateSubKey(RegistrySubKey);
                key.SetValue(RegistryValueName, cipher, RegistryValueKind.Binary);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_fallbackFile)!);
            File.WriteAllBytes(_fallbackFile, cipher);
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Warning, "License", $"Failed to persist license vault: {ex.Message}");
        }
    }
}
