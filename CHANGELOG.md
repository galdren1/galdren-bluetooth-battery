# Changelog

## 1.1.0

- Added charge bars for connected devices with a reported battery level.
- Coalesced Bluetooth device notifications, reused device rows and icons, and reduced polling in the background.
- Preserved alert state through brief reconnects and refreshed device readings when Windows resumes.
- Reduced taskbar redraws and the memory footprint of the bundled desktop runtime.

## 1.0.0

- Extracted the workstation monitor into a standalone Windows 11 app with a single notification-area icon and a device list.
- Added configurable low and critical alerts, explicit unavailable readings, and on-demand or automatic refresh.
- Added an optional taskbar strip with device icons and reported charge next to the notification area.
- Added English and Russian, system/light/dark appearance, optional sign-in startup, and manual release checks.
- Added per-user MSI setup, SHA-256 files, automated builds and installation checks.
