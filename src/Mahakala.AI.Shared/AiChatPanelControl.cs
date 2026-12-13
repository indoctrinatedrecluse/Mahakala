using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Mahakala.Contracts;

namespace Mahakala.AI.Shared;

public sealed class AiChatPanelControl : UserControl
{
    private readonly IAiChatBackend _backend;
    private readonly ChatHistoryStore _history;
    private readonly IWorkspaceHostContext _host;

    private readonly ComboBox _modelCombo;
    private readonly ComboBox _modeCombo;
    private readonly StackPanel _messagesPanel;
    private readonly ScrollViewer _messagesScroll;
    private readonly TextBox _inputBox;
    private readonly Button _sendButton;
    private readonly ListBox _mentionPopupList;
    private readonly Border _mentionPopup;
    private readonly TextBlock _workspaceBadge;

    private ChatSessionRecord _activeSession;
    private string? _lastWorkspaceRoot;
    private CancellationTokenSource? _runCts;
    private int _mentionStartIndex = -1;

    public AiChatPanelControl(
        IAiChatBackend backend,
        ChatHistoryStore history,
        IWorkspaceHostContext host,
        Control? extraHeaderControl = null)
    {
        _backend = backend;
        _history = history;
        _host = host;

        _workspaceBadge = new TextBlock
        {
            Text = "Workspace: global",
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.Parse("#8D929E")),
            VerticalAlignment = VerticalAlignment.Center
        };

        _modelCombo = new ComboBox { MinWidth = 175, FontSize = 11 };
        RefreshModels();
        _modelCombo.SelectionChanged += (_, _) =>
        {
            if (_modelCombo.SelectedItem is string model)
                _backend.SelectedModel = model;
        };

        _modeCombo = new ComboBox
        {
            ItemsSource = new[] { "Default (Ask Commands)", $"{_backend.AutonomousModeLabel} (Auto-All)" },
            SelectedIndex = 0,
            MinWidth = 155,
            FontSize = 11
        };

        var newChatBtn = MakePillButton("+ New Chat");
        newChatBtn.Click += (_, _) => StartNewChat();

        var historyBtn = MakePillButton("History");
        historyBtn.Click += async (_, _) => await ShowHistoryDialogAsync();

