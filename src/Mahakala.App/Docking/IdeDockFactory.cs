using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Dock.Avalonia.Controls;
using Dock.Model.Avalonia;
using Dock.Model.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Mahakala.App.Views;
using Mahakala.Contracts;
using Mahakala.Core;
using Orientation = Dock.Model.Core.Orientation;

namespace Mahakala.App.Docking;

public sealed class IdeDockFactory : Factory
{
    private readonly FileTreeView _fileTree;
    private readonly GitStudioView _gitStudio;
    private readonly ProblemsView _problems;
    private readonly BuildOutputView _buildOutput;
    private readonly GitGraphView _gitGraph;
    private readonly TerminalHostView _terminal;
    private readonly LogsView _logs;
    private readonly IReadOnlyList<PanelContribution> _extensionPanels;
    private readonly IWorkspaceHostContext _hostContext;
    private readonly LicenseService _licenseService;
    private readonly Action _openLicenseModal;
    private readonly Dictionary<string, Tool> _toolsById = new(StringComparer.OrdinalIgnoreCase);

    private IRootDock? _rootDock;
    private IDocumentDock? _documentDock;
    private IToolDock? _leftDock;
    private IToolDock? _bottomDock;

    private Tool? _explorerTool;
    private Tool? _gitTool;
    private Tool? _problemsTool;
    private Tool? _buildOutputTool;
    private Tool? _gitGraphTool;
    private Tool? _terminalTool;
    private Tool? _logsTool;

    public IdeDockFactory(
        FileTreeView fileTree,
        GitStudioView gitStudio,
        ProblemsView problems,
        BuildOutputView buildOutput,
        GitGraphView gitGraph,
        TerminalHostView terminal,
        LogsView logs,
        IReadOnlyList<PanelContribution> extensionPanels,
        IWorkspaceHostContext hostContext,
        LicenseService licenseService,
        Action openLicenseModal)
    {
        _fileTree = fileTree;
        _gitStudio = gitStudio;
        _problems = problems;
        _buildOutput = buildOutput;
        _gitGraph = gitGraph;
        _terminal = terminal;
        _logs = logs;
        _extensionPanels = extensionPanels;
        _hostContext = hostContext;
        _licenseService = licenseService;
        _openLicenseModal = openLicenseModal;
    }

    public event EventHandler<DocumentEditorView?>? ActiveDocumentChanged;

    public override IRootDock CreateLayout()
    {
        _explorerTool = new Tool { Id = "Explorer", Title = "Explorer", Content = _fileTree, CanClose = false };
        _gitTool = new Tool { Id = "GitStudio", Title = "Source Control", Content = WrapPaidGate("Source Control (Git & GitHub)", () => _gitStudio), CanClose = false };

        _leftDock = new ToolDock
        {
            Id = "LeftToolDock",
            Proportion = 0.22,
            ActiveDockable = _explorerTool,
            VisibleDockables = CreateList<IDockable>(_explorerTool, _gitTool),
            Alignment = Alignment.Left
        };

        _documentDock = new DocumentDock
        {
            Id = "Documents",
            Proportion = 0.70,
            IsCollapsable = true,
            CanCreateDocument = false,
            VisibleDockables = CreateList<IDockable>()
        };

        _problemsTool = new Tool { Id = "Problems", Title = "Problems (0)", Content = _problems, CanClose = false };
        _buildOutputTool = new Tool { Id = "BuildOutput", Title = "Build Output", Content = _buildOutput, CanClose = false };
        _gitGraphTool = new Tool { Id = "GitGraph", Title = "Git Graph", Content = WrapPaidGate("Git Graph", () => _gitGraph), CanClose = false };
        _terminalTool = new Tool { Id = "Terminal", Title = "Terminal", Content = _terminal, CanClose = false };
        _logsTool = new Tool { Id = "Logs", Title = "Logs", Content = _logs, CanClose = false };

        _toolsById.Clear();
        _toolsById["Explorer"] = _explorerTool;
        _toolsById["GitStudio"] = _gitTool;
        _toolsById["Problems"] = _problemsTool;
        _toolsById["BuildOutput"] = _buildOutputTool;
        _toolsById["GitGraph"] = _gitGraphTool;
        _toolsById["Terminal"] = _terminalTool;
        _toolsById["Logs"] = _logsTool;

        var bottomDockables = new List<IDockable> { _problemsTool, _buildOutputTool, _gitGraphTool, _terminalTool, _logsTool };
        var leftDockables = new List<IDockable> { _explorerTool, _gitTool };

        foreach (var panel in _extensionPanels)
        {
            var captured = panel;
            var tool = new Tool
            {
                Id = panel.Id,
                Title = panel.Title,
                Content = WrapPaidGate(panel.Title, () => (Control)captured.CreateView(_hostContext)),
                CanClose = false
            };
            _toolsById[panel.Id] = tool;
            if (panel.PreferredDock.Equals("Left", StringComparison.OrdinalIgnoreCase))
                leftDockables.Add(tool);
            else
                bottomDockables.Add(tool);
        }

        _leftDock.VisibleDockables = CreateList(leftDockables.ToArray());

        _bottomDock = new ToolDock
        {
            Id = "BottomToolDock",
            Proportion = 0.30,
            ActiveDockable = _problemsTool,
            VisibleDockables = CreateList(bottomDockables.ToArray()),
            Alignment = Alignment.Bottom
        };

        var centerVertical = new ProportionalDock
        {
            Orientation = Orientation.Vertical,
            VisibleDockables = CreateList<IDockable>(
                _documentDock,
                new ProportionalDockSplitter(),
                _bottomDock)
        };

        var mainLayout = new ProportionalDock
        {
            Orientation = Orientation.Horizontal,
            VisibleDockables = CreateList<IDockable>(
                _leftDock,
                new ProportionalDockSplitter(),
                centerVertical)
        };

        var root = CreateRootDock();
        root.IsCollapsable = false;
        root.DefaultDockable = mainLayout;
        root.VisibleDockables = CreateList<IDockable>(mainLayout);
        _rootDock = root;
        return root;
    }

