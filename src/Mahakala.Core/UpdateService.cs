using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Mahakala.Core;

public sealed record UpdateCheckResult(
    bool UpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string ReleaseNotesMarkdown,
    string? DownloadUrl,
    string? AssetName,
    string? ErrorMessage = null);

public sealed record DownloadProgress(long BytesReceived, long? TotalBytes, double Percent);

public sealed class UpdateService(IAppLogger logger)
{
    public const string CurrentVersion = "0.2.0";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/indoctrinatedrecluse/Mahakala/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    public static string UpdatesTempDir => Path.Combine(Path.GetTempPath(), "MahakalaUpdates");

    public void CleanupOldInstallers()
    {
        try
        {
            if (Directory.Exists(UpdatesTempDir))
            {
                foreach (var file in Directory.EnumerateFiles(UpdatesTempDir))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }
        catch { }
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(CancellationToken ct = default)
    {
        try
        {
            using var res = await Http.GetAsync(LatestReleaseApiUrl, ct);
            if (!res.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(false, CurrentVersion, CurrentVersion, string.Empty, null, null,
                    $"Update server returned HTTP {(int)res.StatusCode}.");
            }

            var json = await res.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? CurrentVersion : CurrentVersion;
            var latestClean = tag.TrimStart('v', 'V');
            var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? string.Empty : string.Empty;

            string? downloadUrl = null;
            string? assetName = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                string? fallbackUrl = null;
                string? fallbackName = null;
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (url is null) continue;

                    if (OperatingSystem.IsWindows())
                    {
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        {
                            if (name.Contains("Setup", StringComparison.OrdinalIgnoreCase) || downloadUrl is null)
                            {
                                downloadUrl = url;
                                assetName = name;
                            }
                        }
                        else if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && fallbackUrl is null)
                        {
                            fallbackUrl = url;
                            fallbackName = name;
                        }
                    }
                    else if (name.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        downloadUrl ??= url;
                        assetName ??= name;
                    }
                }
                downloadUrl ??= fallbackUrl;
                assetName ??= fallbackName;
            }

            var isNewer = IsNewerVersion(latestClean, CurrentVersion);
            return new UpdateCheckResult(isNewer, CurrentVersion, latestClean, notes, downloadUrl, assetName);
        }
        catch (Exception ex)
        {
            logger.Log(LogLevel.Warning, "Updater", $"Update check failed: {ex.Message}");
            return new UpdateCheckResult(false, CurrentVersion, CurrentVersion, string.Empty, null, null, ex.Message);
        }
    }

    public async Task<string> DownloadUpdateAsync(
        string downloadUrl,
        string fileName,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(UpdatesTempDir);
        var targetPath = Path.Combine(UpdatesTempDir, fileName);

        using var res = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        var total = res.Content.Headers.ContentLength;

        await using var input = await res.Content.ReadAsStreamAsync(ct);
        await using var output = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var buffer = new byte[81920];
        long received = 0;
        while (true)
        {
            var read = await input.ReadAsync(buffer, ct);
            if (read <= 0) break;
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            received += read;
            var pct = total is > 0 ? (received * 100.0 / total.Value) : 0.0;
            progress?.Report(new DownloadProgress(received, total, pct));
        }

        return targetPath;
    }

    public void LaunchInstallerAndExit(string installerPath)
    {
        Process.Start(new ProcessStartInfo(installerPath, "--update")
        {
            UseShellExecute = true
        });
    }

    private static bool IsNewerVersion(string candidate, string current)
    {
        if (Version.TryParse(candidate.Split('-')[0], out var candVer)
            && Version.TryParse(current.Split('-')[0], out var curVer))
        {
            return candVer > curVer;
        }
        return !string.Equals(candidate, current, StringComparison.OrdinalIgnoreCase);
    }

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"Mahakala-Updater/{CurrentVersion}");
        return c;
    }
}
