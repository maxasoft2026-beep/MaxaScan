using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MaxaScan.Core.Model;

namespace MaxaScan.App;

/// <summary>Colours of the file types (the palette of the vision).</summary>
public static class Palette
{
    private static readonly Color[] Colors =
    [
        Color.FromRgb(0x4A, 0x52, 0x63), // other
        Color.FromRgb(0x2F, 0xA5, 0x8A), // documents
        Color.FromRgb(0xC2, 0x57, 0x7A), // images
        Color.FromRgb(0x8A, 0x5C, 0xD6), // video
        Color.FromRgb(0xB3, 0x9A, 0x2E), // audio
        Color.FromRgb(0x3B, 0x6F, 0xD8), // archives / backups
        Color.FromRgb(0x5E, 0x8F, 0x3E), // installers
        Color.FromRgb(0xD9, 0x82, 0x2B), // databases
        Color.FromRgb(0x6B, 0x73, 0x85), // system
        Color.FromRgb(0x2E, 0x9D, 0xB3), // code
        Color.FromRgb(0x4A, 0x52, 0x63), // folder
    ];

    public static Color Of(int category) => Colors[Math.Clamp(category, 0, Colors.Length - 1)];

    public static Color Shade(Color c, double f) =>
        Color.FromRgb((byte)Math.Clamp(c.R * f, 0, 255), (byte)Math.Clamp(c.G * f, 0, 255), (byte)Math.Clamp(c.B * f, 0, 255));

    public static bool IsLight(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 150;

    public static SolidColorBrush Brush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}

/// <summary>
/// The tiles (treemap): every folder and file is a rectangle as big as the space it takes.
/// Squarified layout, nested two levels inside the big folders; drawn with one DrawingContext pass.
/// </summary>
public sealed class TreemapView : FrameworkElement
{
    private readonly List<(Rect R, NodeDto N, int Depth)> _hits = new();
    private NodeDto? _root;
    private NodeDto? _hover;
    private Dictionary<string, long> _growth = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface Regular = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Pen GrowthPen = new(Palette.Brush(Color.FromRgb(0xFF, 0xA9, 0x4D)), 3);
    private static readonly Pen HoverPen = new(Brushes.White, 2);
    private static readonly Pen SelectPen = new(Palette.Brush(Color.FromRgb(0xFF, 0xD6, 0x0A)), 3);
    private static readonly Pen Gap = new(Palette.Brush(Color.FromRgb(0x0B, 0x0D, 0x10)), 2);

    public event Action<NodeDto>? Hovered;
    public event Action<NodeDto>? Opened;
    public event Action<NodeDto>? Selected;
    public event Action<NodeDto, Point>? ContextRequested;

    private string? _selectedPath;
    /// <summary>The tile shown in the panel on the right (a yellow frame).</summary>
    public string? SelectedPath { get => _selectedPath; set { if (_selectedPath == value) return; _selectedPath = value; InvalidateVisual(); } }

    public TreemapView()
    {
        ClipToBounds = true;
        Focusable = true;
    }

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

    public void SetGrowth(GrowthReport? g)
    {
        _growth = g?.Items.ToDictionary(i => i.Path.TrimEnd('\\'), i => i.Delta, StringComparer.OrdinalIgnoreCase) ?? new(StringComparer.OrdinalIgnoreCase);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        _hits.Clear();
        var area = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRoundedRectangle(Palette.Brush(Color.FromRgb(0x0B, 0x0D, 0x10)), null, area, 10, 10);
        if (_root?.Children is not { Count: > 0 } kids || area.Width < 10 || area.Height < 10) return;
        DrawLevel(dc, kids, area, 0);
    }

