using System;
using System.Collections.Generic;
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
using System.Windows.Media.Effects;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace VolumeEgo
{
    internal enum ShortcutAction
    {
        Switch = 1,
        VolumeUp = 2,
        VolumeDown = 3,
        Mute = 4
    }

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
        private static readonly ShortcutAction[] AllActions = new ShortcutAction[]
        {
            ShortcutAction.Switch,
            ShortcutAction.VolumeUp,
            ShortcutAction.VolumeDown,
            ShortcutAction.Mute
        };

        private readonly Application app;
        private readonly Window window;
        private readonly Settings settings;
        private readonly AudioService audio = new AudioService();
        private readonly Forms.NotifyIcon tray;
        private readonly System.Drawing.Icon appIcon;
        private readonly DispatcherTimer timer;
        private readonly IntPtr handle;
        private readonly HwndSource source;
        private readonly Dictionary<ShortcutAction, int> hotkeyIds = new Dictionary<ShortcutAction, int>();
        private readonly Dictionary<ShortcutAction, bool> hotkeyStates = new Dictionary<ShortcutAction, bool>();

        private List<AudioDevice> devices = new List<AudioDevice>();
        private string signature;
        private bool exiting;
        private bool refreshing;
        private bool updatingSlider;
        private int nextHotkeyId = 10;

        private Window toast;
        private Window activeDialog;
        private Action<ShortcutAction> captureExistingShortcut;

        private Window hudWindow;
        private Border hudSurface;
        private Border[] hudSegments;
        private TextBlock hudGlyph;
        private TextBlock hudLabel;
        private DispatcherTimer hudTimer;

        private Forms.ToolStripMenuItem trayVolUpItem;
        private Forms.ToolStripMenuItem trayVolDownItem;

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

            RegisterAllHotkeys();
            ApplyTheme(settings.DarkMode);
            UpdateShortcutButtons();

            Get<Grid>("TitleBar").MouseLeftButtonDown += OnTitleBarDrag;
            Get<Button>("CloseDotButton").Click += delegate { window.Hide(); };
            Get<Button>("MinimizeDotButton").Click += delegate { window.Hide(); };
            Get<Button>("ThemeButton").Click += delegate
            {
                settings.DarkMode = !settings.DarkMode;
                Save();
                ApplyTheme(settings.DarkMode);
            };
            Get<Button>("NextButton").Click += delegate { SwitchNext(); };
            Get<Button>("MuteButton").Click += delegate { ToggleMute(false); };
            Get<Slider>("VolumeSlider").ValueChanged += OnVolumeSliderChanged;
            Get<Button>("SwitchShortcutBtn").Click += delegate { EditShortcut(ShortcutAction.Switch); };
            Get<Button>("VolumeUpShortcutBtn").Click += delegate { EditShortcut(ShortcutAction.VolumeUp); };
            Get<Button>("VolumeDownShortcutBtn").Click += delegate { EditShortcut(ShortcutAction.VolumeDown); };
            Get<Button>("MuteShortcutBtn").Click += delegate { EditShortcut(ShortcutAction.Mute); };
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
            trayVolUpItem = new Forms.ToolStripMenuItem("Volume Up (+" + settings.VolumeStepPercent + "%)", null, delegate { AdjustVolume(settings.VolumeStepPercent); });
            trayVolDownItem = new Forms.ToolStripMenuItem("Volume Down (-" + settings.VolumeStepPercent + "%)", null, delegate { AdjustVolume(-settings.VolumeStepPercent); });
            menu.Items.Add(trayVolUpItem);
            menu.Items.Add(trayVolDownItem);
            menu.Items.Add("Mute / Unmute", null, delegate { ToggleMute(true); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Quit VolumeEgo", null, delegate { exiting = true; app.Shutdown(); });
            tray.ContextMenuStrip = menu;

            Refresh();
            if (warning != null) Status(warning);
            else UpdateConflictStatus();

            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += delegate { Refresh(); };
            timer.Start();

            bool anyFailed = hotkeyStates.Values.Any(ok => !ok);
            if (!background || anyFailed || warning != null) ShowWindow();
        }

        private T Get<T>(string name) where T : FrameworkElement { return (T)window.FindName(name); }

        private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            var current = e.OriginalSource as DependencyObject;
            while (current != null && current != sender)
            {
                if (current is Button) return;
                current = VisualTreeHelper.GetParent(current);
            }
            window.DragMove();
        }

        private void ShowWindow()
        {
            window.Show();
            window.WindowState = WindowState.Normal;
            window.Activate();
            if (activeDialog != null) activeDialog.Activate();
            Refresh();
        }

        private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == 0x0312)
            {
                int incomingId = wParam.ToInt32();
                foreach (var action in AllActions)
                {
                    int registeredId;
                    if (hotkeyIds.TryGetValue(action, out registeredId) && registeredId == incomingId)
                    {
                        if (captureExistingShortcut != null) captureExistingShortcut(action);
                        else HandleShortcutAction(action);
                        handled = true;
                        break;
                    }
                }
            }
            if ((uint)message == Native.ShowMessage) { ShowWindow(); handled = true; }
            return IntPtr.Zero;
        }

        private void HandleShortcutAction(ShortcutAction action)
        {
            switch (action)
            {
                case ShortcutAction.Switch: SwitchNext(); break;
                case ShortcutAction.VolumeUp: AdjustVolume(settings.VolumeStepPercent); break;
                case ShortcutAction.VolumeDown: AdjustVolume(-settings.VolumeStepPercent); break;
                case ShortcutAction.Mute: ToggleMute(true); break;
            }
        }

        private void RegisterAllHotkeys()
        {
            foreach (var action in AllActions)
            {
                uint mods, key;
                GetShortcut(action, out mods, out key);
                int id = (int)action;
                hotkeyIds[action] = id;
                hotkeyStates[action] = Native.RegisterHotKey(handle, id, mods | HotkeyRepeatFlag(action), key);
            }
        }

        private static uint HotkeyRepeatFlag(ShortcutAction action)
        {
            return (action == ShortcutAction.VolumeUp || action == ShortcutAction.VolumeDown) ? 0u : 0x4000u;
        }

        private void GetShortcut(ShortcutAction action, out uint modifiers, out uint key)
        {
            switch (action)
            {
                case ShortcutAction.Switch: modifiers = settings.Modifiers; key = settings.Key; break;
                case ShortcutAction.VolumeUp: modifiers = settings.VolumeUpModifiers; key = settings.VolumeUpKey; break;
                case ShortcutAction.VolumeDown: modifiers = settings.VolumeDownModifiers; key = settings.VolumeDownKey; break;
                default: modifiers = settings.MuteModifiers; key = settings.MuteKey; break;
            }
        }

        private void SetShortcut(ShortcutAction action, uint modifiers, uint key)
        {
            switch (action)
            {
                case ShortcutAction.Switch: settings.Modifiers = modifiers; settings.Key = key; break;
                case ShortcutAction.VolumeUp: settings.VolumeUpModifiers = modifiers; settings.VolumeUpKey = key; break;
                case ShortcutAction.VolumeDown: settings.VolumeDownModifiers = modifiers; settings.VolumeDownKey = key; break;
                case ShortcutAction.Mute: settings.MuteModifiers = modifiers; settings.MuteKey = key; break;
            }
        }

        private static string ActionTitle(ShortcutAction action)
        {
            switch (action)
            {
                case ShortcutAction.Switch: return "Switch Output";
                case ShortcutAction.VolumeUp: return "Volume Up";
                case ShortcutAction.VolumeDown: return "Volume Down";
                default: return "Mute Toggle";
            }
        }

        private Button ShortcutButtonFor(ShortcutAction action)
        {
            switch (action)
            {
                case ShortcutAction.Switch: return Get<Button>("SwitchShortcutBtn");
                case ShortcutAction.VolumeUp: return Get<Button>("VolumeUpShortcutBtn");
                case ShortcutAction.VolumeDown: return Get<Button>("VolumeDownShortcutBtn");
                default: return Get<Button>("MuteShortcutBtn");
            }
        }

        private void UpdateShortcutButtons()
        {
            foreach (var action in AllActions)
            {
                uint mods, key;
                GetShortcut(action, out mods, out key);
                var btn = ShortcutButtonFor(action);
                bool ok;
                hotkeyStates.TryGetValue(action, out ok);
                string label = Native.ShortcutLabel(mods, key);
                btn.Content = ok ? label : label + "  (Unavailable)";
                btn.Foreground = (Brush)window.Resources[ok ? "TextPrimary" : "WarnText"];
            }
            Get<TextBlock>("VolumeUpCaption").Text = "Increase master volume by " + settings.VolumeStepPercent + "%";
            Get<TextBlock>("VolumeDownCaption").Text = "Decrease master volume by " + settings.VolumeStepPercent + "%";
            if (trayVolUpItem != null) trayVolUpItem.Text = "Volume Up (+" + settings.VolumeStepPercent + "%)";
            if (trayVolDownItem != null) trayVolDownItem.Text = "Volume Down (-" + settings.VolumeStepPercent + "%)";
        }

        private void UpdateConflictStatus()
        {
            var failed = new List<string>();
            foreach (var action in AllActions)
            {
                bool ok;
                if (!hotkeyStates.TryGetValue(action, out ok) || !ok)
                    failed.Add(ActionTitle(action));
            }
            if (failed.Count == 0) Status(null);
            else Status("Unavailable shortcut(s): " + string.Join(", ", failed.ToArray()) + ". Click any highlighted key pill to choose a different combination.");
        }

        private void ApplyTheme(bool dark)
        {
            var res = window.Resources;
            if (dark)
            {
                res["WindowBg"] = Brush("#F41C1C1E");
                res["WindowBorder"] = Brush("#26FFFFFF");
                res["CardBg"] = Brush("#FF28282C");
                res["HeroBg"] = Brush("#FF24272F");
                res["CardBorder"] = Brush("#18FFFFFF");
                res["Hairline"] = Brush("#14FFFFFF");
                res["TextPrimary"] = Brush("#FFF5F5F7");
                res["TextSecondary"] = Brush("#FF98989D");
                res["AccentBrush"] = Brush("#FF0A84FF");
                res["AccentTint"] = Brush("#240A84FF");
                res["AccentText"] = Brush("#FFFFFFFF");
                res["PillBg"] = Brush("#18FFFFFF");
                res["PillHoverBg"] = Brush("#28FFFFFF");
                res["SliderTrack"] = Brush("#2EFFFFFF");
                res["SliderThumb"] = Brush("#FFFFFFFF");
                res["WarnBg"] = Brush("#28FF9F0A");
                res["WarnBorder"] = Brush("#55FF9F0A");
                res["WarnText"] = Brush("#FFFFD60A");
                res["SuccessDot"] = Brush("#FF30D158");
                Get<TextBlock>("ThemeGlyph").Text = "\uE706";
            }
            else
            {
                res["WindowBg"] = Brush("#F6F5F5F7");
                res["WindowBorder"] = Brush("#24000000");
                res["CardBg"] = Brush("#FFFFFFFF");
                res["HeroBg"] = Brush("#FFFFFFFF");
                res["CardBorder"] = Brush("#14000000");
                res["Hairline"] = Brush("#10000000");
                res["TextPrimary"] = Brush("#FF1D1D1F");
                res["TextSecondary"] = Brush("#FF6E6E73");
                res["AccentBrush"] = Brush("#FF007AFF");
                res["AccentTint"] = Brush("#18007AFF");
                res["AccentText"] = Brush("#FFFFFFFF");
                res["PillBg"] = Brush("#0F000000");
                res["PillHoverBg"] = Brush("#1B000000");
                res["SliderTrack"] = Brush("#1F000000");
                res["SliderThumb"] = Brush("#FFFFFFFF");
                res["WarnBg"] = Brush("#22FF9500");
                res["WarnBorder"] = Brush("#55FF9500");
                res["WarnText"] = Brush("#FFA84D00");
                res["SuccessDot"] = Brush("#FF28CD41");
                Get<TextBlock>("ThemeGlyph").Text = "\uE708";
            }
            UpdateShortcutButtons();
            signature = null;
            RenderDevices();
        }

        private void Status(string message)
        {
            Get<TextBlock>("StatusText").Text = message ?? "";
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
                RefreshVolume();
            }
            catch (Exception ex)
            {
                Status("Windows audio is unavailable. Reconnect your device or check the Windows Audio service. " + ex.Message);
            }
            finally { refreshing = false; }
        }

        private void RefreshVolume()
        {
            int percent;
            bool muted;
            if (!audio.TryGetVolumeState(out percent, out muted))
            {
                UpdateVolumeUi(0, true, false);
                return;
            }
            UpdateVolumeUi(percent, muted, true);
        }

        private void UpdateVolumeUi(int percent, bool muted, bool available)
        {
            updatingSlider = true;
            try
            {
                var slider = Get<Slider>("VolumeSlider");
                var muteBtn = Get<Button>("MuteButton");
                slider.IsEnabled = available;
                muteBtn.IsEnabled = available;
                slider.Value = available ? percent : 0;
                Get<TextBlock>("VolumePercentText").Text = !available ? "--" : (muted ? "Muted" : percent + "%");
                Get<TextBlock>("MuteGlyph").Text = VolumeGlyph(percent, muted || !available);
            }
            finally { updatingSlider = false; }
        }

        private static string VolumeGlyph(int percent, bool muted)
        {
            if (muted || percent <= 0) return "\uE74F";
            if (percent < 34) return "\uE993";
            if (percent < 67) return "\uE994";
            return "\uE995";
        }

        private void OnVolumeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (updatingSlider) return;
            try
            {
                int percent = (int)Math.Round(e.NewValue);
                audio.SetMasterVolume(percent / 100f);
                bool muted = audio.GetMute();
                if (percent > 0 && muted)
                {
                    audio.SetMute(false);
                    muted = false;
                }
                Get<TextBlock>("VolumePercentText").Text = muted ? "Muted" : percent + "%";
                Get<TextBlock>("MuteGlyph").Text = VolumeGlyph(percent, muted);
            }
            catch { RefreshVolume(); }
        }

        private void AdjustVolume(int deltaPercent)
        {
            try
            {
                bool muted;
                int percent = audio.AdjustMasterVolume(deltaPercent, out muted);
                UpdateVolumeUi(percent, muted, true);
                if (settings.ShowVolumeHud) ShowVolumeHud(percent, muted);
            }
            catch (Exception ex)
            {
                Status("Could not adjust volume. " + ex.Message);
            }
        }

        private void ToggleMute(bool showHud)
        {
            try
            {
                int percent;
                bool muted = audio.ToggleMute(out percent);
                UpdateVolumeUi(percent, muted, true);
                if (showHud && settings.ShowVolumeHud) ShowVolumeHud(percent, muted);
            }
            catch (Exception ex)
            {
                Status("Could not toggle mute. " + ex.Message);
            }
        }

        private void RenderDevices()
        {
            var panel = Get<StackPanel>("DevicesPanel");
            panel.Children.Clear();
            int selected = devices.Count(d => settings.SelectedIds.Contains(d.Id));
            Get<TextBlock>("CountLabel").Text = selected + " in cycle";
            Get<Button>("NextButton").IsEnabled = selected > 0;
            int disconnected = settings.SelectedIds.Count(id => !devices.Any(d => d.Id == id));
            Get<TextBlock>("CycleHint").Text = selected == 0
                ? "Select at least one output to enable shortcut switching."
                : selected == 1
                    ? "Check a second output to cycle between devices."
                    : "Cycles in selection order. Disconnected outputs are skipped.";
            if (disconnected > 0) Get<TextBlock>("CycleHint").Text += " " + disconnected + " saved offline.";

            if (devices.Count == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "No audio outputs detected.\nConnect headphones, speakers, or an external display.",
                    Foreground = (Brush)window.Resources["TextSecondary"],
                    Margin = new Thickness(12, 16, 12, 16),
                    TextWrapping = TextWrapping.Wrap
                });
                return;
            }

            foreach (var device in devices)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var check = new CheckBox
                {
                    IsChecked = settings.SelectedIds.Contains(device.Id),
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "Include " + device.Name + " in cycle"
                };
                AutomationProperties.SetName(check, "Include " + device.Name + " in cycle");
                var item = device;
                check.Click += delegate
                {
                    if (check.IsChecked == true) { if (!settings.SelectedIds.Contains(item.Id)) settings.SelectedIds.Add(item.Id); }
                    else settings.SelectedIds.Remove(item.Id);
                    Save();
                    signature = null;
                    window.Dispatcher.BeginInvoke(new Action(Refresh));
                };
                row.Children.Add(check);

                var label = new StackPanel { Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
                label.Children.Add(new TextBlock
                {
                    Text = device.Name,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 13,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    ToolTip = device.Name
                });
                int order = settings.SelectedIds.IndexOf(device.Id);
                label.Children.Add(new TextBlock
                {
                    Text = order < 0 ? "Not in cycle" : "Cycle slot #" + (order + 1),
                    Foreground = (Brush)window.Resources["TextSecondary"],
                    FontSize = 11,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                Grid.SetColumn(label, 1);
                row.Children.Add(label);

                FrameworkElement action;
                if (device.IsDefault)
                {
                    var badge = new Border
                    {
                        Background = (Brush)window.Resources["AccentTint"],
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(10, 4, 10, 4),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    badge.Child = new TextBlock
                    {
                        Text = "Active",
                        Foreground = (Brush)window.Resources["AccentBrush"],
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold
                    };
                    action = badge;
                }
                else
                {
                    var button = new Button
                    {
                        Content = "Use",
                        FontSize = 11.5,
                        Padding = new Thickness(12, 5, 12, 5),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    AutomationProperties.SetName(button, "Use " + device.Name);
                    button.Click += delegate { SwitchTo(item); };
                    action = button;
                }
                Grid.SetColumn(action, 2);
                row.Children.Add(action);

                var rowBg = device.IsDefault
                    ? (Brush)window.Resources["AccentTint"]
                    : Brushes.Transparent;
                var rowBorder = device.IsDefault
                    ? (Brush)window.Resources["AccentBrush"]
                    : Brushes.Transparent;

                panel.Children.Add(new Border
                {
                    Child = row,
                    CornerRadius = new CornerRadius(11),
                    Background = rowBg,
                    BorderBrush = rowBorder,
                    BorderThickness = new Thickness(device.IsDefault ? 1 : 0),
                    Padding = new Thickness(12, 10, 12, 10),
                    Margin = new Thickness(0, 0, 0, 4)
                });
            }
        }

        private void SwitchNext()
        {
            Refresh();
            var current = devices.FirstOrDefault(d => d.IsDefault);
            var next = Cycle.Next(devices, settings.SelectedIds, current == null ? null : current.Id);
            if (next == null)
            {
                Status("Select a connected output to enable switching.");
                ShowToast("No selected output connected", true);
                return;
            }
            SwitchTo(next);
        }

        private void SwitchTo(AudioDevice device)
        {
            try
            {
                audio.SetDefault(device.Id);
                Refresh();
                if (!devices.Any(d => d.Id == device.Id && d.IsDefault))
                    throw new InvalidOperationException("The device did not become the default output.");
                UpdateConflictStatus();
                if (settings.Notifications) ShowToast(device.Name, false);
            }
            catch (Exception ex)
            {
                Status("Could not switch output. " + ex.Message);
                ShowToast("Couldn't switch output", true);
                Refresh();
            }
        }

        private Window Dialog(string title, double width, double height, out StackPanel body)
        {
            var dialog = new Window
            {
                Title = title,
                Owner = window,
                Width = width,
                Height = height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                FontFamily = window.FontFamily,
                FontSize = 13,
                Resources = window.Resources,
                ShowInTaskbar = false
            };

            body = new StackPanel();
            var shell = new Border
            {
                Margin = new Thickness(12),
                CornerRadius = new CornerRadius(18),
                Background = (Brush)window.Resources["WindowBg"],
                BorderBrush = (Brush)window.Resources["WindowBorder"],
                BorderThickness = new Thickness(1),
                Padding = new Thickness(22, 18, 22, 20),
                Child = body,
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.38 }
            };
            TextBlock.SetForeground(shell, (Brush)window.Resources["TextPrimary"]);
            shell.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (e.ChangedButton != MouseButton.Left) return;
                var src = e.OriginalSource as DependencyObject;
                while (src != null && src != shell)
                {
                    if (src is Button || src is CheckBox) return;
                    src = VisualTreeHelper.GetParent(src);
                }
                dialog.DragMove();
            };
            dialog.Content = shell;
            return dialog;
        }

        private void EditShortcut(ShortcutAction action)
        {
            if (activeDialog != null) { activeDialog.Activate(); return; }
            StackPanel panel;
            var dialog = Dialog("Shortcut — " + ActionTitle(action), 440, 310, out panel);

            panel.Children.Add(new TextBlock
            {
                Text = "Shortcut for " + ActionTitle(action),
                FontSize = 18,
                FontWeight = FontWeights.SemiBold
            });
            panel.Children.Add(new TextBlock
            {
                Text = "Press Ctrl or Alt with any key. Add Shift if you like.",
                Foreground = (Brush)window.Resources["TextSecondary"],
                Margin = new Thickness(0, 6, 0, 16),
                TextWrapping = TextWrapping.Wrap
            });

            uint currentMods, currentKey;
            GetShortcut(action, out currentMods, out currentKey);

            var display = new TextBlock
            {
                Text = Native.ShortcutLabel(currentMods, currentKey),
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)window.Resources["AccentBrush"],
                HorizontalAlignment = HorizontalAlignment.Center
            };
            panel.Children.Add(new Border
            {
                Background = (Brush)window.Resources["CardBg"],
                BorderBrush = (Brush)window.Resources["CardBorder"],
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14),
                CornerRadius = new CornerRadius(12),
                Child = display
            });

            var error = new TextBlock
            {
                Margin = new Thickness(0, 12, 0, 14),
                Foreground = (Brush)window.Resources["WarnText"],
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                MinHeight = 32
            };
            panel.Children.Add(error);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = "Cancel", Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
            var save = new Button
            {
                Content = "Save",
                IsEnabled = false,
                Style = (Style)window.Resources["AccentPillButton"]
            };
            buttons.Children.Add(cancel);
            buttons.Children.Add(save);
            panel.Children.Add(buttons);

            uint newModifiers = 0, newKey = 0;
            captureExistingShortcut = delegate(ShortcutAction existingAction)
            {
                uint exMods, exKey;
                GetShortcut(existingAction, out exMods, out exKey);
                newModifiers = exMods;
                newKey = exKey;
                display.Text = Native.ShortcutLabel(exMods, exKey);
                if (existingAction == action)
                {
                    error.Text = "This is your current shortcut for " + ActionTitle(action) + ".";
                    save.IsEnabled = true;
                }
                else
                {
                    error.Text = "Already assigned to " + ActionTitle(existingAction) + ". Choose another key.";
                    save.IsEnabled = false;
                }
            };

            dialog.PreviewKeyDown += (sender, e) =>
            {
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Escape) { dialog.Close(); return; }
                if (key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None) return;
                if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt ||
                    key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin) return;
                if (Keyboard.Modifiers == ModifierKeys.None && (key == Key.Enter || key == Key.Space)) return;
                e.Handled = true;
                if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0 || (Keyboard.Modifiers & ModifierKeys.Windows) != 0)
                {
                    error.Text = "Include Ctrl or Alt. Windows-key combinations are reserved.";
                    save.IsEnabled = false;
                    return;
                }
                newModifiers = (uint)Keyboard.Modifiers;
                newKey = (uint)KeyInterop.VirtualKeyFromKey(key);
                display.Text = Native.ShortcutLabel(newModifiers, newKey);

                foreach (var other in AllActions)
                {
                    if (other == action) continue;
                    uint om, ok;
                    GetShortcut(other, out om, out ok);
                    if (om == newModifiers && ok == newKey)
                    {
                        error.Text = "Already assigned to " + ActionTitle(other) + ". Choose another key.";
                        save.IsEnabled = false;
                        return;
                    }
                }

                error.Text = "";
                save.IsEnabled = true;
            };

            save.Click += delegate
            {
                bool alreadyActive;
                hotkeyStates.TryGetValue(action, out alreadyActive);
                if (newModifiers == currentMods && newKey == currentKey && alreadyActive) { dialog.Close(); return; }

                int candidateId = nextHotkeyId++;
                if (!Native.RegisterHotKey(handle, candidateId, newModifiers | HotkeyRepeatFlag(action), newKey))
                {
                    error.Text = "This shortcut is already used by Windows or another app.";
                    return;
                }

                int oldId;
                if (hotkeyIds.TryGetValue(action, out oldId) && alreadyActive)
                    Native.UnregisterHotKey(handle, oldId);

                hotkeyIds[action] = candidateId;
                hotkeyStates[action] = true;
                SetShortcut(action, newModifiers, newKey);
                UpdateConflictStatus();
                Save();
                UpdateShortcutButtons();
                dialog.Close();
            };

            activeDialog = dialog;
            try { dialog.ShowDialog(); }
            finally { activeDialog = null; captureExistingShortcut = null; }
        }

        private void OpenSettings()
        {
            if (activeDialog != null) { activeDialog.Activate(); return; }
            StackPanel panel;
            var dialog = Dialog("Preferences", 450, 420, out panel);

            panel.Children.Add(new TextBlock
            {
                Text = "Preferences",
                FontSize = 19,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 18)
            });

            var startup = new CheckBox { Content = "Launch automatically at Windows sign-in", IsChecked = StartupEnabled(), Margin = new Thickness(0, 0, 0, 12) };
            var notifications = new CheckBox { Content = "Show banner when switching outputs", IsChecked = settings.Notifications, Margin = new Thickness(0, 0, 0, 12) };
            var volumeHud = new CheckBox { Content = "Show macOS Volume HUD on volume shortcuts", IsChecked = settings.ShowVolumeHud, Margin = new Thickness(0, 0, 0, 12) };
            var darkMode = new CheckBox { Content = "Dark appearance", IsChecked = settings.DarkMode, Margin = new Thickness(0, 0, 0, 18) };
            panel.Children.Add(startup);
            panel.Children.Add(notifications);
            panel.Children.Add(volumeHud);
            panel.Children.Add(darkMode);

            panel.Children.Add(new TextBlock
            {
                Text = "VOLUME STEP PER PRESS",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)window.Resources["TextSecondary"],
                Margin = new Thickness(0, 0, 0, 8)
            });

            var stepRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 18) };
            int[] stepChoices = new int[] { 2, 4, 6, 10, 15 };
            var stepButtons = new List<Button>();
            foreach (int choice in stepChoices)
            {
                int val = choice;
                var btn = new Button
                {
                    Content = val + "%",
                    Margin = new Thickness(0, 0, 8, 0),
                    Padding = new Thickness(12, 6, 12, 6)
                };
                btn.Tag = val;
                btn.Click += delegate
                {
                    settings.VolumeStepPercent = val;
                    Save();
                    UpdateShortcutButtons();
                    RefreshStepButtons(stepButtons, val);
                };
                stepButtons.Add(btn);
                stepRow.Children.Add(btn);
            }
            RefreshStepButtons(stepButtons, settings.VolumeStepPercent);
            panel.Children.Add(stepRow);

            panel.Children.Add(new TextBlock
            {
                Text = "Closing the window keeps shortcuts active in the menu tray.\nRight-click the tray icon to quit VolumeEgo.",
                Foreground = (Brush)window.Resources["TextSecondary"],
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 16)
            });

            var done = new Button
            {
                Content = "Done",
                HorizontalAlignment = HorizontalAlignment.Right,
                IsCancel = true,
                Style = (Style)window.Resources["AccentPillButton"]
            };
            panel.Children.Add(done);

            startup.Click += delegate
            {
                try { SetStartup(startup.IsChecked == true); }
                catch (Exception ex)
                {
                    startup.IsChecked = StartupEnabled();
                    MessageBox.Show(dialog, "Couldn't change startup setting: " + ex.Message, "VolumeEgo");
                }
            };
            notifications.Click += delegate { settings.Notifications = notifications.IsChecked == true; Save(); };
            volumeHud.Click += delegate { settings.ShowVolumeHud = volumeHud.IsChecked == true; Save(); };
            darkMode.Click += delegate
            {
                settings.DarkMode = darkMode.IsChecked == true;
                Save();
                ApplyTheme(settings.DarkMode);
                RefreshStepButtons(stepButtons, settings.VolumeStepPercent);
            };

            activeDialog = dialog;
            try { dialog.ShowDialog(); }
            finally { activeDialog = null; }
        }

        private void RefreshStepButtons(List<Button> buttons, int selectedValue)
        {
            foreach (var btn in buttons)
            {
                bool active = (int)btn.Tag == selectedValue;
                btn.Style = (Style)window.Resources[active ? "AccentPillButton" : "MacPillButton"];
            }
        }

        private static bool StartupEnabled()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                return key != null && key.GetValue("VolumeEgo") != null;
        }

        private static void SetStartup(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                if (enabled) key.SetValue("VolumeEgo", "\"" + Assembly.GetExecutingAssembly().Location + "\" --background");
                else key.DeleteValue("VolumeEgo", false);
            }
        }

        private void ShowVolumeHud(int percent, bool muted)
        {
            if (hudWindow == null)
            {
                hudGlyph = new TextBlock
                {
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 48,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 14, 0, 6)
                };
                hudLabel = new TextBlock
                {
                    FontFamily = window.FontFamily,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 16)
                };

                var barPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                hudSegments = new Border[16];
                for (int i = 0; i < 16; i++)
                {
                    hudSegments[i] = new Border
                    {
                        Width = 7,
                        Height = 9,
                        CornerRadius = new CornerRadius(2),
                        Margin = new Thickness(i == 0 ? 0 : 2.5, 0, 0, 0)
                    };
                    barPanel.Children.Add(hudSegments[i]);
                }

                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                stack.Children.Add(hudGlyph);
                stack.Children.Add(hudLabel);
                stack.Children.Add(barPanel);

                hudSurface = new Border
                {
                    CornerRadius = new CornerRadius(22),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(18, 16, 18, 18),
                    Child = stack,
                    Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.35 }
                };

                hudWindow = new Window
                {
                    Width = 200,
                    Height = 186,
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    AllowsTransparency = true,
                    Background = Brushes.Transparent,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    Topmost = true,
                    IsHitTestVisible = false,
                    Content = new Grid { Margin = new Thickness(10), Children = { hudSurface } }
                };

                hudTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1300) };
                hudTimer.Tick += delegate
                {
                    hudTimer.Stop();
                    if (hudWindow != null) hudWindow.Hide();
                };
            }

            bool dark = settings.DarkMode;
            hudSurface.Background = Brush(dark ? "#E81E1E22" : "#EEFAFAFC");
            hudSurface.BorderBrush = Brush(dark ? "#2CFFFFFF" : "#22000000");
            hudGlyph.Foreground = Brush(dark ? "#FFF5F5F7" : "#FF1D1D1F");
            hudLabel.Foreground = Brush(dark ? "#FFD1D1D6" : "#FF3A3A3C");

            hudGlyph.Text = VolumeGlyph(percent, muted);
            hudLabel.Text = muted ? "Muted" : percent + "%";

            int lit = VolumeMath.ToSegments(percent / 100f, muted, 16);
            var litBrush = Brush(dark ? "#FFF5F5F7" : "#FF1D1D1F");
            var dimBrush = Brush(dark ? "#36FFFFFF" : "#26000000");
            for (int i = 0; i < 16; i++)
                hudSegments[i].Background = i < lit ? litBrush : dimBrush;

            var area = SystemParameters.WorkArea;
            hudWindow.Left = area.Left + ((area.Width - hudWindow.Width) / 2.0);
            hudWindow.Top = area.Bottom - hudWindow.Height - 54.0;
            if (!hudWindow.IsVisible) hudWindow.Show();
            hudTimer.Stop();
            hudTimer.Start();
        }

        private void ShowToast(string name, bool error)
        {
            if (toast != null) toast.Close();
            bool dark = settings.DarkMode;
            var content = new StackPanel();
            content.Children.Add(new TextBlock
            {
                Text = error ? "VOLUMEEGO" : "OUTPUT SWITCHED",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = Brush(error ? (dark ? "#FFFFD60A" : "#FFA84D00") : (dark ? "#FF0A84FF" : "#FF007AFF")),
                Margin = new Thickness(0, 0, 0, 4)
            });
            content.Children.Add(new TextBlock
            {
                Text = name,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brush(dark ? "#FFF5F5F7" : "#FF1D1D1F"),
                TextWrapping = TextWrapping.Wrap
            });
            var notification = new Window
            {
                Width = 330,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                FontFamily = window.FontFamily,
                Content = new Border
                {
                    Margin = new Thickness(10),
                    Background = Brush(dark ? "#EE1E1E22" : "#F4FFFFFF"),
                    BorderBrush = Brush(dark ? "#2CFFFFFF" : "#22000000"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(16),
                    Padding = new Thickness(18, 14, 18, 14),
                    Child = content,
                    Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.3 }
                }
            };
            notification.Loaded += delegate
            {
                notification.Left = SystemParameters.WorkArea.Right - notification.ActualWidth - 16;
                notification.Top = SystemParameters.WorkArea.Bottom - notification.ActualHeight - 16;
            };
            var expiry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            expiry.Tick += delegate { notification.Close(); };
            notification.Closed += delegate { expiry.Stop(); if (toast == notification) toast = null; };
            toast = notification;
            notification.Show();
            expiry.Start();
        }

        private static SolidColorBrush Brush(string color) { return (SolidColorBrush)new BrushConverter().ConvertFromString(color); }

        public void Dispose()
        {
            timer.Stop();
            foreach (var action in AllActions)
            {
                bool ok;
                int id;
                if (hotkeyStates.TryGetValue(action, out ok) && ok && hotkeyIds.TryGetValue(action, out id))
                    Native.UnregisterHotKey(handle, id);
            }
            source.RemoveHook(WindowMessage);
            if (hudTimer != null) hudTimer.Stop();
            if (hudWindow != null) hudWindow.Close();
            if (toast != null) toast.Close();
            tray.Visible = false;
            tray.ContextMenuStrip.Dispose();
            tray.Dispose();
            appIcon.Dispose();
        }
    }
}
