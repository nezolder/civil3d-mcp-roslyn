# Reusable engineering recipes

The whole catalogue is listed in [RECIPES.md](RECIPES.md).

Use these recipes by name or adapt the C# for the task. Retrieve their parameter cards with
`civil3d_skills`, then use `civil3d_query` for reads or `civil3d_execute` for approved writes.
Keep the server and plugin together for the `roadMath`, `corridorCodes` and `rejectWrite` features.

The [catalogue contract](SKILL_CATALOG.md) explains task aliases, workflow tags, and the short version/validation fields returned before loading code. A version or keyword match does not expand the scoped evidence below.

| Work problem | Recipe | Inputs and scope |
| --- | --- | --- |
| Find road branches at XY | `road_locator` | XY and radius in drawing units. Inspect the raw station, [signed offset](https://help.autodesk.com/view/CIV3D/2025/ENU/?guid=GUID-37A42663-DAA2-4E1F-AA76-5F2302D85130), baseline and neighbours at each possible match. `nearBuiltKey` flags one built key within 1e-8 drawing units when the projected station differs slightly. Check the region before reuse. Use an alignment handle to check a single axis independently of corridor limits. |
| Sample one axis, profile and several TINs | `road_samples` | List XY points, raw or reported stations, or a closed interval with a step. Axis profile Z is independent of offset. Check ambiguous station numbers and source warnings. See [Station Control](https://help.autodesk.com/view/CIV3D/2025/ENU/?guid=GUID-C3527BE0-3B6A-419A-A638-8BA618DB5B77). |
| Estimate which objects an edit could affect | `change_impact` | Start at drawing-local handles. Inspect direct links, reachable corridors, manual checks and cycles. Use the suggested local order only within the scanned scope. Re-read state after each rebuild. |
| Map a station range and check other assembly uses | `road_context` | One corridor handle, optional baseline GUID and closed raw range. Return source and output handles, build state, reference flags and assignment keys. Use the same region GUIDs and keys after an edit. |
| Find [project codes](CORRIDOR_CODES.md) | `code_set_style_inventory`, `corridor_code_inventory` | Check visible style entries, layout, surface inputs and built geometry separately. Preserve exact labels in each kind with `exactCodes: true` in the measurement recipes. |
| Compare built crossfall and width | `road_section` | Two project point codes or a single unambiguous two-vertex link code, optional side-specific reference slopes and a tolerance in percentage points. Default output groups deviations and reports coverage. The detailed view adds section and profile evidence. |
| Inspect transition configuration | `corridor_transition_audit` | Read a baseline's raw intervals, side, logical parameter, native values and nearest built controls. Candidate overlaps can be intentional. Verify priority in the [Civil 3D 2025 Corridor Transition Panorama](https://help.autodesk.com/view/CIV3D/2025/ENU/?guid=GUID-9F5EE4D5-10B2-4C0E-8A4C-DC1FB0A87BFD). |
| Create a design profile from approved breakpoints | `create_design_profile_from_pvis` | One local alignment, explicit PVI stations/elevations/symmetric curve lengths, named existing styles. Creates a new profile. |
| Edit an existing design profile | `edit_design_profile_pvis` | Raise, move, add or remove PVIs and set curves by length or K in one call, or give the complete new list. The profile object stays, so labels, views and corridors stay connected. Rebuild the corridors it returns. |
| Verify the active or saved design | `profile_design_check` | Pass the same PVI tuples and length or K mode. Compare curve extents and actual heights at the tangent intersections, curve ends, extrema and extra raw stations. Examine both deviations and missing evidence. |
| Compare a design profile with the ground | `compare_profile_to_surface` | A TIN surface, also at offsets, or a ground profile of the same alignment. Reports fill and cut stretches, where they change, the largest differences and stretches without ground. `designShift` compares a formation level. |
| Verify sample crossings after a rebuild | `add_sample_line_stations_to_corridor` → `corridor_section_check` | Match the target drawing and corridor, then pass the nonempty `stationPlan` and the same snap tolerance to the check. Source handles belong to the sample drawing. Supply `overlapLinkCodes` to check overlaps and `requiredShapeCodes` for expected layers. Review projection failures and unmatched GUIDs. |
| Inspect applied geometry | `corridor_points_by_code`, `corridor_applied_section` | Start with `view: "summary"` for point-code coverage, then `"table"` for geometry or a single applied section for link and shape details. Check raw keys, the full set of region GUIDs and the applied assembly handle. |
| Place individual cross-section views (for group editing and sheets prefer `create_section_view_group`) | `create_section_views` | One existing sampled group, station window, named view/band styles, origin and grid gaps. Creates at most 50 views; existing views refuse the selected batch. |
| Find material lists | `material_list_inventory` | Supply a sample-line group handle from `section_inventory`. Select a list by GUID. |
| Read Civil's material quantities | `material_quantity_report` | Group, existing list GUID and raw station window. Reads the existing native report, including both cumulative and incremental results. |
| Compare elevations at specified XY locations | `compare_surface_elevations` | Two TIN handles, at most 2000 explicit points and a tolerance. Reports signed B−A statistics, coverage and missing/error counts. |
| Inspect data-reference state | `data_reference_audit` | One category or all seven declared categories. Reports reference problems and unknown/unscanned counts separately from capped detail rows. |
| Inspect corridor target assignments | `corridor_target_audit` | One corridor handle with optional baseline and region GUIDs or names. Inspect ordered targets and the [selection rule](https://help.autodesk.com/view/CIV3D/2025/ENU/?guid=GUID-1D60B4B8-622F-4889-98A4-4B5EE82B1658) where applicable. |
| Create a corridor | `create_corridor` | Any number of baselines and regions with existing assemblies, spacing and surfaces, built in one call. It prescribes no way of modelling and lists the target slots that are still empty. |
| Assign or clear corridor targets | `set_corridor_region_targets` | One target slot of chosen regions. Preview first, then send the write with `expectedMappings`. Every other mapping has to read back unchanged. |
| Change the assembly frequency | `set_corridor_region_frequency` | Spacing, curve rule and sections at geometry points of chosen regions. Settings that are not given stay. |
| Check offset coverage at built stations | `corridor_offset_check` | Use a region GUID and its local Offset slot. Compare signed crossings with the attachment point and a coded edge. A crossing is only a candidate. |
| Check built heights against an elevation target | `corridor_elevation_check` | A region GUID, its local Elevation slot and the code of the driven edge. Finds sections that still hold an old target height. |

## Routine use

1. Identify the drawing and the necessary objects. Run a fitting recipe by name, using its card for the inputs. Write a focused C# query only for a project-specific question that no recipe covers.
2. Supply project-approved values. The recipes do not invent design criteria, a vertical datum, material mapping, style names or allowable tolerances.
3. Read and write in the order of the [usage guide](USAGE.md) (`civil3d_skills` with `action: "guide"`): status, target drawing, one write call with its safety inputs, receipt, independent readback, and its rules for errors and timeouts. The recipes add nothing to that order and change nothing in it.
4. In the readback, check the returned objects and the requested engineering values. For views, inspect bands, clipping and readability visually before delivery.

Detail caps do not mean a full list was checked. Surface statistics include every supplied valid point, even when details are capped. Reference-state scans and corridor target-object scans explicitly report incomplete coverage. A material row represents the interval ending at its station; summing selected rows does not prove an exactly clipped volume at arbitrary range boundaries.

## Quantities between two sample lines

The [Civil 3D 2025 quantity exercise](https://help.autodesk.com/view/CIV3D/2025/ENU/?guid=GUID-80C7C059-EE1C-48AD-B5C0-4A11C7B8E24A)
describes the accumulation of increments between successive sections. Consider a constant area of
10 m² and a 10 m sample interval. The five rows ending at 560, 570, 580, 590 and 600
include 100 m³ from 550–560. In a metric drawing the ending-station sum is 500 m³ and
`window.totals.fill` for 560–600 is 400 m³.

Try `view: "summary"` first. Use the requested window only if both boundaries match raw
stations exactly and `window.totals` is present. Empty selections, missing samples and unmatched
boundaries cannot supply a window. An incomplete ending-station subtotal is diagnostic only.
Check units, factors, source freshness and material mapping in Civil. `view: "archive"`
stores all selected numeric records, with predecessor and ending station keys, for reconciliation.

## Inspect a measurement without resampling

Use `view: "archive"` when you expect follow-up questions about the same
observations. `road_samples` stores the whole request. `road_section` stores
each requested side in the station page, including unavailable observations.
`corridor_points_by_code` stores a station record followed by each matching
point and shape within the page budgets. Check for additional station pages.

Check `archive.complete` separately from coverage. A complete file can describe
failed measurements. For the right side of a `road_section` comparison, request
these columns from `civil3d_skills` with the returned `archive.resultRef`.

```json
{
  "action": "result",
  "resultRef": "<the archived reference>",
  "slice": {
    "where": { "side": "right", "status": "outside" },
    "select": ["stationKey", "subassembly", "width", "slopePercent", "deltaPoints"]
  }
}
```

The [results guide](USAGE.md#reading-a-snapshot-without-another-drawing-call)
explains page offsets, expiry and provenance. After an edit, measure again.

## Check an offset target

Start with `road_context`. Use the baseline and region GUIDs in
`corridor_target_audit`. For an Offset slot, pass its `regionGuid`,
`regionSlot` and `parameterLogicalName` as `expectedLogicalName` to
`corridor_offset_check`. Choose an actual edge code from
`corridor_applied_section`. Read the result before proposing a correction.

For example, consider a right-hand lane attached at offset +3. A target
crossing at +1 is to the left of that attachment, even though both points
are right of the alignment. Review `oppositeOnly`, the subassembly Side,
the same-side flag where available, and the order of assigned objects.
Autodesk documents a possible fallback to the first target. An empty
optional slot, two crossings or a disagreement with a chosen edge are
reasons to inspect the design. None establishes a modelling error by itself.
Check the applied assembly, transitions and rebuild state as well.

## Compare a varying crossfall with an independent design

Pass `slopeSpans` to `road_section` with the two project point codes. For example, these
parameters describe a right-hand lane flattening over ten units, holding its grade for twenty
and returning to its usual slope. The flat interval needs its own row.

```json
{
  "leftTargetPercent": -2.5,
  "rightTargetPercent": -2.5,
  "slopeSpans": [
    ["right", 560, 570, -2.5, -0.8, "Linear"],
    ["right", 570, 590, -0.8, -0.8, "Linear"],
    ["right", 590, 600, -0.8, -2.5, "Linear"]
  ],
  "tolerancePoints": 0.2
}
```

Spans override the side constant on closed raw intervals. Each row gives the side, start,
end, initial and final percentages and curve type. A positive slope rises away from the axis.
Outside the intervals an omitted constant leaves the measured value unclassified.
Inspect `statistics[].schedule.coverage` and `withoutTarget` alongside geometry coverage.
The [offline road workflow](../tests/road/README.md) compares these two design briefs on one road.

The curve names follow the 2025 API and the calculations follow Autodesk's
[corridor transition formulas](https://help.autodesk.com/view/CIV3D/2025/ENU/?guid=GUID-5322CBCB-4CE8-4087-8F58-406A68B90EAC).
Use an independent source for the intended slope. An observed native transition can control
a different parameter, use a different sign or unit, or be superseded by another transition.
The recipe interpolates only the supplied reference. It observes built geometry directly.

## Verify a lane change with neighbouring controls

Select one baseline and a verified point pair or unique link. Preserve the
measurement method and `exactCodes` setting. Include the affected
stations, both sides and controls before and after the change. Capture a
`road_section` archive before the edit and another after rebuilding. Use the
same inputs. For example, on a metric drawing where the project accepts a
millimetre and 0.01 percentage points of measurement difference, call
`civil3d_skills` with the following arguments.

```json
{
  "action": "result",
  "resultRef": "<later archive.resultRef>",
  "slice": {
    "compareTo": "<earlier archive.resultRef>",
    "distanceTolerance": 0.001,
    "slopeTolerancePoints": 0.01,
    "select": ["stationKey", "side", "changed", "reason", "beforeStatus", "status", "delta.slopePoints", "delta.outerElevation", "delta.outerShift"]
  }
}
```

Both tolerances default to zero. Differences use full precision. Signed deltas
are later minus earlier. The distance tolerance covers both offsets, both
elevations, the width and each endpoint's XY displacement. `delta.innerShift`
and `delta.outerShift` are plan distances. The corresponding `innerX`, `innerY`,
`outerX` and `outerY` deltas show the direction. The slope tolerance covers outward grade. These thresholds describe
the difference between observations. The separate `road_section` targets and
`tolerancePoints` decide whether either observation meets the supplied design.

The plugin checks both files, their source paths and fingerprints, and the
sampling definition. It matches requested raw stations and sides, verifies
the built key and requires the same unambiguous region, assembly, subassembly
and measurement method. Unavailable, stale, rebuild-excluded and unpaired
observations have `changed: null`. In Civil 3D 2025
[NeedsProcessing](https://help.autodesk.com/cloudhelp/2025/ENU/Civil3D-API/files/html/bd8fb159-c2ae-f5f8-c0bb-64c08611ec27.htm)
selects participation on both the baseline and its region. Inspect `corridor.outOfDate`
and the individual `rebuildEnabled` flags separately. Capture both measurements
again after upgrading from the earlier v2 section archives. A partial station page cannot give complete coverage for
the whole range. Offsets refer to the joined rows. The default detail filter
includes unknowns, changes, target crossings and persistent deviations. To see
unchanged controls pass `where: {"changed":false}` instead.

Read both source stamps and `snapshot.comparison`. The latter reports
`reviewed`, `changed`, `unknown`, `reasons`, `nowWithin`, `nowOutside` and
`stillOutside` across the compared pages. `movedInPlan` counts reviewed sides
where either endpoint moved beyond tolerance. `maxPlanShift` includes shifts
within tolerance. An invalid or missing corridor reference source leaves the
affected comparisons unresolved. Check whether each change was
intended. Check assignment keys with `road_context` and relations with
`change_impact`. A change in the observed XY does not establish the correct
design location, target selection, unsampled geometry or successful save.
Use two distinct read archives in one session, up to 4000 rows and 32 MiB
each. A copied drawing at a different path requires independent review.

## Evidence as of 2026-10-01

- **Proven offline:** all six recipes compile against Civil 3D 2025 metadata. Host-free validation and mathematical cases exercise refused inputs, bounds and surface statistics. MCP list/search/get checks verify parameter metadata and write classification.
- **Proven in an isolated Civil 3D 2025 synthetic fixture:** three-PVI profile authoring/save/reopen; three styled section views with complete saved-state readback and no grid overlaps; TIN comparison with a known +1 difference and out-of-surface coverage; a native three-section material list with an independently expected fill total. The four read recipes retained `DBMOD=0` in their targeted probes.
- **Proven only on local/empty objects:** reference-audit category/cap/completeness reporting and an empty corridor with one baseline.
- **Unverified:** actual data-bearing DREF states, populated corridor target warnings, broader design-profile combinations, populated section-view bands, section-view saved-file reopen/print quality, model freshness and road-standard compliance. These boundaries are also recorded beside each recipe.

Creation can leave a subsequent native dirty flag after the initial save in the tested Civil configuration. The test reconciled actual objects, used a geometry-neutral host-managed save and independently confirmed `DBMOD=0`; it did not repeat successful creation or change the runtime's save contract.

## Upstream ideas and licenses

The recipes were independently written using Civil 3D 2025 API members. They adopt bounded workflow ideas, not upstream code bodies or fixed-tool frameworks.

| Source reviewed | License | Idea used |
| --- | --- | --- |
| [Mmpasta00/civil3d-mcp, 618fe787](https://github.com/Mmpasta00/civil3d-mcp/tree/618fe787ca414f551e359eac02cc9fe6c6af61ad) | MIT | PVI/profile and section-view recipes |
| [Jjo37/new-acad, 2085394b](https://github.com/Jjo37/new-acad/tree/2085394be8dc15a885d97bc8572efc5745441290) | MIT | Section workflows and target/reference audits |
| [Joshua8-AI/Civil3D-mcp, 8d1d1924](https://github.com/Joshua8-AI/Civil3D-mcp/tree/8d1d19249b4245957330acd8af1af90d27b9c0a9) | MIT | Read-only data-reference and corridor investigation |
| [7pka111223-jpg/C3D, 6b821fe6](https://github.com/7pka111223-jpg/C3D/tree/6b821fe627728c45547f37fc9eb2503c6b5bb255) | Apache-2.0 | Existing native QTO reporting |
| [xuantinhnbs-rgb/civil3d-mcp, ca2f6a33](https://github.com/xuantinhnbs-rgb/civil3d-mcp/tree/ca2f6a336e80e2745a217c77eed8f768378e751b) | MIT | Sampled surface comparison with coverage/error reporting |
| [JhulVF/Civil3d-mcp-tcce, 84ded7f](https://github.com/JhulVF/civil3d-mcp-tcce/tree/84ded7f) | MIT | Volume surfaces with cut/fill factors and per-boundary volumes (`create_tin_volume_surface`, `bounded_volumes`); alignment layout from PIs and offset alignments (`create_alignment_from_pis`, `create_offset_alignments`) |

Future copying of source code needs a separate license/notice review. No source from repositories without a clear license is included. PKT manipulation and automatic target/DREF repair remain outside this phase.
