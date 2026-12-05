using System.Windows;
using System.Windows.Controls;
using MyHub.Services;

namespace MyHub.Helpers;

/// <summary>Themed replacements for MessageBox and input prompts.</summary>
public static class HubDialog
{
    public static string? Prompt(Window? owner, string title, string message, string initial = "", string placeholder = "")
    {
        var box = new TextBox { Text = initial, Tag = placeholder, Margin = new Thickness(0, 14, 0, 0) };
        string? result = null;
        var w = Build(owner, title, message, box, "OK", true, win => { result = box.Text; win.DialogResult = true; });
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true ? result : null;
    }

    /// <summary>A dialog around your own controls. <paramref name="validate"/> returns an error to show, or null to accept.</summary>
    public static bool Form(Window? owner, string title, string message, UIElement content, string okText, Func<string?>? validate = null)
    {
        var error = Ui.Text("", 12.5, "AccentBrush");
        error.TextWrapping = TextWrapping.Wrap;
        error.Margin = new Thickness(0, 10, 0, 0);
        error.Visibility = Visibility.Collapsed;
        var panel = new StackPanel();
        panel.Children.Add(content);
        panel.Children.Add(error);
        var w = Build(owner, title, message, panel, okText, true, win =>
        {
            if (validate?.Invoke() is { } problem) { error.Text = problem; error.Visibility = Visibility.Visible; return; }
            win.DialogResult = true;
        });
        w.Width = 480;
        return w.ShowDialog() == true;
    }

    public static bool Confirm(Window? owner, string title, string message, string okText = "OK")
    {
        var w = Build(owner, title, message, null, okText, true, win => win.DialogResult = true);
        return w.ShowDialog() == true;
    }

    public static void Alert(Window? owner, string title, string message)
    {
        var w = Build(owner, title, message, null, "OK", false, win => win.DialogResult = true);
        w.ShowDialog();
    }

    static Window Build(Window? owner, string title, string message, UIElement? extra, string okText,
                        bool showCancel, Action<Window> onOk)
    {
        owner ??= Application.Current.MainWindow;
        var w = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = owner is { IsLoaded: true } ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };
        if (owner is { IsLoaded: true } && owner != w) w.Owner = owner;
        w.SetResourceReference(FrameworkElement.StyleProperty, "HubWindow");
        ThemeService.Attach(w);

        var root = new StackPanel { Margin = new Thickness(26, 22, 26, 22) };
        root.Children.Add(Ui.Text(title, 18, weight: FontWeights.SemiBold));
        if (!string.IsNullOrWhiteSpace(message))
        {
            var msg = Ui.Text(message, 13.5, "SubTextBrush");
            msg.TextWrapping = TextWrapping.Wrap;
            msg.TextTrimming = TextTrimming.None;
            msg.Margin = new Thickness(0, 8, 0, 0);
            root.Children.Add(msg);
        }
        if (extra != null) root.Children.Add(extra);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        if (showCancel)
        {
            var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 };
            buttons.Children.Add(cancel);
        }
        var ok = new Button { Content = okText, IsDefault = true, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        ok.SetResourceReference(FrameworkElement.StyleProperty, "AccentButton");
        ok.Click += (_, _) => onOk(w);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        w.Content = root;
        return w;
    }
}
