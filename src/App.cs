using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace VolumeEgo
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Contains("--self-test")) return SelfTests.Run(args.Contains("--test-audio-switch"));
            bool first;
            using (var mutex = new Mutex(true, "Local\\VolumeEgo.Application", out first))
            {
                if (!first) { Native.PostMessage(new IntPtr(0xffff), Native.ShowMessage, IntPtr.Zero, IntPtr.Zero); return 0; }
                try
                {
                    var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    var controller = new AppController(application, args.Contains("--background"));
                    application.Exit += delegate { controller.Dispose(); };
                    application.Run();
                    return 0;
                }
                catch (Exception ex)
                {
                    MessageBox.Show("VolumeEgo could not start.\n\n" + ex.Message, "VolumeEgo", MessageBoxButton.OK, MessageBoxImage.Error);
                    return 1;
                }
            }
        }
    }

    internal sealed class AppController : IDisposable
    {
        private readonly Application app;
        private readonly Window window;
        private readonly Settings settings;
        private readonly AudioService audio = new AudioService();
        private readonly Forms.NotifyIcon tray;
        private readonly System.Drawing.Icon appIcon;
        private readonly DispatcherTimer timer;
        private readonly IntPtr handle;
        private readonly HwndSource source;
        private List<AudioDevice> devices = new List<AudioDevice>();
        private string signature;
        private bool exiting;
        private bool hotkeyRegistered;
        private int hotkeyId = 1;
        private bool refreshing;
        private Window toast;
        private Window activeDialog;
        private Action captureExistingShortcut;

        public AppController(Application application, bool background)
        {
            app = application;
            string warning;
            settings = Settings.Load(Settings.FilePath, out warning);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
                window = (Window)XamlReader.Load(stream);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("App.ico"))
                appIcon = new System.Drawing.Icon(stream);
            window.Icon = Imaging.CreateBitmapSourceFromHIcon(appIcon.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            app.MainWindow = window;
            handle = new WindowInteropHelper(window).EnsureHandle();
            source = HwndSource.FromHwnd(handle);
            source.AddHook(WindowMessage);
            hotkeyRegistered = Native.RegisterHotKey(handle, hotkeyId, settings.Modifiers | 0x4000, settings.Key);
            UpdateShortcut();
            Get<Button>("NextButton").Click += delegate { SwitchNext(); };
            Get<Button>("ShortcutButton").Click += delegate { EditShortcut(); };
            Get<Button>("SettingsButton").Click += delegate { OpenSettings(); };
            Get<Button>("HideButton").Click += delegate { window.Hide(); };
            window.Closing += (sender, e) => { if (!exiting) { e.Cancel = true; window.Hide(); } };
            window.StateChanged += delegate { if (window.WindowState == WindowState.Minimized) window.Hide(); };
            tray = new Forms.NotifyIcon { Icon = appIcon, Text = "VolumeEgo", Visible = true };
            tray.DoubleClick += delegate { ShowWindow(); };
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open VolumeEgo", null, delegate { ShowWindow(); });
            menu.Items.Add("Switch to next output", null, delegate { SwitchNext(); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Quit VolumeEgo", null, delegate { exiting = true; app.Shutdown(); });
            tray.ContextMenuStrip = menu;
            Refresh();
            if (warning != null) Status(warning);
            if (!hotkeyRegistered) Status("That shortcut is already in use. Click the shortcut to choose another combination.");
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += delegate { Refresh(); };
            timer.Start();
            if (!background || !hotkeyRegistered || warning != null) ShowWindow();
        }

        private T Get<T>(string name) where T : FrameworkElement { return (T)window.FindName(name); }
        private void ShowWindow()
        {
            window.Show(); window.WindowState = WindowState.Normal; window.Activate();
            if (activeDialog != null) activeDialog.Activate();
            Refresh();
        }
        private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == 0x0312 && wParam.ToInt32() == hotkeyId)
            {
                if (captureExistingShortcut != null) captureExistingShortcut(); else SwitchNext();
                handled = true;
            }
            if ((uint)message == Native.ShowMessage) { ShowWindow(); handled = true; }
            return IntPtr.Zero;
        }
        private void UpdateShortcut()
        {
            Get<Button>("ShortcutButton").Content = Native.ShortcutLabel(settings.Modifiers, settings.Key) + "   ✎";
            Get<TextBlock>("ShortcutHelp").Text = hotkeyRegistered ? "Works even when this window is closed." : "Shortcut unavailable. Choose a different combination.";
        }
        private void Status(string message)
        {
            Get<TextBlock>("StatusText").Text = message;
            Get<Border>("StatusPanel").Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }
        private void Save()
        {
            try { settings.Save(Settings.FilePath); }
            catch (Exception ex) { Status("Your changes work for this session, but could not be saved: " + ex.Message); }
        }
        private void Refresh()
        {
            if (refreshing) return;
            refreshing = true;
            try
            {
                devices = audio.GetDevices();
                if (!settings.Initialized && devices.Count > 0)
                {
                    settings.SelectedIds = devices.Select(d => d.Id).ToList();
                    settings.Initialized = true;
                    Save();
                }
                var current = devices.FirstOrDefault(d => d.IsDefault);
                Get<TextBlock>("CurrentOutput").Text = current == null ? "No output connected" : current.Name;
                Get<TextBlock>("CurrentOutput").ToolTip = current == null ? null : current.Name;
                string trayText = "VolumeEgo" + (current == null ? "" : " · " + current.Name);
                tray.Text = trayText.Length > 63 ? trayText.Substring(0, 60) + "…" : trayText;
                var newSignature = string.Join("|", devices.Select(d => d.Id + d.Name + d.IsDefault)) + string.Join("|", settings.SelectedIds);
                if (signature != newSignature) { signature = newSignature; RenderDevices(); }
            }
            catch (Exception ex) { Status("Windows audio is unavailable. Reconnect your device or check the Windows Audio service. " + ex.Message); }
            finally { refreshing = false; }
        }
        private void RenderDevices()
        {
            var panel = Get<StackPanel>("DevicesPanel");
            panel.Children.Clear();
            int selected = devices.Count(d => settings.SelectedIds.Contains(d.Id));
            Get<TextBlock>("CountLabel").Text = selected + " selected";
            Get<Button>("NextButton").IsEnabled = selected > 0;
            int disconnected = settings.SelectedIds.Count(id => !devices.Any(d => d.Id == id));
            Get<TextBlock>("CycleHint").Text = selected == 0 ? "Select at least one output to enable switching." : selected == 1 ? "Choose a second output to cycle between devices." : "Cycles in selection order. Disconnected devices are skipped.";
            if (disconnected > 0) Get<TextBlock>("CycleHint").Text += " " + disconnected + " saved output(s) offline.";
            if (devices.Count == 0)
            {
                panel.Children.Add(new TextBlock { Text = "No audio outputs found\n\nConnect headphones, speakers, or a Bluetooth device.\nYour devices will appear here automatically.", Foreground = Brush("#9EAABB"), Margin = new Thickness(18, 24, 18, 24), TextWrapping = TextWrapping.Wrap });
                return;
            }
            foreach (var device in devices)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var check = new CheckBox { IsChecked = settings.SelectedIds.Contains(device.Id), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Include " + device.Name + " in your cycle" };
                AutomationProperties.SetName(check, "Include " + device.Name + " in cycle");
                var item = device;
                check.Click += delegate
                {
                    if (check.IsChecked == true) { if (!settings.SelectedIds.Contains(item.Id)) settings.SelectedIds.Add(item.Id); }
                    else settings.SelectedIds.Remove(item.Id);
                    Save(); signature = null;
                    // Defer rebuilding so the current input event can finish.
                    window.Dispatcher.BeginInvoke(new Action(Refresh));
                };
                row.Children.Add(check);
                var label = new StackPanel { Margin = new Thickness(14, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
                label.Children.Add(new TextBlock { Text = device.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = device.Name });
                int order = settings.SelectedIds.IndexOf(device.Id);
                label.Children.Add(new TextBlock { Text = order < 0 ? "Available output" : "In cycle · " + (order + 1), Foreground = Brush("#9EAABB"), FontSize = 11, Margin = new Thickness(0, 4, 0, 0) });
                Grid.SetColumn(label, 1); row.Children.Add(label);
                FrameworkElement action;
                if (device.IsDefault) action = new TextBlock { Text = "●  Playing", Foreground = Brush("#8CEBD0"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
                else
                {
                    var button = new Button { Content = "Use now", FontSize = 12, Padding = new Thickness(12, 8, 12, 8), VerticalAlignment = VerticalAlignment.Center };
                    AutomationProperties.SetName(button, "Use " + device.Name + " now");
                    button.Click += delegate { SwitchTo(item); };
                    action = button;
                }
                Grid.SetColumn(action, 2); row.Children.Add(action);
                panel.Children.Add(new Border { Child = row, CornerRadius = new CornerRadius(10), Background = Brush(device.IsDefault ? "#1B292D" : "#1A222E"), BorderBrush = Brush(device.IsDefault ? "#3C635B" : "#293443"), BorderThickness = new Thickness(1), Padding = new Thickness(15), Margin = new Thickness(0, 0, 0, 8) });
            }
        }
        private void SwitchNext()
        {
            Refresh();
            var current = devices.FirstOrDefault(d => d.IsDefault);
            var next = Cycle.Next(devices, settings.SelectedIds, current == null ? null : current.Id);
            if (next == null) { Status("Select a connected output to start switching."); ShowToast("No selected output connected", true); return; }
            SwitchTo(next);
        }
        private void SwitchTo(AudioDevice device)
        {
            try
            {
                audio.SetDefault(device.Id);
                Refresh();
                if (!devices.Any(d => d.Id == device.Id && d.IsDefault)) throw new InvalidOperationException("The device did not become the default output.");
                Status(null);
                if (settings.Notifications) ShowToast(device.Name, false);
            }
            catch (Exception ex)
            {
                Status("Could not switch output. " + ex.Message);
                ShowToast("Couldn't switch. Open VolumeEgo to retry.", true);
                Refresh();
            }
        }

        private Window Dialog(string title, double height)
        {
            return new Window { Title = title, Owner = window, Width = 480, Height = height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Brush("#10151D"), Foreground = Brush("#F3F5F8"), FontFamily = new FontFamily("Segoe UI"), FontSize = 14, Resources = window.Resources, ShowInTaskbar = false };
        }
        private void EditShortcut()
        {
            if (activeDialog != null) { activeDialog.Activate(); return; }
            var dialog = Dialog("Change shortcut", 330);
            var panel = new StackPanel { Margin = new Thickness(26) };
            panel.Children.Add(new TextBlock { Text = "Make it your shortcut", FontSize = 23, FontWeight = FontWeights.SemiBold });
            panel.Children.Add(new TextBlock { Text = "Press Ctrl or Alt with another key. Add Shift if you like.", Foreground = Brush("#9EAABB"), Margin = new Thickness(0, 10, 0, 20), TextWrapping = TextWrapping.Wrap });
            var display = new TextBlock { Text = "Press your new shortcut…", FontSize = 20, Foreground = Brush("#8CEBD0"), HorizontalAlignment = HorizontalAlignment.Center };
            panel.Children.Add(new Border { Background = Brush("#1B292D"), Padding = new Thickness(14), CornerRadius = new CornerRadius(10), Child = display });
            var error = new TextBlock { Margin = new Thickness(0, 12, 0, 12), Foreground = Brush("#FFE0A3"), TextWrapping = TextWrapping.Wrap, FontSize = 12, MinHeight = 32 };
            panel.Children.Add(error);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = "Cancel", Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
            var save = new Button { Content = "Save shortcut", IsEnabled = false, Background = Brush("#8CEBD0"), Foreground = Brush("#12372D") };
            buttons.Children.Add(cancel); buttons.Children.Add(save); panel.Children.Add(buttons);
            uint newModifiers = 0, newKey = 0;
            captureExistingShortcut = delegate
            {
                newModifiers = settings.Modifiers; newKey = settings.Key;
                display.Text = Native.ShortcutLabel(newModifiers, newKey);
                error.Text = "This is your current shortcut."; save.IsEnabled = true;
            };
            dialog.PreviewKeyDown += (sender, e) =>
            {
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Escape) { dialog.Close(); return; }
                if (key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None) return;
                if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt || key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin) return;
                if (Keyboard.Modifiers == ModifierKeys.None && (key == Key.Enter || key == Key.Space)) return;
                e.Handled = true;
                if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0 || (Keyboard.Modifiers & ModifierKeys.Windows) != 0)
                { error.Text = "Include Ctrl or Alt. Windows-key shortcuts are reserved."; save.IsEnabled = false; return; }
                newModifiers = (uint)Keyboard.Modifiers;
                newKey = (uint)KeyInterop.VirtualKeyFromKey(key);
                display.Text = Native.ShortcutLabel(newModifiers, newKey);
                error.Text = ""; save.IsEnabled = true;
            };
            save.Click += delegate
            {
                if (newModifiers == settings.Modifiers && newKey == settings.Key && hotkeyRegistered) { dialog.Close(); return; }
                int newId = hotkeyId == 1 ? 2 : 1;
                if (!Native.RegisterHotKey(handle, newId, newModifiers | 0x4000, newKey))
                { error.Text = "This shortcut is in use by Windows or another app. Try another."; return; }
                if (hotkeyRegistered) Native.UnregisterHotKey(handle, hotkeyId);
                hotkeyId = newId; hotkeyRegistered = true;
                settings.Modifiers = newModifiers; settings.Key = newKey;
                Status(null); Save(); UpdateShortcut(); dialog.Close();
            };
            dialog.Content = panel; activeDialog = dialog;
            try { dialog.ShowDialog(); } finally { activeDialog = null; captureExistingShortcut = null; }
        }
        private void OpenSettings()
        {
            if (activeDialog != null) { activeDialog.Activate(); return; }
            var dialog = Dialog("VolumeEgo settings", 370);
            var panel = new StackPanel { Margin = new Thickness(26) };
            panel.Children.Add(new TextBlock { Text = "A little more automatic", FontSize = 23, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 24) });
            var startup = new CheckBox { Content = "Start when I sign in to Windows", IsChecked = StartupEnabled(), Margin = new Thickness(0, 0, 0, 18) };
            var notifications = new CheckBox { Content = "Show the output name after switching", IsChecked = settings.Notifications, Margin = new Thickness(0, 0, 0, 22) };
            panel.Children.Add(startup); panel.Children.Add(notifications);
            panel.Children.Add(new TextBlock { Text = "Closing the window keeps your shortcut active.\nTo quit, right-click the VolumeEgo tray icon.\n\nVolumeEgo 1.0 · All preferences stay on this PC.", Foreground = Brush("#9EAABB"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 20) });
            var done = new Button { Content = "Done", HorizontalAlignment = HorizontalAlignment.Right, IsCancel = true };
            panel.Children.Add(done);
            startup.Click += delegate
            {
                try { SetStartup(startup.IsChecked == true); }
                catch (Exception ex) { startup.IsChecked = StartupEnabled(); MessageBox.Show(dialog, "Couldn't change startup: " + ex.Message, "VolumeEgo"); }
            };
            notifications.Click += delegate { settings.Notifications = notifications.IsChecked == true; Save(); };
            dialog.Content = panel; activeDialog = dialog;
            try { dialog.ShowDialog(); } finally { activeDialog = null; }
        }
        private static bool StartupEnabled()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) return key != null && key.GetValue("VolumeEgo") != null;
        }
        private static void SetStartup(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                if (enabled) key.SetValue("VolumeEgo", "\"" + Assembly.GetExecutingAssembly().Location + "\" --background");
                else key.DeleteValue("VolumeEgo", false);
            }
        }
        private void ShowToast(string name, bool error)
        {
            if (toast != null) toast.Close();
            var content = new StackPanel();
            content.Children.Add(new TextBlock { Text = error ? "VOLUMEEGO" : "OUTPUT SWITCHED", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Brush(error ? "#FFE0A3" : "#8CEBD0"), Margin = new Thickness(0, 0, 0, 6) });
            content.Children.Add(new TextBlock { Text = name, FontSize = 16, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap });
            var notification = new Window { Width = 350, SizeToContent = SizeToContent.Height, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false, Topmost = true, FontFamily = new FontFamily("Segoe UI"), Content = new Border { Background = Brush("#1B292D"), BorderBrush = Brush("#3C635B"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(20, 16, 20, 16), Child = content } };
            notification.Loaded += delegate { notification.Left = SystemParameters.WorkArea.Right - notification.ActualWidth - 20; notification.Top = SystemParameters.WorkArea.Bottom - notification.ActualHeight - 20; };
            var expiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            expiry.Tick += delegate { notification.Close(); };
            notification.Closed += delegate { expiry.Stop(); if (toast == notification) toast = null; };
            toast = notification; notification.Show(); expiry.Start();
        }
        private static SolidColorBrush Brush(string color) { return (SolidColorBrush)new BrushConverter().ConvertFromString(color); }
        public void Dispose()
        {
            timer.Stop();
            if (hotkeyRegistered) Native.UnregisterHotKey(handle, hotkeyId);
            source.RemoveHook(WindowMessage);
            if (toast != null) toast.Close();
            tray.Visible = false; tray.ContextMenuStrip.Dispose(); tray.Dispose(); appIcon.Dispose();
        }
    }
}
