# Corridors whose subassembly files are missing, and the read recipes on a real model: live checks (b84a46a, 2026-12-24)

Several runs in one afternoon on a Windows development PC with Civil 3D 2025.2.6 in Hungarian and plugin
release `7e9dab7`; only the server side changed. Two kinds of drawings:

- the generated drawing of the [live smoke test](../LIVE_SMOKE.md), with a copy of a Subassembly Composer
  package that Civil 3D installs in place of an office's own one;
- a local copy of a designed street model with ten corridors, opened by a Civil 3D process that had no access
  to the network drives. The originals were neither opened in Civil 3D nor changed. Its names, geometry
  and quantities are not in this repository.

The scripts are `real-model-checks.mjs`, `missing-subassembly-files.mjs` and the group `afterundo` of
`corridor-target-kinds.mjs` in `scripts/live-checks`.

| Script | Commit | Drawing | Result |
| --- | --- | --- | --- |
| `real-model-checks` | `f1db6f6` to `380e4cf` | model copy | all 40 cases passed at the end; two faults found on the way, see "Read recipes" |
| `corridor-target-kinds` (`afterundo`) | `986b7de` | generated | see "The rebuild after an Undo" |
| `missing-subassembly-files` | `75638bd` | generated | the finding below, and the four gaps that `b84a46a` closed |
| | `b84a46a` | generated | 13 cases and 5 preparing steps, all passed |
| | `9431a05` | generated | the same and two cases with an offset assembly, 19 passed, none failed |
| `real-model-checks` (`overview`, `targets`, `sections`) | `b84a46a` | model copy | 24 of 24 passed in 26 seconds |
| Whole smoke test | `b84a46a`, `9431a05` | generated | each time 59 passed, 2 known warnings (S1b, server and plugin from different builds on purpose; X4) |

## What a missing file does

| Case | Result |
| --- | --- |
| The file goes away while the drawing is open | The status stays up to date. Spacing changes, rebuilds and the recipes lose nothing |
| The drawing is opened without the file | `Subassembly.Status` is `FileNotFound`; the built geometry is still there; the subassembly's target slots are no longer listed |
| Rebuild without a change | The geometry stays |
| Rebuild after a change (closer sections in one region) | The subassembly has no point, link or shape in any of the 25 sections. No dialog, no error, `IsOutOfDate` is false |
| Profile edit with a corridor that is rebuilt automatically | The same, at once |
| Undo of that write | All sections as before |
| The file is back, the drawing still open, or another drawing opened in the same session | Still not found: Civil 3D remembers it for the session. Opening a drawing with the file at a place it can reach clears it |
| The emptied corridor saved, then opened with the file | The status is up to date, and a plain rebuild leaves it empty. A change of every region and a rebuild bring everything back |

On the model copy more than half of the subassemblies came from packages on a network drive, and the same
happened there: after a spacing change in one region the corridor lost these parts along the whole baseline.
Autodesk's help describes the effect for corridors sent without their packages.

## The recipes

On `b84a46a`, in a drawing opened without the file:

- `corridor_summary`, `corridor_region_inventory`, `corridor_target_audit`, `road_context` and
  `assembly_inventory` name it; `corridor_summary` does so also with `drawingFile`, and reports nothing while the
  file is in its place. `corridor_target_audit` answers `missingSubassemblyFiles` as its status.
- `rebuild_corridors`, `set_corridor_region_frequency`, `set_corridor_region_targets` and, for the corridor that
  is rebuilt automatically, `edit_design_profile_pvis` refuse, and nothing in the drawing has changed.
- With `allowMissingSubassemblyFiles` the spacing is set, the subassembly is empty, `corridor_section_check`
  finds it in `subassembliesWithoutGeometry`, and the Undo brings all sections back.
- In the emptied, saved and reopened drawing a plain `rebuild_corridors` leaves the subassembly empty, and
  `buildAnew: true` gives exactly the points and target slots of the original.

Until `9431a05` the recipes looked only at the main groups of an assembly. With the package only on an offset
assembly, a spacing change by own code emptied it at all 61 sections in the same silent way, and the Undo brought
it back. On `9431a05` `corridor_summary` and `assembly_inventory` name the file there too, and `rebuild_corridors`,
`set_corridor_region_frequency` and `set_corridor_region_targets` refuse with nothing changed.

On the model copy the check found no emptied subassembly, and the target audit named missing files in exactly
the corridors that have parts from packages.

## Read recipes

`corridor_summary`, `corridor_region_inventory`, `corridor_target_audit`, `corridor_section_check`,
`compare_profile_to_surface`, `compare_with_template` with four office templates, `as_built_check` with a survey
of some thousand points, `export_landxml` and others were compared with values that the script works out a second
way. They agreed. Every call took between 0.1 and 1.5 seconds, and all sections of all corridors could be read.
The LandXML files are valid against the official 1.2 schema.

- A page of 38 000 characters is cut before it is sent, but its next offset counted the uncut rows. Seven recipes
  now go on where the page was cut.
- The default of `corridor_section_check` reported every coded link under 0.30: more than 100 000 findings. After
  `b84a46a` only the answer without any check asked for changed: `coverage` stands for the sections read, and
  `coverageNote` says that no code was checked. That was tested offline.

## The rebuild after an Undo

- On the generated drawing a corridor was changed (spacing, targets, region end) in a preview and in a write,
  the write was undone with `undoWriteId`, and the next rebuild was compared with the original, point by point
  (780 points). It was the same in all cases. After the Undo of a moved region end the last sections were
  missing until that rebuild; the corridor was marked out of date.
- On the model copy, with the packages missing, Civil 3D's own `U` after a change of the largest corridor ended
  Civil 3D. The plugin refuses such an Undo, because the corridor's own surface and the associative network count
  as changed by others. That stays so.

## Not proven

- Several packages of which only some are missing; country kits; assemblies of .NET subassemblies whose DLL is missing.
- Whether `U` also ends Civil 3D on that model when the packages are there.
- `rebuild_corridors` with `buildAnew` on a designed model and in a region whose targets are assigned: the target
  slots in the generated drawing were there but empty.
- The refusal of `add_sample_line_stations_to_corridor` live; it is tested offline and shares the check.
- With an offset assembly: the refusal of the profile edit, the repair with `buildAnew`, and the other reads.
- A network drive that really drops out; the tests moved the file away.
