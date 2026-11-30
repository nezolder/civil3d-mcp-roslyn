# Reading another drawing and switching drawings: live probe (ee1db63, 2026-11-30)

A one-off examination before the `drawingFile` input and the `switch_drawing` recipe were built.
It ran in Civil 3D 2025 with its metric profile, Windows with regional format hu-HU, through a
server built at ee1db63 and the installed plugin of main 1b2440a (so the plugin had neither
feature yet; everything below was done by scripts sent through `civil3d_query` and
`civil3d_execute`). The probe driver (`scripts/drawing-probe.mjs`, `scripts/drawing-probe/` at
ee1db63) was removed before the merge.

Drawing: the generated drawing of the live smoke test (`mcp_smoke.dwg`, 1.29 MB) right after a
full smoke run in a Civil 3D the smoke had started (35 pass, 1 warning: plugin and server builds
differ, as expected), so it held the ground surface, the centerline, two profiles, a profile
view, sample lines with sections and the `BasicLane` corridor. Two plain file copies of it
(`mcp_smoke_b.dwg`, `mcp_smoke_c.dwg`) were made next to it. Every call carried
`expectedDrawing`; no call was sent twice. Result: **42 steps, all as expected**, 72 s.

## Reading a DWG file in a side database

The scripts read a file with `new Database(false, true)`, `ReadDwgFile(path,
FileOpenMode.OpenForReadAndAllShare, true, null)` and `CloseInput(true)`, and compared 60 facts
(alignment length, entities, profiles, profile view, PVIs, sample lines and sections, TIN
statistics, corridor baseline, regions and the applied section at mid station with its points,
links and shapes) read from the file with the same facts read from the open drawing.

| Case | Result |
| --- | --- |
| P1 | A copy of the drawing (not open): all 60 facts equal. Opening the file 134 ms, reading the facts 23 ms. `DBMOD` of the active drawing stayed 0. |
| P2 | The active drawing's own file: facts equal, but `DBMOD` of the active drawing went from 0 to 16 (the view bit only). |
| P3a–b | A layer made in the open drawing without saving: the side database did not have it, the open drawing did. The side database shows the saved state. |
| P3c–d | After a save the layer was in the file as well. |
| P4 | 20 catalog read recipes, run once on the open drawing and once with `Database`, `Transaction` and `CivilDoc` bound to a side database of its saved file: 19 gave the same result. `corridor_region_inventory` differed in two values: the frequency along curves was `CurveByCurvature` with mid-ordinate 0.2 in the open drawing and `CurveAtIncrement` with 0.1 in the file. The corridor had been made with default frequencies; the cause is not known. |

`drawing_info`, `road_design_readiness` and `alignment_geometry_audit` also read `Document`,
`Editor` or `Application`; they gave the same result only because the open drawing and the file
were the same drawing, so those reads stay unverified for another file.

File copies share the `FingerprintGuid` of their source (both open copies showed
`{7A460B97-97EB-0141-A8D0-4EBCFF4FB4E6}`); the full path tells them apart.

## Opening and activating drawings from a call

| Case | Result |
| --- | --- |
| S1 | Opening a second drawing from the application's idle event, asked for by a read: done; the drawing was active right after. The next query with the old `expectedDrawing` was refused (`CIVIL3D.DRAWING_MISMATCH`, `not_started`). |
| S2 | Activating the other open drawing from the idle event, and with `ExecuteInApplicationContext` inside the call: both done. |
| S3 | Opening a third copy read-only from the idle event: done, `IsReadOnly` true. |
| S4 | Closing that copy without saving from the idle event: done. |
| S5a–d | A write with `saveDrawing` that activated the other drawing inside its call (application context): the new layer went into the drawing the call started on and was saved there (in its file: yes; in the other drawing's file: no). The receipt said committed and saved, and the save settle step stopped with `activeDrawingChanged`. |
| S6 | Activating directly inside the command: no hang (2.65 s); at the call's return the old drawing was still active, right after it the new one. |
| S7 | End: two drawings open, the fixture active with `DBMOD` 0. Switching back to a drawing once set its `DBMOD` to 1. |

Nothing hung, and no dialog was seen. The probe's Civil 3D was left open for the user to close
without saving.

## What the design took from it

- A read of another drawing works on its saved file in a side database; the reply has to say that
  unsaved changes of an open drawing are not in it.
- A switch has to happen after the call's command, not inside the script: the plugin does it from
  the idle event while the call still holds the operation lock, and reports the drawing that is
  active afterwards.
- Opening read-only is the safe default; closing drawings is left out.
- Identification after a switch needs the path as well as the fingerprint.
