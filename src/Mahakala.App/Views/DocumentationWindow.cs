using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Mahakala.App.Views;

public sealed class DocumentationWindow : Window
{
    private sealed record DocSection(string Category, string Title, string Summary, string[] Bullets);

    private static readonly DocSection[] Sections =
    [
        new("Getting Started", "Opening Workspaces & .NET Solutions",
            "Mahakala supports both general folders and Visual Studio / .NET solutions and projects.",
            [
                "File -> Open Solution/Workspace... (Ctrl+Alt+O): Select a .sln, .slnx, .csproj, .fsproj, or .vbproj file to load the entire solution structure and automatically detect runnable startup projects.",
                "File -> Open Folder... (Ctrl+Shift+O): Open any directory; Mahakala automatically scans for .slnx, .sln, or .*proj files in the root.",
                "Quick Open File (Ctrl+P): Fuzzy-search any file in the open workspace and jump straight to it."
            ]),
        new("Build, Run & Debug", "Build Menu & Toolbar",
            "Compile, run, hot-reload, or debug .NET solutions and polyglot source files directly from the Build menu or top toolbar.",
            [
                "Build (Ctrl+Shift+B): Runs dotnet build on the active .NET solution/project, or delegates to the active file's language build provider (Rust, Go, Python, C/C++, Java, Solidity, etc.).",
                "Run Without Debugging (Ctrl+F5): Launches the active startup .NET project (dotnet run) or runs the active script/binary, streaming live output to Build Output.",
                "Start Debugging (F5) & Toggle Breakpoint (F9): Sets line breakpoints in the editor and launches the managed .NET DAP Debugger (netcoredbg).",
                "Stop (Shift+F5) & Clean / Rebuild: Cancel running builds/runs or run dotnet clean / rebuild."
            ]),
        new("Language Support", "Roslyn, Polyglot & Syntax Highlighting",
            "All language support, syntax highlighting, and snippets remain unlocked across Trial and Paid editions.",
            [
                ".NET & C#: Roslyn semantic completion (Ctrl+Space), hover info, Go to Definition (F12), Find All References (Shift+F12), Rename Symbol (F2), Format Document (Shift+Alt+F), and MSBuild diagnostics.",
                "Polyglot Pack: Full syntax highlighting and compiler/linter integration for Python, Java, C, C++, Go, Rust, TypeScript, JavaScript, Markdown, HTML, CSS, JSON, YAML, SQL, XML/AXAML, Zig, Dart, Ruby, PowerShell, Shell, TOML, Dockerfile, F#, VB.NET, Razor, and Solidity."
            ]),
        new("Extensions & Engines", "Extension Manager, Conflict Resolution & Toolchain Health",
            "Mahakala uses an isolated AssemblyLoadContext host with dependency ordering and conflict resolution.",
            [
                "Tools -> Extensions Manager... (Ctrl+Shift+X): Inspect Active, Disabled, Failed, or Conflicting extensions, toggle enable/disable, and view conflict reports.",
                "Tools -> Toolchain & SDK Health: Automatically discovers dotnet, git, gh, python, rustc, cargo, go, gcc, clang, javac, node, tsc, solc, and more.",
                ".NET Studio Extensions: Solution Explorer, NuGet Package Manager & Vulnerability Audit, IL/C# Decompiler, Test Explorer, Coverage & Benchmark Runner, Roslyn Refactoring Studio, Launch Profiles & User Secrets, Live Profiler, Project & CPM Editor, Data & EF Studio, and AXAML Live Preview."
            ]),
        new("AI & Productivity", "BYOK AI Chat & Antigravity (ACP)",
            "Built-in workspace-aware AI assistants with @-file context, strictly-bounded workspace chat history, and diff/command summaries.",
            [
                "AI Chat (BYOK): Supports Google Gemini, OpenAI, Anthropic Claude, DeepSeek, OpenRouter, Ollama, and custom endpoints with Test Connection + dynamic model discovery. Keys are DPAPI-encrypted and persisted in the Windows Registry.",
                "Antigravity (agy acp): Native ACP client integration with Default and Turbo modes. Automatically persists the discovered or manually selected agy executable path.",
                "Antigravity Sign-In Guide: 1) Install agy or select agy.exe manually in the Antigravity panel; 2) Click 'Sign In with Google (agy acp --login)' or run `agy acp --login` in Terminal; 3) Sign in with your Google AI / Antigravity subscription account; 4) Click 'Refresh Status' to launch the chat UI.",
                "Dev Studios: HTTP & REST Client, Port & Process Monitor, Docker Workbench, Crypto/JWT Toolbox, Workspace .env Auditor, and Git Blame & Diff Inspector."
            ]),
        new("Notifications & Updates", "Notifications, Licensing & Auto-Updater",
            "Stay informed without clutter.",
            [
                "Notification Bell: Click the bell in the status bar to view grouped errors, compiler warnings, extension load failures, and update alerts.",
                "Help -> Check for Updates...: Checks GitHub Releases, renders Markdown release notes, and downloads/installs updates cleanly.",
                "Help -> License...: Manage Trial (60 days), USER, DEV, or ADMIN licenses."
            ])
    ];

