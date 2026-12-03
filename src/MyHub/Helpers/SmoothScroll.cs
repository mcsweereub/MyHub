using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace MyHub.Helpers;

/// <summary>
/// Wheel and touchpad scrolling that moves in proportion to the gesture, and glides there.
/// Out of the box WPF scrolls a fixed 48px for every wheel event, however small the event is, so a precision
/// touchpad (which sends many small events) flings the page. A mouse notch still moves about the same as before.
/// Applies to every pixel-scrolling ScrollViewer in the app; the innermost one under the pointer that can still
/// move in that direction takes the scroll, so lists inside widgets keep working on the dashboard.
/// </summary>
public static class SmoothScroll
{
    sealed class State { public double Target, LastSet; public bool Running; public TimeSpan Last; }

    static readonly ConditionalWeakTable<ScrollViewer, State> States = new();

    public static void Register() =>
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.PreviewMouseWheelEvent, new MouseWheelEventHandler(OnWheel));

    static bool Handles(ScrollViewer sv) =>
        !sv.CanContentScroll && sv.TemplatedParent is not TextBoxBase && sv.ScrollableHeight > 0;

    static bool CanMove(ScrollViewer sv, int delta) =>
        delta > 0 ? sv.VerticalOffset > 0.5 : sv.VerticalOffset < sv.ScrollableHeight - 0.5;

    static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ScrollViewer sv || e.Delta == 0) return;

        // Innermost scroller (between the pointer and this one) that can move this way gets the scroll.
        for (var d = e.OriginalSource as DependencyObject; d != null && d != sv; d = Parent(d))
            if (d is ScrollViewer inner && inner.ScrollableHeight > 0 && CanMove(inner, e.Delta))
                return; // it tunnels on to that one
        if (!Handles(sv) || !CanMove(sv, e.Delta)) return;

        e.Handled = true;
        int lines = SystemParameters.WheelScrollLines > 0 ? SystemParameters.WheelScrollLines : 3;
        double px = e.Delta / 120.0 * lines * 16;

        var st = States.GetOrCreateValue(sv);
        // Start from where it is now, unless a glide is under way (then keep adding to it).
        if (!st.Running || Math.Abs(sv.VerticalOffset - st.LastSet) > 1) st.Target = sv.VerticalOffset;
        st.Target = Math.Clamp(st.Target - px, 0, sv.ScrollableHeight);

        if (!SystemParameters.ClientAreaAnimation) { sv.ScrollToVerticalOffset(st.Target); return; }
        if (st.Running) return;
        st.Running = true;
        st.Last = TimeSpan.Zero;
        st.LastSet = sv.VerticalOffset;

        void Frame(object? s, EventArgs a)
        {
            var now = ((RenderingEventArgs)a).RenderingTime;
            double dt = st.Last == TimeSpan.Zero ? 1 / 60.0 : Math.Clamp((now - st.Last).TotalSeconds, 0, 0.05);
            if (dt == 0) return; // same frame reported twice
            st.Last = now;
            // Someone dragged the scrollbar or the page jumped: stop gliding.
            bool interrupted = Math.Abs(sv.VerticalOffset - st.LastSet) > 1 || !sv.IsVisible;
            double gap = st.Target - sv.VerticalOffset;
            if (interrupted || Math.Abs(gap) < 0.5)
            {
                if (!interrupted) sv.ScrollToVerticalOffset(st.Target);
                st.Running = false;
                CompositionTarget.Rendering -= Frame;
                return;
            }
            st.LastSet = sv.VerticalOffset + gap * (1 - Math.Exp(-dt * 18));
            sv.ScrollToVerticalOffset(st.LastSet);
        }
        CompositionTarget.Rendering += Frame;
    }

    static DependencyObject? Parent(DependencyObject d) =>
        d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
}
