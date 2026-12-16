# MyLens

**Circle to Search & Screen Snipping for Windows 11.**
Press **`Ctrl + PrintScreen`** to freeze every monitor, capture any region or window, search visually with **Google Lens**, drag-select **offline text**, **translate**, decode **QR/barcodes**, or sample colors in a fast pitch-black side panel.

> **Quick Download (No coding tools required):**
> [**Download `MyLens-win-x64.zip` (Latest Release)**](https://github.com/KarthikNambiar135/MyLens/releases/latest/download/MyLens-win-x64.zip)

---

## Index

1. [Features](#features)
2. [Installation](#installation)
3. [System Tray Controls](#system-tray-controls)
4. [Shortcuts and Modes](#shortcuts-and-modes)
5. [Themes](#themes)
6. [Privacy and Storage](#privacy-and-storage)
7. [Uninstall](#uninstall)
8. [For Developers](#for-developers)

---

## Features

- **Multi-Monitor Instant Freeze:** Press **`Ctrl + PrintScreen`** anywhere — supports mixed-DPI displays (`PerMonitorV2`) accurately with opaque borderless overlays.
- **5 Capture Modes:**
  - **Rectangle:** Click and drag a crop box.
  - **Freeform:** Draw a glowing lasso (`Circle to Search` style) to search its bounding box.
  - **Window:** Hover over any desktop window and click once to capture it.
  - **Full:** Single-click captures the active monitor.
  - **Color Picker:** `11×11` pixel zoom loupe with `#RRGGBB` and `rgb(...)` readouts (stays frozen after copying so you can keep sampling).
- **Side-Panel Google Lens:** Opens mobile Google Lens search results right next to your selection without leaving the frozen screen.
- **Offline Text Selection & Translate:** Uses built-in Windows OCR to let you drag-select words directly over the frozen screenshot, copy text, or translate in-panel (with one-click fallback to Lens `文A`).
- **Smart QR, URL, & Barcode Chips:** Automatically detects QR codes, URLs, emails, and Wi-Fi payloads with quick **Open** / **Copy** chips.

---

## Installation

You do **not** need `.NET`, Visual Studio, or Git installed. Windows 11 already includes Microsoft Edge WebView2.

1. **Download** [`MyLens-win-x64.zip`](https://github.com/KarthikNambiar135/MyLens/releases/latest/download/MyLens-win-x64.zip) from the [**Latest Release**](https://github.com/KarthikNambiar135/MyLens/releases/latest).
2. **Extract** the ZIP file: right-click **`MyLens-win-x64.zip`** → **Extract All...** → **Extract**.
3. **Install:** open the extracted folder and double-click **`Install MyLens.bat`**.
   *(If Windows Defender SmartScreen asks **"Windows protected your PC"**, click **More info** → **Run anyway**.)*
4. **First Run:** MyLens installs to `%LocalAppData%\MyLens\app\`, creates **Start Menu** and **Desktop** shortcuts, and launches directly into your system tray.

---

## System Tray Controls

MyLens stays quietly in your bottom-right **System Tray** *(click the **`^`** chevron near the Windows clock if hidden)*.

**Right-click** the square MyLens tray icon for all controls:

| Option | What it does |
| --- | --- |
| **New Snip & Lens (Ctrl+PrtSc)** | Freezes all monitors and opens the top toolbar *(same as double-clicking the icon)*. |
| **Start with Windows** | Checkbox — when checked, MyLens starts automatically in your tray every time you sign into Windows. *(Run the app once after installing to check this box.)* |
| **Keep Browser Warm** | Checkbox — keeps WebView2 warm in RAM (`~232 MB` idle) after closing the panel for faster repeat searches; leave unchecked to free RAM when idle. |
| **Theme** | Switch between **Olive & Black (`karthiknambiar.in`)**, **Blue & Black**, and **White & Black**. |
| **Exit MyLens** | Completely closes MyLens from the background. |

---

## Shortcuts and Modes

| Action | Shortcut / Control |
| --- | --- |
| Freeze screen & open snip bar | **`Ctrl + PrintScreen`** |
| Switch capture mode | Click **Rectangle** / **Freeform** / **Window** / **Full** / **Color** |
| Copy selection or selected text | **`Ctrl + C`** or click **Copy** |
| Copy RGB in Color Picker | **`Shift + Click`** or **Right-Click** *(Left-click copies `#HEX`)* |
| Open active Lens page in browser | **`↗`** in the side panel header |
| Dismiss overlay | **`Esc`** or **`✕`** |

---

## Themes

All controls use sharp monochrome geometry and can be switched live either from the tray menu or by clicking the theme button beside **`✕`** in the top bar:

- **Olive & Black (`karthiknambiar.in`)** — Pitch black (`#000000`), off-white (`#F5F5F0`), moss olive (`#3D4127` / `#636B2F`), lime highlight (`#D4DE95`).
- **Blue & Black** — Pitch black (`#000000`), white (`#FFFFFF`), electric blue (`#2563EB` / `#60A5FA`).
- **White & Black** — Pure pitch black (`#000000`) and crisp white (`#FFFFFF`).

---

## Privacy and Storage

Everything runs locally on your PC under **`%LocalAppData%\MyLens\`**:
- `app\` — Installed executable and uninstaller.
- `WebView2Profile\` — Persistent Edge WebView2 profile so your Google sign-in stays active across restarts.
- `settings.json` — Saved theme and `Keep Browser Warm` state.
- `logs\` — Local diagnostics (`mylens.log`).
- Checking **Start with Windows** only adds a per-user entry in `HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run` (`MyLens`).

---

## Uninstall

1. Open the Windows **Start Menu** and run **`Uninstall MyLens`** *(or double-click `Uninstall MyLens.bat` inside `%LocalAppData%\MyLens\app\`)*.
2. It stops MyLens cleanly, removes the Windows Startup registry entry, and deletes all shortcuts and app binaries.

---

## For Developers

### Prerequisites
- Windows 10/11 (`win-x64`)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### Build, Test, & Package

```powershell
# Clone repository
git clone https://github.com/KarthikNambiar135/MyLens.git
cd MyLens

# Restore, build, and run tests
dotnet build MyLens.sln -c Release
dotnet test MyLens.sln -c Release --no-build

# Install locally to %LocalAppData%\MyLens\app and launch tray
.\installer\Install-MyLens.ps1

# Build standalone self-contained ZIP (.\dist\MyLens-win-x64.zip)
.\installer\Build-ReleasePackage.ps1
```

### Repository Structure

```text
MyLens/
├─ .github/workflows/          # CI tests & standalone Windows Release workflow
├─ installer/                  # One-click Install/Uninstall scripts & ZIP packager
├─ spikes/MyLens.Phase0Spike/  # Initial WebView2 Google Lens transport spike
├─ src/MyLens/                 # Main WPF + WebView2 application
├─ tests/MyLens.Tests/         # xUnit automated test suite (36 tests)
└─ MyLens.sln
```
