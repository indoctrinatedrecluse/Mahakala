using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Mahakala.Contracts;

namespace Mahakala.Extensions.Debugger;

public sealed class DebuggerExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "Debugger",
            "Debug (DAP)",
            "Bottom",
            host => new DebuggerPanel(context.CompilerResolver, context.ProcessRunner, context.Logger, host)));
        context.Logger.Info("Managed .NET Debugger (DAP) extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Managed .NET Debugger (DAP) extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class DebuggerPanel : UserControl
{
    private readonly ICompilerResolver _resolver;
    private readonly IProcessRunner _runner;
    private readonly IExtensionLogger _logger;
    private readonly IWorkspaceHostContext _host;

    private readonly ComboBox _projectCombo = new() { MinWidth = 180, FontSize = 11 };
    private readonly TextBox _adapterPathBox = new() { PlaceholderText = "netcoredbg path (auto-detected if on PATH)", FontSize = 11, MinWidth = 220 };
    private readonly TextBox _evalBox = new() { PlaceholderText = "Evaluate expression (when paused)...", FontSize = 11, MinWidth = 220 };
    private readonly TextBlock _statusText = new() { Text = "Ready. Select a .csproj and click Launch.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };
    private readonly ListBox _stackList = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 11, FontFamily = new FontFamily("Consolas, Menlo, Monospace") };
    private readonly ListBox _varsList = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 11, FontFamily = new FontFamily("Consolas, Menlo, Monospace") };
    private readonly ListBox _outputList = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 11, FontFamily = new FontFamily("Consolas, Menlo, Monospace") };

    private DapClientSession? _session;
    private int _activeThreadId = 1;

    public DebuggerPanel(ICompilerResolver resolver, IProcessRunner runner, IExtensionLogger logger, IWorkspaceHostContext host)
    {
        _resolver = resolver;
        _runner = runner;
        _logger = logger;
        _host = host;

        _adapterPathBox.Text = FindNetCoreDbg() ?? string.Empty;

        var browseBtn = new Button { Content = "Adapter...", FontSize = 11, Padding = new Thickness(8, 3) };
        browseBtn.Click += async (_, _) => await BrowseAdapterAsync();

        var launchBtn = new Button { Content = "▶ Launch", FontSize = 11, Padding = new Thickness(10, 3) };
        launchBtn.Click += async (_, _) => await LaunchAsync();

        var contBtn = new Button { Content = "Continue", FontSize = 11, Padding = new Thickness(8, 3) };
        contBtn.Click += async (_, _) => { if (_session is not null) await _session.SendRequestAsync("continue", new { threadId = _activeThreadId }); };

        var overBtn = new Button { Content = "Step Over", FontSize = 11, Padding = new Thickness(8, 3) };
        overBtn.Click += async (_, _) => { if (_session is not null) await _session.SendRequestAsync("next", new { threadId = _activeThreadId }); };

        var inBtn = new Button { Content = "Step Into", FontSize = 11, Padding = new Thickness(8, 3) };
        inBtn.Click += async (_, _) => { if (_session is not null) await _session.SendRequestAsync("stepIn", new { threadId = _activeThreadId }); };

        var outBtn = new Button { Content = "Step Out", FontSize = 11, Padding = new Thickness(8, 3) };
        outBtn.Click += async (_, _) => { if (_session is not null) await _session.SendRequestAsync("stepOut", new { threadId = _activeThreadId }); };

        var stopBtn = new Button { Content = "■ Stop", FontSize = 11, Padding = new Thickness(8, 3) };
        stopBtn.Click += async (_, _) => await StopAsync();

        var evalBtn = new Button { Content = "Eval", FontSize = 11, Padding = new Thickness(8, 3) };
        evalBtn.Click += async (_, _) => await EvaluateAsync();

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(6, 4) };
        toolbar.Children.Add(_projectCombo);
        toolbar.Children.Add(_adapterPathBox);
        toolbar.Children.Add(browseBtn);
        toolbar.Children.Add(launchBtn);
        toolbar.Children.Add(contBtn);
        toolbar.Children.Add(overBtn);
        toolbar.Children.Add(inBtn);
        toolbar.Children.Add(outBtn);
        toolbar.Children.Add(stopBtn);

        var evalRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, Margin = new Thickness(6, 2) };
        evalRow.Children.Add(_evalBox);
        Grid.SetColumn(evalBtn, 1);
        evalRow.Children.Add(evalBtn);

        _stackList.DoubleTapped += async (_, _) =>
        {
            if (_stackList.SelectedItem is StackFrameItem frame && File.Exists(frame.SourcePath))
                await _host.OpenFileAsync(frame.SourcePath, frame.Line, frame.Column);
        };

        var panes = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 8, Margin = new Thickness(6) };
        panes.Children.Add(WrapPane("CALL STACK", _stackList));
        panes.Children.Add(SetCol(WrapPane("LOCALS & VARIABLES", _varsList), 1));
        panes.Children.Add(SetCol(WrapPane("DEBUG OUTPUT", _outputList), 2));

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*") };
        root.Children.Add(toolbar);
        Grid.SetRow(_statusText, 1);
        _statusText.Margin = new Thickness(6, 0, 6, 2);
        root.Children.Add(_statusText);
        Grid.SetRow(evalRow, 2);
        root.Children.Add(evalRow);
        Grid.SetRow(panes, 3);
        root.Children.Add(panes);
        Content = root;

        AttachedToVisualTree += (_, _) => RefreshProjects();
    }

    private void RefreshProjects()
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(_host.WorkspaceRoot) && Directory.Exists(_host.WorkspaceRoot))
        {
            list.AddRange(Directory.EnumerateFiles(_host.WorkspaceRoot, "*.csproj", SearchOption.AllDirectories)
                .Where(p => !p.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) && !p.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase))
                .Select(p => Path.GetRelativePath(_host.WorkspaceRoot, p))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
        }
        _projectCombo.ItemsSource = list.Count > 0 ? list : new[] { "(no .csproj found)" };
        _projectCombo.SelectedIndex = 0;
    }

    private async Task BrowseAdapterAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Select netcoredbg executable", AllowMultiple = false });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } p)
            _adapterPathBox.Text = p;
    }

    private async Task LaunchAsync()
    {
        await StopAsync();
        RefreshProjects();

        var adapter = _adapterPathBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(adapter) || !File.Exists(adapter))
        {
            _statusText.Text = "netcoredbg was not found. Install netcoredbg or select netcoredbg.exe with 'Adapter...'.";
            return;
        }

        if (_host.WorkspaceRoot is null || _projectCombo.SelectedItem is not string rel || rel.StartsWith('('))
        {
            _statusText.Text = "Open a workspace with a .csproj to debug.";
            return;
        }

        var csproj = Path.GetFullPath(Path.Combine(_host.WorkspaceRoot, rel));
        var dotnetRes = await _resolver.ResolveAsync(new CompilerRequest("dotnet", Path.GetDirectoryName(csproj)!));
        if (!dotnetRes.IsResolved || dotnetRes.Toolchain is null)
        {
            _statusText.Text = dotnetRes.Message;
            return;
        }

        _statusText.Text = $"Building {Path.GetFileName(csproj)}...";
        var buildRes = await _runner.RunAsync(new ProcessRequest(
            dotnetRes.Toolchain.ExecutablePath,
            ["build", csproj, "--nologo"],
            Path.GetDirectoryName(csproj)!));
        if (buildRes.ExitCode != 0)
        {
            _statusText.Text = "Build failed; fix errors before debugging.";
            _outputList.Items.Add(buildRes.StandardOutput);
            return;
        }

        var targetDll = FindBuiltAssembly(csproj);
        if (targetDll is null)
        {
            _statusText.Text = "Could not locate built .dll in bin/Debug.";
            return;
        }

        _outputList.Items.Clear();
        _stackList.Items.Clear();
        _varsList.Items.Clear();

        try
        {
            _session = new DapClientSession(adapter, Path.GetDirectoryName(csproj)!);
            _session.EventReceived += (_, evt) => Dispatcher.UIThread.Post(async () => await HandleDapEventAsync(evt));
            _session.Start();

            await _session.SendRequestAsync("initialize", new
            {
                clientID = "mahakala",
                adapterID = "coreclr",
                linesStartAt1 = true,
                columnsStartAt1 = true,
                pathFormat = "path"
            });

            await _session.SendRequestAsync("launch", new
            {
                name = ".NET Launch",
                type = "coreclr",
                request = "launch",
                program = targetDll,
                cwd = Path.GetDirectoryName(csproj)!
            });

            foreach (var bp in _host.GetAllBreakpoints())
            {
                if (bp.Value.Count > 0)
                {
                    await _session.SendRequestAsync("setBreakpoints", new
                    {
                        source = new { path = bp.Key },
                        breakpoints = bp.Value.Select(line => new { line }).ToArray()
                    });
                }
            }

            await _session.SendRequestAsync("configurationDone", new { });
            _statusText.Text = $"Debugging {Path.GetFileName(targetDll)}";
        }
        catch (Exception ex)
        {
            _logger.Error($"DAP launch failed: {ex.Message}");
            _statusText.Text = $"Debug launch failed: {ex.Message}";
            await StopAsync();
        }
    }

    private async Task HandleDapEventAsync(JsonElement evt)
    {
        var eventName = evt.TryGetProperty("event", out var e) ? e.GetString() : null;
        if (eventName == "output" && evt.TryGetProperty("body", out var body) && body.TryGetProperty("output", out var outText))
        {
            _outputList.Items.Add(outText.GetString()?.TrimEnd() ?? string.Empty);
        }
        else if (eventName == "stopped" && evt.TryGetProperty("body", out var stopBody))
        {
            _activeThreadId = stopBody.TryGetProperty("threadId", out var tid) ? tid.GetInt32() : 1;
            _statusText.Text = $"Paused on thread {_activeThreadId}";
            await RefreshStackAndVarsAsync();
        }
        else if (eventName == "terminated" || eventName == "exited")
        {
            _statusText.Text = "Debug session ended.";
        }
    }

    private async Task RefreshStackAndVarsAsync()
    {
        if (_session is null)
            return;

        _stackList.Items.Clear();
        _varsList.Items.Clear();

        var stackResp = await _session.SendRequestAsync("stackTrace", new { threadId = _activeThreadId, startFrame = 0, levels = 25 });
        if (!stackResp.TryGetProperty("body", out var sBody) || !sBody.TryGetProperty("stackFrames", out var frames))
            return;

        int? topFrameId = null;
        foreach (var f in frames.EnumerateArray())
        {
            var id = f.GetProperty("id").GetInt32();
            topFrameId ??= id;
            var name = f.GetProperty("name").GetString() ?? "";
            var line = f.TryGetProperty("line", out var l) ? l.GetInt32() : 1;
            var col = f.TryGetProperty("column", out var c) ? c.GetInt32() : 1;
            var path = f.TryGetProperty("source", out var src) && src.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
            _stackList.Items.Add(new StackFrameItem(name, path, line, col));
        }

        if (topFrameId is null)
            return;

        var scopesResp = await _session.SendRequestAsync("scopes", new { frameId = topFrameId.Value });
        if (!scopesResp.TryGetProperty("body", out var scBody) || !scBody.TryGetProperty("scopes", out var scopes))
            return;

        foreach (var sc in scopes.EnumerateArray().Take(2))
        {
            var varRef = sc.GetProperty("variablesReference").GetInt32();
            var varsResp = await _session.SendRequestAsync("variables", new { variablesReference = varRef });
            if (varsResp.TryGetProperty("body", out var vBody) && vBody.TryGetProperty("variables", out var vars))
            {
                foreach (var v in vars.EnumerateArray())
                {
                    var vName = v.GetProperty("name").GetString();
                    var vVal = v.GetProperty("value").GetString();
                    _varsList.Items.Add($"{vName} = {vVal}");
                }
            }
        }
    }

    private async Task EvaluateAsync()
    {
        if (_session is null || string.IsNullOrWhiteSpace(_evalBox.Text))
            return;
        var resp = await _session.SendRequestAsync("evaluate", new { expression = _evalBox.Text, context = "repl" });
        if (resp.TryGetProperty("body", out var body) && body.TryGetProperty("result", out var res))
            _outputList.Items.Add($"> {_evalBox.Text} => {res.GetString()}");
    }

    private async Task StopAsync()
    {
        if (_session is null)
            return;
        try { await _session.SendRequestAsync("disconnect", new { terminateDebuggee = true }); } catch { }
        _session.Dispose();
        _session = null;
    }

    private static string? FindBuiltAssembly(string csprojPath)
    {
        var dir = Path.Combine(Path.GetDirectoryName(csprojPath)!, "bin", "Debug");
        if (!Directory.Exists(dir))
            return null;
        var name = Path.GetFileNameWithoutExtension(csprojPath) + ".dll";
        return Directory.EnumerateFiles(dir, name, SearchOption.AllDirectories).FirstOrDefault();
    }

    private static string? FindNetCoreDbg()
    {
        var exe = OperatingSystem.IsWindows() ? "netcoredbg.exe" : "netcoredbg";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var cand = Path.Combine(dir.Trim('"'), exe);
            if (File.Exists(cand)) return cand;
        }
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mahakala", "tools", "netcoredbg", exe);
        return File.Exists(local) ? local : null;
    }

    private static Control WrapPane(string title, Control inner) => new Border
    {
        Background = new SolidColorBrush(Color.Parse("#AA14171F")),
        BorderBrush = new SolidColorBrush(Color.Parse("#303644")),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(6),
        Child = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Children =
            {
                new TextBlock { Text = title, FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#8D929E")), Margin = new Thickness(0, 0, 0, 4) },
                SetRow(inner, 1)
            }
        }
    };

    private static Control SetCol(Control c, int col) { Grid.SetColumn(c, col); return c; }
    private static Control SetRow(Control c, int row) { Grid.SetRow(c, row); return c; }

    private sealed record StackFrameItem(string Name, string SourcePath, int Line, int Column)
    {
        public override string ToString() => string.IsNullOrWhiteSpace(SourcePath)
            ? Name
            : $"{Name}  ({Path.GetFileName(SourcePath)}:{Line})";
    }
}

