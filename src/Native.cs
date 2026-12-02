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
            string label = FormatKey(value);
            return text + label;
        }

        private static string FormatKey(Key value)
        {
            switch (value)
            {
                case Key.Space: return "Space";
                case Key.Up: return "Up";
                case Key.Down: return "Down";
                case Key.Left: return "Left";
                case Key.Right: return "Right";
                case Key.OemPlus: return "+";
                case Key.OemMinus: return "-";
                case Key.Add: return "Num +";
                case Key.Subtract: return "Num -";
                case Key.OemOpenBrackets: return "[";
                case Key.OemCloseBrackets: return "]";
                case Key.PageUp: return "PgUp";
                case Key.PageDown: return "PgDn";
                case Key.VolumeUp: return "Vol Up";
                case Key.VolumeDown: return "Vol Down";
                case Key.VolumeMute: return "Vol Mute";
                default:
                    string label = value.ToString();
                    if (label.Length == 2 && label[0] == 'D' && char.IsDigit(label[1])) return label.Substring(1);
                    if (label.StartsWith("NumPad") && label.Length == 7) return "Num " + label.Substring(6);
                    return label;
            }
        }
    }
}
