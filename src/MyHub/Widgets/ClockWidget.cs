using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MyHub.Helpers;
using MyHub.Services;

namespace MyHub.Widgets;

public class ClockWidget : WidgetBase
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    TextBlock _greet = null!, _time = null!, _date = null!;

    public override bool ShowTitle => false;

    public override void Initialize()
    {
        _greet = Ui.Text("", 15, "SubTextBrush");
        _time = Ui.Text("", 54, weight: FontWeights.Light);
        _date = Ui.Text("", 15, "SubTextBrush");
        // Trim the big font's built-in leading so the visible gaps above and below the digits match.
        _time.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        _time.LineHeight = 54 * 0.92;
        _time.Margin = new Thickness(-3, 0, 0, 0);

        // Equal flexible gaps above, between and below the three lines: even spacing at any card height.
        var g = new Grid();
        UIElement[] items = { _greet, Fit(_time), _date };
        for (int i = 0; i < items.Length; i++)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(i == 0 ? 0.6 : 1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(items[i], i * 2 + 1);
            g.Children.Add(items[i]);
        }
        g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.6, GridUnitType.Star) });
        Content = g;
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
    }

    /// <summary>The time shrinks to the card's width (narrow sizes) but never grows past its design size.</summary>
    static Viewbox Fit(UIElement e) => new()
    {
        Child = e,
        Stretch = Stretch.Uniform,
        StretchDirection = StretchDirection.DownOnly,
        HorizontalAlignment = HorizontalAlignment.Left,
    };

    void Tick()
    {
        var now = DateTime.Now;
        bool h24 = GetBool("h24"), sec = GetBool("seconds");
        _time.Text = now.ToString(h24 ? (sec ? "HH:mm:ss" : "HH:mm") : (sec ? "h:mm:ss tt" : "h:mm tt"));
        _date.Text = now.ToString("dddd, d MMMM yyyy");
        var name = ConfigService.Current.DisplayName;
        _greet.Text = string.IsNullOrWhiteSpace(name) ? Ui.Greeting(now) : $"{Ui.Greeting(now)}, {name}";
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("24-hour time", () => { SetBool("h24", !GetBool("h24")); Tick(); }, GetBool("h24"));
        yield return Ui.Item("Show seconds", () => { SetBool("seconds", !GetBool("seconds")); Tick(); }, GetBool("seconds"));
    }

    public override void Dispose() => _timer.Stop();
}
