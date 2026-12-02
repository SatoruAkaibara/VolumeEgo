using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace VolumeEgo
{
    public sealed class AudioDevice
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsDefault { get; set; }
    }

    public static class Cycle
    {
        public static AudioDevice Next(IList<AudioDevice> available, IList<string> selected, string current)
        {
            var eligible = new List<AudioDevice>();
            foreach (var id in selected)
                foreach (var device in available)
                    if (device.Id == id) { eligible.Add(device); break; }
            if (eligible.Count == 0) return null;
            int index = eligible.FindIndex(d => d.Id == current);
            return eligible[(index + 1) % eligible.Count];
        }
    }

    public static class VolumeMath
    {
        public static float Clamp(float scalar)
        {
            if (float.IsNaN(scalar) || scalar <= 0f) return 0f;
            if (scalar >= 1f) return 1f;
            return scalar;
        }

        public static float Step(float current, int deltaPercent)
        {
            return Clamp(Clamp(current) + (deltaPercent / 100f));
        }

        public static int ToPercent(float scalar)
        {
            return (int)Math.Round(Clamp(scalar) * 100f);
        }

        public static int ToSegments(float scalar, bool muted, int totalSegments)
        {
            if (muted || totalSegments <= 0) return 0;
            float clamped = Clamp(scalar);
            if (clamped <= 0f) return 0;
            int filled = (int)Math.Ceiling(clamped * totalSegments);
            if (filled < 1) return 1;
            if (filled > totalSegments) return totalSegments;
            return filled;
        }
    }

    public sealed class AudioService
    {
        public List<AudioDevice> GetDevices()
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection collection = null;
            IMMDevice current = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                string defaultId = null;
                if (enumerator.GetDefaultAudioEndpoint(0, 1, out current) == 0)
                    Marshal.ThrowExceptionForHR(current.GetId(out defaultId));
                Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(0, 1, out collection));
                uint count;
                Marshal.ThrowExceptionForHR(collection.GetCount(out count));
                var result = new List<AudioDevice>();
                for (uint i = 0; i < count; i++)
                {
                    IMMDevice device = null;
                    IPropertyStore store = null;
                    try
                    {
                        Marshal.ThrowExceptionForHR(collection.Item(i, out device));
                        string id;
                        Marshal.ThrowExceptionForHR(device.GetId(out id));
                        Marshal.ThrowExceptionForHR(device.OpenPropertyStore(0, out store));
                        var key = new PropertyKey { FormatId = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), PropertyId = 14 };
                        PropVariant value;
                        Marshal.ThrowExceptionForHR(store.GetValue(ref key, out value));
                        string name;
                        try { name = value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : "Audio output"; }
                        finally { PropVariantClear(ref value); }
                        result.Add(new AudioDevice { Id = id, Name = name ?? "Audio output", IsDefault = id == defaultId });
                    }
                    finally { Release(store); Release(device); }
                }
                result.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
                return result;
            }
            finally { Release(current); Release(collection); Release(enumerator); }
        }

        public void SetDefault(string id)
        {
            IPolicyConfig policy = null;
            try
            {
                policy = (IPolicyConfig)new PolicyConfigClient();
                // Keep Windows' general, media, and communications defaults together.
                for (int role = 0; role < 3; role++)
                    Marshal.ThrowExceptionForHR(policy.SetDefaultEndpoint(id, role));
            }
            finally { Release(policy); }
        }

        public float GetMasterVolume()
        {
            return WithEndpointVolume(delegate(IAudioEndpointVolume endpoint)
            {
                float level;
                Marshal.ThrowExceptionForHR(endpoint.GetMasterVolumeLevelScalar(out level));
                return VolumeMath.Clamp(level);
            });
        }

        public void SetMasterVolume(float scalar)
        {
            float clamped = VolumeMath.Clamp(scalar);
            WithEndpointVolume(delegate(IAudioEndpointVolume endpoint)
            {
                Guid context = Guid.Empty;
                Marshal.ThrowExceptionForHR(endpoint.SetMasterVolumeLevelScalar(clamped, ref context));
                return true;
            });
        }

        public bool GetMute()
        {
            return WithEndpointVolume(delegate(IAudioEndpointVolume endpoint)
            {
                bool muted;
                Marshal.ThrowExceptionForHR(endpoint.GetMute(out muted));
                return muted;
            });
        }

        public void SetMute(bool muted)
        {
            WithEndpointVolume(delegate(IAudioEndpointVolume endpoint)
            {
                Guid context = Guid.Empty;
                Marshal.ThrowExceptionForHR(endpoint.SetMute(muted, ref context));
                return true;
            });
        }

        public bool TryGetVolumeState(out int percent, out bool muted)
        {
            int outPercent = 0;
            bool outMuted = false;
            bool ok = TryWithEndpointVolume(delegate(IAudioEndpointVolume endpoint)
            {
                float level;
                Marshal.ThrowExceptionForHR(endpoint.GetMasterVolumeLevelScalar(out level));
                Marshal.ThrowExceptionForHR(endpoint.GetMute(out outMuted));
                outPercent = VolumeMath.ToPercent(level);
            });
            percent = outPercent;
            muted = outMuted;
            return ok;
        }

        public int AdjustMasterVolume(int deltaPercent, out bool muted)
        {
            bool outMuted = false;
            int outPercent = WithEndpointVolume(delegate(IAudioEndpointVolume endpoint)
            {
                float level;
                bool isMuted;
                Marshal.ThrowExceptionForHR(endpoint.GetMasterVolumeLevelScalar(out level));
                Marshal.ThrowExceptionForHR(endpoint.GetMute(out isMuted));
                float next = VolumeMath.Step(level, deltaPercent);
                Guid context = Guid.Empty;
                Marshal.ThrowExceptionForHR(endpoint.SetMasterVolumeLevelScalar(next, ref context));
                if (deltaPercent > 0 && isMuted)
                {
                    Marshal.ThrowExceptionForHR(endpoint.SetMute(false, ref context));
                    isMuted = false;
                }
                outMuted = isMuted;
                return VolumeMath.ToPercent(next);
            });
            muted = outMuted;
            return outPercent;
        }

        public bool ToggleMute(out int percent)
        {
            int outPercent = 0;
            bool nextMuted = WithEndpointVolume(delegate(IAudioEndpointVolume endpoint)
            {
                float level;
                bool isMuted;
                Marshal.ThrowExceptionForHR(endpoint.GetMasterVolumeLevelScalar(out level));
                Marshal.ThrowExceptionForHR(endpoint.GetMute(out isMuted));
                bool target = !isMuted;
                Guid context = Guid.Empty;
                Marshal.ThrowExceptionForHR(endpoint.SetMute(target, ref context));
                outPercent = VolumeMath.ToPercent(level);
                return target;
            });
            percent = outPercent;
            return nextMuted;
        }

        private delegate T EndpointAction<T>(IAudioEndpointVolume endpoint);
        private delegate void EndpointVoidAction(IAudioEndpointVolume endpoint);

        private T WithEndpointVolume<T>(EndpointAction<T> action)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            object rawEndpoint = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(0, 1, out device));
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, IntPtr.Zero, out rawEndpoint));
                return action((IAudioEndpointVolume)rawEndpoint);
            }
            finally { Release(rawEndpoint); Release(device); Release(enumerator); }
        }

        private bool TryWithEndpointVolume(EndpointVoidAction action)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            object rawEndpoint = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                if (enumerator.GetDefaultAudioEndpoint(0, 1, out device) != 0 || device == null) return false;
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                if (device.Activate(ref iid, 23, IntPtr.Zero, out rawEndpoint) != 0 || rawEndpoint == null) return false;
                action((IAudioEndpointVolume)rawEndpoint);
                return true;
            }
            catch { return false; }
            finally { Release(rawEndpoint); Release(device); Release(enumerator); }
        }

        private static void Release(object value) { if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
    }

    [StructLayout(LayoutKind.Sequential)] internal struct PropertyKey { public Guid FormatId; public uint PropertyId; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] internal struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Pointer;
    }
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] internal class MMDeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint state, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr callback);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr callback);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig] int OpenPropertyStore(uint mode, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }
    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] internal class PolicyConfigClient { }
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string id, out IntPtr format);
        [PreserveSig] int GetDeviceFormat(string id, int defaultFormat, out IntPtr format);
        [PreserveSig] int ResetDeviceFormat(string id);
        [PreserveSig] int SetDeviceFormat(string id, IntPtr endpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod(string id, int defaultPeriod, out long period, out long minimum);
        [PreserveSig] int SetProcessingPeriod(string id, ref long period);
        [PreserveSig] int GetShareMode(string id, IntPtr mode);
        [PreserveSig] int SetShareMode(string id, IntPtr mode);
        [PreserveSig] int GetPropertyValue(string id, int store, ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetPropertyValue(string id, int store, ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
        [PreserveSig] int SetEndpointVisibility(string id, int visible);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr client);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr client);
        [PreserveSig] int GetChannelCount(out uint channelCount);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channelNumber, float levelDb, ref Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channelNumber, float level, ref Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channelNumber, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channelNumber, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool isMuted, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool isMuted);
    }
}
