using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MyHub.Models;
using MyHub.Services;

namespace MyHub.Helpers;

/// <summary>Small factory helpers for building themed UI in code.</summary>
public static class Ui
{
    public static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly FontFamily SymbolFont = new("Segoe UI Symbol, Segoe UI Emoji");

    public static TextBlock Text(string text, double size = 14, string brush = "TextBrush", FontWeight? weight = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        if (weight is { } w) t.FontWeight = w;
        return t;
    }

    public static TextBlock Glyph(string glyph, double size = 14, string brush = "TextBrush")
    {
        var t = Text(glyph, size, brush);
        t.FontFamily = IconFont;
        t.TextTrimming = TextTrimming.None;
        return t;
    }

    public static MenuItem Item(string header, Action onClick, bool? isChecked = null)
    {
        var m = new MenuItem { Header = header };
        if (isChecked.HasValue) m.IsChecked = isChecked.Value;
        m.Click += (_, _) => onClick();
        return m;
    }

    public static Button IconButton(string glyph, string tooltip, Action onClick)
    {
        var b = new Button { Content = glyph, ToolTip = tooltip };
        b.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
        b.Click += (_, _) => onClick();
        return b;
    }

    public static T Styled<T>(this T element, string styleKey) where T : FrameworkElement
    {
        element.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
        return element;
    }

    /// <summary>An app's icon, or a coloured initial if it has none.</summary>
    public static FrameworkElement AppIcon(AppEntry app, double size)
    {
        var g = new Grid { Width = size, Height = size };
        var img = IconService.GetIcon(app);
        if (img != null)
        {
            var image = new Image { Source = img, Width = size, Height = size };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            g.Children.Add(image);
        }
        else
        {
            var b = new Border { CornerRadius = new CornerRadius(size * 0.28) };
            b.SetResourceReference(Border.BackgroundProperty, "AccentSoftBrush");
            var t = Text(app.Initial, size * 0.45, "AccentBrush", FontWeights.SemiBold);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.VerticalAlignment = VerticalAlignment.Center;
            b.Child = t;
            g.Children.Add(b);
        }
        return g;
    }

    public static Window? OwnerOf(DependencyObject? d) =>
        (d != null ? Window.GetWindow(d) : null) ?? Application.Current.MainWindow;

    public static string Greeting(DateTime now) => now.Hour switch
    {
        < 5 => "Good night",
        < 12 => "Good morning",
        < 18 => "Good afternoon",
        _ => "Good evening",
    };
}
