using System;
using System.Threading;
using System.Threading.Tasks;
using Mahakala.Contracts;
using Microsoft.Build.Locator;

namespace Mahakala.Language.DotNet;

public sealed class DotNetExtension : IMahakalaExtension
{
    private IExtensionContext? _context;
    private DotNetLanguageService? _languageService;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!MSBuildLocator.IsRegistered)
            MSBuildLocator.RegisterDefaults();

        _context = context;
        _languageService = new DotNetLanguageService();

        context.RegisterLanguage(new LanguageContribution(
            "csharp",
            "C# / .NET",
            [".cs", ".csx"]));
        context.RegisterLanguage(new LanguageContribution(
            "fsharp",
            "F# / .NET",
            [".fs", ".fsx", ".fsi"]));
        context.RegisterLanguage(new LanguageContribution(
            "vb",
            "Visual Basic .NET",
            [".vb"]));
        context.RegisterLanguage(new LanguageContribution(
            "razor",
            "Razor / Blazor",
            [".razor", ".cshtml"]));
        context.RegisterBuildProvider(new DotNetBuildProvider(context.CompilerResolver, context.ProcessRunner, context.Logger));
        context.RegisterLanguageService(_languageService);

        RegisterSnippets(context);

        context.Logger.Info(".NET and C# language extension activated (Roslyn completion, hover, go-to-def, formatting, MSBuild).");
        return ValueTask.CompletedTask;
    }

    private static void RegisterSnippets(IExtensionContext context)
    {
        context.RegisterSnippet(new SnippetContribution("csharp", "prop", "public int MyProperty { get; set; }", "Auto-implemented property"));
        context.RegisterSnippet(new SnippetContribution("csharp", "propg", "public int MyProperty { get; private set; }", "Read-only external property"));
        context.RegisterSnippet(new SnippetContribution("csharp", "ctor", "public ClassName()\n{\n    \n}", "Constructor"));
        context.RegisterSnippet(new SnippetContribution("csharp", "cw", "Console.WriteLine();", "Console.WriteLine"));
        context.RegisterSnippet(new SnippetContribution("csharp", "class", "public sealed class NewClass\n{\n    \n}", "Sealed class declaration"));
        context.RegisterSnippet(new SnippetContribution("csharp", "record", "public sealed record NewRecord(string Name);", "Sealed record declaration"));
        context.RegisterSnippet(new SnippetContribution("csharp", "async", "public async Task ExecuteAsync(CancellationToken cancellationToken = default)\n{\n    await Task.CompletedTask;\n}", "Async Task method"));
        context.RegisterSnippet(new SnippetContribution("csharp", "try", "try\n{\n    \n}\ncatch (Exception ex)\n{\n    \n}", "Try/catch block"));
        context.RegisterSnippet(new SnippetContribution("csharp", "foreach", "foreach (var item in collection)\n{\n    \n}", "Foreach loop"));
        context.RegisterSnippet(new SnippetContribution("csharp", "xunit", "[Fact]\npublic void Should_Work()\n{\n    Assert.True(true);\n}", "xUnit Fact test method"));
    }

    public ValueTask DisposeAsync()
    {
        _languageService?.Dispose();
        _languageService = null;
        _context?.Logger.Info(".NET and C# language extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}
