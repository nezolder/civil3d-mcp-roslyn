# Using a different Civil 3D language or template

The MCP accepts Civil 3D model data in the drawing's own vocabulary. A
workstation language does not identify a project's standards. Keep a small
record of the actual objects, names, units and conventions used for the
current task. A particular office dictionary is optional.

Start with `civil3d_skills` and `action: "status"`. Pin the active drawing
with `expectedDrawing` as in [USAGE.md](USAGE.md). The examples below show
the recipe arguments to `civil3d_query`. Replace sample data with values
from the selected drawing. For reads of a saved DWG or DWT, pass its
absolute path in the top-level `drawingFile` field. Check the target DWG
again before an edit. A template can diverge from drawings created from it.

## Discover styles on demand

```json
{"skill":"road_design_readiness","params":{"families":["alignment","alignmentLabelSet"],"limit":5}}
```

Read `groups[family].sample`. To continue, pass that family alone and its
`nextOffset` as `rowOffset`. Without a family filter or a project standard,
the recipe lists 17 families with three samples each. An inventory has
`overallReady: null`. Use a project's actual standard to test for presence.

```json
{"skill":"road_design_readiness","params":{"requiredStyles":[["alignment","Axe – voirie"],["profile","地盤"]],"limit":1}}
```

The check compares each family and exact name across every page. A confirmed
absence appears in `missing`. If a family could only be read in part, check
`errors` and `unresolved`. An exact match does not establish a style's
content, visibility, label placement or source mappings. Inspect a known
example and verify the result in a preview or a copy when appropriate.

| Drawing family | Recipe inputs that use it |
| --- | --- |
| `alignment`, `alignmentLabelSet` | `alignmentStyleName` and `alignmentLabelSetName` for `create_alignment_from_polyline` and `create_alignment_from_pis` |
| `profile`, `profileLabelSet` | `profileStyleName` and `profileLabelSetName` for surface and design profiles |
| `profileView`, `profileViewBandSet` | `profileViewStyleName` and `bandSetStyleName` for `create_surface_profile_view` |
| `sectionView`, `sectionViewBandSet` | `sectionViewStyleName` and `bandSetStyleName` for sheet planning and groups. Individual `create_section_views` calls use `styleName` and `bandSetStyleName` |
| `groupPlot` | `groupPlotStyleName` for a section view group |
| `section` | Style for a sampled surface, including a corridor surface |
| `codeSet` | Style for the sampled corridor itself. Inspect visible entries with `code_set_style_inventory` |

**Migration.** Polyline conversion now requires both alignment arguments.
Ground profile creation now requires both `profileStyleName` and
`profileViewStyleName` alongside the existing label set and band set.
The old Hungarian readiness check is available with `preset: "MT_2025"`
alone. It is an optional historical example. When a recipe uses a Civil
default or inherits a style, verify the resulting layer, visibility and
overrides as well as geometry.