internal sealed class DapClientSession(string adapterPath, string workingDir) : IDisposable
{
    private Process? _process;
    private int _seq;
    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> _pending = [];
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();

    public event EventHandler<JsonElement>? EventReceived;

    public void Start()
    {
        _process = Process.Start(new ProcessStartInfo
        {
            FileName = adapterPath,
            Arguments = "--interpreter=vscode",
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Could not start DAP adapter.");

        _ = Task.Run(ReadLoopAsync);
    }

    public async Task<JsonElement> SendRequestAsync(string command, object arguments)
    {
        if (_process is null)
            throw new InvalidOperationException("DAP session is not running.");
        var seq = Interlocked.Increment(ref _seq);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pending) _pending[seq] = tcs;

        var payload = JsonSerializer.Serialize(new { seq, type = "request", command, arguments });
        var bytes = Encoding.UTF8.GetBytes(payload);
        var header = Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n");

        await _writeLock.WaitAsync(_cts.Token);
        try
        {
            await _process.StandardInput.BaseStream.WriteAsync(header, _cts.Token);
            await _process.StandardInput.BaseStream.WriteAsync(bytes, _cts.Token);
            await _process.StandardInput.BaseStream.FlushAsync(_cts.Token);
        }
        finally
        {
            _writeLock.Release();
        }

        return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(15), _cts.Token);
    }

