# Writes after a zoom: what DBMOD says and what is let through (08184f8, 2026-12-29)

On a Windows PC with Civil 3D 2025.2.6 in Hungarian, plugin and server both built from `08184f8`. The only drawing was
the generated one of the [live smoke test](../LIVE_SMOKE.md), which had made it right before and passed (60 cases, 1 known
warning: X4).

`scripts/live-checks/view-only-changes.mjs`: 17 passed, none failed. It types Civil 3D's own commands and saves the
drawing before each one, so that `DBMOD` shows that command alone.

## What sets which value

| After | DBMOD |
| --- | --- |
| Zoom to the extents, zoom by a factor, pan, in model space | 16 |
| Regen | 0 |
| Two windows, one window again | 9 |
| Coordinate system turned, and set back | 4 |
| View from above | 20 |
| To a sheet, first time, later | 29, 13 |
| Back to model space | 29 |
| Into a viewport of the sheet and out of it | 12 |
| Zoom on the sheet itself | 24 |

## What is let through with `requireClean`

| Case | Result |
| --- | --- |
| Zoom in model space, then a write; a write with a backup | run, saved; the lines counted in the saved file too for the first |
| Zoom, a preview, then the write; zoom, a script that fails, then the write | both trials left 16 as they had found it; both writes ran |
| Zoom, then an undo of the last write | undone and saved |
| Zoom between a write's save and the look after it | one save, `dbmodAfter` 16 |
| Zoom and a line drawn by hand (21) | write and preview refused |
| Zoom inside an unlocked viewport: scale from 0.108 to 0.216 | refused inside it (16), on the sheet (24) and back in model space (29) |
| Pan inside it: view center moved by 5 and 5 | the same |
| Zoom on the sheet itself (24) | refused |

The first version, `20c218a`, let 8, 16 and 24 through on every tab. Its run (script of `f038792`) passed all cases in
model space and failed the two inside the viewport: the sheet had another scale, and `DBMOD` said 16 and 24. That is why
the rule holds only for 16 and only on the Model tab.

**Not verified:** zooming with the mouse wheel (the check uses the commands), a write after the window, coordinate system
and view commands of the first table and after a mere change of the tab (their values are measured, the refusal follows
from the rule), other releases of Civil 3D.
