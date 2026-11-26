# 4. Timesheet calendar stays a custom control

Status: accepted (Phase 0, 2026-11-26)

## Context
The week calendar needs: a live running block patched in place every second, blocks that cross midnight (split into rows that move together), resize that tracks the neighbouring block, the live block as a hard stop, snapping to other block edges and "now", an AI usage lane and cost axis. Reviewed in `TimesheetWindow.xaml.cs` (snap, magnets, `TryPlanMovePushes`, `BeginResize`, `BeginMove`). Generic schedulers (Syncfusion, Telerik, open-source WPF calendars) model appointments, not these rules.

## Decision
Build `CalendarCanvas` (rendering) + `DragController` (gestures) in `src/App/Timesheet`. All time rules live in pure Core code: `SnapEngine`, `BlockEditRules`, `LiveBlockProvider`, tested without UI.

## Consequences
- More code to own, but the hard rules become unit-testable for the first time.
- Snap results return which target won, so the UI can draw a guide line and tooltip.
