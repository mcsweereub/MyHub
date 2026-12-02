using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MyHub.Helpers;
using MyHub.Models;
using MyHub.Services;
using MyHub.Widgets;

namespace MyHub.Controls;

/// <summary>The card frame around a widget: header, options menu, resizing and drag-to-reorder.</summary>
public class WidgetHost : Border
{
    public WidgetConfig Config { get; }
    public WidgetInfo Info { get; }
    public WidgetBase Widget { get; }

    public event Action<WidgetHost, WidgetHost>? ReorderRequested;
    public event Action<WidgetHost>? RemoveRequested;

    readonly Button _menuBtn;
    readonly TextBlock? _title;
    Point? _dragStart;
    bool _menuOpen;

    public WidgetHost(WidgetConfig config, WidgetInfo info, WidgetBase widget)
    {
        Config = config;
        Info = info;
        Widget = widget;

        SetResourceReference(BackgroundProperty, "SurfaceBrush");
        SetResourceReference(BorderBrushProperty, "LineBrush");
        SetResourceReference(CornerRadiusProperty, "Radius");
        BorderThickness = new Thickness(1);
        AllowDrop = true;

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());

        var header = new DockPanel
        {
            Background = Brushes.Transparent,
            Margin = new Thickness(16, 8, 6, 0),
            Height = 30,
            Cursor = Cursors.SizeAll,
            ToolTip = "Drag to move",
        };
        ToolTipService.SetInitialShowDelay(header, 1200);

        _menuBtn = Ui.IconButton("", "Widget options", ShowMenu);
        _menuBtn.Width = _menuBtn.Height = 28;
        _menuBtn.FontSize = 12;
        _menuBtn.Opacity = 0;
        _menuBtn.Cursor = Cursors.Hand;
        DockPanel.SetDock(_menuBtn, Dock.Right);
        header.Children.Add(_menuBtn);

        if (widget.ShowTitle)
        {
            var icon = Ui.Glyph(info.Glyph, 12, "AccentBrush");
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = new Thickness(0, 0, 8, 0);
            header.Children.Add(icon);
            _title = Ui.Text(TitleText, 12.5, "SubTextBrush", FontWeights.SemiBold);
            _title.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(_title);
        }
        else header.Children.Add(new Border());

        grid.Children.Add(header);
        var content = new Border { Padding = new Thickness(16, 2, 16, 16), Child = widget };
        Grid.SetRow(content, 1);
        grid.Children.Add(content);
        Child = grid;

        MouseEnter += (_, _) => _menuBtn.Opacity = 1;
        MouseLeave += (_, _) => { if (!_menuOpen) _menuBtn.Opacity = 0; };

        header.MouseLeftButtonDown += (_, e) => _dragStart = e.GetPosition(this);
        header.MouseLeftButtonUp += (_, _) => _dragStart = null;
        header.MouseMove += Header_MouseMove;
        header.MouseRightButtonUp += (_, e) => { ShowMenu(); e.Handled = true; };

        DragOver += OnDragOver;
        DragLeave += (_, _) => SetResourceReference(BorderBrushProperty, "LineBrush");
        Drop += OnDrop;

        ApplySpan();
    }

    string TitleText => Config.Settings.TryGetValue("_title", out var t) && !string.IsNullOrWhiteSpace(t) ? t : Info.Title;

    void ApplySpan()
    {
        var s = WidgetSize.Of(Config.Size);
        GridPackPanel.SetColSpan(this, s.Cols);
        GridPackPanel.SetRowSpan(this, s.Rows);
    }

    void Header_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not Point p || e.LeftButton != MouseButtonState.Pressed) return;
        var d = e.GetPosition(this) - p;
        if (Math.Abs(d.X) < 6 && Math.Abs(d.Y) < 6) return;
        _dragStart = null;
        Opacity = 0.5;
        try { DragDrop.DoDragDrop(this, new DataObject(typeof(WidgetHost), this), DragDropEffects.Move); }
        finally { Opacity = 1; }
    }

    void OnDragOver(object sender, DragEventArgs e)
    {
        var src = e.Data.GetData(typeof(WidgetHost)) as WidgetHost;
        if (src == null || src == this) { e.Effects = DragDropEffects.None; e.Handled = true; return; }
        e.Effects = DragDropEffects.Move;
        SetResourceReference(BorderBrushProperty, "AccentBrush");
        e.Handled = true;
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        SetResourceReference(BorderBrushProperty, "LineBrush");
        if (e.Data.GetData(typeof(WidgetHost)) is WidgetHost src && src != this)
            ReorderRequested?.Invoke(src, this);
        e.Handled = true;
    }

    void ShowMenu()
    {
        var cm = new ContextMenu { PlacementTarget = _menuBtn, Placement = PlacementMode.Bottom };
        foreach (var item in Widget.GetMenuItems()) cm.Items.Add(item);
        if (cm.Items.Count > 0) cm.Items.Add(new Separator());

        if (Widget.ShowTitle)
            cm.Items.Add(Ui.Item("Rename…", Rename));
        foreach (var s in WidgetSize.All)
        {
            var size = s;
            cm.Items.Add(Ui.Item(size.Label, () =>
            {
                Config.Size = size.Key;
                ApplySpan();
                Widget.OnSizeChanged();
                ConfigService.Save();
            }, Config.Size == size.Key));
        }
        cm.Items.Add(new Separator());
        cm.Items.Add(Ui.Item("Remove widget", () => RemoveRequested?.Invoke(this)));

        _menuOpen = true;
        cm.Closed += (_, _) => { _menuOpen = false; if (!IsMouseOver) _menuBtn.Opacity = 0; };
        cm.IsOpen = true;
    }

    void Rename()
    {
        var name = HubDialog.Prompt(Ui.OwnerOf(this), "Rename widget", "Leave empty to use the default name.", TitleText);
        if (name == null) return;
        Config.Settings["_title"] = name.Trim();
        if (_title != null) _title.Text = TitleText;
        ConfigService.Save();
    }
}
