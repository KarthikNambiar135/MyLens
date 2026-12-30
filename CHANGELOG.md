# Changelog

All notable changes to **MyLens** are documented in this file.
This project follows [Semantic Versioning](https://semver.org/).

## [1.1.0] - 2026-12-30

### Changed
- **Smooth gliding spring animations** (`fursonek/smooth` motion tokens):
  - Upgraded `UiMotionHelper` with `SmoothSpringEase` (closed-form damped harmonic oscillator: `Panel: ω=15, ζ=0.78`, `Retreat: ω=19, ζ=1.0`, `Follow: ω=22, ζ=0.82`, `Feedback: ω=32, ζ=1.0`).
  - Added a gliding active mode indicator pill across `Rectangle / Freeform / Window / Full` in the top toolbar (fades out cleanly when switching to `Color` picker).
  - Added spring reveal/pop-in motion to the top toolbar, selection action bar, and color-copied pill, plus directional spring slide-in when docking the `LensSidePanel` on the left or right.
  - Added theme-matched rectangular `ToolTip` styling in `App.xaml`.
  - Respects Windows' `Animation effects` (`SystemParameters.ClientAreaAnimation`) setting with zero idle CPU usage.
- **No functional changes** to capture modes, Google Lens, OCR, QR decoding, themes (Olive default preserved), startup, or settings.

### Added
- Unit tests verifying `SmoothSpringEase` panel overshoot and critically damped retreat physics (`UiMotionTests`).

## [1.0.0] - 2026-12-16

### Added
- Initial release: multi-monitor `PerMonitorV2` freeze (`Ctrl + PrintScreen`), 5 capture modes (`Rectangle`, `Freeform`, `Window`, `Full`, `Color`), docked Google Lens side panel, offline Windows OCR drag-select & translate, smart QR/barcode/URL chips, 3 live monochrome themes, system tray + `Start with Windows`, and standalone `MyLens-win-x64.zip` installer/uninstaller.
