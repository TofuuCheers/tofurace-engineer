using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace TofuRace;
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--probe"))
        {
            using var lmu = new Lmu();
            var end = Stopwatch.StartNew();
            while (end.Elapsed.TotalSeconds < 30)
            {
                var f = lmu.Read();
                if (f?.Player != null)
                {
                    File.WriteAllText("probe.txt", $"{lmu.Status}\n{f.Source}, {f.Cars.Count} cars, {f.Model}, fuel {f.Fuel}, VE {f.Energy}, {f.Tires.Count} wheels, pose {f.Pose != null}");
                    return 0;
                }
                System.Threading.Thread.Sleep(100);
            }
            File.WriteAllText("probe.txt", lmu.Status);
            return 3;
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var smoke = args.Contains("--smoke");
        var window = new Dashboard(smoke, args.Contains("--capture"), args.FirstOrDefault(a => a.StartsWith("--game="))?.Substring(7));
        return app.Run(window);
    }
}
internal sealed partial class Dashboard : Window
{
    static readonly string[] Pages = { "Dashboard", "Overlays", "Telemetry", "Race Strategy", "Race Engineer", "Layout Editor", "Settings" };
    readonly DashboardModel model = new();
    readonly Dictionary<string, Overlay> overlays = new();
    readonly Dictionary<string, Button> navigation = new();
    readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
    readonly ContentControl page = new();
    readonly TextBlock status, shortcut;
    TextBlock? live;
    HwndSource? source;
    bool visible = true, editing;
    string selected = Pages[0];
    string selectedOverlay = Settings.Names[0];
    readonly EnglishVoice speech = new();
    readonly bool smoke, capture;
    string shownProfile = "";
    int ticks;
    readonly Process process = Process.GetCurrentProcess();
    TimeSpan lastCpu;
    DateTime lastPerf = DateTime.UtcNow;
    string performance = "";
    Settings C => model.Config;

