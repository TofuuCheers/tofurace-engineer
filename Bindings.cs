using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace TofuRace;
internal sealed partial class Dashboard
{
    static readonly string[] Actions = new[] { "Radio Check", "Strategy Update", "Car Condition", "Repeat last call", "Got it, boxing", "Quiet for a lap", "Show / hide overlays", "Toggle edit mode", "Toggle speech" }
        .Concat(Settings.Names.Select(n => "Overlay: " + n)).ToArray();
    readonly Dictionary<int,string> hotkeys = new();
    readonly Dictionary<string,string> bindErrors = new();
    readonly Dictionary<int,uint> previousButtons = new();
    readonly DispatcherTimer inputTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    string? captureAction;
    DateTime captureUntil;
    TextBlock? bindingHint;

    void StartBindings()
    {
        ApplyBindings();
        PreviewKeyDown += CaptureKey;
        inputTimer.Tick += (_,_) => PollButtons();
        inputTimer.Start();
    }
    void StopBindings()
    {
        inputTimer.Stop();
        if(source != null) foreach(int id in hotkeys.Keys) UnregisterHotKey(source.Handle,id);
        hotkeys.Clear();
    }
    void ApplyBindings()
    {
        if(source == null) return;
        foreach(int id in hotkeys.Keys) UnregisterHotKey(source.Handle,id);
        hotkeys.Clear(); bindErrors.Clear();
        foreach(var pair in C.Bindings)
        {
            if(!Actions.Contains(pair.Key) || pair.Value == null || !pair.Value.Valid) continue;
            var bind=pair.Value;
            if(bind.Device >= 0) continue;
            int id=0x800+Array.IndexOf(Actions,pair.Key);
            if(RegisterHotKey(source.Handle,id,bind.Modifiers|0x4000,(uint)bind.Key)) hotkeys[id]=pair.Key;
            else bindErrors[pair.Key]="Unavailable / conflict (Windows " + Marshal.GetLastWin32Error() + ")";
        }
        shortcut.Text="Settings > Key Bindings";
    }
    void RunBinding(string action)
    {
        if(captureAction != null) return;
        switch(action)
        {
            case "Show / hide overlays": visible=!visible; editing=false; SyncOverlays(); break;
            case "Toggle edit mode": editing=!editing; SyncOverlays(); break;
            case "Toggle speech": C.Speech=!C.Speech; if(!smoke) model.Save(); break;
            default:
                if(action.StartsWith("Overlay: "))
                {
                    string name=action.Substring(9);
                    if(C.Overlays.TryGetValue(name,out var config) && Simulators.Supports(C.Game,name))
                    { config.Enabled=!config.Enabled; SyncOverlays(); if(!smoke) model.Save(); }
                }
                else model.Radio(action);
                break;
        }
        if(action.StartsWith("Overlay: ") || action is "Show / hide overlays" or "Toggle edit mode" or "Toggle speech") Navigate(selected);
    }
    void CaptureKey(object sender, KeyEventArgs e)
    {
        if(captureAction == null) return;
        var key=e.Key==Key.System ? e.SystemKey : e.Key;
        e.Handled=true;
        if(key==Key.Escape) { CancelCapture("Binding cancelled."); return; }
        if(key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        uint mods=0;
        if(Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) mods|=1;
        if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) mods|=2;
        if(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) mods|=4;
        if(Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) mods|=8;
        FinishCapture(new(KeyInterop.VirtualKeyFromKey(key),mods));
    }
    void FinishCapture(InputBinding binding)
    {
        string? action=captureAction;
        if(action==null || !binding.Valid) return;
        var duplicate=C.Bindings.FirstOrDefault(p=>p.Key!=action && p.Value==binding);
        if(duplicate.Key != null) { if(bindingHint!=null) bindingHint.Text="Already used by " + duplicate.Key + ". Choose another button or clear that binding."; return; }
        C.Bindings[action]=binding; captureAction=null;
        if(!smoke) model.Save(); ApplyBindings(); Navigate("Settings");
    }
    void CancelCapture(string message)
    {
        captureAction=null; ApplyBindings();
        if(bindingHint!=null) bindingHint.Text=message;
    }
    static string Describe(InputBinding b)
    {
        if(b.Device>=0) return $"Controller {b.Device+1} / Button {b.Button+1}";
        return ((b.Modifiers&2)!=0?"Ctrl + ":"")+((b.Modifiers&1)!=0?"Alt + ":"")+((b.Modifiers&4)!=0?"Shift + ":"")+((b.Modifiers&8)!=0?"Win + ":"")+KeyInterop.KeyFromVirtualKey(b.Key);
    }
    void BindingsPage(StackPanel host)
    {
        var panel=Section(host,"Key Bindings");
        panel.Children.Add(Label("Click Bind, then press a keyboard shortcut or a wheel/controller button. Escape cancels. Bindings apply across games.",13,Theme.Muted,wrap:true));
        bindingHint=Label("Controller buttons use Windows joystick support (up to 32 buttons per device). Recheck the controller number after changing USB ports. Keyboard conflicts appear below the action.",12,Theme.Muted,wrap:true);
        panel.Children.Add(bindingHint);
        foreach(string action in Actions)
        {
            var row=new StackPanel { Margin=new Thickness(0,7,0,3) };
            row.Children.Add(Label(action,14,Theme.Ink));
            row.Children.Add(Label(C.Bindings.TryGetValue(action,out var b) && b != null ? Describe(b) : "Not bound",12,Theme.Accent));
            if(bindErrors.TryGetValue(action,out var error)) row.Children.Add(Label(error,12,Theme.Warning));
            var buttons=new WrapPanel();
            buttons.Children.Add(Button("Bind",()=>
            {
                captureAction=action; captureUntil=DateTime.UtcNow.AddSeconds(20);
                foreach(int id in hotkeys.Keys) UnregisterHotKey(source!.Handle,id);
                hotkeys.Clear(); PollButtons(true);
                bindingHint.Text="Press a key or controller button for " + action + " (20 seconds, Esc cancels).";
                Focus();
            }));
            buttons.Children.Add(Button("Clear",()=> { CancelCapture(""); C.Bindings.Remove(action); if(!smoke)model.Save(); ApplyBindings(); Navigate("Settings"); }));
            row.Children.Add(buttons); panel.Children.Add(row);
        }
    }
    void PollButtons(bool baseline=false)
    {
        if(captureAction!=null && DateTime.UtcNow>captureUntil) CancelCapture("Binding timed out. Click Bind to try again.");
        int count=(int)Math.Min(16,joyGetNumDevs());
        for(int device=0;device<count;device++)
        {
            var state=new JoyInfo { Size=(uint)Marshal.SizeOf<JoyInfo>(), Flags=0x80 };
            if(joyGetPosEx((uint)device,ref state)!=0) { previousButtons.Remove(device); continue; }
            bool known=previousButtons.TryGetValue(device,out uint old);
            previousButtons[device]=state.Buttons;
            if(baseline || !known) continue;
            uint pressed=InputBinding.Pressed(old,state.Buttons);
            if(pressed==0) continue;
            for(int button=0;button<32;button++)
            {
                if((pressed&(1u<<button))==0) continue;
                if(captureAction!=null) { FinishCapture(new(Device:device,Button:button)); return; }
                foreach(var pair in C.Bindings.Where(p=>p.Value?.Device==device && p.Value.Button==button).ToArray()) RunBinding(pair.Key);
            }
        }
    }
    [StructLayout(LayoutKind.Sequential)] struct JoyInfo
    {
        public uint Size,Flags,X,Y,Z,R,U,V,Buttons,ButtonNumber,Pov,Reserved1,Reserved2;
    }
    [DllImport("winmm.dll")] static extern uint joyGetNumDevs();
    [DllImport("winmm.dll")] static extern uint joyGetPosEx(uint id,ref JoyInfo info);
}
