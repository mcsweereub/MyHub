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
        _time = Ui.Text("", 56, weight: FontWeights.Light);
        _time.Margin = new Thickness(-2, -4, 0, -2);
        _date = Ui.Text("", 15, "SubTextBrush");

        var sp = new StackPanel();
        sp.Children.Add(_greet);
        sp.Children.Add(_time);
        sp.Children.Add(_date);

        Content = new Viewbox
        {
            Child = sp,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
    }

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