    private readonly TextBox _searchBox = new()
    {
        PlaceholderText = "Search documentation (e.g. solution, debug, shortcut, nuget, python)...",
        FontSize = 12.5,
        Padding = new Thickness(10, 7)
    };
    private readonly StackPanel _contentHost = new() { Spacing = 12 };

    public DocumentationWindow()
    {
        Title = "Mahakala — Documentation";
        Width = 780;
        Height = 580;
        MinWidth = 540;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.Parse("#151820"));

        _searchBox.TextChanged += (_, _) => RenderSections();

        var header = new StackPanel { Spacing = 6 };
        header.Children.Add(new TextBlock
        {
            Text = "Mahakala IDE Documentation",
            FontSize = 17,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#D5A65A"))
        });
        header.Children.Add(_searchBox);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 12, Margin = new Thickness(18) };
        root.Children.Add(header);
        var scroll = new ScrollViewer { Content = _contentHost };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        Content = root;

        RenderSections();
        Opened += (_, _) => _searchBox.Focus();
    }

    private void RenderSections()
    {
        _contentHost.Children.Clear();
        var query = (_searchBox.Text ?? string.Empty).Trim();

        var matches = Sections.Where(s =>
            string.IsNullOrEmpty(query)
            || s.Category.Contains(query, StringComparison.OrdinalIgnoreCase)
            || s.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
            || s.Summary.Contains(query, StringComparison.OrdinalIgnoreCase)
            || s.Bullets.Any(b => b.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();

        if (matches.Count == 0)
        {
            _contentHost.Children.Add(new TextBlock
            {
                Text = $"No documentation topics match '{query}'.",
                Foreground = new SolidColorBrush(Color.Parse("#8F96A3")),
                FontSize = 12.5
            });
            return;
        }

        foreach (var sec in matches)
        {
            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(new TextBlock
            {
                Text = sec.Category.ToUpperInvariant(),
                FontSize = 10.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.Parse("#D5A65A"))
            });
            stack.Children.Add(new TextBlock
            {
                Text = sec.Title,
                FontSize = 14,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.Parse("#ECE9E2"))
            });
            stack.Children.Add(new TextBlock
            {
                Text = sec.Summary,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")),
                TextWrapping = TextWrapping.Wrap
            });

            foreach (var bullet in sec.Bullets)
            {
                if (!string.IsNullOrEmpty(query)
                    && !bullet.Contains(query, StringComparison.OrdinalIgnoreCase)
                    && !sec.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                    continue;

                stack.Children.Add(new TextBlock
                {
                    Text = $"• {bullet}",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.Parse("#D8D6D0")),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(6, 1, 0, 1)
                });
            }

            _contentHost.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#1C2029")),
                BorderBrush = new SolidColorBrush(Color.Parse("#2D3340")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14),
                Child = stack
            });
        }
    }
}
