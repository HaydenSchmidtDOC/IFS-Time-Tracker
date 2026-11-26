# 9. Own nav rail, styles and charts over theme tokens

Status: accepted (Phase 4, 2026-11-27). Supersedes ADR 0002.

## Context
ADR 0002 picked WPF-UI for chrome, navigation and dialogs. Its spike used about 300 MB working set against 172 MB for 0.7.3, well over the +30% memory budget. By Phase 4 the theme engine (Phase 2) already derives every token we need, and the wireframes call for a plain left rail, cards, row tables, segmented controls and switches, none of which need a control library.

Reports and Today need a few charts: KPI tiles, a progress meter, segmented bars, stacked day columns and sparklines. Charting libraries (LiveCharts2, ScottPlot, SkiaSharp-based ones) bring their own rendering stack and theming.

## Decision
- **Shell**: `AppWindow` is one window with our own nav rail (RadioButtons styled as `TabItem`/nav items, Settings pinned at the bottom). Pages are `UserControl`s cached by the shell. No WPF-UI dependency.
- **Controls**: implicit and keyed styles in `Themes/Styles.xaml` (`Btn`, `BtnAccent`, `Input`, `Dropdown`, `Card`, `PageTitle`, `Switch`, `SegItem`, `RowBtn`, `LinkBtn`), all bound to theme tokens with `DynamicResource`, so live theme changes need no code.
- **Charts**: small builders in `Shell/Viz.cs` (`StatTile`, `Meter`, `SegmentedBar`, `Column`, `StackedColumns`, `Sparkline`, `Segmented`) made from `Grid`/`Border`. They read token brushes, carry `AutomationProperties.Name` text, and use project colours as given.
- Fallback if chart interaction outgrows this (zoom, brushing, thousands of points): LiveCharts2, after measuring memory.

## Consequences
- No third-party UI dependency; memory stays near the 0.7.3 baseline.
- We own focus, keyboard and accessibility for these controls. The Phase 6 accessibility pass checks them.
- Charts are static per render (rebuilt on data change), which is fine for day/week/month ranges but not for live-streaming data.
