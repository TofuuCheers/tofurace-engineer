using System;
using System.Collections.Generic;
using System.Linq;

namespace TofuRace;
public record Car(int Id, string Driver, string Name, string Class, int Place, int Lap, bool Player, bool Pit,
    double Distance, double Last, double Best, double Leader, int LeaderLaps, double Interval, int IntervalLaps,
    double X, double Y, double Z, string Flag, string PitState, bool PhysicsPosition = true,
    double? Speed = null, double? Lateral = null, double? Edge = null, bool Finished = false, int? Damage = null);
public record Tire(string Wheel, string Compound, double? Celsius, double? Kpa, double? Wear, string Condition);
public record Pose(double X, double Y, double Z, double RightX, double RightZ, double BackX, double BackZ);
public record Frame(string Source, string Track, int Session, int Phase, double Clock, double? Remaining, double Length,
    IReadOnlyList<Car> Cars, IReadOnlyList<Tire> Tires, double? Fuel, double? Capacity, double? Energy,
    string Model, Pose? Pose, double? Ahead, double? Behind, DriverInput? Inputs = null,
    int? LimitSteps = null, bool LocalYellow = false, string Game = "LMU", double? LapProgress = null,
    string FuelUnit = "L")
{
    public Car? Player => Cars.FirstOrDefault(c => c.Player);
}
public interface ITelemetryProvider : IDisposable
{
    Frame? Read();
    string Status { get; }
}
public interface IEngineerIntegration
{
    System.Threading.Tasks.Task<string?> DescribeAsync(Frame frame, Plan plan, System.Threading.CancellationToken cancellation);
}
public record Profile(double Pace = 71, double FuelPerLap = 0, double EnergyPerLap = 0,
    double Tank = 0, double LowTemp = 70, double HighTemp = 105, string Class = "Custom", bool AutoTemps = true, string Compound = "Auto");
public record ResourcePlan(double Laps, double StintSeconds, double Required, double Balance, double FullStint);
public record Plan(int Laps, double Pace, double Remaining, ResourcePlan? Fuel, ResourcePlan? Energy, int? Stops,
    double? PitOpen, double? PitClose, double PerStopLoss);
public static class Strategy
{
    public static Plan Calculate(double seconds, double pace, double progress, double reserve, double loss,
        double? fuel, double fuelRate, double tank, double? energy, double energyRate)
    {
        pace = Math.Clamp(double.IsFinite(pace) ? pace : 71, 20, 1200);
        seconds = Math.Clamp(seconds, 0, 86400);
        progress = Math.Clamp(progress, 0, .999);
        var laps = seconds > 0 ? (int)Math.Floor(seconds / pace + progress) + 1 : 0;
        var distance = Math.Max(0, laps - progress);
        ResourcePlan? Resource(double? amount, double rate, double capacity)
        {
            if (!amount.HasValue || rate <= 0 || !double.IsFinite(rate)) return null;
            var usable = Math.Max(0, amount.Value / rate - reserve);
            var required = distance == 0 ? 0 : (distance + reserve) * rate;
            var full = capacity / rate - reserve;
            return new(usable, usable * pace, required, amount.Value - required, full);
        }
        var f = Resource(fuel, fuelRate, tank);
        var e = Resource(energy, energyRate, 100);
        var constraints = new[] { f, e }.OfType<ResourcePlan>().ToArray();
        if (constraints.Length == 0) return new(laps, pace, seconds, f, e, null, null, null, loss);
        var limit = constraints.Min(x => x.Laps);
        var fullStint = constraints.Min(x => x.FullStint);
        int? st = distance <= limit ? 0 : fullStint >= 1 ? (int)Math.Ceiling((distance - limit) / fullStint) : null;
        double? close = constraints.Any(x => x.Balance < 0) ? Math.Min(limit, distance) : null;
        return new(laps, pace, seconds, f, e, st, close.HasValue ? Math.Max(0, close.Value - 2) : null, close, loss);
    }

    public static double? Relative(Car car, Car player, double length, double pace)
    {
        if (length <= 0 || !double.IsFinite(car.Distance) || !double.IsFinite(player.Distance) || car.Distance < 0 || player.Distance < 0) return null;
        var delta = (car.Distance - player.Distance) % length;
        if (delta > length / 2) delta -= length;
        if (delta < -length / 2) delta += length;
        return delta / length * pace;
    }

    public static (double Right, double Ahead)? Radar(Car car, Pose p, double range)
    {
        var dx = car.X - p.X;
        var dz = car.Z - p.Z;
        var right = dx * p.RightX + dz * p.RightZ;
        var ahead = -(dx * p.BackX + dz * p.BackZ);
        if (!car.PhysicsPosition || !double.IsFinite(right) || !double.IsFinite(ahead) || !double.IsFinite(car.Y) || Math.Abs(car.Y - p.Y) > 3 ||
            Math.Sqrt(dx * dx + dz * dz) > range) return null;
        return (right, ahead);
    }
}
public sealed class Consumption
{
    readonly Queue<double> fuel = new(), energy = new();
    int lap = -1;
    double? startFuel, startEnergy;
    bool dirty, energyDirty, fuelDirty;
    Frame? previous;
    public double Fuel => fuel.Count == 0 ? 0 : fuel.Average();
    public double Energy => energy.Count == 0 ? 0 : energy.Average();
    public void Reset()
    {
        fuel.Clear(); energy.Clear(); lap = -1; previous = null;
    }
    public void Update(Frame f)
    {
        var p = f.Player;
        if (p == null) return;
        if (previous is not null && (previous.Track != f.Track || previous.Source != f.Source || previous.Game != f.Game || previous.Model != f.Model ||
            previous.Session != f.Session || f.Clock < previous.Clock || previous.Player?.Id != p.Id)) Reset();
        var last = previous;
        previous = f;
        if (p.Lap == lap)
        {
            dirty |= p.Pit;
            fuelDirty |= last?.Fuel is double oldFuel && f.Fuel is double newFuel && newFuel > oldFuel + .2;
            energyDirty |= last?.Energy is double oldEnergy && f.Energy is double newEnergy && newEnergy > oldEnergy + 2;
            return;
        }
        if (p.Lap == lap + 1 && !dirty && !p.Pit && lap >= 0 && p.Last > 20)
        {
            if (!fuelDirty) Add(fuel, startFuel - f.Fuel);
            if (!energyDirty) Add(energy, startEnergy - f.Energy);
        }
        startFuel = f.Fuel; startEnergy = f.Energy;
        dirty = p.Pit || lap < 0 || p.Lap != lap + 1;
        fuelDirty = energyDirty = false;
        lap = p.Lap;
    }
    static void Add(Queue<double> queue, double? value)
    {
        if (value is not > .01) return;
        if (queue.Count == 5) queue.Dequeue();
        queue.Enqueue(value.Value);
    }
}

