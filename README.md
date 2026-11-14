# VolumeEgo

A small native Windows app for switching audio outputs with a keyboard shortcut.

Built with **C#, WPF, .NET Framework 4.8, and Windows Core Audio**. VolumeEgo keeps a selected group of playback devices one shortcut away, with a tray icon and locally saved preferences.

## Features

- Cycle through audio outputs in your chosen order with a customizable global shortcut.
- Switch directly to a device or keep the app running in the system tray.
- Remember disconnected devices and skip them until they reconnect.
- Save preferences locally with atomic writes and recovery from malformed settings.
- Install per user, run portably, and optionally launch at Windows sign-in.
- Build without NuGet packages or a separate .NET SDK.

## Engineering overview

The WPF interface calls a C# audio service that enumerates playback devices through Core Audio COM interop. Windows hotkey registration handles switching while another app has focus, and a Windows Forms notification icon keeps the app accessible from the tray. Preferences use JSON serialization, and the installer embeds the app for per-user setup and removal.

| File | Responsibility |
| --- | --- |
| `src/App.cs`, `src/MainWindow.xaml` | Application lifecycle, interface, tray integration, and shortcut capture |
| `src/Audio.cs` | Device enumeration, output selection, COM interop, and cycling logic |
| `src/Native.cs` | Windows hotkeys and native messaging |
| `src/Settings.cs` | Preferences, validation, and atomic persistence |
| `src/Installer.cs` | Per-user installation and removal |
| `src/SelfTests.cs` | Automated checks and optional audio-switch integration test |
| `build.ps1` | Icon generation, compilation, installer packaging, and test execution |

## Set up in a minute

1. Build the project using the command below, then open **VolumeEgo.Setup.exe** in the generated `dist` folder and click **Install & open**.
2. Check the headphones, speakers, or other outputs you want in your cycle.
3. Press **Ctrl + Alt + Space** to switch to the next selected output.

Click the shortcut in the app to record a different combination. **Use now** switches directly to a device; **Switch next** previews the keyboard action. Devices cycle in the order you select them. To change the order, uncheck the devices and check them in your preferred order.

Close the window to keep the shortcut running in the system tray. Double-click the mint speaker icon to reopen it. Right-click the icon and choose **Quit VolumeEgo** to stop it. In **Settings**, you can enable **Start when I sign in to Windows** or turn off the brief output notification. Startup is off by default.

## Portable option

Open `dist\VolumeEgo.exe` directly without installing. Keep `VolumeEgo.exe.config` beside it. If you enable startup for a portable copy, keep it in a permanent location. Running the installer later updates an existing startup entry to the installed copy.

## Requirements and behavior

- Windows 10 or 11, 64-bit, with .NET Framework 4.8 (included in Windows 11 and recent Windows 10 releases).
- No administrator access, network connection, account, external package, or audio driver is needed.
- The first launch selects all connected playback devices. Newly connected devices appear automatically; select them to add them to your cycle.
- Unplugged or disconnected selected devices are remembered and skipped until they reconnect.
- Switching changes the Windows default for general audio, media, and communications. An app pinned to a specific output may need its own audio setting changed to **Default**, or may need restarting.
- Windows exposes enumeration through Core Audio. Changing the default uses the widely used but undocumented Windows PolicyConfig COM interface; future Windows releases may require an update.
- If the shortcut is already taken by another app or Windows, VolumeEgo shows a message so you can choose another. The old working shortcut remains active if a replacement cannot be registered.
- This locally built release is unsigned. Windows may show a publisher/reputation prompt when an executable is downloaded or transferred to another PC.

## Install location and removal

The installer adds a Start menu shortcut, an optional desktop shortcut, and an entry in Windows **Settings → Apps → Installed apps**. Files go in `%LOCALAPPDATA%\Programs\VolumeEgo`. Quit the app from its tray menu before updating or uninstalling.

Preferences are stored only on this PC at `%LOCALAPPDATA%\VolumeEgo\settings.json`. Uninstall keeps preferences for a future reinstall. Delete that file manually if you want to reset them.

## Build and verify

From Windows PowerShell in this folder:

```powershell
.\build.ps1 -Test
```

The build uses the C# compiler and WPF assemblies included with Windows' .NET Framework. No SDK or NuGet download is required. Outputs are `dist\VolumeEgo.exe` and the self-contained `dist\VolumeEgo.Setup.exe` installer. Both are compiled for x64.

For an optional native integration test:

```powershell
.\build.ps1 -TestAudioSwitch
```

That test reapplies the current media output, verifies it, then restores the original defaults for each Windows audio role. All test results are written to `dist\test-results.txt`. Basic tests cover selection order, wraparound, disconnected devices, empty selections, preferences, malformed data recovery, shortcut labels, and live audio enumeration.

Source: `src\App.cs` (UI, tray, hotkey), `src\MainWindow.xaml` (layout), `src\Audio.cs` (Core Audio), `src\Settings.cs` (preferences), and `src\Installer.cs` (per-user setup/removal).
