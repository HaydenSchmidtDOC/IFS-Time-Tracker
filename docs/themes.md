# Themes

A theme is one small JSON file. Drop it in the `themes` folder inside the data folder
(Settings → Appearance → Custom → **Open themes folder**). It appears in the Custom theme list
right away, and edits to the active theme apply as soon as you save the file.

## Schema

```json
{
  "name": "Harbour",
  "base": "dark",
  "seeds": {
    "background": "#0E1418",
    "surface": "#172026",
    "text": "#E4EDF2",
    "accent": "#3FB8AF"
  },
  "overrides": {
    "Live": "#FF6B5E"
  }
}
```

| Field | Required | Meaning |
|---|---|---|
| `name` | yes | Shown in the theme list. A file with the same name as a bundled theme replaces it. |
| `base` | yes | `"light"` or `"dark"`. Picks how the other tokens are stepped from the seeds, and the title-bar style. |
| `seeds.background` | yes | Window ground (behind cards and the timesheet). |
| `seeds.surface` | yes | Cards, panels, dialogs. |
| `seeds.text` | yes | Main text. |
| `seeds.accent` | yes | Buttons, selection, focus. |
| `overrides` | no | Set any token below to an exact colour instead of the derived one. |

Colours are `#RRGGBB`. Comments (`//`) and trailing commas are allowed.

## Tokens

Everything except the four seeds is derived, then checked against WCAG AA.

| Token | Derived from | Contrast checked |
|---|---|---|
| `Bg` | `seeds.background` | |
| `Surface` | `seeds.surface` | |
| `Surface2`, `Surface3` | surface stepped toward text (hover, inset rows) | |
| `Border`, `BorderStrong` | surface stepped further toward text | |
| `Text` | `seeds.text` | 4.5:1 on `Bg` and `Surface` |
| `TextDim` | text toward surface (labels, secondary text) | 4.5:1 on `Surface` |
| `TextFaint` | text further toward surface (hints) | 3:1 on `Surface` |
| `Accent` | `seeds.accent` | 3:1 on `Surface` |
| `AccentInk` | near-black or white, whichever reads better on `Accent` | 4.5:1 on `Accent` |
| `Live` | red for the running timer (per base) | |

When a **derived** token fails its check, it is nudged toward black or white until it passes.
When an **overridden** token fails, your colour is kept. Either way the result is written to the
app log (`logs\timetracker-*.log` in the data folder) as `Theme <name>: ...`.

A file that doesn't parse is skipped and its error is logged. If the active theme's file
disappears, the app falls back to Nightshade.

With the System, Light or Dark modes, the accent comes from Windows or the accent slider. Custom
themes always use their own accent.

## Bundled themes

`src/Core/Theming/Themes/`: Light, Dark, Nightshade, Sunset, Terminal. These are good starting
points to copy.

## Asking Claude for a theme

> Make a TimeTracker theme file following this schema: `name`, `base` ("light" or "dark"),
> `seeds` with `background`, `surface`, `text`, `accent` as `#RRGGBB`, and optional `overrides`
> for these tokens: Bg, Surface, Surface2, Surface3, Border, BorderStrong, Text, TextDim,
> TextFaint, Accent, AccentInk, Live. Text must reach 4.5:1 contrast on background and surface,
> accent 3:1 on surface. Theme idea: **<describe it>**. Reply with only the JSON.
