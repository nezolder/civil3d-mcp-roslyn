---
name: civil3d-cross-sections
description: Make and check Civil 3D cross sections through this server - sample lines (also on cross rows a surveyor measured), the surfaces and corridors a sample line group samples, section view groups sized to sheets, view elevations, names after stations, quantities of a material list. Use it before writing own C# for sample lines or section views.
---

# Cross sections: sample lines, sources and section views

The server has reviewed recipes for the usual cross-section work. Run them by name instead of
writing C#: they already handle the Civil 3D API traps listed at the end.

## Order of work

1. `civil3d_skills` with `action: "status"` names the drawing; pass its `databaseFilename` and
   `fingerprintGuid` as `expectedDrawing` in every later call.
2. `civil3d_query` with `skill: "section_inventory"` lists the sample line groups with their
   alignment, lines, sections and views; `list_alignments` gives the alignment handles.
3. Pick the recipe from the table, read its parameters with `civil3d_skills` `action: "get"`,
   `view: "card"`, then run it with `skill` and `params`.

## Which recipe

| Question | Recipe | Tool |
| --- | --- | --- |
| Sample line groups, their lines and how many sections and views they have | `section_inventory` | `civil3d_query` |
| Stations of the cross rows a surveyor measured (points, survey blocks, also in xrefs, COGO points), with heights and slopes | `survey_row_station_candidates` | `civil3d_query` |
| Sample lines at listed stations, at an interval or at geometry points | `create_sample_lines` | `civil3d_execute` |
| Which surfaces and corridors a group samples; switch one on or off | `set_sample_line_group_sources` | `civil3d_execute` (listing too, with `preview: true`) |
| Which sheet layout, view width and view height fit the sections | `plan_section_sheet_fit` | `civil3d_query` |
| Section views on sheets or in a grid | `create_section_view_group` | `civil3d_execute` |
| A few separate views that are not edited together | `create_section_views` | `civil3d_execute` |
| Move the elevation window (datum) of the views | `shift_section_view_elevations` | `civil3d_execute` |
| Names after the actual stations | `rename_sample_lines_by_station` | `civil3d_execute` |
| Cut and fill of an existing material list | `material_quantity_report` | `civil3d_query` |
| Corridor sections exactly at the sample lines | `add_sample_line_stations_to_corridor` | `civil3d_execute` |

## Section sheets, step by step

1. Stations: `survey_row_station_candidates` for hand-measured cross rows (it only proposes; look
   at the rows marked `needsReview` in plan), or an interval.
2. `create_sample_lines` with the ground surface as a sampled source, chosen by handle.
3. `plan_section_sheet_fit` gives `createParams` and `widthParams` for the chosen template layout.
   The drawing's annotation scale must equal the layout's scale first; ask the user to set it.
4. `create_section_view_group` with the planned `elevationHeight`: Civil 3D places the views on
   sheets from their size at creation, and a later height change does not move them to new sheets.
5. `shift_section_view_elevations` in `belowLowest` mode with the same height sets each datum.
6. Check a plot (`plot_layouts_to_pdf` or `plot_view_image`): `sheetFit` is a geometric check only.

## Reading the answers

- A sample line's station is the truth, not its name; names are labels.
- Offsets are measured from the alignment, negative to the left in its stationing direction.
- `material_quantity_report` gives Civil 3D's own values in cubic drawing units; its first
  incremental row can hold volume from before the start station.
- Template paths, layouts, styles, survey layers, block names and codes are the user's own
  conventions: take them from the user's instructions and pass them as parameters.

## Writes

Every recipe marked `civil3d_execute` changes the drawing. Follow the server's guide
(`civil3d_skills` `action: "guide"`, topic `writing`): preview or list first where the recipe
offers it, and after a timeout find out what happened before sending anything again. Switching a
source on makes Civil 3D compute sections at every sample line of the group: give a
`timeoutSeconds` that fits.

## When no recipe fits

Search the catalogue (`civil3d_skills` `action: "search"`) before writing C#. If own C# is needed,
fetch the nearest recipe with `action: "get"` and adapt it. The traps they already handle:

- Create views as one section view group. Batch-editing individually created views has crashed
  Civil 3D 2025, and so has erasing a group's views one by one: remove an old group as a whole.
- `SectionViewGroups.Add` can leave out the sample line exactly at the start station it is given.
- `SampleLineGroup.GetSectionSources()` works only on a group opened for write, so a query refuses
  it.
- Views made through the API do not show the code set labels that land in the bottom bands, and
  objects cannot be projected into views through the API; when the sheets need either, say so and
  leave that step to the Civil 3D command.
- A newly sampled source does not show in existing views until it is switched on in the section
  view group's display.
- Right after `TransformBy` a new view's extents can be stale; move views with `Graph.Location`.