    private async Task ReadLoopAsync()
    {
        if (_process is null) return;
        var stream = _process.StandardOutput.BaseStream;
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var contentLength = ReadHeaderContentLength(stream);
                if (contentLength <= 0) break;
                var buffer = new byte[contentLength];
                var read = 0;
                while (read < contentLength)
                {
                    var n = await stream.ReadAsync(buffer.AsMemory(read, contentLength - read), _cts.Token);
                    if (n <= 0) return;
                    read += n;
                }

                using var doc = JsonDocument.Parse(buffer);
                var root = doc.RootElement.Clone();
                var type = root.TryGetProperty("type", out var tp) ? tp.GetString() : null;
                if (type == "response" && root.TryGetProperty("request_seq", out var rseq))
                {
                    TaskCompletionSource<JsonElement>? tcs = null;
                    lock (_pending)
                    {
                        if (_pending.TryGetValue(rseq.GetInt32(), out tcs))
                            _pending.Remove(rseq.GetInt32());
                    }
                    tcs?.TrySetResult(root);
                }
                else if (type == "event")
                {
                    EventReceived?.Invoke(this, root);
                }
            }
        }
        catch { }
    }

    private static int ReadHeaderContentLength(Stream stream)
    {
        var sb = new StringBuilder();
        var b = new byte[1];
        while (stream.Read(b, 0, 1) == 1)
        {
            sb.Append((char)b[0]);
            if (sb.Length >= 4 && sb.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                foreach (var line in sb.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(line["Content-Length:".Length..].Trim(), out var len))
                        return len;
                }
                sb.Clear();
            }
        }
        return -1;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true); } catch { }
        _process?.Dispose();
        _cts.Dispose();
    }
}
