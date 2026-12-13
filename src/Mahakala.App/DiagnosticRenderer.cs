using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Mahakala.Contracts;

namespace Mahakala.App;

public sealed class DiagnosticRenderer : IBackgroundRenderer
{
    private static readonly Pen ErrorPen = new(new SolidColorBrush(Color.Parse("#F14C4C")), 1.25);
    private static readonly Pen WarningPen = new(new SolidColorBrush(Color.Parse("#CCA700")), 1.25);
    private static readonly Pen InfoPen = new(new SolidColorBrush(Color.Parse("#3794FF")), 1.25);

    private static readonly IBrush ErrorHighlight = new SolidColorBrush(Color.FromArgb(40, 241, 76, 76));
    private static readonly IBrush WarningHighlight = new SolidColorBrush(Color.FromArgb(32, 204, 167, 0));
    private static readonly IBrush InfoHighlight = new SolidColorBrush(Color.FromArgb(28, 55, 148, 255));

    private IReadOnlyList<BuildDiagnostic> _diagnostics = [];

    public KnownLayer Layer => KnownLayer.Selection;

    public void SetDiagnostics(IReadOnlyList<BuildDiagnostic> diagnostics)
    {
        _diagnostics = diagnostics;
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_diagnostics.Count == 0 || textView.Document is null || textView.Document.TextLength == 0)
            return;

        var document = textView.Document;
        foreach (var diagnostic in _diagnostics)
        {
            var startLine = Math.Clamp(diagnostic.StartLine + 1, 1, document.LineCount);
            var docStartLine = document.GetLineByNumber(startLine);
            var startCol = Math.Clamp(diagnostic.StartColumn + 1, 1, docStartLine.Length + 1);
            var startOffset = document.GetOffset(startLine, startCol);

            var endLine = Math.Clamp(diagnostic.EndLine + 1, startLine, document.LineCount);
            var docEndLine = document.GetLineByNumber(endLine);
            var endCol = Math.Clamp(diagnostic.EndColumn + 1, 1, docEndLine.Length + 1);
            var endOffset = document.GetOffset(endLine, endCol);

            if (endOffset <= startOffset)
            {
                if (startOffset < document.TextLength && docStartLine.Length > 0)
                    endOffset = Math.Min(startOffset + Math.Max(1, docStartLine.EndOffset - startOffset), document.TextLength);
                else if (docStartLine.Length > 0)
                    startOffset = docStartLine.Offset;
            }

            if (endOffset <= startOffset)
                continue;

            var segment = new TextSegment { StartOffset = startOffset, Length = endOffset - startOffset };
            var (pen, highlight) = diagnostic.Severity switch
            {
                DiagnosticSeverity.Error => (ErrorPen, ErrorHighlight),
                DiagnosticSeverity.Warning => (WarningPen, WarningHighlight),
                _ => (InfoPen, InfoHighlight)
            };

            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
            {
                if (rect.Width <= 0 || rect.Height <= 0)
                    continue;

                drawingContext.FillRectangle(highlight, rect);
                DrawSquiggle(drawingContext, pen, rect);
            }
        }
    }

    private static void DrawSquiggle(DrawingContext drawingContext, Pen pen, Rect rect)
    {
        const double waveStep = 3.5;
        const double waveHeight = 2.0;

        var y = rect.Bottom - 1.0;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            var x = rect.Left;
            ctx.BeginFigure(new Point(x, y), isFilled: false);
            var up = true;
            while (x < rect.Right)
            {
                var nextX = Math.Min(x + waveStep, rect.Right);
                var nextY = up ? y - waveHeight : y + waveHeight * 0.5;
                ctx.LineTo(new Point(nextX, nextY));
                x = nextX;
                up = !up;
            }
        }
        drawingContext.DrawGeometry(null, pen, geometry);
    }
}
