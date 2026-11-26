# 5. One place marshals Core events to the UI thread

Status: accepted (Phase 0, 2026-11-26)

## Context
`AiSessionService.Changed` and `SessionStarted` fire on the named-pipe thread. `TrackerService` events fire on the caller's thread. The update check writes Settings off the UI thread. Each window currently handles this (or doesn't) on its own.

## Decision
An `IUiDispatcher` service is the only bridge. Services that receive background events re-raise them through it. View models never see a background thread. A single `ITickSource` replaces per-window 1 s timers.

## Consequences
- Threading bugs are fixed once, not per window.
- Tests use a synchronous fake dispatcher and a manual tick source.
