using System;
using System.Linq;
namespace TofuRace;
public static class Radio14
{
    public static double Hot(Frame f, Profile p, Tire t)
    {
        var compound = (p.Compound == "Auto" ? t.Compound : p.Compound).ToLowerInvariant();
        if (!p.AutoTemps || f.Game != "LMU") return p.HighTemp;
        if (compound.Contains("wet") || compound.Contains("rain")) return 75;
        return p.Class is "Hypercar" or "LMP2" ? 100 : p.Class is "LMGT3" or "GTE" ? 110 : p.HighTemp;
    }
    public static string Damage(int mask)
    {
        string[] wheels = {"Front left", "Front right", "Rear left", "Rear right"};
        for(int i=0;i<4;i++) if((mask & (1<<(21+i)))!=0) return wheels[i]+" wheel's gone. Take it easy and box if you can.";
        for(int i=0;i<4;i++) if((mask & (1<<(17+i)))!=0) return wheels[i]+" tire's flat. Box this lap.";
        return "We've picked up some body damage. Get it checked when you pit.";
    }
}
public sealed class PitRadio
{
    string session="";
    bool pit, enough;
    int lap=-1;
    double best, last=-1000;
    public VoiceCall? Update(Frame f, Profile p, Plan plan)
    {
        if(f.Player is not {} car) return null;
        string key=$"{f.Source}/{f.Game}/{f.Track}/{f.Session}/{f.Model}";
        if(key!=session || car.Lap<lap) {session=key;pit=car.Pit;lap=car.Lap;best=car.Best;enough=false;last=-1000;return null;}
        string? text=null;
        bool entered=car.Pit&&!pit;
        if(entered)
        {
            if(car.Damage is >0) text="We've got damage. Get the car checked while we're stopped.";
            else if(f.Tires.Any(t=>t.Celsius>=Radio14.Hot(f,p,t))) text="The tires are running hot. Check them before the next stint.";
            else text="Let's get the stop done. Keep an eye on the fuel target.";
        }
        var resources=new[]{plan.Fuel,plan.Energy}.OfType<ResourcePlan>().ToArray();
        bool sufficient=resources.Length>0 && resources.All(r=>r.Balance>=0);
        if(!car.Pit && sufficient&&!enough && f.Session>=10) text="Consumption looks good to the flag. Keep this pace.";
        if(!car.Pit && car.Lap>lap && best>20 && car.Best>20 && car.Best<best-.05) text="That's your best lap. Keep that rhythm.";
        pit=car.Pit;lap=car.Lap;best=car.Best;enough=sufficient;
        if(text==null || f.Clock-last<30) return null;
        last=f.Clock;return new("pit-briefing",text,entered?2:1);
    }
}
