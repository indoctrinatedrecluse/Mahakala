using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.TextMate;
using Mahakala.Contracts;
using Mahakala.ExtensionHost;
using TextMateSharp.Grammars;

namespace Mahakala.App.Views;

public sealed class DocumentEditorView : UserControl
{
    private readonly DiagnosticRenderer _diagnosticRenderer = new();
    private readonly OccurrenceAndBracketRenderer _highlightRenderer = new();
    private readonly IdeEditorMargin _ideMargin;
    private readonly FoldingManager _foldingManager;
    private readonly TextBlock _breadcrumbText = new()
    {
        FontSize = 11,
        Foreground = new SolidColorBrush(Color.Parse("#8F96A3")),
        TextTrimming = TextTrimming.CharacterEllipsis
    };
    private RegistryOptions _registryOptions;
    private TextMate.Installation _textMateInstallation;
    private ExtensionManagerSnapshot _extensionSnapshot;
    private ThemeName _themeName;
    private bool _suppressDirty;
    private CompletionWindow? _completionWindow;
    private CancellationTokenSource? _diagCts;

    private readonly Border _findBar;
    private readonly TextBox _findBox = new() { PlaceholderText = "Find...", FontSize = 12, Width = 200 };
    private readonly TextBox _replaceBox = new() { PlaceholderText = "Replace...", FontSize = 12, Width = 180 };
    private readonly CheckBox _matchCaseCheck = new() { Content = "Aa", FontSize = 11 };
    private readonly CheckBox _wholeWordCheck = new() { Content = "W", FontSize = 11 };
    private readonly CheckBox _regexCheck = new() { Content = ".*", FontSize = 11 };
    private readonly TextBlock _matchCountText = new() { Text = "", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")), VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _replaceRow = new() { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false };
    private List<(int Offset, int Length)> _matches = [];
    private int _currentMatchIndex = -1;

    public DocumentEditorView(
        string? filePath,
        string initialText,
        ExtensionManagerSnapshot extensionSnapshot,
        ThemeName themeName = ThemeName.DarkPlus)
    {
        FilePath = filePath is null ? null : Path.GetFullPath(filePath);
        _extensionSnapshot = extensionSnapshot;
        _themeName = themeName;

        Editor = new TextEditor
        {
            ShowLineNumbers = true,
            FontFamily = new FontFamily("Consolas, Menlo, Monospace"),
            FontSize = 14,
            Padding = new Avalonia.Thickness(8),
            Background = Brushes.Transparent,
            Foreground = new SolidColorBrush(Color.Parse("#D8D6D0")),
            WordWrap = false
        };
        Editor.TextArea.Background = Brushes.Transparent;
        _ideMargin = new IdeEditorMargin(line => BreakpointToggled?.Invoke(this, line));
        Editor.TextArea.LeftMargins.Insert(0, _ideMargin);
        _foldingManager = FoldingManager.Install(Editor.TextArea);

        _registryOptions = CreateRegistryOptions(themeName, extensionSnapshot);
        _textMateInstallation = Editor.InstallTextMate(_registryOptions);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_diagnosticRenderer);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_highlightRenderer);

        _suppressDirty = true;
        Editor.Text = initialText;
        _suppressDirty = false;
        UpdateFoldings();
        UpdateBreadcrumb();

