using System;
using System.Runtime.InteropServices;
using System.Windows.Input;

namespace VolumeEgo
{
    internal static class Native
    {
        [DllImport("user32.dll", SetLastError = true)] internal static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll", SetLastError = true)] internal static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll")] internal static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        internal static readonly uint ShowMessage = RegisterWindowMessage("VolumeEgo.Show.1");
        internal static string ShortcutLabel(uint modifiers, uint key)
        {
            string text = "";
            if ((modifiers & 2) != 0) text += "Ctrl + ";
            if ((modifiers & 1) != 0) text += "Alt + ";
            if ((modifiers & 4) != 0) text += "Shift + ";
            var value = KeyInterop.KeyFromVirtualKey((int)key);
            string label = value == System.Windows.Input.Key.Space ? "Space" : value.ToString();
            if (label.Length == 2 && label[0] == 'D' && char.IsDigit(label[1])) label = label.Substring(1);
            return text + label;
        }
    }
}
