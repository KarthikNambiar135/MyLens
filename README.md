# MyLens

**Windows 11 Circle-to-Search & Snipping Utility** — press **`Ctrl + PrintScreen`** to freeze your screen across all monitors, select any region, and instantly search with **Google Lens**, **extract/drag-select text** offline, **translate**, decode **QR/barcodes**, or sample colors directly in an edge-docked side panel.

---

## Features

- **Global Hotkey (`Ctrl + PrintScreen`):** Freezes all monitors (`PerMonitorV2` DPI-aware for mixed-DPI multi-monitor setups) with opaque borderless overlays.
- **5 Capture Modes:**
  - **Rectangle:** Click and drag any box.
  - **Freeform:** Draw a glowing lasso (`Circle to Search` style) to search its tight bounding box.
  - **Window:** Hover over any visible desktop window and click once to capture.
  - **Full:** Single-click captures the entire monitor.
  - **Color Picker:** Live `11×11` pixel loupe readout (`#RRGGBB` + `rgb(...)`). Left-click copies `#HEX`; Right-click or `Shift + Click` copies `rgb(...)` and keeps your screen frozen so you can sample more pixels.
- **Instant Side-Panel Google Lens:** Uploads crops directly without leaving your frozen desktop.
- **Offline Text Selection & Smart Chips:** Windows OCR lets you drag-select words directly over the frozen screenshot, copy text, or click detected QR codes, URLs, emails, and Wi-Fi tags.
- **In-Panel Translate:** Translates selected text (or detected OCR text) right inside the side panel, with one-click fallback to Google Lens's `文A` visual translate.
- **3 Sharp Monochrome Themes:** Switch live from the top bar or tray menu between **Olive & Black (`karthiknambiar.in`)**, **Blue & Black**, and **White & Black**.
- **System Tray Control:** Always quiet in your tray with checkboxes for **Start with Windows**, **Keep Browser Warm**, theme switcher, and **Exit MyLens**.

---

## How to Install on Windows 11 (No Coding Tools Needed)

You do **not** need `.NET`, Visual Studio, or Git installed to use MyLens on your PC (Windows 11 includes Edge WebView2 by default).

### Option A — Easiest Install (Recommended for Non-Developers)

1. **Download** the standalone Windows package:
   - Open the [**Latest Release**](https://github.com/KarthikNambiar135/MyLens/releases/latest) page and download **`MyLens-win-x64.zip`**
   - *(Direct link: `https://github.com/KarthikNambiar135/MyLens/releases/latest/download/MyLens-win-x64.zip`)*
2. **Extract the ZIP:**
   - Right-click **`MyLens-win-x64.zip`** → click **Extract All...** → click **Extract**.
3. **Run the Installer:**
   - Open the extracted folder and double-click **`Install MyLens.bat`**.
   - *(If Windows Defender SmartScreen shows **"Windows protected your PC"**, click **More info** → **Run anyway** — the app is locally built and not EV code-signed.)*
4. **First Run & System Tray Setup (One-Time):**
   - When installation finishes, MyLens launches automatically into your **System Tray** (near the clock at the bottom-right; click the **`^`** arrow if hidden).
   - *(You can also launch it anytime later from the **Start Menu** or **Desktop** shortcut named `MyLens`.)*
   - **Right-click** the **MyLens** square icon in the system tray:
     - Check **`Start with Windows`** if you want MyLens to launch automatically every time you turn on or sign into your PC. *(You only need to open and check this once.)*
     - Click **`Theme`** to pick **Olive & Black**, **Blue & Black**, or **White & Black**.
     - Click **`Exit MyLens`** anytime to completely close it.

### Option B — Quick Uninstall

- Open Start Menu → click **`Uninstall MyLens`** (or double-click **`Uninstall MyLens.bat`** in your extracted folder or `%LocalAppData%\MyLens\app\`).
- This closes MyLens, removes its Windows Startup entry, and deletes all Start Menu/Desktop shortcuts and app files.

---

## Using MyLens

| Action | Shortcut / Control |
| --- | --- |
| Freeze screen & open toolbar | **`Ctrl + PrintScreen`** *(or double-click the tray icon)* |
| Copy selection / selected OCR text | **`Ctrl + C`** or **Copy** |
| Copy RGB in Color Picker | **`Shift + Click`** or **Right-Click** |
| Close overlay / side panel | **`Esc`** or **`✕`** |
| Open Lens result in full browser | **`↗`** in panel header |

---

## Privacy & Local Storage

All user files stay locally in **`%LocalAppData%\MyLens\`**:
- `WebView2Profile\`: Stores your WebView2 cookies/session on disk so you stay signed into Google across restarts.
- `settings.json`: Saves your selected theme and `Keep Browser Warm` state.
- `logs\`: Diagnostic logs (`mylens.log`) for troubleshooting.
- Windows auto-start only writes a per-user entry in `HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run` (`MyLens`) when you check **Start with Windows**.

---

## For Developers (Build & Test From Source)

### Requirements
- Windows 10/11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### Commands

```powershell
# Clone repository
git clone https://github.com/KarthikNambiar135/MyLens.git
cd MyLens

# Build Debug & Release
dotnet build MyLens.sln -c Release

# Run unit tests
dotnet test MyLens.sln -c Release

# Install built binaries cleanly into %LocalAppData%\MyLens\app and launch tray
.\installer\Install-MyLens.ps1

# Package a standalone self-contained MyLens-win-x64.zip into .\dist\
.\installer\Build-ReleasePackage.ps1
```

### Repository Structure

```text
MyLens/
├─ src/MyLens/                 # WPF + WebView2 application source
├─ tests/MyLens.Tests/         # xUnit automated test suite
├─ installer/                  # One-click user installer, uninstaller & packager
├─ spikes/MyLens.Phase0Spike/  # Initial WebView2 Google Lens transport spike
├─ .github/workflows/          # CI build/tests and standalone Release packager
└─ MyLens.sln
```
