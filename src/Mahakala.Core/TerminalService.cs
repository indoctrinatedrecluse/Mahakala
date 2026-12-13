using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Mahakala.Core;

public sealed record TerminalProfile(
    string Id,
    string Name,
    string ExecutablePath,
    IReadOnlyList<string> Arguments,
    bool IsCygwin = false);

public interface ITerminalSession : IAsyncDisposable
{
    event EventHandler<string>? OutputReceived;
    event EventHandler<int>? Exited;
    Task WriteAsync(string text, CancellationToken ct = default);
    void Resize(short cols, short rows);
}

public static class TerminalProfileDetector
{
    public static IReadOnlyList<TerminalProfile> DetectProfiles()
    {
        var profiles = new List<TerminalProfile>();
        if (OperatingSystem.IsWindows())
        {
            if (FindOnPath("pwsh.exe") is { } pwsh)
                profiles.Add(new TerminalProfile("pwsh", "PowerShell 7", pwsh, ["-NoLogo"]));

            if (FindOnPath("powershell.exe") is { } winPs)
                profiles.Add(new TerminalProfile("powershell", "Windows PowerShell", winPs, ["-NoLogo"]));

            if (FindOnPath("cmd.exe") is { } cmd)
                profiles.Add(new TerminalProfile("cmd", "Command Prompt", cmd, []));

            foreach (var cygwin in new[] { @"C:\cygwin64\bin\bash.exe", @"C:\cygwin\bin\bash.exe" })
            {
                if (File.Exists(cygwin))
                {
                    profiles.Add(new TerminalProfile("cygwin", "Cygwin Bash", cygwin, ["--login", "-i"], IsCygwin: true));
                    break;
                }
            }

            foreach (var gitBash in new[]
            {
                @"C:\Program Files\Git\bin\bash.exe",
                @"C:\Program Files (x86)\Git\bin\bash.exe"
            })
            {
                if (File.Exists(gitBash))
                {
                    profiles.Add(new TerminalProfile("git-bash", "Git Bash", gitBash, ["--login", "-i"]));
                    break;
                }
            }

            if (FindOnPath("wsl.exe") is { } wsl)
                profiles.Add(new TerminalProfile("wsl", "WSL", wsl, []));
        }
        else
        {
            foreach (var (id, name, path) in new[]
            {
                ("zsh", "Zsh", "/bin/zsh"),
                ("bash", "Bash", "/bin/bash"),
                ("sh", "Shell", "/bin/sh")
            })
            {
                if (File.Exists(path))
                    profiles.Add(new TerminalProfile(id, name, path, ["-i"]));
            }
        }
        return profiles;
    }

    public static ITerminalSession StartSession(TerminalProfile profile, string workingDirectory, short cols, short rows, IAppLogger logger)
    {
        if (OperatingSystem.IsWindows())
            return new ConPtyTerminalSession(profile, workingDirectory, cols, rows, logger);
        return new PipeTerminalSession(profile, workingDirectory, logger);
    }

    private static string? FindOnPath(string executableName)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(dir.Trim('"'), executableName);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }
}

public sealed class ConPtyTerminalSession : ITerminalSession
{
    private const uint ProcThreadAttributePseudoconsole = 0x00020016;
    private const uint ExtendedStartupinfoPresent = 0x00080000;
    private const uint CreateUnicodeEnvironment = 0x00000400;

    private readonly IAppLogger _logger;
    private readonly CancellationTokenSource _cts = new();
    private readonly SafeFileHandle _ptyInWrite;
    private readonly SafeFileHandle _ptyOutRead;
    private readonly FileStream _writerStream;
    private readonly FileStream _readerStream;
    private IntPtr _hPc;
    private IntPtr _hProcess;
    private IntPtr _hThread;
    private IntPtr _attributeList;
    private int _disposed;

