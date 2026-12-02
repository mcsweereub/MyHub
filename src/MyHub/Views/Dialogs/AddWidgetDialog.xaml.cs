using System.Windows;
using System.Windows.Controls;
using MyHub.Services;
using MyHub.Widgets;

namespace MyHub.Views.Dialogs;

public partial class AddWidgetDialog : Window
{
    public WidgetInfo? Picked { get; private set; }

    public AddWidgetDialog()
    {
        InitializeComponent();
        ThemeService.Attach(this);
        List.ItemsSource = WidgetRegistry.All;
    }

    void Pick_Click(object sender, RoutedEventArgs e)
    {
        Picked = (sender as Button)?.Tag as WidgetInfo;
        DialogResult = Picked != null;
    }
}
