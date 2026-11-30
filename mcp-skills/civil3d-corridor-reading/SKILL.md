---
name: civil3d-corridor-reading
description: Read, check or rebuild a Civil 3D corridor through this server - offsets and elevations of coded corridor points along stations, one built section in full, regions, targets, assemblies, section faults, out-of-date corridors. Use it before writing own C# for any corridor question.
---

# Reading and rebuilding corridors

The server has reviewed recipes for the usual corridor questions. Run them by name instead of
writing C#: they already handle the Civil 3D API traps listed at the end.

## Order of work

1. `civil3d_skills` with `action: "status"` names the drawing; pass its `databaseFilename` and
   `fingerprintGuid` as `expectedDrawing` in every later call.
2. `civil3d_query` with `skill: "corridor_summary"` lists the corridors with their handles,
   baselines, regions and whether each is out of date. Every other recipe takes a handle from here.
3. Pick the recipe from the table, read its parameters with `civil3d_skills` `action: "get"`,
   `view: "card"`, then run it with `skill` and `params`.

## Which recipe

| Question | Recipe | Tool |
| --- | --- | --- |
| Offset and elevation of points with given codes at many stations (edges, crown, daylight, ditch) | `corridor_points_by_code` | `civil3d_query` |
| Everything at one station: subassemblies, links with slope, shapes | `corridor_applied_section` | `civil3d_query` |
| Regions, their station ranges, frequency, gaps and overlaps | `corridor_region_inventory` | `civil3d_query` |
| Which targets a region uses and whether they are set | `corridor_target_audit` | `civil3d_query` |
| Assemblies, subassemblies and their input parameters | `assembly_inventory` | `civil3d_query` |
| Faults in the built sections (repeated codes, overlapping or very short links) | `corridor_section_check` | `civil3d_query` |
| A corridor is out of date | `rebuild_corridors` | `civil3d_execute` |
| Corridor sections exactly at the sample lines | `add_sample_line_stations_to_corridor` | `civil3d_execute` |

## Reading the answers

- When `corridorOutOfDate` is true the numbers are not a fresh build, and point elevations may
  already follow a changed profile (seen live). Judge from that mark, not from the elevations;
  rebuild only on the user's request, because a rebuild changes the drawing.
- A corridor has sections only at its built stations. A station between two of them is reported as
  not built, with the built stations before and after; do not interpolate without saying so.
- Offsets are measured from the baseline, negative to the left.
- Point codes differ by drawing. Run `corridor_points_by_code` once on a short range with no code
  filter and take the codes from `pointCodesFound`.

## Writes

`rebuild_corridors` and `add_sample_line_stations_to_corridor` change the drawing. Follow the
server's guide (`civil3d_skills` `action: "guide"`, topic `writing`): run with `preview: true`
first, give a `timeoutSeconds` that fits a large corridor, and after a timeout find out what
happened before sending anything again.

## When no recipe fits

Search the catalogue (`civil3d_skills` `action: "search"`) before writing C#. If own C# is needed,
fetch the nearest recipe with `action: "get"` and adapt it. The traps it already handles:

- `Baseline.GetAppliedAssemblyAtStation` needs an exact built station from
  `Baseline.SortedStations()`; any other value throws.
- Write `Autodesk.Civil.DatabaseServices.Subassembly` in full; the short name is ambiguous once a
  corridor drawing is open.
- `Profile.ElevationAt` and `Alignment.PointLocation` throw outside the object's station range;
  compare with `StartingStation` and `EndingStation` first.
