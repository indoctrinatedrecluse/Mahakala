using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Mahakala.App.Docking;
using Mahakala.App.Views;
using Mahakala.Contracts;
using Mahakala.Core;
using Mahakala.ExtensionHost;
using TextMateSharp.Grammars;

namespace Mahakala.App;

public partial class MainWindow : Window, IWorkspaceHostContext
{
    private const string StarterSolidityText =
        "// Open a Solidity or C# file to begin editing.\npragma solidity ^0.8.20;\n\ncontract Sanctuary {\n    string public name = \"Mahakala\";\n}\n";

    private readonly ExtensionManager _extensions;
    private readonly CommandRegistry _commands;
    private readonly GitService _gitService;
    private readonly GitHubService _gitHubService;
    private readonly LicenseService _licenseService;
    private readonly UpdateService _updateService;
    private readonly NotificationService _notifications;
    private readonly SolutionWorkspaceService _solutionService;
    private readonly SettingsService _settingsService;
    private readonly IProcessRunner _processRunner;
    private readonly ICompilerResolver _compilerResolver;
    private readonly IAppLogger _logger;

    private readonly FileTreeView _fileTree;
    private readonly GitStudioView _gitStudio;
    private readonly ProblemsView _problemsView;
    private readonly BuildOutputView _buildOutputView;
    private readonly GitGraphView _gitGraphView;
    private readonly TerminalHostView _terminalHost;
    private readonly LogsView _logsView;
    private readonly IdeDockFactory _dockFactory;
    private readonly BackgroundController _background;

    private readonly List<BuildDiagnostic> _allDiagnostics = [];
    private readonly List<SnippetContribution> _dynamicSnippets = [];
    private readonly Dictionary<string, HashSet<int>> _breakpoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _promptedPreviewKinds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Stack<string> _closedTabs = new();
    private bool _isZenMode;
    private bool _forceClosing;
    private ThemeName _currentTheme = ThemeName.DarkPlus;
    private string? _workspaceRoot;
    private CancellationTokenSource? _buildCts;
    private CancellationTokenSource? _runCts;

    public event EventHandler? WorkspaceChanged;
    public event EventHandler? ActiveDocumentChanged;

    public MainWindow(
        ExtensionManager extensions,
        CommandRegistry commands,
        GitService gitService,
        GitHubService gitHubService,
        LicenseService licenseService,
        UpdateService updateService,
        NotificationService notifications,
        SolutionWorkspaceService solutionService,
        SettingsService settingsService,
        IProcessRunner processRunner,
        ICompilerResolver compilerResolver,
        IAppLogger logger)
    {
        _extensions = extensions;
        _commands = commands;
        _gitService = gitService;
        _gitHubService = gitHubService;
        _licenseService = licenseService;
        _updateService = updateService;
        _notifications = notifications;
        _solutionService = solutionService;
        _settingsService = settingsService;
        _processRunner = processRunner;
        _compilerResolver = compilerResolver;
        _logger = logger;

        InitializeComponent();

        _fileTree = new FileTreeView(logger);
        _gitStudio = new GitStudioView(gitService, gitHubService, logger);
        _problemsView = new ProblemsView();
        _buildOutputView = new BuildOutputView();
        _gitGraphView = new GitGraphView();
        _terminalHost = new TerminalHostView(logger);
        _logsView = new LogsView(logger);
        _background = new BackgroundController(this, BackgroundStillImage, BackgroundScrim, logger);

        _dockFactory = new IdeDockFactory(
            _fileTree,
            _gitStudio,
            _problemsView,
            _buildOutputView,
            _gitGraphView,
            _terminalHost,
            _logsView,
            _extensions.Snapshot.Panels,
            this,
            _licenseService,
            () => Dispatcher.UIThread.Post(async () => await ShowLicenseModalAsync(isLockout: false)));

        InitializeDockLayout();
        WireViewEvents();
        RegisterCommands();

        NotificationOverlayHost.Children.Add(new NotificationToastOverlay(_notifications));
        _notifications.HistoryChanged += (_, _) => Dispatcher.UIThread.Post(UpdateNotificationBell);
        _solutionService.Changed += (_, sol) => Dispatcher.UIThread.Post(() => UpdateSolutionStatus(sol));
        _settingsService.Changed += (_, s) => Dispatcher.UIThread.Post(() => ApplyIdeSettings(s));
        ApplyIdeSettings(_settingsService.Current);

        _extensions.Changed += OnExtensionsChanged;
        _licenseService.LicenseChanged += (_, snap) => Dispatcher.UIThread.Post(() => ApplyLicenseSnapshot(snap));
        KeyDown += MainWindow_OnKeyDown;
        Opened += async (_, _) => await OnWindowOpenedAsync();
        Deactivated += async (_, _) =>
        {
            if (_settingsService.Current.AutoSaveOnFocusLoss)
            {
                foreach (var ed in _dockFactory.GetAllEditors().Where(e => e.IsDirty && e.FilePath is not null))
                {
                    try
                    {
                        await File.WriteAllTextAsync(ed.FilePath!, ed.Editor.Text);
                        ed.MarkSaved();
                    }
                    catch { }
                }
            }
        };
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, OnWindowDropAsync);
        Closing += MainWindow_OnClosing;

