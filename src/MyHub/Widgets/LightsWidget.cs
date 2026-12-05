using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MyHub.Helpers;
using MyHub.Services;
using MyHub.Smart;

namespace MyHub.Widgets;

/// <summary>
/// Calex / Smart Life (Tuya) bulbs on the home Wi-Fi: on/off, brightness and colour, controlled directly over the
/// network. The Tuya cloud is used once at setup to fetch each bulb's local key; keys and the project secret are
/// stored encrypted for this Windows account (DPAPI).
/// </summary>
public class LightsWidget : WidgetBase
{
    sealed record Saved(string Id, string Name, string Key, string Ip, double Ver);

    sealed class Light
    {
        public string Id = "", Name = "", Key = "", Ip = "";
        public double Ver;
        public Dictionary<string, JsonElement> Dps = new();
        public bool Offline, Known;
        public DateTime TouchedAt;
        public readonly SemaphoreSlim Gate = new(1, 1);

        public CheckBox? Toggle;
        public Slider? Bright;
        public Ellipse? Dot;
        public TextBlock? Note;
        public FrameworkElement? Controls;
        public DispatcherTimer? Debounce;

        public TuyaDevice? Device => Ip.Length > 0 && Key.Length == 16 && Ver > 0 ? new TuyaDevice(Id, Key, Ip, Ver) : null;

        // Newer bulbs use data points 20–24, older ones 1–5.
        public bool V2 => Dps.ContainsKey("20") || !Dps.ContainsKey("1");
        public string DpSwitch => V2 ? "20" : "1";
        public string DpMode => V2 ? "21" : "2";
        public string DpBright => V2 ? "22" : "3";
        public string DpTemp => V2 ? "23" : "4";
        public string DpColour => V2 ? "24" : "5";

        public bool On => Dps.TryGetValue(DpSwitch, out var v) && v.ValueKind == JsonValueKind.True;
        public string Mode => Dps.TryGetValue(DpMode, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "white" : "white";

        double Num(string dp, double fallback) => Dps.TryGetValue(dp, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;

        /// <summary>Colour as hue 0–360, saturation and value 0–1.</summary>
        public (double H, double S, double V)? Hsv
        {
            get
            {
                if (!Dps.TryGetValue(DpColour, out var v) || v.ValueKind != JsonValueKind.String) return null;
                var s = v.GetString() ?? "";
                int Hex(int at, int len) => int.Parse(s.AsSpan(at, len), NumberStyles.HexNumber);
                try
                {
                    if (V2 && s.Length >= 12) return (Hex(0, 4), Hex(4, 4) / 1000.0, Hex(8, 4) / 1000.0);
                    if (!V2 && s.Length >= 14) return (Hex(6, 4), Hex(10, 2) / 255.0, Hex(12, 2) / 255.0);
                }
                catch (FormatException) { }
                return null;
            }
        }

        public double Brightness => Mode == "colour" && Hsv is { } c ? c.V
            : V2 ? (Num(DpBright, 1000) - 10) / 990 : (Num(DpBright, 255) - 25) / 230;

        public double Temp => V2 ? Num(DpTemp, 500) / 1000 : Num(DpTemp, 128) / 255;

        public string ColourValue(double h, double s, double v)
        {
            if (V2) return $"{(int)Math.Round(h):x4}{(int)Math.Round(s * 1000):x4}{(int)Math.Round(v * 1000):x4}";
            var c = FromHsv(h, s, v);
            return $"{c.R:x2}{c.G:x2}{c.B:x2}{(int)Math.Round(h):x4}{(int)Math.Round(s * 255):x2}{(int)Math.Round(v * 255):x2}";
        }

        public object BrightValue(double b) => V2 ? (int)Math.Round(10 + b * 990) : (int)Math.Round(25 + b * 230);
        public object TempValue(double t) => V2 ? (int)Math.Round(t * 1000) : (int)Math.Round(t * 255);

        /// <summary>What the bulb looks like right now, for the little dot.</summary>
        public Color Shown
        {
            get
            {
                if (!On) return Color.FromRgb(0x60, 0x60, 0x68);
                if (Mode == "colour" && Hsv is { } c) return FromHsv(c.H, Math.Max(c.S, 0.15), 1);
                var warm = Color.FromRgb(255, 184, 110);
                var cool = Color.FromRgb(214, 228, 255);
                double t = Math.Clamp(Temp, 0, 1);
                return Color.FromRgb((byte)(warm.R + (cool.R - warm.R) * t), (byte)(warm.G + (cool.G - warm.G) * t), (byte)(warm.B + (cool.B - warm.B) * t));
            }
        }
    }

    static readonly (string Name, double? Temp, double Hue)[] Swatches =
    {
        ("Warm white", 0, 0), ("Daylight", 0.5, 0), ("Cool white", 1, 0),
        ("Red", null, 0), ("Orange", null, 28), ("Yellow", null, 52), ("Green", null, 120),
        ("Blue", null, 225), ("Purple", null, 272), ("Pink", null, 318),
    };

    readonly List<Light> _lights = new();
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(30) };
    readonly CancellationTokenSource _life = new();
    DateTime _lastDiscovery;
    bool _updating, _discovering;

