using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Mahakala.AI.Shared;
using Mahakala.Contracts;

namespace Mahakala.Extensions.ByokChat;

public sealed class ByokChatExtension : IMahakalaExtension
{
    private IExtensionContext? _context;
    private ProviderConfigStore? _store;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        _store = new ProviderConfigStore();

        context.RegisterCommand(new CommandContribution(
            "tools.byokKeys",
            "AI API Keys & Endpoints...",
            "Tools",
            null,
            "Configure BYOK API keys, custom endpoints, and test provider connections",
            _ => OpenKeyManagerAsync()));

        context.RegisterPanel(new PanelContribution(
            "ByokChat",
            "AI Chat (BYOK)",
            "Bottom",
            host =>
            {
                var backend = new ByokChatBackend(_store, context.ProcessRunner, host);
                var history = new ChatHistoryStore(Path.Combine("Mahakala", ".AIChat"));
                var keysBtn = new Button
                {
                    Content = "API Keys",
                    FontSize = 11,
                    Padding = new Thickness(10, 4),
                    CornerRadius = new CornerRadius(10)
                };
                keysBtn.Click += async (_, _) => await OpenKeyManagerAsync();

                var panel = new AiChatPanelControl(backend, history, host, keysBtn);
                _store.Updated += (_, _) => panel.RefreshModels();
                return panel;
            }));

        context.Logger.Info("BYOK AI Chat extension activated.");
        return ValueTask.CompletedTask;
    }

    private async Task OpenKeyManagerAsync()
    {
        if (_store is null)
            return;
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            var modal = new ApiKeyManagerWindow(_store);
            await modal.ShowDialog(owner);
        }
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("BYOK AI Chat extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}
