using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using static TofuRace.Layout;

namespace TofuRace;

public sealed class Lmu : ITelemetryProvider
{
    MemoryMappedFile? map, mutex;
    MemoryMappedViewAccessor? view, gate;
    EventWaitHandle? wake;
    readonly byte[] bytes = new byte[SharedMemoryLayoutSize];
    Stopwatch retry = Stopwatch.StartNew(), heartbeat = Stopwatch.StartNew();
    readonly string dataName, lockName, eventName;
    double lastClock = double.NaN, lastPhysics = double.NaN;
    public string Status { get; private set; } = "Waiting for LMU";
    public Lmu() : this("LMU_Data", "LMU_SharedMemoryLockData", "LMU_SharedMemoryLockEvent") { }
    internal Lmu(string dataName, string lockName, string eventName)
    {
        this.dataName = dataName; this.lockName = lockName; this.eventName = eventName;
    }
    public Frame? Read()
    {
        try
        {
            if (view == null)
            {
                if (retry.ElapsedMilliseconds < 800) return null;
                retry.Restart();
                map = MemoryMappedFile.OpenExisting(dataName, MemoryMappedFileRights.Read);
                view = map.CreateViewAccessor(0, SharedMemoryLayoutSize, MemoryMappedFileAccess.Read);
                mutex = MemoryMappedFile.OpenExisting(lockName, MemoryMappedFileRights.ReadWrite);
                gate = mutex.CreateViewAccessor(0, 8);
                wake = EventWaitHandle.OpenExisting(eventName);
                heartbeat.Restart();
                lastClock = lastPhysics = double.NaN;
            }
            if (!Copy()) return null;
            var clock = BitConverter.ToDouble(bytes, scoring + mCurrentET);
            var pidx = bytes[telemetry + playerVehicleIdx];
            var physics = bytes[telemetry + playerHasVehicle] == 1 && pidx < bytes[telemetry + activeVehicles] && pidx < 104
                ? BitConverter.ToDouble(bytes, telemetry + telemInfo + pidx * TelemInfoV01Size + mElapsedTime) : 0;
            if (!clock.Equals(lastClock) || !physics.Equals(lastPhysics)) heartbeat.Restart();
            lastClock = clock; lastPhysics = physics;
            if (heartbeat.Elapsed.TotalSeconds > 5)
            {
                Dispose();
                Status = "LMU data idle · enter or resume a driving session";
                return null;
            }
            var frame = Decode(bytes);
            Status = frame == null ? "LMU detected · waiting for scoring data" :
                frame.Player == null ? "LMU detected · waiting for player car" : "LMU live · " + frame.Track;
            return frame;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException or ArgumentException)
        {
            Dispose();
            Status = ex is FileNotFoundException ? "Waiting for LMU shared memory" : "LMU shared memory: " + ex.Message;
            return null;
        }
    }

