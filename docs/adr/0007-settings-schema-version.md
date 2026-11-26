# 7. Settings carry a schema version and migrate forward

Status: accepted (Phase 0, 2026-11-26)

## Context
`settings.json` has grown by adding properties. Some are free strings (`ThemeMode`, `AccentMode`, `DefaultTimesheetView`, `CustomThemeName`). 0.8.0 changes the theme model and moves some keys.

## Decision
Add `SchemaVersion` to `Settings`. On load, run ordered migration steps from the stored version to the current one, then save. A file without `SchemaVersion` is treated as 0.7.x. Migrations are pure functions with tests.

First migration (0.7 → 0.8):
- `ThemeMode` / `CustomThemeName` map to System, Light, Dark or a shipped JSON theme (Nightshade, Sunset, Terminal).
- String settings become enums where a fixed set exists.

## Consequences
- Upgrading from 0.7.3 keeps the user's settings.
- Downgrading is not supported; an older build ignores unknown keys but may lose the new theme choice.
- CSV logs and other JSON stores are read unchanged.
