![Bluetooth Battery by GALDREN STUDIO](assets/cover.png)

[Русский](README.ru.md) · [Download for Windows](https://github.com/galdren1/galdren-bluetooth-battery/releases/latest)

# Bluetooth Battery

See the battery levels that connected Bluetooth accessories report to Windows. Keep the monitor in the notification area and set your own low and critical thresholds.

![Bluetooth Battery window](assets/screenshot.png)

![Bluetooth Battery beside Mini Player on the Windows taskbar](assets/taskbar.png)

## Install

Download the Windows x64 MSI from [GitHub Releases](https://github.com/galdren1/galdren-bluetooth-battery/releases/latest) and open it. Setup can use a folder you choose, adds a Start menu shortcut and lets you select **Start with Windows**. It installs for your account and includes the runtime. Compare the MSI with the release's SHA-256 file. This installer is unsigned.

Open **Bluetooth Battery** from Start. Click the tray icon to reopen the window or right-click it and select **Exit** to stop monitoring. Use Settings for notifications, thresholds, sign-in startup, English/Russian and light/dark/system appearance. Updates are checked on request and open GitHub only with your agreement.

The taskbar strip shows device icons and battery levels beside the notification area. A dash means no reading. It uses a separate window on the primary Windows taskbar and hides during fullscreen use, when the taskbar is hidden, or when there is too little space. The full list remains available in the main window. Turn the strip off in Settings.

**Requirements** · Windows 11 x64 and a working Bluetooth adapter. Windows 10 and ARM64 are outside the tested configuration.

### How readings work

The app lists connected classic and Low Energy endpoints. It associates the Windows device property's battery reading by device container, with the Bluetooth LE Battery Service as a fallback. If that service lists several battery values, the app shows the lowest returned value. Missing and ambiguous data appear as **Not reported**. Windows and accessory firmware can update readings on their own schedules. Do Not Disturb and Windows notification settings can suppress low-battery alerts.

## Build from source

Install the .NET 10 SDK and PowerShell 7 on Windows. The project restores WiX from NuGet.

```powershell
./scripts/build.ps1
```

The script runs the automated checks and writes the MSI and SHA-256 to `artifacts/release`. To remove the app, use Windows **Settings → Apps → Installed apps**. Settings in `%LOCALAPPDATA%\GALDREN STUDIO\Bluetooth Battery` are kept for a reinstall and can be removed after uninstall.

[Changelog](CHANGELOG.md) · [Security](SECURITY.md) · [Licensing and notices](LICENSING.md)
