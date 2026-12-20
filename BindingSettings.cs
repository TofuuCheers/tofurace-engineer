using System.Collections.Generic;
namespace TofuRace;
public sealed record InputBinding(int Key = 0, uint Modifiers = 0, int Device = -1, int Button = -1)
{
    public bool Valid => Device >= 0 ? Device < 16 && Button >= 0 && Button < 32 : Key >= 1 && Key <= 254 && (Modifiers & ~15u) == 0;
    public static Dictionary<string, InputBinding> Defaults() => new()
    {
        ["Radio Check"] = new(0x77, 3),
        ["Show / hide overlays"] = new(0x78, 3)
    };
    public static uint Pressed(uint previous, uint current) => current & ~previous;
}
