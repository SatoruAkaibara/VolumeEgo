using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VolumeEgo
{
    internal static class SelfTests
    {
        public static int Run(bool testSwitch)
        {
            var log = new List<string>();
            string temp = Path.Combine(Path.GetTempPath(), "VolumeEgo-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var a = new AudioDevice { Id = "a", Name = "Headphones" };
                var b = new AudioDevice { Id = "b", Name = "Speakers" };
                var c = new AudioDevice { Id = "c", Name = "Monitor" };
                var available = new List<AudioDevice> { a, b, c };
                var selected = new List<string> { "b", "offline", "a" };
                Check(Cycle.Next(available, selected, "b") == a, "Cycle skips offline devices and follows selection order", log);
                Check(Cycle.Next(available, selected, "a") == b, "Cycle wraps around", log);
                Check(Cycle.Next(available, selected, "c") == b, "Unselected current device starts at first selection", log);
                Check(Cycle.Next(available, selected, null) == b, "No default starts at first selection", log);
                Check(Cycle.Next(available, new List<string>(), "a") == null, "No selection is handled", log);
                Check(Cycle.Next(new List<AudioDevice>(), selected, "a") == null, "Disconnected outputs are handled", log);
                Check(Cycle.Next(available, new List<string> { "a" }, "a") == a, "Single selection is stable", log);
                string warning;
                var defaults = Settings.Load(Path.Combine(temp, "missing.json"), out warning);
                Check(defaults.Modifiers == 3 && defaults.Key == 32 && defaults.Notifications && warning == null, "First-run defaults", log);
                string path = Path.Combine(temp, "settings.json");
                var settings = new Settings { SelectedIds = selected, Initialized = true, Notifications = false, Modifiers = 6, Key = 75 };
                settings.Save(path);
                var loaded = Settings.Load(path, out warning);
                Check(warning == null && loaded.SelectedIds.SequenceEqual(selected) && loaded.Modifiers == 6 && loaded.Key == 75 && !loaded.Notifications && loaded.Initialized, "Preferences round-trip and preserve cycle order", log);
                settings.Key = 76; settings.Save(path);
                Check(Settings.Load(path, out warning).Key == 76, "Atomic replacement of saved preferences", log);
                File.WriteAllText(path, "{broken");
                Check(Settings.Load(path, out warning).Key == 32 && warning != null, "Corrupt preferences recover safely", log);
                settings.Modifiers = 0; settings.Save(path);
                Check(Settings.Load(path, out warning).Modifiers == 3 && warning != null, "Invalid shortcuts recover safely", log);
                Check(Native.ShortcutLabel(3, 32) == "Ctrl + Alt + Space", "Shortcut formatting", log);
                var audio = new AudioService();
                var outputs = audio.GetDevices();
                Check(outputs.Select(d => d.Id).Distinct().Count() == outputs.Count, "Windows Core Audio enumeration", log);
                foreach (var output in outputs) log.Add("DEVICE: " + output.Name + (output.IsDefault ? " [default]" : ""));
                // Opt-in integration test reapplies the existing media default, then restores each role.
                if (testSwitch)
                {
                    var current = outputs.FirstOrDefault(d => d.IsDefault);
                    if (current == null) log.Add("SKIP: No default output available for switching test");
                    else
                    {
                        var previous = GetRoleDefaults();
                        try
                        {
                            audio.SetDefault(current.Id);
                            Check(audio.GetDevices().Any(d => d.Id == current.Id && d.IsDefault), "PolicyConfig switches and verifies Windows output", log);
                        }
                        finally { RestoreRoleDefaults(previous); }
                    }
                }
                log.Add("ALL TESTS PASSED");
                File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-results.txt"), log);
                return 0;
            }
            catch (Exception ex)
            {
                log.Add("FAIL: " + ex);
                File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "test-results.txt"), log);
                return 1;
            }
            finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
        }
        private static void Check(bool condition, string description, List<string> log)
        {
            if (!condition) throw new InvalidOperationException(description);
            log.Add("PASS: " + description);
        }
        private static string[] GetRoleDefaults()
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            var result = new string[3];
            try
            {
                for (int role = 0; role < 3; role++)
                {
                    IMMDevice device;
                    if (enumerator.GetDefaultAudioEndpoint(0, role, out device) != 0) continue;
                    try { System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(device.GetId(out result[role])); }
                    finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(device); }
                }
            }
            finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(enumerator); }
            return result;
        }
        private static void RestoreRoleDefaults(string[] ids)
        {
            var policy = (IPolicyConfig)new PolicyConfigClient();
            try { for (int role = 0; role < 3; role++) if (ids[role] != null) System.Runtime.InteropServices.Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(ids[role], role)); }
            finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(policy); }
        }
    }
}
