<p align="center">
  <img src="Assets/SoundflowerIcon.png" alt="Soundflower Logo" width="96" height="96" />
</p>

<h1 align="center">Soundflower</h1>

<p align="center">
  <strong>A modern, unobtrusive Windows audio controller and GPU-accelerated DirectX audio visualizer.</strong>
</p>

<p align="center">
  <img alt="Platform" src="https://img.shields.io/badge/Platform-Windows%20x64%20%7C%20ARM64-0078D6?style=flat-square" />
  <img alt=".NET" src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" />
  <img alt="Rendering" src="https://img.shields.io/badge/Rendering-Direct2D%20%2F%20DirectWrite-2CC9C3?style=flat-square" />
  <img alt="Dependencies" src="https://img.shields.io/badge/NuGet%20Dependencies-Zero-3BB273?style=flat-square" />
  <a href="LICENSE.md"><img alt="License" src="https://img.shields.io/badge/License-MIT-blue?style=flat-square" /></a>
</p>

---

Soundflower is a lightweight desktop companion built in C# / .NET 10 with **zero external NuGet dependencies**. Designed to stay running unobtrusively, it gives you instant control over Windows audio devices, output volume, stereo balance, microphone gain, mute states, studio level meters, and 27 hardware-accelerated real-time audio visualizers.

## Screenshots

<p align="center">
  <img src="Assets/Screenshots/compact-analog-vu.png" alt="Soundflower compact mode with Analog VU output meters" />
  <br />
  <em>Compact mode with Analog VU output meters, stereo balance, microphone gain, and mixing-desk input meter</em>
</p>

<p align="center">
  <img src="Assets/Screenshots/classic-spectrum.png" alt="Soundflower with Modern VU meters and Classic Spectrum visualizer" width="48%" />
  &nbsp;
  <img src="Assets/Screenshots/rta-analyzer.png" alt="Soundflower with Modern VU meters and RTA 1/3-Octave Pro Audio analyzer" width="48%" />
  <br />
  <em>Docked Audio Visualizer: Classic Spectrum (left) and Pro Audio RTA 1/3-Octave Mastering Analyzer (right)</em>
</p>

## Features

### Windows Core Audio Control
- **Instant Device Switching** — Click the speaker or microphone icon to switch the default Windows output or input device from a sleek dark popup menu.
- **Bidirectional Volume Sync** — Smooth horizontal output volume slider with live synchronization when adjusting volume via keyboard media keys, headsets, or the Windows volume mixer.
- **Stereo Balance (`L —|— R`)** — Pan output audio left or right with a magnetic center snap, mouse-wheel fine control, and double-click or right-click to re-center. Automatically uses hardware endpoint channel volume or falls back to the WASAPI stereo session mixer on single-channel USB DACs and headsets.
- **Microphone Gain & Mute Controls** — Dedicated microphone input gain slider and independent output/microphone mute buttons. Muting output displays a clean mute icon overlay on active visualizers and updates the system tray icon badge.

### Compact Output Meter & Studio Input Meter
- **Output Meter** — Choose from **Analog VU**, **Modern VU**, **Graphic Equalizer** (with *Studio*, *Console*, *Sunset Ember*, and *Arctic Minimal* color schemes plus *Segmented* / *Solid* bar styles), **Mirror Stereo**, or **Off**, with per-style settings for sensitivity, peak hold, clip LED, backlight glow, and VU needle ballistics (*Vintage Smooth*, *Studio Standard*, *Fast Peak*). Right-click to cycle styles.
- **Mixing-Desk Input Meter** — Classic dual-channel (`L` / `R`) vertical LED microphone meter calibrated from `-48 dB` to `0 dB` with green/amber/red console zones and peak hold.

### 27 GPU-Accelerated Audio Visualizers
Powered by native Direct2D & DirectWrite COM interop (with automatic DirectX WARP and GDI+ fallback) and configurable **60+ FPS Smooth Visualizer** mode. Every visualizer has its own tailored settings submenu right under its name in **Settings → Audio Visualizer**.

| Category | Visualizers |
| :--- | :--- |
| **3D & Geometric** | Mesh Grid (*Plane* & *Sphere*), Wavy Form (3D perspective audio waterfall), Textured Sphere (geodesic wireframe), Audio Tunnel, Frequency Hallway, DNA Double Helix, Synthwave Horizon |
| **Ambient & Organic** | Fire & Embers (multi-layered wood-burning log fire), Aurora Borealis, Silk Waves, Particle Dance, Starfield Warp, Light Fall, Polar Curves, Radial Sunburst, Digital Rain |
| **Spectrum & Retro** | Equalizer Rings, Dot Grid, Classic Spectrum, Nostalgia, Vectorscope |
| **Studio Instruments** | Analog VU Meters (broadcast console style), Modern VU Meters (dark OLED), CRT Oscilloscope (X-Y mode with phosphor color, persistence, glow, burn-in, scanlines, phosphor mask, and graticule) |
| **Pro Audio Submenu** | **Thermal Spectrogram** (scrolling time-frequency sonogram), **RTA 1/3-Octave Analyzer** (31-band ISO `20 Hz–20 kHz` mastering display with pink tilt), **3D Audio Terrain** (solid occluded topographic heightmap) |

