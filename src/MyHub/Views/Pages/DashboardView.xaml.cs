using System.Windows;
using System.Windows.Controls;
using MyHub.Controls;
using MyHub.Helpers;
using MyHub.Models;
using MyHub.Services;
using MyHub.Views.Dialogs;
using MyHub.Widgets;

namespace MyHub.Views.Pages;

public partial class DashboardView : UserControl
{
    public DashboardView()
    {
        InitializeComponent();
        // Fit the layout to the visible height too, so wide, short windows don't blow widgets up.
        Scroller.SizeChanged += (_, _) =>
        {
            Board.FitHeight = Math.Max(0, Scroller.ActualHeight - Board.Margin.Bottom);
            ApplySideSpace();
        };
        Build();
    }

    /// <summary>Extra empty space either side of the widgets, as a share of the page width (Settings → General).</summary>
    public void ApplySideSpace()
    {
        double side = Math.Max(0, Scroller.ActualWidth - 34) * ConfigService.Current.DashboardSideSpace;
        Board.Margin = new Thickness(side, 0, side, 34);
    }

    IEnumerable<WidgetHost> Hosts => Board.Children.OfType<WidgetHost>();

    public void Build()
    {
        DisposeWidgets();
        Board.Children.Clear();
        ApplyColumns();
        foreach (var cfg in ConfigService.Current.Widgets.ToList()) AddHost(cfg);
        UpdateEmpty();
    }

    public void ApplyColumns()
    {
        Board.Columns = ConfigService.Current.DashboardColumns;
        ApplySideSpace();
        Board.MaxScale = ConfigService.Current.DashboardMaxScale;
    }

    public void DisposeWidgets()
    {
        foreach (var h in Hosts) h.Widget.Dispose();
    }

    WidgetHost? AddHost(WidgetConfig cfg)
    {
        var info = WidgetRegistry.Find(cfg.Type);
        if (info == null) return null;

        var widget = info.Create();
        widget.Config = cfg;
        try { widget.Initialize(); }
        catch (Exception ex) { widget.Content = Ui.Text("This widget failed to load: " + ex.Message, 12, "SubTextBrush"); }

        var host = new WidgetHost(cfg, info, widget);
        host.ReorderRequested += Reorder;
        host.RemoveRequested += Remove;
        Board.Children.Add(host);
        return host;
    }

    void UpdateEmpty() =>
        EmptyState.Visibility = Board.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    void AddWidget_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new AddWidgetDialog { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true || dlg.Picked == null) return;

        var cfg = new WidgetConfig { Type = dlg.Picked.Type, Size = dlg.Picked.DefaultSize };
        ConfigService.Current.Widgets.Add(cfg);
        ConfigService.Save();
        AddHost(cfg);
        UpdateEmpty();
        Dispatcher.BeginInvoke(Scroller.ScrollToEnd, System.Windows.Threading.DispatcherPriority.Background);
    }

    void Reorder(WidgetHost src, WidgetHost target)
    {
        var list = ConfigService.Current.Widgets;
        int from = list.IndexOf(src.Config), to = list.IndexOf(target.Config);
        if (from < 0 || to < 0) return;
        bool after = from < to;

        list.RemoveAt(from);
        list.Insert(list.IndexOf(target.Config) + (after ? 1 : 0), src.Config);

        Board.Children.Remove(src);
        Board.Children.Insert(Board.Children.IndexOf(target) + (after ? 1 : 0), src);
        ConfigService.Save();
    }

    void Remove(WidgetHost host)
    {
        if (!HubDialog.Confirm(Window.GetWindow(this), $"Remove {host.Info.Title}?",
                "The widget and anything saved in it will be removed from your dashboard.", "Remove"))
            return;
        host.Widget.Dispose();
        host.Widget.DeleteCache();
        Board.Children.Remove(host);
        ConfigService.Current.Widgets.Remove(host.Config);
        ConfigService.Save();
        UpdateEmpty();
    }
}
