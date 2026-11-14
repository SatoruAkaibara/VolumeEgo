# Validation

Verified on Windows 11 x64, November 3, 2026.

- Release app and installer compile with warnings treated as errors.
- All 15 automated checks pass; see `dist/test-results.txt`.
- Windows Core Audio detects the ATLAS monitor and EDIFIER M60 speakers.
- Ctrl + Alt + Space switches from speakers to monitor and back.
- The same shortcut works while VolumeEgo is hidden to the tray and another app has focus. Native Core Audio queries confirmed both transitions.
- Device selections persist across an app restart.
- Main window, shortcut editor, settings, and installer were visually inspected.
- Setup embeds byte-identical copies of the tested app and its configuration (SHA-256 comparison).
- Speakers were restored as the active output after the interactive checks. Startup remains off.

Limits: hardware testing used these two outputs on this Windows 11 machine. Bluetooth reconnects, Windows 10, multi-monitor DPI changes, and a complete installation/uninstallation round-trip were not exercised. The installer was left at its opening screen for the user. The custom shortcut editor was visually checked; custom shortcut saving and conflict detection were not exercised through UI automation.
