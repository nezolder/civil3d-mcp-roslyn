---
name: civil3d-alignments-profiles
description: Create, read and convert Civil 3D alignments and profiles through this server - alignments from PI coordinates or a polyline, dynamic offset alignments, station and offset of points, the lines, arcs and spirals of an alignment, design profiles from PVIs, ground profiles with a profile view, profile elevations at stations. Use it before writing own C# for alignment or profile work.
---

# Alignments and profiles

The server has reviewed recipes for the usual alignment and profile work. Run them by name instead
of writing C#: they already handle the Civil 3D API traps listed at the end.

## Order of work

1. `civil3d_skills` with `action: "status"` names the drawing; pass its `databaseFilename` and
   `fingerprintGuid` as `expectedDrawing` in every later call.
2. `civil3d_query` with `skill: "list_alignments"` lists the alignments with their handles and
   station ranges; `list_profiles` lists the profiles of an alignment.
3. Pick the recipe from the table, read its parameters with `civil3d_skills` `action: "get"`,
   `view: "card"`, then run it with `skill` and `params`.

## Which recipe

| Question | Recipe | Tool |
| --- | --- | --- |
| Alignments, their length and station range | `list_alignments` | `civil3d_query` |
| Station and offset of a point, or the point at a station and offset | `station_offset` | `civil3d_query` |
| The lines, arcs and spirals of one alignment, in order | `alignment_geometry_audit` | `civil3d_query` |
| A new alignment from PI coordinates, with arcs or spiral-arc-spiral groups | `create_alignment_from_pis` | `civil3d_execute` |
| A new alignment from a 2D polyline | `create_alignment_from_polyline` | `civil3d_execute` |
| Edge lines at fixed offsets that follow the centerline | `create_offset_alignments` | `civil3d_execute` |
| An alignment rebuilt from planned lines, arcs and clothoids | `replace_alignment_with_fixed_primitives` | `civil3d_execute` |
| Profiles of an alignment, their station and elevation range | `list_profiles` | `civil3d_query` |
| Profile elevation at one station | `profile_elevation_at_station` | `civil3d_query` |
| A new design profile from PVIs | `create_design_profile_from_pvis` | `civil3d_execute` |
| Ground profile from a TIN surface, with a profile view | `create_surface_profile_view` | `civil3d_execute` |

## Reading the answers

- Offsets are negative to the left of the alignment in its stationing direction.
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
- Changing an alignment or a profile leaves the corridors built on it out of date. Rebuild them
  only on the user's request (`rebuild_corridors`).
- There is no recipe yet for editing the PVIs of an existing profile; adapting one means a write
  with a preview and a readback of every PVI.

## When no recipe fits

Search the catalogue (`civil3d_skills` `action: "search"`) before writing C#. If own C# is needed,
fetch the nearest recipe with `action: "get"` and adapt it. The traps they already handle:

- `Alignment.PointLocation`, `Alignment.StationOffset` and `Profile.ElevationAt` throw outside the
  object's range; compare with `StartingStation` and `EndingStation` first.
- Near tight curves, projecting a point back to the alignment can jump to another station; check a
  result against the geometry instead of trusting one projection.
- Station equations are refused by several recipes; say so rather than ignoring them.