    unsafe bool Copy()
    {
        byte* pointer = null;
        gate!.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        try
        {
            var fields = (int*)(pointer + gate.PointerOffset);
            if (Interlocked.CompareExchange(ref fields[1], 1, 0) != 0) return false;
            try { view!.ReadArray(0, bytes, 0, bytes.Length); }
            finally
            {
                Interlocked.Exchange(ref fields[1], 0);
                if (Volatile.Read(ref fields[0]) > 0) wake!.Set();
            }
            return true;
        }
        finally { gate.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    internal static Frame? Decode(byte[] b)
    {
        int I(int o) => BitConverter.ToInt32(b, o);
        double D(int o) => BitConverter.ToDouble(b, o);
        double? Speed(int o)
        {
            double x = D(o), y = D(o + 8), z = D(o + 16);
            return Valid(Math.Sqrt(x * x + y * y + z * z), 0, 160);
        }
        int Damage(int t)
        {
            int mask = b[t + BodyDetached] == 1 ? 1 << 16 : 0;
            for (int j = 0; j < 8; j++)
            {
                byte severity = b[t + mDentSeverity + j];
                if (severity is 1 or 2) mask |= severity << (j * 2);
            }
            for (int j = 0; j < 4; j++)
            {
                int wheel = t + mWheel + j * TelemWheelV01Size;
                if (b[wheel + mFlat] == 1) mask |= 1 << (17 + j);
                if (b[wheel + mDetached] == 1) mask |= 1 << (21 + j);
            }
            return mask;
        }
        float F(int o) => BitConverter.ToSingle(b, o);
        string S(int o, int n)
        {
            var end = Array.IndexOf(b, (byte)0, o, n);
            return Encoding.UTF8.GetString(b, o, end < 0 ? n : end - o).Trim();
        }
        var count = I(scoring + mNumVehicles);
        var track = S(scoring + mTrackName, 64);
        var clock = D(scoring + mCurrentET);
        var length = D(scoring + TrackLength);
        var active = b[telemetry + activeVehicles];
        if (count is < 1 or > 104 || active > 104 || track.Length == 0 || !double.IsFinite(clock) ||
            !double.IsFinite(length) || length is < 100 or > 100000) return null;
        var ti = new Dictionary<int, int>();
        for (int i = 0; i < active; i++)
        {
            int o = telemetry + telemInfo + i * TelemInfoV01Size;
            ti[I(o)] = o;
        }
        var cars = new List<Car>(count);
        for (int i = 0; i < count; i++)
        {
            int o = scoring + vehScoringInfo + i * VehicleScoringInfoV01Size;
            int id = I(o + mID);
            int pos = ti.TryGetValue(id, out int t) ? t + TelemPosition : o + mPos;
            var cls = S(o + mVehicleClass, 32);
            if (t != 0) cls = b[t + TelemClass] switch { 0 => "Hypercar", 2 or 3 => "LMP2", 6 => "LMGT3", _ => cls };
            if (b[o + mFinishStatus] is 2 or 3) pos = -1;
            cars.Add(new(id, S(o + mDriverName, 32), S(o + mVehicleName, 64), cls,
                b[o + mPlace], BitConverter.ToInt16(b, o + mTotalLaps), b[o + mIsPlayer] == 1,
                b[o + mInPits] == 1, D(o + mLapDist), D(o + mLastLapTime), D(o + mBestLapTime),
                D(o + mTimeBehindLeader), I(o + mLapsBehindLeader), D(o + mTimeBehindNext), I(o + mLapsBehindNext),
                pos < 0 ? double.NaN : D(pos), pos < 0 ? double.NaN : D(pos + 8), pos < 0 ? double.NaN : D(pos + 16),
                b[o + mFlag] == 6 ? "BLUE" : "", b[o + mPitState] switch
                { 1 => "Requested", 2 => "Entering", 3 => "Stopped", 4 => "Exiting", _ => b[o + mInPits] == 1 ? "Pit" : "" },
                t != 0 && pos >= 0, Speed(t != 0 ? t + TelemVelocity : o + mLocalVel),
                Valid(D(o + mPathLateral), -100, 100), Valid(D(o + mTrackEdge), -100, 100), b[o + mFinishStatus] == 1,
                t != 0 && pos >= 0 ? Damage(t) : null));
        }
        int session = I(scoring + mSession), phase = b[scoring + mGamePhase];
        var endTime = D(scoring + mEndET);
        var remain = session is >= 10 and <= 13 && double.IsFinite(endTime) && endTime > 0 ? Math.Max(0, endTime - clock) : (double?)null;
        var f = new Frame("LMU LIVE", track, session, phase, clock, remain, length, cars,
            Array.Empty<Tire>(), null, null, null, "", null, null, null, LocalYellow:
            b[scoring + mSectorFlag] == 1 || b[scoring + mSectorFlag + 1] == 1 || b[scoring + mSectorFlag + 2] == 1);
        var index = b[telemetry + playerVehicleIdx];
        if (b[telemetry + playerHasVehicle] != 1 || index >= active || f.Player is not { } player) return f;
        int p = telemetry + telemInfo + index * TelemInfoV01Size;
        if (I(p) != player.Id) return f;
        int orientation = p + TelemOrientation;
        var pose = new Pose(D(p + TelemPosition), D(p + TelemPosition + 8), D(p + TelemPosition + 16),
            -D(orientation), -D(orientation + 48), D(orientation + 16), D(orientation + 64));
        var poseValid = ValidAxis(pose.RightX, pose.RightZ) && ValidAxis(pose.BackX, pose.BackZ) &&
            double.IsFinite(pose.X) && double.IsFinite(pose.Y) && double.IsFinite(pose.Z);
        var tires = Enumerable.Range(0, 4).Select(i =>
        {
            int w = p + mWheel + i * TelemWheelV01Size;
            var k = (D(w + mTemperature) + D(w + mTemperature + 8) + D(w + mTemperature + 16)) / 3;
            return new Tire(new[] { "FL", "FR", "RL", "RR" }[i],
                S(p + (i < 2 ? mFrontTireCompoundName : mRearTireCompoundName), 18),
                Valid(k, 150, 650) - 273.15, Valid(D(w + mPressure), 0, 2000),
                Valid(D(w + mWear), 0, 1),
                b[w + mDetached] == 1 ? "Detached" : b[w + mFlat] == 1 ? "Flat" : "");
        }).ToArray();
        var capacity = Valid(D(p + mFuelCapacity), .01, 2000);
        var rawEnergy = F(p + mVirtualEnergy);
        var steering = Valid(D(p + mUnfilteredSteering), -1, 1);
        var brake = Valid(D(p + mUnfilteredBrake), 0, 1);
        var throttle = Valid(D(p + mUnfilteredThrottle), 0, 1);
        var kph = Speed(p + TelemVelocity) * 3.6;
        int gear = I(p + mGear);
        DriverInput? inputs = steering.HasValue && brake.HasValue && throttle.HasValue && kph.HasValue && gear is >= -1 and <= 12
            ? new(steering.Value, brake.Value, throttle.Value, kph.Value, gear) : null;
        return f with { Fuel = capacity == null ? null : Valid(D(p + mFuel), 0, 2000), Capacity = capacity,
            Energy = b[p + TelemClass] == 0 ? Valid(rawEnergy, 0, 1.005) * 100 : null,
            Tires = tires, Pose = poseValid ? pose : null, Model = S(p + mVehicleModel, 30),
            Ahead = Valid(F(p + mTimeGapCarAhead), .001, 1200), Behind = Valid(F(p + mTimeGapCarBehind), .001, 1200),
            Inputs = inputs, LimitSteps = b[scoring + mTrackLimitsStepsPerPoint] > 0 ? b[p + mTrackLimitsSteps] : null };
    }
    static bool ValidAxis(double x, double z) => x * x + z * z is > .70 and < 1.05;
    static double? Valid(double v, double lo, double hi) => v >= lo && v <= hi ? v : null;
    public void Dispose()
    {
        view?.Dispose(); gate?.Dispose(); map?.Dispose(); mutex?.Dispose(); wake?.Dispose();
        view = gate = null; map = mutex = null; wake = null;
    }
}
public sealed class Simulation : ITelemetryProvider
{
    readonly string game;
    public Simulation(string game = "LMU") => this.game = game;
    readonly Stopwatch clock = Stopwatch.StartNew();
    public string Status => "SIMULATION · sample data";
    public void Dispose() { }
    public Frame Read()
    {
        double time = clock.Elapsed.TotalSeconds + 200;
        const double pace = 71, length = 4100, radius = 650;
        double angle = time / pace * Math.Tau;
        var cars = Enumerable.Range(0, 18).Select(i =>
        {
            var t = time + 14 - i * 2;
            var a = t / pace * Math.Tau;
            double r = radius + (i % 3 - 1) * 3;
            return new Car(i, new[] {"Martin", "Tanaka", "Vega", "Nakamura", "Lee", "Rossi", "Sato", "Tofa", "Clark", "Meyer", "Smith", "Park", "Silva", "Nguyen", "Reed", "Lin", "Lopez", "Khan"}[i],
                "#" + (i + 10), new[] { "Hypercar", "LMP2", "LMGT3" }[i / 6 == 1 && i == 7 ? 0 : i / 6],
                i + 1, (int)(t / pace), i == 7, false, t / pace % 1 * length,
                pace + i * .24, pace - .6 + i * .16, i * 2, 0, i == 0 ? 0 : 2, 0,
                r * Math.Sin(a), 0, r * Math.Cos(a), i == 7 ? "BLUE" : "", "", Speed: 56, Lateral: 0, Edge: 7);
        }).ToArray();
        var p = cars[7];
        var curve = time % 6;
        var brake = Math.Clamp(1 - Math.Abs(curve - 1.5) / 1.4, 0, 1);
        var steering = .53 * Math.Sin(time * 1.31) * (1 - brake * .4);
        var throttle = Math.Clamp((curve - 2.2) / 1.25, 0, 1);
        var input = new DriverInput(steering, brake, throttle, 153 + Math.Abs(curve - 2) * 25, 3 + (int)(Math.Abs(curve - 2) * .72));
        cars[7] = p = p with { Speed = input.SpeedKph / 3.6 };
        if (game != "LMU")
            for (int i = 0; i < cars.Length; i++) cars[i] = cars[i] with { Class = "GT3" };
        // Cycle a sample rival from front to side to rear to exercise voice calls.
        var along = 12 - time % 16 * 1.6;
        var right = 2.4;
        cars[5] = cars[5] with { X = p.X + Math.Cos(angle) * along - Math.Sin(angle) * right,
            Z = p.Z - Math.Sin(angle) * along - Math.Cos(angle) * right,
            Distance = (p.Distance + along + length) % length, Speed = p.Speed - 1.6 };
        return new("SIMULATION", "Training circuit", 10, 5, time, Math.Max(0, 5400 - time), length, cars,
            Enumerable.Range(0, 4).Select(i => new Tire(new[] { "FL", "FR", "RL", "RR" }[i], "Medium", 84 + i * 4, 168 + i * 2, .88, "")).ToArray(),
            65 - time / pace % 24 * 2.4, 65, game == "LMU" ? 100 - time / pace % 24 * 3.8 : null, game == "LMU" ? "Peugeot 9X8" : "Sample GT3",
            new Pose(p.X, 0, p.Z, -Math.Sin(angle), -Math.Cos(angle), -Math.Cos(angle), Math.Sin(angle)), 2, 2,
            input, (int)(time / 35), Game: game);
    }
}
public sealed class Connection : IDisposable
{
    public record State(Frame? Frame, string Status, double FuelRate, double EnergyRate, double ReadMs, InputSample[]? Inputs = null);
    State latest = new(null, "Starting telemetry", 0, 0, 0);
    public State Latest => Volatile.Read(ref latest);
    public event Action<State>? Updated;
    public volatile bool Demo;
    public volatile string Game = "LMU";
    public static ITelemetryProvider CreateProvider(string game) => game switch
    { "AC" or "ACC" => new AssettoProvider(game), "AMS2" => new AmsProvider(), _ => new Lmu() };
    readonly CancellationTokenSource stop = new();
    readonly Task worker;
    public Connection() => worker = Task.Run(Poll);
    async Task Poll()
    {
        ITelemetryProvider? provider = null;
        bool mode = false;
        string game = "";
        var rates = new Consumption();
        var gap = Stopwatch.StartNew();
        var inputs = new Queue<InputSample>(125);
        string inputSession = "";
        double inputClock = -1;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (provider == null || mode != Demo || game != Game)
                {
                    provider?.Dispose(); mode = Demo; game = Game;
                    provider = mode ? new Simulation(game) : CreateProvider(game);
                    rates.Reset(); gap.Restart();
                    inputs.Clear(); inputClock = -1;
                    Volatile.Write(ref latest, new(null, provider.Status, 0, 0, 0));
                }
                var start = Stopwatch.GetTimestamp();
                var f = provider.Read();
                if (f != null) { rates.Update(f); gap.Restart(); }
                if (f?.Inputs is { } input && f.Phase is 4 or 5 or 6)
                {
                    var key = $"{f.Track}/{f.Session}/{f.Player?.Id}";
                    if (key != inputSession || f.Clock < inputClock) { inputs.Clear(); inputSession = key; }
                    inputClock = f.Clock;
                    var t = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
                    while (inputs.Count != 0 && (inputs.Count >= 125 || t - inputs.Peek().Time > 6)) inputs.Dequeue();
                    inputs.Enqueue(new(t, input));
                }
                else if (gap.ElapsedMilliseconds > 400 || f != null) inputs.Clear();
                if (f == null && gap.ElapsedMilliseconds > 1000) rates.Reset();
                var state = new State(f ?? (gap.ElapsedMilliseconds <= 400 ? Latest.Frame : null),
                    provider.Status, rates.Fuel, rates.Energy, Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                    inputs.Count > 0 ? inputs.ToArray() : null);
                Volatile.Write(ref latest, state);
                Updated?.Invoke(state);
                await Task.Delay(50, stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { Volatile.Write(ref latest, new(null, "Telemetry stopped: " + ex.Message, 0, 0, 0)); }
        finally { provider?.Dispose(); }
    }
    public void Dispose()
    {
        stop.Cancel();
        worker.GetAwaiter().GetResult();
        stop.Dispose();
    }
}

