using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Text;

namespace TofuRace;
internal static class TelemetryBytes
{
    internal static int I(byte[] b, int o) => BitConverter.ToInt32(b, o);
    internal static double F(byte[] b, int o) => BitConverter.ToSingle(b, o);
    internal static double? Valid(double value, double lo, double hi) => double.IsFinite(value) && value >= lo && value <= hi ? value : null;
    internal static string Text(byte[] b, int o, int n)
    {
        int end = Array.IndexOf(b, (byte)0, o, n);
        return Encoding.UTF8.GetString(b, o, end < 0 ? n : end - o).Trim();
    }
    internal static string Wide(byte[] b, int o, int n) => Encoding.Unicode.GetString(b, o, n * 2).Split('\0')[0].Trim();
}
internal sealed class NamedPage(string name, int size) : IDisposable
{
    MemoryMappedFile? map;
    MemoryMappedViewAccessor? view;
    readonly byte[] bytes = new byte[size], verification = new byte[size];
    internal byte[]? Read(int counterOffset, bool evenCounter = false)
    {
        if (view == null)
        {
            map = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
            view = map.CreateViewAccessor(0, size, MemoryMappedFileAccess.Read);
        }
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var before = view.ReadInt32(counterOffset);
            if (evenCounter && (before & 1) != 0) return null;
            view.ReadArray(0, bytes, 0, size);
            var after = view.ReadInt32(counterOffset);
            if (before != after || TelemetryBytes.I(bytes, counterOffset) != before) continue;
            // AC has no writer lock. Verify a second identical copy before accepting.
            if (!evenCounter)
            {
                view.ReadArray(0, verification, 0, size);
                if (!bytes.AsSpan().SequenceEqual(verification)) continue;
            }
            return bytes;
        }
        return null;
    }
    public void Dispose() { view?.Dispose(); map?.Dispose(); view = null; map = null; }
}
internal sealed class SessionClock
{
    readonly Stopwatch timer = Stopwatch.StartNew();
    string key = "";
    int laps = -1;
    double time, lastTick;
    internal double Update(string identity, int lap)
    {
        var now = timer.Elapsed.TotalSeconds;
        if (key != identity || lap < laps) { time = 0; key = identity; }
        else time += Math.Clamp(now - lastTick, 0, .25);
        lastTick = now; laps = lap;
        return time;
    }
}
internal abstract class MappedProvider : ITelemetryProvider
{
    readonly Stopwatch attempts = Stopwatch.StartNew(), fresh = Stopwatch.StartNew();
    long lastSequence = long.MinValue;
    public string Status { get; protected set; }
    protected MappedProvider(string name) => Status = "Waiting for " + name;
    protected abstract Frame? ReadFrame(out long sequence);
    protected abstract void Close();
    public Frame? Read()
    {
        if (attempts.ElapsedMilliseconds < 700) return null;
        try
        {
            var frame = ReadFrame(out long sequence);
            if (sequence != lastSequence) { lastSequence = sequence; fresh.Restart(); }
            if (fresh.Elapsed.TotalSeconds > 3)
            {
                Status = "Telemetry idle · enter or resume a driving session";
                Close(); attempts.Restart();
                return null;
            }
            return frame;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Close(); attempts.Restart();
            Status = ex is FileNotFoundException ? "Waiting for game shared memory" : "Shared memory error: " + ex.Message;
            return null;
        }
    }
    public void Dispose() => Close();
}
internal sealed class AssettoProvider : MappedProvider
{
    internal const int PhysicsSize = 252, StaticSize = 420, AcGraphicsSize = 284, AccGraphicsSize = 1244;
    readonly string game;
    readonly NamedPage physics, graphics, constants;
    readonly SessionClock clock = new();
    readonly bool checkProcess;
    readonly Stopwatch processCheck = Stopwatch.StartNew();
    bool processValid;
    public AssettoProvider(string game, string prefix = "", bool checkProcess = true) : base(Simulators.Name(game))
    {
        if (game is not (Simulators.Ac or Simulators.Acc)) throw new ArgumentException("Invalid Assetto simulator");
        this.game = game; this.checkProcess = checkProcess;
        physics = new(prefix + "acpmf_physics", PhysicsSize);
        graphics = new(prefix + "acpmf_graphics", game == Simulators.Acc ? AccGraphicsSize : AcGraphicsSize);
        constants = new(prefix + "acpmf_static", StaticSize);
    }
    static bool Running(params string[] names)
    {
        bool found = false;
        foreach (string name in names)
            foreach (var p in Process.GetProcessesByName(name)) { found = true; p.Dispose(); }
        return found;
    }
    protected override Frame? ReadFrame(out long sequence)
    {
        sequence = 0;
        if (checkProcess && (!processValid || processCheck.ElapsedMilliseconds >= 1000))
        {
            if (processCheck.ElapsedMilliseconds >= 650)
            {
                bool ac = Running("acs", "acs_x86"), acc = Running("AC2-Win64-Shipping");
                processValid = game == Simulators.Ac ? ac && !acc : acc && !ac;
                processCheck.Restart();
            }
            if (!processValid)
            {
                Close(); Status = $"Waiting for {Simulators.Name(game)} · run one Assetto title at a time";
                return null;
            }
        }
        var pData = physics.Read(0);
        var gData = graphics.Read(0);
        var sData = constants.Read(0);
        if (pData == null || gData == null || sData == null) return null;
        sequence = ((long)(uint)TelemetryBytes.I(pData, 0) << 32) | (uint)TelemetryBytes.I(gData, 0);
        var frame = Decode(game, pData, gData, sData, 0);
        if (frame != null)
        {
            var player = frame.Player!;
            frame = frame with { Clock = clock.Update($"{frame.Track}/{frame.Model}/{frame.Session}", player.Lap) };
        }
        Status = frame == null ? $"{game} detected · enter Drive (replays and pause excluded)" : $"{game} live · {frame.Track}";
        return frame;
    }
    internal static Frame? Decode(string game, byte[] p, byte[] g, byte[] s, double time)
    {
        int I(int o) => TelemetryBytes.I(g, o);
        double F(int o) => TelemetryBytes.F(p, o);
        var model = TelemetryBytes.Wide(s, 68, 33);
        var track = TelemetryBytes.Wide(s, 134, 33);
        var sm = TelemetryBytes.Wide(s, 0, 15);
        if (I(4) != 2 || model.Length == 0 || track.Length == 0 || !sm.StartsWith("1.", StringComparison.Ordinal)) return null;
        var speed = TelemetryBytes.Valid(F(28), 0, 650);
        var brake = TelemetryBytes.Valid(F(8), 0, 1);
        var gas = TelemetryBytes.Valid(F(4), 0, 1);
        var steer = TelemetryBytes.Valid(F(24), -1, 1);
        int gear = TelemetryBytes.I(p, 16) - 1;
        if (speed == null || brake == null || gas == null || steer == null || gear is < -1 or > 12) return null;
        bool acc = game == Simulators.Acc;
        bool pit = I(160) != 0 || I(acc ? 1236 : 276) != 0;
        int flag = I(acc ? 1224 : 268);
        int session = I(8) switch { 0 => 1, 1 => 5, 2 => 10, _ => 0 };
        double progress = TelemetryBytes.F(g, 248);
        string driver = (TelemetryBytes.Wide(s, 200, 33) + " " + TelemetryBytes.Wide(s, 266, 33)).Trim();
        var car = new Car(0, driver, model, Simulators.Classify(game, model, ""), Math.Max(0, I(136)), Math.Max(0, I(132)),
            true, pit, double.NaN, I(144) / 1000d, I(148) / 1000d, double.NaN, 0, double.NaN, 0,
            double.NaN, double.NaN, double.NaN, flag == 1 ? "BLUE" : "", pit ? "Pit" : "", false,
            speed / 3.6, Finished: flag == 5);
        string compound = TelemetryBytes.Wide(g, 176, 33);
        var tires = Enumerable.Range(0, 4).Select(i => new Tire(new[] { "FL", "FR", "RL", "RR" }[i], compound,
            TelemetryBytes.Valid(F(152 + i * 4), -40, 300),
            TelemetryBytes.Valid(F(88 + i * 4), 0, 200) * 6.894757,
            acc ? null : TelemetryBytes.Valid(F(120 + i * 4), 0, 1), "")).ToArray();
        return new Frame(game + " LIVE", track, session, flag == 5 ? 8 : 5, time, null, 0, new[] { car }, tires,
            TelemetryBytes.Valid(F(12), 0, 2000), TelemetryBytes.Valid(TelemetryBytes.F(s, 416), .1, 2000), null, model,
            null, null, null, new DriverInput(steer.Value, brake.Value, gas.Value, speed.Value, gear),
            LocalYellow: flag == 2, Game: game, LapProgress: TelemetryBytes.Valid(progress, 0, 1),
            FuelUnit: acc ? "units" : "L");
    }
    protected override void Close() { physics.Dispose(); graphics.Dispose(); constants.Dispose(); }
}
internal sealed class AmsProvider : MappedProvider
{
    readonly NamedPage page;
    readonly SessionClock clock = new();
    public AmsProvider(string map = "$pcars2$") : base("Automobilista 2") => page = new(map, AmsLayout.Size);
    protected override Frame? ReadFrame(out long sequence)
    {
        var b = page.Read(AmsLayout.mSequenceNumber, true);
        sequence = b == null ? 0 : (uint)TelemetryBytes.I(b, AmsLayout.mSequenceNumber);
        if (b == null) return null;
        if (TelemetryBytes.I(b, 0) != AmsLayout.Version)
        {
            Status = $"AMS2 shared memory version mismatch · expected {AmsLayout.Version}";
            return null;
        }
        var frame = Decode(b, 0);
        if (frame != null) frame = frame with { Clock = clock.Update($"{frame.Track}/{frame.Model}/{frame.Session}", frame.Player!.Lap) };
        Status = frame == null ? "AMS2 detected · enter a driving session" : "AMS2 live · " + frame.Track;
        return frame;
    }
    internal static Frame? Decode(byte[] b, double time)
    {
        int I(int o) => TelemetryBytes.I(b, o);
        double F(int o) => TelemetryBytes.F(b, o);
        string S(int o, int count = 64) => TelemetryBytes.Text(b, o, count);
        if (I(AmsLayout.mVersion) != AmsLayout.Version || I(AmsLayout.mGameState) is not (2 or 4)) return null;
        int count = I(AmsLayout.mNumParticipants), view = I(AmsLayout.mViewedParticipantIndex);
        double length = F(AmsLayout.mTrackLength);
        if (count is < 1 or > 64 || view < 0 || view >= count || length is < 100 or > 100000 || !double.IsFinite(length)) return null;
        var cars = new List<Car>();
        for (int i = 0; i < count; i++)
        {
            int o = AmsLayout.mParticipantInfo + i * AmsLayout.ParticipantSize;
            if (b[o + AmsLayout.Participant_mIsActive] == 0 || (b[AmsLayout.mSessionIsPrivate] != 0 && i != view)) continue;
            int pitMode = I(AmsLayout.mPitModes + i * 4), raceState = I(AmsLayout.mRaceStates + i * 4);
            int pos = o + AmsLayout.Participant_mWorldPosition;
            bool own = i == view;
            cars.Add(new Car(i, S(o + AmsLayout.Participant_mName), S(AmsLayout.mCarNames + i * 64),
                S(AmsLayout.mCarClassNames + i * 64), I(o + AmsLayout.Participant_mRacePosition),
                I(o + AmsLayout.Participant_mLapsCompleted), own, pitMode != 0,
                F(o + AmsLayout.Participant_mCurrentLapDistance), F(AmsLayout.mLastLapTimes + i * 4),
                F(AmsLayout.mFastestLapTimes + i * 4), double.NaN, 0, double.NaN, 0,
                F(pos), F(pos + 4), F(pos + 8), I(AmsLayout.mHighestFlagColours + i * 4) == 2 ? "BLUE" : "",
                pitMode switch { 1 => "Entering", 2 => "Stopped", 3 or 5 => "Exiting", 4 => "Garage", _ => "" },
                PhysicsPosition: raceState is not (4 or 5 or 6), Speed: TelemetryBytes.Valid(F(AmsLayout.mSpeeds + i * 4), 0, 160),
                Finished: raceState == 3));
        }
        var player = cars.FirstOrDefault(c => c.Player);
        if (player == null) return null;
        var steer = TelemetryBytes.Valid(F(AmsLayout.mUnfilteredSteering), -1, 1);
        var gas = TelemetryBytes.Valid(F(AmsLayout.mUnfilteredThrottle), 0, 1);
        var brake = TelemetryBytes.Valid(F(AmsLayout.mUnfilteredBrake), 0, 1);
        var speed = TelemetryBytes.Valid(F(AmsLayout.mSpeed), 0, 180);
        if (steer == null || gas == null || brake == null || speed == null) return null;
        int gear = I(AmsLayout.mGear);
        if (gear is < -1 or > 12) return null;
        string model = S(AmsLayout.mCarName);
        string cls = S(AmsLayout.mCarClassName);
        int playerIndex = cars.FindIndex(c => c.Player);
        cars[playerIndex] = player = player with { Name = model, Class = cls, Speed = speed };
        var tires = Enumerable.Range(0, 4).Select(i =>
        {
            int flags = I(AmsLayout.mTyreFlags + i * 4);
            return new Tire(new[] { "FL", "FR", "RL", "RR" }[i], S(AmsLayout.mTyreCompound + i * 40, 40),
                TelemetryBytes.Valid(F(AmsLayout.mTyreTemp + i * 4), -40, 300),
                TelemetryBytes.Valid(F(AmsLayout.mAirPressure + i * 4), 0, 200) * 6.894757,
                TelemetryBytes.Valid(F(AmsLayout.mTyreWear + i * 4), 0, 1),
                (flags & 1) == 0 ? "Detached" : (flags & 2) == 0 ? "Flat" : "");
        }).ToArray();
        int session = I(AmsLayout.mSessionState) switch { 1 or 2 => 1, 3 => 5, 4 or 5 => 10, _ => 0 };
        int race = I(AmsLayout.mRaceState);
        int phase = race == 3 ? 8 : I(AmsLayout.mYellowFlagState) is >= 2 and <= 9 ? 6 : race == 1 ? 4 : 5;
        double? remaining = session == 10 && F(AmsLayout.mSessionDuration) > 0
            ? TelemetryBytes.Valid(F(AmsLayout.mEventTimeRemaining) / 1000, 0, 86400) : null;
        var tank = TelemetryBytes.Valid(F(AmsLayout.mFuelCapacity), .1, 2000);
        var fuel = TelemetryBytes.Valid(F(AmsLayout.mFuelLevel), 0, 1) * tank;
        return new Frame("AMS2 LIVE", (S(AmsLayout.mTrackLocation) + " " + S(AmsLayout.mTrackVariation)).Trim(),
            session, phase, time, remaining, length, cars, tires, fuel, tank, null, model, null, null, null,
            new DriverInput(steer.Value, brake.Value, gas.Value, speed.Value * 3.6, gear),
            LocalYellow: I(AmsLayout.mHighestFlagColour) is 6 or 7, Game: Simulators.Ams2,
            LapProgress: TelemetryBytes.Valid(player.Distance / length, 0, 1));
    }
    protected override void Close() => page.Dispose();
}

