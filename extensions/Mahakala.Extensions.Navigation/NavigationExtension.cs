using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Threading;
using Mahakala.Contracts;

namespace Mahakala.Extensions.Navigation;

public sealed class NavigationExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "Outline",
            "Outline",
            "Left",
            host => new OutlinePanel(host)));
        context.Logger.Info("Document Outline & References extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Document Outline & References extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class OutlinePanel : UserControl
{
    private static readonly Regex SolSymbolRegex = new(@"^\s*(contract|interface|library|struct|enum|function|event|modifier)\s+(?<name>[A-Za-z_]\w*)", RegexOptions.Compiled);

    private readonly IWorkspaceHostContext _host;
    private readonly TreeView _tree;
    private readonly TextBlock _headerText = new() { Text = "No active document", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#8D929E")) };

    public OutlinePanel(IWorkspaceHostContext host)
    {
        _host = host;

        _tree = new TreeView
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            ItemTemplate = new FuncTreeDataTemplate<OutlineSymbol>(
                (sym, _) => new TextBlock
                {
                    Text = $"[{sym.Kind}] {sym.Name}  :{sym.Line}",
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.Parse("#D8D6D0"))
                },
                sym => sym.Children)
        };
        _tree.DoubleTapped += async (_, _) =>
        {
            if (_tree.SelectedItem is OutlineSymbol sym && _host.ActiveFilePath is not null)
                await _host.OpenFileAsync(_host.ActiveFilePath, sym.Line, sym.Column);
        };

        var refreshBtn = new Button { Content = "↻", FontSize = 12, Padding = new Thickness(6, 2) };
        refreshBtn.Click += async (_, _) => await RefreshAsync();

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(6, 4) };
        top.Children.Add(_headerText);
        Grid.SetColumn(refreshBtn, 1);
        top.Children.Add(refreshBtn);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        root.Children.Add(top);
        Grid.SetRow(_tree, 1);
        root.Children.Add(_tree);
        Content = root;

        _host.ActiveDocumentChanged += (_, _) => Dispatcher.UIThread.Post(async () => await RefreshAsync());
        AttachedToVisualTree += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        var path = _host.ActiveFilePath;
        var text = _host.ActiveDocumentText;
        if (string.IsNullOrEmpty(text))
        {
            _headerText.Text = "No active document";
            _tree.ItemsSource = Array.Empty<OutlineSymbol>();
            return;
        }

        _headerText.Text = path is null ? "Untitled" : Path.GetFileName(path);
        var ext = path is null ? ".sol" : Path.GetExtension(path);
        if (ext.Equals(".cs", StringComparison.OrdinalIgnoreCase))
        {
            var svc = _host.LanguageServices.FirstOrDefault(s => s.LanguageId.Equals("csharp", StringComparison.OrdinalIgnoreCase));
            if (svc is not null)
            {
                var symbols = await svc.GetOutlineSymbolsAsync(new BuildRequest(path ?? "Scratch.cs", text, _host.WorkspaceRoot ?? ""));
                _tree.ItemsSource = symbols;
                return;
            }
        }

        // Solidity / generic outline
        var list = new List<OutlineSymbol>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var m = SolSymbolRegex.Match(lines[i]);
            if (m.Success)
                list.Add(new OutlineSymbol(m.Groups["name"].Value, m.Groups[1].Value, i + 1, 1, []));
        }
        _tree.ItemsSource = list;
    }
}
