using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mahakala.Contracts;
using ProcessOutputLine = Mahakala.Contracts.ProcessOutputLine;

namespace Mahakala.Core;

public sealed class ProcessRunner : IProcessRunner
{
    public async Task<ProcessResult> RunAsync(
        ProcessRequest request,
        IProgress<ProcessOutputLine>? output = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(request.ExecutablePath))
            throw new FileNotFoundException("The requested executable was not found.", request.ExecutablePath);

        var startInfo = CreateStartInfo(request);
        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        if (!process.Start())
            throw new InvalidOperationException($"Could not start '{request.ExecutablePath}'.");

        var stdoutTask = PumpAsync(process.StandardOutput, stdout, false, output, cancellationToken);
        var stderrTask = PumpAsync(process.StandardError, stderr, true, output, cancellationToken);
        if (request.StandardInput is not null)
        {
            await process.StandardInput.WriteAsync(request.StandardInput.AsMemory(), cancellationToken);
        }
        process.StandardInput.Close();

        try
        {
            await process.WaitForExitAsync(cancellationToken);
            await Task.WhenAll(stdoutTask, stderrTask);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best-effort process cleanup on cancellation.
            }
            throw;
        }
        return new ProcessResult(process.ExitCode, stdout.ToString(), stderr.ToString());
    }

    private static ProcessStartInfo CreateStartInfo(ProcessRequest request)
    {
        var isBatchFile = OperatingSystem.IsWindows()
            && (request.ExecutablePath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                || request.ExecutablePath.EndsWith(".bat", StringComparison.OrdinalIgnoreCase));
        var info = new ProcessStartInfo
        {
            FileName = isBatchFile
                ? Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe"
                : request.ExecutablePath,
            WorkingDirectory = request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        if (isBatchFile)
        {
            info.Arguments = $"/d /s /c \"{BuildCommandLine(request)}\"";
        }
        else
        {
            foreach (var argument in request.Arguments)
                info.ArgumentList.Add(argument);
        }

        if (request.Environment is not null)
        {
            foreach (var pair in request.Environment)
                info.Environment[pair.Key] = pair.Value;
        }

        return info;
    }

    private static string BuildCommandLine(ProcessRequest request)
    {
        var command = new StringBuilder("\"").Append(request.ExecutablePath).Append('\"');
        foreach (var argument in request.Arguments)
        {
            command.Append(' ').Append('"').Append(argument.Replace("\"", "\\\"", StringComparison.Ordinal)).Append('"');
        }
        return command.ToString();
    }

    private static async Task PumpAsync(
        StreamReader reader,
        StringBuilder aggregate,
        bool isError,
        IProgress<ProcessOutputLine>? output,
        CancellationToken cancellationToken)
    {
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            aggregate.AppendLine(line);
            output?.Report(new ProcessOutputLine(isError, line));
        }
    }
}
