using System;
using System.Collections.Generic;
using System.Linq;

namespace TofuRace;

public record DriverInput(double Steering, double Brake, double Throttle, double SpeedKph, int Gear);
public record InputSample(double Time, DriverInput Input);
public record VoiceCall(string Key, string Text, int Priority);
public record PedalPhase(int Index, bool TrailBrake);
public static class PedalAnalysis
{
    public static IReadOnlyList<PedalPhase> Detect(InputSample[] samples)
    {
        var marks = new List<PedalPhase>();
        int start = 0;
        double lastTrail = double.NegativeInfinity, lastGas = double.NegativeInfinity, lastBrake = double.NegativeInfinity;
        for (int i = 1; i < samples.Length; i++)
        {
            double now = samples[i].Time;
            if (samples[i - 1].Input.Brake >= .1) lastBrake = samples[i - 1].Time;
            while (start < i && now - samples[start].Time > .32) start++;
            if (now - samples[start].Time < .15) continue;
            var prior = samples[start].Input;
            var current = samples[i].Input;
            if (now - lastTrail > 1.2 && prior.Brake >= .2 && current.Brake is > .04 and < .75 &&
                prior.Brake - current.Brake >= .07 && Math.Abs(current.Steering) >= .12 &&
                Math.Abs(current.Steering) >= Math.Abs(prior.Steering) - .04)
            { marks.Add(new(i, true)); lastTrail = now; }
            if (now - lastGas > 1.2 && now - lastBrake < 1.5 && prior.Throttle < .2 && current.Throttle >= .22 &&
                current.Brake < .06 && Math.Abs(current.Steering) >= .09)
            { marks.Add(new(i, false)); lastGas = now; }
        }
        return marks;
    }
}
public sealed class LapInputs
{
    const int Bins = 120;
    readonly DriverInput?[] current = new DriverInput?[Bins];
    DriverInput?[]? best;
    int lap = -1, playerId = -1, session = -1, samples;
    double bestTime = double.PositiveInfinity, lastClock;
    bool valid;
    string track = "", source = "";
    public DriverInput? Reference { get; private set; }
    public void Clear()
    {
        best = null; bestTime = double.PositiveInfinity; lap = -1; lastClock = 0; Reference = null;
        Array.Clear(current); samples = 0; valid = false;
    }
    public void Update(Frame f)
    {
        Reference = null;
        if (f.Player is not { } p || f.Inputs is not { } input || f.Length <= 0) { valid = false; return; }
        if (f.Track != track || f.Source != source || p.Id != playerId || f.Session != session || f.Clock < lastClock) Clear();
        track = f.Track; source = f.Source; playerId = p.Id; session = f.Session; lastClock = f.Clock;
        var fraction = p.Distance / f.Length;
        bool onTrack = !p.Pit && f.Phase == 5 && fraction is >= 0 and < 1;
        if (p.Lap != lap)
        {
            if (valid && onTrack && p.Lap == lap + 1 && samples >= 45 && p.Last > 20 && p.Last < bestTime &&
                p.Best > 20 && Math.Abs(p.Last - p.Best) < .05)
            {
                best = (DriverInput?[])current.Clone();
                bestTime = p.Last;
            }
            valid = onTrack && p.Lap == lap + 1 && lap >= 0 && fraction < .15;
            lap = p.Lap; samples = 0; Array.Clear(current);
        }
        valid &= onTrack;
        if (!onTrack) return;
        var index = (int)(fraction * Bins);
        if (valid)
        {
            if (current[index] == null) samples++;
            current[index] = input;
        }
        if (best != null)
            Reference = best[index] ?? (index > 0 ? best[index - 1] : null) ?? (index + 1 < Bins ? best[index + 1] : null);
    }
}
public sealed class Spotter
{
    const int Routine = 1, Important = 2, Immediate = 3;
    readonly Dictionary<(int Id, string Driver), (int Side, double Time, int Place)> contacts = new();
    readonly Dictionary<string, double> called = new();
    int candidate, active, phase = -1, rank, previousRank;
    int? steps;
    double candidateSince, activeSince, lastStill, rankSince, dangerSince = -1, lastTime = -1;
    bool localYellow, finished;
    bool pitSeen, pitExitCalled;
    readonly Dictionary<(int Id, string Driver), int> damage = new();
    string session = "";
    VoiceCall? pendingPass;
    (int Id, string Driver) pendingCar;
    int pendingPlace;
    double pendingSince;
    public void Reset()
    {
        session = ""; lastTime = -1; active = candidate = rank = previousRank = 0; phase = -1;
        steps = null; localYellow = finished = false; dangerSince = -1;
        activeSince = candidateSince = lastStill = rankSince = pendingSince = 0;
        pendingPass = null; contacts.Clear(); called.Clear();
        pitSeen = pitExitCalled = false; damage.Clear();
    }
    public IReadOnlyList<VoiceCall> Update(Frame f, bool edgeAdvice = true)
    {
        var calls = new List<VoiceCall>();
        if (f.Player is not { } player) { Reset(); return calls; }
        double time = f.Clock;
        var key = $"{f.Source}/{f.Track}/{f.Session}/{player.Id}";
        if (key != session || time < lastTime) { Reset(); session = key; }
        if (time == lastTime) return calls;
        lastTime = time;
        void Call(string k, string text, int priority, double cooldown = 0)
        {
            if (called.TryGetValue(k, out var old) && time - old < cooldown) return;
            called[k] = time; calls.Add(new(k, text, priority));
        }
        if (f.Phase == 6 && phase != 6) Call("yellow", "Full course yellow. Slow down.", Immediate);
        if (f.LocalYellow && !localYellow && f.Phase == 5) Call("local-yellow", "Local yellow. Be careful.", Immediate, 10);
        if (f.Phase == 5 && phase is 4 or 6) Call("green", "Green flag.", Important);
        if (f.Session is >= 10 and <= 13 && (f.Phase == 8 || player.Finished) && !finished)
        {
            finished = true; Call("finish-flag", "That's the flag. Nice job sticking with it.", Important);
        }
        localYellow = f.LocalYellow;
        phase = f.Phase;
        if (f.Phase is 5 or 6 && !finished)
        {
            if (player.Pit && !pitSeen) { pitSeen = true; pitExitCalled = false; }
            if (pitSeen && player.PitState == "Exiting" && !pitExitCalled)
            {
                Call("pit-exit", "Leaving the pits. Watch for traffic at the merge.", Important);
                pitExitCalled = true;
            }
            if (pitSeen && !player.Pit && player.PitState != "Exiting")
            {
                if (!pitExitCalled) Call("pit-exit", "Easy on the merge. Let's build the pace back up.", Important);
                pitSeen = false;
            }
            var present = new HashSet<(int, string)>();
            foreach (var c in f.Cars)
            {
                var id = (c.Id, c.Driver);
                present.Add(id);
                if (c.Damage is not int current) continue;
                if (damage.TryGetValue(id, out int previous) && !c.Pit && Worsened(previous, current))
                {
                    if (c.Player) Call("damage-self", Radio14.Damage(current), Immediate, 4);
                    else if (!player.Pit && Arc(c.Distance, player.Distance, f.Length) is > 0 and < 110)
                        Call("damage-ahead", "Car ahead has damage. Be ready for a speed change.", Important, 12);
                }
                damage[id] = current;
            }
            foreach (var id in damage.Keys.Where(id => !present.Contains(id)).ToArray()) damage.Remove(id);
        }
        if (f.Phase != 5 || player.Pit || finished)
        {
            contacts.Clear(); active = candidate = 0; steps = f.LimitSteps; dangerSince = -1; pendingPass = null;
            rank = previousRank = 0; return calls;
        }
        if (steps.HasValue && f.LimitSteps > steps)
            Call("limit-confirmed", "Track limits again. Give yourself a bit more room.", Important, 2);
        steps = f.LimitSteps;
        var margin = player.Edge is double edge && player.Lateral is double lateral ? Math.Abs(edge) - Math.Abs(lateral) : double.NaN;
        bool edgeRisk = edgeAdvice && margin is >= -.25 and < .55 && Math.Abs(player.Edge!.Value) > 2 && player.Speed is > 16 &&
            f.Inputs is { Throttle: > .35, Brake: < .15 };
        if (!edgeRisk) dangerSince = -1;
        else if (dangerSince < 0) dangerSince = time;
        else if (time - dangerSince >= .4) Call("limit-risk", "Watch the track edge on exit.", Routine, 35);

        var opposing = f.Cars.Where(c => !c.Player && !c.Pit && !c.Finished).ToArray();
        int classRank = player.Place <= 0 ? 0 : 1 + f.Cars.Count(c => !c.Player && c.Place > 0 && c.Place < player.Place && SameClass(c, player));
        if (rank != classRank) { previousRank = rank; rank = classRank; rankSince = time; }
        int sides = 0;
        foreach (var c in opposing)
        {
            var id = (c.Id, c.Driver);
            if (f.Pose == null || Strategy.Radar(c, f.Pose, 27) is not { } pos) continue;
            if (Math.Abs(pos.Ahead) <= 4.8 && Math.Abs(pos.Right) is >= .55 and <= 4.3)
            {
                sides |= pos.Right < 0 ? 1 : 2;
                if (contacts.TryGetValue(id, out var before) && time - before.Time <= 4)
                    contacts[id] = (Math.Sign(before.Side) * 2, time, before.Place);
            }
            if (Math.Abs(pos.Right) > 7 || Math.Abs(pos.Ahead) is < 5.5 or > 19 || !SameClass(c, player)) continue;
            int sign = Math.Sign(pos.Ahead);
            if (contacts.TryGetValue(id, out var entry) && Math.Abs(entry.Side) == 2 && Math.Sign(entry.Side) != sign && time - entry.Time <= 4)
            {
                pendingPass = sign < 0 ? new("pass", "Nice move. Car passed.", Routine) :
                    new("passed", "Car through.", Routine);
                pendingSince = time;
                pendingCar = id;
                pendingPlace = entry.Place;
            }
            contacts[id] = (sign, time, Math.Sign(player.Place - c.Place));
        }
        foreach (var id in contacts.Where(x => time - x.Value.Time > 4).Select(x => x.Key).ToArray()) contacts.Remove(id);
        if (f.Pose == null) { active = candidate = 0; contacts.Clear(); }
        else
        {
            if (candidate != sides) { candidate = sides; candidateSince = time; }
            double delay = (sides & ~active) != 0 ? .13 : .3;
            if (candidate != active && time - candidateSince >= delay)
            {
                int old = active; active = candidate; activeSince = time; lastStill = time;
                var msg = active switch
                {
                    3 => "Three wide.", 1 when old == 3 => "Right clear. Still left.",
                    2 when old == 3 => "Left clear. Still right.", 1 => "Car left.", 2 => "Car right.",
                    _ => old == 3 ? "Clear both sides." : old == 1 ? "Clear left." : "Clear right."
                };
                Call("side", msg, Immediate);
            }
            else if (active != 0 && time - lastStill > 3.5 && time - activeSince > 3)
            {
                lastStill = time; Call("side-still", active == 3 ? "Still three wide." : "Still there.", Immediate);
            }
        }
        if (pendingPass != null && active == 0 && time - pendingSince >= .5)
        {
            if (time - pendingSince <= 5)
            {
                bool gained = pendingPass.Key == "pass";
                var target = opposing.FirstOrDefault(c => (c.Id, c.Driver) == pendingCar);
                bool pairChanged = target is { Place: > 0 } && player.Place > 0 && pendingPlace == (gained ? 1 : -1) &&
                    Math.Sign(player.Place - target.Place) == -pendingPlace;
                bool rankAgrees = pairChanged && rank > 0 && previousRank > 0 && time - rankSince >= .55 && rankSince >= pendingSince - 3 &&
                    (gained ? rank < previousRank : rank > previousRank);
                if (rankAgrees || time - pendingSince >= 2)
                {
                    Call(pendingPass.Key, pendingPass.Text + (rankAgrees ? $" P{rank} in class." : ""), Routine, 3);
                    pendingPass = null;
                }
            }
            else pendingPass = null;
        }
        if (f.Length < 100 || player.Distance < 0 || player.Speed is not > 12) return calls;
        var nearby = opposing.Select(c => (Car: c, Gap: Arc(c.Distance, player.Distance, f.Length))).ToArray();
        var slow = nearby.Where(x => x.Gap is > 8 and < 95 && x.Car.Speed is >= 0 and < 13 &&
            x.Car.Lateral is double target && player.Lateral is double self && Math.Abs(target - self) < 4.5 &&
            player.Speed.Value - x.Car.Speed.Value > 10).OrderBy(x => x.Gap).FirstOrDefault();
        if (slow.Car != null) Call("slow", slow.Car.Speed < 3 ? "Stopped car ahead. Be careful." : "Slow car ahead. Be careful.", Immediate, 10);
        if (active == 0)
        {
            var closing = nearby.Where(x => x.Gap is > -140 and < -9 && x.Car.Speed > player.Speed + 2 &&
                -x.Gap / (x.Car.Speed!.Value - player.Speed.Value) < 3.6).OrderByDescending(x => x.Gap).FirstOrDefault();
            if (closing.Car != null)
            {
                var gap = -closing.Gap / closing.Car.Speed!.Value;
                Call("closing", $"{ClassName(closing.Car)} closing behind. About {gap:0.0} seconds.", Important, 12);
            }
            var traffic = nearby.Where(x => x.Gap is > 25 and < 180 && !SameClass(x.Car, player) &&
                x.Car.Speed is > 12 && player.Speed > x.Car.Speed + 3).OrderBy(x => x.Gap).ToArray();
            if (traffic.Length > 0)
            {
                var first = traffic[0].Car;
                int count = traffic.Count(x => SameClass(x.Car, first));
                Call("multiclass", $"{count} {ClassName(first)} {(count == 1 ? "car" : "cars")} ahead. You're closing.", Routine, 20);
            }
        }
        return calls;
    }
    static double Arc(double a, double b, double length)
    {
        if (!double.IsFinite(a) || a < 0 || !double.IsFinite(b) || b < 0) return double.NaN;
        double delta = (a - b) % length;
        return delta > length / 2 ? delta - length : delta < -length / 2 ? delta + length : delta;
    }
    static bool SameClass(Car a, Car b) => string.Equals(a.Class, b.Class, StringComparison.OrdinalIgnoreCase);
    static bool Worsened(int before, int after)
    {
        if ((after & ~before & ~0xffff) != 0) return true;
        for (int bit = 0; bit < 16; bit += 2)
            if (((after >> bit) & 3) > ((before >> bit) & 3)) return true;
        return false;
    }
    static string ClassName(Car c) => c.Class.ToUpperInvariant() switch { "HYPERCAR" => "Hypercar", "LMGT3" or "GT3" => "G T 3", "LMP2" => "L M P 2", _ => "Car" };
}

