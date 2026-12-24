# Corridor targets and design checks on the cases left out: live checks (866794e, 2026-12-24)

Several runs in one night on a Windows development PC with Civil 3D 2025.2.6 in Hungarian, plugin
release `b68d9cb` and at the end the source of `08a0cef`, in fresh generated drawings of the [live smoke test](../LIVE_SMOKE.md) and, read from
disk only, the tutorial drawings that Civil 3D installs. No work drawing, office template or survey
was used. The scripts are `corridor-target-kinds.mjs`, `large-design-checks.mjs` and
`style-components.mjs` in `scripts/live-checks`; they work out the expected values themselves. The whole smoke test passed on `6bec147` (59 cases, two
known warnings); after it only `export_landxml`, documents and the live script changed.

| Script | Commit | Result |
| --- | --- | --- |
| `corridor-target-kinds` | `a968053` | 18 passed, 12 failed (faults of recipes and script) |
| | `a30c250` | 32 passed, 11 failed: O1, R4, D2 to D4 the script, the rest under "Undo" |
| | `e46663b` (targets, offset, spirals) | 26 passed, 3 failed: T8b, O2, O5, see below |
| | `0aaf942` (targets, offset) | 21 passed |
| | `1342382` (offset) | 10 passed |
| | `6bec147` (undo) | 15 passed |
| `large-design-checks` | `fdd5f71` | 15 passed, 21 failed: T2 the script, 20 times `export_landxml` with `drawingFile` |
| | `e46663b` (template) | 8 passed |
| | `0aaf942` (wizard) | Civil 3D ended, see "Superelevation wizard" |
| | `f16d200`, `0aaf942` (samples) | 151 of 161 drawings passed, see M1 |
| | `0aaf942` (samplestyles) | 161 drawings compared, see N1 |
| | `1342382` (sampleprofiles, samplestyles) | read only, explained M1 and N1 |
| | `6bec147` (samples of 17 drawings, samplestyles of 27) | all passed; the samples of ten more ended Civil 3D, see "Reads that end Civil 3D" |
| | `866794e` (emptysurfaces, samples of those ten drawings) | all passed |
| `style-components` | `a30c250` | found the read that ended Civil 3D |

## Corridor targets

A straight and curved axis (radius 150), a lane of 3.6 m, 23 sections. The built edge is compared with
the target at each section, without a recipe.

| Case | Result |
| --- | --- |
| Offset alignment, another alignment with its own profile, a second profile of the axis, feature lines with and without arcs, a polyline with an arc, an old-style 2D polyline | at the target at all 23 sections, in plan and, where the target has heights, in height |
| A profile or a surface as width, an alignment or a 2D polyline as height; the corridor's own surface, a volume surface, an alignment, two surfaces as surface target | refused, nothing written |
| Daylight subassembly (`DaylightStandard`) on a surface, then on one 0.5 higher | 46 end points, none off, both times |
| Moved feature line (0.25), offset alignment (0.5), target profile (0.1) | followed by a plain rebuild with `onlyOutOfDate: false`, although the corridor was marked up to date |
| Moved 3D polyline | not followed by a plain rebuild; followed after the region's end, start, processing switch, spacing or targets were set and set back, with the same 23 sections |
| The same by setting the curve rule to itself (the way of `rereadTargets` until now) | followed, but 23 sections became 30 and the saved spacing settings changed; refused by Civil 3D for corridors that already had the rule |

A new corridor shows other spacing settings in the open drawing than in its file (curve option by
curvature and 0.2 against at an increment and 0.1).

## Targets read from a file

With two targets assigned in the open drawing, `GetTargets()` on the same corridor read from the saved
file answered no slot at all (T8b), and so in every read of the undo cases. The recipes took that for a
region without targets. Since `0aaf942` they call it unknown, which T8b confirmed on that commit.

## Spirals

An axis with spirals of 30 and 40 m on radius 120: spacing on spirals (23 sections became 61, at most
3 m apart on the spirals), sections at superelevation stations, spacing on target curves; in the open
drawing and the file alike. After a profile edit the built heights followed at all sections. An offset
alignment with spirals and its own profile as targets: the built edge within 1.1 mm at 62 sections.
`corridor_offset_check` and `corridor_elevation_check` cannot measure a target with spirals, the second
one also not a feature line with arcs; they say `incompleteTargets`.

## Offset assembly

A corridor whose assembly has an offset assembly at 15 m, in the last run also 0.5 m up, with one lane (3.6 m, 2 %).

- The region has the slots of that lane; there is no slot for the alignment and profile of the offset
  baseline. A width target for the lane works (edge from 18.6 to 25).
- Civil 3D builds the lane at the right height: the corridor's feature lines lie at 102.073 beside a
  profile height of 102.145. But `CalculatedPoint.XYZ` of its applied points is in the system of the
  offset assembly, (station, offset, height above its baseline), here (100, 3.6, -0.072).
  `corridor_points_by_code` gave that -0.072 as the elevation, without a warning. The recipes that use
  XYZ now convert the station, offset and height with the baseline they count from. On `1342382` the
  position and height of the lane's edge agree in `corridor_points_by_code`, `corridor_applied_section`
  and `road_section` with the corridor's own feature line, to the last digit shown (102.4453).
