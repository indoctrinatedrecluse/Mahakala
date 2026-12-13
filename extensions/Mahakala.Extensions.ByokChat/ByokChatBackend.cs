using System;
using System.ClientModel;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mahakala.AI.Shared;
using Mahakala.Contracts;
using Microsoft.Extensions.AI;
using OpenAI;
using ChatRole = Microsoft.Extensions.AI.ChatRole;

namespace Mahakala.Extensions.ByokChat;

internal sealed class ByokChatBackend : IAiChatBackend
{
    private static readonly HttpClient WebHttp = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly ProviderConfigStore _store;
    private readonly IProcessRunner _processRunner;
    private readonly IWorkspaceHostContext _host;

    public ByokChatBackend(
        ProviderConfigStore store,
        IProcessRunner processRunner,
        IWorkspaceHostContext host)
    {
        _store = store;
        _processRunner = processRunner;
        _host = host;
        SelectedModel = GetAvailableModels().FirstOrDefault() ?? string.Empty;
    }

    public string BackendTitle => "BYOK AI Chat";
    public string AutonomousModeLabel => "YOLO";
    public string SelectedModel { get; set; }

    public IReadOnlyList<string> GetAvailableModels() => _store.BuildModelPickerEntries();

    public async Task SendTurnAsync(
        string userPrompt,
        string resolvedContextBlock,
        IReadOnlyList<ChatMessageRecord> contextHistory,
        AiOperationMode mode,
        ChatStreamCallbacks callbacks,
        CancellationToken cancellationToken)
    {
        var parsed = _store.ParseModelSelection(SelectedModel);
        if (parsed is null)
            throw new InvalidOperationException("Select a valid model or configure a provider in API Keys.");

        var (provider, modelId) = parsed.Value;
        if (provider.Kind != ByokProviderKind.Ollama && string.IsNullOrWhiteSpace(provider.ApiKey))
            throw new InvalidOperationException($"No API key configured for {provider.DisplayName}. Click 'API Keys' to add one.");

        using var baseClient = CreateBaseClient(provider, modelId);
        using var chatClient = new ChatClientBuilder(baseClient)
            .UseFunctionInvocation()
            .Build();

        var tools = BuildTools(mode, callbacks, cancellationToken);
        var options = new ChatOptions
        {
            ModelId = modelId,
            Tools = tools
        };

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System,
                "You are Mahakala's AI coding assistant. Always format your responses in clean Markdown (headings, bullet lists, and fenced code blocks with language tags). " +
                "Use the provided workspace tools to inspect or edit files when needed.")
        };

        foreach (var hist in contextHistory)
        {
            var role = hist.Role == Mahakala.AI.Shared.ChatRole.User ? ChatRole.User : ChatRole.Assistant;
            if (!string.IsNullOrWhiteSpace(hist.Content))
                messages.Add(new ChatMessage(role, hist.Content));
        }

        var fullUserPrompt = string.IsNullOrWhiteSpace(resolvedContextBlock)
            ? userPrompt
            : $"{userPrompt}\n\n<workspace_context>\n{resolvedContextBlock}\n</workspace_context>";
        messages.Add(new ChatMessage(ChatRole.User, fullUserPrompt));

        await foreach (var update in chatClient.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            foreach (var content in update.Contents)
            {
                if (content is TextReasoningContent reasoning && !string.IsNullOrEmpty(reasoning.Text))
                    callbacks.OnReasoningDelta(reasoning.Text);
                else if (content is TextContent text && !string.IsNullOrEmpty(text.Text))
                    callbacks.OnTextDelta(text.Text);
            }
        }
    }

    private IChatClient CreateBaseClient(ProviderConfigEntry provider, string modelId)
    {
        var endpoint = string.IsNullOrWhiteSpace(provider.EndpointUrl) ? provider.DefaultEndpoint : provider.EndpointUrl;

        if (provider.Kind == ByokProviderKind.Anthropic)
        {
            var anthropic = new Anthropic.AnthropicClient(new Anthropic.Core.ClientOptions
            {
                ApiKey = provider.ApiKey,
                BaseUrl = endpoint
            });
            return anthropic.AsIChatClient(modelId);
        }

        if (provider.Kind == ByokProviderKind.Gemini)
        {
            return new GeminiChatClientAdapter(provider.ApiKey, modelId);
        }

        var key = string.IsNullOrWhiteSpace(provider.ApiKey) ? "ollama" : provider.ApiKey;
        var openAi = new OpenAIClient(new ApiKeyCredential(key), new OpenAIClientOptions { Endpoint = new Uri(endpoint) });
        return openAi.GetChatClient(modelId).AsIChatClient();
    }

    private IList<AITool> BuildTools(AiOperationMode mode, ChatStreamCallbacks callbacks, CancellationToken ct)
    {
        string ResolvePath(string path)
        {
            if (Path.IsPathRooted(path) || string.IsNullOrWhiteSpace(_host.WorkspaceRoot))
                return Path.GetFullPath(path);
            return Path.GetFullPath(Path.Combine(_host.WorkspaceRoot, path));
        }

        var readTool = AIFunctionFactory.Create(
            ([Description("Relative or absolute path of the file to read.")] string path) =>
            {
                var full = ResolvePath(path);
                if (!File.Exists(full))
                {
                    callbacks.OnToolEvent(new ToolInvocationRecord(Guid.NewGuid().ToString("N"), "read", $"Read {path} (missing)", full, false));
                    return $"Error: File not found: {full}";
                }
                var content = File.ReadAllText(full);
                callbacks.OnToolEvent(new ToolInvocationRecord(Guid.NewGuid().ToString("N"), "read", $"Read {Path.GetFileName(full)}", full, true));
                return content.Length > 24_000 ? content[..24_000] + "\n... (truncated)" : content;
            },
            "read_file",
            "Read the contents of a file in the workspace.");

        var listTool = AIFunctionFactory.Create(
            ([Description("Directory path (empty for workspace root).")] string directory) =>
            {
                var dir = string.IsNullOrWhiteSpace(directory) ? (_host.WorkspaceRoot ?? Environment.CurrentDirectory) : ResolvePath(directory);
                if (!Directory.Exists(dir))
                    return $"Directory not found: {dir}";
                var entries = Directory.EnumerateFileSystemEntries(dir)
                    .Take(100)
                    .Select(p => Path.GetRelativePath(dir, p))
                    .ToArray();
                callbacks.OnToolEvent(new ToolInvocationRecord(Guid.NewGuid().ToString("N"), "read", $"List {Path.GetFileName(dir)}", dir, true));
                return string.Join("\n", entries);
            },
            "list_files",
            "List files and subdirectories in a directory.");

        var writeTool = AIFunctionFactory.Create(
            async ([Description("File path to write.")] string path, [Description("Full new file contents.")] string content) =>
            {
                var full = ResolvePath(path);
                var before = File.Exists(full) ? await File.ReadAllTextAsync(full, ct) : string.Empty;
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await File.WriteAllTextAsync(full, content, ct);
                await _host.RefreshWorkspaceAsync();

                callbacks.OnToolEvent(new ToolInvocationRecord(
                    Guid.NewGuid().ToString("N"),
                    "write",
                    $"Wrote {Path.GetFileName(full)}",
                    full,
                    true,
                    new FileDiffPayload(full, before, content)));
                return $"Wrote {content.Length} chars to {full}";
            },
            "write_file",
            "Create or overwrite a file in the workspace.");

        var cmdTool = AIFunctionFactory.Create(
            async ([Description("Shell command to run in the workspace.")] string command) =>
            {
                if (mode != AiOperationMode.Autonomous)
                {
                    var ok = await callbacks.RequestApprovalAsync("Run Shell Command", command);
                    if (!ok)
                    {
                        callbacks.OnToolEvent(new ToolInvocationRecord(Guid.NewGuid().ToString("N"), "command", $"Denied: {command}", command, false));
                        return "Command execution was denied by the user.";
                    }
                }

                var cwd = _host.WorkspaceRoot ?? Environment.CurrentDirectory;
                var shell = OperatingSystem.IsWindows()
                    ? Path.Combine(Environment.SystemDirectory, "cmd.exe")
                    : "/bin/sh";
                var args = OperatingSystem.IsWindows() ? new[] { "/c", command } : new[] { "-c", command };
                var res = await _processRunner.RunAsync(new ProcessRequest(shell, args, cwd), cancellationToken: ct);
                var output = string.IsNullOrWhiteSpace(res.StandardOutput) ? res.StandardError : res.StandardOutput;
                callbacks.OnToolEvent(new ToolInvocationRecord(
                    Guid.NewGuid().ToString("N"),
                    "command",
                    $"$ {command} (exit {res.ExitCode})",
                    output,
                    res.ExitCode == 0));
                return $"ExitCode: {res.ExitCode}\n{output}";
            },
            "run_command",
            "Execute a shell command in the workspace.");

        var webTool = AIFunctionFactory.Create(
            async ([Description("Web search query.")] string query) =>
            {
                if (mode != AiOperationMode.Autonomous)
                {
                    var ok = await callbacks.RequestApprovalAsync("Web Search", query);
                    if (!ok)
                    {
                        callbacks.OnToolEvent(new ToolInvocationRecord(Guid.NewGuid().ToString("N"), "search", $"Denied web search: {query}", query, false));
                        return "Web search was denied by the user.";
                    }
                }

                var url = $"https://api.duckduckgo.com/?q={Uri.EscapeDataString(query)}&format=json&no_html=1";
                var json = await WebHttp.GetStringAsync(url, ct);
                callbacks.OnToolEvent(new ToolInvocationRecord(Guid.NewGuid().ToString("N"), "search", $"Web search: {query}", url, true));
                return json.Length > 8000 ? json[..8000] : json;
            },
            "web_search",
            "Search the web for documentation or technical references.");

        return [readTool, listTool, writeTool, cmdTool, webTool];
    }

    private sealed class GeminiChatClientAdapter(string apiKey, string modelId) : IChatClient
    {
        private readonly Google.GenAI.Client _client = new(apiKey: apiKey);

        public ChatClientMetadata Metadata => new("Google.GenAI", null, modelId);

        public async Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var prompt = string.Join("\n\n", messages.Select(m => $"{m.Role}: {m.Text}"));
            var response = await _client.Models.GenerateContentAsync(
                model: options?.ModelId ?? modelId,
                contents: prompt);
            var text = response.Candidates?.FirstOrDefault()?.Content?.Parts?
                .Select(p => p.Text)
                .FirstOrDefault(t => !string.IsNullOrEmpty(t)) ?? string.Empty;
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, text));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var prompt = string.Join("\n\n", messages.Select(m => $"{m.Role}: {m.Text}"));
            await foreach (var chunk in _client.Models.GenerateContentStreamAsync(
                               model: options?.ModelId ?? modelId,
                               contents: prompt))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var text = chunk.Candidates?.FirstOrDefault()?.Content?.Parts?
                    .Select(p => p.Text)
                    .FirstOrDefault(t => !string.IsNullOrEmpty(t));
                if (!string.IsNullOrEmpty(text))
                    yield return new ChatResponseUpdate(ChatRole.Assistant, text);
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
