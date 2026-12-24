# Undo of a changed surface, and reads of an empty one: live checks (e32b9b8, 2026-12-24)

Run on a Windows development PC with Civil 3D 2025.2.6 (13.7.1458.0) on .NET 8.0.34. Two kinds of throwaway
drawings: those that the [live smoke test](../LIVE_SMOKE.md) had generated (surface `MCP_Ground`, 189 points),
and copies of the tutorial drawing `Surface-3.dwg` (surface `XGND`, 2405 points, a point group, a breakline and
a boundary). No work drawing was opened. The checks are `undo-leftovers.mjs`, `surface-undo.mjs` and
`empty-surface-reads.mjs` in `scripts/live-checks`.

## Undo of a change of an existing TIN surface

**Generated drawing: Civil 3D ended every time**, in the Undo itself, never in the write or in the reads
around it. Always the same message, "Unhandled Access Violation Reading 0x0000", in `AeccLand.dbx` +5495BF as
far as it was looked up.

| Change | Undo | Plugin |
| --- | --- | --- |
| Breakline (twice), `RaiseSurface`, another `StyleId`, each by a script | `undoWriteId` | loaded |
| `RaiseSurface` by a script | Civil 3D's `U` | loaded, its notifications switched off |
| Civil 3D's command `AeccRaiseLowerSurface` | `U` | loaded, two reads in between |
| The same command | `U` | **not loaded** |

The last line shows that this is Civil 3D's own fault. What makes this surface different is not known.

**Tutorial drawing: no crash, but not every change came back.** Read again after the Undo, some also from a
saved copy on disk:

| Drawing | Changes | Back |
| --- | --- | --- |
| Civil 3D was started with it, plugin not loaded | the command | yes |
| Civil 3D was started with it, plugin loaded, no call | the command | yes |
| Civil 3D was started with it, scripts, first run | raise, style, layer, breakline | **none** |
| the same, second run | raise; style, layer, breakline | raise only, **the rest not** |
| Opened later in a running Civil 3D | the command and scripts: raise, style, layer, breakline, with and without reads in between, by `U` and once by `undoWriteId` | all |

`U` gave no message in any of these. A new surface was always undone. In the second run the command was tried
after the script changes, in the same drawing: `U` took it back, while the style, the layer and the breakline of
the scripts stayed. So a loaded plugin and its reads do not take a user's own Undo away. Why script changes stayed
in the start drawing is open, and so is whether a style or layer change by hand would have come back there.

**Not affected:** a corridor's own surface changed through the corridor (switched off, other codes, a second
one) came back.

## With the refusal (e32b9b8)

Generated drawing, plugin and server built from the commit; smoke test before it: 60 cases passed, the known X4
warning.

- Raise, style and breakline: each `undoWriteId` was refused with `CIVIL3D.UNDO_REFUSED` and named the surface, the
  receipt of each write had `undoWarning`, nothing changed and Civil 3D stayed open.
- A new surface made after the three was undone, although the refused writes lie below it.
- A design speed, and a corridor's surface switched off or added, were undone as before.

Live not covered: the refusal of a layer change; a write that changes a surface and other objects.

## Reads of a surface without points

A surface that nothing was added to, one read per call:

| Read | Answer |
| --- | --- |
| `GetGeneralProperties`, `GetTerrainProperties`, `GetTinProperties` | "The surface has no point or triangle." |
| `FindElevationAtXY`, `FindTriangleAtXY`, `FindVertexAtXY`, `FindEdgeAtXY`, `SampleElevations`, `GetIntersectionPoint` | An error that a script can catch |
| `GetBoundedVolumes`, `GetVerticesInsideBorder`, `Vertices` (count and loop), `GetTriangles(false).Count`, `GetTriangles(true).Count` | 0 |
| A loop over `GetTriangles(false)` or `Triangles` | **Ends Civil 3D** (access violation in `TinSurfaceTriangleEnumerator.MoveNext`; the process hangs without a window) |

On `e32b9b8` the two loops were refused with `CIVIL3D.SANDBOX_VIOLATION` before anything ran; the other 16 reads
answered as above. On `866794e` the repaired `export_landxml` had refused ten such surfaces of the tutorial drawings.

Not tried: a loop over the triangles of a surface with two points, or with all its triangles hidden; volume and
grid surfaces.

## Other changes taken back in the same round

`undo-leftovers.mjs --only others` on plugin source `2e6cdaf`: the end of a sample line, a code set, a lane width
with its rebuild, a style's display, a feature line's code, points and a new one, COGO points, the drawing scale,
a dropped region, a second baseline and the three corridor surface cases came back whole. After a split region and
after another assembly, and once after a corridor surface was switched off, the region's curve rule was not the old one, which the receipt says (`notRestored`). After an
added region the corridor had 11 sections in place of 19, and the receipt said complete; the curve rule left by the case
before it is a possible reason.
