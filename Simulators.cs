using System;
using System.Collections.Generic;
using System.Linq;

namespace TofuRace;
public static class Simulators
{
    public const string Lmu = "LMU", Ac = "AC", Acc = "ACC", Ams2 = "AMS2";
    public static readonly string[] Ids = { Lmu, Ac, Acc, Ams2 };
    public static string Name(string id) => id switch
    {
        Ac => "Assetto Corsa", Acc => "Assetto Corsa Competizione", Ams2 => "Automobilista 2", _ => "Le Mans Ultimate"
    };
    public static string Help(string id) => id switch
    {
        Ac => "Start Assetto Corsa and enter Drive. Native shared memory supplies player inputs, fuel and tires. Opponent timing and radar are unavailable in this adapter.",
        Acc => "Start ACC and enter a driving session. Player inputs, fuel and tires use native shared memory. Opponent timing and radar require a separate broadcasting integration.",
        Ams2 => "In AMS2, set Options > System > Shared Memory to Project CARS 2. Native SDK version 14 is supported. Enter a driving session.",
        _ => "Enable external plugins in LMU, restart the game if changed, then enter a driving session."
    };
    public static string[] Classes(string id) => id switch
    {
        Lmu => new[] { "Hypercar", "LMP2", "LMGT3", "GTE", "LMP3", "Custom" },
        Acc => new[] { "GT3", "GT4", "GT2", "Cup", "Custom" },
        Ac => new[] { "GT3", "GT4", "Prototype", "Formula", "Road", "Custom" },
        _ => new[] { "LMDh", "LMP2", "GT3", "GT4", "Formula", "Stock Car", "Custom" }
    };
    public static bool Opponents(string game) => game is Lmu or Ams2;
    public static bool Supports(string game, string overlay) => overlay switch
    {
        "Relative" or "Standings" or "Track Map" => Opponents(game),
        "Radar" => game == Lmu,
        _ => true
    };
    public static string Classify(string game, string model, string raw)
    {
        if (game == Lmu)
        {
            var cls = raw.ToUpperInvariant();
            if (cls.Contains("HYP")) return "Hypercar";
            if (cls.Contains("LMP2")) return "LMP2";
            if (cls.Contains("GT3")) return "LMGT3";
        }
        if (!string.IsNullOrWhiteSpace(raw) && raw is not ("Unknown" or "Custom")) return raw;
        var name = model.ToLowerInvariant();
        if (name.Contains("gt4")) return "GT4";
        if (name.Contains("gt3")) return game == Lmu ? "LMGT3" : "GT3";
        if (name.Contains("gt2")) return "GT2";
        if (name.Contains("cup") || name.Contains("challenge")) return "Cup";
        return "Custom";
    }
    public static Dictionary<string, Profile> Profiles(string game)
    {
        var result = Classes(game).ToDictionary(c => c, c => new Profile(Class: c));
        if (game == Lmu)
        {
            foreach (var name in new[] { "Peugeot 9X8", "Ferrari 499P", "Porsche 963", "Toyota GR010", "Cadillac V-Series.R",
                "Alpine A424", "BMW M Hybrid V8", "Lamborghini SC63", "Isotta Fraschini Tipo 6-C" })
                result[name] = new Profile(Class: "Hypercar");
            result["Oreca 07"] = new Profile(Class: "LMP2");
            foreach (var name in new[] { "Ferrari 296 LMGT3", "Porsche 911 GT3 R", "BMW M4 LMGT3",
                "Aston Martin Vantage LMGT3", "Lexus RC F LMGT3", "Ford Mustang LMGT3", "McLaren 720S LMGT3",
                "Lamborghini Huracan LMGT3", "Corvette Z06 LMGT3.R" })
                result[name] = new Profile(Class: "LMGT3");
        }
        return result;
    }
    public static string ApplyCar(Settings settings, Frame frame)
    {
        if (!settings.AutoCar || frame.Game != settings.Game || frame.Source == "SIMULATION" || frame.Player == null || string.IsNullOrWhiteSpace(frame.Model)) return settings.ActiveProfile;
        // Exact model strings preserve distinct variants and mod cars.
        var model = frame.Model.Trim();
        var existing = settings.Profiles.Keys.FirstOrDefault(k => k.Equals(model, StringComparison.OrdinalIgnoreCase));
        if (existing != null) model = existing;
        if (!settings.Profiles.ContainsKey(model))
        {
            var cls = Classify(settings.Game, model, frame.Player.Class);
            var template = settings.Profiles.GetValueOrDefault(cls) ?? new Profile(Class: cls);
            settings.Profiles[model] = template with { Class = cls };
        }
        settings.ActiveProfile = model;
        return model;
    }
}
public sealed record GameWorkspace(
    Dictionary<string, OverlaySettings> Overlays,
    Dictionary<string, Dictionary<string, OverlaySettings>> Layouts,
    Dictionary<string, Profile> Profiles, string ActiveProfile, bool AutoCar,
    double Minutes, bool UseLiveClock, double ManualFuel, double ManualEnergy, double Reserve,
    double PitLoss, double TireLoss, string TirePlan, int Rows, bool ClassSort, bool Compact,
    double RadarRange, string InputsPreset, bool CompareInputs, bool PedalMarkers, bool TrackEdgeAdvice,
    double TireWarmup, double TireRepeat)
{
    public static GameWorkspace Capture(Settings s) => new(s.Overlays, s.Layouts, s.Profiles, s.ActiveProfile, s.AutoCar,
        s.Minutes, s.UseLiveClock, s.ManualFuel, s.ManualEnergy, s.Reserve, s.PitLoss, s.TireLoss, s.TirePlan,
        s.Rows, s.ClassSort, s.Compact, s.RadarRange, s.InputsPreset, s.CompareInputs, s.PedalMarkers, s.TrackEdgeAdvice,
        s.TireWarmup, s.TireRepeat);
    public void Restore(Settings s)
    {
        s.Overlays = Overlays; s.Layouts = Layouts; s.Profiles = Profiles; s.ActiveProfile = ActiveProfile; s.AutoCar = AutoCar;
        s.Minutes = Minutes; s.UseLiveClock = UseLiveClock; s.ManualFuel = ManualFuel; s.ManualEnergy = ManualEnergy;
        s.Reserve = Reserve; s.PitLoss = PitLoss; s.TireLoss = TireLoss; s.TirePlan = TirePlan;
        s.Rows = Rows; s.ClassSort = ClassSort; s.Compact = Compact; s.RadarRange = RadarRange;
        s.InputsPreset = InputsPreset; s.CompareInputs = CompareInputs; s.PedalMarkers = PedalMarkers;
        s.TrackEdgeAdvice = TrackEdgeAdvice; s.TireWarmup = TireWarmup; s.TireRepeat = TireRepeat;
    }
}