    public override void Initialize()
    {
        Load();
        _poll.Tick += (_, _) => PollAll();
        _poll.Start();
        Render();
        _ = StartAsync();
    }

    async Task StartAsync()
    {
        // Bulbs whose protocol version isn't known yet (typed-in IPs): work it out once.
        foreach (var l in _lights.Where(l => l.Ip.Length > 0 && l.Ver == 0).ToList())
            await DetectAsync(l);
        PollAll();
    }

    // ---------- storage ----------

    static readonly byte[] Entropy = "MyHub.Lights.v1"u8.ToArray();

    internal static string Protect(string s) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), Entropy, DataProtectionScope.CurrentUser));

    internal static string? Unprotect(string s)
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), Entropy, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }

    void Load()
    {
        _lights.Clear();
        try
        {
            var saved = JsonSerializer.Deserialize<List<Saved>>(Get("lights", "[]")) ?? new();
            foreach (var s in saved)
                _lights.Add(new Light { Id = s.Id, Name = s.Name, Key = Unprotect(s.Key) ?? "", Ip = s.Ip, Ver = s.Ver });
        }
        catch (JsonException) { }
    }

    void Save() =>
        Set("lights", JsonSerializer.Serialize(_lights.Select(l => new Saved(l.Id, l.Name, Protect(l.Key), l.Ip, l.Ver))));

    // ---------- talking to the bulbs ----------

    void PollAll()
    {
        foreach (var l in _lights) _ = PollAsync(l);
    }

    async Task PollAsync(Light l)
    {
        if (l.Device is not { } d || !await l.Gate.WaitAsync(0)) return;
        try
        {
            var dps = await Task.Run(() => TuyaLocal.QueryAsync(d, _life.Token));
            if (dps.Count == 0) throw new TimeoutException();
            foreach (var kv in dps) l.Dps[kv.Key] = kv.Value;
            l.Offline = false;
            l.Known = true;
        }
        catch (Exception) when (!_life.IsCancellationRequested)
        {
            l.Offline = true;
            _ = RediscoverAsync();
        }
        finally { l.Gate.Release(); }
        if (!_life.IsCancellationRequested && DateTime.Now - l.TouchedAt > TimeSpan.FromSeconds(2)) Update(l);
    }

    async Task ApplyAsync(Light l, Dictionary<string, object> dps)
    {
        // Show the change straight away; the bulb confirms a moment later.
        foreach (var (k, v) in dps) l.Dps[k] = JsonSerializer.SerializeToElement(v);
        l.TouchedAt = DateTime.Now;
        Update(l);
        if (l.Device is not { } d) return;
        await l.Gate.WaitAsync();
        try
        {
            var back = await Task.Run(() => TuyaLocal.SetAsync(d, dps, _life.Token));
            foreach (var kv in back) l.Dps[kv.Key] = kv.Value;
            l.Offline = false;
        }
        catch (Exception) when (!_life.IsCancellationRequested)
        {
            l.Offline = true;
            _ = RediscoverAsync();
        }
        finally { l.Gate.Release(); }
        if (!_life.IsCancellationRequested) Update(l);
    }

    Task SetPower(Light l, bool on) => ApplyAsync(l, new() { [l.DpSwitch] = on });

    Task SetBrightness(Light l, double b)
    {
        b = Math.Clamp(b, 0.01, 1);
        if (l.Mode == "colour" && l.Hsv is { } c) return ApplyAsync(l, new() { [l.DpSwitch] = true, [l.DpColour] = l.ColourValue(c.H, c.S, b) });
        return ApplyAsync(l, new() { [l.DpSwitch] = true, [l.DpBright] = l.BrightValue(b) });
    }

    Task SetSwatch(Light l, double? temp, double hue)
    {
        if (temp is { } t) return ApplyAsync(l, new() { [l.DpSwitch] = true, [l.DpMode] = "white", [l.DpTemp] = l.TempValue(t) });
        double v = Math.Max(l.Brightness, 0.1);
        return ApplyAsync(l, new() { [l.DpSwitch] = true, [l.DpMode] = "colour", [l.DpColour] = l.ColourValue(hue, 1, v) });
    }

    /// <summary>A bulb stopped answering: its address may have changed. Listen for broadcasts (at most every few minutes).</summary>
    async Task RediscoverAsync()
    {
        if (_discovering || DateTime.Now - _lastDiscovery < TimeSpan.FromMinutes(3)) return;
        _discovering = true;
        _lastDiscovery = DateTime.Now;
        try
        {
            var found = await TuyaDiscovery.ListenAsync(TimeSpan.FromSeconds(7), _life.Token);
            bool changed = false;
            foreach (var l in _lights)
                if (found.TryGetValue(l.Id, out var f) && (f.Ip != l.Ip || (f.Version > 0 && f.Version != l.Ver)))
                {
                    l.Ip = f.Ip;
                    if (f.Version > 0) l.Ver = f.Version;
                    changed = true;
                }
            if (changed) { Save(); PollAll(); }
        }
        catch (Exception) { }
        finally { _discovering = false; }
    }

    async Task DetectAsync(Light l)
    {
        var r = await Task.Run(() => TuyaLocal.DetectAsync(l.Id, l.Key, l.Ip, _life.Token));
        if (r is { } ok)
        {
            l.Ver = ok.Version;
            foreach (var kv in ok.Dps) l.Dps[kv.Key] = kv.Value;
            l.Known = true;
            l.Offline = false;
            Save();
        }
        else l.Offline = true;
        Update(l);
    }

    // ---------- UI ----------

    void Render()
    {
        if (_lights.Count == 0)
        {
            Content = WidgetKit.Message("Control your Calex (Smart Life) lights from here, over your home Wi-Fi.", "Set up", Setup);
            return;
        }
        var stack = new StackPanel();
        foreach (var l in _lights)
        {
            stack.Children.Add(Row(l));
            Update(l);
        }
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
    }

    FrameworkElement Row(Light l)
    {
        var box = new StackPanel { Margin = new Thickness(0, 2, 0, IsCompact ? 6 : 12) };

        var top = new DockPanel { LastChildFill = true };
        var toggle = new CheckBox { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "On / off" };
        toggle.Checked += (_, _) => { if (!_updating) _ = SetPower(l, true); };
        toggle.Unchecked += (_, _) => { if (!_updating) _ = SetPower(l, false); };
        DockPanel.SetDock(toggle, Dock.Right);
        top.Children.Add(toggle);

        var dot = new Ellipse { Width = 12, Height = 12, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(dot, Dock.Left);
        top.Children.Add(dot);

        var title = Ui.Text(l.Name.Length > 0 ? l.Name : "Light", 13.5, "TextBrush", FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(title);
        box.Children.Add(top);

        // Status on its own full-width line, so it isn't squeezed beside the switch.
        var note = Ui.Text("", 11, "SubTextBrush");
        note.TextWrapping = TextWrapping.Wrap;
        note.TextTrimming = TextTrimming.None;
        note.Margin = new Thickness(21, 1, 0, 0);
        note.Visibility = Visibility.Collapsed;
        box.Children.Add(note);

        l.Toggle = toggle;
        l.Dot = dot;
        l.Note = note;

        if (!IsCompact)
        {
            var controls = new StackPanel { Margin = new Thickness(21, 6, 0, 0) };

            var brightRow = new DockPanel();
            var sun = Ui.Glyph("", 12, "SubTextBrush");
            sun.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(sun, Dock.Left);
            brightRow.Children.Add(sun);
            var slider = new Slider { Minimum = 1, Maximum = 100, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Brightness" };
            l.Debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            l.Debounce.Tick += (_, _) => { l.Debounce.Stop(); _ = SetBrightness(l, slider.Value / 100); };
            slider.ValueChanged += (_, _) =>
            {
                if (_updating) return;
                l.TouchedAt = DateTime.Now;
                l.Debounce.Stop();
                l.Debounce.Start();
            };
            brightRow.Children.Add(slider);
            controls.Children.Add(brightRow);
            l.Bright = slider;

            // Whites on one row, colours on the next; scaled down only if the card is narrower still.
            var swatches = new StackPanel();
            var whites = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var colours = new StackPanel { Orientation = Orientation.Horizontal };
            swatches.Children.Add(whites);
            swatches.Children.Add(colours);
            foreach (var (name, temp, hue) in Swatches)
            {
                var fill = temp is { } t
                    ? Color.FromRgb((byte)(255 - 41 * t), (byte)(184 + 44 * t), (byte)(110 + 145 * t))
                    : FromHsv(hue, 0.85, 1);
                var sw = new Ellipse
                {
                    Width = 15, Height = 15, Margin = new Thickness(0, 0, 5, 0), Fill = WidgetKit.Frozen(fill),
                    Cursor = Cursors.Hand, ToolTip = name, StrokeThickness = 1,
                };
                sw.SetResourceReference(Shape.StrokeProperty, "LineBrush");
                sw.MouseLeftButtonUp += (_, e) => { e.Handled = true; _ = SetSwatch(l, temp, hue); };
                (temp != null ? whites : colours).Children.Add(sw);
            }
            controls.Children.Add(new Viewbox
            {
                Child = swatches, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0),
            });
            box.Children.Add(controls);
            l.Controls = controls;
        }
        return box;
    }

    void Update(Light l)
    {
        if (l.Toggle == null) return;
        _updating = true;
        try
        {
            bool reachable = l.Device != null && !l.Offline;
            l.Toggle.IsChecked = l.On;
            l.Toggle.IsEnabled = reachable;
            l.Dot!.Fill = WidgetKit.Frozen(l.Shown);
            if (l.Bright != null && !l.Bright.IsMouseCaptureWithin && DateTime.Now - l.TouchedAt > TimeSpan.FromSeconds(2))
                l.Bright.Value = Math.Clamp(Math.Round(l.Brightness * 100), 1, 100);
            if (l.Controls != null)
            {
                l.Controls.IsEnabled = reachable;
                l.Controls.Opacity = reachable && l.On ? 1 : 0.45;
            }

            string note = l.Ip.Length == 0 ? "Not on Wi-Fi · set its address"
                : l.Key.Length != 16 ? "Key missing · set up again"
                : l.Offline ? "Not answering"
                : !l.Known ? "Connecting…" : "";
            l.Note!.ToolTip = l.Ip.Length == 0 ? "Click to type the light's IP address."
                : l.Offline ? "Is it switched on at the wall? Click to check its IP address." : null;
            l.Note.Text = note;
            l.Note.Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            l.Note.Cursor = l.Ip.Length == 0 || l.Offline ? Cursors.Hand : null;
            l.Note.MouseLeftButtonUp -= NoteClicked;
            if (l.Ip.Length == 0 || l.Offline) { l.Note.Tag = l; l.Note.MouseLeftButtonUp += NoteClicked; }
        }
        finally { _updating = false; }
    }

    void NoteClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: Light l }) return;
        e.Handled = true;
        var ip = HubDialog.Prompt(Owner, l.Name, "The light's IP address on your home network. You'll find it in your router's list of connected devices (often named after the bulb's chip, e.g. \"ESP\" or \"wlan0\").", l.Ip, "e.g. 192.168.1.42");
        if (string.IsNullOrWhiteSpace(ip)) return;
        if (!IPAddress.TryParse(ip.Trim(), out var addr) || addr.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            HubDialog.Alert(Owner, l.Name, "That isn't an IPv4 address like 192.168.1.42.");
            return;
        }
        l.Ip = addr.ToString();
        l.Ver = 0;
        l.Known = false;
        l.Offline = false;
        Save();
        Update(l);
        _ = DetectAsync(l);
    }

    void Setup()
    {
        var dlg = new LightsSetupWindow(Get("cloudId") is { Length: > 0 } a ? Unprotect(a) ?? "" : "", Get("cloudSecret") is { Length: > 0 } b ? Unprotect(b) ?? "" : "")
        {
            Owner = Owner,
        };
        if (dlg.ShowDialog() != true || dlg.Result is not { } found)
        {
            if (dlg.ManualRequested) AddByHand();
            return;
        }
        Set("cloudId", Protect(dlg.AccessId));
        Set("cloudSecret", Protect(dlg.Secret));
        var old = _lights.ToDictionary(l => l.Id);
        _lights.Clear();
        foreach (var f in found)
        {
            var l = new Light { Id = f.Id, Name = f.Name, Key = f.Key, Ip = f.Ip, Ver = f.Ver, Known = f.Dps != null };
            if (f.Dps != null) l.Dps = f.Dps;
            else if (old.TryGetValue(f.Id, out var o) && l.Ip.Length == 0) { l.Ip = o.Ip; l.Ver = o.Ver; }
            _lights.Add(l);
        }
        // Lights added by hand (or no longer in the Tuya account) stay; remove them from the menu if you want.
        foreach (var o in old.Values.Where(o => found.All(f => f.Id != o.Id))) _lights.Add(o);
        Save();
        Render();
        _ = StartAsync();
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        if (_lights.Count > 0)
        {
            yield return Ui.Item("All on", () => { foreach (var l in _lights) _ = SetPower(l, true); });
            yield return Ui.Item("All off", () => { foreach (var l in _lights) _ = SetPower(l, false); });
            yield return Ui.Item("Refresh", () => { _lastDiscovery = default; PollAll(); });
        }
        yield return Ui.Item(_lights.Count > 0 ? "Find lights again…" : "Set up…", Setup);
        yield return Ui.Item("Add a light by hand (no Tuya account)…", () => AddByHand());
        if (_lights.Count > 0)
        {
            var remove = new MenuItem { Header = "Remove a light" };
            foreach (var l in _lights.ToList())
                remove.Items.Add(Ui.Item(l.Name, () =>
                {
                    if (!HubDialog.Confirm(Owner, $"Remove {l.Name}?", "MyHub forgets this light and its key. The light itself isn't changed.", "Remove")) return;
                    _lights.Remove(l);
                    Save();
                    Render();
                }));
            yield return remove;
        }
    }

    /// <summary>
    /// For keys you got another way (tinytuya's wizard, an old export, a bulb on open firmware that kept its key):
    /// no Tuya account or cloud call needed. Missing addresses are found by listening on the Wi-Fi.
    /// </summary>
    async void AddByHand()
    {
        var name = new TextBox { Tag = "e.g. Living room" };
        var id = new TextBox { Tag = "Device ID, e.g. bf12ab34cd56ef78gh90ij" };
        var key = new TextBox { Tag = "16 characters" };
        var ip = new TextBox { Tag = "Leave blank to find it on your Wi-Fi" };
        var form = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var (label, box) in new (string, TextBox)[] { ("Name", name), ("Device ID", id), ("Local key", key), ("IP address (optional)", ip) })
        {
            var t = Ui.Text(label, 12.5, "SubTextBrush");
            t.Margin = new Thickness(0, 10, 0, 4);
            form.Children.Add(t);
            form.Children.Add(box);
        }
        var note = Ui.Text("The key is saved encrypted on this PC and only ever sent to the light itself.", 11.5, "SubTextBrush");
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 10, 0, 0);
        form.Children.Add(note);

        string? Check()
        {
            var i = id.Text.Trim();
            if (i.Length is < 10 or > 40 || !i.All(char.IsAsciiLetterOrDigit)) return "The device ID should be 10–40 letters and digits.";
            if (key.Text.Trim().Length != 16 || key.Text.Trim().Any(c => c < 0x21 || c > 0x7E)) return "The local key is exactly 16 characters (no spaces).";
            if (ip.Text.Trim().Length > 0 && (!System.Net.IPAddress.TryParse(ip.Text.Trim(), out var a) || a.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork))
                return "The IP address should look like 192.168.1.40 (or leave it blank).";
            if (_lights.Any(l => l.Id == i)) return "That light is already in the widget.";
            return null;
        }
        if (!HubDialog.Form(Owner, "Add a light by hand", "For a light whose local key you already have.", form, "Add", Check)) return;

        var light = new Light
        {
            Id = id.Text.Trim(), Key = key.Text.Trim(), Ip = ip.Text.Trim(),
            Name = name.Text.Trim() is { Length: > 0 } n ? n : "Light " + (_lights.Count + 1),
        };
        _lights.Add(light);
        Save();
        Render();
        if (light.Ip.Length == 0)
        {
            try
            {
                var found = await TuyaDiscovery.ListenAsync(TimeSpan.FromSeconds(8), _life.Token);
                if (found.TryGetValue(light.Id, out var f)) { light.Ip = f.Ip; if (f.Version > 0) light.Ver = f.Version; Save(); }
            }
            catch (Exception) { }
        }
        if (light.Ip.Length > 0) await DetectAsync(light);
        else { light.Offline = true; Update(light); }
    }

    public override void OnSizeChanged() => Render();

    public override void Dispose()
    {
        _poll.Stop();
        _life.Cancel();
        foreach (var l in _lights) l.Debounce?.Stop();
    }

    internal static Color FromHsv(double h, double s, double v)
    {
        h = (h % 360 + 360) % 360 / 60;
        int i = (int)h % 6;
        double f = h - Math.Floor(h), p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
        var (r, g, b) = i switch { 0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q) };
        return Color.FromRgb((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
    }
}

