using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MaxaScan.Core.Model;

namespace MaxaScan.App;

/// <summary>„Слънце“: the folder in the middle, its subfolders in rings around it, each as wide as the space it takes.</summary>
public sealed class SunburstView : FrameworkElement
{
    private NodeDto? _root;
    private readonly List<(NodeDto N, double R0, double R1, double A0, double A1)> _hits = new();
    private NodeDto? _hover;

    public event Action<NodeDto>? Opened;
    public event Action<NodeDto>? Selected;
    private string? _selectedPath;
    public string? SelectedPath { get => _selectedPath; set { if (_selectedPath == value) return; _selectedPath = value; InvalidateVisual(); } }
    private static readonly Pen SelectPen = new(Palette.Brush(Color.FromRgb(0xFF, 0xD6, 0x0A)), 3);
    public event Action<NodeDto, Point>? ContextRequested;

    public NodeDto? Root
    {
        get => _root;
        set
        {
            _root = value;
            // A tooltip of the old view must not stay on the screen (e.g. after switching to a cloud drive).
            HideTip();
            InvalidateVisual();
        }
    }

    private void HideTip()
    {
        if (ToolTip is System.Windows.Controls.ToolTip t) t.IsOpen = false;
        ToolTip = null;
        _hover = null;
    }

    protected override void OnRender(DrawingContext dc)
    {
        _hits.Clear();
        dc.DrawRoundedRectangle(Palette.Brush(Color.FromRgb(0x0B, 0x0D, 0x10)), null, new Rect(0, 0, ActualWidth, ActualHeight), 10, 10);
        if (_root is null || _root.Size <= 0) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        var max = Math.Min(ActualWidth, ActualHeight) / 2 - 10;
        if (max < 40) return;
        var levels = 4;
        var ring = (max - max * 0.22) / levels;
        var inner = max * 0.22;
        dc.DrawEllipse(Palette.Brush(Color.FromRgb(0x1E, 0x24, 0x30)), null, c, inner - 2, inner - 2);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var t = new FormattedText(Loc.Size(_root.Size), Loc.Culture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI Semibold"), 14, Brushes.White, dpi);
        dc.DrawText(t, new Point(c.X - t.Width / 2, c.Y - t.Height / 2));
        Draw(dc, _root, c, inner, ring, 0, 360, 0, levels);
    }

    private void Draw(DrawingContext dc, NodeDto node, Point c, double inner, double ring, double a0, double a1, int level, int levels)
    {
        if (node.Children is null || level >= levels) return;
        var total = (double)node.Size;
        if (total <= 0) return;
        var a = a0;
        foreach (var k in node.Children.OrderByDescending(x => x.Size))
        {
            var span = (a1 - a0) * k.Size / total;
            if (span < 0.4) { a += span; continue; }
            var r0 = inner + level * ring;
            var r1 = r0 + ring - 2;
            var color = Palette.Shade(Palette.Of(k.IsOther ? 0 : k.Category), 1.0 - level * 0.1);
            var geo = Segment(c, r0, r1, a, a + span - (span > 1 ? 0.4 : 0));
            dc.DrawGeometry(Palette.Brush(color), ReferenceEquals(k, _hover) ? new Pen(Brushes.White, 2) : !k.IsOther && k.Path == _selectedPath ? SelectPen : null, geo);
            _hits.Add((k, r0, r1, a, a + span));
            if (k.IsDir && !k.IsOther) Draw(dc, k, c, inner, ring, a, a + span, level + 1, levels);
            a += span;
        }
    }

    private static Geometry Segment(Point c, double r0, double r1, double a0, double a1)
    {
        Point P(double r, double deg)
        {
            var rad = (deg - 90) * Math.PI / 180;
            return new Point(c.X + r * Math.Cos(rad), c.Y + r * Math.Sin(rad));
        }
        var large = a1 - a0 > 180;
        if (a1 - a0 >= 359.9)
        {
            var g = new GeometryGroup { FillRule = FillRule.EvenOdd };
            g.Children.Add(new EllipseGeometry(c, r1, r1));
            g.Children.Add(new EllipseGeometry(c, r0, r0));
            return g;
        }
        var fig = new PathFigure { StartPoint = P(r0, a0), IsClosed = true };
        fig.Segments.Add(new LineSegment(P(r1, a0), true));
        fig.Segments.Add(new ArcSegment(P(r1, a1), new Size(r1, r1), 0, large, SweepDirection.Clockwise, true));
        fig.Segments.Add(new LineSegment(P(r0, a1), true));
        fig.Segments.Add(new ArcSegment(P(r0, a0), new Size(r0, r0), 0, large, SweepDirection.Counterclockwise, true));
        var geo = new PathGeometry();
        geo.Figures.Add(fig);
        return geo;
    }

    private NodeDto? HitAt(Point p)
    {
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        var dx = p.X - c.X;
        var dy = p.Y - c.Y;
        var r = Math.Sqrt(dx * dx + dy * dy);
        var deg = (Math.Atan2(dy, dx) * 180 / Math.PI + 90 + 360) % 360;
        foreach (var h in _hits)
            if (r >= h.R0 && r <= h.R1 && deg >= h.A0 && deg <= h.A1) return h.N;
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var n = HitAt(e.GetPosition(this));
        if (ReferenceEquals(n, _hover)) return;
        _hover = n;
        ToolTip = n is null ? null : n.IsOther ? Loc.Size(n.Size) : $"{n.Path}\n{Loc.Size(n.Size)}" + TreemapView.About(n.Path);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (HitAt(e.GetPosition(this)) is not { IsOther: false } n) return;
        if (e.ClickCount == 1) Selected?.Invoke(n);
        else if (e.ClickCount == 2 && n.IsDir) Opened?.Invoke(n);
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        if (HitAt(e.GetPosition(this)) is { IsOther: false } n) ContextRequested?.Invoke(n, e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e)
    {
        HideTip();
        InvalidateVisual();
    }
}