        Editor.Document.Changed += (_, _) =>
        {
            if (_suppressDirty)
                return;
            if (!IsDirty)
            {
                IsDirty = true;
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
            UpdateFoldings();
            ScheduleLiveDiagnostics();
        };

        Editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            UpdateBreadcrumb();
            UpdateHighlights();
            CaretChanged?.Invoke(this, EventArgs.Empty);
        };
        Editor.TextArea.SelectionChanged += (_, _) => UpdateHighlights();
        Editor.PointerWheelChanged += (_, e) =>
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                ZoomBy(e.Delta.Y > 0 ? 1 : -1);
                e.Handled = true;
            }
        };
        Editor.TextArea.TextEntered += async (_, e) =>
        {
            if (e.Text == ".")
            {
                await ShowCompletionsAsync();
                return;
            }
            HandleAutoClosePair(e.Text);
        };
        Editor.KeyDown += async (_, e) =>
        {
            var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

            if (ctrl && shift && e.Key == Key.Space)
            {
                e.Handled = true;
                await ShowSignatureHelpAsync();
            }
            else if (ctrl && e.Key == Key.OemPeriod)
            {
                e.Handled = true;
                await ShowCodeActionsAsync();
            }
            else if (ctrl && e.Key == Key.Space)
            {
                e.Handled = true;
                await ShowCompletionsAsync();
            }
            else if (e.Key == Key.F12)
            {
                e.Handled = true;
                await GoToDefinitionAsync();
            }
            else if (shift && alt && e.Key == Key.F)
            {
                e.Handled = true;
                await FormatDocumentAsync();
            }
            else if (ctrl && e.Key == Key.F)
            {
                e.Handled = true;
                ShowFindReplace(showReplace: false);
            }
            else if (ctrl && e.Key == Key.H)
            {
                e.Handled = true;
                ShowFindReplace(showReplace: true);
            }
            else if (e.Key == Key.F3)
            {
                e.Handled = true;
                FindNext(backward: shift);
            }
            else if (ctrl && (e.Key == Key.OemQuestion || e.Key == Key.Divide))
            {
                e.Handled = true;
                ToggleLineComment();
            }
            else if (ctrl && e.Key == Key.D)
            {
                e.Handled = true;
                DuplicateCurrentLine();
            }
            else if (alt && e.Key == Key.Up)
            {
                e.Handled = true;
                MoveCurrentLine(up: true);
            }
            else if (alt && e.Key == Key.Down)
            {
                e.Handled = true;
                MoveCurrentLine(up: false);
            }
            else if (ctrl && shift && e.Key == Key.K)
            {
                e.Handled = true;
                DeleteCurrentLine();
            }
            else if (ctrl && e.Key == Key.J)
            {
                e.Handled = true;
                JoinLines();
            }
            else if (ctrl && (e.Key == Key.OemPlus || e.Key == Key.Add))
            {
                e.Handled = true;
                ZoomBy(1);
            }
            else if (ctrl && (e.Key == Key.OemMinus || e.Key == Key.Subtract))
            {
                e.Handled = true;
                ZoomBy(-1);
            }
            else if (ctrl && (e.Key == Key.D0 || e.Key == Key.NumPad0))
            {
                e.Handled = true;
                Editor.FontSize = 14;
            }
            else if (ctrl && e.Key == Key.B && LanguageId == "markdown")
            {
                e.Handled = true;
                WrapSelection("**", "**");
            }
            else if (ctrl && e.Key == Key.I && LanguageId == "markdown")
            {
                e.Handled = true;
                WrapSelection("*", "*");
            }
            else if (e.Key == Key.Back && TryDeleteAutoClosedPair())
            {
                e.Handled = true;
            }
        };

        Editor.PointerHover += async (_, e) => await ShowHoverAtPointAsync(e);
        Editor.PointerHoverStopped += (_, _) => ToolTip.SetIsOpen(Editor, false);

        _findBar = BuildFindReplaceBar();
        ApplyLanguageForPath(FilePath);

        var breadcrumbBar = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#66151820")),
            BorderBrush = new SolidColorBrush(Color.Parse("#26303D")),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 3),
            Child = _breadcrumbText
        };

        var rootGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        rootGrid.Children.Add(breadcrumbBar);
        Grid.SetRow(_findBar, 1);
        rootGrid.Children.Add(_findBar);
        Grid.SetRow(Editor, 2);
        rootGrid.Children.Add(Editor);
        Content = rootGrid;
    }

    public TextEditor Editor { get; }
    public string? FilePath { get; private set; }
    public bool IsDirty { get; private set; }
    public string LanguageId { get; private set; } = "plaintext";
    public string LanguageDisplayName { get; private set; } = "Plain text";

    public event EventHandler? StateChanged;
    public event EventHandler? CaretChanged;
    public event EventHandler<IReadOnlyList<BuildDiagnostic>>? LiveDiagnosticsUpdated;
    public event EventHandler<SourceLocationResult>? GoToDefinitionRequested;
    public event EventHandler<int>? BreakpointToggled;

    public void SetBreakpoints(IReadOnlySet<int> lines) => _ideMargin.SetBreakpoints(lines);

    public void SetGitDiffLines(IReadOnlyDictionary<int, char> lineMarkers) => _ideMargin.SetGitDiffLines(lineMarkers);

    public void SetFilePath(string fullPath)
    {
        FilePath = Path.GetFullPath(fullPath);
        ApplyLanguageForPath(FilePath);
        StateChanged?.Invoke(this, EventArgs.Empty);
        ScheduleLiveDiagnostics();
    }

    public void MarkSaved()
    {
        IsDirty = false;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ReloadFromDisk(string diskText)
    {
        var caret = Math.Clamp(Editor.CaretOffset, 0, diskText.Length);
        _suppressDirty = true;
        Editor.Document.Text = diskText;
        Editor.CaretOffset = caret;
        _suppressDirty = false;
        IsDirty = false;
        UpdateFoldings();
        UpdateBreadcrumb();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RefreshExtensions(ExtensionManagerSnapshot snapshot)
    {
        _extensionSnapshot = snapshot;
        ApplyTheme(_themeName);
        ScheduleLiveDiagnostics();
    }

    public void ForceLanguage(string languageId, string displayName, string? textMateScopeName = null)
    {
        LanguageId = languageId;
        LanguageDisplayName = displayName;
        var tmLang = _registryOptions.GetAvailableLanguages().FirstOrDefault(l =>
            l.Id.Equals(languageId, StringComparison.OrdinalIgnoreCase)
            || (l.Aliases?.Any(a => a.Equals(displayName, StringComparison.OrdinalIgnoreCase)) ?? false));
        if (tmLang is not null)
            _textMateInstallation.SetGrammar(_registryOptions.GetScopeByLanguageId(tmLang.Id));
        else if (!string.IsNullOrWhiteSpace(textMateScopeName))
            _textMateInstallation.SetGrammar(textMateScopeName);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ResetAutoLanguage()
    {
        ApplyLanguageForPath(FilePath);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ShowFindReplace(bool showReplace)
    {
        _findBar.IsVisible = true;
        _replaceRow.IsVisible = showReplace;
        if (!string.IsNullOrEmpty(Editor.SelectedText) && !Editor.SelectedText.Contains('\n'))
            _findBox.Text = Editor.SelectedText;
        UpdateMatches();
        _findBox.Focus();
        _findBox.SelectAll();
    }

    private Border BuildFindReplaceBar()
    {
        _findBox.TextChanged += (_, _) => UpdateMatches();
        _matchCaseCheck.IsCheckedChanged += (_, _) => UpdateMatches();
        _wholeWordCheck.IsCheckedChanged += (_, _) => UpdateMatches();
        _regexCheck.IsCheckedChanged += (_, _) => UpdateMatches();

        _findBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                FindNext(backward: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                _findBar.IsVisible = false;
                Editor.Focus();
                e.Handled = true;
            }
        };

        var prevBtn = new Button { Content = "↑", FontSize = 11, Padding = new Thickness(7, 3) };
        prevBtn.Click += (_, _) => FindNext(backward: true);
        var nextBtn = new Button { Content = "↓", FontSize = 11, Padding = new Thickness(7, 3) };
        nextBtn.Click += (_, _) => FindNext(backward: false);
        var toggleReplaceBtn = new Button { Content = "⇄", FontSize = 11, Padding = new Thickness(7, 3) };
        toggleReplaceBtn.Click += (_, _) => _replaceRow.IsVisible = !_replaceRow.IsVisible;
        var closeBtn = new Button { Content = "×", FontSize = 12, Padding = new Thickness(7, 2) };
        closeBtn.Click += (_, _) => { _findBar.IsVisible = false; Editor.Focus(); };

        var findRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { toggleReplaceBtn, _findBox, _matchCaseCheck, _wholeWordCheck, _regexCheck, _matchCountText, prevBtn, nextBtn, closeBtn }
        };

        var replaceBtn = new Button { Content = "Replace", FontSize = 11, Padding = new Thickness(8, 3) };
        replaceBtn.Click += (_, _) => ReplaceCurrent();
        var replaceAllBtn = new Button { Content = "Replace All", FontSize = 11, Padding = new Thickness(8, 3) };
        replaceAllBtn.Click += (_, _) => ReplaceAll();

        _replaceRow.Children.Add(_replaceBox);
        _replaceRow.Children.Add(replaceBtn);
        _replaceRow.Children.Add(replaceAllBtn);

        return new Border
        {
            IsVisible = false,
            Background = new SolidColorBrush(Color.Parse("#DD191C23")),
            BorderBrush = new SolidColorBrush(Color.Parse("#303644")),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 6),
            Child = new StackPanel { Spacing = 6, Children = { findRow, _replaceRow } }
        };
    }

    private void UpdateMatches()
    {
        _matches.Clear();
        _currentMatchIndex = -1;
        var query = _findBox.Text;
        if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(Editor.Text))
        {
            _matchCountText.Text = string.Empty;
            return;
        }

        try
        {
            var pattern = _regexCheck.IsChecked == true ? query : Regex.Escape(query);
            if (_wholeWordCheck.IsChecked == true)
                pattern = $@"\b{pattern}\b";
            var options = _matchCaseCheck.IsChecked == true ? RegexOptions.None : RegexOptions.IgnoreCase;
            foreach (Match m in Regex.Matches(Editor.Text, pattern, options))
            {
                if (m.Length > 0)
                    _matches.Add((m.Index, m.Length));
            }
            _matchCountText.Text = _matches.Count == 0 ? "No matches" : $"{_matches.Count} match(es)";
            if (_matches.Count > 0)
            {
                _currentMatchIndex = 0;
                SelectMatch(0);
            }
        }
        catch
        {
            _matchCountText.Text = "Invalid regex";
        }
    }

    private void FindNext(bool backward)
    {
        if (_matches.Count == 0) { UpdateMatches(); return; }
        _currentMatchIndex = backward
            ? (_currentMatchIndex - 1 + _matches.Count) % _matches.Count
            : (_currentMatchIndex + 1) % _matches.Count;
        SelectMatch(_currentMatchIndex);
    }

    private void SelectMatch(int index)
    {
        if (index < 0 || index >= _matches.Count) return;
        var (offset, length) = _matches[index];
        Editor.Select(offset, length);
        var loc = Editor.Document.GetLocation(offset);
        Editor.ScrollToLine(loc.Line);
        _matchCountText.Text = $"{index + 1} of {_matches.Count}";
    }

    private void ReplaceCurrent()
    {
        if (_currentMatchIndex < 0 || _currentMatchIndex >= _matches.Count) return;
        var (offset, length) = _matches[_currentMatchIndex];
        Editor.Document.Replace(offset, length, _replaceBox.Text ?? string.Empty);
        UpdateMatches();
    }

    private void ReplaceAll()
    {
        var query = _findBox.Text;
        if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(Editor.Text)) return;
        try
        {
            var pattern = _regexCheck.IsChecked == true ? query : Regex.Escape(query);
            if (_wholeWordCheck.IsChecked == true)
                pattern = $@"\b{pattern}\b";
            var options = _matchCaseCheck.IsChecked == true ? RegexOptions.None : RegexOptions.IgnoreCase;
            var replaced = Regex.Replace(Editor.Text, pattern, _replaceBox.Text ?? string.Empty, options);
            Editor.Document.Text = replaced;
            UpdateMatches();
        }
        catch { }
    }

    public void ApplyTheme(ThemeName themeName)
    {
        _themeName = themeName;
        _registryOptions = CreateRegistryOptions(themeName, _extensionSnapshot);
        _textMateInstallation.Dispose();
        _textMateInstallation = Editor.InstallTextMate(_registryOptions);
        ApplyLanguageForPath(FilePath);
    }

    public void SetDiagnostics(IReadOnlyList<BuildDiagnostic> allDiagnostics)
    {
        var matching = allDiagnostics.Where(d =>
            d.FilePath is null || (FilePath is not null && string.Equals(
                Path.GetFullPath(d.FilePath), FilePath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)))
            .ToArray();
        _diagnosticRenderer.SetDiagnostics(matching);
        Editor.TextArea.TextView.InvalidateLayer(_diagnosticRenderer.Layer);
    }

    public void NavigateTo(int lineNumber, int column)
    {
        if (Editor.Document.LineCount == 0)
            return;
        var clampedLine = Math.Clamp(lineNumber, 1, Editor.Document.LineCount);
        var docLine = Editor.Document.GetLineByNumber(clampedLine);
        var clampedCol = Math.Clamp(column, 1, docLine.Length + 1);
        Editor.TextArea.Caret.Offset = Editor.Document.GetOffset(clampedLine, clampedCol);
        Editor.ScrollToLine(clampedLine);
        Editor.Focus();
    }

    public async Task ShowCompletionsAsync()
    {
        var items = new List<ICompletionData>();

        foreach (var snippet in _extensionSnapshot.Snippets.Where(s => s.LanguageId.Equals(LanguageId, StringComparison.OrdinalIgnoreCase)))
            items.Add(new IdeCompletionData(snippet.Prefix, snippet.Body, $"[Snippet] {snippet.Description}"));

        var service = GetLanguageService();
        if (service is not null)
        {
            try
            {
                var req = CreateBuildRequest();
                var entries = await service.GetCompletionsAsync(req, Editor.CaretOffset);
                foreach (var entry in entries)
                    items.Add(new IdeCompletionData(entry.Label, entry.InsertText, entry.Detail ?? entry.Kind.ToString()));
            }
            catch { }
        }

        if (items.Count == 0)
            return;

        _completionWindow = new CompletionWindow(Editor.TextArea);
        foreach (var item in items)
            _completionWindow.CompletionList.CompletionData.Add(item);
        _completionWindow.Closed += (_, _) => _completionWindow = null;
        _completionWindow.Show();
    }

    public async Task GoToDefinitionAsync()
    {
        var service = GetLanguageService();
        if (service is null)
            return;
        try
        {
            var loc = await service.GetDefinitionAsync(CreateBuildRequest(), Editor.CaretOffset);
            if (loc is not null)
                GoToDefinitionRequested?.Invoke(this, loc);
        }
        catch { }
    }

    public async Task FormatDocumentAsync()
    {
        var service = GetLanguageService();
        if (service is null)
            return;
        try
        {
            var formatted = await service.FormatDocumentAsync(CreateBuildRequest());
            if (formatted is not null && formatted != Editor.Text)
            {
                var caret = Math.Clamp(Editor.CaretOffset, 0, formatted.Length);
                Editor.Document.Text = formatted;
                Editor.CaretOffset = caret;
            }
        }
        catch { }
    }

    private async Task ShowHoverAtPointAsync(PointerEventArgs e)
    {
        var service = GetLanguageService();
        if (service is null)
            return;

        var pos = Editor.GetPositionFromPoint(e.GetPosition(Editor));
        if (pos is null)
            return;

        try
        {
            var offset = Editor.Document.GetOffset(pos.Value.Line, pos.Value.Column);
            var hover = await service.GetHoverAsync(CreateBuildRequest(), offset);
            if (hover is not null && !string.IsNullOrWhiteSpace(hover.Content))
            {
                ToolTip.SetTip(Editor, hover.Content);
                ToolTip.SetIsOpen(Editor, true);
            }
        }
        catch { }
    }

    private void ScheduleLiveDiagnostics()
    {
        var service = GetLanguageService();
        if (service is null)
            return;

        _diagCts?.Cancel();
        _diagCts = new CancellationTokenSource();
        var token = _diagCts.Token;
        var req = CreateBuildRequest();

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(700, token);
                var diags = await service.GetDiagnosticsAsync(req, token);
                Dispatcher.UIThread.Post(() =>
                {
                    SetDiagnostics(diags);
                    LiveDiagnosticsUpdated?.Invoke(this, diags);
                });
            }
            catch (OperationCanceledException) { }
            catch { }
        }, token);
    }

    private ILanguageServiceProvider? GetLanguageService() =>
        _extensionSnapshot.LanguageServices.FirstOrDefault(s => s.LanguageId.Equals(LanguageId, StringComparison.OrdinalIgnoreCase));

    private BuildRequest CreateBuildRequest()
    {
        var path = FilePath ?? Path.Combine(Path.GetTempPath(), LanguageId == "csharp" ? "Scratch.cs" : "Scratch.sol");
        return new BuildRequest(path, Editor.Text, Path.GetDirectoryName(path)!);
    }

    private void ApplyLanguageForPath(string? path)
    {
        var extension = path is null ? ".sol" : Path.GetExtension(path);
        var fileName = path is null ? string.Empty : Path.GetFileName(path);
        if (fileName.Equals("Dockerfile", StringComparison.OrdinalIgnoreCase))
            extension = ".dockerfile";
        if (string.IsNullOrEmpty(extension))
            extension = ".txt";

        var extLang = _extensionSnapshot.Languages.FirstOrDefault(candidate =>
            candidate.FileExtensions.Any(fe => fe.Equals(extension, StringComparison.OrdinalIgnoreCase)));

        LanguageId = extLang?.Id ?? extension.TrimStart('.').ToLowerInvariant();

        var tmLang = _registryOptions.GetLanguageByExtension(extension);
        if (tmLang is null && extension is ".axaml" or ".slnx" or ".props" or ".targets")
            tmLang = _registryOptions.GetLanguageByExtension(".xml");
        if (tmLang is null && extension is ".razor" or ".cshtml")
            tmLang = _registryOptions.GetLanguageByExtension(".html");
        if (tmLang is not null)
        {
            _textMateInstallation.SetGrammar(_registryOptions.GetScopeByLanguageId(tmLang.Id));
            LanguageDisplayName = extLang?.DisplayName ?? tmLang.Aliases?.FirstOrDefault() ?? tmLang.Id;
            return;
        }

        if (extLang is not null && !string.IsNullOrWhiteSpace(extLang.TextMateScopeName))
        {
            _textMateInstallation.SetGrammar(extLang.TextMateScopeName);
            LanguageDisplayName = extLang.DisplayName;
            return;
        }

        var plain = _registryOptions.GetLanguageByExtension(".txt");
        if (plain is not null)
            _textMateInstallation.SetGrammar(_registryOptions.GetScopeByLanguageId(plain.Id));
        LanguageDisplayName = extLang?.DisplayName ?? "Plain text";
    }

    private static RegistryOptions CreateRegistryOptions(ThemeName themeName, ExtensionManagerSnapshot snapshot)
    {
        var options = new RegistryOptions(themeName);
        foreach (var language in snapshot.Languages)
        {
            if (language.TextMatePackagePath is not null && File.Exists(language.TextMatePackagePath))
                options.LoadFromLocalFile(language.Id, language.TextMatePackagePath, overwrite: true);
        }
        return options;
    }

    private sealed class IdeCompletionData(string text, string insertText, string description) : ICompletionData
    {
        public IImage? Image => null;
        public string Text { get; } = text;
        public object Content => Text;
        public object Description => description;
        public double Priority => 0;

        public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs)
        {
            textArea.Document.Replace(completionSegment, insertText);
        }
    }

    public void ToggleLineComment()
    {
        var prefix = LanguageId switch
        {
            "python" or "ruby" or "shellscript" or "powershell" or "yaml" or "toml" or "dockerfile" => "# ",
            "sql" => "-- ",
            "html" or "xml" or "markdown" => "<!-- ",
            _ => "// "
        };
        var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
        var text = Editor.Document.GetText(line.Offset, line.Length);
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith(prefix.TrimEnd(), StringComparison.Ordinal))
        {
            var idx = text.IndexOf(prefix.TrimEnd(), StringComparison.Ordinal);
            var removeLen = text.Length > idx + prefix.TrimEnd().Length && text[idx + prefix.TrimEnd().Length] == ' '
                ? prefix.Length
                : prefix.TrimEnd().Length;
            Editor.Document.Remove(line.Offset + idx, removeLen);
        }
        else
        {
            Editor.Document.Insert(line.Offset, prefix);
        }
    }

    public void DuplicateCurrentLine()
    {
        var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
        var text = Editor.Document.GetText(line.Offset, line.Length);
        Editor.Document.Insert(line.EndOffset, Environment.NewLine + text);
    }

    public void MoveCurrentLine(bool up)
    {
        var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
        var targetLineNum = up ? line.LineNumber - 1 : line.LineNumber + 1;
        if (targetLineNum < 1 || targetLineNum > Editor.Document.LineCount)
            return;

        var other = Editor.Document.GetLineByNumber(targetLineNum);
        var curText = Editor.Document.GetText(line.Offset, line.Length);
        var otherText = Editor.Document.GetText(other.Offset, other.Length);

        Editor.Document.BeginUpdate();
        try
        {
            Editor.Document.Replace(line.Offset, line.Length, otherText);
            Editor.Document.Replace(other.Offset, other.Length, curText);
            Editor.CaretOffset = other.Offset;
        }
        finally
        {
            Editor.Document.EndUpdate();
        }
    }

    public void GoToLine(int lineNumber)
    {
        var clamped = Math.Clamp(lineNumber, 1, Math.Max(1, Editor.Document.LineCount));
        var line = Editor.Document.GetLineByNumber(clamped);
        Editor.CaretOffset = line.Offset;
        Editor.ScrollToLine(clamped);
    }

    public async Task ShowCodeActionsAsync()
    {
        var service = GetLanguageService();
        if (service is null) return;
        try
        {
            var actions = await service.GetCodeActionsAsync(CreateBuildRequest(), Editor.CaretOffset);
            if (actions.Count == 0)
            {
                ToolTip.SetTip(Editor, "No quick fixes available at caret.");
                ToolTip.SetIsOpen(Editor, true);
                return;
            }

            var menu = new ContextMenu();
            foreach (var action in actions)
            {
                var item = new MenuItem { Header = $"💡 {action.Title}" };
                item.Click += (_, _) =>
                {
                    var caret = Math.Clamp(Editor.CaretOffset, 0, action.UpdatedContent.Length);
                    Editor.Document.Text = action.UpdatedContent;
                    Editor.CaretOffset = caret;
                };
                menu.Items.Add(item);
            }
            menu.Open(Editor);
        }
        catch { }
    }

    public async Task ShowSignatureHelpAsync()
    {
        var service = GetLanguageService();
        if (service is null) return;
        try
        {
            var sig = await service.GetSignatureHelpAsync(CreateBuildRequest(), Editor.CaretOffset);
            if (!string.IsNullOrWhiteSpace(sig))
            {
                ToolTip.SetTip(Editor, sig);
                ToolTip.SetIsOpen(Editor, true);
            }
        }
        catch { }
    }

    private void UpdateFoldings()
    {
        try
        {
            var foldings = new List<NewFolding>();
            var braceStack = new Stack<int>();
            var text = Editor.Document.Text;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '{')
                    braceStack.Push(i);
                else if (text[i] == '}' && braceStack.Count > 0)
                {
                    var start = braceStack.Pop();
                    if (i - start > 16)
                        foldings.Add(new NewFolding(start, i + 1));
                }
            }
            foldings.Sort((a, b) => a.StartOffset.CompareTo(b.StartOffset));
            _foldingManager.UpdateFoldings(foldings, -1);
        }
        catch { }
    }

    private void UpdateBreadcrumb()
    {
        var name = FilePath is null ? "Untitled" : Path.GetFileName(FilePath);
        var line = Editor.TextArea.Caret.Line;
        var extra = LanguageId is "markdown" or "plaintext"
            ? $"  ›  {CountWords(Editor.Text)} words"
            : string.Empty;
        _breadcrumbText.Text = $"{name}  ›  {LanguageDisplayName}  ›  Ln {line}, Col {Editor.TextArea.Caret.Column}{extra}";
    }

    public void ZoomBy(double delta) => Editor.FontSize = Math.Clamp(Editor.FontSize + delta, 8, 36);

    public void DeleteCurrentLine()
    {
        var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
        var len = line.TotalLength;
        Editor.Document.Remove(line.Offset, len);
    }

    public void JoinLines()
    {
        var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
        if (line.LineNumber >= Editor.Document.LineCount) return;
        var next = Editor.Document.GetLineByNumber(line.LineNumber + 1);
        var nextTrimmed = Editor.Document.GetText(next.Offset, next.Length).TrimStart();
        Editor.Document.Replace(line.EndOffset, next.EndOffset - line.EndOffset, " " + nextTrimmed);
    }

    public void SortLines(bool ascending)
    {
        var lines = GetSelectedOrAllLines(out var startOffset, out var totalLength);
        Array.Sort(lines, StringComparer.OrdinalIgnoreCase);
        if (!ascending) Array.Reverse(lines);
        Editor.Document.Replace(startOffset, totalLength, string.Join(Environment.NewLine, lines));
    }

    public void RemoveDuplicateLines()
    {
        var lines = GetSelectedOrAllLines(out var startOffset, out var totalLength);
        var unique = lines.Distinct(StringComparer.Ordinal).ToArray();
        Editor.Document.Replace(startOffset, totalLength, string.Join(Environment.NewLine, unique));
    }

    public void TrimTrailingWhitespace()
    {
        var lines = Editor.Text.Split(["\r\n", "\n"], StringSplitOptions.None)
            .Select(l => l.TrimEnd(' ', '\t'));
        Editor.Document.Text = string.Join(Environment.NewLine, lines);
    }

    public void TransformSelectionCase(string mode)
    {
        if (Editor.SelectionLength == 0) return;
        var sel = Editor.SelectedText;
        var transformed = mode switch
        {
            "upper" => sel.ToUpperInvariant(),
            "lower" => sel.ToLowerInvariant(),
            "title" => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(sel.ToLowerInvariant()),
            "snake" => Regex.Replace(sel, @"([a-z0-9])([A-Z])", "$1_$2").Replace(' ', '_').Replace('-', '_').ToLowerInvariant(),
            "camel" => ToCamelCase(sel),
            _ => sel
        };
        Editor.Document.Replace(Editor.SelectionStart, Editor.SelectionLength, transformed);
    }

    public void ConvertIndentation(bool toSpaces)
    {
        var spaces = new string(' ', Editor.Options.IndentationSize);
        Editor.Document.Text = toSpaces
            ? Editor.Text.Replace("\t", spaces)
            : Editor.Text.Replace(spaces, "\t");
    }

    public void SetShowWhitespace(bool show)
    {
        Editor.Options.ShowSpaces = show;
        Editor.Options.ShowTabs = show;
    }

    public void SetColumnRuler(bool show, int column = 120)
    {
        Editor.Options.ShowColumnRulers = show;
        Editor.Options.ColumnRulerPositions = [column];
    }

    private string[] GetSelectedOrAllLines(out int startOffset, out int totalLength)
    {
        if (Editor.SelectionLength > 0)
        {
            var startLine = Editor.Document.GetLineByOffset(Editor.SelectionStart);
            var endLine = Editor.Document.GetLineByOffset(Editor.SelectionStart + Editor.SelectionLength);
            startOffset = startLine.Offset;
            totalLength = endLine.EndOffset - startOffset;
        }
        else
        {
            startOffset = 0;
            totalLength = Editor.Document.TextLength;
        }
        return Editor.Document.GetText(startOffset, totalLength).Split(["\r\n", "\n"], StringSplitOptions.None);
    }

    private void WrapSelection(string prefix, string suffix)
    {
        var start = Editor.SelectionStart;
        var len = Editor.SelectionLength;
        var text = Editor.SelectedText;
        Editor.Document.Replace(start, len, prefix + text + suffix);
        Editor.Select(start + prefix.Length, len);
    }

    private static string ToCamelCase(string input)
    {
        var words = Regex.Split(input, @"[^A-Za-z0-9]+").Where(w => w.Length > 0).ToArray();
        if (words.Length == 0) return input;
        return words[0].ToLowerInvariant() + string.Concat(words.Skip(1).Select(w => char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));
    }

    private static int CountWords(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        return Regex.Matches(text, @"\b\w+\b").Count;
    }

    private void HandleAutoClosePair(string? entered)
    {
        if (string.IsNullOrEmpty(entered) || entered.Length != 1)
            return;
        var ch = entered[0];
        var closing = ch switch
        {
            '(' => ')',
            '[' => ']',
            '{' => '}',
            '"' => '"',
            '\'' => '\'',
            _ => '\0'
        };
        if (closing == '\0') return;

        var offset = Editor.CaretOffset;
        if ((ch is ')' or ']' or '}' or '"' or '\'') && offset < Editor.Document.TextLength && Editor.Document.GetCharAt(offset) == ch)
            return;

        Editor.Document.Insert(offset, closing.ToString());
        Editor.CaretOffset = offset;
    }

    private bool TryDeleteAutoClosedPair()
    {
        var offset = Editor.CaretOffset;
        if (offset <= 0 || offset >= Editor.Document.TextLength)
            return false;
        var prev = Editor.Document.GetCharAt(offset - 1);
        var next = Editor.Document.GetCharAt(offset);
        var isPair = (prev == '(' && next == ')') || (prev == '[' && next == ']') || (prev == '{' && next == '}')
                     || (prev == '"' && next == '"') || (prev == '\'' && next == '\'');
        if (!isPair) return false;
        Editor.Document.Remove(offset - 1, 2);
        return true;
    }

    private void UpdateHighlights()
    {
        try
        {
            var text = Editor.Document.Text;
            var caret = Editor.CaretOffset;
            var brackets = new List<(int Offset, int Length)>();

            if (caret > 0 && caret <= text.Length)
            {
                var ch = text[caret - 1];
                if (ch is '(' or '[' or '{')
                {
                    var match = FindMatchingForward(text, caret - 1, ch, ch == '(' ? ')' : ch == '[' ? ']' : '}');
                    if (match >= 0) { brackets.Add((caret - 1, 1)); brackets.Add((match, 1)); }
                }
                else if (ch is ')' or ']' or '}')
                {
                    var match = FindMatchingBackward(text, caret - 1, ch == ')' ? '(' : ch == ']' ? '[' : '{', ch);
                    if (match >= 0) { brackets.Add((match, 1)); brackets.Add((caret - 1, 1)); }
                }
            }

            var occurrences = new List<(int Offset, int Length)>();
            var word = Editor.SelectionLength > 0 && Editor.SelectionLength <= 64
                ? Editor.SelectedText
                : GetWordAtCaret(text, caret);
            if (!string.IsNullOrWhiteSpace(word) && word.Length >= 2 && word.All(c => char.IsLetterOrDigit(c) || c == '_'))
            {
                foreach (Match m in Regex.Matches(text, $@"\b{Regex.Escape(word)}\b"))
                {
                    occurrences.Add((m.Index, m.Length));
                    if (occurrences.Count >= 120) break;
                }
            }

            _highlightRenderer.Update(brackets, occurrences);
            Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
        }
        catch { }
    }

    private static int FindMatchingForward(string text, int start, char open, char close)
    {
        var depth = 0;
        for (var i = start; i < text.Length; i++)
        {
            if (text[i] == open) depth++;
            else if (text[i] == close && --depth == 0) return i;
        }
        return -1;
    }

    private static int FindMatchingBackward(string text, int start, char open, char close)
    {
        var depth = 0;
        for (var i = start; i >= 0; i--)
        {
            if (text[i] == close) depth++;
            else if (text[i] == open && --depth == 0) return i;
        }
        return -1;
    }

    private static string? GetWordAtCaret(string text, int caret)
    {
        if (text.Length == 0) return null;
        var pos = Math.Clamp(caret, 0, text.Length - 1);
        if (!char.IsLetterOrDigit(text[pos]) && text[pos] != '_' && pos > 0)
            pos--;
        if (!char.IsLetterOrDigit(text[pos]) && text[pos] != '_')
            return null;
        var start = pos;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_')) start--;
        var end = pos;
        while (end < text.Length - 1 && (char.IsLetterOrDigit(text[end + 1]) || text[end + 1] == '_')) end++;
        return text[start..(end + 1)];
    }

    private sealed class OccurrenceAndBracketRenderer : IBackgroundRenderer
    {
        private List<(int Offset, int Length)> _brackets = [];
        private List<(int Offset, int Length)> _occurrences = [];

        public KnownLayer Layer => KnownLayer.Selection;

        public void Update(List<(int Offset, int Length)> brackets, List<(int Offset, int Length)> occurrences)
        {
            _brackets = brackets;
            _occurrences = occurrences;
        }

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (!textView.VisualLinesValid) return;

            var occBrush = new SolidColorBrush(Color.Parse("#33569CD6"));
            foreach (var (offset, length) in _occurrences)
            {
                if (offset + length > textView.Document.TextLength) continue;
                var seg = new TextSegment { StartOffset = offset, Length = length };
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, seg))
                    drawingContext.FillRectangle(occBrush, rect);
            }

            var brkBrush = new SolidColorBrush(Color.Parse("#55D5A65A"));
            var brkPen = new Pen(new SolidColorBrush(Color.Parse("#AAD5A65A")), 1);
            foreach (var (offset, length) in _brackets)
            {
                if (offset + length > textView.Document.TextLength) continue;
                var seg = new TextSegment { StartOffset = offset, Length = length };
                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, seg))
                    drawingContext.DrawRectangle(brkBrush, brkPen, rect);
            }
        }
    }

    private sealed class IdeEditorMargin(Action<int> onBreakpointClick) : AbstractMargin
    {
        private IReadOnlySet<int> _breakpoints = new HashSet<int>();
        private IReadOnlyDictionary<int, char> _gitMarkers = new Dictionary<int, char>();

        public void SetBreakpoints(IReadOnlySet<int> lines)
        {
            _breakpoints = lines;
            InvalidateVisual();
        }

        public void SetGitDiffLines(IReadOnlyDictionary<int, char> markers)
        {
            _gitMarkers = markers;
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize) => new(18, 0);

        public override void Render(DrawingContext context)
        {
            var textView = TextView;
            if (textView is null || !textView.VisualLinesValid)
                return;

            var bpBrush = new SolidColorBrush(Color.Parse("#E06C75"));
            var addBrush = new SolidColorBrush(Color.Parse("#73C991"));
            var modBrush = new SolidColorBrush(Color.Parse("#E2C08D"));
            var delBrush = new SolidColorBrush(Color.Parse("#F14C4C"));
            var testBrush = new SolidColorBrush(Color.Parse("#4EC9B0"));

            foreach (var visualLine in textView.VisualLines)
            {
                var lineNum = visualLine.FirstDocumentLine.LineNumber;
                var y = visualLine.VisualTop - textView.ScrollOffset.Y;
                var h = visualLine.Height;

                if (_breakpoints.Contains(lineNum))
                {
                    context.DrawEllipse(bpBrush, null, new Point(7, y + h / 2), 4.5, 4.5);
                }
                else
                {
                    var docLine = textView.Document.GetLineByNumber(lineNum);
                    var lineText = textView.Document.GetText(docLine);
                    if (lineText.Contains("[Fact", StringComparison.Ordinal)
                        || lineText.Contains("[Test", StringComparison.Ordinal))
                    {
                        context.DrawEllipse(testBrush, null, new Point(7, y + h / 2), 3.5, 3.5);
                    }
                }

                if (_gitMarkers.TryGetValue(lineNum, out var marker))
                {
                    var brush = marker switch
                    {
                        '+' => addBrush,
                        '-' => delBrush,
                        _ => modBrush
                    };
                    context.FillRectangle(brush, new Rect(14, y, 3, h));
                }
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (TextView is null) return;
            var pos = e.GetPosition(TextView);
            var line = TextView.GetVisualLineFromVisualTop(pos.Y + TextView.ScrollOffset.Y);
            if (line is not null)
            {
                onBreakpointClick(line.FirstDocumentLine.LineNumber);
                e.Handled = true;
            }
        }
    }
}
