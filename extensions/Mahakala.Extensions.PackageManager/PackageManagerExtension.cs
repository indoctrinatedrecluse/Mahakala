using System;
using System.Threading;
using System.Threading.Tasks;
using Mahakala.Contracts;

namespace Mahakala.Extensions.PackageManager;

public sealed class PackageManagerExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;

        context.RegisterPanel(new PanelContribution(
            "PackageManager",
            "Package Manager",
            "Bottom",
            host => new PackageManagerPanel(context.CompilerResolver, context.ProcessRunner, context.Logger, host)));

        context.Logger.Info("Package Finder & Installer extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Package Finder & Installer extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}