/// <summary>Setup: Tuya project keys → the lights and their local keys → where they are on the Wi-Fi.</summary>
sealed class LightsSetupWindow : Window
{
    public sealed record FoundLight(string Id, string Name, string Key, string Ip, double Ver, Dictionary<string, JsonElement>? Dps);

    // Tuya categories for lights: bulbs, strips, ceiling/fan/garden lights, dimmers.
    static readonly HashSet<string> LightCategories = new(StringComparer.OrdinalIgnoreCase) { "dj", "dd", "xdd", "fwd", "dc", "tgq", "fsd", "gyd", "sxd", "tyndj", "fwl", "jsq" };

    readonly TextBox _id, _secret;
    readonly TextBlock _status;
    readonly StackPanel _list;
    readonly Button _go;
    bool _done;

    public List<FoundLight>? Result { get; private set; }
    /// <summary>The user chose to type keys in by hand instead.</summary>
    public bool ManualRequested { get; private set; }
    public string AccessId => _id.Text.Trim();
    public string Secret => _secret.Text.Trim();

    public LightsSetupWindow(string id, string secret)
    {
        Title = "Set up lights";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "HubWindow");
        ThemeService.Attach(this);

        var root = new StackPanel { Margin = new Thickness(26, 22, 26, 22) };
        root.Children.Add(Ui.Text("Set up Calex lights", 18, weight: FontWeights.SemiBold));
        var intro = Ui.Text(
            "MyHub controls your lights directly over your Wi-Fi. To do that it needs each light's key, which it fetches once from " +
            "your Tuya developer project. Paste the project's Access ID and Access Secret (Cloud → your project → Overview).",
            13, "SubTextBrush");
        intro.TextWrapping = TextWrapping.Wrap;
        intro.TextTrimming = TextTrimming.None;
        intro.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(intro);

