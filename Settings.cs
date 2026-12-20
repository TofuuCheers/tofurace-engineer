using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace TofuRace;
public sealed class OverlaySettings
{
    public bool Enabled { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 410;
    public double Height { get; set; } = 240;
    public double Opacity { get; set; } = .93;
    public double Scale { get; set; } = 1;
    public double FontSize { get; set; } = 13;
    public string Font { get; set; } = "Segoe UI";
    public string Accent { get; set; } = "#48DFFF";
    public int Refresh { get; set; } = 10;
    public bool Topmost { get; set; } = true;
    public OverlaySettings Clone() => (OverlaySettings)MemberwiseClone();
}
public sealed class Settings
{
    public static readonly string[] Names = { "Relative", "Standings", "Fuel & Energy", "Pit Strategy", "Tires", "Track Map", "Radar", "Race Engineer", "Driver Inputs" };
    public static readonly string[] Cars = { "Hypercar", "LMP2", "LMGT3", "Peugeot 9X8", "Ferrari 499P", "Porsche 963", "Toyota GR010", "Cadillac V-Series.R" };
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TofuRace");
    public static readonly string DefaultPath = Path.Combine(Folder, "settings.json");
    public Dictionary<string, OverlaySettings> Overlays { get; set; } = Defaults();
    public Dictionary<string, Dictionary<string, OverlaySettings>> Layouts { get; set; } = new();
    public Dictionary<string, Profile> Profiles { get; set; } = Simulators.Profiles(Simulators.Lmu);
    public string Game { get; set; } = Simulators.Lmu;
    public Dictionary<string, GameWorkspace> Games { get; set; } = new();
    public Dictionary<string, InputBinding> Bindings { get; set; } = InputBinding.Defaults();
    public bool AutoCar { get; set; } = true;
    public double TireWarmup { get; set; } = 120;
    public double TireRepeat { get; set; } = 180;
    public string ActiveProfile { get; set; } = "Peugeot 9X8";
    public double Minutes { get; set; } = 90;
    public bool UseLiveClock { get; set; } = true;
    public double ManualEnergy { get; set; } = -1;
    public double ManualFuel { get; set; } = -1;
    public double Reserve { get; set; } = .75;
    public double PitLoss { get; set; } = 30;
    public double TireLoss { get; set; } = 18;
    public string TirePlan { get; set; } = "Keep tires";
    public int Rows { get; set; } = 8;
    public bool ClassSort { get; set; }
    public bool Compact { get; set; }
    public double RadarRange { get; set; } = 28;
    public bool RadarSound { get; set; }
    public bool DetailedRadio { get; set; } = true;
    public bool Banter { get; set; }
    public string EngineerStyle { get; set; } = "Friendly";
    public bool Speech { get; set; }
    public string VoiceId { get; set; } = "";
    public string VoicePreset { get; set; } = "Engineer";
    public string InputsPreset { get; set; } = "Practice";
    public bool CompareInputs { get; set; } = true;
    public bool PedalMarkers { get; set; } = true;
    public bool TrackEdgeAdvice { get; set; } = true;
    public bool Record { get; set; }
    public double Cooldown { get; set; } = 18;
    public static Dictionary<string, OverlaySettings> Defaults() => Names.Select((n, i) => (n, i))
        .ToDictionary(x => x.n, x => new OverlaySettings
        {
            Enabled = x.i is 0 or 2, X = 35 + x.i % 3 * 440, Y = 45 + x.i / 3 * 260,
            Width = x.i is 0 or 1 ? 650 : x.i is 5 or 6 ? 310 : x.i == 8 ? 480 : 410,
            Height = x.i is 5 or 6 ? 265 : x.i == 8 ? 240 : 225, Refresh = x.i is 5 or 6 or 8 ? 20 : x.i is 0 or 1 ? 5 : 8
        });
    public static Settings Read(string file)
    {
        var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file)) ?? throw new InvalidDataException("Empty configuration");
        s.Normalize();
        return s;
    }
    public void Normalize()
    {
        var s = this;
        if (!Simulators.Ids.Contains(s.Game)) s.Game = Simulators.Lmu;
        s.Games ??= new();
        s.Bindings ??= InputBinding.Defaults();
        foreach(var name in s.Bindings.Where(p=>p.Value == null || !p.Value.Valid).Select(p=>p.Key).ToArray()) s.Bindings.Remove(name);
        s.Overlays ??= Defaults();
        Normalize(s.Overlays);
        s.Profiles ??= new();
        foreach (var (name, preset) in Simulators.Profiles(s.Game))
        {
            if (!s.Profiles.TryGetValue(name, out var v) || v == null) s.Profiles[name] = preset;
            else if (v.Class == "Custom" && preset.Class != "Custom") s.Profiles[name] = v with { Class = preset.Class };
        }
        foreach (var key in s.Profiles.Where(p => p.Value == null).Select(p => p.Key).ToArray()) s.Profiles.Remove(key);
        if (s.ActiveProfile == null || !s.Profiles.ContainsKey(s.ActiveProfile)) s.ActiveProfile = Simulators.Classes(s.Game)[0];
        s.Layouts ??= new();
        foreach (var name in s.Layouts.Keys.ToArray())
        {
            if (s.Layouts[name] == null) { s.Layouts.Remove(name); continue; }
            Normalize(s.Layouts[name]);
        }
        s.Minutes = Math.Clamp(s.Minutes, 1, 1440); s.Rows = Math.Clamp(s.Rows, 3, 30);
        s.RadarRange = Math.Clamp(s.RadarRange, 5, 120); s.Reserve = Math.Clamp(s.Reserve, 0, 8);
        s.Cooldown = Math.Clamp(s.Cooldown, 3, 300);
        if (s.VoicePreset is not ("Race" or "Engineer")) s.VoicePreset = "Engineer";
        if (s.InputsPreset is not ("Race" or "Practice")) s.InputsPreset = "Practice";
        s.VoiceId ??= "";
        s.TireWarmup = Math.Clamp(s.TireWarmup, 30, 600);
        s.TireRepeat = Math.Clamp(s.TireRepeat, 60, 900);
    }
    public void SwitchGame(string game)
    {
        if (!Simulators.Ids.Contains(game)) throw new ArgumentException("Unsupported simulator", nameof(game));
        if (game == Game) return;
        Games[Game] = GameWorkspace.Capture(this);
        if (Games.TryGetValue(game, out var saved) && saved != null) saved.Restore(this);
        else
        {
            var fresh = new Settings { Game = game, Profiles = Simulators.Profiles(game), ActiveProfile = Simulators.Classes(game)[0] };
            GameWorkspace.Capture(fresh).Restore(this);
        }
        Games.Remove(game); Game = game; Normalize();
    }
    static void Normalize(Dictionary<string, OverlaySettings> overlays)
    {
        foreach (var (key, value) in Defaults())
        {
            if (!overlays.TryGetValue(key, out var o) || o == null) { overlays[key] = value; continue; }
            o.Width = Math.Clamp(o.Width, 190, 1800); o.Height = Math.Clamp(o.Height, 80, 1200);
            o.Scale = Math.Clamp(o.Scale, .5, 2); o.Opacity = Math.Clamp(o.Opacity, .1, 1);
            o.FontSize = Math.Clamp(o.FontSize, 9, 30); o.Refresh = Math.Clamp(o.Refresh, 2, 20);
            o.X = Math.Clamp(o.X, -50000, 50000); o.Y = Math.Clamp(o.Y, -50000, 50000);
            o.Font = string.IsNullOrWhiteSpace(o.Font) ? "Segoe UI" : o.Font;
            o.Accent ??= value.Accent;
        }
        foreach (var key in overlays.Keys.Except(Names).ToArray()) overlays.Remove(key);
    }
    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, file, true);
    }
}

