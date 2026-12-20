using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Text;
using System.Threading;
using static TofuRace.Layout;

namespace TofuRace;
internal static class Tests
{
    static int passed;
    static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
        Console.WriteLine("PASS " + description);
        passed++;
    }
    public static int Main()
    {
        MultiGameTests.Run(Check);
        var plan = Strategy.Calculate(5400, 71, .4, .75, 30, 45, 2.5, 60, 60, 4);
        Check(plan.Laps == 77 && plan.Stops == 3 && plan.PitClose is > 14 and < 15, "90-minute multi-resource pit strategy");
        Check(Strategy.Calculate(0, 71, 0, .75, 30, 0, 2, 60, null, 0).Stops == 0, "finished session");
        Check(Strategy.Calculate(1700, 71, 0, 1, 30, null, 0, 0, null, 0).Stops == null, "unavailable telemetry stays unavailable");
        Check(Strategy.Calculate(1700, 71, 0, 1, 30, 1, 200, 60, null, 0).Stops == null, "unusable full stint");
        Check(Strategy.Calculate(69 * 30, 69, 0, 0, 0, 1, 1, 100, 100, 10).Stops == 3,
            "pit count combines the first-stint and refill limiting resources");
        using var sim = new Simulation();
        var f = sim.Read();
        var p = f.Player!;
        Check(Math.Abs(Strategy.Relative(p with { Distance = 15 }, p with { Distance = 4085 }, 4100, 71)!.Value - 30d / 4100 * 71) < .00001,
            "relative timing wraps through start/finish");
        var v = Strategy.Radar(p with { X = 4, Y = 0, Z = -8 }, new Pose(0, 0, 0, 1, 0, 0, 1), 20);
        Check(v == (4d, 8d), "radar projection");
        Check(Strategy.Radar(p with { Y = 10 }, new Pose(p.X, 0, p.Z, 1, 0, 0, 1), 25) == null, "radar excludes overpasses");
        var rates = new Consumption();
        Frame Lap(int lap, double fuel, double energy, bool pit = false) =>
            f with { Clock = f.Clock + lap * 71, Cars = new[] { p with { Lap = lap, Pit = pit } }, Fuel = fuel, Energy = energy };
        rates.Update(Lap(1, 40, 80)); rates.Update(Lap(2, 38, 76)); rates.Update(Lap(3, 36, 72));
        Check(rates.Fuel == 2 && rates.Energy == 4, "rolling rates skip incomplete first lap");
        rates.Update(Lap(4, 35, 71, true)); rates.Update(Lap(5, 62, 100)); rates.Update(Lap(6, 60, 96));
        Check(rates.Fuel == 2 && rates.Energy == 4, "rolling rates skip pit lap and refuel");
        rates.Update(Lap(1, 40, 80));
        Check(rates.Fuel == 0 && rates.Energy == 0, "session rewind resets rolling rates");
        var buffer = Fixture();
        var decoded = Lmu.Decode(buffer);
        Check(decoded?.Track == "Road Atlanta" && decoded.Player?.Driver == "Tofa" && decoded.Session == 10 &&
            decoded.Remaining == 5400 - 70, "SDK binary scoring fields");
        Check(decoded?.Fuel == 52 && Math.Abs(decoded.Energy!.Value - 72) < .002 && decoded.Tires.Count == 4 &&
            decoded.Pose != null && Math.Abs(decoded.Tires[0].Celsius!.Value - 84) < .002, "SDK player, VE scaling, pose and wheel fields");
        Check(decoded?.Inputs is { Steering: -.4, Brake: .23, Throttle: .64, Gear: 5 } &&
              Math.Abs(decoded.Inputs.SpeedKph - 216) < .001 && decoded.LimitSteps == 4 && decoded.LocalYellow,
            "SDK steering, pedals, gear, speed, track limits and local yellow");
        VerifySpotter(f);
        Check(decoded?.Pose is { RightX: -1, BackZ: 1 }, "LMU lateral projection matches the observed left/right convention");
        var driver = f.Player! with { Damage = 0 };
        var spotter = new Spotter();
        Frame Radio(double clock, Car car) => f with { Clock = clock, Cars = new[] { car } };
        spotter.Update(Radio(1, driver with { Pit = true }));
        Check(spotter.Update(Radio(2, driver with { Pit = true, PitState = "Exiting" })).Any(c => c.Key == "pit-exit") &&
              !spotter.Update(Radio(3, driver)).Any(c => c.Key == "pit-exit"), "pit exit plays once per transit");
        Check(spotter.Update(Radio(4, driver with { Damage = 1 << 17 })).Any(c => c.Key == "damage-self" && c.Priority == 3) &&
              !spotter.Update(Radio(5, driver with { Damage = 1 << 17 })).Any(c => c.Key == "damage-self"), "new tire damage is announced once");
        var marks = PedalAnalysis.Detect(new[] {
            new InputSample(0, new DriverInput(.06, .55, 0, 140, 4)),
            new InputSample(.2, new DriverInput(.2, .35, 0, 125, 4)),
            new InputSample(.4, new DriverInput(.3, .02, .1, 112, 4)),
            new InputSample(.6, new DriverInput(.27, 0, .3, 116, 4))
        });
        Check(marks.Any(m => m.TrailBrake) && marks.Any(m => !m.TrailBrake), "turn-in brake release and throttle pickup markers");
        VerifyConnection(buffer);
        var settings = new Settings();
        settings.Overlays["Radar"].X = -720;
        settings.Overlays["Radar"].Opacity = .75;
        var path = Path.Combine(Environment.CurrentDirectory, $"tofurace-test-{Guid.NewGuid():N}.json");
        try
        {
            settings.Save(path);
            var loaded = Settings.Read(path);
            Check(loaded.Overlays["Radar"].X == -720 && loaded.Overlays["Radar"].Opacity == .75 &&
                  loaded.Profiles.ContainsKey("Peugeot 9X8"), "settings round trip and negative monitor coordinate");
        }
        finally { File.Delete(path); }
        Console.WriteLine($"{passed} checks passed");
        return 0;
    }
    static void VerifySpotter(Frame f)
    {
        var spotter = new Spotter();
        var player = f.Player! with { X = 0, Y = 0, Z = 0, Distance = 500, Place = 2, Speed = 55, Lateral = 0, Edge = 7 };
        var opponent = player with { Id = 35, Driver = "Test rival", Player = false, Place = 1 };
        Frame At(double t, Car car, Car? own = null, int steps = 0, int phase = 5) => f with
        {
            Clock = t, Phase = phase, Cars = new[] { own ?? player, car }, Pose = new Pose(0, 0, 0, 1, 0, 0, 1),
            LimitSteps = steps, Inputs = new(0, .03, .9, 198, 5)
        };
        var front = opponent with { X = -2, Z = -9, Distance = 510 };
        var left = front with { Z = -1, Distance = 501 };
        var rear = front with { Z = 9, Distance = 491, Place = 2 };
        spotter.Update(At(1, front));
        Check(!spotter.Update(At(1.1, left)).Any(x => x.Key == "side"), "side contact debounce");
        Check(spotter.Update(At(1.3, left)).Any(x => x.Text == "Car left." && x.Priority == 3), "urgent left-side call");
        var moved = player with { Place = 1 };
        spotter.Update(At(1.5, rear, moved));
        Check(spotter.Update(At(1.9, rear, moved)).Any(x => x.Text == "Clear left."), "clear call after overlap hysteresis");
        Check(spotter.Update(At(2.2, rear, moved)).Any(x => x.Key == "pass" && x.Text.Contains("P1 in class")),
            "overtake joins physics crossing with stable class position");
        Check(spotter.Update(At(2.4, rear, moved, 1)).Any(x => x.Key == "limit-confirmed"), "track limits increase emits a confirmed call");
        var caution = spotter.Update(At(2.6, rear, moved, 1, 6));
        Check(caution.Any(x => x.Key == "yellow" && x.Priority == 3), "full course yellow interrupts routine calls");
        Check(spotter.Update(At(3, rear, moved, 1)).Any(x => x.Key == "green"), "green after caution");
        Check(spotter.Update(At(3.2, front with { Distance = 530, Speed = 0 })).Any(x => x.Key == "slow"), "stationary car in travel path");
        Check(spotter.Update(At(3.4, rear with { Distance = 468, Speed = 67 })).Any(x => x.Key == "closing"), "rear car closing at a meaningful speed");
        Check(spotter.Update(At(3.6, front with { Distance = 560, Speed = 41, Class = "LMGT3" })).Any(x => x.Key == "multiclass"),
            "slower class ahead generates traffic call");
        var practice = new LapInputs();
        for (int lap = 0; lap < 2; lap++)
            for (int i = 0; i < 120; i++)
                practice.Update(At(5 + lap * 71 + i * .58, front,
                    player with { Lap = lap, Distance = i * f.Length / 120, Last = 71, Best = 71 }));
        practice.Update(At(150, front, player with { Lap = 2, Distance = 0, Last = 71, Best = 71 }));
        Check(practice.Reference?.Brake == .03, "session-best pedal reference aligns by track distance");
    }
    static void VerifyConnection(byte[] frame)
    {
        var id = "TofuRaceFixture-" + Guid.NewGuid().ToString("N");
        using var provider = new Lmu(id, id + "-lock", id + "-wake");
        Thread.Sleep(825);
        Check(provider.Read() == null, "mapping unavailable before publisher starts");
        void Publish()
        {
            using var data = MemoryMappedFile.CreateNew(id, SharedMemoryLayoutSize);
            using var gate = MemoryMappedFile.CreateNew(id + "-lock", 8);
            using var wake = new EventWaitHandle(false, EventResetMode.AutoReset, id + "-wake");
            using var view = data.CreateViewAccessor();
            using var g = gate.CreateViewAccessor();
            view.WriteArray(0, frame, 0, frame.Length);
            Thread.Sleep(825);
            g.Write(4, 1);
            Check(provider.Read() == null, "reader yields while publisher owns the shared-memory lock");
            g.Write(4, 0);
            Check(provider.Read()?.Player?.Driver == "Tofa", "reads the Windows shared-memory fixture");
        }
        Publish();
        Thread.Sleep(5150);
        Check(provider.Read() == null && provider.Status.Contains("idle"), "automatically expires an abandoned mapping");
        Thread.Sleep(825);
        Check(provider.Read() == null, "disconnected after publisher shutdown");
        Publish();
    }
    internal static byte[] Fixture()
    {
        var b = new byte[SharedMemoryLayoutSize];
        void Text(int o, string s) => Encoding.UTF8.GetBytes(s).CopyTo(b,o);
        void D(int o, double d) => BitConverter.GetBytes(d).CopyTo(b,o);
        void I(int o, int d) => BitConverter.GetBytes(d).CopyTo(b,o);
        Text(scoring + mTrackName, "Road Atlanta"); I(scoring + mSession, 10);
        D(scoring + mCurrentET, 70); D(scoring + mEndET, 5400); D(scoring + TrackLength, 4100);
        I(scoring + mNumVehicles, 1); b[scoring + mGamePhase] = 5;
        var c = scoring + vehScoringInfo;
        I(c, 12); Text(c + mDriverName, "Tofa"); Text(c + mVehicleClass, "Hypercar");
        b[c + mIsPlayer] = 1; b[c + mPlace] = 1;
        b[telemetry + activeVehicles] = 1; b[telemetry + playerHasVehicle] = 1;
        int p = telemetry + telemInfo;
        I(p, 12); D(p + mFuel, 52); D(p + mFuelCapacity, 65);
        I(p + mGear, 5); D(p + mUnfilteredSteering, -.4); D(p + mUnfilteredBrake, .23);
        D(p + mUnfilteredThrottle, .64); D(p + TelemVelocity + 16, -60);
        b[p + mTrackLimitsSteps] = 4;
        b[scoring + mTrackLimitsStepsPerPoint] = 2;
        b[scoring + mSectorFlag + 1] = 1;
        BitConverter.GetBytes(.72f).CopyTo(b,p + mVirtualEnergy);
        D(p + TelemOrientation, 1); D(p + TelemOrientation + 64, 1);
        for (int w = 0; w < 4; w++)
            for (int i = 0; i < 3; i++) D(p + mWheel + w * TelemWheelV01Size + mTemperature + i * 8, 357.15);
        return b;
    }
}


