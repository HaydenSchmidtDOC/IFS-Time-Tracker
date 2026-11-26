# 8. Migrate in place, one screen at a time

Status: accepted (Phase 0, 2026-11-26)

## Context
A big-bang rewrite leaves the app broken for weeks. The app is used daily.

## Decision
Work on trunk with short branches per phase. New pages replace old windows one by one. An alias dictionary maps old theme keys to new tokens so old windows keep rendering until they are deleted. Each phase ends with: build passes, tests green, app runs.

## Consequences
- Two styles coexist for a while; the alias layer and dead windows are removed in Phase 6.
- Every phase is shippable as a beta build if needed.
