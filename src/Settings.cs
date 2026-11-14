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
        [DataMember] public bool Notifications = true;
        [DataMember] public bool Initialized;
        public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VolumeEgo");
        public static readonly string FilePath = Path.Combine(Folder, "settings.json");

        public static Settings Load(string path, out string warning)
        {
            warning = null;
            if (!File.Exists(path)) return new Settings();
            try
            {
                using (var stream = File.OpenRead(path))
                {
                    var settings = (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(stream);
                    if (settings == null || settings.SelectedIds == null || settings.Key < 1 || settings.Key > 254 ||
                        settings.Modifiers == 0 || (settings.Modifiers & ~7u) != 0)
                        throw new SerializationException("Invalid settings.");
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