        OpenNewSolidityDocument(StarterSolidityText);
        UpdateExtensionStatus();
        UpdateNotificationBell();
        RebuildRecentMenu();
        NotifyExtensionIssues();
        ApplyLicenseSnapshot(_licenseService.Current);
        _logger.Log(LogLevel.Info, "MainWindow", "Mahakala IDE shell initialized.");
    }

    private void InitializeDockLayout()
    {
        var layout = _dockFactory.CreateLayout();
        _dockFactory.InitLayout(layout);
        DockHost.Factory = _dockFactory;
        DockHost.Layout = layout;
    }

    private void WireViewEvents()
    {
        _dockFactory.ActiveDocumentChanged += (_, editor) =>
        {
            UpdateActiveEditorStatus(editor);
            ActiveDocumentChanged?.Invoke(this, EventArgs.Empty);
        };

        _fileTree.FileOpenRequested += async (_, path) => await OpenPathAsync(path);
        _fileTree.OpenFolderRequested += async (_, _) => await OpenFolderAsync();
        _fileTree.OpenInTerminalRequested += (_, dir) =>
        {
            _dockFactory.ActivateTool("Terminal");
            _terminalHost.OpenNewTerminal(dir);
        };
        _fileTree.WorkspaceFilesChanged += async (_, _) => await _gitStudio.RefreshAsync();

        _gitStudio.SnapshotUpdated += (_, snapshot) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                _fileTree.UpdateGitStatuses(snapshot.RepoRoot, snapshot.Changes);
                _gitGraphView.UpdateCommits(snapshot.Commits);
                BranchStatus.Text = snapshot.IsRepository && snapshot.CurrentBranch is not null
                    ? $"git:{snapshot.CurrentBranch}"
                    : string.Empty;
            });
        };
        _gitStudio.StatusMessage += (_, msg) => Dispatcher.UIThread.Post(() => StatusText.Text = msg);
        _gitStudio.OpenFileRequested += async (_, path) => await OpenPathAsync(path);

        _problemsView.DiagnosticActivated += async (_, diagnostic) =>
        {
            if (!string.IsNullOrWhiteSpace(diagnostic.FilePath) && File.Exists(diagnostic.FilePath))
                await OpenPathAsync(diagnostic.FilePath);
            _dockFactory.ActiveEditor?.NavigateTo(diagnostic.StartLine + 1, diagnostic.StartColumn + 1);
        };

        _buildOutputView.LineActivated += (_, line) =>
        {
            var marker = line.IndexOf('(');
            var comma = marker >= 0 ? line.IndexOf(',', marker + 1) : -1;
            var end = comma >= 0 ? line.IndexOf(')', comma + 1) : -1;
            if (marker < 0 || comma < 0 || end < 0
                || !int.TryParse(line[(marker + 1)..comma], out var lineNumber)
                || !int.TryParse(line[(comma + 1)..end], out var column))
                return;
            _dockFactory.ActiveEditor?.NavigateTo(lineNumber, column);
        };
    }

    private void RegisterCommands()
    {
        _commands.Register(new AppCommand("file.new", "New Solidity File", "File", "Ctrl+N", "Create a new scratch Solidity buffer",
            () => { OpenNewSolidityDocument(string.Empty); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("file.newProject", "New .NET Project / Solution...", "File", "Ctrl+Shift+N", "Scaffold a new project via dotnet new", ShowNewProjectWizardAsync));
        _commands.Register(new AppCommand("file.settings", "Preferences / Settings...", "File", "Ctrl+,", "Configure editor font, tab size, theme, and background",
            () => new SettingsWindow(_settingsService).ShowDialog(this)));
        _commands.Register(new AppCommand("nav.searchEverywhere", "Search Everywhere (Types, Symbols & Files)...", "Navigation", "Ctrl+T", "Fuzzy-search all solution types, methods, properties, and files", ShowSearchEverywhereAsync));
        _commands.Register(new AppCommand("edit.quickFix", "Quick Fix / Lightbulb", "Edit", "Ctrl+.", "Show Roslyn quick fixes & refactorings at caret",
            () => _dockFactory.ActiveEditor is { } ed ? ed.ShowCodeActionsAsync() : Task.CompletedTask));
        _commands.Register(new AppCommand("tools.endpointsExplorer", "Open ASP.NET Core Endpoints Explorer", "Tools", null, "Scan Minimal API & Controller HTTP endpoints",
            () => { _dockFactory.ActivateTool("EndpointsExplorer"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("file.open", "Open File...", "File", "Ctrl+O", "Open a source file", OpenFileAsync));
        _commands.Register(new AppCommand("file.openSolution", "Open Solution / Workspace...", "File", "Ctrl+Alt+O", "Open a .sln, .slnx, .csproj, .fsproj, or .vbproj", OpenSolutionAsync));
        _commands.Register(new AppCommand("file.openFolder", "Open Folder...", "File", "Ctrl+Shift+O", "Open a workspace folder", OpenFolderAsync));
        _commands.Register(new AppCommand("nav.quickOpen", "Quick Open File...", "Navigation", "Ctrl+P", "Fuzzy-search and open a workspace file", ShowQuickOpenAsync));
        _commands.Register(new AppCommand("nav.gotoLine", "Go to Line...", "Navigation", "Ctrl+G", "Jump to a line number in the active editor", ShowGoToLineAsync));
        _commands.Register(new AppCommand("file.save", "Save", "File", "Ctrl+S", "Save the active document", () => SaveActiveFileAsync(forceSaveAs: false)));
        _commands.Register(new AppCommand("file.saveAs", "Save As...", "File", "Ctrl+Shift+S", "Save the active document to a new path", () => SaveActiveFileAsync(forceSaveAs: true)));
        _commands.Register(new AppCommand("file.closeTab", "Close Active Tab", "File", "Ctrl+W", "Close the active editor tab",
            () => _dockFactory.ActiveEditor is { } ed ? CloseEditorWithGuardAsync(ed) : Task.CompletedTask));
        _commands.Register(new AppCommand("file.reopenTab", "Reopen Closed Tab", "File", "Ctrl+Shift+T", "Reopen the most recently closed file tab", ReopenClosedTabAsync));
        _commands.Register(new AppCommand("file.closeOthers", "Close Other Tabs", "File", null, "Close all tabs except the active one", CloseOtherTabsAsync));
        _commands.Register(new AppCommand("file.closeSaved", "Close Saved Tabs", "File", null, "Close all unmodified tabs", CloseSavedTabsAsync));
        _commands.Register(new AppCommand("file.closeAll", "Close All Tabs", "File", null, "Close all open editor tabs", CloseAllTabsAsync));
        _commands.Register(new AppCommand("file.copyPath", "Copy Active File Path", "File", null, "Copy active file path to clipboard", CopyActiveFilePathAsync));
        _commands.Register(new AppCommand("file.revealExplorer", "Reveal Active File in Explorer", "File", null, "Highlight active file in OS file explorer", RevealActiveFileAsync));
        _commands.Register(new AppCommand("file.exit", "Exit", "File", null, "Close Mahakala",
            () => { Close(); return Task.CompletedTask; }));

        _commands.Register(new AppCommand("edit.undo", "Undo", "Edit", "Ctrl+Z", null, () => { _dockFactory.ActiveEditor?.Editor.Undo(); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.redo", "Redo", "Edit", "Ctrl+Y", null, () => { _dockFactory.ActiveEditor?.Editor.Redo(); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.cut", "Cut", "Edit", "Ctrl+X", null, () => { _dockFactory.ActiveEditor?.Editor.Cut(); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.copy", "Copy", "Edit", "Ctrl+C", null, () => { _dockFactory.ActiveEditor?.Editor.Copy(); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.paste", "Paste", "Edit", "Ctrl+V", null, () => { _dockFactory.ActiveEditor?.Editor.Paste(); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.selectAll", "Select All", "Edit", "Ctrl+A", null, () => { _dockFactory.ActiveEditor?.Editor.SelectAll(); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.find", "Find in Active Editor", "Edit", "Ctrl+F", "Open in-editor Find bar",
            () => { _dockFactory.ActiveEditor?.ShowFindReplace(showReplace: false); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.replace", "Find & Replace in Active Editor", "Edit", "Ctrl+H", "Open in-editor Find & Replace bar",
            () => { _dockFactory.ActiveEditor?.ShowFindReplace(showReplace: true); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.complete", "Trigger Code Completion", "Edit", "Ctrl+Space", "Show Roslyn/snippet completions",
            () => _dockFactory.ActiveEditor is { } ed ? ed.ShowCompletionsAsync() : Task.CompletedTask));
        _commands.Register(new AppCommand("edit.definition", "Go to Definition", "Edit", "F12", "Jump to symbol definition",
            () => _dockFactory.ActiveEditor is { } ed ? ed.GoToDefinitionAsync() : Task.CompletedTask));
        _commands.Register(new AppCommand("edit.references", "Find All References", "Edit", "Shift+F12", "Find all references to symbol", FindAllReferencesAsync));
        _commands.Register(new AppCommand("edit.rename", "Rename Symbol...", "Edit", "F2", "Rename symbol across project", RenameSymbolAsync));
        _commands.Register(new AppCommand("edit.format", "Format Document", "Edit", "Shift+Alt+F", "Format code using Roslyn",
            () => _dockFactory.ActiveEditor is { } ed ? ed.FormatDocumentAsync() : Task.CompletedTask));
        _commands.Register(new AppCommand("edit.findInFiles", "Find in Files", "Edit", "Ctrl+Shift+F", "Search across workspace files",
            () => { _dockFactory.ActivateTool("WorkspaceSearch"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.deleteLine", "Line: Delete Current Line", "Edit", "Ctrl+Shift+K", "Delete the line at the caret",
            () => { _dockFactory.ActiveEditor?.DeleteCurrentLine(); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.joinLines", "Line: Join Lines", "Edit", "Ctrl+J", "Join current line with the next line",
            () => { _dockFactory.ActiveEditor?.JoinLines(); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.sortAsc", "Line: Sort Lines (A → Z)", "Edit", null, "Sort selected or all lines ascending",
            () => { _dockFactory.ActiveEditor?.SortLines(ascending: true); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.sortDesc", "Line: Sort Lines (Z → A)", "Edit", null, "Sort selected or all lines descending",
            () => { _dockFactory.ActiveEditor?.SortLines(ascending: false); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.dedupeLines", "Line: Remove Duplicate Lines", "Edit", null, "Remove duplicate lines in selection or file",
            () => { _dockFactory.ActiveEditor?.RemoveDuplicateLines(); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.trimWhitespace", "Text: Trim Trailing Whitespace", "Edit", null, "Strip trailing spaces/tabs from every line",
            () => { _dockFactory.ActiveEditor?.TrimTrailingWhitespace(); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.caseUpper", "Transform: UPPERCASE", "Edit", null, null,
            () => { _dockFactory.ActiveEditor?.TransformSelectionCase("upper"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.caseLower", "Transform: lowercase", "Edit", null, null,
            () => { _dockFactory.ActiveEditor?.TransformSelectionCase("lower"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.caseTitle", "Transform: Title Case", "Edit", null, null,
            () => { _dockFactory.ActiveEditor?.TransformSelectionCase("title"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.caseCamel", "Transform: camelCase", "Edit", null, null,
            () => { _dockFactory.ActiveEditor?.TransformSelectionCase("camel"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.caseSnake", "Transform: snake_case", "Edit", null, null,
            () => { _dockFactory.ActiveEditor?.TransformSelectionCase("snake"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.tabsToSpaces", "Indentation: Convert Tabs to Spaces", "Edit", null, null,
            () => { _dockFactory.ActiveEditor?.ConvertIndentation(toSpaces: true); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("edit.toggleWhitespace", "View: Toggle Show Whitespace", "View", null, "Show/hide space and tab markers",
            () =>
            {
                var next = !_settingsService.Current.ShowWhitespace;
                _settingsService.Current.ShowWhitespace = next;
                _settingsService.Update(_settingsService.Current);
                return Task.CompletedTask;
            }));
        _commands.Register(new AppCommand("edit.toggleRuler", "View: Toggle 120-Column Ruler", "View", null, "Show/hide vertical 120-char column guide",
            () =>
            {
                var next = !_settingsService.Current.ShowColumnRuler;
                _settingsService.Current.ShowColumnRuler = next;
                _settingsService.Update(_settingsService.Current);
                return Task.CompletedTask;
            }));
        _commands.Register(new AppCommand("view.zenMode", "Toggle Zen / Focus Mode", "View", "F11", "Hide side & bottom docks for distraction-free editing",
            () =>
            {
                _isZenMode = !_isZenMode;
                _dockFactory.SetZenMode(_isZenMode);
                StatusText.Text = _isZenMode ? "Zen Mode enabled (F11 to exit)" : "Zen Mode disabled";
                return Task.CompletedTask;
            }));

        _commands.Register(new AppCommand("view.commandPalette", "Open Command Palette", "View", "Ctrl+Shift+P", "Search and run any command", ShowCommandPaletteAsync));
        _commands.Register(new AppCommand("view.explorer", "Show Explorer", "View", null, "Focus the workspace file tree", () => { _dockFactory.ActivateTool("Explorer"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("view.outline", "Show Document Outline", "View", null, "Focus symbol outline tree", () => { _dockFactory.ActivateTool("Outline"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("view.gitStudio", "Show Source Control (Git & GitHub)", "View", null, "Focus Git & GitHub studio", () => { _dockFactory.ActivateTool("GitStudio"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("view.gitGraph", "Show Git Graph", "View", null, "Focus the commit & branch graph", () => { _dockFactory.ActivateTool("GitGraph"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("view.mergeTool", "Show Merge Conflicts", "View", null, "Focus merge conflict resolver", () => { _dockFactory.ActivateTool("MergeTool"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("view.problems", "Show Problems", "View", null, "Focus diagnostics & problems", () => { _dockFactory.ActivateTool("Problems"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("view.buildOutput", "Show Build Output", "View", null, "Focus compiler build output", () => { _dockFactory.ActivateTool("BuildOutput"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("view.terminal", "Show Terminal", "View", "Ctrl+`", "Focus the ConPTY terminal", () => { _dockFactory.ActivateTool("Terminal"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("view.logs", "Show Logs", "View", null, "Focus internal IDE logs", () => { _dockFactory.ActivateTool("Logs"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("view.resetLayout", "Reset Dock Layout", "View", null, "Restore default docking arrangement",
            () => { InitializeDockLayout(); OpenNewSolidityDocument(StarterSolidityText); return Task.CompletedTask; }));

        _commands.Register(new AppCommand("build.run", "Build Solution / Active File", "Build", "Ctrl+Shift+B", "Build active .NET solution/project or active file", BuildActiveAsync));
        _commands.Register(new AppCommand("build.rebuild", "Rebuild Solution", "Build", null, "Clean and rebuild the active .NET solution/project", RebuildSolutionAsync));
        _commands.Register(new AppCommand("build.clean", "Clean Solution", "Build", null, "Clean build artifacts for the active .NET solution/project", CleanSolutionAsync));
        _commands.Register(new AppCommand("build.cancel", "Cancel Active Build", "Build", null, "Cancel the running build", CancelBuildAsync));
        _commands.Register(new AppCommand("run.start", "Run Without Debugging", "Build", "Ctrl+F5", "Run active .NET startup project or active script", RunWithoutDebuggingAsync));
        _commands.Register(new AppCommand("debug.start", "Start Debugging", "Build", "F5", "Launch DAP debugger for active .NET project", StartDebuggingAsync));
        _commands.Register(new AppCommand("run.stop", "Stop Running / Debugging", "Build", "Shift+F5", "Stop active build or running process", StopRunningOrBuildAsync));
        _commands.Register(new AppCommand("view.notifications", "Show Notifications", "View", null, "Open notification history",
            () => { new NotificationCenterWindow(_notifications).Show(this); return Task.CompletedTask; }));

        _commands.Register(new AppCommand("tools.extensions", "Open Extension Manager", "Tools", null, "Inspect, enable, disable, or rescan extensions",
            () => { new ExtensionManagerWindow(_extensions).Show(this); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.packages", "Package Manager (NuGet / npm / PyPI / crates)", "Tools", null, "Browse and install packages",
            () => { _dockFactory.ActivateTool("PackageManager"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.toolchains", "Toolchain & SDK Health", "Tools", null, "Inspect detected compilers and SDKs",
            () => { _dockFactory.ActivateTool("ToolchainHealth"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.byokChat", "Open AI Chat (BYOK)", "Tools", null, "Open BYOK AI Chat panel",
            () => { _dockFactory.ActivateTool("ByokChat"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.antigravity", "Open Antigravity (ACP)", "Tools", null, "Open Antigravity ACP chat panel",
            () => { _dockFactory.ActivateTool("AntigravityChat"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.debugger", "Open Debugger (DAP)", "Tools", null, "Open managed .NET DAP debugger",
            () => { _dockFactory.ActivateTool("Debugger"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("debug.toggleBreakpoint", "Toggle Breakpoint", "Debug", "F9", "Toggle breakpoint on current line", ToggleBreakpointOnCurrentLineAsync));
        _commands.Register(new AppCommand("tools.testExplorer", "Open Test Explorer", "Tools", null, "Discover and run .NET tests",
            () => { _dockFactory.ActivateTool("TestExplorer"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.decompiler", "Open IL & C# Decompiler", "Tools", null, "Decompile .NET assemblies to C# and IL",
            () => { _dockFactory.ActivateTool("Decompiler"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.hotReload", "Open Run / Hot Reload", "Tools", null, "Run or dotnet watch a .NET project",
            () => { _dockFactory.ActivateTool("HotReload"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.dataStudio", "Open Data & EF Studio", "Tools", null, "Browse SQLite DBs and run EF Core commands",
            () => { _dockFactory.ActivateTool("DataStudio"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.profiler", "Open Live Profiler", "Tools", null, "Monitor live CPU, memory, and GC metrics",
            () => { _dockFactory.ActivateTool("Profiler"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.projectEditor", "Open Project Properties & CPM", "Tools", null, "Edit .csproj properties and Central Package Management",
            () => { _dockFactory.ActivateTool("ProjectEditor"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.apiClient", "Open HTTP & REST Client", "Tools", null, "Send HTTP requests and parse .http files",
            () => { _dockFactory.ActivateTool("ApiClient"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.snippetStudio", "Open Snippet Studio", "Tools", null, "Create and manage custom code snippets",
            () => { _dockFactory.ActivateTool("SnippetStudio"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.axamlPreview", "Open AXAML Live Preview", "Tools", null, "Preview active .axaml file",
            () => { _dockFactory.ActivateTool("AvaloniaPreview"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.webPreview", "Open Web & Blazor Live Preview", "Tools", null, "Preview localhost URLs, HTML, and Markdown in embedded WebView",
            () => { _dockFactory.ActivateTool("WebPreview"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.wpfPreview", "Open WPF XAML Previewer", "Tools", null, "Render WPF .xaml files via out-of-process Windows designer host",
            () => { _dockFactory.ActivateTool("WpfPreview"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("preview.active", "Preview Active File / UI Stack", "View", null, "Open AXAML, WPF, Web/Blazor, or MAUI Hot Reload preview for current context",
            PreviewActiveStackAsync));
        _commands.Register(new AppCommand("tools.themeStudio", "Open Harmonic Duality Theme Studio", "Tools", null, "Visual theme and Skia ember canvas",
            () => { _dockFactory.ActivateTool("ThemeStudio"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.portMonitor", "Open Local Ports & Processes", "Tools", null, "Inspect listening TCP ports and running processes",
            () => { _dockFactory.ActivateTool("PortMonitor"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.devToolbox", "Open Crypto, JWT & Encoding Toolbox", "Tools", null, "Base64, URL, SHA hashes, JWT decoder, UUIDs, and Epoch converter",
            () => { _dockFactory.ActivateTool("DevToolbox"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.dockerStudio", "Open Docker & Container Workbench", "Tools", null, "Manage Docker/Podman containers and view logs",
            () => { _dockFactory.ActivateTool("DockerStudio"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.envSecrets", "Open Workspace .env & Secrets Auditor", "Tools", null, "Audit, mask/reveal, and edit workspace .env files",
            () => { _dockFactory.ActivateTool("EnvSecrets"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.solutionExplorer", "Open Solution & Dependency Explorer", "Tools", null, "Inspect .sln/.slnx projects, dependencies, and startup project",
            () => { _dockFactory.ActivateTool("SolutionExplorer"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.roslynRefactor", "Open Roslyn Analyzers & Refactoring Studio", "Tools", null, "Inspect Roslyn code metrics, analyzers, and quick fixes",
            () => { _dockFactory.ActivateTool("RoslynRefactor"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.nugetAudit", "Open NuGet Vulnerability & Outdated Audit", "Tools", null, "Audit vulnerable, deprecated, and outdated NuGet packages",
            () => { _dockFactory.ActivateTool("NuGetAudit"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.launchProfiles", "Open Launch Profiles & User Secrets Studio", "Tools", null, "Edit launchSettings.json profiles and manage dotnet user-secrets",
            () => { _dockFactory.ActivateTool("LaunchProfiles"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.coverageBench", "Open Code Coverage & Benchmark Runner", "Tools", null, "Collect XPlat Cobertura code coverage and run benchmarks",
            () => { _dockFactory.ActivateTool("CoverageBench"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("tools.gitBlameDiff", "Open Git Blame & File History", "Tools", null, "Inspect line-by-line git blame and commit diffs",
            () => { _dockFactory.ActivateTool("GitBlameDiff"); return Task.CompletedTask; }));

        foreach (var extCmd in _extensions.Snapshot.Commands)
        {
            var cmd = extCmd;
            _commands.Register(new AppCommand(cmd.Id, cmd.Title, cmd.Category, cmd.Shortcut, cmd.Description,
                () => cmd.ExecuteAsync(CancellationToken.None)));
        }

        _commands.Register(new AppCommand("git.refresh", "Refresh Git & GitHub Status", "Git", null, "Reload repository status, graph, and GitHub workflows",
            async () => { await _gitStudio.RefreshAsync(); await _gitStudio.RefreshGitHubAsync(); }));

        _commands.Register(new AppCommand("terminal.new", "New Terminal (Default Profile)", "Terminal", null, "Open a new ConPTY terminal tab",
            () => { _dockFactory.ActivateTool("Terminal"); _terminalHost.OpenNewTerminal(); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("terminal.powershell", "New PowerShell Terminal", "Terminal", null, "Launch PowerShell in ConPTY",
            () => { _dockFactory.ActivateTool("Terminal"); _terminalHost.OpenNewTerminal(profileId: "pwsh"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("terminal.cygwin", "New Cygwin Bash Terminal", "Terminal", null, "Launch Cygwin Bash in ConPTY",
            () => { _dockFactory.ActivateTool("Terminal"); _terminalHost.OpenNewTerminal(profileId: "cygwin"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("terminal.gitbash", "New Git Bash Terminal", "Terminal", null, "Launch Git Bash in ConPTY",
            () => { _dockFactory.ActivateTool("Terminal"); _terminalHost.OpenNewTerminal(profileId: "git-bash"); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("terminal.cmd", "New Command Prompt Terminal", "Terminal", null, "Launch cmd.exe in ConPTY",
            () => { _dockFactory.ActivateTool("Terminal"); _terminalHost.OpenNewTerminal(profileId: "cmd"); return Task.CompletedTask; }));

        _commands.Register(new AppCommand("theme.darkplus", "Theme: Dark Plus", "Theme", null, null, () => ApplyEditorThemeAsync(ThemeName.DarkPlus)));
        _commands.Register(new AppCommand("theme.monokai", "Theme: Monokai", "Theme", null, null, () => ApplyEditorThemeAsync(ThemeName.Monokai)));
        _commands.Register(new AppCommand("theme.solarizeddark", "Theme: Solarized Dark", "Theme", null, null, () => ApplyEditorThemeAsync(ThemeName.SolarizedDark)));
        _commands.Register(new AppCommand("theme.dark", "Theme: Dark (Classic)", "Theme", null, null, () => ApplyEditorThemeAsync(ThemeName.Dark)));
        _commands.Register(new AppCommand("theme.lightplus", "Theme: Light Plus", "Theme", null, null, () => ApplyEditorThemeAsync(ThemeName.LightPlus)));

        _commands.Register(new AppCommand("bg.video", "Background: Cinematic Looping Video", "View", null, "Use hardware-accelerated looping Mahakala video",
            () => { _background.ApplyMode(BackgroundMode.Video); StatusText.Text = "Background: Cinematic Video"; return Task.CompletedTask; }));
        _commands.Register(new AppCommand("bg.image", "Background: Cinematic Still Image", "View", null, "Use static Mahakala key art",
            () => { _background.ApplyMode(BackgroundMode.StillImage); StatusText.Text = "Background: Still Image"; return Task.CompletedTask; }));
        _commands.Register(new AppCommand("bg.solid", "Background: Solid Obsidian", "View", null, "Disable cinematic background",
            () => { _background.ApplyMode(BackgroundMode.Solid); StatusText.Text = "Background: Solid Obsidian"; return Task.CompletedTask; }));
        _commands.Register(new AppCommand("bg.dim.70", "Background Dimming: Subtle (70%)", "View", null, null,
            () => { _background.ApplyDimOpacity(0.70); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("bg.dim.58", "Background Dimming: Balanced (58%)", "View", null, null,
            () => { _background.ApplyDimOpacity(0.58); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("bg.dim.42", "Background Dimming: Vivid (42%)", "View", null, null,
            () => { _background.ApplyDimOpacity(0.42); return Task.CompletedTask; }));

        _commands.Register(new AppCommand("help.docs", "Documentation...", "Help", null, "Searchable Mahakala IDE documentation",
            () => { new DocumentationWindow().Show(this); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("help.shortcuts", "Keyboard Shortcuts...", "Help", null, "Searchable keyboard shortcuts reference",
            () => { new ShortcutsWindow(_commands).Show(this); return Task.CompletedTask; }));
        _commands.Register(new AppCommand("help.license", "License & Activation...", "Help", null, "Manage license key, HWID, and view LICENSE agreement",
            () => ShowLicenseModalAsync(isLockout: _licenseService.Current.IsLockedOut)));
        _commands.Register(new AppCommand("help.updates", "Check for Updates...", "Help", null, "Check GitHub Releases for a newer Mahakala version",
            () => ShowUpdaterModalAsync(null)));
        _commands.Register(new AppCommand("help.about", "About Mahakala", "Help", null, "Show Mahakala version and architecture info", ShowAboutAsync));

        _commands.Register(new AppCommand("lang.reset", "Language: Reset Syntax Highlighting (Auto-Detect)", "Language", null, "Revert active tab to file-extension language detection",
            () => { _dockFactory.ActiveEditor?.ResetAutoLanguage(); return Task.CompletedTask; }));
        foreach (var lang in _extensions.Snapshot.Languages)
        {
            var captured = lang;
            _commands.Register(new AppCommand(
                $"lang.switch.{captured.Id}",
                $"Language: Switch Syntax Highlighting -> {captured.DisplayName}",
                "Language",
                null,
                string.Join(", ", captured.FileExtensions),
                () =>
                {
                    _dockFactory.ActiveEditor?.ForceLanguage(captured.Id, captured.DisplayName, captured.TextMateScopeName);
                    return Task.CompletedTask;
                }));
        }
    }

    private async void CommandMenu_OnClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Control { Tag: string commandId })
        {
            try
            {
                await _commands.TryExecuteAsync(commandId);
            }
            catch (Exception ex)
            {
                _logger.Log(LogLevel.Error, "Command", $"Command '{commandId}' failed: {ex.Message}");
                StatusText.Text = $"Command failed: {ex.Message}";
            }
        }
    }

    private async void MainWindow_OnKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        string? commandId = (ctrl, shift, alt, e.Key) switch
        {
            (true, true, false, Key.P) or (false, false, false, Key.F1) => "view.commandPalette",
            (true, false, false, Key.P) => "nav.quickOpen",
            (true, false, false, Key.G) => "nav.gotoLine",
            (true, false, false, Key.N) => "file.new",
            (true, true, false, Key.N) => "file.newProject",
            (true, false, false, Key.OemComma) => "file.settings",
            (true, false, false, Key.T) => "nav.searchEverywhere",
            (true, false, false, Key.O) => "file.open",
            (true, false, true, Key.O) => "file.openSolution",
            (true, true, false, Key.O) => "file.openFolder",
            (true, false, false, Key.S) => "file.save",
            (true, true, false, Key.S) => "file.saveAs",
            (true, false, false, Key.W) => "file.closeTab",
            (true, true, false, Key.T) => "file.reopenTab",
            (false, false, false, Key.F11) => "view.zenMode",
            (true, true, false, Key.B) => "build.run",
            (true, false, false, Key.F5) => "run.start",
            (false, false, false, Key.F5) => "debug.start",
            (false, true, false, Key.F5) => "run.stop",
            (true, true, false, Key.F) => "edit.findInFiles",
            (true, true, false, Key.E) => "view.explorer",
            (true, true, false, Key.G) => "view.gitStudio",
            (true, true, false, Key.X) => "tools.extensions",
            (false, false, false, Key.F2) => "edit.rename",
            (false, true, false, Key.F12) => "edit.references",
            (false, false, false, Key.F9) => "debug.toggleBreakpoint",
            (true, false, false, Key.OemTilde) => "view.terminal",
            _ => null
        };

        if (commandId is not null)
        {
            e.Handled = true;
            try
            {
                await _commands.TryExecuteAsync(commandId);
            }
            catch (Exception ex)
            {
                _logger.Log(LogLevel.Error, "Shortcut", $"Shortcut '{commandId}' failed: {ex.Message}");
            }
        }
    }

    private async Task ShowCommandPaletteAsync()
    {
        var palette = new CommandPaletteWindow(_commands);
        await palette.ShowDialog(this);
    }

    private DocumentEditorView OpenNewSolidityDocument(string content)
    {
        var editor = new DocumentEditorView(null, content, _extensions.Snapshot, _currentTheme);
        AttachEditorEvents(editor);
        _dockFactory.OpenDocument(editor);
        return editor;
    }

    private void AttachEditorEvents(DocumentEditorView editor)
    {
        editor.StateChanged += (_, _) =>
        {
            if (ReferenceEquals(editor, _dockFactory.ActiveEditor))
                UpdateActiveEditorStatus(editor);
        };
        editor.CaretChanged += (_, _) =>
        {
            if (ReferenceEquals(editor, _dockFactory.ActiveEditor))
                UpdateCaretStatus(editor);
        };
        editor.BreakpointToggled += (_, lineNum) =>
        {
            if (editor.FilePath is { } bpPath)
            {
                ((IWorkspaceHostContext)this).ToggleBreakpoint(bpPath, lineNum);
                if (_breakpoints.TryGetValue(bpPath, out var set))
                    editor.SetBreakpoints(set);
                else
                    editor.SetBreakpoints(new HashSet<int>());
            }
        };
        editor.LiveDiagnosticsUpdated += (_, diags) =>
        {
            if (ReferenceEquals(editor, _dockFactory.ActiveEditor))
            {
                _problemsView.SetDiagnostics(diags);
                _dockFactory.UpdateProblemsCount(diags.Count);
            }
        };
        editor.GoToDefinitionRequested += async (_, loc) =>
        {
            if (File.Exists(loc.FilePath))
                await OpenPathAsync(loc.FilePath);
            _dockFactory.ActiveEditor?.NavigateTo(loc.Line + 1, loc.Column + 1);
        };
    }

    private async Task OpenFolderAsync()
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Open workspace folder",
                AllowMultiple = false
            });
            if (folders.Count == 0)
                return;
            var path = folders[0].TryGetLocalPath();
            if (path is null)
            {
                StatusText.Text = "This folder is not available through the local file system.";
                return;
            }

            await OpenWorkspaceDirectoryAsync(path, discoverSolution: true);
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, "Workspace", $"Open folder failed: {ex.Message}");
            StatusText.Text = $"Could not open folder: {ex.Message}";
            _notifications.Notify(NotificationSeverity.Error, "Open Folder Failed", ex.Message, "Workspace");
        }
    }

    private async Task OpenSolutionAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open .NET / Visual Studio Solution or Project",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Solutions & Projects") { Patterns = ["*.slnx", "*.sln", "*.csproj", "*.fsproj", "*.vbproj"] },
                    new FilePickerFileType("All files") { Patterns = ["*.*"] }
                ]
            });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path)
                return;

            var sol = _solutionService.LoadFromSolutionOrProject(path);
            await OpenWorkspaceDirectoryAsync(sol.RootDirectory, discoverSolution: false);
            var label = Path.GetFileName(sol.SolutionPath ?? path);
            _notifications.Notify(NotificationSeverity.Success, "Solution Loaded",
                $"{label} ({sol.Projects.Count} project(s), startup: {sol.StartupProject?.Name ?? "none"})",
                "Solution");
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, "Solution", $"Open solution failed: {ex.Message}");
            _notifications.Notify(NotificationSeverity.Error, "Open Solution Failed", ex.Message, "Solution");
        }
    }

    private async Task OpenWorkspaceDirectoryAsync(string path, bool discoverSolution)
    {
        _workspaceRoot = path;
        _fileTree.SetWorkspaceRoot(path);
        _terminalHost.SetWorkingDirectory(path);
        await _gitStudio.SetWorkingDirectoryAsync(path);
        if (discoverSolution)
            _solutionService.DiscoverInFolder(path);
        _dockFactory.ActivateTool("Explorer");
        WorkspaceChanged?.Invoke(this, EventArgs.Empty);
        StatusText.Text = $"Workspace opened: {path}";
        _settingsService.RecordRecentWorkspace(path);
        RebuildRecentMenu();
    }

    private async Task OpenFileAsync()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Open source file",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Source files") { Patterns = ["*.sol", "*.cs", "*.json", "*.md", "*.ts", "*.js", "*.py", "*.ps1", "*.sh"] },
                    new FilePickerFileType("All files") { Patterns = ["*.*"] }
                ]
            });
            if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
                await OpenPathAsync(path);
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, "Editor", $"Open file failed: {ex.Message}");
            StatusText.Text = $"Could not open file: {ex.Message}";
        }
    }

    private async Task OpenPathAsync(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var existing = _dockFactory.GetAllEditors().FirstOrDefault(e =>
                e.FilePath is not null && string.Equals(e.FilePath, fullPath,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
            if (existing is not null)
            {
                _dockFactory.OpenDocument(existing);
                return;
            }

            var content = await File.ReadAllTextAsync(fullPath);
            var editor = new DocumentEditorView(fullPath, content, _extensions.Snapshot, _currentTheme);
            AttachEditorEvents(editor);
            editor.SetDiagnostics(_allDiagnostics);
            _dockFactory.OpenDocument(editor);
            StatusText.Text = $"Opened {Path.GetFileName(fullPath)}";
            _settingsService.RecordRecentFile(fullPath);
            RebuildRecentMenu();
            PromptPreviewForFile(fullPath);
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, "Editor", $"Could not open '{path}': {ex.Message}");
            StatusText.Text = $"Could not open file: {ex.Message}";
        }
    }

    private async Task<bool> SaveActiveFileAsync(bool forceSaveAs)
    {
        var editor = _dockFactory.ActiveEditor;
        if (editor is null)
            return false;

        try
        {
            if (forceSaveAs || editor.FilePath is null)
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "Save source file",
                    SuggestedFileName = editor.FilePath is null ? "Contract.sol" : Path.GetFileName(editor.FilePath),
                    DefaultExtension = "sol",
                    FileTypeChoices =
                    [
                        new FilePickerFileType("Solidity source") { Patterns = ["*.sol"] },
                        new FilePickerFileType("C# source") { Patterns = ["*.cs"] },
                        new FilePickerFileType("All files") { Patterns = ["*.*"] }
                    ]
                });
                if (file is null || file.TryGetLocalPath() is not { } savePath)
                    return false;
                editor.SetFilePath(savePath);
            }

            await File.WriteAllTextAsync(editor.FilePath!, editor.Editor.Text);
            editor.MarkSaved();
            _fileTree.Refresh();
            await _gitStudio.RefreshAsync();
            StatusText.Text = $"Saved {Path.GetFileName(editor.FilePath)}";
            return true;
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, "Editor", $"Save failed: {ex.Message}");
            StatusText.Text = $"Could not save file: {ex.Message}";
            return false;
        }
    }

    private async Task BuildActiveAsync()
    {
        if (_buildCts is not null)
            return;

        var editor = _dockFactory.ActiveEditor;
        if (editor is null)
        {
            StatusText.Text = "Open a file before building.";
            return;
        }

        if (editor.FilePath is null)
        {
            var saved = await SaveActiveFileAsync(forceSaveAs: false);
            if (!saved || editor.FilePath is null)
            {
                StatusText.Text = "Save the source file before building.";
                return;
            }
        }

        var activePath = editor.FilePath;
        var extension = Path.GetExtension(activePath);
        var language = _extensions.Snapshot.Languages.FirstOrDefault(candidate =>
            candidate.FileExtensions.Any(fe => fe.Equals(extension, StringComparison.OrdinalIgnoreCase)));
        var provider = language is null
            ? null
            : _extensions.Snapshot.BuildProviders.FirstOrDefault(p => p.LanguageId.Equals(language.Id, StringComparison.OrdinalIgnoreCase));

        if (provider is null)
        {
            StatusText.Text = $"No active build provider supports '{extension}'.";
            return;
        }

        _buildOutputView.Clear();
        _allDiagnostics.Clear();
        _problemsView.SetDiagnostics(_allDiagnostics);
        _dockFactory.UpdateProblemsCount(0);
        foreach (var ed in _dockFactory.GetAllEditors())
            ed.SetDiagnostics(_allDiagnostics);

        _dockFactory.ActivateTool("BuildOutput");
        _buildCts = new CancellationTokenSource();
        StatusText.Text = $"Building with {language!.DisplayName}...";
        _buildOutputView.AddLine($"Build started for {activePath}");

        var progress = new Progress<ProcessOutputLine>(line =>
            Dispatcher.UIThread.Post(() => _buildOutputView.AddLine((line.IsError ? "[stderr] " : "") + line.Text)));
        var root = _workspaceRoot is not null && IsWithin(_workspaceRoot, activePath)
            ? _workspaceRoot
            : Path.GetDirectoryName(activePath)!;

        try
        {
            var result = await provider.BuildAsync(new BuildRequest(activePath, editor.Editor.Text, root), progress, _buildCts.Token);
            _allDiagnostics.AddRange(result.Diagnostics);
            _problemsView.SetDiagnostics(_allDiagnostics);
            _dockFactory.UpdateProblemsCount(_allDiagnostics.Count);
            foreach (var ed in _dockFactory.GetAllEditors())
                ed.SetDiagnostics(_allDiagnostics);

            foreach (var diagnostic in result.Diagnostics)
            {
                var location = diagnostic.FilePath is null
                    ? string.Empty
                    : $"{diagnostic.FilePath}({diagnostic.StartLine + 1},{diagnostic.StartColumn + 1}): ";
                _buildOutputView.AddLine($"{location}{diagnostic.Severity} {diagnostic.Code}: {diagnostic.Message}");
            }
            _buildOutputView.AddLine(result.Output);

            if (result.Diagnostics.Count > 0)
                _dockFactory.ActivateTool("Problems");

            StatusText.Text = result.Succeeded
                ? $"Build succeeded · {result.Toolchain ?? language.DisplayName}"
                : $"Build failed · {result.Diagnostics.Count} diagnostic(s) · {result.Toolchain ?? language.DisplayName}";
        }
        catch (OperationCanceledException)
        {
            _buildOutputView.AddLine("[canceled] Build was canceled by the user.");
            StatusText.Text = "Build canceled";
        }
        catch (Exception ex)
        {
            _logger.Log(LogLevel.Error, "Build", ex.ToString());
            _buildOutputView.AddLine(ex.ToString());
            StatusText.Text = $"Build failed: {ex.Message}";
        }
        finally
        {
            _buildCts?.Dispose();
            _buildCts = null;
        }
    }

    private Task CancelBuildAsync()
    {
        if (_buildCts is not null)
        {
            StatusText.Text = "Canceling build...";
            _buildCts.Cancel();
        }
        return Task.CompletedTask;
    }

    private async Task CleanSolutionAsync() => await RunDotNetTargetAsync("clean", "Cleaning solution...");

    private async Task RebuildSolutionAsync()
    {
        await RunDotNetTargetAsync("clean", "Cleaning solution...");
        await RunDotNetTargetAsync("build", "Rebuilding solution...");
    }

    private async Task RunDotNetTargetAsync(string verb, string statusLabel)
    {
        var target = _solutionService.Current?.SolutionPath ?? _solutionService.Current?.StartupProject?.FullPath;
        if (target is null && _workspaceRoot is null)
        {
            _notifications.Notify(NotificationSeverity.Warning, "No .NET Solution",
                "Open a .sln/.slnx/.csproj or workspace folder first.", "Build");
            return;
        }

        var dotnet = await _compilerResolver.ResolveAsync(new CompilerRequest("dotnet", _workspaceRoot ?? Path.GetDirectoryName(target)!));
        if (!dotnet.IsResolved || dotnet.Toolchain is null)
        {
            _notifications.Notify(NotificationSeverity.Error, ".NET SDK Missing", dotnet.Message, "Build",
                "Toolchain Health", () => _dockFactory.ActivateTool("ToolchainHealth"));
            return;
        }

        _buildOutputView.Clear();
        _dockFactory.ActivateTool("BuildOutput");
        _buildCts = new CancellationTokenSource();
        StopRunButton.IsVisible = true;
        StatusText.Text = statusLabel;
        var args = target is not null ? new[] { verb, target } : new[] { verb };
        var progress = new Progress<ProcessOutputLine>(line =>
            Dispatcher.UIThread.Post(() => _buildOutputView.AddLine((line.IsError ? "[stderr] " : "") + line.Text)));
        try
        {
            var res = await _processRunner.RunAsync(
                new ProcessRequest(dotnet.Toolchain.ExecutablePath, args, _workspaceRoot ?? Path.GetDirectoryName(target)!),
                progress, _buildCts.Token);
            StatusText.Text = res.ExitCode == 0 ? $".NET {verb} succeeded" : $".NET {verb} failed (exit {res.ExitCode})";
            if (res.ExitCode != 0)
                _notifications.Notify(NotificationSeverity.Error, $".NET {verb} Failed", $"Exit code {res.ExitCode}. Check Build Output.", "Build");
            else
                _notifications.Notify(NotificationSeverity.Success, $".NET {verb} Succeeded", Path.GetFileName(target ?? _workspaceRoot) ?? "Workspace", "Build");
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = $"{verb} canceled";
        }
        finally
        {
            StopRunButton.IsVisible = false;
            _buildCts?.Dispose();
            _buildCts = null;
        }
    }

    private async Task RunWithoutDebuggingAsync()
    {
        var startup = _solutionService.Current?.StartupProject;
        if (startup is null)
        {
            if (_dockFactory.ActiveEditor?.FilePath is { } activeFile)
            {
                var ext = Path.GetExtension(activeFile).ToLowerInvariant();
                if (ext == ".py")
                {
                    await RunExternalCommandAsync("python", [activeFile], Path.GetDirectoryName(activeFile)!);
                    return;
                }
                if (ext is ".js" or ".mjs")
                {
                    await RunExternalCommandAsync("node", [activeFile], Path.GetDirectoryName(activeFile)!);
                    return;
                }
            }
            _notifications.Notify(NotificationSeverity.Warning, "No Startup Project",
                "Open a .NET solution or runnable .csproj via File -> Open Solution/Workspace...", "Run");
            return;
        }

        var dotnet = await _compilerResolver.ResolveAsync(new CompilerRequest("dotnet", Path.GetDirectoryName(startup.FullPath)!));
        if (!dotnet.IsResolved || dotnet.Toolchain is null)
        {
            _notifications.Notify(NotificationSeverity.Error, ".NET SDK Missing", dotnet.Message, "Run",
                "Toolchain Health", () => _dockFactory.ActivateTool("ToolchainHealth"));
            return;
        }

        await RunExternalCommandAsync(dotnet.Toolchain.ExecutablePath, ["run", "--project", startup.FullPath],
            Path.GetDirectoryName(startup.FullPath)!);
    }

    private async Task RunExternalCommandAsync(string exe, IReadOnlyList<string> args, string workingDir)
    {
        if (_runCts is not null)
        {
            _notifications.Notify(NotificationSeverity.Info, "Already Running", "Stop the active run first (Shift+F5).", "Run");
            return;
        }

        _buildOutputView.Clear();
        _dockFactory.ActivateTool("BuildOutput");
        _buildOutputView.AddLine($"Running: {exe} {string.Join(" ", args)}");
        _runCts = new CancellationTokenSource();
        StopRunButton.IsVisible = true;
        StatusText.Text = $"Running {Path.GetFileName(exe)}...";
        var progress = new Progress<ProcessOutputLine>(line =>
            Dispatcher.UIThread.Post(() => _buildOutputView.AddLine((line.IsError ? "[stderr] " : "") + line.Text)));
        try
        {
            var res = await _processRunner.RunAsync(new ProcessRequest(exe, args, workingDir), progress, _runCts.Token);
            StatusText.Text = $"Process exited with code {res.ExitCode}";
        }
        catch (OperationCanceledException)
        {
            _buildOutputView.AddLine("[stopped] Process terminated by user.");
            StatusText.Text = "Run stopped";
        }
        catch (Exception ex)
        {
            _notifications.Notify(NotificationSeverity.Error, "Run Failed", ex.Message, "Run");
        }
        finally
        {
            StopRunButton.IsVisible = false;
            _runCts?.Dispose();
            _runCts = null;
        }
    }

    private Task StartDebuggingAsync()
    {
        _dockFactory.ActivateTool("Debugger");
        StatusText.Text = "Debugger ready (set breakpoints with F9, then launch in Debugger panel)";
        return Task.CompletedTask;
    }

    private Task StopRunningOrBuildAsync()
    {
        _buildCts?.Cancel();
        _runCts?.Cancel();
        StatusText.Text = "Stopping active process...";
        return Task.CompletedTask;
    }

    private async Task ShowQuickOpenAsync()
    {
        var root = _workspaceRoot ?? Environment.CurrentDirectory;
        var win = new QuickOpenWindow(root, OpenPathAsync);
        await win.ShowDialog(this);
    }

    private async Task ShowSearchEverywhereAsync()
    {
        var root = _workspaceRoot ?? Environment.CurrentDirectory;
        var win = new SearchEverywhereWindow(root, _extensions.Snapshot.LanguageServices,
            (path, line, col) => ((IWorkspaceHostContext)this).OpenFileAsync(path, line, col));
        await win.ShowDialog(this);
    }

    private async Task ShowNewProjectWizardAsync()
    {
        var win = new NewProjectWindow(_processRunner, _workspaceRoot, dir => OpenWorkspaceDirectoryAsync(dir, discoverSolution: true));
        await win.ShowDialog(this);
    }

    private void ApplyIdeSettings(IdeSettings s)
    {
        foreach (var ed in _dockFactory.GetAllEditors())
        {
            ed.Editor.FontSize = s.EditorFontSize;
            ed.Editor.Options.IndentationSize = s.TabSize;
            ed.Editor.WordWrap = s.WordWrap;
            ed.SetShowWhitespace(s.ShowWhitespace);
            ed.SetColumnRuler(s.ShowColumnRuler);
        }
        if (Enum.TryParse<ThemeName>(s.EditorTheme, ignoreCase: true, out var theme))
            _ = ApplyEditorThemeAsync(theme);
        if (Enum.TryParse<BackgroundMode>(s.BackgroundMode, ignoreCase: true, out var bg))
            _background.ApplyMode(bg);
        _background.ApplyDimOpacity(s.BackgroundDimOpacity);
    }

    private async Task ShowGoToLineAsync()
    {
        var editor = _dockFactory.ActiveEditor;
        if (editor is null) return;

        var box = new TextBox { PlaceholderText = $"Line number (1 - {editor.Editor.Document.LineCount})", FontSize = 13 };
        var dialog = new Window
        {
            Title = "Go to Line",
            Width = 340,
            Height = 120,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#151820"))
        };
        var goBtn = new Button { Content = "Go", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Padding = new Thickness(12, 5) };
        void Submit()
        {
            if (int.TryParse(box.Text?.Trim(), out var line))
                editor.GoToLine(line);
            dialog.Close();
        }
        goBtn.Click += (_, _) => Submit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Submit(); else if (e.Key == Key.Escape) dialog.Close(); };
        dialog.Content = new StackPanel { Spacing = 8, Margin = new Thickness(14), Children = { box, goBtn } };
        dialog.Opened += (_, _) => box.Focus();
        await dialog.ShowDialog(this);
    }

    private Task ApplyEditorThemeAsync(ThemeName themeName)
    {
        _currentTheme = themeName;
        foreach (var editor in _dockFactory.GetAllEditors())
            editor.ApplyTheme(themeName);
        StatusText.Text = $"Applied theme: {themeName}";
        return Task.CompletedTask;
    }

    private async Task OnWindowOpenedAsync()
    {
        try
        {
            await _licenseService.ValidateHeartbeatAsync();
            if (_licenseService.Current.IsLockedOut)
            {
                await ShowLicenseModalAsync(isLockout: true);
            }
        }
        catch { }

        try
        {
            if (_settingsService.Current.RestoreSessionOnStartup)
            {
                if (!string.IsNullOrWhiteSpace(_settingsService.Current.LastWorkspace) && Directory.Exists(_settingsService.Current.LastWorkspace))
                    await OpenWorkspaceDirectoryAsync(_settingsService.Current.LastWorkspace, discoverSolution: true);
                foreach (var f in _settingsService.Current.LastOpenFiles.Where(File.Exists).Take(12))
                    await OpenPathAsync(f);
            }
        }
        catch { }

        _ = Task.Run(async () =>
        {
            try
            {
                var check = await _updateService.CheckForUpdatesAsync();
                if (check.UpdateAvailable)
                    Dispatcher.UIThread.Post(async () => await ShowUpdaterModalAsync(check));
            }
            catch { }
        });
    }

    private void ApplyLicenseSnapshot(LicenseSnapshot snap)
    {
        TopLicenseBadge.Update(snap);
        StatusLicenseBadge.Update(snap);
    }

    private async Task ShowLicenseModalAsync(bool isLockout)
    {
        var win = new LicenseWindow(_licenseService, UpdateService.CurrentVersion, isLockout);
        await win.ShowDialog(this);
    }

    private async Task ShowUpdaterModalAsync(UpdateCheckResult? initialResult)
    {
        var win = new UpdaterWindow(_updateService, initialResult);
        await win.ShowDialog(this);
    }

    private async Task ShowAboutAsync()
    {
        var dialog = new Window
        {
            Title = "About Mahakala",
            Width = 600,
            Height = 520,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#191C23"))
        };

        static Button MakeLinkBtn(string label, string url)
        {
            var btn = new Button
            {
                Content = label,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 5),
                FontSize = 11
            };
            btn.Click += (_, _) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
                catch { }
            };
            return btn;
        }

        var licenseText = LoadLicenseAgreementText();
        var licenseBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Text = licenseText,
            FontFamily = new FontFamily("Consolas, Menlo, Monospace"),
            FontSize = 11,
            Height = 200,
            Background = new SolidColorBrush(Color.Parse("#0F1116")),
            Foreground = new SolidColorBrush(Color.Parse("#C9CDD6"))
        };

        var okBtn = new Button
        {
            Content = "Close",
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 6),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right
        };
        okBtn.Click += (_, _) => dialog.Close();

        var links = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            Children =
            {
                MakeLinkBtn("GitHub: indoctrinatedrecluse", "https://github.com/indoctrinatedrecluse/"),
                MakeLinkBtn("Portfolio Website", "https://portfolio-flutter-78bcf.web.app/")
            }
        };

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = $"Mahakala IDE v{UpdateService.CurrentVersion}", FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#D5A65A")) },
                new TextBlock { Text = "Created by Abhishek Mitra (indoctrinatedrecluse)", FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#ECE9E2")) },
                new TextBlock { Text = "Cross-platform Solidity & .NET IDE built with Avalonia UI, Dock.Avalonia, AvaloniaEdit + TextMate, Roslyn/MSBuild, Git/GitHub CLI Studio, ConPTY, and Licensor.", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) },
                links,
                new TextBlock { Text = $"Log file: {_logger.LogFilePath}", FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#8D929E")) },
                new TextBlock { Text = "LICENSE", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#8D929E")) },
                licenseBox,
                okBtn
            }
        };
        await dialog.ShowDialog(this);
    }

    private static string LoadLicenseAgreementText()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "LICENSE"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "LICENSE"))
        };
        foreach (var path in candidates)
        {
            if (File.Exists(path))
                return File.ReadAllText(path);
        }
        return "Copyright (c) 2026 Abhishek Mitra (indoctrinatedrecluse). All Rights Reserved.\nContact abmitra1999@gmail.com for written permission to modify, redistribute, or sell.";
    }

    private void OnExtensionsChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var editor in _dockFactory.GetAllEditors())
                editor.RefreshExtensions(_extensions.Snapshot);
            UpdateActiveEditorStatus(_dockFactory.ActiveEditor);
            UpdateExtensionStatus();
            NotifyExtensionIssues();
        });
    }

    private void UpdateNotificationBell()
    {
        var unread = _notifications.UnreadCount;
        NotificationBellButton.Content = unread > 0 ? $"🔔 {unread}" : $"🔔 {_notifications.History.Count}";
        NotificationBellButton.Foreground = new SolidColorBrush(Color.Parse(unread > 0 ? "#D5A65A" : "#AEB3BD"));
    }

    private void UpdateSolutionStatus(ActiveSolutionInfo? sol)
    {
        if (sol is null)
        {
            SolutionStatus.Text = string.Empty;
            return;
        }
        var name = sol.SolutionPath is not null ? Path.GetFileName(sol.SolutionPath) : $"{sol.Projects.Count} proj";
        var startup = sol.StartupProject is not null ? $" ({sol.StartupProject.Name})" : string.Empty;
        SolutionStatus.Text = $"◈ {name}{startup}";
        PromptPreviewForSolution(sol);
    }

    private Task PreviewActiveStackAsync()
    {
        var path = _dockFactory.ActiveEditor?.FilePath;
        var ext = path is null ? string.Empty : Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".axaml")
        {
            _dockFactory.ActivateTool("AvaloniaPreview");
            return Task.CompletedTask;
        }
        if (ext == ".xaml")
        {
            _dockFactory.ActivateTool("WpfPreview");
            return Task.CompletedTask;
        }
        if (ext is ".html" or ".htm" or ".md" or ".razor" or ".cshtml")
        {
            _dockFactory.ActivateTool("WebPreview");
            return Task.CompletedTask;
        }
        if (_solutionService.Current?.StartupProject?.Sdk.Contains(".Web", StringComparison.OrdinalIgnoreCase) == true)
        {
            _dockFactory.ActivateTool("WebPreview");
            return Task.CompletedTask;
        }
        _dockFactory.ActivateTool("HotReload");
        return Task.CompletedTask;
    }

    private void PromptPreviewForFile(string fullPath)
    {
        var ext = Path.GetExtension(fullPath).ToLowerInvariant();
        if (ext == ".axaml" && _promptedPreviewKinds.Add("axaml"))
        {
            _notifications.Notify(NotificationSeverity.Info, "Avalonia UI Preview Available",
                $"Open AXAML Live Preview to render {Path.GetFileName(fullPath)} inline.",
                "Preview", "Open AXAML Preview", () => _dockFactory.ActivateTool("AvaloniaPreview"));
        }
        else if (ext == ".xaml" && _promptedPreviewKinds.Add("xaml"))
        {
            _notifications.Notify(NotificationSeverity.Info, "WPF XAML Preview Available",
                $"Render {Path.GetFileName(fullPath)} using the Windows WPF out-of-process designer.",
                "Preview", "Open WPF Preview", () => _dockFactory.ActivateTool("WpfPreview"));
        }
        else if (ext is ".html" or ".htm" or ".razor" or ".cshtml" or ".md" && _promptedPreviewKinds.Add("web"))
        {
            _notifications.Notify(NotificationSeverity.Info, "Web / Markdown Preview Available",
                $"Preview {Path.GetFileName(fullPath)} or a running Blazor/ASP.NET localhost URL.",
                "Preview", "Open Web Preview", () => _dockFactory.ActivateTool("WebPreview"));
        }
    }

    private void PromptPreviewForSolution(ActiveSolutionInfo sol)
    {
        if (sol.Projects.Any(p => p.Sdk.Contains(".Web", StringComparison.OrdinalIgnoreCase)) && _promptedPreviewKinds.Add("sln-web"))
        {
            _notifications.Notify(NotificationSeverity.Info, "Web / Blazor Project Detected",
                "Run with Ctrl+F5 and preview your app inside Web & Blazor Live Preview.",
                "Preview", "Open Web Preview", () => _dockFactory.ActivateTool("WebPreview"));
        }
        else if (sol.Projects.Any(p => p.Sdk.Contains("Maui", StringComparison.OrdinalIgnoreCase)) && _promptedPreviewKinds.Add("sln-maui"))
        {
            _notifications.Notify(NotificationSeverity.Info, ".NET MAUI Project Detected",
                "Use .NET Run & Watch (Hot Reload) to deploy and live-reload to your emulator/device.",
                "Preview", "Open Hot Reload", () => _dockFactory.ActivateTool("HotReload"));
        }
    }

    private void NotifyExtensionIssues()
    {
        foreach (var ext in _extensions.Snapshot.Extensions)
        {
            if (ext.State == ExtensionState.Failed)
            {
                _notifications.Notify(NotificationSeverity.Error, $"Extension Failed: {ext.Name}", ext.Message,
                    "ExtensionManager", "Extensions", () => new ExtensionManagerWindow(_extensions).Show(this));
            }
            else if (ext.State == ExtensionState.Conflict)
            {
                _notifications.Notify(NotificationSeverity.Warning, $"Extension Conflict: {ext.Name}", ext.Message,
                    "ConflictEngine", "Extensions", () => new ExtensionManagerWindow(_extensions).Show(this));
            }
        }
    }

    private void UpdateExtensionStatus()
    {
        var active = _extensions.Snapshot.Extensions.Count(e => e.State == ExtensionState.Active);
        var conflicts = _extensions.Snapshot.Extensions.Count(e => e.State == ExtensionState.Conflict);
        StatusText.Text = conflicts > 0
            ? $"{active} extensions active · {conflicts} conflict(s) detected"
            : $"{active} extensions active";
    }

    private void UpdateActiveEditorStatus(DocumentEditorView? editor)
    {
        if (editor is null)
        {
            DocumentTitle.Text = "Mahakala";
            LanguageStatus.Text = "No active editor";
            CaretStatus.Text = "UTF-8";
            return;
        }
        var name = editor.FilePath is null ? "Untitled.sol" : Path.GetFileName(editor.FilePath);
        DocumentTitle.Text = editor.IsDirty ? $"{name} *" : name;
        LanguageStatus.Text = editor.LanguageDisplayName;
        UpdateCaretStatus(editor);
    }

    private void UpdateCaretStatus(DocumentEditorView editor)
    {
        var loc = editor.Editor.TextArea.Caret.Location;
        CaretStatus.Text = $"Ln {loc.Line}, Col {loc.Column}   ·   UTF-8";
    }

    private static bool IsWithin(string root, string path)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(path));
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    // IWorkspaceHostContext implementation for UI extensions
    string? IWorkspaceHostContext.WorkspaceRoot => _workspaceRoot;
    string? IWorkspaceHostContext.ActiveFilePath => _dockFactory.ActiveEditor?.FilePath;
    string? IWorkspaceHostContext.ActiveDocumentText => _dockFactory.ActiveEditor?.Editor.Text;
    int IWorkspaceHostContext.ActiveCaretOffset => _dockFactory.ActiveEditor?.Editor.CaretOffset ?? 0;
    IReadOnlyList<ILanguageServiceProvider> IWorkspaceHostContext.LanguageServices => _extensions.Snapshot.LanguageServices;
    IReadOnlyList<SnippetContribution> IWorkspaceHostContext.Snippets =>
        _extensions.Snapshot.Snippets.Concat(_dynamicSnippets).ToArray();

    IReadOnlyDictionary<string, IReadOnlySet<int>> IWorkspaceHostContext.GetAllBreakpoints() =>
        _breakpoints.ToDictionary(p => p.Key, p => (IReadOnlySet<int>)new HashSet<int>(p.Value), StringComparer.OrdinalIgnoreCase);

    void IWorkspaceHostContext.ToggleBreakpoint(string filePath, int line)
    {
        var full = Path.GetFullPath(filePath);
        if (!_breakpoints.TryGetValue(full, out var set))
            _breakpoints[full] = set = [];
        if (!set.Add(line))
            set.Remove(line);
        StatusText.Text = set.Contains(line)
            ? $"Breakpoint set at {Path.GetFileName(full)}:{line}"
            : $"Breakpoint removed at {Path.GetFileName(full)}:{line}";
    }

    void IWorkspaceHostContext.RegisterDynamicSnippet(SnippetContribution snippet)
    {
        _dynamicSnippets.RemoveAll(s => s.LanguageId.Equals(snippet.LanguageId, StringComparison.OrdinalIgnoreCase)
                                       && s.Prefix.Equals(snippet.Prefix, StringComparison.OrdinalIgnoreCase));
        _dynamicSnippets.Add(snippet);
    }

    private Task ToggleBreakpointOnCurrentLineAsync()
    {
        if (_dockFactory.ActiveEditor is { FilePath: { } path } ed)
            ((IWorkspaceHostContext)this).ToggleBreakpoint(path, ed.Editor.TextArea.Caret.Line);
        return Task.CompletedTask;
    }

    private async Task FindAllReferencesAsync()
    {
        var editor = _dockFactory.ActiveEditor;
        if (editor is null) return;
        var svc = _extensions.Snapshot.LanguageServices.FirstOrDefault(s => s.LanguageId.Equals(editor.LanguageId, StringComparison.OrdinalIgnoreCase));
        if (svc is null) return;

        var path = editor.FilePath ?? Path.Combine(Path.GetTempPath(), "Scratch.cs");
        var refs = await svc.FindReferencesAsync(new BuildRequest(path, editor.Editor.Text, _workspaceRoot ?? Path.GetDirectoryName(path)!), editor.Editor.CaretOffset);
        _buildOutputView.Clear();
        foreach (var r in refs)
            _buildOutputView.AddLine($"{r.FilePath}({r.Line + 1},{r.Column + 1}): Reference");
        _dockFactory.ActivateTool("BuildOutput");
        StatusText.Text = $"Found {refs.Count} reference(s).";
    }

    private async Task RenameSymbolAsync()
    {
        var editor = _dockFactory.ActiveEditor;
        if (editor is null) return;
        var svc = _extensions.Snapshot.LanguageServices.FirstOrDefault(s => s.LanguageId.Equals(editor.LanguageId, StringComparison.OrdinalIgnoreCase));
        if (svc is null) return;

        var box = new TextBox { PlaceholderText = "New symbol name...", MinWidth = 280 };
        string? newName = null;
        var dlg = new Window
        {
            Title = "Rename Symbol",
            Width = 340,
            Height = 135,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Background = new SolidColorBrush(Color.Parse("#191C23"))
        };
        var ok = new Button { Content = "Rename", IsDefault = true };
        ok.Click += (_, _) => { newName = box.Text?.Trim(); dlg.Close(); };
        dlg.Content = new StackPanel
        {
            Margin = new Thickness(14),
            Spacing = 10,
            Children = { box, ok }
        };
        await dlg.ShowDialog(this);
        if (string.IsNullOrWhiteSpace(newName)) return;

        var path = editor.FilePath ?? Path.Combine(Path.GetTempPath(), "Scratch.cs");
        var edits = await svc.RenameSymbolAsync(new BuildRequest(path, editor.Editor.Text, _workspaceRoot ?? Path.GetDirectoryName(path)!), editor.Editor.CaretOffset, newName);
        foreach (var edit in edits)
        {
            await File.WriteAllTextAsync(edit.FilePath, edit.NewContent);
            var openEd = _dockFactory.GetAllEditors().FirstOrDefault(e => e.FilePath is not null && e.FilePath.Equals(edit.FilePath, StringComparison.OrdinalIgnoreCase));
            if (openEd is not null)
            {
                openEd.Editor.Text = edit.NewContent;
                openEd.MarkSaved();
            }
        }
        StatusText.Text = $"Renamed symbol across {edits.Count} file(s).";
    }

    async Task IWorkspaceHostContext.OpenFileAsync(string path, int? line, int? column)
    {
        await OpenPathAsync(path);
        if (line is not null)
            _dockFactory.ActiveEditor?.NavigateTo(line.Value, column ?? 1);
    }

    async Task IWorkspaceHostContext.RefreshWorkspaceAsync()
    {
        _fileTree.Refresh();
        SyncOpenEditorsFromDisk();
        await _gitStudio.RefreshAsync();
    }

    private void SyncOpenEditorsFromDisk()
    {
        if (!_settingsService.Current.AutoSaveAiEdits)
            return;
        foreach (var ed in _dockFactory.GetAllEditors())
        {
            if (ed.FilePath is null || !File.Exists(ed.FilePath) || ed.IsDirty)
                continue;
            try
            {
                var diskText = File.ReadAllText(ed.FilePath);
                if (!string.Equals(ed.Editor.Text, diskText, StringComparison.Ordinal))
                    ed.ReloadFromDisk(diskText);
            }
            catch { }
        }
    }

    private async void MainWindow_OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_forceClosing)
        {
            var dirty = _dockFactory.GetAllEditors().Where(ed => ed.IsDirty).ToList();
            if (dirty.Count > 0)
            {
                e.Cancel = true;
                var choice = await PromptSaveUnsavedAsync(dirty.Count == 1
                    ? $"Save changes to {Path.GetFileName(dirty[0].FilePath ?? "Untitled")}?"
                    : $"Save changes to {dirty.Count} modified files?");
                if (choice is null)
                    return;
                if (choice == true)
                {
                    foreach (var d in dirty)
                    {
                        if (d.FilePath is not null)
                        {
                            await File.WriteAllTextAsync(d.FilePath, d.Editor.Text);
                            d.MarkSaved();
                        }
                    }
                }
                _forceClosing = true;
                Close();
                return;
            }
        }

        _settingsService.SaveSessionFiles(_dockFactory.GetAllEditors()
            .Where(ed => ed.FilePath is not null)
            .Select(ed => ed.FilePath!));

        _runCts?.Cancel();
        _buildCts?.Cancel();
        _background.Dispose();
        await _terminalHost.DisposeAsync();
    }

    private async void OnWindowDropAsync(object? sender, DragEventArgs e)
    {
        try
        {
            var items = e.DataTransfer?.TryGetFiles();
            if (items is null) return;
            foreach (var item in items)
            {
                if (item.TryGetLocalPath() is not { } localPath)
                    continue;
                if (Directory.Exists(localPath))
                    await OpenWorkspaceDirectoryAsync(localPath, discoverSolution: true);
                else if (File.Exists(localPath))
                    await OpenPathAsync(localPath);
            }
        }
        catch { }
    }

    private async Task<bool> CloseEditorWithGuardAsync(DocumentEditorView editor)
    {
        if (editor.IsDirty)
        {
            var name = Path.GetFileName(editor.FilePath ?? "Untitled");
            var choice = await PromptSaveUnsavedAsync($"Save changes to {name} before closing?");
            if (choice is null)
                return false;
            if (choice == true)
            {
                if (editor.FilePath is not null)
                {
                    await File.WriteAllTextAsync(editor.FilePath, editor.Editor.Text);
                    editor.MarkSaved();
                }
                else
                {
                    var saved = await SaveActiveFileAsync(forceSaveAs: true);
                    if (!saved) return false;
                }
            }
        }
        if (editor.FilePath is not null)
            _closedTabs.Push(editor.FilePath);
        _dockFactory.CloseEditorDocument(editor);
        return true;
    }

    private async Task ReopenClosedTabAsync()
    {
        while (_closedTabs.Count > 0)
        {
            var path = _closedTabs.Pop();
            if (File.Exists(path))
            {
                await OpenPathAsync(path);
                return;
            }
        }
        StatusText.Text = "No recently closed tabs to reopen.";
    }

    private async Task CloseOtherTabsAsync()
    {
        var active = _dockFactory.ActiveEditor;
        foreach (var ed in _dockFactory.GetAllEditors().Where(e => !ReferenceEquals(e, active)).ToList())
        {
            if (!await CloseEditorWithGuardAsync(ed))
                break;
        }
    }

    private async Task CloseSavedTabsAsync()
    {
        foreach (var ed in _dockFactory.GetAllEditors().Where(e => !e.IsDirty).ToList())
            await CloseEditorWithGuardAsync(ed);
    }

    private async Task CloseAllTabsAsync()
    {
        foreach (var ed in _dockFactory.GetAllEditors().ToList())
        {
            if (!await CloseEditorWithGuardAsync(ed))
                break;
        }
    }

    private async Task CopyActiveFilePathAsync()
    {
        if (_dockFactory.ActiveEditor?.FilePath is { } path && Clipboard is not null)
        {
            await Clipboard.SetTextAsync(path);
            StatusText.Text = $"Copied path: {path}";
        }
    }

    private Task RevealActiveFileAsync()
    {
        if (_dockFactory.ActiveEditor?.FilePath is { } path && File.Exists(path) && OperatingSystem.IsWindows())
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        return Task.CompletedTask;
    }

    private void RebuildRecentMenu()
    {
        RecentMenu.Items.Clear();
        foreach (var ws in _settingsService.Current.RecentWorkspaces.Where(Directory.Exists))
        {
            var item = new MenuItem { Header = $"Folder: {ws}" };
            item.Click += async (_, _) => await OpenWorkspaceDirectoryAsync(ws, discoverSolution: true);
            RecentMenu.Items.Add(item);
        }
        if (_settingsService.Current.RecentWorkspaces.Count > 0 && _settingsService.Current.RecentFiles.Count > 0)
            RecentMenu.Items.Add(new Separator());
        foreach (var f in _settingsService.Current.RecentFiles.Where(File.Exists))
        {
            var item = new MenuItem { Header = $"File: {f}" };
            item.Click += async (_, _) => await OpenPathAsync(f);
            RecentMenu.Items.Add(item);
        }
        if (RecentMenu.Items.Count == 0)
            RecentMenu.Items.Add(new MenuItem { Header = "(Empty)", IsEnabled = false });
    }

    private async Task<bool?> PromptSaveUnsavedAsync(string prompt)
    {
        bool? result = null;
        var dlg = new Window
        {
            Title = "Unsaved Changes",
            Width = 400,
            Height = 145,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#191C23"))
        };
        var saveBtn = new Button { Content = "Save", Padding = new Thickness(12, 5) };
        var dontBtn = new Button { Content = "Don't Save", Padding = new Thickness(12, 5) };
        var cancelBtn = new Button { Content = "Cancel", Padding = new Thickness(12, 5) };
        saveBtn.Click += (_, _) => { result = true; dlg.Close(); };
        dontBtn.Click += (_, _) => { result = false; dlg.Close(); };
        cancelBtn.Click += (_, _) => { result = null; dlg.Close(); };

        dlg.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White, FontSize = 12.5 },
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { saveBtn, dontBtn, cancelBtn }
                }
            }
        };
        await dlg.ShowDialog(this);
        return result;
    }

    void IWorkspaceHostContext.SetStatusMessage(string message)
    {
        Dispatcher.UIThread.Post(() => StatusText.Text = message);
    }
}