When using `create_sample_lines` or `set_sample_line_group_sources`, the
source type determines which collection supplies the style. Keep the
style empty for pipe networks and grading. To inspect an existing group's
sources, run `set_sample_line_group_sources` without rows through
`civil3d_execute` with `preview: true`. Reading these sources requires a
group open for write. Check [the host constraints](USAGE.md#section-sources)
and Autodesk's [StyleId reference](https://help.autodesk.com/cloudhelp/2025/ENU/Civil3D-API/files/html/3523f8c3-245b-93b5-0f21-5d1d025fae93.htm).

## Preserve identities

- Copy strings as returned, including case, whitespace and Unicode accents.
  A visually identical name can use a different character sequence. Use
  drawing-scoped handles and GUIDs where available. A handle from a DWT
  does not identify an object in a DWG made from it.
- Single-object name lookups for station conversion, profile and terrain
  heights, volumes, earthwork and GIS axis export prefer an exact name.
  A case-insensitive alternative must be unique. Ambiguous results include
  candidate handles. Select a handle-aware recipe such as `road_samples`
  or use a scoped C# read for indistinguishable names.
- Before a TIN edit, reuse `surface` and `handle` returned by
  `delete_tin_surface_points` with `listOnly: true` as `surfaceName` and
  `surfaceHandle`. Keep the same drawing and review the actual vertices.
- For corridor points, links and shapes, use the [code discovery workflow](CORRIDOR_CODES.md).
  The inventory preserves literal labels. Set `exactCodes: true` on
  follow-up section, point and offset recipes when case or spaces matter.
  Check each side, layer, branch and subassembly. A style can include
  unused codes. A label can describe several physical elements.
- For subassembly parameters, inspect `KeyName`, value type and unit.
  `DisplayName` is localized. For targets, keep the logical name, mapping,
  region and target handles. A custom part can use different keys.
- Match material lists by identity in their sample line group. Verify the
  actual sources, units and order of subtraction. A material name alone
  cannot establish a cut/fill convention.

## Survey codes

```json
{"skill":"list_cogo_points","params":{"view":"codes","limit":20}}
```

```json
{"skill":"list_cogo_points","params":{"codes":["K|?"," K 30 "],"limit":3}}
```

`codes` uses complete raw descriptions, including literal punctuation.
A key can use a prefix and parameters. Check `fullDescription` and the
drawing's point group and style overrides. When creating points, request
`applyDescriptionKeys: true` to call Civil's key processor explicitly.
`descriptionKeyCalls` counts calls, so inspect the actual result separately.

`survey_row_station_candidates` and `create_breaklines_from_survey_strings`
also accept literal `codes`. Keep wildcard patterns for intentional pattern
matches. Select the appropriate attribute tags for blocks and check the
height source, decimal syntax and drawing units. A bare POINT has no
attribute code. For breaklines, `groupByCode: true` works with COGO points
alone. Grouping by code is exact by default. Use `exactCodes: false` only
when trimmed, case-insensitive groups are appropriate. Review duplicate XY,
height conflicts, missing values and the planned strings before a write.

## Stations, sections and output

- Keep raw station numbers and returned `stationKey` values for computation.
  `useCivilStationText: true` asks Civil for display text in generated sample
  line and section group view names. Check rounded duplicates and invalid
  characters. The explicit `{km}` and `{m}` parts in the rename recipe
  convert model distances to metric. Station equation limits of each recipe
  still apply. A style may format the visible label differently.
- Sheet calculations distinguish metres, international feet and US survey
  feet from plotted millimetres and inches. For a different paper scale, use
  a verified `paperMmPerUnit` for one layout. Verify `bandMmPerUnit` from a
  known plotted height and its raw value. A metre model defaults to 1000.
  A foot model with bands needs an explicit calibration for a positive fit.
- `plan_section_sheet_fit` reports different template windows in
  `skipped[].choices`. Recheck one named layout and its `checkViewportHandle`.
  Use the same template, layout and calibration for creation. The template
  handle selects geometry for the check only. Civil places the group by
  layout. An unknown fit, unresolved section, clipped viewport, custom title
  or large labels require inspection of the plotted result.
- `plot_view_image` with `listOptions: true` lists local devices, layouts
  and style tables without plotting. `modelSpace: true` identifies the model
  tab by type. Check raster driver, canonical `mediaName`, pixel units and
  `imageFormat`. Check each PDF layout with `plot_layouts_to_pdf` and
  `plot: false` first. PC3, CTB, STB, fonts and other resources must exist
  locally. Plotting can change the modified flag.
- GeoJSON fields preserve exact spelling. Review returned property mappings
  and `layerMergeExamples` in a preview. An axis export can collide with a
  previous filename after sanitization. Choose a different `outputPath` if
  identity cannot be verified. For raster world files use `checkOnly: true`
  instead of a rollback preview. The default decimal point can be changed to
  `worldDecimalSeparator: ","` for a whole batch. Confirm coordinates, units
  and extents. These recipes do not reproject.
- Civil data shortcut folders and XML use a specific storage structure.
  Supply the actual project path and check missing, stale or unresolved
  references. Other versions, external providers and custom layouts need
  separate validation.

## What to verify locally

The [generated smoke test](LIVE_SMOKE.md) checks a disposable road, using
installed stock components and the first available fixture styles. It does
not certify an office template. [Three runs on 174834f](validation/live-smoke-174834f-2026-12-12.md)
verified six names and the assigned alignment, profile and profile view
styles on a stock metric drawing. For an approved separate test, compare the
inventory with the actual drawing and a known section. Inspect one point,
link and shape on both sides, a sample of raw survey values, the drawing
units and a plotted page. Test edits on disposable copies. Verify the saved
drawing after reopening and retain the original installation.

Machine keys such as recipe names, family IDs and options remain stable.
Search vocabulary is primarily English and Hungarian. A client runs a
fitting recipe by name, and adapts a template or writes a focused C# script
only when no recipe fits.
