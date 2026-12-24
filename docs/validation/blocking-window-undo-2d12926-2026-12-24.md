# The window that blocks Civil 3D, undo of the last write: live check (2d12926, 2026-12-24)

Tested on the branch of PR #71, server and plugin built from `2d12926`, on a Windows development PC
with Civil 3D 2025.2.6 in Hungarian, with the generated drawing of the
[live smoke test](../LIVE_SMOKE.md). No work drawing was opened. The plugin was installed with
Civil 3D closed.

The merged code is that of `2d12926` plus the write guard of PR #73, which had its
[own live check](write-guard-e7e2940-2026-12-24.md). The two together were tested offline only.

## Live smoke test

60 passed, 1 warning (`X4`, known: `DBMOD` 1 after switching back), 0 failed; the road checks passed
23 of 23.

## Undo (`scripts/live-checks/blocking-window-and-undo.mjs --only undo`)

All 16 steps passed.

| Step | Result |
| --- | --- |
| U1 three added objects and a repeated request | taken back; the second request refused |
| U2 a saved write, then a query and a preview, undone with `saveDrawing` | taken back in the drawing and in the file |
| U3, U4 a changed property, an erased object | the old property and the object are back |
| U5 two writes | the older one refused until the newer one was undone |
| U5b a renamed block above another write | a step of its own: the write below it refused, then both undone in order |
| U5c a changed `LTSCALE` above the write | `CIVIL3D.UNDO_FAILED`, put back with `REDO`; the write and the new `LTSCALE` stayed |
| U6 zoom, pan and regeneration 4 s after the write | taken back, 4 steps used |
| U7 a `LINE` command after the write | `CIVIL3D.UNDO_REFUSED`, which names the command; nothing changed |
| U8 a new alignment | taken back |
| U9 a changed profile height, with a corridor that follows it | the old height is back; alignment, profile and corridor changed during the Undo |
| U10 number of objects before and after | the same |

The undos whose time was noted (U5b, U6, U9) took 50 to 123 ms, U5c with its `REDO` 842 ms.

## The window or command that blocks (`--only windows`)

All 11 steps passed. The titles, texts and buttons were read from a Hungarian Civil 3D.

| Step | Result |
| --- | --- |
| W1 a message box of AutoCAD | refusal after 15 s and `status` name it, with its button |
| W2 the drawing units dialog of AutoCAD | the same, all four buttons |
| W3 the alignment creation dialog of Civil 3D | the same |
| W4 a message box opened by a running script | `status` names it; after it was closed the call went on and returned its result |
| W5 an unfinished `PLINE` | the refusal names the command; no window is reported |

The tester closed the windows on the desktop; the plugin pressed nothing. Civil 3D closed afterwards
without an error in the Windows application log.

## The build before (482c6ab)

The window part passed there as well (11 of 11). In the undo part 12 of 14 passed: the Undo of a zoom
stopped U6 with `CIVIL3D.UNDO_FAILED`, the write was put back and kept, and U7 failed as its
consequence. A probe of the drawing's notifications on the same build showed why:

- `ZOOM` and `-PAN` each make an Undo step, and both the command and its Undo modify the display map of
  Map 3D (`AcMapDMMap`, `AcMapDMBaseElement`). These classes count as a view since `2d12926`.
- `REGEN` and a preview make a step in which nothing changes.
- A changed setting raises only `Database.SystemVariableChanged`, also when it is undone. A renamed
  block modifies only its `AcDbBlockTableRecord`.
- `LASTPROMPT` still held the text before the question while `PLINE` waited for its first point, so the
  replies name the command and no longer a question.

## Not covered

- Undo of large corridor writes, of data shortcuts and of an image with Raster Design.
- Whether every value of an object is the old one after an Undo: the check sees that the objects
  changed, and the script compared the values of its own cases only.
- Dialogs of add-ins, a dialog on another virtual desktop, and a Civil 3D that Windows reports as not
  responding.
- The question whether to load the unsigned plugin: it comes before the plugin runs.
- Civil 3D 2025.2.7 and .NET 10.
