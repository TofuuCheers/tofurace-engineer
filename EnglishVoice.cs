using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TofuRace;
internal sealed class EnglishVoice : IDisposable
{
    internal record Option(string Id, string Description);
    object? sapi;
    string selectedId = "";
    int playingPriority;
    public IReadOnlyList<Option> Options { get; private set; } = Array.Empty<Option>();
    public string Error { get; private set; } = "";
    public EnglishVoice()
    {
        try
        {
            var options = new List<Option>();
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var tokens = hive.OpenSubKey(@"SOFTWARE\Microsoft\Speech\Voices\Tokens");
                if (tokens == null) continue;
                foreach (var name in tokens.GetSubKeyNames())
                {
                    using var token = tokens.OpenSubKey(name);
                    using var attributes = token?.OpenSubKey("Attributes");
                    if (attributes?.GetValue("Gender") is not string gender || !gender.Equals("Female", StringComparison.OrdinalIgnoreCase) ||
                        attributes.GetValue("Language") is not string language || !IsEnglish(language)) continue;
                    var description = token?.GetValue(null) as string ?? attributes.GetValue("Name") as string ?? name;
                    options.Add(new(tokens.Name + "\\" + name, description));
                }
            }
            Options = options.OrderBy(x => x.Description).ToArray();
            if (Options.Count > 0) sapi = NewCom("SAPI.SpVoice");
        }
        catch (Exception ex) { Error = ex.Message; }
    }
    internal static bool IsEnglish(string value)
    {
        foreach (var code in value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(code, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int lcid)) continue;
            try { if (CultureInfo.GetCultureInfo(lcid).TwoLetterISOLanguageName == "en") return true; }
            catch (CultureNotFoundException) { }
        }
        return false;
    }
    public void Speak(string voice, VoiceCall call, bool preview = false)
    {
        var option = Options.FirstOrDefault(v => v.Id == voice) ?? Options.FirstOrDefault();
        if (sapi == null || option == null) return;
        try
        {
            dynamic sp = sapi;
            dynamic status = sp.Status;
            bool busy;
            try { busy = (int)status.RunningState == 2; }
            finally { Release(status); }
            if (busy && !preview && (call.Priority < 3 || call.Priority < playingPriority)) return;
            if (!string.Equals(selectedId, option.Id, StringComparison.OrdinalIgnoreCase))
            {
                SetVoice(sp, option);
                selectedId = option.Id;
            }
            sp.Speak(call.Text, 3);
            playingPriority = call.Priority;
            Error = "";
        }
        catch (Exception ex) { Error = ex.Message; }
    }
    static object NewCom(string name) => Activator.CreateInstance(Type.GetTypeFromProgID(name, true)!)!;
    static void SetVoice(dynamic sp, Option option)
    {
        dynamic token = NewCom("SAPI.SpObjectToken");
        try { token.SetId(option.Id, "", false); sp.Voice = token; }
        finally { Release(token); }
    }
    public bool VerifySynthesis(string path)
    {
        if (Options.FirstOrDefault() is not { } option) return false;
        dynamic sp = NewCom("SAPI.SpVoice");
        dynamic stream = NewCom("SAPI.SpFileStream");
        try
        {
            SetVoice(sp, option);
            stream.Open(path, 3, false);
            try { sp.AudioOutputStream = stream; sp.Speak("Radio check. Car left.", 0); }
            finally { stream.Close(); }
            using var file = File.OpenRead(path);
            Span<byte> riff = stackalloc byte[4];
            return file.Length > 44 && file.Read(riff) == 4 && riff.SequenceEqual("RIFF"u8);
        }
        finally { Release(sp); Release(stream); }
    }
    static void Release(object? value)
    {
        if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }
    public void Dispose() { Release(sapi); sapi = null; }
}

