using System.Windows;
using System.Windows.Controls;

namespace MyHub.Controls;

/// <summary>
/// Stacks children as equal-height rows that share all the available height (up to MaxRowHeight each).
/// Shows only as many rows as fit at MinRowHeight; the rest are clipped and counted in HiddenCount.
/// </summary>
public class FillRowsPanel : Panel
{
    public double MinRowHeight { get; set; } = 44;
    public double MaxRowHeight { get; set; } = 140;
    public int HiddenCount { get; private set; }
    public event Action<int>? HiddenCountChanged;

    int _fit;
    double _rowH;

    public FillRowsPanel() { ClipToBounds = true; }

    protected override Size MeasureOverride(Size available)
    {
        int n = InternalChildren.Count;
        if (n == 0) { _fit = 0; return new Size(0, 0); }
        double w = double.IsInfinity(available.Width) ? 300 : available.Width;
        double h = double.IsInfinity(available.Height) ? n * MinRowHeight : available.Height;

        _fit = Math.Clamp((int)Math.Floor(h / MinRowHeight), 1, n);
        _rowH = Math.Min(MaxRowHeight, h / _fit);
        for (int i = 0; i < n; i++)
            InternalChildren[i].Measure(i < _fit ? new Size(w, _rowH) : new Size(0, 0));

        int hidden = n - _fit;
        if (hidden != HiddenCount)
        {
            HiddenCount = hidden;
            // Raised after layout so handlers can change other elements safely.
            Dispatcher.BeginInvoke(() => HiddenCountChanged?.Invoke(hidden));
        }
        return new Size(w, _rowH * _fit);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double rowH = _fit == 0 ? 0 : Math.Min(MaxRowHeight, finalSize.Height / _fit);
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            // Rows that don't fit are placed below the panel, where ClipToBounds hides them.
            double y = i < _fit ? i * rowH : finalSize.Height + 10;
            InternalChildren[i].Arrange(new Rect(0, y, finalSize.Width, rowH));
        }
        return finalSize;
    }
}