        var headerRow = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(8, 6) };
        headerRow.Children.Add(new TextBlock
        {
            Text = _backend.BackendTitle,
            FontWeight = FontWeight.SemiBold,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#D5A65A")),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        });
        headerRow.Children.Add(_modelCombo);
        headerRow.Children.Add(_modeCombo);
        headerRow.Children.Add(newChatBtn);
        headerRow.Children.Add(historyBtn);
        if (extraHeaderControl is not null)
            headerRow.Children.Add(extraHeaderControl);
        headerRow.Children.Add(_workspaceBadge);

        _messagesPanel = new StackPanel { Spacing = 10, Margin = new Thickness(10, 6) };
        _messagesScroll = new ScrollViewer
        {
            Content = _messagesPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        _mentionPopupList = new ListBox
        {
            MaxHeight = 150,
            FontSize = 11,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0)
        };
        _mentionPopupList.DoubleTapped += (_, _) => CommitSelectedMention();
        _mentionPopup = new Border
        {
            IsVisible = false,
            Background = new SolidColorBrush(Color.Parse("#EB191C23")),
            BorderBrush = new SolidColorBrush(Color.Parse("#D5A65A")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4),
            Margin = new Thickness(10, 0, 10, 4),
            Child = _mentionPopupList
        };

        _inputBox = new TextBox
        {
            PlaceholderText = "Ask anything... Use @file or @active to include workspace files (Enter to send, Shift+Enter for newline)",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 46,
            MaxHeight = 120,
            FontSize = 12,
            Background = new SolidColorBrush(Color.Parse("#CC14171F")),
            Foreground = new SolidColorBrush(Color.Parse("#ECE9E2")),
            BorderBrush = new SolidColorBrush(Color.Parse("#3A404D")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12, 8)
        };
        _inputBox.TextChanged += (_, _) => HandleMentionAutocomplete();
        _inputBox.KeyDown += async (_, e) => await HandleInputKeyDownAsync(e);

        _sendButton = new Button
        {
            Content = "Send",
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Padding = new Thickness(16, 10),
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.Parse("#D5A65A")),
            Foreground = new SolidColorBrush(Color.Parse("#14161C")),
            VerticalAlignment = VerticalAlignment.Bottom
        };
        _sendButton.Click += async (_, _) => await SendOrCancelAsync();

        var inputGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            Margin = new Thickness(10, 4, 10, 8)
        };
        inputGrid.Children.Add(_inputBox);
        Grid.SetColumn(_sendButton, 1);
        inputGrid.Children.Add(_sendButton);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto") };
        root.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.Parse("#AA161922")),
            BorderBrush = new SolidColorBrush(Color.Parse("#30343D")),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = headerRow
        });
        Grid.SetRow(_messagesScroll, 1);
        root.Children.Add(_messagesScroll);
        Grid.SetRow(_mentionPopup, 2);
        root.Children.Add(_mentionPopup);
        Grid.SetRow(inputGrid, 3);
        root.Children.Add(inputGrid);

        Content = root;

        _activeSession = LoadWorkspaceSession(_host.WorkspaceRoot);
        _host.WorkspaceChanged += (_, _) => Dispatcher.UIThread.Post(SyncWorkspaceIfChanged);
        AttachedToVisualTree += (_, _) => SyncWorkspaceIfChanged();
    }

    public void RefreshModels()
    {
        var models = _backend.GetAvailableModels();
        _modelCombo.ItemsSource = models;
        if (!string.IsNullOrWhiteSpace(_backend.SelectedModel) && models.Contains(_backend.SelectedModel))
            _modelCombo.SelectedItem = _backend.SelectedModel;
        else if (models.Count > 0)
        {
            _modelCombo.SelectedIndex = 0;
            _backend.SelectedModel = models[0];
        }
    }

    public void SyncWorkspaceIfChanged()
    {
        if (!string.Equals(_lastWorkspaceRoot, _host.WorkspaceRoot, StringComparison.OrdinalIgnoreCase))
            _activeSession = LoadWorkspaceSession(_host.WorkspaceRoot);
    }

    private ChatSessionRecord LoadWorkspaceSession(string? workspaceRoot)
    {
        _lastWorkspaceRoot = workspaceRoot;
        _history.SetWorkspace(workspaceRoot);
        _workspaceBadge.Text = $"Workspace: {_history.WorkspaceKey}";
        var session = _history.LoadLatestOrCreate();
        RenderSession(session);
        return session;
    }

    private void StartNewChat()
    {
        if (_runCts is not null)
            return;
        SyncWorkspaceIfChanged();
        _activeSession = _history.ArchiveAndCreateNew(_activeSession);
        RenderSession(_activeSession);
    }

    private void RenderSession(ChatSessionRecord session)
    {
        _messagesPanel.Children.Clear();
        if (session.Messages.Count == 0)
        {
            _messagesPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#AA191D26")),
                BorderBrush = new SolidColorBrush(Color.Parse("#30343D")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(14, 12),
                Child = new TextBlock
                {
                    Text = $"Start a conversation with {_backend.BackendTitle}. Type @ to attach workspace files.",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.Parse("#AEB3BD"))
                }
            });
            return;
        }

        foreach (var msg in session.Messages)
            _messagesPanel.Children.Add(BuildStaticMessageBubble(msg));
        ScrollToBottom();
    }

    private async Task SendOrCancelAsync()
    {
        if (_runCts is not null)
        {
            _runCts.Cancel();
            return;
        }

        SyncWorkspaceIfChanged();
        var prompt = _inputBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(prompt))
            return;

        _mentionPopup.IsVisible = false;
        _inputBox.Text = string.Empty;

        var userRecord = new ChatMessageRecord { Role = ChatRole.User, Content = prompt };
        _activeSession.Messages.Add(userRecord);
        if (_messagesPanel.Children.Count == 1 && _activeSession.Messages.Count == 1)
            _messagesPanel.Children.Clear();
        _messagesPanel.Children.Add(BuildStaticMessageBubble(userRecord));

        var contextSlice = ChatHistoryStore.BuildContextSlice(_activeSession);
        var resolvedContext = WorkspaceContextResolver.ResolveMentions(prompt, _host);
        var mode = _modeCombo.SelectedIndex == 1 ? AiOperationMode.Autonomous : AiOperationMode.Default;

        var assistantRecord = new ChatMessageRecord { Role = ChatRole.Assistant };
        var liveBubble = new LiveAssistantRunBubble(this);
        _messagesPanel.Children.Add(liveBubble.Container);
        ScrollToBottom();

        _runCts = new CancellationTokenSource();
        _sendButton.Content = "Stop";

        var reasoningSb = new StringBuilder();
        var textSb = new StringBuilder();

        try
        {
            var callbacks = new ChatStreamCallbacks
            {
                OnReasoningDelta = delta => Dispatcher.UIThread.Post(() =>
                {
                    reasoningSb.Append(delta);
                    liveBubble.AppendReasoning(delta);
                    ScrollToBottom();
                }),
                OnTextDelta = delta => Dispatcher.UIThread.Post(() =>
                {
                    textSb.Append(delta);
                    liveBubble.AppendText(delta);
                    ScrollToBottom();
                }),
                OnToolEvent = record => Dispatcher.UIThread.Post(() =>
                {
                    assistantRecord.ToolCalls.Add(record);
                    liveBubble.AddToolCall(record);
                    ScrollToBottom();
                }),
                RequestApprovalAsync = (title, detail) => PromptApprovalOnUiAsync(title, detail)
            };

            await _backend.SendTurnAsync(prompt, resolvedContext, contextSlice, mode, callbacks, _runCts.Token);
        }
        catch (OperationCanceledException)
        {
            textSb.Append("\n[Canceled]");
            liveBubble.AppendText("\n[Canceled]");
        }
        catch (Exception ex)
        {
            textSb.Append($"\n[Error: {ex.Message}]");
            liveBubble.AppendText($"\n[Error: {ex.Message}]");
        }
        finally
        {
            assistantRecord.Reasoning = reasoningSb.Length > 0 ? reasoningSb.ToString() : null;
            assistantRecord.Content = textSb.ToString();
            _activeSession.Messages.Add(assistantRecord);
            _history.Save(_activeSession);
            liveBubble.FinalizeSummary(assistantRecord.ToolCalls);
            liveBubble.RenderFinalMarkdown(assistantRecord.Content);

            _runCts?.Dispose();
            _runCts = null;
            _sendButton.Content = "Send";
            ScrollToBottom();
        }
    }

    private Control BuildStaticMessageBubble(ChatMessageRecord msg)
    {
        if (msg.Role == ChatRole.User)
        {
            return new Border
            {
                Background = new SolidColorBrush(Color.Parse("#CC2B2418")),
                BorderBrush = new SolidColorBrush(Color.Parse("#80D5A65A")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12, 8),
                HorizontalAlignment = HorizontalAlignment.Right,
                MaxWidth = 760,
                Child = new SelectableTextBlock
                {
                    Text = msg.Content,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.Parse("#F4EFE6"))
                }
            };
        }

        var bubble = new LiveAssistantRunBubble(this);
        if (!string.IsNullOrWhiteSpace(msg.Reasoning))
            bubble.AppendReasoning(msg.Reasoning);
        foreach (var tool in msg.ToolCalls)
            bubble.AddToolCall(tool);
        bubble.AppendText(msg.Content);
        bubble.FinalizeSummary(msg.ToolCalls);
        bubble.RenderFinalMarkdown(msg.Content);
        return bubble.Container;
    }

    private async Task<bool> PromptApprovalOnUiAsync(string title, string detail)
    {
        var tcs = new TaskCompletionSource<bool>();
        Dispatcher.UIThread.Post(async () =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner)
            {
                tcs.TrySetResult(false);
                return;
            }

            var approved = false;
            var dialog = new Window
            {
                Title = $"Approve {title}",
                Width = 480,
                Height = 200,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = new SolidColorBrush(Color.Parse("#191C23"))
            };
            var allowBtn = new Button { Content = "Allow", CornerRadius = new CornerRadius(8) };
            allowBtn.Click += (_, _) => { approved = true; dialog.Close(); };
            var denyBtn = new Button { Content = "Deny", CornerRadius = new CornerRadius(8) };
            denyBtn.Click += (_, _) => dialog.Close();

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
            btns.Children.Add(denyBtn);
            btns.Children.Add(allowBtn);

            dialog.Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#D5A65A")) },
                    new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 11, Foreground = Brushes.White },
                    btns
                }
            };
            await dialog.ShowDialog(owner);
            tcs.TrySetResult(approved);
        });
        return await tcs.Task;
    }

    internal void OpenDiffDialog(FileDiffPayload diff)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;

        var beforeBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            Text = diff.BeforeContent,
            FontFamily = new FontFamily("Consolas, Menlo, Monospace"),
            FontSize = 11
        };
        var afterBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            Text = diff.AfterContent,
            FontFamily = new FontFamily("Consolas, Menlo, Monospace"),
            FontSize = 11
        };

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*"),
            RowDefinitions = new RowDefinitions("Auto,*"),
            ColumnSpacing = 8,
            RowSpacing = 6,
            Margin = new Thickness(12)
        };
        grid.Children.Add(new TextBlock { Text = $"Before: {diff.FilePath}", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#E06C75")) });
        var afterTitle = new TextBlock { Text = $"After: {diff.FilePath}", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#98C379")) };
        Grid.SetColumn(afterTitle, 1);
        grid.Children.Add(afterTitle);
        Grid.SetRow(beforeBox, 1);
        grid.Children.Add(beforeBox);
        Grid.SetRow(afterBox, 1);
        Grid.SetColumn(afterBox, 1);
        grid.Children.Add(afterBox);

        new Window
        {
            Title = $"Diff — {System.IO.Path.GetFileName(diff.FilePath)}",
            Width = 920,
            Height = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#14171F")),
            Content = grid
        }.Show(owner);
    }

    private async Task ShowHistoryDialogAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
            return;

        SyncWorkspaceIfChanged();
        var dialog = new Window
        {
            Title = $"Archived Chats — {_history.WorkspaceKey}",
            Width = 540,
            Height = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#191C23"))
        };

        var rows = new StackPanel { Spacing = 8, Margin = new Thickness(12) };
        void RenderArchived()
        {
            rows.Children.Clear();
            var archived = _history.ListArchivedChats();
            if (archived.Count == 0)
            {
                rows.Children.Add(new TextBlock { Text = "No archived chats for this workspace yet.", Foreground = new SolidColorBrush(Color.Parse("#8D929E")) });
                return;
            }
            foreach (var item in archived)
            {
                var openBtn = MakePillButton("Re-open");
                openBtn.Click += (_, _) =>
                {
                    if (_history.ReopenChat(item.ChatId) is { } reopened)
                    {
                        _activeSession = reopened;
                        RenderSession(reopened);
                        dialog.Close();
                    }
                };
                var delBtn = MakePillButton("Delete");
                delBtn.Click += (_, _) =>
                {
                    _history.Delete(item.ChatId);
                    RenderArchived();
                };
                var card = new Border
                {
                    Background = new SolidColorBrush(Color.Parse("#20242C")),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10, 8),
                    Child = new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
                        ColumnSpacing = 6,
                        Children =
                        {
                            new StackPanel
                            {
                                Children =
                                {
                                    new TextBlock { Text = item.Title, FontWeight = FontWeight.SemiBold, FontSize = 12, Foreground = Brushes.White },
                                    new TextBlock { Text = $"{item.MessageCount} msgs · {item.UpdatedAt:g}", FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#8D929E")) }
                                }
                            },
                            SetCol(openBtn, 1),
                            SetCol(delBtn, 2)
                        }
                    }
                };
                rows.Children.Add(card);
            }
        }

        RenderArchived();
        dialog.Content = new ScrollViewer { Content = rows };
        await dialog.ShowDialog(owner);
    }

    private void HandleMentionAutocomplete()
    {
        var text = _inputBox.Text ?? string.Empty;
        var caret = Math.Clamp(_inputBox.CaretIndex, 0, text.Length);
        var atIdx = text.LastIndexOf('@', Math.Max(0, caret - 1));
        if (atIdx < 0 || (atIdx > 0 && !char.IsWhiteSpace(text[atIdx - 1])))
        {
            _mentionPopup.IsVisible = false;
            _mentionStartIndex = -1;
            return;
        }

        var token = text[(atIdx + 1)..caret];
        if (token.Any(char.IsWhiteSpace))
        {
            _mentionPopup.IsVisible = false;
            _mentionStartIndex = -1;
            return;
        }

        _mentionStartIndex = atIdx;
        var matches = WorkspaceContextResolver.ListMentionCandidates(_host, token);
        _mentionPopupList.ItemsSource = matches;
        if (matches.Count > 0)
        {
            _mentionPopupList.SelectedIndex = 0;
            _mentionPopup.IsVisible = true;
        }
        else
        {
            _mentionPopup.IsVisible = false;
        }
    }

    private void CommitSelectedMention()
    {
        if (!_mentionPopup.IsVisible || _mentionPopupList.SelectedItem is not string chosen || _mentionStartIndex < 0)
            return;

        var text = _inputBox.Text ?? string.Empty;
        var caret = Math.Clamp(_inputBox.CaretIndex, 0, text.Length);
        var insertion = $"@{chosen} ";
        _inputBox.Text = text[.._mentionStartIndex] + insertion + text[caret..];
        _inputBox.CaretIndex = _mentionStartIndex + insertion.Length;
        _mentionPopup.IsVisible = false;
        _mentionStartIndex = -1;
        _inputBox.Focus();
    }

    private async Task HandleInputKeyDownAsync(KeyEventArgs e)
    {
        if (_mentionPopup.IsVisible)
        {
            if (e.Key == Key.Down)
            {
                if (_mentionPopupList.ItemCount > 0)
                    _mentionPopupList.SelectedIndex = Math.Min(_mentionPopupList.SelectedIndex + 1, _mentionPopupList.ItemCount - 1);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Up)
            {
                if (_mentionPopupList.ItemCount > 0)
                    _mentionPopupList.SelectedIndex = Math.Max(_mentionPopupList.SelectedIndex - 1, 0);
                e.Handled = true;
                return;
            }
            if (e.Key is Key.Tab or Key.Enter)
            {
                CommitSelectedMention();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape)
            {
                _mentionPopup.IsVisible = false;
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            e.Handled = true;
            await SendOrCancelAsync();
        }
    }

    private void ScrollToBottom()
    {
        Dispatcher.UIThread.Post(() => _messagesScroll.ScrollToEnd());
    }

    private static Button MakePillButton(string text) => new()
    {
        Content = text,
        FontSize = 11,
        Padding = new Thickness(10, 4),
        CornerRadius = new CornerRadius(10)
    };

    private static Control SetCol(Control control, int col)
    {
        Grid.SetColumn(control, col);
        return control;
    }

    private sealed class LiveAssistantRunBubble
    {
        private readonly AiChatPanelControl _owner;
        private readonly Expander _reasoningExpander;
        private readonly SelectableTextBlock _reasoningText;
        private readonly Expander _toolsExpander;
        private readonly StackPanel _toolsList;
        private readonly SelectableTextBlock _responseText;
        private readonly StackPanel _markdownHost;
        private readonly Expander _summaryExpander;
        private readonly StackPanel _summaryList;

        public LiveAssistantRunBubble(AiChatPanelControl owner)
        {
            _owner = owner;

            _reasoningText = new SelectableTextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.Parse("#B4BAC6"))
            };
            _reasoningExpander = new Expander
            {
                Header = "Reasoning",
                IsExpanded = false,
                IsVisible = false,
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.Parse("#AA141821")),
                Content = _reasoningText
            };

            _toolsList = new StackPanel { Spacing = 4 };
            _toolsExpander = new Expander
            {
                Header = "Tools & Actions (0)",
                IsExpanded = false,
                IsVisible = false,
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.Parse("#AA141821")),
                Content = _toolsList
            };

            _responseText = new SelectableTextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#ECE9E2"))
            };
            _markdownHost = new StackPanel { Spacing = 6, IsVisible = false };

            _summaryList = new StackPanel { Spacing = 4 };
            _summaryExpander = new Expander
            {
                Header = "Run Summary (Writes & Commands)",
                IsExpanded = false,
                IsVisible = false,
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.Parse("#AA171D1A")),
                Content = _summaryList
            };

            var stack = new StackPanel { Spacing = 8 };
            stack.Children.Add(_reasoningExpander);
            stack.Children.Add(_toolsExpander);
            stack.Children.Add(_responseText);
            stack.Children.Add(_markdownHost);
            stack.Children.Add(_summaryExpander);

            Container = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#CC1C212B")),
                BorderBrush = new SolidColorBrush(Color.Parse("#303644")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12, 10),
                HorizontalAlignment = HorizontalAlignment.Left,
                MaxWidth = 820,
                Child = stack
            };
        }

        public Border Container { get; }

        public void AppendReasoning(string delta)
        {
            _reasoningExpander.IsVisible = true;
            _reasoningText.Text = (_reasoningText.Text ?? string.Empty) + delta;
        }

        public void AppendText(string delta)
        {
            _responseText.Text = (_responseText.Text ?? string.Empty) + delta;
        }

        public void AddToolCall(ToolInvocationRecord record)
        {
            _toolsExpander.IsVisible = true;
            var count = _toolsList.Children.Count + 1;
            _toolsExpander.Header = $"Tools & Actions ({count})";

            _toolsList.Children.Add(BuildToolRow(record));
        }

        public void RenderFinalMarkdown(string markdown)
        {
            if (string.IsNullOrWhiteSpace(markdown))
                return;

            _markdownHost.Children.Clear();
            var lines = markdown.Replace("\r\n", "\n").Split('\n');
            var textBuf = new StringBuilder();
            var codeBuf = new StringBuilder();
            var inCode = false;
            var codeLang = string.Empty;

            void FlushText()
            {
                var text = textBuf.ToString().TrimEnd();
                textBuf.Clear();
                if (string.IsNullOrWhiteSpace(text))
                    return;
                _markdownHost.Children.Add(new SelectableTextBlock
                {
                    Text = text,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.Parse("#ECE9E2"))
                });
            }

            foreach (var rawLine in lines)
            {
                if (rawLine.TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    if (!inCode)
                    {
                        FlushText();
                        inCode = true;
                        codeLang = rawLine.TrimStart()[3..].Trim();
                        codeBuf.Clear();
                    }
                    else
                    {
                        inCode = false;
                        _markdownHost.Children.Add(BuildCodeCard(codeLang, codeBuf.ToString().TrimEnd()));
                        codeBuf.Clear();
                    }
                    continue;
                }

                if (inCode)
                {
                    codeBuf.AppendLine(rawLine);
                }
                else if (rawLine.StartsWith("### ", StringComparison.Ordinal))
                {
                    FlushText();
                    _markdownHost.Children.Add(new TextBlock { Text = rawLine[4..], FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#E3C58F")), TextWrapping = TextWrapping.Wrap });
                }
                else if (rawLine.StartsWith("## ", StringComparison.Ordinal))
                {
                    FlushText();
                    _markdownHost.Children.Add(new TextBlock { Text = rawLine[3..], FontSize = 14, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse("#D5A65A")), TextWrapping = TextWrapping.Wrap });
                }
                else if (rawLine.StartsWith("# ", StringComparison.Ordinal))
                {
                    FlushText();
                    _markdownHost.Children.Add(new TextBlock { Text = rawLine[2..], FontSize = 15, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse("#F1D08A")), TextWrapping = TextWrapping.Wrap });
                }
                else
                {
                    textBuf.AppendLine(rawLine);
                }
            }

            if (inCode && codeBuf.Length > 0)
                _markdownHost.Children.Add(BuildCodeCard(codeLang, codeBuf.ToString().TrimEnd()));
            FlushText();

            _responseText.IsVisible = false;
            _markdownHost.IsVisible = true;
        }

        private static Control BuildCodeCard(string lang, string code) => new Border
        {
            Background = new SolidColorBrush(Color.Parse("#DD0E1117")),
            BorderBrush = new SolidColorBrush(Color.Parse("#303644")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 8),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(lang) ? "code" : lang,
                        FontSize = 10,
                        Foreground = new SolidColorBrush(Color.Parse("#8D929E"))
                    },
                    new SelectableTextBlock
                    {
                        Text = code,
                        FontFamily = new FontFamily("Consolas, Menlo, Monospace"),
                        FontSize = 11,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = new SolidColorBrush(Color.Parse("#D8D6D0"))
                    }
                }
            }
        };

        public void FinalizeSummary(IReadOnlyList<ToolInvocationRecord> tools)
        {
            var writesAndCmds = tools.Where(t => t.Kind is "write" or "command").ToArray();
            if (writesAndCmds.Length == 0)
                return;

            _summaryList.Children.Clear();
            foreach (var item in writesAndCmds)
                _summaryList.Children.Add(BuildToolRow(item));
            _summaryExpander.Header = $"Run Summary ({writesAndCmds.Length} write/command action(s))";
            _summaryExpander.IsVisible = true;
        }

        private Control BuildToolRow(ToolInvocationRecord record)
        {
            var color = record.Succeeded ? "#73C991" : "#F14C4C";
            var text = new TextBlock
            {
                Text = $"[{record.Kind.ToUpperInvariant()}] {record.Title}",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.Parse(color)),
                TextWrapping = TextWrapping.Wrap
            };

            if (record.Diff is null)
                return text;

            var diffBtn = new Button
            {
                Content = "View Diff",
                FontSize = 10,
                Padding = new Thickness(8, 2),
                CornerRadius = new CornerRadius(8)
            };
            diffBtn.Click += (_, _) => _owner.OpenDiffDialog(record.Diff);

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            grid.Children.Add(text);
            Grid.SetColumn(diffBtn, 1);
            grid.Children.Add(diffBtn);
            return grid;
        }
    }
}
