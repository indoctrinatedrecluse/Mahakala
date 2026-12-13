using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Mahakala.AI.Shared;

public enum AiOperationMode
{
    Default,
    Autonomous // YOLO for BYOK, Turbo for Antigravity
}

public enum ChatRole
{
    User,
    Assistant
}

public sealed record FileDiffPayload(
    string FilePath,
    string BeforeContent,
    string AfterContent);

public sealed record ToolInvocationRecord(
    string Id,
    string Kind, // "write" | "command" | "read" | "search"
    string Title,
    string Details,
    bool Succeeded,
    FileDiffPayload? Diff = null);

public sealed class ChatMessageRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ChatRole Role { get; set; }
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
    public string Content { get; set; } = string.Empty;
    public string? Reasoning { get; set; }
    public List<ToolInvocationRecord> ToolCalls { get; set; } = [];
}

public sealed class ChatSessionRecord
{
    public string ChatId { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "New Chat";
    public string WorkspaceKey { get; set; } = "global";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    public bool IsArchived { get; set; }
    public List<ChatMessageRecord> Messages { get; set; } = [];
}

public sealed record ChatSummaryItem(
    string ChatId,
    string Title,
    DateTimeOffset UpdatedAt,
    int MessageCount,
    bool IsArchived);

public sealed class ChatStreamCallbacks
{
    public required Action<string> OnReasoningDelta { get; init; }
    public required Action<string> OnTextDelta { get; init; }
    public required Action<ToolInvocationRecord> OnToolEvent { get; init; }
    public required Func<string, string, Task<bool>> RequestApprovalAsync { get; init; }
}

public interface IAiChatBackend
{
    string BackendTitle { get; }
    string AutonomousModeLabel { get; } // "YOLO" or "Turbo"
    IReadOnlyList<string> GetAvailableModels();
    string SelectedModel { get; set; }

    Task SendTurnAsync(
        string userPrompt,
        string resolvedContextBlock,
        IReadOnlyList<ChatMessageRecord> contextHistory,
        AiOperationMode mode,
        ChatStreamCallbacks callbacks,
        CancellationToken cancellationToken);
}
