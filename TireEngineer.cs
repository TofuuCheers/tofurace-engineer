using System;
using System.Collections.Generic;
using System.Linq;

namespace TofuRace;
public sealed class TireEngineer
{
    sealed class WheelState
    {
        public int Direction;
        public double Since;
        public bool Announced;
    }
    readonly Dictionary<string, WheelState> wheels = new();
    string session = "";
    double lastTime = -1, lastMessage = double.NegativeInfinity;
    public void Reset()
    {
        wheels.Clear(); session = ""; lastTime = -1; lastMessage = double.NegativeInfinity;
    }
    public VoiceCall? Update(Frame f, Profile profile, double warmup, double repeat, double interval)
    {
        if (f.Player is not { } player) { Reset(); return null; }
        var key = $"{f.Source}/{f.Track}/{f.Session}/{player.Id}/{f.Model}/{profile.LowTemp}/{profile.HighTemp}/{profile.Compound}";
        if (key != session || f.Clock < lastTime) { Reset(); session = key; }
        lastTime = f.Clock;
        if (f.Phase is not (5 or 6)) return null;
        var candidates = new List<(string Wheel, WheelState State, double Temp, double Severity)>();
        foreach (var tire in f.Tires)
        {
            if (!tire.Celsius.HasValue || !double.IsFinite(tire.Celsius.Value)) { wheels.Remove(tire.Wheel); continue; }
            double temp = tire.Celsius.Value;
            double hot = Radio14.Hot(f, profile, tire);
            if (!wheels.TryGetValue(tire.Wheel, out var state)) wheels[tire.Wheel] = state = new WheelState();
            int direction = temp >= hot ? 1 : 0;
            // Five degrees below the hot limit rearms the incident.
            if (state.Direction == 1 && temp > hot - 5 && direction == 0) direction = 1;
            if (state.Direction != direction)
            {
                state.Direction = direction; state.Since = f.Clock;
                state.Announced = false;
            }
            if (temp < hot) state.Since = f.Clock;
            if (direction == 0 || temp < hot || f.Clock - state.Since < 8) continue;
            bool due = !state.Announced;
            if (due) candidates.Add((tire.Wheel, state, temp,
                direction > 0 ? temp - hot + 50 : profile.LowTemp - temp));
        }
        if (f.Clock - lastMessage < Math.Max(20, interval) || candidates.Count == 0) return null;
        foreach (var item in candidates) item.State.Announced = true;
        lastMessage = f.Clock;
        string Name(string wheel) => wheel switch { "FL" => "Front left", "FR" => "Front right", "RL" => "Rear left", "RR" => "Rear right", _ => wheel };
        string names = string.Join(" and ", candidates.Select(c => Name(c.Wheel)));
        return new("tires-hot", names + (candidates.Count == 1 ? " tire is" : " tires are") + " overheating. Ease up a little.", 2);
    }
}
