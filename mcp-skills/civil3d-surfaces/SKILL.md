---
name: civil3d-surfaces
description: Build, check and measure Civil 3D TIN surfaces through this server - the surfaces and how each was built, elevations at points, two surfaces compared, as-built points against a design surface, breaklines from surveyed strings, wrong points removed, volume surfaces and cut and fill inside boundaries.
---

# Surfaces and volumes

Prefer the reviewed recipes below: run the fitting one by name with `skill` and `params`. Adapt the
nearest template or write C# only when no recipe fits.

## Finding the right objects

1. `civil3d_skills` with `action: "status"` names the drawing; pass its `databaseFilename` and
   `fingerprintGuid` as `expectedDrawing` in every later call.
2. `civil3d_query` with `skill: "list_surfaces"` lists the surfaces with their type and
   elevation range; `surface_definition_summary` tells how a TIN was built and whether it is out of
   date.
3. For unfamiliar inputs, use `civil3d_skills` with `action: "get"` and `view: "card"`.

## Which recipe

| Question | Recipe | Tool |
| --- | --- | --- |
| Surfaces of the drawing, type, elevation range | `list_surfaces` | `civil3d_query` |
| What a TIN is built from (points, breaklines, boundaries, edits), out of date or not | `surface_definition_summary` | `civil3d_query` |
| Elevation at one point | `surface_elevation` | `civil3d_query` |
| Two surfaces compared at many points, with statistics | `compare_surface_elevations` | `civil3d_query` |
| As-built survey points against a design surface, with tolerances | `as_built_check` | `civil3d_query` |
| A new TIN from 3D points | `create_tin_surface` | `civil3d_execute` |
| Breaklines from surveyed strings (kerb, pavement edge, ditch) | `create_breaklines_from_survey_strings` | `civil3d_execute` |
| Wrong points out of a TIN | `delete_tin_surface_points` | `civil3d_execute` |
| A volume surface between two surfaces | `create_tin_volume_surface` | `civil3d_execute` |
| Cut and fill of a volume surface | `surface_volume` | `civil3d_query` |
| Cut and fill inside closed polylines, one per structure or area | `bounded_volumes` | `civil3d_query` |
| Overview of ground, alignments and profiles | `earthwork_report` | `civil3d_query` |
| Ground profile along an alignment with a profile view | `create_surface_profile_view` | `civil3d_execute` |

## Reading the answers

- Volumes are in drawing units cubed. A volume surface subtracts its base from its comparison
  surface: where the comparison is lower it is cut. Choose the order on purpose (for example
  existing ground as base, the design surface as comparison).
- Adjusted values apply the volume surface's cut and fill factors, unadjusted values do not. The
  native Bounded Volumes rows have their own factors (1.0 by default).
- Use `fillMinusCut` for raw balance and `adjustedFillMinusCut` after factors. Positive means
  excess fill. Keep the two source handles in order. Other displays can reverse the net sign.
- `bounded_volumes` adds the rows as they are: overlapping boundaries count twice, and a boundary
  reaching beyond the surface adds nothing there while its `boundaryArea` is still the whole
  polygon. Totals cover only measured rows, and are null when every boundary failed.
- When a volume surface reports `isOutOfDate`, its volumes are from before the last change of its
  source surfaces; rebuild it before reading again.
- `compare_surface_elevations` reports `B - A`; a point outside either surface is counted apart,
  never as zero.
- For COGO surveys, `list_cogo_points` with `view: "codes", limit: 20` counts raw descriptions.
  Reuse complete values in `codes`. A shared key prefix or symbol can have several meanings.
- Which survey codes form a terrain break, and which points are wrong, is the user's engineering
  decision; survey layers, codes and block names come from the user's own instructions.

## Writes

Every recipe marked `civil3d_execute` changes the drawing. Follow the server's guide
(`civil3d_skills` `action: "guide"`, topic `writing`). Run `create_breaklines_from_survey_strings`
with `preview: true` and `delete_tin_surface_points` with `listOnly: true` first. Reuse
the returned `surface` and `handle` as `surfaceName` and `surfaceHandle` in the same drawing.
New breaklines
go into the surface as one separate breakline group and a deletion is one definition operation,
so either can be removed later in one step. A surface that is a data shortcut reference is refused: a change
belongs in its source drawing, and only on the user's request.

For a volume, check the TINs in base and comparison order, current build state,
and one known cut and fill location. If `saved` is false after a committed edit,
keep the drawing open. Compare memory with the saved state and arrange a separate
save. Repeating the edit can duplicate a boundary.

## When no recipe fits

The recipe templates illustrate these Civil API details.

- Do not create a temporary volume surface in a query: rolled back, it still left the drawing
  marked modified in Civil 3D 2025.
- `FindElevationAtXY` throws outside the surface; catch it per point and count those points.
- Civil 3D refuses a mid-ordinate distance of 0 when breaklines are added.
- Vertex objects read before a deletion are stale afterwards; look them up again.
