using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Mahakala.WpfPreviewer;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string? inputPath = null;
        string? outputPath = null;
        double width = 900;
        double height = 600;

        for (var i = 0; i < args.Length - 1; i++)
        {
            switch (args[i])
            {
                case "--input": inputPath = args[++i]; break;
                case "--output": outputPath = args[++i]; break;
                case "--width": double.TryParse(args[++i], out width); break;
                case "--height": double.TryParse(args[++i], out height); break;
            }
        }

        if (string.IsNullOrWhiteSpace(inputPath) || string.IsNullOrWhiteSpace(outputPath) || !File.Exists(inputPath))
        {
            Console.Error.WriteLine("Usage: Mahakala.WpfPreviewer --input <file.xaml> --output <out.png> [--width 900] [--height 600]");
            return 2;
        }

        try
        {
            var rawXaml = File.ReadAllText(inputPath);
            var sanitized = Regex.Replace(rawXaml, @"\s+x:Class=""[^""]*""", string.Empty);

            var parsed = XamlReader.Parse(sanitized);
            UIElement rootElement;
            if (parsed is Window win)
            {
                if (win.Width > 0 && !double.IsNaN(win.Width)) width = win.Width;
                if (win.Height > 0 && !double.IsNaN(win.Height)) height = win.Height;
                var content = win.Content as UIElement ?? new TextBlock
                {
                    Text = $"WPF Window: {win.Title}",
                    Foreground = Brushes.White,
                    Margin = new Thickness(16)
                };
                win.Content = null;
                rootElement = content;
            }
            else if (parsed is UIElement ui)
            {
                rootElement = ui;
            }
            else
            {
                rootElement = new TextBlock
                {
                    Text = $"Loaded WPF object: {parsed?.GetType().Name ?? "null"}",
                    Foreground = Brushes.White,
                    Margin = new Thickness(16)
                };
            }

            var host = new Grid
            {
                Width = width,
                Height = height,
                Background = new SolidColorBrush(Color.FromRgb(21, 24, 32))
            };
            host.Children.Add(rootElement);

            host.Measure(new Size(width, height));
            host.Arrange(new Rect(0, 0, width, height));
            host.UpdateLayout();

            var rtb = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(host);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
            using var fs = File.Create(outputPath);
            encoder.Save(fs);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
