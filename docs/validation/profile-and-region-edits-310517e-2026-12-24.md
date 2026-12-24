# Design profiles, corridor targets and frequency: live checks (310517e, 2026-12-24)

Three runs of `scripts/live-checks/profile-and-region-edits.mjs` in one night, on a Windows development
PC with Civil 3D 2025.2.6 in Hungarian, in the generated drawing of the
[live smoke test](../LIVE_SMOKE.md). No work drawing was opened. The script makes its own alignment
with an arc, design profile, 3D polylines, assembly with two stock lanes and corridor with two regions.

| Run | Recipes and server | Plugin | Result |
| --- | --- | --- | --- |
| 1 | `ebdef77` | `482c6ab` | 32 passed, 6 failed, 3 for information |
| 2 | `bf8a6f1` | `e7e2940` | 44 passed, 2 failed, 3 for information |
| 3 | `310517e` | `c7ed89b` | 43 passed, 0 failed, 3 for information |

The plugin of run 3 was a test build without the last changes of the write guard (PR #73); the plugin
of run 2 had them. The guard refused none of these recipes in any run. The recipes of `310517e`
were judged by the merged guard offline only.

## What failed first, and what changed

- **A rebuild did not follow a moved target** (runs 1 and 2). After a script had moved all vertices of
  a 3D polyline by 0.25, the corridor was not marked out of date, and a rebuild kept the old heights.
  Setting the same targets again, touching the line and setting the profile of the baseline again did
  not help. Changing the end station of the region and putting it back did, and so does setting the
  curve rule of the region to itself, which `rebuild_corridors` does with `rereadTargets`.
- **A mid-ordinate distance outlives a preview** (run 2). After a preview was taken back, the curve
  rule and the spacing were the old ones and the mid-ordinate distance was the new one, in the open
  drawing; the file had not changed. `set_corridor_region_frequency` refuses `preview` since and has
  `checkOnly`.
- **Clearing a slot** (run 1): `new ObjectIdCollection(array)` throws on an empty array.
- **Projected targets** (run 1): the projection stopped at the sample before the end of the alignment.
- Two failures of run 1 were mistakes of the script: it expected the section on the shared boundary of
  two regions to belong to one of them, and 4 of 20 random layouts were invalid.

## Run 3

| Steps | Result |
| --- | --- |
| P1 to P3 `compare_profile_to_surface` | the rows against a sloped TIN plane agree with the calculated heights within 1 mm; fill and cut stretches add up to the length of the profile; a sampled ground profile within 5 cm on an arc |
| T1 to T3, T8, T10 to T12 `set_corridor_region_targets` | 3D polylines set, added, removed and cleared on width and elevation slots, two with options in one slot; every other slot as before; three refusals; a preview left nothing |
| T4 `corridor_offset_check` | the lane edge agrees with the width target at every section but the one on the shared boundary |
| T5 to T7 `corridor_elevation_check` | the lane edge agrees with the elevation target; after the line was moved 13 of 14 sections differ by -0.25, also after a rebuild alone |
| T7b `rebuild_corridors` with `rereadTargets` | 17 of 18 sections agree, largest difference 1.4E-14, the 18th is on the shared boundary; 29 built stations became 33 |
| T9 `corridor_target_audit` with `projectTargets` | one target spans its region, one is reported outside it |
| T1d, F1 to F4 `set_corridor_region_frequency` | spacing, curve rule, mid-ordinate distance and geometry points read back alike from the open drawing and the file; the same call again wrote nothing; `checkOnly` changed nothing; `preview` was refused |
| E1 to E10 `edit_design_profile_pvis` | raise, move, add, remove, curves by length and by K, a whole layout with touching curves, each read back from the open drawing and the file; five refusals; previews of 20 random layouts; the corridor followed after a rebuild |
| I1 `corridor_region_inventory` | a doubled baseline and a leftover region without length found in a second corridor, neither in the first |
| Z1 | `DBMOD` 0 |

## What a new corridor shows and what it saves

Right after it was made, both regions read curve rule "by curvature", 0.2 in the open drawing and "at an
increment", 0.1 in the saved file. The rollback of a later preview brought the values of the file back. Writing
the shown rule and distance to one region put both into the file. The other region, which was not
part of the call, got the distance 0.2 in the file too and kept its old rule there.

## Not covered

- Feature lines, surfaces, alignments and profiles as targets; offset baselines; spirals.
- `mergedCodes` and the finding about a target listed twice: offline only.
- `undoWriteId` on these writes.
- A project corridor or profile.