        var link = Ui.Text("Open the Tuya IoT Platform", 13, "AccentBrush");
        link.Cursor = Cursors.Hand;
        link.Margin = new Thickness(0, 8, 0, 0);
        link.MouseLeftButtonUp += (_, _) => Launcher.OpenWebPage("https://platform.tuya.com/cloud");
        root.Children.Add(link);
        var manual = Ui.Text("Already have the lights' keys? Add them by hand instead (no Tuya account)", 13, "AccentBrush");
        manual.Cursor = Cursors.Hand;
        manual.TextWrapping = TextWrapping.Wrap;
        manual.Margin = new Thickness(0, 6, 0, 0);
        manual.MouseLeftButtonUp += (_, _) => { ManualRequested = true; DialogResult = false; };
        root.Children.Add(manual);

        root.Children.Add(Label("Access ID / Client ID"));
        _id = new TextBox { Text = id, Tag = "e.g. 4k7x…" };
        root.Children.Add(_id);
        root.Children.Add(Label("Access Secret / Client Secret"));
        _secret = new TextBox { Text = secret, Tag = "32 characters" };
        root.Children.Add(_secret);

        var privacy = Ui.Text("These and the light keys are saved encrypted on this PC, and are only sent to Tuya.", 11.5, "SubTextBrush");
        privacy.TextWrapping = TextWrapping.Wrap;
        privacy.Margin = new Thickness(0, 6, 0, 0);
        root.Children.Add(privacy);

