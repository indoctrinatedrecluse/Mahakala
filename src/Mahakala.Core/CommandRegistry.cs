using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Mahakala.Core;

public sealed record AppCommand(
    string Id,
    string Title,
    string Category,
    string? Shortcut,
    string? Description,
    Func<Task> ExecuteAsync,
    Func<bool>? CanExecute = null);

public sealed class CommandRegistry
{
    private readonly Dictionary<string, AppCommand> _commands = new(StringComparer.OrdinalIgnoreCase);

    public event EventHandler? Changed;

    public void Register(AppCommand command)
    {
        _commands[command.Id] = command;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Unregister(string id)
    {
        if (_commands.Remove(id))
            Changed?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<AppCommand> GetAll() =>
        _commands.Values
            .OrderBy(c => c.Category, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public IReadOnlyList<AppCommand> Search(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return GetAll();

        var trimmed = query.Trim();
        return _commands.Values
            .Select(c => (Command: c, Score: ScoreMatch(c, trimmed)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Command.Title, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Command)
            .ToArray();
    }

    public async Task<bool> TryExecuteAsync(string id)
    {
        if (!_commands.TryGetValue(id, out var command))
            return false;
        if (command.CanExecute is not null && !command.CanExecute())
            return false;
        await command.ExecuteAsync();
        return true;
    }

    private static int ScoreMatch(AppCommand command, string query)
    {
        var fullText = $"{command.Category}: {command.Title}";
        if (command.Title.Equals(query, StringComparison.OrdinalIgnoreCase))
            return 1000;
        if (command.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            return 800;
        if (fullText.Contains(query, StringComparison.OrdinalIgnoreCase))
            return 600;
        if (command.Description is not null && command.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
            return 400;

        // Subsequence fuzzy match on fullText
        var qi = 0;
        for (var i = 0; i < fullText.Length && qi < query.Length; i++)
        {
            if (char.ToLowerInvariant(fullText[i]) == char.ToLowerInvariant(query[qi]))
                qi++;
        }
        return qi == query.Length ? 200 : 0;
    }
}
