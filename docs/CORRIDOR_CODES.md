# Find the codes used by a corridor

Choose a label by its **kind, source and geometry**. One string can name a point,
a link and a shape. One physical shape can have several labels. A template,
country kit or subassembly can use any naming convention. Neither the Civil
language nor a familiar word establishes the intended layer.

Use `civil3d_query` for the reads below. Identify the drawing first and include
its `expectedDrawing` as described in [USAGE.md](USAGE.md). All handles, names
and keys here belong to a synthetic example. Replace them with values from the
current drawing. The named recipes are optional. A focused C# query can use the
same Civil collections.

## Start with the available evidence

| Available object | Recipe and parameters | What the answer establishes |
| --- | --- | --- |
| Drawing created from a template | `code_set_style_inventory` with `{}`, then `{"styleHandle":"71"}` | Style names, visible entries, descriptions and display rules. |
| Assembly | `corridor_code_inventory` with `{"assemblyHandle":"25"}` | Current layout items by subassembly in main and offset groups. Conditional layout can be empty or differ from the build. |
| Corridor | `corridor_code_inventory` with `{"corridorHandle":"10"}` | Separate Civil point, link and shape lists plus surface inputs. A surface can reference a code absent from the returned corridor list. |
| Built section or interval | `corridor_code_inventory` with `view: "built"` and a corridor, baseline and station selection | Physical items, co-occurring codes, region candidates, assembly, part, side, offsets and connectivity over that sample. |

`code_set_style_inventory` opens the style for read and leaves its subentity
selector alone. `visibleOnly` means Civil can expose a subset. `visibleKinds`
describes the collection before filtering. A null code on a default or no-code
rule describes display behaviour. A missing row leaves use unknown. A named
style entry can also be unused.

For a surface, choose the intended output by name and handle in the drawing.
`surfaceIndices` identifies direct point and link inputs. The separate
`featureLineSurfaceIndices` on point rows identifies feature line inputs.
Check `isBuild` and the corridor state. Membership in an input list does
not certify a surface elevation or establish a material requirement.

## Example with different codes on the two sides

The synthetic design surface uses link codes `左/0` and `R`. The label `Top`
belongs to a lower link. The upper layer falls outward at 2% and the lower
one rises at 0.5%. On the right, `R` is also the inner point code and one of
the shape's labels. The outer point is `r`. The left side uses a different
alphabet. No language map is needed.

After selecting the corridor and baseline in `road_context`, check the
corridor catalogue and then its built interval.

```json
{"skill":"corridor_code_inventory","params":{"corridorHandle":"10"}}
```

```json
{
  "skill": "corridor_code_inventory",
  "params": {
    "corridorHandle": "10",
    "baselineGuid": "33333333-3333-3333-3333-333333333333",
    "view": "built",
    "startStation": "500",
    "endStation": "700"
  }
}
```

Read each row using `columns`. Match `context` to this page's `contexts`.
A single-sided link reports the near and far point codes. A crossing keeps
its traversal order. `bounds` gives minimum and maximum offset, then minimum
and maximum height relative to the baseline. For a shape, `boundaryCodes`
retains a label set for every boundary link, including empty sets, without
claiming polygon order. `area` gives the observed range in squared drawing
units. A code set shared by several shapes cannot identify a unique layer.

Check one actual section, including uncoded elements.

```json
{
  "skill": "corridor_applied_section",
  "params": {
    "corridorHandle": "10",
    "baselineGuid": "33333333-3333-3333-3333-333333333333",
    "station": "500", "stationSnapTolerance": 0,
    "includeUncoded": true, "exactCodes": true
  }
}
```

For the selected right strip, the part, link and endpoints agree. Pass those
labels verbatim to measure the interval.

```json
{
  "skill": "road_section",
  "params": {
    "corridorHandle": "10",
    "baselineGuid": "33333333-3333-3333-3333-333333333333",
    "startStation": "500", "endStation": "700",
    "side": "right", "subassemblyHandle": "24",
    "innerCode": "R", "outerCode": "r", "linkCode": "R",
    "exactCodes": true
  }
}
```

If point codes are missing or equal, omit both point fields and keep
`linkCode`. This measures a unique two-vertex link on each requested side.
Several eligible links, crossings, zero width and multi-segment links
leave the side unresolved. Inspect the section or narrow by side, part
and region range. A supplied point pair never silently falls back to another
method. For comparisons use the same labels, method and exactness on each read.

## Preserve identity and coverage

- The inventories match exact labels. In `corridor_applied_section`,
  `corridor_points_by_code`, `corridor_offset_check`, `corridor_section_check`
  and `road_section`, set `exactCodes: true` for verbatim comparisons. Existing
  calls default to case-insensitive matching. Preserve whitespace, commas,
  accents and Unicode spelling. Pass arrays of labels without joining them.
- Use `kind` and `codes` on inventories or `kind` and `codeFilter` on one
  applied section. The latter's `codesAtStation` sums across selected kinds.
  `sharedCodes` splits reused names into point, link and shape counts.
- Filter shape areas with `shapeCodes` in `corridor_points_by_code`. This
  enables shape reads. The point-side option leaves whole-section areas intact.
  Count one physical shape once. For volumes use the applicable native
  material list and quantity report.
- Set `overlapLinkCodes` and `requiredShapeCodes` explicitly from the intended
  rules. Without an overlap list `corridor_section_check` skips overlap checks.
  The short-link check still defaults to 0.30 drawing units. Inspect
  `overlapEnabled` and every `ruleCoverage` row before reporting a pass.
- Built inventory accepts exact raw station keys with no snapping. It groups
  sorted unique requests. A first and last key can span gaps. Check
  `stations`, `items`, `maxAtStation`, `stationsWithoutMatch` and `issues`.
  `maxAtStation` above one identifies several items in a group at a station.
  Different groups may also share one label.
- Finish each `nextRowOffset` sequence before using `nextStationOffset` with
  `rowOffset: 0`. Keep selections and drawing unchanged. Part, surface and
  context indices are local to the page. Count each station page once.
  A partial or truncated result cannot prove absence. Retry with smaller
  pages or narrower filters.
- Read coverage, freshness, references, rebuild participation and design
  intent are independent. Check the actual branch at shared region boundaries.
  Treat any proposed role mapping as local to that drawing and scope. Check it
  again after changing the template, assembly, target, region or surface inputs.

## Evidence

[The offline road workflow](../tests/road/README.md) compares the grouped
counts with 21 complete sections under two naming conventions in one model.
A separate fixture renames a fixed strip with 380 pairs of labels, including
case, whitespace and Unicode variants. Both use synthetic objects.
The [live smoke test](LIVE_SMOKE.md) checks two mirrored stock lanes.
[Three runs on 174834f](validation/live-smoke-174834f-2026-12-12.md) measured both
lanes and verified the deliberate right-side difference. A style exposing
only points coexisted with eight built links and two shapes at the same
station. Testing an office template requires a separate authorized copy.

Civil 3D 2025 API references cover the
[Corridor](https://help.autodesk.com/cloudhelp/2025/ENU/Civil3D-API/files/html/050da684-9645-5d89-a2cd-485abe247b2c.htm),
[CorridorSurface](https://help.autodesk.com/cloudhelp/2025/ENU/Civil3D-API/files/html/01c6cdb5-554c-0a63-43e5-6a13bb0e26ac.htm)
and [CodeSetStyle](https://help.autodesk.com/cloudhelp/2025/ENU/Civil3D-API/files/html/501fabed-625f-8266-c1f3-92a3a3dc00ed.htm)
collections.
