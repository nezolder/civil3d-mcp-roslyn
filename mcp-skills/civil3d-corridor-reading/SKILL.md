---
name: civil3d-corridor-reading
description: Read, check or rebuild a Civil 3D corridor through this server - offsets and elevations of coded corridor points along stations, one built section in full, regions, targets, assemblies, section faults, out-of-date corridors.
---

# Reading and rebuilding corridors

Prefer the reviewed recipes below: run the fitting one by name with `skill` and `params`. Adapt the
nearest template or write C# only when no recipe fits.

## Finding the right objects

1. `civil3d_skills` with `action: "status"` identifies the drawing. Use its `databaseFilename`
   and `fingerprintGuid` as `expectedDrawing` for calls on that active drawing.
2. `civil3d_query` with `skill: "corridor_summary"` lists the corridors with their handles,
   baselines, regions and whether each is out of date. For a known handle, use it directly.
3. For unfamiliar inputs, use `civil3d_skills` with `action: "get"` and `view: "card"`.

## Which recipe

Use `civil3d_query` for these reads.

| Question | Recipe |
| --- | --- |
| Which branches and raw stations could an XY point belong to? | `road_locator` |
| What controls this section, and where else is its assembly used? | `road_context` |
| Which objects depend on a source, and in what order? | `change_impact` |
| Where does crossfall differ from the design? | `road_section` |
| What style entries are visible in a template with no assembly? | `code_set_style_inventory` |
| Which point, link and shape codes does this project actually use? | `corridor_code_inventory` |
| Offsets and elevations of coded points | `corridor_points_by_code` |
| Subassemblies, links and shapes at one station | `corridor_applied_section` |
| Region ranges, frequency, gaps and overlaps | `corridor_region_inventory` |
| Target assignments by region | `corridor_target_audit` |
| Offset target coverage, side and edge agreement | `corridor_offset_check` |
| Built edge height against its elevation target, also after the target moved | `corridor_elevation_check` |
| Transitions, overlaps and control stations | `corridor_transition_audit` |
| Boundaries and masks of a corridor surface | `corridor_surface_boundaries` |
| Assembly structure and input parameters | `assembly_inventory` |
| Repeated codes, overlapping or short links | `corridor_section_check` |

## Reading the answers

- For XY and a search radius, keep every plausible `road_locator` candidate. The same
  alignment can return to the same point. Spirals and feature-line branches can leave
  coverage partial. When projection gives `50.000000000000085` and `nearBuiltKey`
  is `50`, keep the projected key and check the suggested built section separately.

- For one section use a baseline GUID and equal raw bounds in `road_context`. Follow page
  indices only inside that result. Copy a raw `stationKey` string directly into inputs
  marked `accepts_station_key: true`. At boundaries keep both regions. For comparisons on the
  same drawing, preserve region GUIDs and target keys. An unchanged mapping can still reach
  changed geometry. Check `shared` for direct assembly uses beyond the page.

- `corridorOutOfDate` can be true even when elevations match the edited profile.
  Check again after saving. Both `needsProcessing` switches select participation in a
  rebuild. A region with `rebuildEnabled: false` can retain old geometry even in a
  current corridor. Rebuild only with authorization. Label interpolation between built stations.
- Offsets are measured from the baseline, negative to the left.
- Select the strip by point pair or one unambiguous link. `road_section` measures outward
  grade on both sides. A negative slope falls outwards. Give references per side
  with `tolerancePoints` only for intervals where those values apply. For varying
  crossfall, `slopeSpans` override side constants on closed raw intervals. Check
  `statistics[].schedule.coverage` for reference gaps. Use the worst
  raw key in a deviation to retrieve one detail row. Review regional and target
  changes before attributing a cause. Check configuration with `corridor_transition_audit`.
  Overlapping transitions can be intentional. Confirm priority in the drawing.
- In `corridor_target_audit` the limits affect detail pages only. Use `status`, the full counts
  and warnings. For a warning outside the page, pass its zero-based `mappingIndex` as
  `targetOffset` and `objectIndex` as `targetObjectOffset` under the same filters. An unassigned
  optional target can be intentional. For an Offset slot, pass `regionGuid`,
  `regionSlot` and an edge code to `corridor_offset_check`. Side is relative
  to the attachment. Intersections are candidates. Check what actually built.
- For a template with no assembly, `code_set_style_inventory` lists styles.
  Read one by `styleHandle`. `visibleOnly` can describe a single kind.
  Style descriptions are clues. Verify the layer in actual geometry.
- Start with `corridor_code_inventory`. A corridor handle lists separate point,
  link and shape codes plus surface inputs. An assembly handle alone reads its
  layout. With `view: "built"`, select a baseline and inspect a range or exact
  station keys. Read `contexts` and `columns` with each page. Match the intended
  layer using the side, offsets, relative heights, endpoints and boundary links.
  Zero matches, overlapping regions and repeated codes need closer inspection.
- Keep exact labels, including spaces, with `exactCodes: true`. A name can occur
  on several kinds. Check `corridor_applied_section` at a representative key.
  Split measurements by side, region or subassembly. A single two-vertex
  `linkCode` can give width and slope without point labels. Set overlap
  codes via `overlapLinkCodes` and expected layers via `requiredShapeCodes`
  in `corridor_section_check`. Verify `ruleCoverage`. For `corridor_points_by_code`
  use `view: "summary"` for coverage or `"table"` for individual measurements.
  Count each shape once even if several labels match it.
- For later inspection of the same observations, `road_section` and
  `corridor_points_by_code` accept `view: "archive"`. Check `archive.complete` and
  `nextStationOffset`. Filter the stored page using `civil3d_skills` action `result`
  with `archive.resultRef`. For two `road_section` reads before and after an edit
  use the later reference and the earlier one in `slice.compareTo`. Include
  neighbouring controls. Check `snapshot.comparison.reviewed`, `unknown`, `reasons`
  and assignment keys. Zero changes with zero reviewed sides proves nothing.

## Writes

Check `change_impact` from the proposed source handles before changing shared objects.
Its order covers known local links only. Review cycles, static profiles, references and
other stale inputs. Recheck each stage before rebuilding a consumer.

Use `civil3d_execute` to rebuild with `rebuild_corridors` or to add sample crossings with
`add_sample_line_stations_to_corridor`. Both change the drawing. Follow the
server's guide (`civil3d_skills` `action: "guide"`, topic `writing`): run with `preview: true`
first where appropriate, allow time for large corridors and reconcile any timeout.
For chosen regions `set_corridor_region_targets` assigns, adds, removes or clears the objects of
one target slot, and `set_corridor_region_frequency` sets the section spacing (check it with its
`checkOnly`, it cannot be previewed). Both read back every
setting that was not meant to change. Rebuild in the next call, then run `corridor_offset_check`
or `corridor_elevation_check` on the slot.
These recipes refuse a corridor when Civil 3D cannot find the file of one of its subassemblies
(`missingSubassemblyFiles`), because the next build would empty that subassembly without an
error. Ask the user to make the files reachable and open the drawing again; do not set
`allowMissingSubassemblyFiles` on your own. `corridor_section_check` lists what was emptied
earlier (`subassembliesWithoutGeometry`), and `rebuild_corridors` with `buildAnew` repairs it.
To keep a reviewed crossing plan, use `planOnly` in preview and pass its `planKey` as
`expectedPlanKey` on later pages and the write. Keep the same rebuild choice. After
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
