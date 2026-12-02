using System.Windows;
using System.Windows.Controls;
using MyHub.Helpers;
using MyHub.Models;
using MyHub.Services;

namespace MyHub.Widgets;

public class QuickLaunchWidget : WidgetBase
{
    readonly WrapPanel _panel = new();

    string Source => Get("source", "favourites");

    public override void Initialize()
    {
        Content = new ScrollViewer
        {
            Content = _panel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(-6, 0, -6, -6),
        };
        ConfigService.AppsChanged += Render;
        Render();
    }

    IEnumerable<AppEntry> Apps()
    {
        var apps = ConfigService.Current.Apps;
        return Source switch
        {
            "recent" => apps.Where(a => a.LastLaunched != null).OrderByDescending(a => a.LastLaunched).Take(12),
            "most" => apps.Where(a => a.LaunchCount > 0).OrderByDescending(a => a.LaunchCount).Take(12),
            _ => apps.Where(a => a.Favourite).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase),
        };
    }

    void Render()
    {
        _panel.Children.Clear();
        var apps = Apps().ToList();
        if (apps.Count == 0)
        {
            var hint = Ui.Text(Source == "favourites"
                ? "Right-click an app on the Apps page and choose \"Pin to Quick Launch\"."
                : "Launch some apps and they'll show up here.", 13, "SubTextBrush");
            hint.TextWrapping = TextWrapping.Wrap;
            hint.TextTrimming = TextTrimming.None;
            hint.Margin = new Thickness(6, 4, 6, 0);
            _panel.Children.Add(hint);
            return;
        }

        foreach (var app in apps)
        {
            var sp = new StackPanel();
            var icon = Ui.AppIcon(app, 34);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            sp.Children.Add(icon);
            var name = Ui.Text(app.Name, 11.5);
            name.TextAlignment = TextAlignment.Center;
            name.MaxWidth = 68;
            name.Margin = new Thickness(0, 6, 0, 0);
            sp.Children.Add(name);

            var b = new Button { Content = sp, Width = 78, Height = 80, Margin = new Thickness(2), ToolTip = app.Name };
            b.Styled("TileButton");
            var a = app;
            b.Click += (_, _) => Launcher.Launch(a);
            _panel.Children.Add(b);
        }
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        void Use(string s) { Set("source", s); Render(); }
        yield return Ui.Item("Show pinned apps", () => Use("favourites"), Source == "favourites");
        yield return Ui.Item("Show recent apps", () => Use("recent"), Source == "recent");
        yield return Ui.Item("Show most used apps", () => Use("most"), Source == "most");
    }

    public override void Dispose() => ConfigService.AppsChanged -= Render;
}
