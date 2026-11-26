# 3. MVVM, dependency injection and logging

Status: accepted (Phase 0, 2026-11-26)

## Context
Views are code-behind (TimesheetWindow is ~3100 lines). Windows reach services through static `App.Current`. Errors are swallowed with `catch { }` or shown with `MessageBox`. The App layer has no tests.

## Decision
- **CommunityToolkit.Mvvm** for view models (`ObservableObject`, `[RelayCommand]`).
- **Microsoft.Extensions.Hosting** for the composition root, DI and logging. Logs go to a rolling file under the data folder.
- Only `Hosting/` may touch `Application.Current`; everything else gets services by constructor.

## Consequences
- View models are testable without a window (`tests/App.Tests`).
- A grep test enforces "no `App.Current` outside Hosting".
- Startup adds a host build; measure against the baseline cold start.
