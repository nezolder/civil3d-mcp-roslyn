---
name: civil3d-corridor-reading
description: Read, check or rebuild a Civil 3D corridor through this server - offsets and elevations of coded corridor points along stations, one built section in full, regions, targets, assemblies, section faults, out-of-date corridors.
---

# Reading and rebuilding corridors

Use a known recipe directly, adapt a template or write custom C# for the task.

## Finding the right objects

1. `civil3d_skills` with `action: "status"` names the drawing; pass its `databaseFilename` and
   `fingerprintGuid` as `expectedDrawing` in every later call.
2. `civil3d_query` with `skill: "corridor_summary"` lists the corridors with their handles,
   baselines, regions and whether each is out of date. For a known handle, use it directly.
3. For unfamiliar inputs, use `civil3d_skills` with `action: "get"` and `view: "card"`.

## Which recipe

| Question | Recipe | Tool |
| --- | --- | --- |
| What controls a road section and where else a change could matter | `road_context` | `civil3d_query` |
| What depends on a profile, assembly, target or surface and what to rebuild first | `change_impact` | `civil3d_query` |
| Measured crossfall, width and grouped deviations on either side | `road_section` | `civil3d_query` |
| Offset and elevation of points with given codes at many stations (edges, crown, daylight, ditch) | `corridor_points_by_code` | `civil3d_query` |
| Everything at one station: subassemblies, links with slope, shapes | `corridor_applied_section` | `civil3d_query` |
| Regions, their station ranges, frequency, gaps and overlaps | `corridor_region_inventory` | `civil3d_query` |
| Which targets a region uses and whether they are set | `corridor_target_audit` | `civil3d_query` |
| Configured transitions, possible overlaps and control stations | `corridor_transition_audit` | `civil3d_query` |
| Assemblies, subassemblies and their input parameters | `assembly_inventory` | `civil3d_query` |
| Faults in the built sections (repeated codes, overlapping or very short links) | `corridor_section_check` | `civil3d_query` |
| A corridor is out of date | `rebuild_corridors` | `civil3d_execute` |
| Corridor sections exactly at the sample lines | `add_sample_line_stations_to_corridor` | `civil3d_execute` |

## Reading the answers

- For one section use a baseline GUID and equal raw bounds in `road_context`. Follow page
  indices only inside that result. At boundaries keep both regions. For comparisons on the
  same drawing, preserve region GUIDs and target keys. An unchanged mapping can still reach
  changed geometry. Check `shared` for direct assembly uses beyond the page.

- When `corridorOutOfDate` is true the numbers are not a fresh build, and point elevations may
  already follow a changed profile (seen live). Judge from that mark, not from the elevations;
  rebuild only on the user's request, because a rebuild changes the drawing.
- A corridor has sections only at its built stations. A station between two of them is reported as
  not built, with the built stations before and after; do not interpolate without saying so.
- Offsets are measured from the baseline, negative to the left.
- Choose project point codes for the intended strip. `road_section` measures outward
  grade on both sides. A negative slope falls outwards. Give references per side
  with `tolerancePoints` only for intervals where those values apply. Use the worst
  raw key in a deviation to retrieve one detail row. Review regional and target
  changes before attributing a cause. Check configuration with `corridor_transition_audit`.
  Overlapping transitions can be intentional. Confirm priority in the drawing.
- In `corridor_target_audit` the limits affect detail pages only. Use `status`, the full counts
  and warnings. For a warning outside the page, pass its zero-based `mappingIndex` as
  `targetOffset` and `objectIndex` as `targetObjectOffset` under the same filters. An unassigned
  optional target can be intentional. Check the built section to see the effect.
- Point codes differ by drawing. Use `corridor_points_by_code` with `view: "summary"` and
  no filter to discover them, then `view: "table"` to get whole sections. Watch `truncated`,
  station coverage and code counts separately.
- For later inspection of the same observations, `road_section` and
  `corridor_points_by_code` accept `view: "archive"`. Check `archive.complete` and
  `nextStationOffset`. Filter the stored page using `civil3d_skills` action `result`
  with `archive.resultRef`. Remeasure after edits.

## Writes

Check `change_impact` from the proposed source handles before changing shared objects.
Its order covers known local links only. Review cycles, static profiles, references and
other stale inputs. Recheck each stage before rebuilding a consumer.

`rebuild_corridors` and `add_sample_line_stations_to_corridor` change the drawing. Follow the
server's guide (`civil3d_skills` `action: "guide"`, topic `writing`): run with `preview: true`
first where appropriate, allow time for large corridors and reconcile any timeout. After
adding sample crossings, pass the nonempty `stationPlan` to `corridor_section_check` on
the target corridor after rebuilding. Source group handles belong to the sample drawing.

## When no recipe fits

The recipe templates illustrate these Civil API details.

- Use exact built station values. For DREF corridors collect the regions'
  `AppliedAssemblies.Stations()`. Resolve listed requests with `Road.Stations` and
  `Locate`. Preserve raw keys. Display labels can repeat under station equations.
- Write `Autodesk.Civil.DatabaseServices.Subassembly` in full; the short name is ambiguous once a
  corridor drawing is open.
- `Profile.ElevationAt` and `Alignment.PointLocation` throw outside the object's station range;
  compare with `StartingStation` and `EndingStation` first.