    private void DrawLevel(DrawingContext dc, List<NodeDto> items, Rect area, int depth)
    {
        foreach (var (node, r) in Squarify(items.Where(i => i.Size > 0).ToList(), area))
        {
            if (r.Width < 1 || r.Height < 1) continue;
            var inner = new Rect(r.X + 1, r.Y + 1, Math.Max(0, r.Width - 2), Math.Max(0, r.Height - 2));
            var baseColor = Palette.Of(node.IsOther ? 0 : node.Category);
            var color = Palette.Shade(baseColor, depth == 0 ? 1.0 : depth == 1 ? 0.88 : 0.78);
            var nested = node.IsDir && node.Children is { Count: > 0 } && inner.Width > 70 && inner.Height > 52 && depth < 2;
            if (nested) color = Palette.Shade(baseColor, depth == 0 ? 0.62 : 0.55);
            var radius = depth == 0 ? 6 : 4;
            dc.DrawRoundedRectangle(Palette.Brush(color), null, inner, radius, radius);
            _hits.Add((inner, node, depth));

            var textColor = Palette.IsLight(color) ? Color.FromRgb(0x1A, 0x12, 0x06) : Colors.White;
            var grew = _growth.TryGetValue(node.Path.TrimEnd('\\'), out var delta) && !node.IsOther;
            if (nested)
            {
                DrawLabel(dc, node, new Rect(inner.X + 6, inner.Y + 3, inner.Width - 12, 18), textColor, depth, grew ? delta : null, oneLine: true);
                var content = new Rect(inner.X + 3, inner.Y + 22, Math.Max(0, inner.Width - 6), Math.Max(0, inner.Height - 25));
                DrawLevel(dc, node.Children!, content, depth + 1);
            }
            else if (inner.Width > 46 && inner.Height > 22)
            {
                DrawLabel(dc, node, new Rect(inner.X + 8, inner.Y + 6, inner.Width - 14, inner.Height - 10), textColor, depth, grew ? delta : null, oneLine: false);
            }
            if (grew) dc.DrawRoundedRectangle(null, GrowthPen, new Rect(inner.X + 1.5, inner.Y + 1.5, Math.Max(0, inner.Width - 3), Math.Max(0, inner.Height - 3)), radius, radius);
            if (!node.IsOther && node.Path == _selectedPath) dc.DrawRoundedRectangle(null, SelectPen, new Rect(inner.X + 1.5, inner.Y + 1.5, Math.Max(0, inner.Width - 3), Math.Max(0, inner.Height - 3)), radius, radius);
            if (ReferenceEquals(node, _hover)) dc.DrawRoundedRectangle(null, HoverPen, inner, radius, radius);
        }
    }

    private void DrawLabel(DrawingContext dc, NodeDto node, Rect box, Color color, int depth, long? delta, bool oneLine)
    {
        if (box.Width < 20 || box.Height < 12) return;
        var name = node.IsOther ? Loc.F("Other", node.Name.Trim('(', ')')) : node.Name;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var brush = Palette.Brush(color);
        var size = depth == 0 && !oneLine && box.Width > 160 && box.Height > 60 ? 15 : 12.5;
        var title = new FormattedText(name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Bold, size, brush, dpi)
        {
            MaxTextWidth = Math.Max(1, box.Width), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
        };
        if (oneLine)
        {
            var sizeText = "  " + Loc.Size(node.Size) + (delta is { } d ? "  +" + Loc.Size(d) : "");
            var t2 = new FormattedText(name + sizeText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Bold, 12, brush, dpi)
            {
                MaxTextWidth = Math.Max(1, box.Width), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
            };
            dc.DrawText(t2, box.TopLeft);
            return;
        }
        dc.DrawText(title, box.TopLeft);
        if (box.Height < title.Height + 14) return;
        var sub = Loc.Size(node.Size) + (delta is { } dd ? " · +" + Loc.Size(dd) : "");
        var subBrush = Palette.Brush(Color.FromArgb(0xD0, color.R, color.G, color.B));
        var t = new FormattedText(sub, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Regular, 12, subBrush, dpi)
        {
            MaxTextWidth = Math.Max(1, box.Width), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
        };
        dc.DrawText(t, new Point(box.X, box.Y + title.Height + 1));
    }

