using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mahakala.Contracts;

namespace Mahakala.Extensions.ToolchainHealth;

public sealed class ToolchainHealthExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "ToolchainHealth",
            "Toolchain Health",
            "Bottom",
            host => new ToolchainHealthPanel(context.CompilerResolver, context.ProcessRunner, host)));
        context.Logger.Info("Toolchain & SDK Health extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("Toolchain & SDK Health extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class ToolchainHealthPanel : UserControl
{
    private static readonly string[] Tools = ["dotnet", "solc", "node", "npm", "git", "gh"];

    private readonly ICompilerResolver _resolver;
    private readonly IProcessRunner _runner;
    private readonly IWorkspaceHostContext _host;
    private readonly StackPanel _rows = new() { Spacing = 6, Margin = new Thickness(6) };
    private readonly TextBlock _sdksText = new() { FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 2) };

    public ToolchainHealthPanel(ICompilerResolver resolver, IProcessRunner runner, IWorkspaceHostContext host)
    {
        _resolver = resolver;
        _runner = runner;
        _host = host;

        var rescanBtn = new Button { Content = "Rescan Toolchains", FontSize = 11, Padding = new Thickness(10, 4), Margin = new Thickness(6, 4) };
        rescanBtn.Click += async (_, _) =>
        {
            _resolver.InvalidateCache();
            await RefreshAsync();
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        root.Children.Add(rescanBtn);
        Grid.SetRow(_sdksText, 1);
        root.Children.Add(_sdksText);
        Grid.SetRow(_rows, 2);
        root.Children.Add(new ScrollViewer { Content = _rows });
        Content = root;

        AttachedToVisualTree += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _rows.Children.Clear();
        var root = _host.WorkspaceRoot ?? Environment.CurrentDirectory;

        foreach (var tool in Tools)
        {
            var res = await _resolver.ResolveAsync(new CompilerRequest(tool, root));
            var statusColor = res.IsResolved ? "#73C991" : "#E2C08D";
            var detail = res.IsResolved && res.Toolchain is not null
                ? $"{res.Toolchain.Version}  ({res.Toolchain.Source})  —  {res.Toolchain.ExecutablePath}"
                : res.Message;

            _rows.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#CC1A1E26")),
                BorderBrush = new SolidColorBrush(Color.Parse("#30343D")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 6),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("90,*"),
                    Children =
                    {
                        new TextBlock { Text = tool, FontWeight = FontWeight.Bold, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse(statusColor)) },
                        SetCol(new TextBlock { Text = detail, FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#D8D6D0")) }, 1)
                    }
                }
            });

            if (tool == "dotnet" && res.IsResolved && res.Toolchain is not null)
            {
                try
                {
                    var sdks = await _runner.RunAsync(new ProcessRequest(res.Toolchain.ExecutablePath, ["--list-sdks"], root));
                    if (sdks.ExitCode == 0 && !string.IsNullOrWhiteSpace(sdks.StandardOutput))
                        _sdksText.Text = ".NET SDKs: " + string.Join("  |  ", sdks.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
                }
                catch { }
            }
        }
    }

    private static Control SetCol(Control c, int col)
    {
        Grid.SetColumn(c, col);
        return c;
    }
}
