using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MyHub.Helpers;

namespace MyHub.Widgets;

public class CountdownWidget : WidgetBase
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(10) };

    string EventTitle => Get("title", "New Year");

    DateTime Target =>
        DateTime.TryParse(Get("date"), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d)
            ? d.Date
            : new DateTime(DateTime.Today.Year + 1, 1, 1);

    public override void Initialize()
    {
        _timer.Tick += (_, _) => Render();
        _timer.Start();
        Render();
    }

    void Render()
    {
        int days = (Target - DateTime.Today).Days;
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
        var number = Ui.Text(days == 0 ? "Today" : Math.Abs(days).ToString("N0"), 52, "AccentBrush", FontWeights.SemiBold);
        number.Margin = new Thickness(-2, -6, 0, -4);
        sp.Children.Add(number);
        string label = days switch
        {
            0 => EventTitle,
            1 => $"day until {EventTitle}",
            > 1 => $"days until {EventTitle}",
            -1 => $"day since {EventTitle}",
            _ => $"days since {EventTitle}",
        };
        sp.Children.Add(Ui.Text(label, 14));
        sp.Children.Add(Ui.Text(Target.ToString("ddd d MMM yyyy"), 12, "SubTextBrush"));

        Content = new Viewbox
        {
            Child = sp,
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    void Edit()
    {
        var title = HubDialog.Prompt(Owner, "Countdown", "What are you counting down to?", EventTitle, "e.g. Holiday");
        if (title == null) return;
        var dateText = HubDialog.Prompt(Owner, "Countdown", "When is it? (e.g. 25/12/2026 or 2026-12-25)",
            Target.ToString("d"), "Date");
        if (dateText == null) return;
        if (!DateTime.TryParse(dateText, out var date))
        {
            HubDialog.Alert(Owner, "Countdown", "Sorry, I couldn't read that date.");
            return;
        }
        Config.Settings["title"] = string.IsNullOrWhiteSpace(title) ? "Event" : title.Trim();
        Set("date", date.ToString("yyyy-MM-dd"));
        Render();
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("Set event…", Edit);
    }

    public override void Dispose() => _timer.Stop();
}
