using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace TofuRace;
public sealed class DashboardModel : INotifyPropertyChanged, IDisposable
{
    public event PropertyChangedEventHandler? PropertyChanged;
    readonly Connection connection = new();
    readonly Spotter spotter = new();
    readonly TireEngineer tireEngineer = new();
    PitRadio pitRadio = new();
    StintReview stint = new();
    bool? lastCanWait;
    bool boxing;
    readonly Queue<(DateTime Time, VoiceCall Call)> radioHistory = new();
    public IEnumerable<string> Timeline => radioHistory.Reverse().Select(e => $"{e.Time:HH:mm:ss}  {e.Call.Text}");
    long lastBanter;
    public bool UsesEnergy => Config.Game == "LMU" && Profile.Class == "Hypercar";
    public string FuelUnit => Config.Game == "ACC" ? "units" : "L";
    readonly LapInputs lapInputs = new();
    readonly Dictionary<string, long> warned = new();
    readonly Queue<string> notices = new();
    readonly SortedDictionary<int, PointXZ> lap = new();
    readonly List<PointXZ> pit = new();
    readonly Channel<Frame> recordings = Channel.CreateBounded<Frame>(new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    readonly Task writer;
    string trackKey = "";
    int recordedLap = -1;
    bool validLap, inPit, priorPitWindow, near, disposed;
    long lastRecord, lastNotice, lastRadar;
    readonly Stopwatch uptime = Stopwatch.StartNew();
    public Action<VoiceCall>? Speak { get; set; }
    public Settings Config { get; set; }
    public Frame? Frame { get; private set; }
    public Plan Plan { get; private set; } = Strategy.Calculate(0, 71, 0, 0, 0, null, 0, 0, null, 0);
    public string Status { get; private set; } = "Waiting for LMU";
    public string StatusDetail { get; private set; } = "";
    public string Message { get; private set; } = "Listening for race events";
    public string LastMessageTime { get; private set; } = "";
    public IEnumerable<string> Messages => notices.Reverse();
    public string Error { get; private set; } = "";
    public bool SimulationRequested => connection.Demo;
    public (DriverInput? Current, InputSample[] Trace) DriverInputs
    {
        get
        {
            var state = connection.Latest;
            return state.Frame is { } f && f.Game == Config.Game && ((f.Source == "SIMULATION") == connection.Demo)
                ? (f.Inputs, state.Inputs ?? Array.Empty<InputSample>()) : (null, Array.Empty<InputSample>());
        }
    }
    public DriverInput? InputReference => lapInputs.Reference;
    public Profile Profile => Config.Profiles.GetValueOrDefault(Config.ActiveProfile) ?? new();
    public IReadOnlyList<PointXZ> Geometry { get; private set; } = Array.Empty<PointXZ>();
    public IReadOnlyList<PointXZ> PitGeometry { get; private set; } = Array.Empty<PointXZ>();
    public record PointXZ(double X, double Z);
    record TrackData(PointXZ[] Lap, PointXZ[] Pit);
    double fuelRate, energyRate;
    string fuelRateSource = "", energyRateSource = "";
    double? fuel, energy;
    public DashboardModel()
    {
        Config = new Settings();
        try { if (File.Exists(Settings.DefaultPath)) Config = Settings.Read(Settings.DefaultPath); }
        catch (Exception e) { Report(e); }
        connection.Game = Config.Game;
        writer = Task.Run(WriteRecording);
    }
    public void SyncGame()
    {
        connection.Game = Config.Game; Frame = null; pitRadio = new(); stint = new(); lastCanWait = null; boxing = false;
        Geometry = PitGeometry = Array.Empty<PointXZ>(); trackKey = "";
        warned.Clear(); notices.Clear(); spotter.Reset(); lapInputs.Clear(); tireEngineer.Reset();
        priorPitWindow = near = false; Message = "Listening for race events";
    }
    public void SetMode(bool simulated)
    {
        if (simulated == connection.Demo) return;
        connection.Demo = simulated;
        Frame = null; Geometry = PitGeometry = Array.Empty<PointXZ>(); trackKey = "";
        warned.Clear(); notices.Clear(); Message = "Listening for race events"; LastMessageTime = "";
        priorPitWindow = near = false;
        spotter.Reset(); lapInputs.Clear(); tireEngineer.Reset();
    }
    public void Save()
    {
        try { Config.Save(Settings.DefaultPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Report(ex); }
    }
    public void Report(Exception ex)
    {
        Error = ex.Message;
        try
        {
            Directory.CreateDirectory(Settings.Folder);
            var file = Path.Combine(Settings.Folder, "application.log");
            if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Move(file, file + ".old", true);
            File.AppendAllText(file, $"{DateTimeOffset.Now:O} {ex}\n");
        }
        catch (Exception log) when (log is IOException or UnauthorizedAccessException) { }
    }
    public void Tick()
    {
        var state = connection.Latest;
        Frame = state.Frame is { } candidate && candidate.Game == Config.Game && ((candidate.Source == "SIMULATION") == connection.Demo) ? candidate : null;
        Status = connection.Demo && Frame == null ? "SIMULATION · starting" : state.Status;
        var f = Frame;
        var p = f?.Player;
        if (f != null && f.Source != "SIMULATION" && Config.AutoCar)
        { var old = Config.ActiveProfile; Simulators.ApplyCar(Config, f); if (old != Config.ActiveProfile) Save(); }
        fuel = f?.Fuel ?? (Config.ManualFuel >= 0 ? Config.ManualFuel : null);
        energy = UsesEnergy ? f?.Energy ?? (Config.ManualEnergy >= 0 ? Config.ManualEnergy : null) : null;
        fuelRate = f == null || state.FuelRate <= 0 ? Profile.FuelPerLap : state.FuelRate;
        energyRate = f == null || state.EnergyRate <= 0 ? Profile.EnergyPerLap : state.EnergyRate;
        fuelRateSource = f != null && state.FuelRate > 0 ? "measured rolling" : "profile estimate";
        energyRateSource = f != null && state.EnergyRate > 0 ? "measured rolling" : "profile estimate";
        if (f?.Source == "SIMULATION")
        {
            if (state.FuelRate <= 0) { fuelRate = 2.4; fuelRateSource = "simulation"; }
            if (state.EnergyRate <= 0) { energyRate = 3.8; energyRateSource = "simulation"; }
        }
        var pace = p?.Last is > 20 and < 1200 ? p.Last : Profile.Pace;
        double progress = f?.LapProgress ?? (p != null && f!.Length > 0 && !p.Pit && double.IsFinite(p.Distance) ? Math.Clamp(p.Distance / f.Length, 0, .999) : 0);
        var remain = (Config.UseLiveClock ? f?.Remaining : null) ?? Config.Minutes * 60;
        var loss = Config.PitLoss + Config.TireLoss * (Config.TirePlan == "Four tires" ? 1 : Config.TirePlan == "Two tires" ? .5 : 0);
        Plan = Strategy.Calculate(remain, pace, progress, Config.Reserve, loss, fuel, fuelRate, f?.Capacity ?? Profile.Tank, energy, energyRate);
        StatusDetail = f == null ? Simulators.Help(Config.Game) : $"{f.Track}  ·  {f.Cars.Count} cars  ·  {f.Model}";
        if (f != null)
        {
            UpdateMap(f);
            lapInputs.Update(f);
            var calls = spotter.Update(f, Config.TrackEdgeAdvice);
            var call = calls.Where(c => (Config.VoicePreset != "Race" && !stint.Quiet) || c.Priority >= 2)
                .OrderByDescending(c => c.Priority).FirstOrDefault();
            var review = stint.Update(f, Config.EngineerStyle, Config.Banter && uptime.ElapsedMilliseconds - lastBanter >= 600000, calls.Any(c => c.Priority >= 3));
            var pitBriefing = pitRadio.Update(f, Profile, Plan);
            if (p?.Pit == true) { boxing = false; lastCanWait = null; }
            bool? canWait = Plan.PitClose is double close ? close >= 2 - Math.Clamp(progress, 0, 1) : null;
            if (p?.Pit == false && f.Session is >=10 and <=13 && f.Phase == 5)
            {
                if (lastCanWait == true && canWait == false)
                    pitBriefing = new("strategy-change", "Change of plan. Box this lap. We're tight on reserve.", 2);
                lastCanWait = canWait;
            }
            if (p?.Pit == false && pitBriefing == null && canWait == true && Plan.PitClose <= 2 && !boxing && call == null && review == null && Config.VoicePreset != "Race" && !stint.Quiet)
            {
                if (Warn("pit-compare", "We're inside the pit window. We can do one more lap with the planned reserve.", 1, true))
                    call = new("handled", "", 1);
            }
            if (canWait == null) warned.Remove("pit-compare");
            if (review?.Priority >= 2 && (call == null || review.Priority > call.Priority)) call = review;
            if (call == null && pitBriefing != null && (!stint.Quiet || pitBriefing.Priority >= 2) && (Config.VoicePreset != "Race" || pitBriefing.Priority >= 2))
                call = pitBriefing.Key == "pit-briefing" && p?.Pit == true && stint.Laps.FirstOrDefault(l => l.Note == "") is {} lastLap
                    ? pitBriefing with { Text = pitBriefing.Text + $" Last clean lap was {lastLap.Seconds:0.0} seconds." } : pitBriefing;
            if (call == null && !stint.Quiet && Config.VoicePreset != "Race") call = review;
            if (call == null && !calls.Any(c => c.Priority >= 2) && Config.Banter && Config.VoicePreset != "Race" && !stint.Quiet && !boxing && p?.Pit == false && f.Phase == 5 && !f.LocalYellow && f.Inputs?.Brake < .15 && stint.Pace != null && uptime.ElapsedMilliseconds - lastBanter >= 600000)
            {
                lastBanter = uptime.ElapsedMilliseconds;
                call = new("banter", "Nice rhythm. You're making my job suspiciously easy.", 1);
            }
            if (call != null && call.Key != "handled")
            {
                if (call.Text.Contains("pirouette")) lastBanter = uptime.ElapsedMilliseconds;
                Announce(call);
            }
            if (call == null)
            {
                var tireCall = tireEngineer.Update(f, Profile, Config.TireWarmup, Config.TireRepeat, Config.Cooldown);
                if (tireCall != null && (Config.VoicePreset != "Race" || tireCall.Priority >= 2)) { Announce(tireCall); lastNotice = uptime.ElapsedMilliseconds; }
                else if (f.Player != null && f.Phase == 5) Engineer(f);
            }
            if (Config.Record && f.Source != "SIMULATION" && uptime.ElapsedMilliseconds - lastRecord >= 1000)
            {
                lastRecord = uptime.ElapsedMilliseconds;
                recordings.Writer.TryWrite(f);
            }
        }
        else { validLap = false; inPit = false; spotter.Reset(); lastCanWait = null; }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
    }
    async Task WriteRecording()
    {
        StreamWriter? file = null;
        try
        {
            await foreach (var f in recordings.Reader.ReadAllAsync())
            {
                if (file == null)
                {
                    Directory.CreateDirectory(Settings.Folder);
                    file = new StreamWriter(Path.Combine(Settings.Folder, $"telemetry-{DateTime.Now:yyyyMMdd-HHmmss-fff}.jsonl"));
                    file.AutoFlush = true;
                }
                await file.WriteLineAsync(JsonSerializer.Serialize(f, new JsonSerializerOptions
                    { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Report(ex); }
        finally { file?.Dispose(); }
    }
    void UpdateMap(Frame f)
    {
        string key = f.Game + "|" + f.Source + "|" + f.Track + "|" + Math.Round(f.Length);
        if (key != trackKey)
        {
            trackKey = key; recordedLap = -1; validLap = inPit = false; lap.Clear(); pit.Clear();
            Geometry = PitGeometry = Array.Empty<PointXZ>();
            if (f.Source == "SIMULATION")
            {
                Geometry = Enumerable.Range(0, 160).Select(i => new PointXZ(650 * Math.Sin(i * Math.Tau / 160), 650 * Math.Cos(i * Math.Tau / 160))).ToArray();
                return;
            }
            try
            {
                if (File.Exists(MapPath()))
                {
                    var loaded = JsonSerializer.Deserialize<TrackData>(File.ReadAllText(MapPath()));
                    if (loaded is { Lap.Length: >= 20 }) { Geometry = loaded.Lap; PitGeometry = loaded.Pit; }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { Report(e); }
        }
        if (f.Source == "SIMULATION" || f.Player is not { } car || !double.IsFinite(car.X) || !double.IsFinite(car.Z) || f.Length <= 0 || f.Phase != 5) return;
        var point = new PointXZ(car.X, car.Z);
        var d = car.Distance / f.Length;
        if (car.Lap != recordedLap)
        {
            if (car.Lap == recordedLap + 1 && validLap && lap.Count >= 36 && lap.First().Key < 15 && lap.Last().Key > 220 &&
                Distance(lap.First().Value, lap.Last().Value) < Math.Max(200, f.Length * .045))
            {
                Geometry = lap.Values.ToArray(); SaveMap();
            }
            validLap = recordedLap >= 0 && car.Lap == recordedLap + 1 && !car.Pit && d is >= 0 and < .15;
            recordedLap = car.Lap; lap.Clear();
        }
        validLap &= !car.Pit;
        if (validLap && d is >= 0 and < 1) lap.TryAdd((int)(d * 240), point);
        if (car.Pit)
        {
            if (!inPit) pit.Clear();
            if (pit.Count < 1500 && (pit.Count == 0 || Distance(pit[^1], point) >= 4)) pit.Add(point);
        }
        if (inPit && !car.Pit && pit.Count >= 6 && Geometry.Count >= 20) { PitGeometry = pit.ToArray(); SaveMap(); }
        inPit = car.Pit;
    }
    static double Distance(PointXZ a, PointXZ b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Z - b.Z, 2));
    string MapPath() => Path.Combine(Settings.Folder, "tracks", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trackKey)))[..20] + ".json");
    void SaveMap()
    {
        try
        {
            var path = MapPath(); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(new TrackData(Geometry.ToArray(), PitGeometry.ToArray())));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Report(ex); }
    }
    void Engineer(Frame f)
    {
        var now = uptime.ElapsedMilliseconds;
        var p = f.Player!;
        bool close = !p.Pit && f.Pose != null && f.Cars.Any(c => !c.Player && !c.Pit && Strategy.Radar(c, f.Pose, 10) is { } r &&
            Math.Abs(r.Ahead) < 7 && Math.Abs(r.Right) < 5);
        if (close && !near && Config.RadarSound && now - lastRadar > 2500)
        {
            System.Media.SystemSounds.Asterisk.Play(); lastRadar = now;
        }
        near = close;
        bool window = Plan.PitClose is not null;
        bool changed = window != priorPitWindow;
        priorPitWindow = window;
        if (p.Pit || p.Lap < 0) return;
        if (f.Session is >= 10 and <= 13 && f.Energy != null && Plan.Energy is { Laps: <= 1, Balance: < 0 } &&
            Plan.PitClose is <= 1 && Warn("critical-energy", "Box this lap. Energy is critical.", 3, true)) return;
        if (!window) { warned.Remove("open"); warned.Remove("approach"); warned.Remove("critical-energy"); }
        if (now - lastNotice < Config.Cooldown * 1000) return;
        if (f.Session is < 10 or > 13)
        {
            
            return;
        }
        if (Plan.PitOpen is <= .12 && Warn("open", "Pit window is open.", 2, true)) return;
        if (Plan.PitOpen is > .12 and <= 1 && Warn("approach", "Approaching the pit window.", 2, true)) return;
        if (changed && Warn("recalculate", "Strategy recalculated. Check the pit plan.")) return;
        if (Plan.Energy?.Balance < 0 && Warn("finish", "Estimated virtual energy is insufficient to finish.")) return;
        if (Profile.EnergyPerLap > 0 && energyRate > Profile.EnergyPerLap * 1.07 &&
            Warn("target", "Energy use is high. Lift and coast into the next braking zone.")) return;
        
    }
    bool Warn(string key, string text, int priority = 1, bool once = false)
    {
        if ((boxing || stint.Quiet) && priority < 3) return false;
        if (Config.VoicePreset == "Race" && priority < 2) return false;
        var now = uptime.ElapsedMilliseconds;
        if (warned.TryGetValue(key, out var time) && (once || now - time < Config.Cooldown * 3000)) return false;
        warned[key] = lastNotice = now;
        Announce(new VoiceCall(key, text, priority));
        return true;
    }
    void Announce(VoiceCall call)
    {
        if (radioHistory.Count >= 50) radioHistory.Dequeue();
        radioHistory.Enqueue((DateTime.Now,call));
        Message = call.Text; LastMessageTime = DateTime.Now.ToString("HH:mm:ss");
        if (notices.Count == 15) notices.Dequeue();
        notices.Enqueue(LastMessageTime + "   " + call.Text);
        if (Config.Speech) Speak?.Invoke(call);
    }
    static bool? CanWaitAnotherLap(Frame frame, double reserveLaps)
    {
        double progress = frame.LapProgress ?? (frame.Length > 0 && frame.Player is {} car ? car.Distance/frame.Length : double.NaN);
        return double.IsFinite(progress) ? reserveLaps >= 2 - Math.Clamp(progress,0,1) : null;
    }
    public void ReplayRadio(string entry)
    {
        var match = radioHistory.Reverse().FirstOrDefault(e => $"{e.Time:HH:mm:ss}  {e.Call.Text}" == entry);
        if (match.Call != null && Config.Speech) Speak?.Invoke(new("radio-replay", $"Recorded call from {match.Time:HH:mm}. {match.Call.Text}", 1));
    }
    public void Radio(string request)
    {
        if (Frame is not { Player: {} player } frame) { Announce(new("radio-request", "I'm waiting for live car data.", 1)); return; }
        if (request == "Quiet for a lap") { stint.Quiet = true; Announce(new("radio-request", "Copy. Quiet for this lap.", 1)); return; }
        if (request == "Got it, boxing") { boxing = true; Announce(new("radio-request", "Copy. Watch the pit entry.", 1)); return; }
        string strategy = Plan.PitClose is double close
            ? CanWaitAnotherLap(frame, close) == false ? "I'd box this lap. Another lap would cut into our reserve." : $"We estimate about {close:0.0} laps before we reach the reserve."
            : Plan.Fuel != null && (!UsesEnergy || Plan.Energy != null) ? "The current estimate leaves enough in reserve to finish." : "I don't have enough consumption data for a full pit recommendation yet.";
        string condition = player.Damage switch { >0 => Radio14.Damage(player.Damage.Value), 0 => "No damage showing.", _ => "Damage data isn't available." };
        var hot = frame.Tires.Where(t => t.Celsius >= Radio14.Hot(frame, Profile, t)).Select(t=>t.Wheel).ToArray();
        if (hot.Length > 0) condition += " These tires are running hot: " + string.Join(", ", hot) + ".";
        else if (frame.Tires.Any(t=>t.Celsius != null)) condition += " The reported tire temperatures are below the hot limits.";
        string overview = stint.Pace is double pace ? $"Clean lap pace is around {pace:0.0} seconds." : "I'm still building a clean lap baseline.";
        string text = request switch
        {
            "Strategy Update" => strategy,
            "Car Condition" => condition,
            "Repeat last call" => "Here's the current strategy. " + strategy,
            _ => Config.DetailedRadio ? $"Alright, here's where we're at. {overview} {strategy} {condition}" : overview + " " + strategy
        };
        Announce(new("radio-request", text, 1));
    }
    public IEnumerable<string> StintLines()
    {
        yield return "STINT REVIEW  /  LAST FIVE LAPS";
        if (!stint.Laps.Any()) yield return "Waiting for a complete lap.";
        foreach(var lap in stint.Laps)
            yield return $"Lap {lap.Number}  {Theme.Clock(lap.Seconds)}  •  Fuel {lap.Fuel:0.00}  •  VE {lap.Energy:0.00}  •  Peak at line {lap.Temperature:0}°C  {lap.Note}";
        yield return "PIT PLANNER  /  PROJECTED MARGIN ABOVE RESERVE";
        if (Frame == null) yield break;
        string Margin(double? amount, double rate, double distance) => amount != null && rate > 0 ? $"{amount - rate * (Config.Reserve + distance):+0.00;-0.00;0.00}" : "—";
        var toLine = Frame.LapProgress ?? (Frame.Player is {} car && Frame.Length > 0 ? car.Distance/Frame.Length : double.NaN);
        if (Frame.Player?.Pit == true) toLine = 1;
        if (!double.IsFinite(toLine)) { yield return "Lap progress unavailable."; yield break; }
        double distance = 1 - Math.Clamp(toLine,0,1);
        yield return $"Box this lap (at timing line): Fuel {Margin(fuel,fuelRate,distance)} {FuelUnit}  •  VE {Margin(energy,energyRate,distance)}%";
        yield return $"One more lap: Fuel {Margin(fuel,fuelRate,distance+1)} {FuelUnit}  •  VE {Margin(energy,energyRate,distance+1)}%";
        var latest = stint.Laps.FirstOrDefault(l=>l.Note=="");
        if(latest != null)
            yield return $"Last clean lap used: Fuel {Theme.Value(latest.Fuel," " + FuelUnit)} / target {Theme.Value(Profile.FuelPerLap > 0 ? Profile.FuelPerLap : null," " + FuelUnit)}  •  VE {Theme.Value(latest.Energy,"%")} / target {Theme.Value(Profile.EnergyPerLap > 0 ? Profile.EnergyPerLap : null,"%")}";
        yield return $"Per-lap estimate: Fuel {fuelRate:0.00} {FuelUnit} ({fuelRateSource}), VE {energyRate:0.00}% ({energyRateSource}).";
    }
    public IEnumerable<string> FuelLines()
    {
        string Source(double? raw, double? value) => raw != null ? Frame?.Source == "SIMULATION" ? "simulation" : "telemetry" :
            value != null ? "manual" : "unavailable";
        yield return $"Fuel  {Theme.Value(fuel, " " + FuelUnit)}  [{Source(Frame?.Fuel, fuel)}]";
        if (UsesEnergy) yield return $"Virtual energy  {Theme.Value(energy, "%")}  [{Source(Frame?.Energy, energy)}]";
        if (fuelRate > 0) yield return $"Fuel use  {fuelRate:0.00} {FuelUnit}/lap  ·  {fuelRateSource}";
        if (UsesEnergy && energyRate > 0) yield return $"Energy use  {energyRate:0.00}%/lap  ·  {energyRateSource}";
        if (Plan.Fuel is { } f) yield return $"Fuel   {f.Laps:0.0} laps   ·   need {f.Required:0.0} {FuelUnit}   ·   {f.Balance:+0.0;-0.0;0} {FuelUnit}";
        if (Plan.Energy is { } e) yield return $"VE      {e.Laps:0.0} laps   ·   need {e.Required:0.0}%   ·   {e.Balance:+0.0;-0.0;0}%";
        if (Plan.Fuel == null && Plan.Energy == null) yield return "Drive clean laps or enter consumption in Race Strategy.";
    }
    public IEnumerable<string> PlanLines()
    {
        yield return $"{Plan.Laps} estimated laps to flag   ·   {Theme.Clock(Plan.Remaining)} {(Config.UseLiveClock && Frame?.Remaining != null ? "session" : "manual")}";
        yield return $"{Theme.Value(Plan.Stops, "", "0")} predicted stops   ·   {Config.TirePlan}   ·   {Plan.PerStopLoss:0}s/stop";
        yield return Plan.PitClose is double close ? $"Pit in {Plan.PitOpen:0.0}–{close:0.0} laps from now" : "Pit window  —";
        var times = new[] { Plan.Fuel, Plan.Energy }.OfType<ResourcePlan>().ToArray();
        if (times.Length != 0) yield return $"Limiting stint   {Theme.Clock(times.Min(x => x.StintSeconds))}";
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        connection.Dispose(); recordings.Writer.TryComplete(); writer.GetAwaiter().GetResult();
    }
}


