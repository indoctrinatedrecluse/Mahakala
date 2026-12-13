using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Mahakala.Core;

namespace Mahakala.App.Views;

public sealed class GitGraphView : UserControl
{
    private readonly GitGraphCanvas _canvas = new();
    private readonly TextBlock _emptyText;

    public GitGraphView()
    {
        _emptyText = new TextBlock
        {
            Text = "Open a Git repository to view its branch and commit graph.",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.Parse("#8D929E")),
            Margin = new Thickness(12)
        };

        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _canvas
        };

        var grid = new Grid();
        grid.Children.Add(scroller);
        grid.Children.Add(_emptyText);
        Content = grid;
    }

    public void UpdateCommits(IReadOnlyList<GitCommitNode> commits)
    {
        _emptyText.IsVisible = commits.Count == 0;
        _canvas.SetCommits(commits);
    }

    private sealed class GitGraphCanvas : Control
    {
        private const double RowHeight = 28;
        private const double LaneWidth = 16;
        private const double LeftMargin = 14;
        private static readonly Color[] LaneColors =
        [
            Color.Parse("#D5A65A"),
            Color.Parse("#56B6C2"),
            Color.Parse("#98C379"),
            Color.Parse("#C678DD"),
            Color.Parse("#61AFEF"),
            Color.Parse("#E06C75")
        ];

        private IReadOnlyList<GitCommitNode> _commits = [];
        private readonly List<(GitCommitNode Commit, int Lane, List<(int FromLane, int ToRow, int ToLane)> Edges)> _layout = [];
        private int _maxLanes = 1;

        public void SetCommits(IReadOnlyList<GitCommitNode> commits)
        {
            _commits = commits;
            ComputeLayout();
            InvalidateMeasure();
            InvalidateVisual();
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var height = Math.Max(120, _layout.Count * RowHeight + 16);
            var width = Math.Max(700, LeftMargin + (_maxLanes + 1) * LaneWidth + 640);
            return new Size(width, height);
        }

        private void ComputeLayout()
        {
            _layout.Clear();
            if (_commits.Count == 0)
            {
                _maxLanes = 1;
                return;
            }

            var indexByHash = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < _commits.Count; i++)
                indexByHash[_commits[i].Hash] = i;

            var activeLanes = new List<string?>();
            var assignedLane = new int[_commits.Count];

            for (var row = 0; row < _commits.Count; row++)
            {
                var commit = _commits[row];
                var lane = activeLanes.FindIndex(h => string.Equals(h, commit.Hash, StringComparison.OrdinalIgnoreCase));
                if (lane < 0)
                {
                    lane = activeLanes.FindIndex(h => h is null);
                    if (lane < 0)
                    {
                        lane = activeLanes.Count;
                        activeLanes.Add(commit.Hash);
                    }
                    else
                    {
                        activeLanes[lane] = commit.Hash;
                    }
                }

                assignedLane[row] = lane;
                activeLanes[lane] = commit.ParentHashes.Count > 0 ? commit.ParentHashes[0] : null;

                for (var p = 1; p < commit.ParentHashes.Count; p++)
                {
                    var parentHash = commit.ParentHashes[p];
                    if (!activeLanes.Contains(parentHash))
                    {
                        var empty = activeLanes.FindIndex(h => h is null);
                        if (empty >= 0) activeLanes[empty] = parentHash;
                        else activeLanes.Add(parentHash);
                    }
                }
            }

            _maxLanes = Math.Max(1, assignedLane.Max() + 1);
            for (var row = 0; row < _commits.Count; row++)
            {
                var commit = _commits[row];
                var edges = new List<(int, int, int)>();
                foreach (var parent in commit.ParentHashes)
                {
                    if (indexByHash.TryGetValue(parent, out var targetRow))
                        edges.Add((assignedLane[row], targetRow, assignedLane[targetRow]));
                }
                _layout.Add((commit, assignedLane[row], edges));
            }
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            if (_layout.Count == 0)
                return;

            var typeface = new Typeface("Consolas, Menlo, Monospace");
            var textStartX = LeftMargin + (_maxLanes + 1) * LaneWidth + 12;

            // Draw edges first
            for (var row = 0; row < _layout.Count; row++)
            {
                var (_, lane, edges) = _layout[row];
                var x1 = LeftMargin + lane * LaneWidth;
                var y1 = 14 + row * RowHeight;

                foreach (var (_, targetRow, targetLane) in edges)
                {
                    var x2 = LeftMargin + targetLane * LaneWidth;
                    var y2 = 14 + targetRow * RowHeight;
                    var color = LaneColors[targetLane % LaneColors.Length];
                    var pen = new Pen(new SolidColorBrush(color), 1.6);
                    context.DrawLine(pen, new Point(x1, y1), new Point(x2, y2));
                }
            }

            // Draw commit nodes and labels
            for (var row = 0; row < _layout.Count; row++)
            {
                var (commit, lane, _) = _layout[row];
                var cx = LeftMargin + lane * LaneWidth;
                var cy = 14 + row * RowHeight;
                var color = LaneColors[lane % LaneColors.Length];
                var brush = new SolidColorBrush(color);

                context.DrawEllipse(brush, new Pen(new SolidColorBrush(Color.Parse("#111318")), 1.5), new Point(cx, cy), 4.5, 4.5);

                var x = textStartX;
                var hashText = new FormattedText(commit.ShortHash, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    typeface, 12, new SolidColorBrush(Color.Parse("#D5A65A")));
                context.DrawText(hashText, new Point(x, cy - hashText.Height / 2));
                x += hashText.Width + 10;

                foreach (var r in commit.Refs)
                {
                    var isHead = r.Contains("HEAD", StringComparison.OrdinalIgnoreCase);
                    var pillBg = new SolidColorBrush(Color.Parse(isHead ? "#2B4C3F" : "#252932"));
                    var pillFg = new SolidColorBrush(Color.Parse(isHead ? "#73C991" : "#61AFEF"));
                    var refText = new FormattedText(r, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        typeface, 11, pillFg);
                    var pillRect = new Rect(x, cy - (refText.Height + 4) / 2, refText.Width + 10, refText.Height + 4);
                    context.DrawRectangle(pillBg, new Pen(pillFg, 0.7), pillRect, 3, 3);
                    context.DrawText(refText, new Point(x + 5, cy - refText.Height / 2));
                    x += pillRect.Width + 6;
                }

                var subjectText = new FormattedText(commit.Subject, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    Typeface.Default, 12, new SolidColorBrush(Color.Parse("#ECE9E2")));
                context.DrawText(subjectText, new Point(x, cy - subjectText.Height / 2));
                x += subjectText.Width + 12;

                var metaText = new FormattedText($"— {commit.Author} ({commit.RelativeDate})",
                    CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11,
                    new SolidColorBrush(Color.Parse("#8D929E")));
                context.DrawText(metaText, new Point(x, cy - metaText.Height / 2));
            }
        }
    }
}
