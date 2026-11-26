# 2. WPF-UI as the control and chrome library

Status: superseded by ADR 0009 (Phase 4). Was accepted in the Phase 0 spike, 2026-11-26.

## Context
About 16 windows each hand-roll borderless chrome, buttons and dialogs. We want standard Windows 11 look (Mica, navigation, dialogs, snackbars) without writing our own control set.

Spikes (`docs/baseline.md`):
- **A: WPF-UI 4.3.0** on net10 — FluentWindow + Mica, NavigationView, ContentDialog, Snackbar, tray icon with a flyout near the tray. Custom accent and our own token (`TT.Live`) overrides both worked.
- **B: .NET 10 built-in Fluent theme** (`ThemeMode`) — smaller, but no NavigationView, no Mica, and overriding the accent through `SystemAccentColor*` keys had no effect.

## Decision
Use **WPF-UI 4.3.x** (MIT) and **WPF-UI.Tray** for windows, navigation, dialogs, snackbars and the tray. Our semantic tokens (ADR in Phase 2, `docs/themes.md`) are layered over WPF-UI resources; views use our tokens, not WPF-UI keys directly.

## Consequences
- One third-party UI dependency; pin the version and upgrade deliberately.
- Exe size about the same as today (68.1 MB vs 68.5 MB, compressed single-file).
- Working set in the spike was about 300 MB vs 172 MB for today's app; must be checked against the budget in Phase 1 (try uncompressed single-file).
- Fallback if WPF-UI blocks us: our own lookless controls over the same tokens.