    public ConPtyTerminalSession(TerminalProfile profile, string workingDirectory, short cols, short rows, IAppLogger logger)
    {
        _logger = logger;
        if (!Directory.Exists(workingDirectory))
            workingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var secAttrs = new SecurityAttributes { nLength = Marshal.SizeOf<SecurityAttributes>(), bInheritHandle = 0 };
        if (!CreatePipe(out var ptyInRead, out _ptyInWrite, ref secAttrs, 0) ||
            !CreatePipe(out _ptyOutRead, out var ptyOutWrite, ref secAttrs, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to create ConPTY pipes.");
        }

        try
        {
            var size = new Coord(Math.Max((short)20, cols), Math.Max((short)5, rows));
            var hr = CreatePseudoConsole(size, ptyInRead, ptyOutWrite, 0, out _hPc);
            if (hr != 0)
                throw new Win32Exception(hr, $"CreatePseudoConsole failed with HRESULT 0x{hr:X8}.");

            ptyInRead.Dispose();
            ptyOutWrite.Dispose();

            var attrSize = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref attrSize);
            _attributeList = Marshal.AllocHGlobal(attrSize);
            if (!InitializeProcThreadAttributeList(_attributeList, 1, 0, ref attrSize))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "InitializeProcThreadAttributeList failed.");

            if (!UpdateProcThreadAttribute(_attributeList, 0, (IntPtr)ProcThreadAttributePseudoconsole,
                    _hPc, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "UpdateProcThreadAttribute failed.");
            }

            var startupInfo = new StartupInfoEx
            {
                StartupInfo = new StartupInfo
                {
                    cb = Marshal.SizeOf<StartupInfoEx>(),
                    dwFlags = 0x00000100 // STARTF_USESTDHANDLES: prevent inheriting parent's redirected pipes
                },
                lpAttributeList = _attributeList
            };

            var commandLine = new StringBuilder(BuildCommandLine(profile.ExecutablePath, profile.Arguments));
            var envBlock = profile.IsCygwin ? BuildEnvironmentBlock(("CHERE_INVOKING", "1"), ("TERM", "xterm-256color")) : IntPtr.Zero;

            try
            {
                var flags = ExtendedStartupinfoPresent | (envBlock != IntPtr.Zero ? CreateUnicodeEnvironment : 0);
                if (!CreateProcessW(
                        null,
                        commandLine,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        false,
                        flags,
                        envBlock,
                        workingDirectory,
                        ref startupInfo,
                        out var processInfo))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), $"Failed to start '{profile.Name}'.");
                }

                _hProcess = processInfo.hProcess;
                _hThread = processInfo.hThread;
            }
            finally
            {
                if (envBlock != IntPtr.Zero)
                    Marshal.FreeHGlobal(envBlock);
            }

            _writerStream = new FileStream(_ptyInWrite, FileAccess.Write, 4096, isAsync: false);
            _readerStream = new FileStream(_ptyOutRead, FileAccess.Read, 4096, isAsync: false);

            _ = Task.Run(ReadOutputLoopAsync);
            _ = Task.Run(WaitForExitLoop);
            _logger.Log(LogLevel.Info, "ConPTY", $"Started '{profile.Name}' in '{workingDirectory}'.");
        }
        catch
        {
            ptyInRead.Dispose();
            ptyOutWrite.Dispose();
            CleanupHandles();
            throw;
        }
    }

    public event EventHandler<string>? OutputReceived;
    public event EventHandler<int>? Exited;

    public async Task WriteAsync(string text, CancellationToken ct = default)
    {
        if (Volatile.Read(ref _disposed) != 0 || string.IsNullOrEmpty(text))
            return;
        var bytes = Encoding.UTF8.GetBytes(text);
        await _writerStream.WriteAsync(bytes, ct);
        await _writerStream.FlushAsync(ct);
    }

    public void Resize(short cols, short rows)
    {
        if (Volatile.Read(ref _disposed) != 0 || _hPc == IntPtr.Zero)
            return;
        var safeCols = Math.Max((short)20, cols);
        var safeRows = Math.Max((short)5, rows);
        ResizePseudoConsole(_hPc, new Coord(safeCols, safeRows));
    }

    private async Task ReadOutputLoopAsync()
    {
        var buffer = new byte[4096];
        var decoder = Encoding.UTF8.GetDecoder();
        var charBuffer = new char[4096];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var read = await _readerStream.ReadAsync(buffer.AsMemory(), _cts.Token);
                if (read <= 0)
                    break;
                var charCount = decoder.GetChars(buffer, 0, read, charBuffer, 0, flush: false);
                if (charCount > 0)
                    OutputReceived?.Invoke(this, new string(charBuffer, 0, charCount));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Warning, "ConPTY", $"Output stream ended: {ex.Message}");
        }
    }

    private void WaitForExitLoop()
    {
        if (_hProcess == IntPtr.Zero)
            return;
        WaitForSingleObject(_hProcess, uint.MaxValue);
        GetExitCodeProcess(_hProcess, out var exitCode);
        Exited?.Invoke(this, unchecked((int)exitCode));
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return ValueTask.CompletedTask;

        _cts.Cancel();
        CleanupHandles();
        _cts.Dispose();
        return ValueTask.CompletedTask;
    }

    private void CleanupHandles()
    {
        try { _writerStream?.Dispose(); } catch { }
        try { _readerStream?.Dispose(); } catch { }
        try { _ptyInWrite?.Dispose(); } catch { }
        try { _ptyOutRead?.Dispose(); } catch { }

        if (_hPc != IntPtr.Zero)
        {
            ClosePseudoConsole(_hPc);
            _hPc = IntPtr.Zero;
        }
        if (_attributeList != IntPtr.Zero)
        {
            DeleteProcThreadAttributeList(_attributeList);
            Marshal.FreeHGlobal(_attributeList);
            _attributeList = IntPtr.Zero;
        }
        if (_hProcess != IntPtr.Zero)
        {
            TerminateProcess(_hProcess, 0);
            CloseHandle(_hProcess);
            _hProcess = IntPtr.Zero;
        }
        if (_hThread != IntPtr.Zero)
        {
            CloseHandle(_hThread);
            _hThread = IntPtr.Zero;
        }
    }

    private static string BuildCommandLine(string exe, IReadOnlyList<string> args)
    {
        var sb = new StringBuilder();
        sb.Append('"').Append(exe).Append('"');
        foreach (var arg in args)
        {
            sb.Append(' ');
            if (arg.Contains(' '))
                sb.Append('"').Append(arg).Append('"');
            else
                sb.Append(arg);
        }
        return sb.ToString();
    }

    private static IntPtr BuildEnvironmentBlock(params (string Key, string Value)[] overrides)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string k && entry.Value is string v)
                env[k] = v;
        }
        foreach (var (k, v) in overrides)
            env[k] = v;

        var sb = new StringBuilder();
        foreach (var kv in env)
            sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        sb.Append('\0');

        var bytes = Encoding.Unicode.GetBytes(sb.ToString());
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return ptr;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Coord(short x, short y)
    {
        public short X = x;
        public short Y = y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public int bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int CreatePseudoConsole(Coord size, SafeFileHandle hInput, SafeFileHandle hOutput, uint dwFlags, out IntPtr phPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern int ResizePseudoConsole(IntPtr hPC, Coord size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void ClosePseudoConsole(IntPtr hPC);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe, ref SecurityAttributes lpPipeAttributes, int nSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string? lpApplicationName, StringBuilder lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string? lpCurrentDirectory, ref StartupInfoEx lpStartupInfo, out ProcessInformation lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}

internal sealed class PipeTerminalSession : ITerminalSession
{
    private readonly Process _process;
    private readonly CancellationTokenSource _cts = new();

    public PipeTerminalSession(TerminalProfile profile, string workingDirectory, IAppLogger logger)
    {
        var psi = new ProcessStartInfo
        {
            FileName = profile.ExecutablePath,
            WorkingDirectory = Directory.Exists(workingDirectory) ? workingDirectory : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in profile.Arguments)
            psi.ArgumentList.Add(arg);

        _process = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {profile.Name}.");
        _process.EnableRaisingEvents = true;
        _process.Exited += (_, _) => Exited?.Invoke(this, _process.ExitCode);
        _ = Task.Run(() => PumpAsync(_process.StandardOutput));
        _ = Task.Run(() => PumpAsync(_process.StandardError));
        logger.Log(LogLevel.Info, "Terminal", $"Started pipe session for '{profile.Name}'.");
    }

    public event EventHandler<string>? OutputReceived;
    public event EventHandler<int>? Exited;

    public async Task WriteAsync(string text, CancellationToken ct = default)
    {
        await _process.StandardInput.WriteAsync(text.AsMemory(), ct);
        await _process.StandardInput.FlushAsync(ct);
    }

    public void Resize(short cols, short rows) { }

    private async Task PumpAsync(StreamReader reader)
    {
        var buffer = new char[1024];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var read = await reader.ReadAsync(buffer, _cts.Token);
                if (read <= 0)
                    break;
                OutputReceived?.Invoke(this, new string(buffer, 0, read));
            }
        }
        catch { }
    }

    public ValueTask DisposeAsync()
    {
        _cts.Cancel();
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
        _process.Dispose();
        _cts.Dispose();
        return ValueTask.CompletedTask;
    }
}
