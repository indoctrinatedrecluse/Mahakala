using System.Threading;
using System.Threading.Tasks;
using Mahakala.Contracts;

namespace Mahakala.Extensions.Antigravity;

public sealed class AntigravityExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;

        context.RegisterPanel(new PanelContribution(
            "AntigravityChat",
            "Antigravity (ACP)",
            "Bottom",
            host =>
            {
                var backend = new AgyAcpBackend(context.ProcessRunner, host, context.Logger);
                return new AntigravityPanel(backend, host);
            }));

        context.Logger.Info("Antigravity (agy acp) extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Antigravity (agy acp) extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}
