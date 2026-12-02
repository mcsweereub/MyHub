using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MyHub.Helpers;

namespace MyHub.Widgets;

public class TodoWidget : WidgetBase
{
    public class TodoItem
    {
        public string Text { get; set; } = "";
        public bool Done { get; set; }
    }

    List<TodoItem> _items = new();
    readonly StackPanel _list = new();
    TextBox _input = null!;

    public override void Initialize()
    {
        try { _items = JsonSerializer.Deserialize<List<TodoItem>>(Get("items", "[]")) ?? new(); }
        catch { _items = new(); }

        _input = new TextBox { Tag = "Add a task and press Enter", Margin = new Thickness(0, 8, 0, 0) };
        _input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(_input.Text)) return;
            _items.Add(new TodoItem { Text = _input.Text.Trim() });
            _input.Text = "";
            Persist();
            Render();
        };

        var dock = new DockPanel();
        DockPanel.SetDock(_input, Dock.Bottom);
        dock.Children.Add(_input);
        dock.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = dock;
        Render();
    }

    void Persist() => Set("items", JsonSerializer.Serialize(_items));

    void Render()
    {
        _list.Children.Clear();
        if (_items.Count == 0)
        {
            var empty = Ui.Text("Nothing to do. Nice!", 13, "SubTextBrush");
            empty.Margin = new Thickness(0, 4, 0, 0);
            _list.Children.Add(empty);
        }

        foreach (var item in _items.OrderBy(i => i.Done).ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3), Background = System.Windows.Media.Brushes.Transparent };
            var del = Ui.IconButton("", "Delete", () => { _items.Remove(item); Persist(); Render(); });
            del.Width = del.Height = 24;
            del.FontSize = 10;
            del.Opacity = 0;
            DockPanel.SetDock(del, Dock.Right);
            row.Children.Add(del);
            row.MouseEnter += (_, _) => del.Opacity = 1;
            row.MouseLeave += (_, _) => del.Opacity = 0;

            var text = Ui.Text(item.Text, 13.5, item.Done ? "SubTextBrush" : "TextBrush");
            text.TextWrapping = TextWrapping.Wrap;
            text.TextTrimming = TextTrimming.None;
            if (item.Done) text.TextDecorations = TextDecorations.Strikethrough;

            var cb = new CheckBox { IsChecked = item.Done, Content = text, VerticalContentAlignment = VerticalAlignment.Center };
            cb.Styled("TickBox");
            cb.Click += (_, _) => { item.Done = cb.IsChecked == true; Persist(); Render(); };
            row.Children.Add(cb);
            _list.Children.Add(row);
        }
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("Clear completed", () => { _items.RemoveAll(i => i.Done); Persist(); Render(); });
    }
}