### Flexible Display Modes
- **Docked** — Expands neatly beneath the compact audio controls.
- **Undocked** — Pop out the Audio Visualizer into a freely resizable standalone window.
- **Ambient Overlay (Click-Through)** — Turns the undocked visualizer into a borderless, always-on-top, click-through desktop overlay (`WS_EX_TRANSPARENT`) with adjustable opacity (`50%`, `70%`, `85%`, `100%`) and quick toggle from the system tray.
- **Full Screen** — Dedicated full-screen mode with `Esc` to exit and a corner monitor-switch button (`Tab`) to cycle across displays.

### Built for 24/7 Always-On Stability
- **Near-0% Idle CPU** — Automatically pauses WASAPI loopback and microphone capture threads (and releases Windows' microphone-in-use indicator) when minimized to the system tray or when visualizers are set to **Off**.
- **Zero-Allocation Hot Paths** — Precomputed radix-2 FFT tables, silent-packet skipping, cached VU faceplates, and gated per-style simulations keep CPU and GC pressure minimal.
- **Automatic Memory & Sleep Recovery** — Releases Direct2D VRAM and multi-megabyte renderer caches when switching styles, hiding, or entering system sleep, and cleanly rebinds Core Audio endpoints after monitor sleep/wake or device changes.
- **Persistent Settings & Startup** — Automatically saves window position, selected styles, per-visualizer options, and preferences to `%LOCALAPPDATA%\Soundflower\settings.json`, with built-in **Always on Top**, **System Tray**, and **Start Automatically** with Windows support.

## Controls & Shortcuts

| Action | Control |
| :--- | :--- |
| Switch output / input device | Left-click the Speaker or Microphone icon |
| Adjust volume / mic gain / balance | Drag slider or scroll mouse wheel |
| Re-center stereo balance | Double-click or right-click the `L —\|— R` slider |
| Cycle Output Meter or Audio Visualizer style | Right-click the meter or visualizer |
| Undock / Full Screen Audio Visualizer | Hover top-right corner of the visualizer (or use Settings menu) |
| Full Screen controls | `Esc` to exit · `Tab` to move to next monitor · `Left`/`Right`/`Space` to switch style · `M` to mute |
| Open Settings | Click the gear icon in the title bar |
| Minimize to / restore from System Tray | Click `_` in the title bar or left-click the tray icon |

## Requirements

- **OS**: Windows 10 or Windows 11 (`x64` or `ARM64`)
- **Runtime**: [.NET 10 Desktop Runtime (`x64` or `ARM64`)](https://dotnet.microsoft.com/download/dotnet/10.0)
- **Build**: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (to build from source)

## Building from Source

```powershell
# Build both Soundflower and the standalone installer
dotnet build Soundflower.slnx

# Run Soundflower
dotnet run --project Soundflower.csproj
```

### Publishing & Building the Installer

Run the included build script to publish the single-file `Soundflower.exe` and bundle it into the standalone `SoundflowerSetup.exe` installer (installs into `C:\Program Files\Soundflower` with Start Menu and Desktop shortcuts):

```powershell
# Build Windows x64 (default)
.\build-installer.ps1

# Build Windows 11 ARM64
.\build-installer.ps1 -Runtime win-arm64

# Build both x64 and ARM64
.\build-installer.ps1 -Runtime all
```

Outputs:
- Standalone executable (`x64`): `bin\Release\net10.0-windows\publish\win-x64\Soundflower.exe`
- Installer (`x64`): `publish\SoundflowerSetup.exe`
- Standalone executable (`ARM64`): `bin\Release\net10.0-windows\publish\win-arm64\Soundflower.exe`
- Installer (`ARM64`): `publish\win-arm64\SoundflowerSetup.exe`

## Project Structure

```text
Soundflower/
├── Audio/                  # Windows Core Audio COM interop, WASAPI capture & FFT analyzer
├── UI/                     # Theme, settings persistence, dark menu renderer, undocked & fullscreen forms
│   ├── Controls/           # Sliders, meters, 27 visualizers & dedicated GPU/procedural renderers
│   └── DirectX/            # Native Direct2D / DirectWrite vtable renderer & GDI+ fallback surface
├── Installer/              # Standalone SoundflowerSetup Windows installer project
├── Assets/                 # Application icon (.ico / .png) and README screenshots
├── Form1.cs                # Main window, settings menus, tray integration & lifecycle
└── build-installer.ps1     # One-step Release publish + installer packaging script
```

## License

This project is licensed under the MIT License — see [LICENSE.md](LICENSE.md) for details.

