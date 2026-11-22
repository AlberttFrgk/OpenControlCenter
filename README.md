# Open Control Center

Open Control Center is a Windows hardware utility for Clevo and Clevo-based ODM laptops, including compatible models from Sager, Schenker, XMG, System76, and Acer ODM chassis that expose `ACPI\CLV0001` or `PNP0C14`. Built on .NET 10, WinUI 3, and Win2D, it succeeds the earlier WPF `CustomClevoController` project and replaces OEM Control Center 3.0.

It talks directly to the Embedded Controller (EC) through `AcpiBridge` and `InsydeDCHU.dll` for fan curves, power profiles, keyboard lighting, FlexiCharger battery limits, and Fn hotkeys without background bloat or vendor accounts.

> [!IMPORTANT]
> Uninstall OEM Clevo Control Panel / Control Center 3.0 before running Open Control Center. Running both at the same time causes them to conflicting fan curves, power profiles, keyboard lighting, and Fn hotkey states to the same Embedded Controller. You do not need to remove the factory `AcpiBridge` driver; if it is already installed, Open Control Center uses it automatically.

![Open Control Center dashboard showing CPU and GPU thermal charts, live fan speeds, and active power profile](Screenshots/dashboard.png)

## What it manages

### Thermals and fan control

Read live CPU and GPU temperatures alongside real-time fan RPM, duty percentage, and an animated rotor view on both the dashboard and the cooling page. You can switch between Automatic, Maximum, Anti-Dust, Max-Q, and Custom Curve modes, apply a 0% to 100% fan offset, or drag 4-point custom curves from 30°C to 100°C independently for the CPU and GPU fans (plus a third fan when the chassis reports one).

Unsupported modes on your firmware stay visible in place as disabled controls instead of disappearing silently, so it is obvious what the BIOS and EC actually expose.

### Power profiles and tuning

Switch between Quiet, Power Saving, Entertainment, and Performance profiles from the app or the system tray menu. Switching into Power Saving prompts before turning off the dedicated GPU to save battery and turns it back on when you leave that profile.

Where supported by firmware, the Performance page also exposes Energy Star Deep Sleep, Intel Dynamic Tuning (DTT), 0W to +25W CPU power offsets, 0W to +25W NVIDIA GPU TGP offsets, CPU overclocking, Always-On GPU overclocking, and XMP switches.

### Keyboard and chassis lighting