    public Dashboard(bool smoke, bool capture, string? game = null)
    {
        this.smoke = smoke; this.capture = capture;
        if (smoke)
        {
            model.Config = new Settings();
            if (game != null && Simulators.Ids.Contains(game)) C.SwitchGame(game);
            model.SyncGame();
            foreach (var o in C.Overlays.Values) o.Enabled = false;
            C.Overlays["Relative"].Enabled = true;
            C.Overlays["Driver Inputs"].Enabled = true;
            model.SetMode(true);
        }
        Title = "TofuRace Engineer Personal";
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/TofuRace.ico"));
        Width = 1110; Height = 740; MinWidth = 790; MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Theme.Background; Foreground = Theme.Ink;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        FontFamily = new FontFamily("Segoe UI");
        DataContext = model;
        Resources.Add(typeof(Button), ButtonStyle());
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(231) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Content = grid;
        var sidebar = new DockPanel { Background = Theme.Panel, LastChildFill = true };
        grid.Children.Add(sidebar);
        var brand = new StackPanel { Margin = new Thickness(19, 24, 10, 25), Orientation = Orientation.Horizontal };
        var mark = new System.Windows.Shapes.Path { Fill = Theme.Accent,
            Data = Geometry.Parse("M1,2 L37,2 L32,9 L22,9 L11,30 L3,30 L14,9 L1,9 Z M31,13 L39,13 L30,30 L22,30 Z"),
            Width = 38, Height = 32, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        brand.Children.Add(mark);
        var words = new StackPanel();
        words.Children.Add(Label("TofuRace", 22, Theme.Ink, bold: true));
        words.Children.Add(Label("ENGINEER", 10, Theme.Accent, bold: true));
        brand.Children.Add(words);
        DockPanel.SetDock(brand, Dock.Top); sidebar.Children.Add(brand);
        var footer = Label("Developed by TofuCheers", 12, Theme.Muted);
        footer.Margin = new Thickness(22, 18, 8, 20); DockPanel.SetDock(footer, Dock.Bottom); sidebar.Children.Add(footer);
        var nav = new StackPanel { Margin = new Thickness(12, 0, 12, 0) };
        sidebar.Children.Add(nav);
        foreach (var p in Pages)
        {
            var b = Button(p, () => Navigate(p));
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Margin = new Thickness(0, 2, 0, 3);
            navigation[p] = b; nav.Children.Add(b);
        }
        var main = new DockPanel { Margin = new Thickness(27, 20, 27, 20) };
        Grid.SetColumn(main, 1); grid.Children.Add(main);
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 18) };
        DockPanel.SetDock(bar, Dock.Top); main.Children.Add(bar);
        shortcut = Label("", 12, Theme.Muted);
        DockPanel.SetDock(shortcut, Dock.Right); bar.Children.Add(shortcut);
        status = Label("", 14, Theme.Accent, bold: true);
        status.SetBinding(TextBlock.TextProperty, new Binding(nameof(DashboardModel.Status)));
        bar.Children.Add(status);
        main.Children.Add(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Navigate(selected);
        SourceInitialized += (_, _) =>
        {
            source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(Message);
            StartBindings();
        };
        Loaded += (_, _) => { SyncOverlays(); timer.Start(); };
        timer.Tick += (_, _) => Tick();
        Closed += (_, _) =>
        {
            timer.Stop();
            StopBindings();
            foreach (var o in overlays.Values) o.Close();
            if (!smoke) model.Save();
            model.Dispose();
            process.Dispose();
            speech.Dispose();
        };
        model.Speak = call => speech.Speak(C.VoiceId, call);
    }
    IntPtr Message(IntPtr hwnd, int message, IntPtr wparam, IntPtr lparam, ref bool handled)
    {
        if (message == 0x312 && hotkeys.TryGetValue(wparam.ToInt32(), out string? action))
        { RunBinding(action); handled = true; }
        return IntPtr.Zero;
    }
    void Tick()
    {
        model.Tick();
        if (shownProfile != C.ActiveProfile) { shownProfile = C.ActiveProfile; if (selected == "Race Strategy") Navigate(selected); }
        DateTime now = DateTime.UtcNow;
        var elapsed = (now - lastPerf).TotalSeconds;
        if (elapsed >= 1)
        {
            process.Refresh();
            var cpu = process.TotalProcessorTime;
            performance = $"{process.WorkingSet64 / 1048576} MiB RAM  ·  {(cpu - lastCpu).TotalSeconds / (elapsed * Environment.ProcessorCount):P1} CPU";
            lastCpu = cpu; lastPerf = now;
        }
        if (live != null)
        {
            var f = model.Frame;
            live.Text = selected switch
            {
                "Dashboard" => model.StatusDetail + "\n\n" + string.Join("\n", model.PlanLines()) + "\n\n" + performance,
                "Telemetry" => $"{model.StatusDetail}\n\nSource   {f?.Source ?? "Disconnected"}\n" +
                    $"Session   {f?.Session.ToString() ?? "—"}  ·  Phase   {f?.Phase.ToString() ?? "—"}\n" +
                    $"Clock   {Theme.Clock(f?.Clock ?? 0)}  ·  Track length   {Theme.Value(f?.Length, " m")}\n" +
                    string.Join("\n", model.FuelLines()) + "\n\n" + performance,
                "Race Strategy" => string.Join("\n", model.PlanLines().Concat(model.FuelLines()).Concat(model.StintLines())),
                "Race Engineer" => string.Join("\n", model.Messages.DefaultIfEmpty(model.Message)),
                "Settings" => model.Error,
                _ => ""
            };
        }
        if (!smoke || ++ticks < 10) return;
        try
        {
            if (model.Frame?.Source != "SIMULATION" || model.Frame.Cars.Count != 18 || !overlays["Driver Inputs"].IsVisible ||
                !overlays["Driver Inputs"].AllowsTransparency || !overlays["Driver Inputs"].Topmost ||
                !overlays["Driver Inputs"].IsVisible || model.DriverInputs.Current == null || model.DriverInputs.Trace.Length < 10)
                throw new InvalidOperationException("Dashboard smoke conditions failed");
            foreach (var destination in Pages) { Navigate(destination); UpdateLayout(); }
            captureAction = "Strategy Update";
            FinishCapture(new InputBinding(Device: 0, Button: 2));
            if (C.Bindings["Strategy Update"].Button != 2) throw new InvalidOperationException("Controller binding capture failed");
            captureAction = "Car Condition";
            FinishCapture(new InputBinding(Device: 0, Button: 2));
            if (captureAction == null || C.Bindings.ContainsKey("Car Condition")) throw new InvalidOperationException("Duplicate binding was accepted");
            CancelCapture("Cancelled");
            captureAction = "Car Condition";
            FinishCapture(new InputBinding(0x76, 3));
            if (C.Bindings["Car Condition"].Key != 0x76) throw new InvalidOperationException("Keyboard binding capture failed");
            RunBinding("Strategy Update");
            if (!model.Message.Contains("reserve") && !model.Message.Contains("consumption")) throw new InvalidOperationException("Radio binding did not dispatch");
            Navigate("Settings"); UpdateLayout();
            if (capture)
            {
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(this);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using var file = File.Create("dashboard-smoke.png"); png.Save(file);
            }
            var releaseStyle = overlays["Driver Inputs"].HasClickThroughStyle;
            editing = true; SyncOverlays();
            if (!releaseStyle || overlays["Driver Inputs"].HasClickThroughStyle)
                throw new InvalidOperationException("Click-through extended window style did not toggle");
            editing = false; visible = false; SyncOverlays();
            if (overlays["Driver Inputs"].IsVisible) throw new InvalidOperationException("Overlay failed to hide");
            var voiceCheck = speech.Options.Count == 0 ? "English female voice unavailable on this host"
                : speech.VerifySynthesis(System.IO.Path.GetFullPath("voice-smoke.wav"))
                    ? $"PASS synthesis to WAV using {speech.Options[0].Description}"
                    : throw new InvalidOperationException("Voice synthesis did not produce a WAV");
            File.WriteAllText("smoke.txt", C.Game + " PASS · WPF startup, simulation and input trace, transparent/topmost overlays, click-through style and visibility toggles, shutdown\n" +
                shortcut.Text + "\n" + voiceCheck);
            Application.Current.Shutdown(0);
        }
        catch (Exception ex)
        {
            File.WriteAllText("smoke.txt", ex.ToString()); Application.Current.Shutdown(2);
        }
    }
    void SyncOverlays()
    {
        foreach (var n in Settings.Names)
        {
            var cfg = C.Overlays[n];
            if (!Simulators.Supports(C.Game, n)) { if (overlays.TryGetValue(n, out var unsupported)) unsupported.Update(false, false); continue; }
            if (!overlays.TryGetValue(n, out var o))
            {
                if (!cfg.Enabled) continue;
                o = new Overlay(n, cfg, model, () => { if (!smoke) model.Save(); });
                overlays.Add(n, o);
            }
            o.Update(cfg.Enabled && (visible || editing), editing);
        }
    }
    void RebuildOverlays()
    {
        foreach (var o in overlays.Values) o.Close();
        overlays.Clear(); SyncOverlays();
    }
    void Navigate(string current)
    {
        if (captureAction != null) CancelCapture("Binding cancelled.");
        selected = current;
        foreach (var (name, b) in navigation)
        {
            b.Background = name == current ? Theme.Brush("#17446A") : Theme.Panel;
            b.Foreground = name == current ? Theme.Accent : Theme.Ink;
        }
        var host = new StackPanel { Margin = new Thickness(0, 0, 10, 12) };
        host.Children.Add(Label(current + " / " + C.Game, 31, Theme.Ink, bold: true));
        live = null;
        switch (current)
        {
            case "Dashboard":
                var opening = Section(host, "Session overview");
                live = Label("", 15, Theme.Ink, wrap: true); opening.Children.Add(live);
                var controls = Section(host, "Controls");
                Toggle(controls, "Simulation mode", model.SimulationRequested, model.SetMode);
                Toggle(controls, "Show overlays", visible, value => { visible = value; editing = false; SyncOverlays(); });
                controls.Children.Add(Button("Open layout editor", () => Navigate("Layout Editor")));
                break;
            case "Telemetry":
                var tele = Section(host, "Live data");
                live = Label("", 15, Theme.Ink, wrap: true); tele.Children.Add(live);
                Toggle(tele, "Record live snapshots locally (1 Hz)", C.Record, v => { C.Record = v; model.Save(); });
                break;
            case "Overlays":
                var list = Section(host, "Overlay manager");
                foreach (var n in Settings.Names.Where(n => Simulators.Supports(C.Game, n)))
                    Toggle(list, n, C.Overlays[n].Enabled, v => { C.Overlays[n].Enabled = v; model.Save(); SyncOverlays(); });
                var inputs = Section(host, "Driver Inputs");
                Select(inputs, "Display preset", new[] { "Race", "Practice" }, C.InputsPreset, v => { C.InputsPreset = v; model.Save(); });
                if (Simulators.Opponents(C.Game)) Toggle(inputs, "Show session-best pedal reference in Practice", C.CompareInputs, v => { C.CompareInputs = v; model.Save(); });
                Toggle(inputs, "Mark trail braking and throttle pickup (Practice)", C.PedalMarkers, v => { C.PedalMarkers = v; model.Save(); });
                var timing = Section(host, "Telemetry capabilities");
                timing.Children.Add(Label(Simulators.Help(C.Game), 13, Theme.Muted, wrap: true));
                if (Simulators.Opponents(C.Game))
                {
                Number(timing, "Maximum timing rows", C.Rows, 3, 30, d => C.Rows = (int)d);
                Toggle(timing, "Compact rows", C.Compact, v => { C.Compact = v; model.Save(); });
                Toggle(timing, "Group standings by class", C.ClassSort, v => { C.ClassSort = v; model.Save(); });
                }
                if (C.Game == "LMU") { Number(timing, "Radar range (m)", C.RadarRange, 5, 120, v => C.RadarRange = v);
                Toggle(timing, "Play a sound for nearby cars", C.RadarSound, v => { C.RadarSound = v; model.Save(); }); }
                break;
            case "Race Strategy": StrategyPage(host); break;
            case "Race Engineer":
                var eng = Section(host, "Local engineer");
                Toggle(eng, "Speak with an English female voice", C.Speech, v => { C.Speech = v; model.Save(); });
                Select(eng, "Voice-call preset", new[] { "Race", "Engineer" }, C.VoicePreset, v => { C.VoicePreset = v; model.Save(); });
                if (C.Game == "LMU") Toggle(eng, "Approximate track-edge advisory (Engineer preset)", C.TrackEdgeAdvice, v => { C.TrackEdgeAdvice = v; model.Save(); });
                if (speech.Options.Count == 0)
                    eng.Children.Add(Label("Install a female English desktop voice in Windows to enable speech. Text alerts remain available.", 12, Theme.Warning, wrap: true));
                else
                {
                    var currentVoice = speech.Options.FirstOrDefault(v => v.Id == C.VoiceId) ?? speech.Options[0];
                    Select(eng, "English female voice", speech.Options.Select(v => v.Description).Distinct(), currentVoice.Description,
                        v => { C.VoiceId = speech.Options.First(x => x.Description == v).Id; model.Save(); });
                    var status = Label("", 12, Theme.Warning, wrap: true);
                    eng.Children.Add(Button("Preview voice", () =>
                    {
                        speech.Speak(C.VoiceId, new("preview", "Radio check. You're clear to leave the pits.", 3), preview: true);
                        status.Text = speech.Error;
                    }));
                    eng.Children.Add(status);
                }
                Number(eng, "Minimum seconds between alerts", C.Cooldown, 3, 300, v => C.Cooldown = v);
                eng.Children.Add(Label("Overheat calls once per incident, after 8 seconds. Rearms 5 degrees below the limit.", 12, Theme.Muted, wrap: true));
                
                var radio = Section(host, "Radio requests");
                var buttons = new WrapPanel(); radio.Children.Add(buttons);
                foreach(var request in new[]{"Radio Check", "Strategy Update", "Car Condition", "Repeat last call", "Got it, boxing", "Quiet for a lap"})
                    buttons.Children.Add(Button(request, () => model.Radio(request)));
                Toggle(radio, "Detailed Radio Check", C.DetailedRadio, v => { C.DetailedRadio = v; model.Save(); });
                Toggle(radio, "Light banter", C.Banter, v => { C.Banter = v; model.Save(); });
                Select(radio, "Engineer personality", new[]{"Calm", "Friendly", "Tough Love"}, C.EngineerStyle, v => { C.EngineerStyle = v; model.Save(); });
                radio.Children.Add(Button("Configure key bindings", () => Navigate("Settings")));
                var replay = Section(host, "Radio timeline");
                var entries = new ComboBox { MaxDropDownHeight = 360 };
                replay.Children.Add(entries);
                replay.Children.Add(Button("Refresh timeline", () => entries.ItemsSource = model.Timeline.ToArray()));
                replay.Children.Add(Button("Replay recorded call", () => { if (entries.SelectedItem is string entry) model.ReplayRadio(entry); }));
                entries.ItemsSource = model.Timeline.ToArray();
                var log = Section(host, "Recent messages");
                live = Label("", 14, Theme.Ink, wrap: true); log.Children.Add(live);
                break;
            case "Layout Editor": LayoutPage(host); break;
            case "Settings":
                BindingsPage(host);
                var settings = Section(host, "Simulator workspace");
                Select(settings, "Game", Simulators.Ids.Select(Simulators.Name), Simulators.Name(C.Game), v =>
                { C.SwitchGame(Simulators.Ids.First(id => Simulators.Name(id) == v)); model.SyncGame(); model.Save(); selectedOverlay = "Driver Inputs"; RebuildOverlays(); Navigate(selected); });
                settings.Children.Add(Label(Simulators.Help(C.Game) + " Profiles, plans and layouts are saved separately for each game.", 13, Theme.Muted, wrap: true));
                settings.Children.Add(Button("Import settings", () => Transfer(false)));
                settings.Children.Add(Button("Export settings", () => Transfer(true)));
                settings.Children.Add(Label(Settings.Folder, 12, Theme.Muted, wrap: true));
                live = Label("", 13, Theme.Warning, wrap: true); settings.Children.Add(live);
                break;
        }
        page.Content = host;
    }
    void StrategyPage(StackPanel host)
    {
        var s = Section(host, "Current plan");
        live = Label(string.Join("\n", model.PlanLines().Concat(model.FuelLines())), 15, Theme.Ink, wrap: true); s.Children.Add(live);
        var plan = Section(host, "Planner inputs");
        Toggle(plan, "Use live race clock when available", C.UseLiveClock, v => { C.UseLiveClock = v; model.Save(); });
        var durations = new WrapPanel(); plan.Children.Add(durations);
        foreach (int min in new[] { 30, 60, 90, 120, 360 })
            durations.Children.Add(Button($"{min} min", () => { C.Minutes = min; model.Save(); Navigate(selected); }));
        Number(plan, "Manual duration (minutes)", C.Minutes, 1, 1440, d => C.Minutes = d);
        Number(plan, $"Manual fuel ({model.FuelUnit}, −1 = unavailable)", C.ManualFuel, -1, 2000, d => C.ManualFuel = d);
        if (model.UsesEnergy) Number(plan, "Manual energy (%, −1 = unavailable)", C.ManualEnergy, -1, 100, d => C.ManualEnergy = d);
        var presets = new WrapPanel(); plan.Children.Add(presets);
        foreach (var (name, reserve) in new[] { ("Conservative", 1.5), ("Balanced", .75), ("Aggressive", .25) })
            presets.Children.Add(Button(name, () => { C.Reserve = reserve; model.Save(); Navigate(selected); }));
        Number(plan, "Reserve (laps)", C.Reserve, 0, 8, d => C.Reserve = d);
        Number(plan, "Base pit loss (s/stop)", C.PitLoss, 0, 600, d => C.PitLoss = d);
        Number(plan, "Four-tire service allowance (s)", C.TireLoss, 0, 300, d => C.TireLoss = d);
        Select(plan, "Tire plan", new[] { "Keep tires", "Two tires", "Four tires" }, C.TirePlan, v => { C.TirePlan = v; model.Save(); });
        var profiles = Section(host, "Car profile estimates");
        Toggle(profiles, "Automatically detect my car", C.AutoCar, v => { C.AutoCar = v; model.Save(); });
        profiles.Children.Add(Label("Detected: " + (model.Frame?.Model ?? "waiting for live telemetry") + " / " + model.Profile.Class, 13, Theme.Muted, wrap: true));
        Select(profiles, "Active profile", C.Profiles.Keys.OrderBy(x => x), C.ActiveProfile, v => { C.ActiveProfile = v; C.AutoCar = false; model.Save(); Navigate(selected); });
        TextEntry(profiles, "New profile name", "", v =>
        {
            if (v.Trim().Length == 0) return;
            C.AutoCar = false; C.ActiveProfile = v.Trim(); C.Profiles.TryAdd(C.ActiveProfile, new Profile()); model.Save(); Navigate(selected);
        });
        var profileName = C.ActiveProfile;
        void ProfileEdit(Func<Profile, Profile> edit) => C.Profiles[profileName] = edit(C.Profiles[profileName]);
        var p = model.Profile;
        Toggle(profiles, "Use LMU class temperature presets", p.AutoTemps, v => { ProfileEdit(p => p with { AutoTemps = v }); model.Save(); });
        Select(profiles, "Tire compound override", new[]{"Auto", "Dry", "Soft", "Medium", "Hard", "Wet"}, p.Compound, v => { ProfileEdit(p => p with { Compound = v }); model.Save(); });
        Select(profiles, "Car class", Simulators.Classes(C.Game).Append(p.Class).Distinct(), p.Class, v => { ProfileEdit(p => p with { Class = v }); model.Save(); Navigate(selected); });
        Number(profiles, "Reference lap time (s)", p.Pace, 20, 1200, d => ProfileEdit(v => v with { Pace = d }));
        Number(profiles, $"Fallback fuel use ({model.FuelUnit}/lap)", p.FuelPerLap, 0, 100, d => ProfileEdit(v => v with { FuelPerLap = d }));
        if (model.UsesEnergy) Number(profiles, "Fallback VE use (%/lap)", p.EnergyPerLap, 0, 100, d => ProfileEdit(v => v with { EnergyPerLap = d }));
        Number(profiles, $"Fallback fuel capacity ({model.FuelUnit})", p.Tank, 0, 2000, d => ProfileEdit(v => v with { Tank = d }));
        Number(profiles, "Cold tire threshold (°C)", p.LowTemp, 0, 180, d => ProfileEdit(v => v with { LowTemp = Math.Min(d, v.HighTemp) }));
        Number(profiles, "Hot tire threshold (°C)", p.HighTemp, 0, 220, d => ProfileEdit(v => v with { HighTemp = Math.Max(d, v.LowTemp) }));
        var profileCard = host.Children[3];
        host.Children.RemoveAt(3); host.Children.Insert(2, profileCard);
    }
    void LayoutPage(StackPanel host)
    {
        var layout = Section(host, "On-screen layout");
        Toggle(layout, "Edit mode · drag overlays and resize from the bottom right", editing, v => { editing = v; SyncOverlays(); });
        layout.Children.Add(Label("Enable an overlay in Overlay Manager before placing it. Drag across monitors to move it.", 13, Theme.Muted, wrap: true));
        var item = Section(host, "Overlay appearance");
        Select(item, "Overlay", Settings.Names.Where(n => Simulators.Supports(C.Game, n)),  selectedOverlay, v => { selectedOverlay = v; Navigate(selected); });
        var cfg = C.Overlays[selectedOverlay];
        void Apply() => SyncOverlays();
        Toggle(item, "Always on top", cfg.Topmost, v => { cfg.Topmost = v; model.Save(); Apply(); });
        Number(item, "Opacity (0.1–1)", cfg.Opacity, .1, 1, d => { cfg.Opacity = d; Apply(); });
        Number(item, "Scale (0.5–2)", cfg.Scale, .5, 2, d => { cfg.Scale = d; Apply(); });
        Number(item, "Font size", cfg.FontSize, 9, 30, d => { cfg.FontSize = d; Apply(); });
        Number(item, "Refresh rate (Hz)", cfg.Refresh, 2, 20, d => { cfg.Refresh = (int)d; Apply(); });
        Select(item, "Font", Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(x => x), cfg.Font,
            v => { cfg.Font = v; model.Save(); Apply(); });
        TextEntry(item, "Accent color (#RRGGBB)", cfg.Accent, v => { cfg.Accent = v; model.Save(); Apply(); });
        var presets = Section(host, "Layout presets");
        TextEntry(presets, "Save current layout as", "", v =>
        {
            if (v.Trim().Length == 0) return;
            C.Layouts[v.Trim()] = C.Overlays.ToDictionary(x => x.Key, x => x.Value.Clone()); model.Save(); Navigate(selected);
        });
        Select(presets, "Load layout", new[] { "Factory layout" }.Concat(C.Layouts.Keys), "", v =>
        {
            C.Overlays = v == "Factory layout" ? Settings.Defaults() : C.Layouts[v].ToDictionary(x => x.Key, x => x.Value.Clone());
            foreach (var (n, defaultOverlay) in Settings.Defaults()) if (!C.Overlays.ContainsKey(n)) C.Overlays[n] = defaultOverlay;
            model.Save(); RebuildOverlays(); Navigate(selected);
        });
    }
    void Transfer(bool export)
    {
        try
        {
            if (export)
            {
                var d = new SaveFileDialog { Filter = "JSON configuration|*.json", FileName = "tofurace-layout.json" };
                if (d.ShowDialog(this) == true) C.Save(d.FileName);
            }
            else
            {
                var d = new OpenFileDialog { Filter = "JSON configuration|*.json" };
                if (d.ShowDialog(this) != true) return;
                model.Config = Settings.Read(d.FileName); model.SyncGame(); ApplyBindings(); model.Save(); RebuildOverlays(); Navigate(selected);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException) { model.Report(ex); }
    }
    static TextBlock Label(string text, double size, Brush brush, bool bold = false, bool wrap = false) => new()
    {
        Text = text, FontSize = size, Foreground = brush, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap
    };
    static StackPanel Section(StackPanel host, string title)
    {
        var section = new StackPanel();
        host.Children.Add(new Border { CornerRadius = new CornerRadius(12), Background = Theme.Panel,
            Margin = new Thickness(0, 13, 0, 0), Padding = new Thickness(17, 14, 17, 15), Child = section });
        var label = Label(title, 17, Theme.Accent, bold: true); label.Margin = new Thickness(0, 0, 0, 10); section.Children.Add(label);
        return section;
    }
    static Button Button(string name, Action click)
    {
        var b = new Button { Content = name, Margin = new Thickness(0, 4, 8, 4), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += (_, _) => click(); return b;
    }
    static Style ButtonStyle()
    {
        var s = new Style(typeof(Button));
        s.Setters.Add(new Setter(Control.BackgroundProperty, Theme.Brush("#20334D")));
        s.Setters.Add(new Setter(Control.ForegroundProperty, Theme.Ink));
        s.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(13, 7, 13, 7)));
        s.Setters.Add(new Setter(Control.FontSizeProperty, 14d));
        s.Setters.Add(new Setter(Control.CursorProperty, System.Windows.Input.Cursors.Hand));
        var tpl = new ControlTemplate(typeof(Button));
        var b = new FrameworkElementFactory(typeof(Border), "Shape");
        b.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        b.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        b.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
        var c = new FrameworkElementFactory(typeof(ContentPresenter));
        b.AppendChild(c); tpl.VisualTree = b;
        var trigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        trigger.Setters.Add(new Setter(Border.BackgroundProperty, Theme.Brush("#28527A"), "Shape"));
        tpl.Triggers.Add(trigger); s.Setters.Add(new Setter(Control.TemplateProperty, tpl));
        return s;
    }
    static void Toggle(StackPanel parent, string name, bool value, Action<bool> changed)
    {
        var box = new CheckBox { Content = name, IsChecked = value, Foreground = Theme.Ink, Margin = new Thickness(0, 5, 0, 7) };
        box.Checked += (_, _) => changed(true); box.Unchecked += (_, _) => changed(false);
        parent.Children.Add(box);
    }
    static DockPanel FormRow(StackPanel p, string name)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4), LastChildFill = true };
        var l = Label(name, 13, Theme.Muted);
        l.Width = 235; l.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(l); p.Children.Add(row); return row;
    }
    void Number(StackPanel parent, string name, double value, double min, double max, Action<double> apply)
    {
        var row = FormRow(parent, name);
        var field = Field(value.ToString("0.##", CultureInfo.CurrentCulture)); row.Children.Add(field);
        void Commit()
        {
            if (!double.TryParse(field.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) || !double.IsFinite(v)) v = value;
            v = Math.Clamp(v, min, max);
            field.Text = v.ToString("0.##", CultureInfo.CurrentCulture);
            if (value == v) return;
            value = v; apply(v); model.Save();
        }
        field.LostKeyboardFocus += (_, _) => Commit();
        field.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { Commit(); e.Handled = true; } };
    }
    static TextBox Field(string value) => new() { Text = value, Foreground = Theme.Ink, Background = Theme.Background,
        BorderBrush = Theme.Brush("#355574"), Padding = new Thickness(6), Width = 160, HorizontalAlignment = HorizontalAlignment.Left };
    static void TextEntry(StackPanel p, string name, string value, Action<string> apply)
    {
        var row = FormRow(p, name);
        var field = Field(value);
        var wrapper = new WrapPanel();
        wrapper.Children.Add(field); wrapper.Children.Add(Button("Apply", () => apply(field.Text)));
        row.Children.Add(wrapper);
        field.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) apply(field.Text); };
    }
    static void Select(StackPanel p, string name, IEnumerable<string> options, string value, Action<string> change)
    {
        var row = FormRow(p, name);
        var box = new ComboBox { ItemsSource = options.ToArray(), SelectedItem = value, Width = 195, HorizontalAlignment = HorizontalAlignment.Left };
        row.Children.Add(box);
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is string s) change(s); };
    }
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}