        _status = Ui.Text("", 13, "SubTextBrush");
        _status.TextWrapping = TextWrapping.Wrap;
        _status.TextTrimming = TextTrimming.None;
        _status.Margin = new Thickness(0, 14, 0, 0);
        _status.Visibility = Visibility.Collapsed;
        root.Children.Add(_status);
        _list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        root.Children.Add(_list);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 });
        _go = new Button { Content = "Find my lights", IsDefault = true, MinWidth = 120, Margin = new Thickness(8, 0, 0, 0) };
        _go.SetResourceReference(StyleProperty, "AccentButton");
        _go.Click += async (_, _) => { if (_done) { DialogResult = true; return; } await FindAsync(); };
        buttons.Children.Add(_go);
        root.Children.Add(buttons);
        Content = root;
        Loaded += (_, _) => (_id.Text.Length == 0 ? _id : _secret).Focus();
    }

    static TextBlock Label(string text)
    {
        var t = Ui.Text(text, 12.5, "SubTextBrush");
        t.Margin = new Thickness(0, 14, 0, 6);
        return t;
    }

    void Status(string text)
    {
        _status.Text = text;
        _status.Visibility = Visibility.Visible;
    }

    async Task FindAsync()
    {
        if (AccessId.Length == 0 || Secret.Length == 0) { Status("Paste both the Access ID and the Access Secret."); return; }
        _go.IsEnabled = _id.IsEnabled = _secret.IsEnabled = false;
        _list.Children.Clear();
        try
        {
            Status("Asking Tuya for your lights…");
            var devices = await TuyaCloud.GetDevicesAsync(AccessId, Secret);
            var lights = devices.Where(d => LightCategories.Contains(d.Category)).ToList();
            if (lights.Count == 0) lights = devices; // unknown categories: show everything rather than nothing
            lights = lights.Where(d => d.LocalKey.Length == 16).ToList();
            if (lights.Count == 0) { Status("Tuya didn't return any lights with local keys."); return; }

            Status($"Found {lights.Count} light{(lights.Count == 1 ? "" : "s")}. Looking for them on your Wi-Fi… (Windows may ask whether to let MyHub use your network: allow it on private networks.)");
            var onNet = await TuyaDiscovery.ListenAsync(TimeSpan.FromSeconds(8));

            Status("Checking each light…");
            var result = new List<FoundLight>();
            foreach (var d in lights)
            {
                string ip = onNet.TryGetValue(d.Id, out var f) ? f.Ip : "";
                double ver = f?.Version ?? 0;
                Dictionary<string, JsonElement>? dps = null;
                if (ip.Length > 0)
                {
                    // Discovery usually says the version; confirm it (and read the current state) by asking the light.
                    var r = await TuyaLocal.DetectAsync(d.Id, d.LocalKey, ip);
                    if (r is { } ok) { ver = ok.Version; dps = ok.Dps; }
                }
                result.Add(new FoundLight(d.Id, d.Name, d.LocalKey, ip, ver, dps));
                _list.Children.Add(Line(d.Name, ip.Length == 0 ? "not found on your Wi-Fi (you can type its address in the widget)"
                    : dps != null ? $"{ip} · connected" : $"{ip} · found, but didn't answer yet", dps != null));
            }
            Result = result;
            _done = true;
            _go.Content = "Done";
            Status(result.All(r => r.Dps != null) ? "All set." : "Saved. Lights that didn't connect can be retried from the widget.");
        }
        catch (TuyaCloudException ex) { Status(ex.Message); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException) { Status("Couldn't reach Tuya: " + ex.Message); }
        finally
        {
            _go.IsEnabled = true;
            _id.IsEnabled = _secret.IsEnabled = !_done;
        }
    }

    static FrameworkElement Line(string name, string detail, bool ok)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
        sp.Children.Add(WidgetKit.Dot(ok ? WidgetKit.Up : WidgetKit.Amber));
        var t = Ui.Text("  " + name, 13, "TextBrush", FontWeights.SemiBold);
        sp.Children.Add(t);
        sp.Children.Add(Ui.Text("  " + detail, 12, "SubTextBrush"));
        return sp;
    }
}
