# Superelevation, template, as-built and LandXML recipes: live checks (eec4fd4, 2026-12-24)

Four runs of `scripts/live-checks/design-checks.mjs` in one night, on a Windows development PC with
Civil 3D 2025.2.6 in Hungarian, in the generated drawing of the [live smoke test](../LIVE_SMOKE.md).
No work drawing was opened. The script makes its own alignment (line, spiral, arc, spiral, line; radius
120, spirals of 30 and 40 m), design profile, offset alignment, survey points and blocks, and works out
the expected values itself.

| Run | Recipes and server | Plugin | Result |
| --- | --- | --- | --- |
| 1 | `c7ed89b` | `c7ed89b` | 17 passed, 3 failed |
| 2 | `fb5aa59` | `e1417e9` | 23 passed, 1 failed |
| 3 | `909908a` | `1da4411` | 24 passed, 1 failed (a mistake of the script) |
| 4 | `eec4fd4` | `8b13b4d` | 25 passed |

## What failed first, and what changed

- **Default superelevation entries** (run 1). A new alignment already has a superelevation curve for its
  bend and one critical station at each end, all with slope 0. `superelevation_audit` took them for a
  superelevation; it answers `noSuperelevation` since.
- **Lanes that were never set** (run 2). `GetSlope` returned 0 at every critical station for the
  inside lanes, which nobody had set, and not the exception that the recipe expected. They were listed as
  flat from end to end. They are named in `zeroSegments` since and not checked.
- **Stations inside an offset spiral** (run 1). The point at a station of the offset alignment lay 0.146 m
  from the written line, along the road. Civil 3D counts the stations there in proportion to the
  parent spiral, not along the curve. The position across is right within 1 mm. `export_landxml`
  reports the shift (`spiralStationShift`) since.
- Mistakes of the script: a drawing that was marked modified before the run, critical station types in the
  wrong transition region, the inside lane looked up in place of the outside one, and a lane that is in no
  tool catalogue (runs 1 to 3).

## Runs 3 and 4

| Steps | Result |
| --- | --- |
| E1 to E3 `superelevation_audit` | slopes set at six stations read back in percent, no difference; the expected 10 transitions, 6 flat stretches and 4 slopes above the limit; the level stations at 55 and 270; the slope that Civil 3D gives in the middle of every transition agrees with the straight line |
| E4 built lanes | a corridor with two lanes that follow the superelevation (`LaneOutsideSuperWithWidening`, 3.6 m each side): at all 23 sections, transitions included, the built slope equals the one worked out from the slopes set, +0.05 and -0.05 at full superelevation |
| T1 `compare_with_template` | a copy of the drawing: 95 families, 707 entries, no difference, 0.8 s |
| T2 | exactly the five changes made: layer colour and lineweight, a new layer with its object, a contour colour of a surface style, a label text height, a new alignment style |
| T3 | the metric template that Civil 3D installs, 0.4 s: 2 different, 3 extra, none missing |
| B1 to B5 `as_built_check` | known deviations from the ground plane found within 0.2 mm for points, blocks with written heights and COGO points; tolerances, outlier, offsets from the alignment and groups by station as expected; the same from a saved copy that was not open |
| X1, X2 | the same blocks in an attached drawing that was moved and raised: the same deviations; with that drawing unloaded the result is `partial` and names it |
| L1, L2 `export_landxml` | position worked out from the file alone within 0.001 mm of Civil 3D at 121 points, spirals included; heights of the profile within 0.0001 mm |
| L3 | Civil 3D's own LandXML import read the surface back: 320 triangles, 189 points, area 64000, the three test heights equal |
| L4 | an existing file was not replaced |
| L5 | offset alignment: at most 0.8 mm beside the curve; 0.1457 m along it, 0.1458 m reported |
| Z1 | `DBMOD` 0 |

E4 also settles the unit: `GetSlope` gives a ratio (0.05 is 5 %), as the recipe takes it. The first lane tried, `LaneOutsideSuperMultiLayer`, did not follow the superelevation with the parameters that the script found; why was not looked into.

Between runs 3 and 4 only `compare_with_template` changed (names in settings are compared without regard to case) and `main` was merged. The step with names that differ only in case ran offline only. The figures of T1 and T3 are from run 1; both passed in every run.

## Not covered

- Superelevation from the Civil 3D wizard, divided roads, shoulders, axis of rotation.
- A project template with thousands of styles; a survey of a project; blocks without written heights in
  an attached drawing.
- The LandXML file in other software, and its check against the official schema file. Alignments and
  profiles were not read back by Civil 3D's import, only the surface. Station equations, curves in the
  profile other than the symmetric parabola and drawings in feet: offline only.
- `collapsedTriangles` with real close points: offline only.
