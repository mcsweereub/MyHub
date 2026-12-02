using System.Windows;
using System.Windows.Controls;

namespace MyHub.Controls;

/// <summary>
/// Lays children out on a square grid, each spanning ColSpan x RowSpan cells, packing them into
/// the first free slot (like a phone home screen). Cell size stretches to fill the available width.
/// </summary>
public class GridPackPanel : Panel
{
    public static readonly DependencyProperty ColSpanProperty = DependencyProperty.RegisterAttached(
        "ColSpan", typeof(int), typeof(GridPackPanel),
        new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static readonly DependencyProperty RowSpanProperty = DependencyProperty.RegisterAttached(
        "RowSpan", typeof(int), typeof(GridPackPanel),
        new FrameworkPropertyMetadata(1, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static int GetColSpan(UIElement e) => (int)e.GetValue(ColSpanProperty);
    public static void SetColSpan(UIElement e, int v) => e.SetValue(ColSpanProperty, v);
    public static int GetRowSpan(UIElement e) => (int)e.GetValue(RowSpanProperty);
    public static void SetRowSpan(UIElement e, int v) => e.SetValue(RowSpanProperty, v);

    public double MinUnit { get; set; } = 170;
    public double Gap { get; set; } = 14;

    readonly List<Rect> _rects = new();

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? (MinUnit + Gap) * 5 - Gap : available.Width;
        int cols = Math.Max(1, (int)Math.Floor((width + Gap) / (MinUnit + Gap)));
        double unit = Math.Max(60, (width - (cols - 1) * Gap) / cols);

        var occupied = new List<bool[]>();
        _rects.Clear();
        int rows = 0;

        foreach (UIElement child in InternalChildren)
        {
            int cs = Math.Clamp(GetColSpan(child), 1, cols);
            int rs = Math.Max(1, GetRowSpan(child));
            var (r, c) = FindSlot(occupied, cols, cs, rs);

            for (int y = r; y < r + rs; y++)
            {
                while (occupied.Count <= y) occupied.Add(new bool[cols]);
                for (int x = c; x < c + cs; x++) occupied[y][x] = true;
            }

            var rect = new Rect(c * (unit + Gap), r * (unit + Gap),
                                cs * unit + (cs - 1) * Gap, rs * unit + (rs - 1) * Gap);
            child.Measure(rect.Size);
            _rects.Add(rect);
            rows = Math.Max(rows, r + rs);
        }

        double height = rows == 0 ? 0 : rows * (unit + Gap) - Gap;
        return new Size(Math.Min(width, cols * (unit + Gap) - Gap), height);
    }

    static (int Row, int Col) FindSlot(List<bool[]> occ, int cols, int cs, int rs)
    {
        for (int r = 0; ; r++)
            for (int c = 0; c + cs <= cols; c++)
                if (Fits(occ, r, c, cs, rs)) return (r, c);
    }

    static bool Fits(List<bool[]> occ, int r, int c, int cs, int rs)
    {
        for (int y = r; y < r + rs; y++)
        {
            if (y >= occ.Count) continue;
            for (int x = c; x < c + cs; x++)
                if (occ[y][x]) return false;
        }
        return true;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (int i = 0; i < InternalChildren.Count && i < _rects.Count; i++)
            InternalChildren[i].Arrange(_rects[i]);
        return finalSize;
    }
}
