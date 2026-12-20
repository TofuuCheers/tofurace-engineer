using System;
using System.Collections.Generic;
using System.Linq;

namespace TofuRace;

public sealed class StintReview
{
    public record Lap(int Number, double Seconds, double? Fuel, double? Energy, double? Temperature, string Note);
    readonly Queue<Lap> laps = new();
    Frame? previous;
    bool complete;
    string note = "";
    double? fuel, energy;
    double? priorHeading;
    double turn, lastSpin = -1000;
    bool recovering, afterPit;
    int samples;
    double? entryAverage;
    public bool Quiet { get; set; }
    public IEnumerable<Lap> Laps => laps.Reverse();
    public double? Pace => samples >= 3 ? laps.Where(l => l.Note == "").TakeLast(samples).Select(l => (double?)l.Seconds).Average() : null;

    public VoiceCall? Update(Frame f, string style, bool banter, bool radioBusy)
    {
        if (f.Player is not {} car) { previous = null; complete = false; return null; }
        var old = previous?.Player;
        if (previous == null || old == null || f.Game != previous.Game || f.Source != previous.Source || f.Track != previous.Track || f.Session != previous.Session || f.Model != previous.Model || old.Id != car.Id || f.Clock < previous.Clock || car.Lap < old.Lap)
        {
            laps.Clear(); complete = false; samples = 0; afterPit = recovering = Quiet = false;
            priorHeading = null; turn = 0; lastSpin = -1000; note = ""; previous = f;
            return null;
        }
        if (f.Clock == previous.Clock) return null;
        var oldPose = previous.Pose;
        double dt = f.Clock - previous.Clock;
        previous = f;
        if (car.Pit || old.Pit) note = "Pit";
        else if (f.Phase != 5 || f.LocalYellow || radioBusy || dt > 2 || car.Damage > old.Damage) { if(note == "") note = "Interrupted"; }
        if (car.Pit && !old.Pit) { entryAverage = Pace; afterPit = true; samples = 0; }
        VoiceCall? call = null;
        if (car.Lap != old.Lap)
        {
            Quiet = false;
            if (complete && car.Lap == old.Lap + 1 && car.Last is >20 and <1200)
            {
                var temp = f.Tires.Select(t => t.Celsius).Max();
                if(laps.Count == 5) laps.Dequeue();
                laps.Enqueue(new(car.Lap,car.Last,Used(fuel,f.Fuel),Used(energy,f.Energy),temp,note));
                if(note == "") samples = Math.Min(5,samples + 1);
                if(Pace is double pace && afterPit && laps.Count(l => l.Note == "") >= 3)
                {
                    afterPit = false;
                    var comparison = entryAverage is not double baseline ? "We've got a baseline for this stint now." : pace < baseline - .4 ? "We're quicker than before the stop." : pace > baseline + .4 ? "We're a little slower than before the stop." : "Pace is close to the previous stint.";
                    call = new("post-pit", $"Three clean laps since the stop. We're averaging {pace:0.0} seconds. {comparison}",1);
                }
            }
            fuel=f.Fuel; energy=f.Energy; complete=true; note=car.Pit || old.Pit ? "Pit" : "";
        }
        if (f.Game != "LMU" || f.Source == "SIMULATION" || f.Pose is not {} pose || car.Pit || f.Phase != 5 || dt > .6)
        { priorHeading=null; turn=0; recovering=false; return call; }
        double heading=Math.Atan2(pose.BackX,pose.BackZ);
        if (priorHeading is double prior && dt >= .04)
        {
            var angle=Math.Abs(Math.IEEERemainder(heading-prior,Math.Tau));
            double dx = pose.X - (oldPose?.X ?? pose.X), dz = pose.Z - (oldPose?.Z ?? pose.Z);
            double distance = Math.Sqrt(dx*dx+dz*dz);
            bool sideways = distance > .5 && -(dx*pose.BackX + dz*pose.BackZ) / distance < .55;
            turn = angle/dt > 1.5 && sideways && car.Speed is >4 and <52 ? turn+angle : Math.Max(0,turn-dt*3);
            if(turn > 1.65 && f.Clock-lastSpin>12)
            {
                bool repeated=f.Clock-lastSpin<150;
                lastSpin=f.Clock; recovering=true; note="Possible spin"; turn=0;
                call=new("possible-spin", repeated && style=="Tough Love" ? "Easy. Another big slide. Let's get one clean lap together." : style=="Calm" ? "Let the car settle before you rejoin." : "Big slide. Let it settle and check the traffic.",2);
            }
            else if(recovering && f.Clock-lastSpin>5 && angle/dt<.3 && car.Speed is >12 && !radioBusy && !f.LocalYellow)
            {
                recovering=false;
                call=new("spin-recovery",banter && car.Damage==0 ? "Nice pirouette. Let's keep it pointed forward now." : "Alright, reset. Build the pace back up.",1);
            }
        }
        priorHeading=heading;
        return call;
    }

    static double? Used(double? start,double? end) => start-end is >0 and var amount ? amount : null;
}
