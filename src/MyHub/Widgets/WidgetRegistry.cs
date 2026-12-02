namespace MyHub.Widgets;

public record WidgetInfo(string Type, string Title, string Glyph, string Description, string DefaultSize, Func<WidgetBase> Create);

/// <summary>Every widget available in "Add widget". Add new mini-apps here.</summary>
public static class WidgetRegistry
{
    public static readonly IReadOnlyList<WidgetInfo> All = new[]
    {
        new WidgetInfo("clock", "Clock", "", "Time, date and a greeting.", "Wide", () => new ClockWidget()),
        new WidgetInfo("quicklaunch", "Quick Launch", "", "Your pinned, recent or most-used apps.", "Wide", () => new QuickLaunchWidget()),
        new WidgetInfo("search", "Web Search", "", "Search the web straight from the dashboard.", "Wide", () => new SearchWidget()),
        new WidgetInfo("calendar", "Calendar", "", "This month at a glance.", "Large", () => new CalendarWidget()),
        new WidgetInfo("weather", "Weather", "", "Current conditions and forecast.", "Small", () => new WeatherWidget()),
        new WidgetInfo("currency", "Exchange Rates", "\uE8C7", "Currency pairs like NZD → GBP with a trend line and converter.", "Wide", () => new CurrencyWidget()),
        new WidgetInfo("speedtest", "Speed Test", "\uEC05", "Internet download, upload and latency, with history.", "Wide", () => new SpeedTestWidget()),
        new WidgetInfo("system", "System Monitor", "", "CPU, memory and disk usage.", "Small", () => new SystemWidget()),
        new WidgetInfo("notes", "Notes", "", "A scratchpad that saves as you type.", "Tall", () => new NotesWidget()),
        new WidgetInfo("todo", "To-Do", "", "A simple checklist.", "Tall", () => new TodoWidget()),
        new WidgetInfo("countdown", "Countdown", "", "Days until an event.", "Small", () => new CountdownWidget()),
    };

    public static WidgetInfo? Find(string type) => All.FirstOrDefault(w => w.Type == type);
}