- `OffsetBaseline.SetAlignmentAndProfile`, inherited from the main baseline and not described for this
  use, gave the offset baseline its own alignment and profile. Station, offset and height of the points
  then count from that baseline, and the three recipes again agree with the feature line (102.2333). The
  lowest point of the corridor's extents was -0.55 afterwards, the height in the system of the assembly,
  so a recipe does not use the call. A later edit of that profile named the corridor as affected (O8).

## Undo

Creating a corridor of some 500 sections was undone completely, saved and unsaved. After the undo of
a target change or of new region settings the sections, stations and spacing came back, but the
target and the mid-ordinate distances kept the undone values, and the receipt said complete. That is a matter of the plugin and not of these recipes:
[What Civil 3D keeps after an Undo](kept-values-2e6cdaf-2026-12-24.md). On `6bec147`, merged with that
repair, all ten steps passed: the receipt names three values set back after a target, one after new
settings and two after a rebuild, and the target is the old one again. The undo of a data reference was
not tried: `DataShortcuts.CreateReference` needs an active data shortcut project, a setting of the
computer.

## Design checks

| Steps | Result |
| --- | --- |
| E1, E2 `superelevation_audit`, divided road | eight lanes and shoulders at 11 stations read back without a difference; 25 transitions, 40 slopes midway equal to Civil 3D's; the four lanes above the limit at both ends of the full superelevation |
| E3 | the same table imported from a CSV file: the same result |
| T1 `compare_with_template` | 1500 added layers and some 1000 added styles, 3226 entries: a copy matches in 1.3 s |
| T2 | 173 changes made at random, all found and nothing else, 2.1 s. In the first run seven of them were missing in the expectation: a child label style inherits a changed text height |
| T3 | the imperial and the metric template that Civil 3D installs, 0.6 s each |
| B1 to B5 `as_built_check` | a curved surface (6161 points, 12000 triangles) and 4042 surveyed objects: 3190 points compared in 0.4 s, 10 planted outliers, 30 outside, 12 without height, every number of the statistics as worked out; 800 blocks by code, 742 points by station along an arc, the same from a file that was not open |
| L1 `export_landxml` | station equations, spirals, curves, symmetric, asymmetric and circular vertical curves, a surface with a hole (11543 of 12282 triangles visible), an offset alignment with spirals; no difference |
| Schema | 124 files, those of L1 and of the tutorial drawings, and 24 files of the last runs valid against the official LandXML 1.2 schema that Autodesk InfraWorks installs, no message (`validate-landxml.ps1`) |
| M1 161 tutorial drawings, from disk | 293 alignments, 19 of them with superelevation of Civil 3D's own making; 38 corridors; 149 surfaces and 293 alignments exported to LandXML, no difference in plan. The ten failures were one: `list_surfaces` stopped at a surface without a point. With that changed, and `export_landxml` as well, the ten passed on `866794e`. For 17 surface profiles of the tutorials the first runs warned of heights 0.02 to 0.49 beside the drawing: these profiles have vertical steps, two PVIs at one station (at most 0.04 mm apart), and `ElevationAt` gives one of the two heights. Both are in the file. Since `d80325d` the recipe counts them (twelve in each of ten drawings, up to 0.4947; two in each of seven, 0.0235) and gives no difference. |
| N1 their styles against the test drawing | 161 comparisons in 88 s, Civil 3D kept running; the object layer settings of assemblies and corridors cannot be read from these drawings, in all three looked at closer. |

## Reads that end Civil 3D

`compare_with_template` ended Civil 3D twice on tutorial drawings, each time with an access violation:

- `Assembly-2a.dwg`: `GetDisplayStylePlan(GridAtHGP).Visible` of one profile view style of 2003. The
  same component of other styles was read without trouble, and all 2499 other component reads of the
  drawing as well.
- `Profile-2A.dwg`: `LabelStyleBlockComponent.Block.BlockName` of a child label style.

Both reads are out of the recipe and named in `notCompared`; the 161 drawings then went through.

`export_landxml` ended it on `Pipe Networks-1B.dwg`, with an access violation as well: `foreach` over
`GetTriangles(false)` of a surface that nothing was added to. `GetGeneralProperties()` throws "The surface
has no point or triangle." there, which a script can catch. The recipe asks for it first since `866794e` and
refuses the surface; three test surfaces (nothing, two points, all triangles hidden) and the ten drawings
got that answer. The statistics stopped all of them, so the recipe's second check, the count of the
triangles, was not reached in Civil 3D.

## Superelevation wizard

`_AeccCalcEditSuperelevation`, started by the script for a new alignment with two bends (radius 150 and
180, spirals of 40 m) and clicked through with its defaults, ended Civil 3D twice, seconds after Finish
("Unhandled e06d7363h Exception"). In the second run nothing was sent to Civil 3D from the start of the
command on. Whether the alignment, the installed criteria file or the start from a script is the cause
is open; it does not show that the wizard fails in general. The divided road was not tried. The 19
tutorial alignments above stand in for a table that the wizard made.

## Not covered

- An office template, a real survey, a project corridor.
- Undo of a data reference. Baselines and offset baselines along feature lines; pipe networks as targets.
- `corridor_section_check` and `corridor_code_inventory` compare offsets as Civil 3D gives them; for an
  offset baseline with its own alignment these count from that one.
