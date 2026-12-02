using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace VolumeEgo
{
    [DataContract]
    public sealed class Settings
    {
        [DataMember] public List<string> SelectedIds = new List<string>();
        [DataMember] public uint Modifiers = 3;
        [DataMember] public uint Key = 32;
        [DataMember] public uint VolumeUpModifiers = 3;
        [DataMember] public uint VolumeUpKey = 38;
        [DataMember] public uint VolumeDownModifiers = 3;
        [DataMember] public uint VolumeDownKey = 40;
        [DataMember] public uint MuteModifiers = 3;
        [DataMember] public uint MuteKey = 77;
        [DataMember] public int VolumeStepPercent = 6;
        [DataMember] public bool Notifications = true;
        [DataMember] public bool ShowVolumeHud = true;
        [DataMember] public bool DarkMode = true;
        [DataMember] public bool Initialized;
        public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VolumeEgo");
        public static readonly string FilePath = Path.Combine(Folder, "settings.json");

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            SelectedIds = new List<string>();
            Modifiers = 3;
            Key = 32;
            VolumeUpModifiers = 3;
            VolumeUpKey = 38;
            VolumeDownModifiers = 3;
            VolumeDownKey = 40;
            MuteModifiers = 3;
            MuteKey = 77;
            VolumeStepPercent = 6;
            Notifications = true;
            ShowVolumeHud = true;
            DarkMode = true;
            Initialized = false;
        }

        public static bool IsValidShortcut(uint modifiers, uint key)
        {
            return key >= 1 && key <= 254 && modifiers != 0 && (modifiers & ~7u) == 0;
        }

        public static Settings Load(string path, out string warning)
        {
            warning = null;
            if (!File.Exists(path)) return new Settings();
            try
            {
                using (var stream = File.OpenRead(path))
                {
                    var settings = (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(stream);
                    if (settings == null || settings.SelectedIds == null ||
                        !IsValidShortcut(settings.Modifiers, settings.Key) ||
                        !IsValidShortcut(settings.VolumeUpModifiers, settings.VolumeUpKey) ||
                        !IsValidShortcut(settings.VolumeDownModifiers, settings.VolumeDownKey) ||
                        !IsValidShortcut(settings.MuteModifiers, settings.MuteKey))
                        throw new SerializationException("Invalid settings.");
                    if (settings.VolumeStepPercent < 1 || settings.VolumeStepPercent > 25)
                        settings.VolumeStepPercent = 6;
                    var unique = new List<string>();
                    foreach (var id in settings.SelectedIds) if (!string.IsNullOrEmpty(id) && !unique.Contains(id)) unique.Add(id);
                    settings.SelectedIds = unique;
                    return settings;
                }
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is SerializationException || ex is ArgumentException || ex is UnauthorizedAccessException)) throw;
                warning = "Your saved preferences could not be read. Default settings are in use.";
                return new Settings();
            }
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".tmp";
            using (var stream = File.Create(temporary)) new DataContractJsonSerializer(typeof(Settings)).WriteObject(stream, this);
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
    }
}
