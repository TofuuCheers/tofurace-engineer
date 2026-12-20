using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Text;
using System.Threading;

namespace TofuRace;
internal static class MultiGameTests
{
    internal static void Run(Action<bool,string> check)
    {
        check(InputBinding.Pressed(0, 1) == 1 && InputBinding.Pressed(1, 1) == 0 && InputBinding.Pressed(0x80000000, 0) == 0, "button bindings fire once on press, never on hold or release");
        check(new InputBinding(Device: 0, Button: 31).Valid && !new InputBinding(Device: 0, Button: 32).Valid, "controller button range validated");
        var settings = new Settings();
        settings.Bindings["Strategy Update"] = new InputBinding(Device: 0, Button: 2);
        settings.Minutes = 90; settings.Overlays["Driver Inputs"].X = 111;
        settings.SwitchGame("ACC"); settings.Minutes = 60; settings.Overlays["Driver Inputs"].X = 222;
        settings.SwitchGame("LMU");
        check(settings.Minutes == 90 && settings.Overlays["Driver Inputs"].X == 111, "game workspace restores separate strategy and overlay positions");
        var path = Path.Combine(Environment.CurrentDirectory, Guid.NewGuid()+".json");
        try
        {
            settings.Save(path); var restored = Settings.Read(path); restored.SwitchGame("ACC");
            check(restored.Bindings["Strategy Update"].Button == 2, "wheel binding persists across game switch and settings roundtrip");
            check(restored.Minutes == 60 && restored.Overlays["Driver Inputs"].X == 222, "inactive game workspace survives JSON roundtrip");
        }
        finally { File.Delete(path); }
        using var simulation = new Simulation(); var frame = simulation.Read();
        var player = frame.Player!;
        foreach (var cls in new[] { "Hypercar", "LMP2", "LMGT3" })
        {
            var live = frame with { Source = "LMU LIVE", Model = "New " + cls, Cars = new[] { player with { Class = cls } } };
            Simulators.ApplyCar(settings, live);
            check(settings.ActiveProfile == live.Model && settings.Profiles[live.Model].Class == cls && settings.Profiles[live.Model].FuelPerLap == 0,
                "automatic car detection preserves " + cls + " without invented consumption");
        }
        settings.AutoCar = false; string active = settings.ActiveProfile;
        Simulators.ApplyCar(settings, frame);
        check(settings.ActiveProfile == active, "manual car override is respected");
        check(!Simulators.Supports("ACC", "Radar") && !Simulators.Supports("AC", "Standings") && Simulators.Supports("AMS2", "Track Map"), "unsupported overlays are capability-gated");
        var tires = new TireEngineer(); var profile = new Profile();
        Frame Temperature(double t, double temp, bool pit = false) => frame with { Clock = t, Cars = new[] {player with {Pit=pit, Speed=40}}, Tires = new[] {new Tire("FL", "Medium", temp, 170, null, "")} };
        bool coldCall=false;
        for(int t=0;t<400;t++) coldCall |= tires.Update(Temperature(t,60),profile,120,180,18)!=null;
        check(!coldCall,"dry tires at 60 degrees never trigger cold radio");
        tires.Reset(); int calls=0;
        for(int t=0;t<400;t++) if(tires.Update(Temperature(t,120),profile,120,180,18)!=null) calls++;
        check(calls==1,"persistent overheating calls once without repeat");
        tires.Update(Temperature(401,90),profile,120,180,18);
        for(int t=402;t<430;t++) if(tires.Update(Temperature(t,120),profile,120,180,18)!=null) calls++;
        check(calls==2,"overheat rearms after cooling");
        check(Radio14.Damage(1<<21).Contains("Front left wheel"),"detached wheel radio identifies corner");
        var review = new StintReview();
        for (int tick=0;tick<=240;tick++)
        {
            var testLap = tick / 60;
            review.Update(frame with { Clock=tick, Fuel=50-tick/60d*2, Cars=new[]{player with { Lap=testLap, Last=60d }} }, "Friendly", false, false);
        }
        check(review.Pace == 60 && review.Laps.Count() == 3 && review.Laps.All(l => l.Fuel == 2), "stint review skips partial lap and measures three complete laps");
        var spin = new StintReview(); bool called=false;
        for(int i=0;i<10;i++)
        {
            double angle=i*.25;
            called |= spin.Update(frame with {Source="LMU LIVE", Clock=i*.1, Pose=new Pose(i,0,0,1,0,Math.Sin(angle),Math.Cos(angle)), Cars=new[]{player with{Speed=10}}}, "Friendly",false,false)?.Key == "possible-spin";
        }
        check(called,"LMU spin heuristic sees fast yaw with sideways motion");
        VerifyAssetto(check, "AC"); VerifyAssetto(check, "ACC"); VerifyAms(check);
    }
    static void I(byte[] b,int o,int value)=>BitConverter.GetBytes(value).CopyTo(b,o);
    static void F(byte[] b,int o,float value)=>BitConverter.GetBytes(value).CopyTo(b,o);
    static void S(byte[] b,int o,string value,bool wide=false)=>(wide?Encoding.Unicode:Encoding.UTF8).GetBytes(value).CopyTo(b,o);
    static void VerifyAssetto(Action<bool,string> check,string game)
    {
        var p=new byte[252]; var g=new byte[game=="AC"?284:1244]; var s=new byte[420];
        I(p,0,12); F(p,4,.8f); F(p,8,.2f); F(p,12,35); I(p,16,4); F(p,24,-.3f); F(p,28,160);
        I(g,0,14); I(g,4,2); I(g,8,2); I(g,132,3); I(g,136,4); I(g,144,90000); F(g,248,.4f);
        S(s,0,"1.8",true); S(s,68,"ferrari_296_gt3",true); S(s,134,"Monza",true); S(s,200,"Tofa",true); F(s,416,100);
        for(int j=0;j<4;j++){F(p,152+4*j,87);F(p,88+4*j,27);F(p,120+4*j,.9f);}
        var f=AssettoProvider.Decode(game,p,g,s,1);
        check(f?.Game==game && f.Model=="ferrari_296_gt3" && f.Player?.Lap==3 && f.Inputs?.Gear==3 && f.Fuel==35 && f.Energy==null,
            game+" binary player, pedals, gear, fuel and automatic car fields");
        check(f?.Tires.Count==4 && Math.Abs(f.Tires[0].Kpa!.Value-186.158439)<.001 && (game!="ACC"||f.Tires[0].Wear==null),game+" tire units and unavailable wear handling");
        I(g,4,1); check(AssettoProvider.Decode(game,p,g,s,1)==null,game+" replay excluded"); I(g,4,2);
        string prefix="TofuRaceFixture-"+Guid.NewGuid()+"-";
        using var pm=MemoryMappedFile.CreateNew(prefix+"acpmf_physics",p.Length);
        using var gm=MemoryMappedFile.CreateNew(prefix+"acpmf_graphics",g.Length);
        using var sm=MemoryMappedFile.CreateNew(prefix+"acpmf_static",s.Length);
        using var pv=pm.CreateViewAccessor(); using var gv=gm.CreateViewAccessor(); using var sv=sm.CreateViewAccessor();
        pv.WriteArray(0,p,0,p.Length);gv.WriteArray(0,g,0,g.Length);sv.WriteArray(0,s,0,s.Length);
        using var reader=new AssettoProvider(game,prefix,false); Thread.Sleep(710);
        check(reader.Read()?.Game==game,game+" Windows named shared memory integration");
        using var gated=new AssettoProvider(game,prefix,true);Thread.Sleep(710);
        // Fake mappings alone must not be confused with a running selected game.
        var running=System.Diagnostics.Process.GetProcessesByName(game=="AC"?"acs":"AC2-Win64-Shipping");
        if(running.Length==0) check(gated.Read()==null,game+" process identity gate blocks unrelated shared memory");
        foreach(var process in running) process.Dispose();
    }
    static void VerifyAms(Action<bool,string> check)
    {
        var b=new byte[AmsLayout.Size];
        I(b,AmsLayout.mVersion,14);I(b,AmsLayout.mGameState,2);I(b,AmsLayout.mNumParticipants,1);
        I(b,AmsLayout.mSessionState,5);I(b,AmsLayout.mRaceState,2);I(b,AmsLayout.mSequenceNumber,2);
        F(b,AmsLayout.mTrackLength,4200);F(b,AmsLayout.mFuelCapacity,100);F(b,AmsLayout.mFuelLevel,.4f);
        F(b,AmsLayout.mSpeed,50);I(b,AmsLayout.mGear,4);F(b,AmsLayout.mSessionDuration,60);F(b,AmsLayout.mEventTimeRemaining,300000);
        S(b,AmsLayout.mCarName,"Oreca 07");S(b,AmsLayout.mCarClassName,"LMP2");S(b,AmsLayout.mTrackLocation,"Test circuit");
        int o=AmsLayout.mParticipantInfo;b[o]=1;S(b,o+1,"Tofa");I(b,o+AmsLayout.Participant_mRacePosition,1);
        F(b,o+AmsLayout.Participant_mCurrentLapDistance,2100);
        var f=AmsProvider.Decode(b,0);
        check(f?.Model=="Oreca 07" && f.Player?.Class=="LMP2" && Math.Abs(f.Fuel!.Value-40)<.001 && f.Inputs?.SpeedKph==180 && f.Remaining==300,
            "AMS2 SDK version 14 fuel fraction, clock, class and speed conversion");
        I(b,AmsLayout.mVersion,13);check(AmsProvider.Decode(b,0)==null,"AMS2 rejects incompatible SDK versions");I(b,AmsLayout.mVersion,14);
        string name="TofuRaceAms-"+Guid.NewGuid();using var map=MemoryMappedFile.CreateNew(name,b.Length);using var view=map.CreateViewAccessor();
        view.WriteArray(0,b,0,b.Length); using var reader=new AmsProvider(name);Thread.Sleep(710);
        check(reader.Read()?.Game=="AMS2","AMS2 Windows shared memory integration");
        view.Write(AmsLayout.mSequenceNumber,3);check(reader.Read()==null,"AMS2 refuses partially written odd-sequence frame");
        view.Write(AmsLayout.mSequenceNumber,4);check(reader.Read()!=null,"AMS2 resumes after writer publishes even sequence");
        Thread.Sleep(3100);check(reader.Read()==null,"AMS2 rejects stale publisher");
        Thread.Sleep(710);check(reader.Read()==null,"AMS2 stale mapping cannot revive without a new sequence");
        Thread.Sleep(710);view.Write(AmsLayout.mSequenceNumber,6);check(reader.Read()!=null,"AMS2 reconnects when publisher advances again");
    }
}

