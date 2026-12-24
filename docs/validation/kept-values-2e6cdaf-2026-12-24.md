# What Civil 3D keeps after an Undo, a preview and a failed script: live checks (2e6cdaf, 2026-12-24)

Run on a Windows development PC with Civil 3D 2025.2.6 (13.7.1458.0) on .NET 8.0.34, in drawings that the
[live smoke test](../LIVE_SMOKE.md) had generated (60 cases passed before each run, the known X4 warning).
No work drawing was opened. The checks are `scripts/live-checks/undo-leftovers.mjs` and
`preview-survivors.mjs --undo yes`.

## What Civil 3D leaves changed (plugin b68d9cb, before the repair)

A write that changed one thing was taken back with `undoWriteId`, and everything was read again.

| Change of a corridor region | After the Undo |
| --- | --- |
| A target of a slot, set on the region, the baseline or the corridor, with or without a rebuild in the same write or the next | The built corridor is the old one, **the target is the new one** |
| `MODAlongCurves`, `MODAlongTargetCurves` | Stay as set |
| Description, region name, out-of-date mark, spacing, curve rule, end station, added stations | As before |

The same target also stayed **after a preview**, and a save then wrote it to the file: a copy of the saved
drawing, opened again, had it. `SampleLine.LockToStation` and the curve group names of alignment entities
stay as well, as they do [after a preview](preview-leftovers-55a73fb-2026-12-24.md).

These came back whole: a design speed, a station equation, the reference point, the style and an arc's radius
of an alignment, an added line, the height of a PVI, an added PVI, and the bands, range and grade line
override of a profile view.

## With the repair (2e6cdaf)

The plugin reads these values before the script and sets them back itself.

- **Undo:** 16 corridor cases. No target and no distance is left, with one target, two targets, none, and
  another one in place of the first. After a changed spacing the corridor is marked as out of date, after a changed
  extent it also still has the new number of sections; one rebuild made both equal to the start.
- **Preview:** 11 cases, among them the recipe `set_corridor_region_targets` setting, adding, replacing,
  removing and clearing targets: nothing left, `rolledBack: true`. A saved drawing stays without unsaved
  changes (`DBMOD` 0 before and after).
- **Failed script:** 2 cases that throw after the change: nothing left.
- **Saved and opened again:** the undone target is not in the file.
- A whole preview call took 22 to 311 ms on this small corridor. A drawing with many corridors was not measured.

The build before (`b7ec8d8`) failed one of the preview cases: with two targets in a slot nothing was set back.
Its receipt said so (`rolledBack: false`, `notRestored`).

**Not repaired, and reported as such:**

- The Undo of `LockToStation` alone is refused as before with `CIVIL3D.UNDO_FAILED`: the change is still there.
- After one write that changed every setting of a region at once, `CorridorAlongCurvesOption` differed after the
  Undo. Set alone, or together with the spacing, it came back.
- A script that never names what it changes (reflection, `dynamic`) is not noticed; the check's own sample line
  pass is such a script.

A corridor made in the same session shows a mid-ordinate distance of 0.2 while its file holds 0.1, also a
corridor that neither these checks nor an Undo had touched. Such a difference after opening again is Civil 3D's own.
