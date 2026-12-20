using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace TofuRace;
internal static class Theme
{
    public static readonly Brush Ink = Brush("#EAF4FC"), Muted = Brush("#94AABE"), Accent = Brush("#48DFFF"),
        Panel = Brush("#121D2D"), Background = Brush("#0A111C"), Warning = Brush("#FFB461"), Danger = Brush("#FF737F");
    public static SolidColorBrush Brush(string value)
    {
        Color c;
        try { c = (Color)(ColorConverter.ConvertFromString(value) ?? Colors.Cyan); }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or ArgumentException) { c = Colors.Cyan; }
        var brush = new SolidColorBrush(c); brush.Freeze(); return brush;
    }
    public static Brush Class(string c) => c.ToUpperInvariant() switch
    {
        "HYPERCAR" or "HYP" => Danger, "LMP2" => Accent, "LMGT3" or "GT3" => Warning, _ => Muted
    };
    public static string Lap(double s) => s is > 0 and < 3600 ? TimeSpan.FromSeconds(s).ToString(@"m\:ss\.fff") : "—";
    public static string Clock(double s) => TimeSpan.FromSeconds(Math.Clamp(double.IsFinite(s) ? s : 0, 0, 86400)).ToString(@"hh\:mm\:ss");
    public static string Value(double? v, string units = "", string format = "0.0") => v?.ToString(format) is string x ? x + units : "—";
}
internal sealed class Overlay : Window
{
    readonly OverlaySettings config;
    readonly OverlayCanvas canvas;
    readonly DispatcherTimer timer;
    readonly Action saved;
    HwndSource? source;
    bool edit;
    Point initial;
    Size initialSize;
    public Overlay(string name, OverlaySettings config, DashboardModel model, Action saved)
    {
        this.config = config; this.saved = saved;
        Title = "TofuRace · " + name;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; ShowActivated = false;
        Left = config.X; Top = config.Y; Width = config.Width; Height = config.Height;
        canvas = new OverlayCanvas(name, config, model);
        Content = canvas;
        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => canvas.InvalidateVisual();
        SourceInitialized += (_, _) =>
        {
            source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(Message);
            ApplyStyle(); RecoverPosition();
        };
        IsVisibleChanged += (_, _) => timer.IsEnabled = IsVisible;
        MouseLeftButtonDown += (_, e) =>
        {
            if (!edit || e.ChangedButton != MouseButton.Left) return;
            var p = e.GetPosition(this);
            if (ActualWidth - p.X < 30 && ActualHeight - p.Y < 30)
            {
                initial = PointToScreen(p); initialSize = new Size(ActualWidth, ActualHeight);
                CaptureMouse(); return;
            }
            try { DragMove(); Persist(); } catch (InvalidOperationException) { }
        };
        MouseMove += (_, e) =>
        {
            if (!edit || !IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
            var p = PointToScreen(e.GetPosition(this));
            var dpi = VisualTreeHelper.GetDpi(this);
            Width = Math.Clamp(initialSize.Width + (p.X - initial.X) / dpi.DpiScaleX, 190, 1800);
            Height = Math.Clamp(initialSize.Height + (p.Y - initial.Y) / dpi.DpiScaleY, 80, 1200);
        };
        MouseLeftButtonUp += (_, _) => { if (IsMouseCaptured) { ReleaseMouseCapture(); Persist(); } };
        Closed += (_, _) => { timer.Stop(); source?.RemoveHook(Message); };
    }
    void Persist()
    {
        config.X = Left; config.Y = Top; config.Width = Width; config.Height = Height; saved();
    }
    void RecoverPosition()
    {
        if (source == null) return;
        if (MonitorFromWindow(source.Handle, 0) == IntPtr.Zero)
        {
            Left = 35; Top = 55; Persist();
        }
    }
    public void Update(bool visible, bool editing)
    {
        edit = canvas.Edit = editing;
        Topmost = config.Topmost || edit;
        Opacity = config.Opacity;
        timer.Interval = TimeSpan.FromSeconds(1d / config.Refresh);
        canvas.InvalidateVisual();
        ApplyStyle();
        if (visible && !IsVisible) Show();
        if (!visible && IsVisible) Hide();
    }
    internal bool HasClickThroughStyle => source != null && (GetWindowLong(source.Handle, -20).ToInt64() & 0x20) != 0;
    void ApplyStyle()
    {
        if (source == null) return;
        var hwnd = source.Handle;
        long flags = GetWindowLong(hwnd, -20).ToInt64();
        const long transparent = 0x20, tool = 0x80, noActivate = 0x08000000;
        SetWindowLong(hwnd, -20, (IntPtr)((flags | tool | noActivate) & ~transparent | (edit ? 0 : transparent)));
    }
    IntPtr Message(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x84 && !edit) { handled = true; return (IntPtr)(-1); }
        if (msg == 0x21) { handled = true; return (IntPtr)3; }
        if (msg == 0x7E) Dispatcher.BeginInvoke(RecoverPosition);
        return IntPtr.Zero;
    }
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLong(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
}
internal sealed class OverlayCanvas(string name, OverlaySettings config, DashboardModel model) : FrameworkElement
{
    static readonly Brush Surface = Theme.Brush("#DA101A27"), Stripe = Theme.Brush("#2539B9FC");
    static readonly Brush GridLine = Theme.Brush("#36516D");
    static readonly Brush BrakeColor = Theme.Brush("#FF536E"), ThrottleColor = Theme.Brush("#5BE6A4");
    static readonly Pen BrakeTrace = FrozenPen(BrakeColor), ThrottleTrace = FrozenPen(ThrottleColor), Wheel = FrozenPen(Theme.Ink);
    static readonly Pen Divider = FrozenPen(GridLine);
    string lastAccent = "";
    Brush accent = Theme.Accent;
    Typeface font = new("Segoe UI");
    string lastFont = "";
    public bool Edit { get; set; }
    static Pen FrozenPen(Brush b) { var p = new Pen(b, 1); p.Freeze(); return p; }
    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 10 || ActualHeight < 10) return;
        if (lastAccent != config.Accent) accent = Theme.Brush(lastAccent = config.Accent);
        if (lastFont != config.Font) font = new Typeface(lastFont = config.Font);
        double width = ActualWidth / config.Scale, height = ActualHeight / config.Scale;
        dc.PushTransform(new ScaleTransform(config.Scale, config.Scale));
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, height)));
        dc.DrawRoundedRectangle(Surface, Divider, new Rect(.5, .5, width - 1, height - 1), 12, 12);
        dc.DrawRoundedRectangle(accent, null, new Rect(13, 13, 3, 13), 1, 1);
        var f = model.Frame;
        Text(dc, name.ToUpperInvariant(), 23, 10, accent, width - 110);
        Text(dc, model.SimulationRequested ? "SIMULATION" : f == null ? "OFFLINE" : f.Source, width - 85, 11,
            model.SimulationRequested ? Theme.Warning : Theme.Muted, 78, 10);
        if (Edit) Text(dc, "◢", width - 21, height - 25, accent, 20);
        if (name == "Race Engineer")
        {
            Lines(dc, width, model.Message, model.LastMessageTime);
        }
        else if (f == null)
        {
            if (name == "Pit Strategy") Lines(dc, width, model.PlanLines().ToArray());
            else if (name == "Fuel & Energy") Lines(dc, width, model.FuelLines().ToArray());
            else Lines(dc, width, "Waiting for a driving session.");
        }
        else switch (name)
        {
            case "Relative": Timing(dc, f, width, height, true); break;
            case "Standings": Timing(dc, f, width, height, false); break;
            case "Fuel & Energy": Lines(dc, width, model.FuelLines().ToArray()); break;
            case "Pit Strategy": Lines(dc, width, model.PlanLines().ToArray()); break;
            case "Tires": Tires(dc, f, width); break;
            case "Track Map": Map(dc, f, width, height); break;
            case "Radar": Radar(dc, f, width, height); break;
            case "Driver Inputs": DrawInputs(dc, width, height); break;
        }
        dc.Pop(); dc.Pop();
    }
    void Text(DrawingContext dc, string? content, double x, double y, Brush brush, double max, double? size = null)
    {
        if (max < 5 || string.IsNullOrEmpty(content)) return;
        var text = new FormattedText(content, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, font,
            size ?? config.FontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = max, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        dc.DrawText(text, new Point(x, y));
    }
    void Lines(DrawingContext dc, double w, params string[] lines)
    {
        for (int i = 0; i < lines.Length; i++) Text(dc, lines[i], 14, 38 + i * (config.FontSize + 9), i == 0 ? Theme.Ink : Theme.Muted, w - 27);
    }
    void DrawInputs(DrawingContext dc, double w, double h)
    {
        var (input, trace) = model.DriverInputs;
        if (input == null) { Lines(dc, w, "Driver inputs unavailable."); return; }
        if (w < 100) return;
        double x = 17, right = w - 17;
        var center = new Point(45, 68);
        dc.PushTransform(new RotateTransform(input.Steering * 150, center.X, center.Y));
        dc.DrawEllipse(null, Wheel, center, 22, 22);
        dc.DrawEllipse(Theme.Ink, null, center, 3, 3);
        dc.DrawLine(Wheel, center + new Vector(-21, -2), center + new Vector(21, -2));
        dc.DrawLine(Wheel, center, center + new Vector(0, 21));
        dc.DrawRoundedRectangle(accent, null, new Rect(center.X - 3, center.Y - 23, 6, 4), 1, 1);
        dc.Pop();
        Text(dc, $"{input.SpeedKph:0} km/h", 79, 45, Theme.Ink, Math.Max(26, w - 154), 22);
        string gear = input.Gear switch { -1 => "R", 0 => "N", _ => input.Gear.ToString() };
        Text(dc, "GEAR", right - 47, 40, Theme.Muted, 47, 10);
        Text(dc, gear, right - 47, 52, accent, 47, 25);
        Text(dc, $"Steer {input.Steering:+0%;-0%;0%}", 79, 75, Theme.Muted, Math.Max(29, w - 155), 10);
        var barWidth = (w - 43) / 2;
        var gasX = x + barWidth + 9;
        void Bar(string label, double value, double at, Brush fill)
        {
            Text(dc, $"{label} {value:P0}", at, 98, fill, barWidth, 11);
            dc.DrawRoundedRectangle(GridLine, null, new Rect(at, 118, barWidth, 6), 3, 3);
            if (value > 0) dc.DrawRoundedRectangle(fill, null, new Rect(at, 118, barWidth * value, 6), 3, 3);
        }
        Bar("BRAKE", input.Brake, x, BrakeColor); Bar("THROTTLE", input.Throttle, gasX, ThrottleColor);
        if (model.Config.InputsPreset != "Practice" || h < 182 || w < 100) return;
        var compare = model.Config.CompareInputs && model.InputReference != null;
        var bottom = h - (compare ? 26 : 15);
        var top = 148d;
        Text(dc, model.Config.PedalMarkers ? "6 s   ·   T Trail braking   ·   G Throttle pickup" : "Last 6 seconds", x, 130, Theme.Muted, w - 34, 10);
        for (int i = 0; i <= 2; i++)
        {
            double y = top + i * (bottom - top) / 2;
            dc.DrawLine(Divider, new Point(x, y), new Point(right, y));
        }
        if (trace.Length >= 2)
        {
            double end = trace[^1].Time;
            void DrawTrace(Func<DriverInput, double> pedal, Pen pen)
            {
                var path = new StreamGeometry();
                using (var sink = path.Open())
                {
                    Point At(InputSample s) => new(x + (right - x) * Math.Clamp(1 - (end - s.Time) / 6, 0, 1),
                        bottom - (bottom - top) * pedal(s.Input));
                    sink.BeginFigure(At(trace[0]), false, false);
                    for (int i = 1; i < trace.Length; i++) sink.LineTo(At(trace[i]), true, false);
                }
                path.Freeze();
                dc.DrawGeometry(null, pen, path);
            }
            DrawTrace(s => s.Brake, BrakeTrace); DrawTrace(s => s.Throttle, ThrottleTrace);
            if (model.Config.PedalMarkers)
                foreach (var mark in PedalAnalysis.Detect(trace))
                {
                    var sample = trace[mark.Index];
                    var value = mark.TrailBrake ? sample.Input.Brake : sample.Input.Throttle;
                    var point = new Point(x + (right - x) * Math.Clamp(1 - (end - sample.Time) / 6, 0, 1),
                        bottom - (bottom - top) * value);
                    var color = mark.TrailBrake ? BrakeColor : ThrottleColor;
                    dc.DrawEllipse(color, null, point, 3, 3);
                    Text(dc, mark.TrailBrake ? "T" : "G", Math.Min(right - 12, point.X + 4), Math.Max(top, point.Y - 14), color, 12, 10);
                }
        }
        if (compare && model.InputReference is { } lap)
            Text(dc, $"Session best here   BRAKE {lap.Brake:P0}   GAS {lap.Throttle:P0}", x, bottom + 5, Theme.Muted, w - 34, 10);
    }
    void Timing(DrawingContext dc, Frame f, double w, double h, bool relative)
    {
        if (relative && f.Player == null) { Lines(dc, w, "Player car unavailable."); return; }
        var places = f.Cars.Where(x => x.Place > 0).OrderBy(x => x.Place).ToArray();
        var classPlaces = places.GroupBy(c => c.Class, StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => g.Select((c, i) => (c.Id, P: i + 1))).ToLookup(x => x.Id, x => x.P);
        var rowHeight = config.FontSize + (model.Config.Compact ? 5 : 10);
        int rows = Math.Min(model.Config.Rows, Math.Max(0, (int)((h - 75) / rowHeight)));
        var p = f.Player;
        var data = places.Select(c => (Car: c, Delta: p == null ? null : Strategy.Relative(c, p, f.Length, model.Plan.Pace)));
        if (relative)
        {
            Text(dc, $"Ahead {Theme.Value(f.Ahead, "s")}   Behind {Theme.Value(f.Behind, "s")}   ·   Relative gap estimated", 14, 31, Theme.Muted, w - 28, 11);
            data = data.OrderBy(c => c.Car.Player ? -1 : Math.Abs(c.Delta ?? double.MaxValue)).Take(rows).OrderByDescending(c => c.Delta);
        }
        else if (model.Config.ClassSort) data = data.OrderBy(c => c.Car.Class).ThenBy(c => c.Car.Place);
        var fields = relative ? new[] { "POS", "CLASS", "DRIVER", "REL GAP", "LAST", "BEST", "PIT / FLAG" }
            : new[] { "POS", "CLASS", "DRIVER", "GAP", "INT", "LAP", "LAST", "BEST", "PIT" };
        var frac = relative ? new[] { .0, .09, .22, .53, .65, .77, .89, 1d }
            : new[] { .0, .08, .19, .43, .53, .62, .68, .78, .88, 1d };
        void Row(string[] cells, double y, Brush tint, Brush cls, double? size = null)
        {
            for (int j = 0; j < cells.Length; j++)
                Text(dc, cells[j], 13 + frac[j] * (w - 26), y, j == 1 ? cls : tint,
                    (frac[j + 1] - frac[j]) * (w - 26) - 3, size);
        }
        Row(fields, 49, Theme.Muted, Theme.Muted, 10);
        double y = 68;
        foreach (var item in data.Take(rows))
        {
            var c = item.Car;
            if (c.Player) dc.DrawRoundedRectangle(Stripe, null, new Rect(9, y - 1, w - 18, rowHeight), 4, 4);
            string number = System.Text.RegularExpressions.Regex.Match(c.Name, @"#\s*\d+").Value;
            string driver = string.IsNullOrEmpty(number) ? c.Driver : number + "  " + c.Driver;
            string RelativeGap() => c.Player ? "YOU" : Theme.Value(item.Delta, "s", "+0.0;-0.0;0.0");
            static string Gap(double s, int laps) => laps > 0 ? $"+{laps}L" : Theme.Value(s >= 0 && double.IsFinite(s) ? s : null, "s");
            var pos = $"{c.Place}/{classPlaces[c.Id].FirstOrDefault()}";
            Row(relative ? new[] { pos, c.Class, driver, RelativeGap(), Theme.Lap(c.Last), Theme.Lap(c.Best), (c.PitState + " " + c.Flag).Trim() }
                : new[] { pos, c.Class, driver, c.Place == 1 ? "LEAD" : Gap(c.Leader, c.LeaderLaps),
                    c.Place == 1 ? "—" : Gap(c.Interval, c.IntervalLaps), Math.Max(1, c.Lap + 1).ToString(), Theme.Lap(c.Last), Theme.Lap(c.Best), c.PitState },
                y, c.Player ? accent : Theme.Ink, Theme.Class(c.Class));
            y += rowHeight;
        }
    }
    void Tires(DrawingContext dc, Frame f, double w)
    {
        if (f.Tires.Count == 0) { Lines(dc, w, "Wheel telemetry unavailable."); return; }
        double y = 38;
        var p = model.Profile;
        foreach (var tire in f.Tires)
        {
            var abnormal = tire.Condition != "" || tire.Celsius >= Radio14.Hot(f,p,tire) - (tire.Compound.Contains("Soft", StringComparison.OrdinalIgnoreCase) ? 13 : 10);
            Text(dc, $"{tire.Wheel}   {Theme.Value(tire.Celsius, "°C", "0")}   {Theme.Value(tire.Kpa, " kPa", "0")}   " +
                $"{Theme.Value(tire.Wear * 100, "%", "0")} raw wear   {tire.Compound} {tire.Condition}", 14, y,
                tire.Celsius >= Radio14.Hot(f,p,tire) ? Theme.Brush("#FF5353") : abnormal ? Theme.Warning : Theme.Ink, w - 26);
            y += config.FontSize + 11;
        }
    }
    void Map(DrawingContext dc, Frame f, double w, double h)
    {
        var track = model.Geometry;
        if (track.Count < 20 || h < 75) { Lines(dc, w, "Record a clean lap to build this map.", "Pit lane is shown after a pit transit."); return; }
        double minX = track.Min(p => p.X), minZ = track.Min(p => p.Z);
        double s = Math.Min((w - 32) / Math.Max(1, track.Max(p => p.X) - minX), (h - 63) / Math.Max(1, track.Max(p => p.Z) - minZ));
        // Keep the track's North-up orientation independent of the player.
        Point P(double x, double z) => new(16 + (x - minX) * s, 41 + (z - minZ) * s);
        var pen = FrozenPen(Theme.Muted);
        for (int i = 0; i < track.Count; i++) dc.DrawLine(pen, P(track[i].X, track[i].Z), P(track[(i + 1) % track.Count].X, track[(i + 1) % track.Count].Z));
        if (model.PitGeometry.Count > 3)
        {
            var pp = FrozenPen(Theme.Warning);
            for (int i = 1; i < model.PitGeometry.Count; i++)
                dc.DrawLine(pp, P(model.PitGeometry[i - 1].X, model.PitGeometry[i - 1].Z), P(model.PitGeometry[i].X, model.PitGeometry[i].Z));
        }
        dc.DrawRectangle(Theme.Ink, null, new Rect(P(track[0].X, track[0].Z) - new Vector(3, 3), new Size(6, 6)));
        foreach (var car in f.Cars.OrderBy(c => c.Player).Where(c => double.IsFinite(c.X) && double.IsFinite(c.Z)))
            dc.DrawEllipse(car.Player ? Theme.Ink : Theme.Class(car.Class), null, P(car.X, car.Z), car.Player ? 5 : 3, car.Player ? 5 : 3);
    }
    void Radar(DrawingContext dc, Frame f, double w, double h)
    {
        if (f.Pose == null || h < 95) { Lines(dc, w, "Reliable vehicle pose unavailable."); return; }
        var center = new Point(w / 2, (h + 32) / 2);
        double radius = Math.Min(w - 30, h - 55) / 2;
        dc.DrawEllipse(null, Divider, center, radius, radius);
        dc.DrawEllipse(null, Divider, center, radius / 2, radius / 2);
        dc.DrawLine(Divider, center - new Vector(radius, 0), center + new Vector(radius, 0));
        dc.DrawLine(Divider, center - new Vector(0, radius), center + new Vector(0, radius));
        dc.DrawRoundedRectangle(accent, null, new Rect(center.X - 4, center.Y - 8, 8, 16), 2, 2);
        var range = model.Config.RadarRange;
        Text(dc, $"↑  {range:0} m", 13, 32, Theme.Muted, w - 25, 10);
        foreach (var c in f.Cars.Where(x => !x.Player))
        {
            if (Strategy.Radar(c, f.Pose, range) is not { } v) continue;
            var p = center + new Vector(v.Right * radius / range, -v.Ahead * radius / range);
            dc.DrawRoundedRectangle(Math.Abs(v.Ahead) < 5 && Math.Abs(v.Right) < 6 ? Theme.Warning : Theme.Class(c.Class),
                null, new Rect(p.X - 3, p.Y - 5, 6, 10), 2, 2);
        }
    }
}

