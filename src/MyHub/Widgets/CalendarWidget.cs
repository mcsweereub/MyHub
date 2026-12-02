using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MyHub.Helpers;

namespace MyHub.Widgets;

public class CalendarWidget : WidgetBase
{
    DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    DateTime _builtFor = DateTime.Today;
    readonly DispatcherTimer _midnight = new() { Interval = TimeSpan.FromMinutes(5) };

    public override void Initialize()
    {
        Build();
        _midnight.Tick += (_, _) => { if (DateTime.Today != _builtFor) { _builtFor = DateTime.Today; Build(); } };
        _midnight.Start();
    }

    void Build()
    {
        var root = new DockPanel { Width = 280, Height = 252 };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var next = Ui.IconButton("", "Next month", () => { _month = _month.AddMonths(1); Build(); });
        var prev = Ui.IconButton("", "Previous month", () => { _month = _month.AddMonths(-1); Build(); });
        next.FontSize = prev.FontSize = 11;
        DockPanel.SetDock(next, Dock.Right);
        DockPanel.SetDock(prev, Dock.Right);
        header.Children.Add(next);
        header.Children.Add(prev);
        var title = Ui.Text(_month.ToString("MMMM yyyy"), 16, weight: FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Cursor = Cursors.Hand;
        title.ToolTip = "Back to today";
        title.MouseLeftButtonUp += (_, _) => { _month = new(DateTime.Today.Year, DateTime.Today.Month, 1); Build(); };
        header.Children.Add(title);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var grid = new UniformGrid { Columns = 7, Rows = 7 };
        var culture = CultureInfo.CurrentCulture;
        var first = culture.DateTimeFormat.FirstDayOfWeek;
        for (int i = 0; i < 7; i++)
        {
            var dow = (DayOfWeek)(((int)first + i) % 7);
            var t = Ui.Text(culture.DateTimeFormat.GetShortestDayName(dow), 11.5, "SubTextBrush", FontWeights.SemiBold);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(t);
        }

        int offset = ((int)_month.DayOfWeek - (int)first + 7) % 7;
        var start = _month.AddDays(-offset);
        for (int i = 0; i < 42; i++)
        {
            var day = start.AddDays(i);
            bool inMonth = day.Month == _month.Month;
            bool today = day == DateTime.Today;
            var cell = new Border { Width = 30, Height = 28, CornerRadius = new CornerRadius(14) };
            var t = Ui.Text(day.Day.ToString(), 13, today ? "OnAccentBrush" : inMonth ? "TextBrush" : "SubTextBrush",
                            today ? FontWeights.SemiBold : FontWeights.Normal);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            if (!inMonth) t.Opacity = 0.5;
            if (today) cell.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
            cell.Child = t;
            grid.Children.Add(cell);
        }
        root.Children.Add(grid);

        Content = new Viewbox { Child = root, Stretch = Stretch.Uniform };
    }

    public override void Dispose() => _midnight.Stop();
}
