using System;
using System.Threading;
using System.Threading.Tasks;
using Mahakala.Contracts;

namespace Mahakala.Language.Solidity;

public sealed class SolidityExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterLanguage(new LanguageContribution(
            "solidity",
            "Solidity",
            [".sol"],
            "package.json",
            "source.solidity"));
        context.RegisterBuildProvider(new SolidityBuildProvider(context.CompilerResolver, context.ProcessRunner, context.Logger));
        context.RegisterSnippet(new SnippetContribution("solidity", "pragma", "pragma solidity ^0.8.20;", "SPDX / Solidity pragma"));
        context.RegisterSnippet(new SnippetContribution("solidity", "contract", "contract NewContract {\n    \n}", "Solidity contract"));
        context.RegisterSnippet(new SnippetContribution("solidity", "fn", "function execute() external {\n    \n}", "External Solidity function"));
        context.RegisterSnippet(new SnippetContribution("solidity", "event", "event ActionExecuted(address indexed sender, uint256 value);", "Solidity event"));
        context.RegisterSnippet(new SnippetContribution("solidity", "modifier", "modifier onlyOwner() {\n    require(msg.sender == owner, \"Not owner\");\n    _;\n}", "Owner modifier"));
        context.Logger.Info("Solidity language extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Solidity language extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}
