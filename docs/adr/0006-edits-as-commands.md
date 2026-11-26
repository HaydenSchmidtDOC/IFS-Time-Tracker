# 6. All block and project edits go through reversible commands

Status: accepted (Phase 0, 2026-11-26)

## Context
UI handlers write CSV and JSON directly. Delete asks for confirmation because there is no undo. Overlap and snap checks are repeated in several handlers.

## Decision
`ITimesheetEditor` executes commands (add, move, resize, split, delete, change project, edit note) that each know how to undo themselves. The editor validates with `BlockEditRules`, persists, and keeps an undo/redo history.

## Consequences
- Ctrl+Z / Ctrl+Y and "Undo" snackbars replace confirmation popups.
- One code path writes the log, so persistence bugs have one place to look.
- Undo history is in memory only; it is cleared when the app restarts.
