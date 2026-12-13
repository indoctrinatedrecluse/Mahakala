using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.Disassembler;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using Mahakala.Contracts;

namespace Mahakala.Extensions.Decompiler;

public sealed class DecompilerExtension : IMahakalaExtension
{
    private IExtensionContext? _context;

    public ValueTask InitializeAsync(IExtensionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _context = context;
        context.RegisterPanel(new PanelContribution(
            "Decompiler",
            "IL & C# Decompiler",
            "Bottom",
            host => new DecompilerPanel(host)));
        context.Logger.Info("IL & C# Decompiler extension activated.");
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _context?.Logger.Info("IL & C# Decompiler extension stopped.");
        _context = null;
        return ValueTask.CompletedTask;
    }
}

internal sealed class DecompilerPanel : UserControl
{
    private readonly IWorkspaceHostContext _host;
    private readonly ComboBox _assemblyCombo = new() { MinWidth = 240, FontSize = 11 };
    private readonly ListBox _typesList = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), FontSize = 11, FontFamily = new FontFamily("Consolas, Menlo, Monospace") };
    private readonly TextBox _csharpBox = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 12, Background = new SolidColorBrush(Color.Parse("#AA0E1014")) };
    private readonly TextBox _ilBox = new() { IsReadOnly = true, AcceptsReturn = true, FontFamily = new FontFamily("Consolas, Menlo, Monospace"), FontSize = 12, Background = new SolidColorBrush(Color.Parse("#AA0E1014")) };
    private readonly TextBlock _statusText = new() { Text = "Select a built .NET assembly (.dll) or browse any assembly.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AEB3BD")) };

    private CSharpDecompiler? _decompiler;
    private PEFile? _peFile;
    private string? _loadedAssemblyPath;

    public DecompilerPanel(IWorkspaceHostContext host)
    {
        _host = host;

        var scanBtn = new Button { Content = "Scan Workspace DLLs", FontSize = 11, Padding = new Thickness(8, 3) };
        scanBtn.Click += (_, _) => ScanAssemblies();

        var browseBtn = new Button { Content = "Open .dll...", FontSize = 11, Padding = new Thickness(8, 3) };
        browseBtn.Click += async (_, _) => await BrowseDllAsync();

        _assemblyCombo.SelectionChanged += (_, _) =>
        {
            if (_assemblyCombo.SelectedItem is string rel && !rel.StartsWith('(') && _host.WorkspaceRoot is not null)
                LoadAssembly(Path.Combine(_host.WorkspaceRoot, rel));
        };

        _typesList.SelectionChanged += (_, _) =>
        {
            if (_typesList.SelectedItem is TypeItem item)
                DecompileType(item.TypeDef);
        };

        var toolbar = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(6, 4) };
        toolbar.Children.Add(_assemblyCombo);
        toolbar.Children.Add(scanBtn);
        toolbar.Children.Add(browseBtn);

        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("240,*,*"), ColumnSpacing = 8, Margin = new Thickness(6) };
        split.Children.Add(_typesList);
        Grid.SetColumn(_csharpBox, 1);
        split.Children.Add(_csharpBox);
        Grid.SetColumn(_ilBox, 2);
        split.Children.Add(_ilBox);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        root.Children.Add(toolbar);
        Grid.SetRow(_statusText, 1);
        _statusText.Margin = new Thickness(6, 0, 6, 4);
        root.Children.Add(_statusText);
        Grid.SetRow(split, 2);
        root.Children.Add(split);
        Content = root;

        AttachedToVisualTree += (_, _) => ScanAssemblies();
    }

    private void ScanAssemblies()
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(_host.WorkspaceRoot) && Directory.Exists(_host.WorkspaceRoot))
        {
            list.AddRange(Directory.EnumerateFiles(_host.WorkspaceRoot, "*.dll", SearchOption.AllDirectories)
                .Where(p => p.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase) && !p.Contains("\\ref\\", StringComparison.OrdinalIgnoreCase))
                .Select(p => Path.GetRelativePath(_host.WorkspaceRoot, p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(60));
        }
        _assemblyCombo.ItemsSource = list.Count > 0 ? list : new[] { "(no bin/*.dll found — click Open .dll...)" };
        _assemblyCombo.SelectedIndex = 0;
    }

    private async Task BrowseDllAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open .NET Assembly",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(".NET Assemblies") { Patterns = ["*.dll", "*.exe"] }]
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } p)
            LoadAssembly(p);
    }

    private void LoadAssembly(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            _peFile?.Dispose();
            _loadedAssemblyPath = Path.GetFullPath(path);
            _peFile = new PEFile(_loadedAssemblyPath);
            _decompiler = new CSharpDecompiler(_loadedAssemblyPath, new DecompilerSettings());

            _typesList.Items.Clear();
            foreach (var t in _decompiler.TypeSystem.MainModule.TypeDefinitions
                         .Where(t => !t.Name.StartsWith('<'))
                         .OrderBy(t => t.FullName, StringComparer.OrdinalIgnoreCase))
            {
                _typesList.Items.Add(new TypeItem(t));
            }
            _statusText.Text = $"Loaded {_peFile.Name} ({_typesList.Items.Count} types).";
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Failed to load assembly: {ex.Message}";
        }
    }

    private void DecompileType(ITypeDefinition typeDef)
    {
        if (_decompiler is null || _peFile is null) return;
        try
        {
            _csharpBox.Text = _decompiler.DecompileTypeAsString(typeDef.FullTypeName);

            var ilOut = new PlainTextOutput();
            var dis = new ReflectionDisassembler(ilOut, CancellationToken.None);
            dis.DisassembleType(_peFile, (System.Reflection.Metadata.TypeDefinitionHandle)typeDef.MetadataToken);
            _ilBox.Text = ilOut.ToString();
        }
        catch (Exception ex)
        {
            _csharpBox.Text = $"Decompilation error: {ex.Message}";
        }
    }

    private sealed record TypeItem(ITypeDefinition TypeDef)
    {
        public override string ToString() => TypeDef.FullName;
    }
}
