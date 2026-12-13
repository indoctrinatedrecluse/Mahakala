using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Mahakala.AI.Shared;

/// <summary>
/// Workspace-specific chat persistence with strict per-chat truncation and query-context token/char budgeting.
/// </summary>
public sealed class ChatHistoryStore
{
    public const int MaxMessagesPerChat = 40;
    public const int MaxCharsPerChat = 120_000;
    public const int MaxContextTurns = 6;
    public const int MaxContextChars = 12_000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _relativeBaseFolder;
    private string _workspaceKey = "global";

    public ChatHistoryStore(string relativeBaseFolder)
    {
        _relativeBaseFolder = relativeBaseFolder;
    }

    public string WorkspaceKey => _workspaceKey;

    public void SetWorkspace(string? workspaceRoot)
    {
        _workspaceKey = ComputeWorkspaceKey(workspaceRoot);
    }

    public string GetWorkspaceDirectory()
    {
        var baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            _relativeBaseFolder,
            _workspaceKey);
        Directory.CreateDirectory(baseDir);
        return baseDir;
    }

    public ChatSessionRecord LoadLatestOrCreate()
    {
        var dir = GetWorkspaceDirectory();
        var latest = Directory.EnumerateFiles(dir, "*.json")
            .Select(LoadFileSafe)
            .Where(s => s is not null && !s.IsArchived)
            .OrderByDescending(s => s!.UpdatedAt)
            .FirstOrDefault();

        if (latest is not null)
            return latest;

        var any = Directory.EnumerateFiles(dir, "*.json")
            .Select(LoadFileSafe)
            .Where(s => s is not null)
            .OrderByDescending(s => s!.UpdatedAt)
            .FirstOrDefault();

        if (any is not null)
        {
            any.IsArchived = false;
            Save(any);
            return any;
        }

        return CreateNewSession();
    }

    public ChatSessionRecord CreateNewSession()
    {
        var session = new ChatSessionRecord
        {
            WorkspaceKey = _workspaceKey,
            Title = "New Chat"
        };
        Save(session);
        return session;
    }

    public ChatSessionRecord ArchiveAndCreateNew(ChatSessionRecord current)
    {
        if (current.Messages.Count > 0)
        {
            current.IsArchived = true;
            Save(current);
        }
        else
        {
            Delete(current.ChatId);
        }
        return CreateNewSession();
    }

    public void Save(ChatSessionRecord session)
    {
        EnforceStrictLengthBounds(session);
        session.UpdatedAt = DateTimeOffset.Now;
        if (session.Title == "New Chat")
        {
            var firstUser = session.Messages.FirstOrDefault(m => m.Role == ChatRole.User)?.Content;
            if (!string.IsNullOrWhiteSpace(firstUser))
            {
                var singleLine = firstUser.Replace('\r', ' ').Replace('\n', ' ').Trim();
                session.Title = singleLine.Length > 48 ? singleLine[..48] + "..." : singleLine;
            }
        }

        var path = GetSessionPath(session.ChatId);
        File.WriteAllText(path, JsonSerializer.Serialize(session, JsonOptions));
    }

    public IReadOnlyList<ChatSummaryItem> ListArchivedChats()
    {
        var dir = GetWorkspaceDirectory();
        return Directory.EnumerateFiles(dir, "*.json")
            .Select(LoadFileSafe)
            .Where(s => s is not null && s.IsArchived && s.Messages.Count > 0)
            .OrderByDescending(s => s!.UpdatedAt)
            .Select(s => new ChatSummaryItem(s!.ChatId, s.Title, s.UpdatedAt, s.Messages.Count, s.IsArchived))
            .ToArray();
    }

    public ChatSessionRecord? ReopenChat(string chatId)
    {
        var session = LoadFileSafe(GetSessionPath(chatId));
        if (session is null)
            return null;
        session.IsArchived = false;
        Save(session);
        return session;
    }

    public void Delete(string chatId)
    {
        var path = GetSessionPath(chatId);
        if (File.Exists(path))
            File.Delete(path);
    }

    /// <summary>
    /// Selects a strictly bounded slice of recent history for LLM query context.
    /// </summary>
    public static IReadOnlyList<ChatMessageRecord> BuildContextSlice(ChatSessionRecord session)
    {
        var result = new List<ChatMessageRecord>();
        var totalChars = 0;
        foreach (var msg in session.Messages.TakeLast(MaxContextTurns).Reverse())
        {
            var len = msg.Content.Length;
            if (totalChars + len > MaxContextChars && result.Count > 0)
                break;
            totalChars += len;
            result.Insert(0, msg);
        }
        return result;
    }

    private static void EnforceStrictLengthBounds(ChatSessionRecord session)
    {
        while (session.Messages.Count > MaxMessagesPerChat || TotalChars(session.Messages) > MaxCharsPerChat)
        {
            if (session.Messages.Count <= 2)
                break;
            var removeCount = Math.Max(1, session.Messages.Count / 2);
            session.Messages.RemoveRange(0, removeCount);
        }
    }

    private static int TotalChars(IReadOnlyList<ChatMessageRecord> messages) =>
        messages.Sum(m => m.Content.Length + (m.Reasoning?.Length ?? 0));

    private string GetSessionPath(string chatId) =>
        Path.Combine(GetWorkspaceDirectory(), $"{chatId}.json");

    private static ChatSessionRecord? LoadFileSafe(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            return JsonSerializer.Deserialize<ChatSessionRecord>(File.ReadAllText(path), JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static string ComputeWorkspaceKey(string? workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
            return "global";
        var full = Path.GetFullPath(workspaceRoot);
        var name = new string(Path.GetFileName(full).Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray());
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full.ToLowerInvariant())))[..8].ToLowerInvariant();
        return $"{name}-{hash}";
    }
}
