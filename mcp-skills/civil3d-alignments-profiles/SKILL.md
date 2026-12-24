---
name: civil3d-alignments-profiles
description: Create, read and convert Civil 3D alignments and profiles through this server - alignments from PI coordinates or a polyline, dynamic offset alignments, station and offset of points, the lines, arcs and spirals of an alignment, design profiles from PVIs and their editing, design against ground, ground profiles with a profile view, profile elevations at stations, superelevation, LandXML export.
---

# Alignments and profiles

Prefer the reviewed recipes below: run the fitting one by name with `skill` and `params`. Adapt the
nearest template or write C# only when no recipe fits.

## Finding the right objects

1. `civil3d_skills` with `action: "status"` names the drawing; pass its `databaseFilename` and
   `fingerprintGuid` as `expectedDrawing` in every later call.
2. `civil3d_query` with `skill: "list_alignments"` lists the alignments with their handles and
   station ranges; `list_profiles` lists the profiles of an alignment.
3. For style names, query `road_design_readiness`. Use the actual `alignment` and `alignmentLabelSet`
   families, or `profile`, `profileLabelSet`, `profileView` and `profileViewBandSet`.
4. For unfamiliar inputs, use `civil3d_skills` with `action: "get"` and `view: "card"`.

## Which recipe

| Question | Recipe | Tool |
| --- | --- | --- |
| Alignments, their length and station range | `list_alignments` | `civil3d_query` |
| Station and offset of a point, or the point at a station and offset | `station_offset` | `civil3d_query` |
| Station equations, station ranges or XY batches with a profile and terrain | `road_samples` | `civil3d_query` |
| The lines, arcs and spirals of one alignment, in order | `alignment_geometry_audit` | `civil3d_query` |
| Superelevation: critical stations, lane slopes, transitions, flat zones | `superelevation_audit` | `civil3d_query` |
| Alignment, profiles and surface as a LandXML file | `export_landxml` | `civil3d_query` |
| A new alignment from PI coordinates, with arcs or spiral-arc-spiral groups | `create_alignment_from_pis` | `civil3d_execute` |
| A new alignment from a 2D polyline | `create_alignment_from_polyline` | `civil3d_execute` |
| Edge lines at fixed offsets that follow the centerline | `create_offset_alignments` | `civil3d_execute` |
| An alignment rebuilt from planned lines, arcs and clothoids | `replace_alignment_with_fixed_primitives` | `civil3d_execute` |
| Profiles of an alignment, their station and elevation range | `list_profiles` | `civil3d_query` |
| Profile elevation at one station | `profile_elevation_at_station` | `civil3d_query` |
| Inspect or verify a design profile and actual heights | `profile_design_check` | `civil3d_query` |
| Fill and cut along a design profile, heights above or below the ground | `compare_profile_to_surface` | `civil3d_query` |
| A new design profile from PVIs | `create_design_profile_from_pvis` | `civil3d_execute` |
| Raise, move, add or remove PVIs, change vertical curves, or replace the whole layout | `edit_design_profile_pvis` | `civil3d_execute` |
| Ground profile from a TIN surface, with a profile view | `create_surface_profile_view` | `civil3d_execute` |

## Reading the answers

- Offsets are negative to the left of the alignment in its stationing direction.
- A station number can occur twice after a station equation. In `road_samples`, give
  `reportedStations` for numeric values after equations and `stations` for raw values.
  Inspect candidate keys before choosing a branch. Copy raw `stationKey` strings directly
  into inputs marked `accepts_station_key: true`. Profile Z stays on the axis even
  for points sampled at an offset. Surface Z follows XY. With `view: "archive"`,
  check `archive.complete` and use `archive.resultRef` with `civil3d_skills` action
  `result` to inspect the same observations by station, offset or missing source.
- A station outside an alignment or profile, or a point that cannot be projected onto the
  alignment, is an error, not a value: read the start and end station first and keep inside them.
- Styles and label sets are named by the user's drawing or template; pass the names as parameters
  and check that they exist before a write.

## Writes

Every recipe marked `civil3d_execute` changes the drawing. Follow the server's guide
(`civil3d_skills` `action: "guide"`, topic `writing`), and after a timeout find out what happened
before sending anything again.

- Keep objects dynamic: offset alignments follow their parent and a ground profile follows its
  surface, so they need no re-creation after an edit. Do not replace them with fixed copies.
- A profile curve set by its length keeps the length when a tangent moves, so its radius changes;
  set by K, it keeps the radius.
- Reuse the intended `pviData` and `curveMode` in `profile_design_check` with the returned
  profile and expected parent handles. At a curve, PVI height describes the tangent intersection.
  Check heights on the actual profile too. Read the saved file separately after saving.
- Changing an alignment or a profile leaves the corridors built on it out of date. Rebuild them
  only on the user's request (`rebuild_corridors`).
- To change an existing design profile use `edit_design_profile_pvis`; do not delete and create it
  again, which cuts its labels, views and corridors off. Civil 3D ignores a PVI added inside a
  vertical curve without a word; the recipe takes the curve out first and reads every PVI back.

## When no recipe fits

The recipe templates illustrate these Civil API details.

- `Alignment.PointLocation`, `Alignment.StationOffset` and `Profile.ElevationAt` throw outside the
  object's range; compare with `StartingStation` and `EndingStation` first.
- Near tight curves, projecting a point back to the alignment can jump to another station; check a
  result against the geometry instead of trusting one projection.
- Station equations are refused by several recipes; say so rather than ignoring them.
