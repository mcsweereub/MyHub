using System.Windows;
using System.Windows.Controls;
using MyHub.Helpers;

namespace MyHub.Widgets;

public class NotesWidget : WidgetBase
{
    TextBox _box = null!;

    public override void Initialize()
    {
        _box = new TextBox
        {
            Text = Get("text"),
            Tag = "Jot something down…",
            AcceptsReturn = true,
            AcceptsTab = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontSize = 14,
        };
        _box.Styled("BareTextBox");
        _box.TextChanged += (_, _) => Set("text", _box.Text, soon: true);
        Content = _box;
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("Clear note", () =>
        {
            if (HubDialog.Confirm(Owner, "Clear note?", "This can't be undone.", "Clear"))
                _box.Text = "";
        });
    }
}
