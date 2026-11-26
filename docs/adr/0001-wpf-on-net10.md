# 1. Stay on WPF, retarget to .NET 10

Status: accepted (Phase 0, 2026-11-26)

## Context
The app depends on Windows-only features: tray icon, global hotkeys, idle detection, DWM title bar and taskbar fixes, single-file self-contained publish. It targets net8.0-windows. .NET 8 support ended on 10 Nov 2026. .NET 10 is the current LTS; SDK 10.0.201 and the desktop runtime are installed.

## Decision
Keep WPF. Retarget `src/Core`, `src/App` and tests to `net10.0` / `net10.0-windows` in Phase 1.

## Consequences
- No UI-framework rewrite; existing interop (`src/App/Interop`) keeps working.
- Supported runtime with security patches until Nov 2028.
- Publish settings need re-checking: a ReadyToRun + uncompressed spike build crashed on start (cause not yet found; see `docs/baseline.md`).
