using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MyHub.Helpers;
using MyHub.Services;

namespace MyHub.Widgets;

public class SearchWidget : WidgetBase
{
    static readonly (string Key, string Name, string Url)[] Engines =
    {
        ("google", "Google", "https://www.google.com/search?q="),
        ("bing", "Bing", "https://www.bing.com/search?q="),
        ("ddg", "DuckDuckGo", "https://duckduckgo.com/?q="),
        ("youtube", "YouTube", "https://www.youtube.com/results?search_query="),
    };

    TextBox _box = null!;

    (string Key, string Name, string Url) Engine =>
        Engines.FirstOrDefault(e => e.Key == Get("engine", "google")) is { Key: not null } e ? e : Engines[0];

    public override void Initialize()
    {
        _box = new TextBox { FontSize = 15, Padding = new Thickness(36, 10, 10, 10) };
        UpdatePlaceholder();
        _box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(_box.Text)) return;
            Launcher.OpenWebPage(Engine.Url + Uri.EscapeDataString(_box.Text.Trim()));
            _box.Text = "";
        };

        var icon = Ui.Glyph("", 14, "SubTextBrush");
        icon.Margin = new Thickness(13, 0, 0, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.IsHitTestVisible = false;

        var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(_box);
        g.Children.Add(icon);
        Content = g;
    }

    void UpdatePlaceholder() => _box.Tag = $"Search {Engine.Name}…";

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        foreach (var e in Engines)
        {
            var key = e.Key;
            yield return Ui.Item($"Use {e.Name}", () => { Set("engine", key); UpdatePlaceholder(); }, Engine.Key == key);
        }
    }
}