    /// <summary>Squarified treemap (Bruls, Huizing, van Wijk): rows of tiles kept as close to squares as possible.</summary>
    public static List<(NodeDto, Rect)> Squarify(List<NodeDto> items, Rect area)
    {
        var result = new List<(NodeDto, Rect)>();
        var total = items.Sum(i => (double)i.Size);
        if (total <= 0 || area.Width <= 0 || area.Height <= 0) return result;
        var scale = area.Width * area.Height / total;
        var rest = new Rect(area.X, area.Y, area.Width, area.Height);
        var row = new List<NodeDto>();
        double Worst(List<NodeDto> r, double side)
        {
            if (r.Count == 0) return double.MaxValue;
            var s = r.Sum(i => i.Size * scale);
            var max = r.Max(i => i.Size * scale);
            var min = r.Min(i => i.Size * scale);
            return Math.Max(side * side * max / (s * s), s * s / (side * side * min));
        }
        void Place(List<NodeDto> r)
        {
            var s = r.Sum(i => i.Size * scale);
            if (rest.Width >= rest.Height)
            {
                var w = rest.Height > 0 ? s / rest.Height : 0;
                var y = rest.Y;
                foreach (var i in r)
                {
                    var h = w > 0 ? i.Size * scale / w : 0;
                    result.Add((i, new Rect(rest.X, y, w, h)));
                    y += h;
                }
                rest = new Rect(rest.X + w, rest.Y, Math.Max(0, rest.Width - w), rest.Height);
            }
            else
            {
                var h = rest.Width > 0 ? s / rest.Width : 0;
                var x = rest.X;
                foreach (var i in r)
                {
                    var w = h > 0 ? i.Size * scale / h : 0;
                    result.Add((i, new Rect(x, rest.Y, w, h)));
                    x += w;
                }
                rest = new Rect(rest.X, rest.Y + h, rest.Width, Math.Max(0, rest.Height - h));
            }
        }
        foreach (var item in items.OrderByDescending(i => i.Size))
        {
            var side = Math.Min(rest.Width, rest.Height);
            var with = new List<NodeDto>(row) { item };
            if (row.Count == 0 || Worst(with, side) <= Worst(row, side)) row = with;
            else
            {
                Place(row);
                row = new List<NodeDto> { item };
            }
        }
        if (row.Count > 0) Place(row);
        return result;
    }

    private NodeDto? HitAt(Point p)
    {
        for (var k = _hits.Count - 1; k >= 0; k--)
            if (_hits[k].R.Contains(p)) return _hits[k].N;
        return null;
    }

    /// <summary>The tile to talk about: for „N smaller ones“ the folder they are in.</summary>
    private NodeDto? NodeAt(Point p)
    {
        var n = HitAt(p);
        if (n?.IsOther != true) return n;
        return _hits.Select(h => h.N).FirstOrDefault(x => !x.IsOther && x.Path == n.Path);
    }

    /// <summary>The top-level tile under the point (the one a double click opens).</summary>
    private NodeDto? TopAt(Point p)
    {
        NodeDto? best = null;
        var bestDepth = int.MaxValue;
        foreach (var (r, n, d) in _hits)
            if (r.Contains(p) && n.IsDir && !n.IsOther && d < bestDepth) { best = n; bestDepth = d; }
        return best;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var n = HitAt(e.GetPosition(this));
        if (!ReferenceEquals(n, _hover))
        {
            _hover = n;
            InvalidateVisual();
            if (n is not null)
            {
                Hovered?.Invoke(n);
                ToolTip = n.IsOther ? $"{Loc.F("Other", n.Name.Trim('(', ')'))}\n{Loc.Size(n.Size)}"
                    : $"{n.Path}\n{Loc.Size(n.Size)}{(n.IsDir ? " · " + Loc.F("Files", n.Files) : "")}\n{Loc.Date(n.Modified)}" + About(n.Path);
            }
            else ToolTip = null;
        }
    }

    /// <summary>The last line of the tip: what Windows or which program it belongs to.</summary>
    internal static string About(string path) =>
        Core.Cleanup.Advisor.Of(path) is { Kind: not "other" } a ? $"\n{MainWindow.KindName(a.Kind)} – {MainWindow.RiskName(a.Risk)}" : "";

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        HideTip();
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        if (e.ClickCount == 2)
        {
            // Double click: open the folder under the mouse (the deepest folder that is drawn).
            var n = HitAt(e.GetPosition(this));
            if (n is { IsDir: false } || n?.IsOther == true) n = TopAt(e.GetPosition(this));
            if (n is { IsDir: true, IsOther: false }) Opened?.Invoke(n);
        }
        else if (NodeAt(e.GetPosition(this)) is { } one) Selected?.Invoke(one);
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        var n = NodeAt(e.GetPosition(this));
        if (n is not null) ContextRequested?.Invoke(n, e.GetPosition(this));
        e.Handled = true;
    }
}