Open Control Center handles single-color white backlights (2-level and 5-level), 1-zone RGB, 3-zone RGB, per-key RGB keyboards, and direct ITE 8291 USB HID per-key controllers. You get five brightness steps (Off, 25%, 50%, 75%, 100%), selectable preview keyboard layouts (15.6" Compact Numpad NH50/NP50/A715/G5, 15.6" Slim Numpad NL50/NS50/L150, 14.0" Compact NV40/L140/NL40, or auto-detect), static color presets, a color picker, and HEX or RGB sliders.

Lighting animations split into hardware EC/ITE effects and app-driven software effects. Software animations pause automatically when the laptop switches to battery power to avoid extra drain. Where firmware supports them, you can also toggle chassis light bars, lid logo LEDs, touchpad perimeter lighting, boot-flash override, and a sleep timer.

### Battery health limits

Set FlexiCharger thresholds between Full Charge (100%), Battery Health (charges below 70% and stops at 80%), or custom start (40% to 99%) and stop (50% to 100%) limits. Live AC status, voltage, and charge or discharge wattage appear in the same panel.

### System switches, hotkeys, and OSD

Toggle the touchpad, built-in camera, built-in microphone, airplane mode, Windows key lock, Fn lock, Win/Fn swap, Caps Lock, Num Lock, Scroll Lock, Wake on LAN, and Ethernet port LEDs. Open Control Center saves your touchpad, camera, and microphone states and re-applies them after shutdowns and reboots.

The System page also switches display refresh rates between 60 Hz and your panel's native rate, toggles the GPU MUX between Hybrid and Dedicated GPU (restart required), and resets an unresponsive internal USB hub. Hardware Fn shortcuts trigger click-through Win32 On-Screen Display popups.

### Appearance, languages, and diagnostics

The app follows your Windows Light or Dark theme by default, or you can switch between System, Dark (Mica), Light (Mica), Pure Black (AMOLED), and Glass Mica in Settings. You can switch between °C and °F, start minimized to the notification area with Windows, inspect and verify the installed `AcpiBridge` package, reset EC settings to defaults, or copy a full hardware capability report from Settings.

The interface ships with 17 built-in `.ini` language files: English (`en-us`), Bahasa Indonesia (`id-id`), Español (`es`), Deutsch (`de`), Italiano (`it`), Français (France) (`fr-fr`), Français (Canada) (`fr-ca`), Português (Brasil) (`pt-br`), Português (Portugal) (`pt-pt`), Русский (`ru`), Türkçe (`tr-tr`), 日本語 (`ja`), 한국어 (`ko`), 简体中文 (`zh-cn`), 繁體中文 (`zh-tw`), ไทย (`th-th`), and Tiếng Việt (`vi-vn`).

## Screenshots

### Power & Performance

![Power and performance page showing four power profiles, Deep Sleep, Intel Dynamic Tuning, and CPU/GPU power sliders](Screenshots/performance.png)

### Fan Control & Monitoring

![Fan control page with cooling mode selector, fan offset slider, dual fan rotors, and 4-point custom CPU and GPU curves](Screenshots/fans.png)

### Keyboard Lighting

![Keyboard lighting page showing 5 brightness steps, 3-zone RGB preview, zone selector, quick color swatches, and HEX/RGB controls](Screenshots/keyboard.png)

### Battery & Charging

![Battery page showing live charge level, voltage, power source, FlexiCharger charge mode selector, and battery care notes](Screenshots/battery.png)

### System Tools

![System tools page displaying refresh rate selector, GPU MUX switch, touchpad lock, Win key lock, and keyboard controls](Screenshots/system.png)

### Settings & Driver Status

![Settings page showing theme selector, language selector, Fahrenheit toggle, OSD alert toggle, startup option, and AcpiBridge driver actions](Screenshots/settings.png)

## Requirements

- Windows 10 (build 19041 or later) or Windows 11, 64-bit (`x64`)
- Clevo or compatible ODM laptop exposing `ACPI\CLV0001` or `PNP0C14`
- Administrator rights for live hardware access and driver installation (UAC prompts automatically unless `--simulate` is used)
- OEM Clevo Control Panel / Control Center 3.0 uninstalled (running both causes EC conflicts)
- .NET 10 SDK (only needed if compiling from source; the release build targets unpackaged self-contained WinUI 3)

## Driver setup and verification

On first launch without `--simulate`, the app checks whether a signed Clevo ACPI Bridge (`AcpiBridge`) driver is already active and responding, such as the driver shipped with a factory Windows install or Windows Update. When an existing driver responds, Open Control Center opens straight away without prompting to reinstall. If no working driver is found, it asks to install the signed package from `AcpiBridge\`. Before installing, `AcpiDriverInstaller` checks exact file counts, byte lengths, SHA-256 hashes, and Authenticode certificate thumbprints against its pinned manifest so modified files are rejected.

Installing or uninstalling `AcpiBridge` requires a Windows restart before changes take effect. You can verify the driver folder, reinstall it, or uninstall it later from **Settings** or by running:

```powershell
ControlCenter.exe --uninstall
```

## Command-line options

| Flag | Purpose |
| :--- | :--- |
| `--simulate` | Runs with simulated hardware sensors, fan curves, and lighting so you can test the UI on any PC. |
| `--page <name>` | Opens directly to a specific page: `dashboard`, `performance`, `fans`, `lighting`, `battery`, `system`, or `settings`. |
| `--lang <code>` | Starts with a specific language pack (for example `en-us`, `id-id`, `de`, `ja`) without writing over your saved preference in `--simulate` mode. |
| `--minimized` | Starts the app minimized to the system tray (also accepts `/minimized` and `-minimized`). |
| `--tray` | Forces the tray icon to appear even while running in `--simulate` mode. |
| `--uninstall` | Removes the Windows startup entry and uninstalls the `AcpiBridge` driver package (also accepts `/uninstall`). |

## Building and testing from source

Build the self-contained `Release | x64` executable with the .NET 10 SDK:

```powershell
dotnet build OpenControlCenter.WinUI.sln -c Release -p:Platform=x64
```

Output binary:

```text
OpenControlCenter.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\ControlCenter.exe
```

Launch the preview build on any Windows machine without Clevo firmware:

```powershell
.\OpenControlCenter.App\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\ControlCenter.exe --simulate
```

Run the core unit test suite:

```powershell
dotnet run --project OpenControlCenter.Tests\OpenControlCenter.Tests.csproj -c Release -p:Platform=x64
```

## Credits and references

- [Ömer Faruk Boran (`farukborann`)](https://github.com/farukborann/custom-clevo-laptop-controller-windows-app), original author of CustomClevoController
- [Albert Frengki (`AlberttFrgk`)](https://github.com/AlberttFrgk/OpenControlCenter), maintainer and WinUI 3 rewrite
- [Guilherme B. Hanzen (`vaio-center`)](https://github.com/GuilhermeBHanzen/vaio-center), battery care and charge limit reference
- [archivesteak (`opensense`)](https://github.com/archivesteak/opensense), UI design inspiration
- [FFeng123 (`InsydeKeyboardLight`)](https://github.com/FFeng123/InsydeKeyboardLight), AcpiBridge and WMI reference
- [DeviceIoControl (`CppKeyboardColour`)](https://github.com/DeviceIoControl/CppKeyboardColour), RGB HID driver reference
- [TUXEDO Computers (`tuxedo-keyboard`)](https://github.com/tuxedocomputers/tuxedo-keyboard), Linux keyboard lighting driver

## License

Licensed under the [MIT License](LICENSE). Third-party binary components (`AcpiBridge\` signed driver package and `InsydeDCHU.dll`) remain subject to their respective vendor terms.