    public override void InitLayout(IDockable layout)
    {
        HostWindowLocator = new Dictionary<string, Func<IHostWindow?>>
        {
            [nameof(IDockWindow)] = () => new HostWindow()
        };

        base.InitLayout(layout);

        ActiveDockableChanged += (_, args) =>
        {
            if (args.Dockable is Document doc && doc.Content is DocumentEditorView editor)
                ActiveDocumentChanged?.Invoke(this, editor);
            else if (args.Dockable == _terminalTool)
                _terminal.EnsureStarted();
        };
        DockableClosed += (_, _) => SyncDocumentAreaCollapse();
        DockableRemoved += (_, _) => SyncDocumentAreaCollapse();
    }

    public Document? ActiveDocument => _documentDock?.ActiveDockable as Document;

    public DocumentEditorView? ActiveEditor => ActiveDocument?.Content as DocumentEditorView;

    public IEnumerable<DocumentEditorView> GetAllEditors()
    {
        if (_documentDock?.VisibleDockables is null)
            yield break;
        foreach (var dockable in _documentDock.VisibleDockables)
        {
            if (dockable is Document doc && doc.Content is DocumentEditorView editor)
                yield return editor;
        }
    }

    public Document OpenDocument(DocumentEditorView editorView)
    {
        if (_documentDock is null)
            throw new InvalidOperationException("Dock layout has not been initialized.");

        if (editorView.FilePath is not null)
        {
            var existing = _documentDock.VisibleDockables?
                .OfType<Document>()
                .FirstOrDefault(d => d.Content is DocumentEditorView ev
                    && ev.FilePath is not null
                    && string.Equals(ev.FilePath, editorView.FilePath,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
            if (existing is not null)
            {
                SetActiveDockable(existing);
                SetFocusedDockable(_documentDock, existing);
                return existing;
            }
        }

        var doc = new Document
        {
            Id = editorView.FilePath ?? $"Untitled-{Guid.NewGuid():N}",
            Title = FormatTitle(editorView),
            Content = editorView,
            CanClose = true
        };

        editorView.StateChanged += (_, _) => doc.Title = FormatTitle(editorView);

        AddDockable(_documentDock, doc);
        SetActiveDockable(doc);
        SetFocusedDockable(_documentDock, doc);
        SyncDocumentAreaCollapse();
        ActiveDocumentChanged?.Invoke(this, editorView);
        return doc;
    }

    private void SyncDocumentAreaCollapse()
    {
        if (_documentDock is null || _bottomDock is null)
            return;
        var hasDocs = (_documentDock.VisibleDockables?.Count ?? 0) > 0;
        if (!hasDocs)
        {
            _documentDock.Proportion = 0.0;
            _bottomDock.Proportion = 1.0;
            ActiveDocumentChanged?.Invoke(this, null);
        }
        else if (_documentDock.Proportion <= 0.05)
        {
            _documentDock.Proportion = 0.70;
            _bottomDock.Proportion = 0.30;
        }
    }

    public void CloseActiveDocument()
    {
        if (_documentDock?.ActiveDockable is Document doc)
            CloseDockable(doc);
    }

    public void CloseEditorDocument(DocumentEditorView editor)
    {
        var doc = _documentDock?.VisibleDockables?
            .OfType<Document>()
            .FirstOrDefault(d => ReferenceEquals(d.Content, editor));
        if (doc is not null)
            CloseDockable(doc);
    }

    public void SetZenMode(bool enabled)
    {
        if (_leftDock is not null)
            _leftDock.Proportion = enabled ? 0.0 : 0.22;
        if (_bottomDock is not null && (_documentDock?.VisibleDockables?.Count ?? 0) > 0)
        {
            _bottomDock.Proportion = enabled ? 0.0 : 0.30;
            if (_documentDock is not null)
                _documentDock.Proportion = enabled ? 1.0 : 0.70;
        }
    }

    public void UpdateProblemsCount(int count)
    {
        if (_problemsTool is not null)
            _problemsTool.Title = $"Problems ({count})";
    }

    public void ActivateTool(string toolId)
    {
        if (!_toolsById.TryGetValue(toolId, out var tool))
            return;

        if (tool == _terminalTool)
            _terminal.EnsureStarted();

        if (tool.Owner is IToolDock ownerDock)
            ownerDock.ActiveDockable = tool;
        SetActiveDockable(tool);
    }

    private Control WrapPaidGate(string studioTitle, Func<Control> createContent)
    {
        var host = new ContentControl();
        Control? realized = null;

        void UpdateGate(LicenseSnapshot snap)
        {
            if (snap.IsPaid)
            {
                try
                {
                    realized ??= createContent();
                    host.Content = realized;
                }
                catch (Exception ex)
                {
                    host.Content = new TextBlock
                    {
                        Text = $"{studioTitle} failed to initialize: {ex.Message}",
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(12),
                        Foreground = Brushes.OrangeRed
                    };
                }
            }
            else
            {
                var btn = new Button
                {
                    Content = "Manage / Activate License...",
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(12, 6),
                    Background = new SolidColorBrush(Color.Parse("#D5A65A")),
                    Foreground = new SolidColorBrush(Color.Parse("#14161C")),
                    FontWeight = FontWeight.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                btn.Click += (_, _) => _openLicenseModal();

                host.Content = new Border
                {
                    Background = new SolidColorBrush(Color.Parse("#AA151820")),
                    CornerRadius = new CornerRadius(12),
                    Margin = new Thickness(16),
                    Padding = new Thickness(20),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = new StackPanel
                    {
                        Spacing = 10,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = $"{studioTitle} — Paid License Required",
                                FontSize = 14,
                                FontWeight = FontWeight.SemiBold,
                                Foreground = new SolidColorBrush(Color.Parse("#D5A65A")),
                                HorizontalAlignment = HorizontalAlignment.Center
                            },
                            new TextBlock
                            {
                                Text = "Language support, syntax highlighting, snippets, Explorer, Terminal, and Build remain active in Trial mode. Activate a USER, DEV, or ADMIN license to unlock UI Studios live.",
                                TextWrapping = TextWrapping.Wrap,
                                MaxWidth = 460,
                                FontSize = 12,
                                Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")),
                                TextAlignment = TextAlignment.Center
                            },
                            btn
                        }
                    }
                };
            }
        }

        UpdateGate(_licenseService.Current);
        _licenseService.LicenseChanged += (_, snap) => Dispatcher.UIThread.Post(() => UpdateGate(snap));
        return host;
    }

    private static string FormatTitle(DocumentEditorView editor)
    {
        var name = editor.FilePath is null ? "Untitled.sol" : Path.GetFileName(editor.FilePath);
        return editor.IsDirty ? $"{name} *" : name;
    }
}
