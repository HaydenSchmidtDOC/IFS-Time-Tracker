# Phase 0 baseline and spike results (2026-11-26)

Measured on the dev machine. Spikes ran with isolated data (`AiTrackingEnabled=false`, `CheckForUpdates=false`).

## Current app (0.7.3)
| Metric | Value | Notes |
|---|---|---|
| Tests | 83 passing | `dotnet test` |
| Exe size | 68.5 MB | self-contained, single-file, compressed |
| Working set | 171.5 MB | running Debug instance, measured in place |
| Private memory | 165.7 MB | same |
| Handles | 758 | same |
| Idle CPU | ~516 ms/min (0.06%) | 1 Hz tick ≈ 8.6 ms each |
| Cold start | **not measured** | needs the running instance closed (single-instance mutex) |

## Spikes (net10, compressed single-file)
| | Exe | Start (1st / 2nd run) | Working set | Private | Idle CPU |
|---|---|---|---|---|---|
| A: WPF-UI 4.3 | 68.1 MB | 4.3 s / 2.4 s | ~300 MB | ~200 MB | 47 ms/min |
| B: built-in Fluent | 64.9 MB | 2.9 s | ~300 MB | ~200 MB | — |

Spike A: Mica, NavigationView, ContentDialog, Snackbar, tray icon + flyout near tray, custom accent and token override all worked.
Spike B: accent override through `SystemAccentColor*` had no effect; no NavigationView or Mica.

Decision: WPF-UI on .NET 10 (ADR 1, ADR 2).

## Open follow-ups (Phase 1)
- Spike working set (~300 MB) is above budget (+30% of 172 MB ≈ 223 MB). Try uncompressed single-file and trimming resource dictionaries; compare like for like (spike numbers are Release single-file, baseline is a Debug instance).
- PublishReadyToRun + uncompressed spike build crashed on start with no event-log entry. Investigate before using R2R.
- Measure baseline cold start with the user's instance closed.

## Budgets for 0.8.0
- Idle CPU: no worse than baseline.
- Memory: ≤ baseline + 30%.
- Cold start: ≤ baseline + 300 ms.
- Exe size: recorded, no hard limit.
