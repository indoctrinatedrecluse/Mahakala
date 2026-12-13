using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mahakala.AI.Shared;
using Mahakala.Contracts;

namespace Mahakala.Extensions.Antigravity;

internal sealed record AgyEnvironmentStatus(
    bool IsInstalled,
    string? ExecutablePath,
    string? Version,
    bool IsLoggedIn,
    string StatusMessage);

internal sealed class AgyAcpBackend : IAiChatBackend
{
    private readonly IProcessRunner _runner;
    private readonly IWorkspaceHostContext _host;
    private readonly IExtensionLogger _logger;
    private readonly string _configPath;
    private List<string> _models = ["gemini-2.5-pro", "gemini-2.5-flash", "claude-sonnet-4"];

    public AgyAcpBackend(IProcessRunner runner, IWorkspaceHostContext host, IExtensionLogger logger)
    {
        _runner = runner;
        _host = host;
        _logger = logger;

        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ".Mahakala",
            ".Antigravity");
        Directory.CreateDirectory(dir);
        _configPath = Path.Combine(dir, "config.json");
        LoadSavedExePath();
        SelectedModel = _models[0];
    }

    public string? CustomExecutablePath { get; private set; }
    public string BackendTitle => "Antigravity (agy acp)";
    public string AutonomousModeLabel => "Turbo";
    public string SelectedModel { get; set; }

    public IReadOnlyList<string> GetAvailableModels() => _models;

    public async Task<AgyEnvironmentStatus> CheckStatusAsync(CancellationToken ct = default)
    {
        string? exe = null;

        // 1. Prefer stored path if it exists and is still a valid agy acp executable.
        if (!string.IsNullOrWhiteSpace(CustomExecutablePath) && File.Exists(CustomExecutablePath))
        {
            if (await ValidateAgyExecutableAsync(CustomExecutablePath, ct))
            {
                exe = CustomExecutablePath;
            }
            else
            {
                // Stored path is corrupted/invalid — clear it and fall back to PATH search.
                SaveExePath(null);
            }
        }

        // 2. Only search PATH / standard locations when stored path is missing or invalid.
        if (exe is null)
        {
            var discovered = SearchPathForAgy();
            if (discovered is null)
                return new AgyEnvironmentStatus(false, null, null, false,
                    "Antigravity CLI (agy) was not found on PATH or in saved configuration.");

            if (!await ValidateAgyExecutableAsync(discovered, ct))
                return new AgyEnvironmentStatus(false, null, null, false,
                    $"Discovered executable '{discovered}' is not a valid agy CLI with ACP support.");

            exe = Path.GetFullPath(discovered);
            SaveExePath(exe);
        }

        var verRes = await _runner.RunAsync(new ProcessRequest(exe, ["--version"], Environment.CurrentDirectory), cancellationToken: ct);
        var version = verRes.StandardOutput.Trim();

        // Check authentication using 'agy usage'
        var usageRes = await _runner.RunAsync(new ProcessRequest(exe, ["usage"], Environment.CurrentDirectory), cancellationToken: ct);
        var combined = usageRes.StandardOutput + "\n" + usageRes.StandardError;
        var loggedIn = usageRes.ExitCode == 0 && !combined.Contains("not logged in", StringComparison.OrdinalIgnoreCase)
                                             && !combined.Contains("login", StringComparison.OrdinalIgnoreCase);

        if (loggedIn)
            await RefreshModelsAsync(exe, ct);

        return new AgyEnvironmentStatus(
            true,
            exe,
            version,
            loggedIn,
            loggedIn
                ? $"Antigravity {version} ready ({exe})."
                : $"Antigravity CLI ({exe}) is installed, but you are not signed in with your Google account.");
    }

    public async Task<bool> SetAndValidateExecutableAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path) || !await ValidateAgyExecutableAsync(path, ct))
            return false;
        SaveExePath(Path.GetFullPath(path));
        return true;
    }

    public async Task<(bool Succeeded, string Message)> InstallCliAsync(CancellationToken ct = default)
    {
        // Try npm install -g @google/antigravity if npm is available
        var npm = FindOnPath(OperatingSystem.IsWindows() ? "npm.cmd" : "npm");
        if (npm is null)
            return (false, "npm was not found on PATH. Install Node.js or select agy.exe manually.");

        var res = await _runner.RunAsync(
            new ProcessRequest(npm, ["install", "-g", "@google/antigravity"], Environment.CurrentDirectory),
            cancellationToken: ct);

        if (res.ExitCode != 0)
            return (false, $"Install failed: {res.StandardError.Trim()}");

        var installed = ResolveAgyExecutable();
        if (installed is not null)
        {
            var binDir = Path.GetDirectoryName(installed)!;
            AddToUserPath(binDir);
            return (true, $"Installed agy at {installed} and added to PATH.");
        }
        return (true, "Install completed. Click Refresh to detect agy.");
    }

    public void LaunchInteractiveLogin()
    {
        var exe = ResolveAgyExecutable();
        if (exe is null)
            return;
        Process.Start(new ProcessStartInfo(exe, "acp --login")
        {
            UseShellExecute = true
        });
    }

    public async Task SendTurnAsync(
        string userPrompt,
        string resolvedContextBlock,
        IReadOnlyList<ChatMessageRecord> contextHistory,
        AiOperationMode mode,
        ChatStreamCallbacks callbacks,
        CancellationToken cancellationToken)
    {
        var exe = ResolveAgyExecutable()
                  ?? throw new InvalidOperationException("Antigravity CLI (agy) is not available.");

        var cwd = !string.IsNullOrWhiteSpace(_host.WorkspaceRoot) && Directory.Exists(_host.WorkspaceRoot)
            ? _host.WorkspaceRoot
            : Environment.CurrentDirectory;

        var args = new List<string> { "acp", "--stdio" };
        if (mode == AiOperationMode.Autonomous)
            args.Add("--dangerously-skip-permissions");
        if (!string.IsNullOrWhiteSpace(SelectedModel))
        {
            args.Add("--model");
            args.Add(SelectedModel);
        }

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start 'agy acp'.");
        using var reg = cancellationToken.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
        });

        var nextId = 1;
        var pendingResponses = new Dictionary<int, TaskCompletionSource<JsonElement>>();
        var writeLock = new SemaphoreSlim(1, 1);

        async Task SendJsonAsync(object payload)
        {
            var line = JsonSerializer.Serialize(payload);
            await writeLock.WaitAsync(cancellationToken);
            try
            {
                await process.StandardInput.WriteLineAsync(line.AsMemory(), cancellationToken);
                await process.StandardInput.FlushAsync(cancellationToken);
            }
            finally
            {
                writeLock.Release();
            }
        }

        async Task<JsonElement> SendRequestAsync(string method, object @params)
        {
            var id = Interlocked.Increment(ref nextId);
            var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (pendingResponses) pendingResponses[id] = tcs;
            await SendJsonAsync(new { jsonrpc = "2.0", id, method, @params });
            return await tcs.Task.WaitAsync(cancellationToken);
        }

        var readTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement.Clone();

                    if (root.TryGetProperty("id", out var idProp) && root.TryGetProperty("method", out var reqMethod))
                    {
                        await HandleIncomingRequestAsync(idProp.Clone(), reqMethod.GetString() ?? "", root, mode, callbacks, SendJsonAsync);
                        continue;
                    }

                    if (root.TryGetProperty("id", out var respIdProp) && respIdProp.ValueKind == JsonValueKind.Number)
                    {
                        var respId = respIdProp.GetInt32();
                        TaskCompletionSource<JsonElement>? tcs = null;
                        lock (pendingResponses)
                        {
                            if (pendingResponses.TryGetValue(respId, out tcs))
                                pendingResponses.Remove(respId);
                        }
                        tcs?.TrySetResult(root);
                        continue;
                    }

                    if (root.TryGetProperty("method", out var notifMethod) && notifMethod.GetString() == "session/update"
                        && root.TryGetProperty("params", out var @params))
                    {
                        HandleSessionUpdate(@params, callbacks);
                    }
                }
                catch (Exception ex)
                {
                    _logger.Warning($"ACP parse warning: {ex.Message}");
                }
            }
        }, cancellationToken);

        try
        {
            await SendRequestAsync("initialize", new
            {
                protocolVersion = 1,
                clientCapabilities = new { fs = new { readTextFile = true, writeTextFile = true }, terminal = true },
                clientInfo = new { name = "Mahakala", version = "0.1.0" }
            });

            var sessionResp = await SendRequestAsync("session/new", new
            {
                cwd,
                mcpServers = Array.Empty<object>()
            });

            var sessionId = sessionResp.TryGetProperty("result", out var resEl) && resEl.TryGetProperty("sessionId", out var sid)
                ? sid.GetString() ?? "default"
                : "default";

            var promptBuilder = new StringBuilder();
            promptBuilder.AppendLine("Please format your response in clean Markdown.");
            if (contextHistory.Count > 0)
            {
                promptBuilder.AppendLine("\n[Recent conversation context]");
                foreach (var h in contextHistory)
                    promptBuilder.AppendLine($"{h.Role}: {h.Content}");
            }
            if (!string.IsNullOrWhiteSpace(resolvedContextBlock))
            {
                promptBuilder.AppendLine("\n[Attached workspace context]");
                promptBuilder.AppendLine(resolvedContextBlock);
            }
            promptBuilder.AppendLine("\n[User request]");
            promptBuilder.AppendLine(userPrompt);

            await SendRequestAsync("session/prompt", new
            {
                sessionId,
                prompt = new[] { new { type = "text", text = promptBuilder.ToString() } }
            });
        }
        finally
        {
            try { process.StandardInput.Close(); } catch { }
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            try { await readTask.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
        }
    }

    private static void HandleSessionUpdate(JsonElement @params, ChatStreamCallbacks callbacks)
    {
        if (!@params.TryGetProperty("update", out var update))
            return;
        var kind = update.TryGetProperty("sessionUpdate", out var sk) ? sk.GetString() : null;

        if (kind == "agent_message_chunk" && update.TryGetProperty("content", out var msgContent)
            && msgContent.TryGetProperty("text", out var msgText))
        {
            callbacks.OnTextDelta(msgText.GetString() ?? string.Empty);
        }
        else if (kind == "agent_thought_chunk" && update.TryGetProperty("content", out var thoughtContent)
                 && thoughtContent.TryGetProperty("text", out var thoughtText))
        {
            callbacks.OnReasoningDelta(thoughtText.GetString() ?? string.Empty);
        }
        else if (kind is "tool_call" or "tool_call_update")
        {
            var id = update.TryGetProperty("toolCallId", out var tid) ? tid.GetString() ?? Guid.NewGuid().ToString("N") : Guid.NewGuid().ToString("N");
            var title = update.TryGetProperty("title", out var t) ? t.GetString() ?? "Tool action" : "Tool action";
            var toolKind = update.TryGetProperty("kind", out var tk) ? tk.GetString() ?? "read" : "read";
            var status = update.TryGetProperty("status", out var st) ? st.GetString() ?? "completed" : "completed";
            var mappedKind = toolKind switch
            {
                "edit" or "write" => "write",
                "execute" => "command",
                _ => "read"
            };
            callbacks.OnToolEvent(new ToolInvocationRecord(id, mappedKind, $"{title} ({status})", title, status != "failed"));
        }
    }

    private static async Task HandleIncomingRequestAsync(
        JsonElement id,
        string method,
        JsonElement root,
        AiOperationMode mode,
        ChatStreamCallbacks callbacks,
        Func<object, Task> sendJsonAsync)
    {
        if (method == "session/request_permission")
        {
            var title = "Tool Permission";
            if (root.TryGetProperty("params", out var p) && p.TryGetProperty("toolCall", out var tc)
                && tc.TryGetProperty("title", out var t))
                title = t.GetString() ?? title;

            var allow = mode == AiOperationMode.Autonomous || await callbacks.RequestApprovalAsync("Antigravity Permission", title);
            await sendJsonAsync(new
            {
                jsonrpc = "2.0",
                id,
                result = new { outcome = new { outcome = allow ? "selected" : "cancelled", optionId = allow ? "allow-once" : "reject-once" } }
            });
        }
    }

    private async Task<bool> ValidateAgyExecutableAsync(string path, CancellationToken ct)
    {
        try
        {
            var res = await _runner.RunAsync(new ProcessRequest(path, ["acp", "--help"], Environment.CurrentDirectory), cancellationToken: ct);
            var text = res.StandardOutput + "\n" + res.StandardError;
            return text.Contains("Agent Client Protocol", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private async Task RefreshModelsAsync(string exe, CancellationToken ct)
    {
        try
        {
            var res = await _runner.RunAsync(new ProcessRequest(exe, ["models"], Environment.CurrentDirectory), cancellationToken: ct);
            if (res.ExitCode == 0 && !string.IsNullOrWhiteSpace(res.StandardOutput))
            {
                var parsed = res.StandardOutput
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(l => l.Split(' ', '\t')[0])
                    .Where(m => !string.IsNullOrWhiteSpace(m) && !m.Equals("MODEL", StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (parsed.Count > 0)
                {
                    _models = parsed;
                    if (!parsed.Contains(SelectedModel))
                        SelectedModel = parsed[0];
                }
            }
        }
        catch { }
    }

    private string? ResolveAgyExecutable()
    {
        if (!string.IsNullOrWhiteSpace(CustomExecutablePath) && File.Exists(CustomExecutablePath))
            return CustomExecutablePath;

        return SearchPathForAgy();
    }

    private static string? SearchPathForAgy()
    {
        var exeName = OperatingSystem.IsWindows() ? "agy.exe" : "agy";
        if (FindOnPath(exeName) is { } onPath)
            return onPath;

        if (OperatingSystem.IsWindows())
        {
            if (FindOnPath("agy.cmd") is { } cmdOnPath)
                return cmdOnPath;
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin", "agy.exe");
            if (File.Exists(local))
                return local;
        }
        return null;
    }

    private void SaveExePath(string? path)
    {
        CustomExecutablePath = path;
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                if (File.Exists(_configPath))
                    File.Delete(_configPath);
            }
            else
            {
                File.WriteAllText(_configPath, JsonSerializer.Serialize(new { executablePath = path }));
            }
        }
        catch { }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Mahakala\Antigravity");
                if (string.IsNullOrWhiteSpace(path))
                    key.DeleteValue("ExecutablePath", throwOnMissingValue: false);
                else
                    key.SetValue("ExecutablePath", path);
            }
            catch { }
        }
    }

    private void LoadSavedExePath()
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Mahakala\Antigravity");
                if (key?.GetValue("ExecutablePath") is string regPath && !string.IsNullOrWhiteSpace(regPath))
                {
                    CustomExecutablePath = regPath;
                    return;
                }
            }
            catch { }
        }

        try
        {
            if (!File.Exists(_configPath))
                return;
            using var doc = JsonDocument.Parse(File.ReadAllText(_configPath));
            if (doc.RootElement.TryGetProperty("executablePath", out var p))
                CustomExecutablePath = p.GetString();
        }
        catch { }
    }

    private static string? FindOnPath(string exeName)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(dir.Trim('"'), exeName);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private static void AddToUserPath(string directory)
    {
        if (!OperatingSystem.IsWindows())
            return;
        var current = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User) ?? string.Empty;
        var parts = current.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        if (!parts.Any(p => string.Equals(p.TrimEnd('\\'), directory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
        {
            var updated = string.IsNullOrEmpty(current) ? directory : $"{current}{Path.PathSeparator}{directory}";
            Environment.SetEnvironmentVariable("PATH", updated, EnvironmentVariableTarget.User);
        }
        Environment.SetEnvironmentVariable("PATH",
            $"{Environment.GetEnvironmentVariable("PATH")}{Path.PathSeparator}{directory}");
    }
}
