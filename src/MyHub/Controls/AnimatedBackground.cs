using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MyHub.Controls.Backgrounds;

namespace MyHub.Controls;

/// <summary>
/// Hosts the generated animated background chosen in Settings (helix, constellation, aurora…).
/// It reacts gently to the mouse and stays out of the way: costs nothing when set to "none", runs at
/// the effect's frame rate while the window is active and ~12 fps behind other windows, pauses when
/// minimised or hidden, and holds still when Windows animations are turned off.
/// </summary>
public class AnimatedBackground : FrameworkElement
{
    public static readonly DependencyProperty ModeProperty = DependencyProperty.Register(
        nameof(Mode), typeof(string), typeof(AnimatedBackground), new PropertyMetadata("none", (d, _) => ((AnimatedBackground)d).ModeChanged()));
    public static readonly DependencyProperty StrengthProperty = DependencyProperty.Register(
        nameof(Strength), typeof(double), typeof(AnimatedBackground), new FrameworkPropertyMetadata(0.6, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PrimaryProperty = DependencyProperty.Register(
        nameof(Primary), typeof(Brush), typeof(AnimatedBackground), new PropertyMetadata(null, (d, _) => ((AnimatedBackground)d).RebuildPalette()));
    public static readonly DependencyProperty SecondaryProperty = DependencyProperty.Register(
        nameof(Secondary), typeof(Brush), typeof(AnimatedBackground), new PropertyMetadata(null, (d, _) => ((AnimatedBackground)d).RebuildPalette()));
    public static readonly DependencyProperty BackdropProperty = DependencyProperty.Register(
        nameof(Backdrop), typeof(Brush), typeof(AnimatedBackground), new PropertyMetadata(null, (d, _) => ((AnimatedBackground)d).RebuildPalette()));

    public string Mode { get => (string)GetValue(ModeProperty); set => SetValue(ModeProperty, value); }
    public double Strength { get => (double)GetValue(StrengthProperty); set => SetValue(StrengthProperty, value); }
    public Brush? Primary { get => (Brush?)GetValue(PrimaryProperty); set => SetValue(PrimaryProperty, value); }
    public Brush? Secondary { get => (Brush?)GetValue(SecondaryProperty); set => SetValue(SecondaryProperty, value); }
    public Brush? Backdrop { get => (Brush?)GetValue(BackdropProperty); set => SetValue(BackdropProperty, value); }

    BgEffect? _effect;
    Palette? _palette;
    bool _running;
    TimeSpan _lastFrame;
    double _t;

#if DEBUG
    /// <summary>Capture tool: pretend the mouse is here.</summary>
    internal Point? TestMouse { get; set; }
    internal BgEffect? Effect => _effect;
#endif

    public AnimatedBackground()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        SetResourceReference(PrimaryProperty, "AccentBrush");
        SetResourceReference(SecondaryProperty, "TextBrush");
        SetResourceReference(BackdropProperty, "BgBrush");
        SetResourceReference(ModeProperty, "BgEffect");
        SetResourceReference(StrengthProperty, "BgEffectStrength");
        IsVisibleChanged += (_, _) => UpdateRunning();
        Loaded += (_, _) => UpdateRunning();
        Unloaded += (_, _) => Stop();
        SizeChanged += (_, _) => { _effect?.Resize(ActualWidth, ActualHeight); InvalidateVisual(); };
    }

    void ModeChanged()
    {
        var entry = BackgroundEffects.All.FirstOrDefault(e => e.Key == Mode);
        _effect = entry.Create?.Invoke();
        if (_effect != null)
        {
            if (_palette == null) RebuildPalette();
            if (_palette != null) _effect.SetPalette(_palette);
            _effect.Resize(ActualWidth, ActualHeight);
            _effect.Advance(0, _t, null); // a first frame to paint straight away
        }
        UpdateRunning();
    }

    void RebuildPalette()
    {
        static Color Col(Brush? b, Color fallback) => b is SolidColorBrush s ? s.Color : fallback;
        _palette = new Palette(Col(Primary, Color.FromRgb(0x7C, 0x8C, 0xFF)), Col(Secondary, Colors.White), Col(Backdrop, Color.FromRgb(20, 20, 24)));
        _effect?.SetPalette(_palette);
        InvalidateVisual();
    }

    void UpdateRunning()
    {
        if (_effect != null && IsVisible && IsLoaded) Start(); else Stop();
        InvalidateVisual();
    }

    void Start()
    {
        if (_running) return;
        _running = true;
        CompositionTarget.Rendering += OnFrame;
    }

    void Stop()
    {
        if (!_running) return;
        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        if (_effect == null) return;
        var now = ((RenderingEventArgs)e).RenderingTime;
        var win = Window.GetWindow(this);
        if (win == null || win.WindowState == WindowState.Minimized) return;
        double minGap = 1000.0 / (win.IsActive ? _effect.Fps : 12);
        if ((now - _lastFrame).TotalMilliseconds < minGap) return;
        double dt = Math.Min(0.1, (now - _lastFrame).TotalSeconds);
        _lastFrame = now;

        if (!SystemParameters.ClientAreaAnimation) dt = 0; // "show animations" off: hold still
        _t += dt;
        Point? mouse = win.IsMouseOver ? Mouse.GetPosition(this) : null;
#if DEBUG
        if (TestMouse is { } tm) mouse = tm;
#endif
        _effect.Advance(dt, _t, mouse);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_effect == null || _palette == null || ActualWidth < 10 || ActualHeight < 10) return;
        _effect.Render(dc, Math.Clamp(Strength, 0, 1));
    }
}
