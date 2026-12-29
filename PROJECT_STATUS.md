# Project status

Updated: 2026-12-29

What this repository contains today and how far each part is proven. The dated history, with the
evidence boundaries of every change, is in [CHANGELOG.md](CHANGELOG.md); the records of the live
tests are in [docs/validation/](docs/validation/README.md).

## Latest live result

The [check on `08184f8`](docs/validation/view-only-changes-08184f8-2026-12-29.md) passed all 17 cases on Civil 3D 2025.2.6, on
the generated drawing: after a zoom or a pan in model space a write with `requireClean` runs; after one on a sheet or inside
its viewport it is refused, because the sheet itself can have changed. The smoke test passed (60 cases, one known warning).

The [check on `ac8ffc0`](docs/validation/create-corridor-ac8ffc0-2026-12-28.md) passed all 22 cases for the new recipe
`create_corridor` on Civil 3D 2025.2.6, on the generated drawing only: baselines on an alignment and a feature line, regions,
spacing, surfaces, preview, undo and the saved file. Subassembly Composer parts and large models are not verified with it.

The [checks on `24d675b`](docs/validation/left-over-objects-24d675b-2026-12-25.md) found one cause, in the plugin, for two faults:
.NET objects that each write left behind could damage a new corridor during the commit, after which the drawing could not
be saved, and ended Civil 3D when it was closed. With the fixed build a new corridor was saved in 6 of 6 runs, Civil 3D
closed without a crash, and the smoke test passed (60 cases, one known warning).

The [checks on `6563254`](docs/validation/daily-work-recipes-6563254-2026-12-25.md) passed on Civil 3D 2025.2.6: three new
recipes that the logs of daily work asked for (hatches, boundaries of corridor surfaces, corridor transitions), also on
copies of designed drawings, and the smoke test (59 cases, two known warnings). They showed that Civil 3D can crash after a
write that builds a corridor, while it rebuilds the automatic corridors of a large model by itself. With the garbage
collection held at the end of the script 64 writes went without a crash, against 7 crashes or hangs in 26 without. The
plugin now holds it after every write, own code included: the
[checks on `3680de4`](docs/validation/collection-hold-3680de4-2026-12-25.md) passed 32 more writes on copies of that model in
4 new sessions, and the smoke test (60 cases, one known warning). Since `54d790d` one subassembly in the drawing is enough for
the hold ([checks](docs/validation/collection-hold-subassemblies-54d790d-2026-12-25.md)).

The [checks on `b84a46a` and `9431a05`](docs/validation/missing-subassembly-files-b84a46a-2026-12-24.md) ran the read recipes on a
copy of a designed street model with ten corridors and passed the smoke test (59 cases, two known warnings) on
Civil 3D 2025.2.6. They showed that Civil 3D builds a subassembly without any geometry, and without an error, when
it cannot find its file. The recipes that lead to such a build now refuse, the reads name the files, and
`rebuild_corridors` repairs a corridor emptied earlier.

The [checks on `866794e`](docs/validation/corridor-and-design-cases-866794e-2026-12-24.md) ran the cases that the
two checks below had left out on Civil 3D 2025.2.6: every kind of corridor target, spirals, an offset
assembly, a divided road, a template and a survey of thousands of objects, and the official LandXML
schema. They changed the recipes: `compare_with_template` ended Civil 3D on two old tutorial drawings and
no longer reads the two properties that did it, `export_landxml` ended it on an empty surface and now
refuses one, points of an offset assembly get their real height, targets of a corridor read from a file
are called unknown, and `rereadTargets` no longer changes the section spacing.

The [check on `eec4fd4`](docs/validation/design-checks-eec4fd4-2026-12-24.md) ran the four recipes for
superelevation, template comparison, as-built check and LandXML export on Civil 3D 2025.2.6 against
values that its script works out itself. All 25 cases passed, among them a corridor whose built lanes
have the slopes that the recipe reads. Two runs before it had failed and changed the recipes: a new
alignment already has superelevation entries with slope 0, and lanes that were never set answer 0, not
an error.

The [check on `310517e`](docs/validation/profile-and-region-edits-310517e-2026-12-24.md) passed all 43
cases for editing design profiles, corridor targets and frequency on Civil 3D 2025.2.6. Two runs before
it had failed and showed two traps: a rebuild does not follow a target line that a script moved (use
`rereadTargets`), and a mid-ordinate distance set in a preview stays in the open drawing.

The [checks on `4ae0818`](docs/validation/surface-undo-4ae0818-2026-12-24.md) passed the smoke test (60 cases,
the known X4 warning) on Civil 3D 2025.2.6. New in it: a write that changed an existing surface is not undone,
because the Undo of such a change ended Civil 3D in one drawing, also without this plugin, and left some changes
in place in another; and a script that walks over a surface's triangles without asking for their number is refused.

The [checks on `671b3ec` and `8b13b4d`](docs/validation/script-guard-671b3ec-2026-12-24.md) passed the smoke
test (60 cases, the known X4 warning; on `8b13b4d`) and all 30 cases of the write guard check on Civil 3D
2025.2.6. New in it: the reads found to end Civil 3D (`Point.IsHidden` of a subassembly open for read,
`IsEditable` and `Feature.IsEditableFeature` of a profile) are refused before anything runs.

The [check on `1da4411`](docs/validation/write-guard-1da4411-2026-12-24.md) passed the smoke test (60
cases, the known X4 warning) and all 24 cases of the write guard check on Civil 3D 2025.2.6. New in it:
a preview that sets the mid-ordinate distance of a corridor region, which Civil 3D would keep, is
refused; another setting of the region runs in a preview and leaves nothing.

The [checks on `bbe6760` and `97ef1c4`](docs/validation/write-guard-bbe6760-2026-12-24.md) passed the
smoke test (60 cases, the known X4 warning) and all 21 cases of the write guard check on Civil 3D
2025.2.6: a function that changes a profile before and after the upgrade is refused, a right script
with functions runs in a preview and leaves nothing. A build before them, `acd2cfe`, had failed one
of these cases live; the scripts of that check are part of the offline tests since.

The [check on `a696440`](docs/validation/write-guard-a696440-2026-12-22.md) proved on Civil 3D
2025.2.6 that a change made through a Civil object open for read survives the rollback of a query or
a preview, unseen: the receipt calls it rolled back and the drawing is not marked modified. With the
write guard such scripts are refused and leave nothing. Ten sheets were plotted in one call, twice.
The smoke test passed 60 cases with the known X4 warning.

Earlier live runs (on `1046bf9`, `be07ea8`, `20428f9`, `174834f` and `d67e5bc`) and the checks of the
[code workflow](docs/CORRIDOR_CODES.md) and the [template workflow](docs/TEMPLATES.md) are in the
[change log](CHANGELOG.md) and the [validation records](docs/validation/README.md). Still open from
them: the cause of the X4 warning (a drawing reported modified right after switching back to it,
so writes that need a clean drawing use `requireClean`) and the intermittent V2 and V3 failures,
both also in the tables below; and, beyond the six style names and assignments the template check
verified, other style families, label and band appearance, project codes, survey keys, source
style selection, sheet units, GIS field handling and plotting changes.

## At a glance

- **Target:** Autodesk Civil 3D 2025 on Windows. The live tests ran on Civil 3D 2025 with a
  Hungarian metric profile and the regional setting hu-HU (decimal comma). Other Civil 3D versions,
  languages and templates are **unverified**. Drawings in feet are covered offline only, except that
  `compare_with_template` read an imperial template live. The update 2025.2.7, which moves Civil 3D
  2025 from .NET 8 to .NET 10, is unverified too: the plugin's host-independent tests pass on both, a
  start inside 2025.2.7 has not been tried.
- **Public surface:** exactly three MCP tools, `civil3d_query`, `civil3d_execute` and
  `civil3d_skills`. New capability goes into recipes, not into new tools.
- **Server:** Node.js/TypeScript on the MCP TypeScript SDK v2; it answers a client of the 2025
  protocol and one that asks for revision 2026-07-28.
- **Plugin:** C# (`net8.0-windows`) inside Civil 3D; it compiles each script with Roslyn and runs
  it on the main thread in a transaction.
- **Distribution:** a prebuilt [release package](docs/INSTALL.md#install-from-the-release-package)
  for every change on `main` that reaches the server or the plugin, and a connector plugin for
  Claude, Codex and Antigravity. No Autodesk file is distributed.
- **Checks:** every pull request runs the Node and plugin tests on Windows under hu-HU, builds the
  plugin, compiles every recipe against Autodesk's public Civil 3D 2025 reference assemblies and
  builds the release package. The plugin core (test doubles) and all benchmark tests also run
  offline on Linux. The [road workflow](tests/road/README.md) connects MCP, Roslyn and
  the result reader to one synthetic drawing. Benchmark retry counts use ordered compilation outcomes. The
  optional v2 operation index separates independent steps in one task. A check of its own keeps private
  paths, addresses and names out of the files, the pull request texts and the commit messages.

## Current catalogue

The catalogue contains **83 skills** with **83 C# templates**; **83** of the skills run by name. They are listed in [docs/RECIPES.md](docs/RECIPES.md). These numbers, the ones in the README and the rows of that list are compared with the `skills/` folder by `tests/skills/documented-counts.test.mjs`, so a change to the folder fails the test until the text follows. Counts inside [CHANGELOG.md](CHANGELOG.md) describe the state at their date and are not updated.

Next to the recipes the server ships four task guides through the MCP Skills extension
(`mcp-skills/`): corridor reading, cross sections, surfaces, and alignments with profiles.

## How evidence is labelled

- **Proven** means supported by the stated code, offline test or targeted live check. **Probable**
  means a supported explanation that is not fully established. **Unverified** means a fresh
  targeted check is still needed.
- **Offline** evidence is a test without Civil 3D, or a compilation against the Civil 3D 2025
  assemblies. It does not establish how Civil 3D behaves.
- **Live** evidence comes from a running Civil 3D 2025, on a throwaway drawing copy or on the
  generated drawing of the [live smoke test](docs/LIVE_SMOKE.md). It concerns the cases that were
  run, not every drawing, template or road standard.
- A recipe's `validation_summary` states the evidence available for that recipe.
  Each write card also suggests an independent check in `verify_after`. This is
  guidance for a future read, separate from the recorded evidence.

## What is proven, and how far

| Area | Proven | Still unverified |
| --- | --- | --- |
| Sample group and line inventory | Live on d67e5bc, the last of 20 lines by group handle with a ground section. Offline paging and unreadable lines | Native view counts and section membership across pages |
| Compiled named queries with changing inputs | Offline Roslyn executions and 2025 API compilation, with an [optional measurement](CONTRIBUTING.md#checks-before-a-pull-request) | Real Civil 3D timing, assembly changes in a long-lived session and native readback |
| Running C# in Civil 3D: compilation, script cache, error diagnostics, results and their size limits | Offline tests; live checks of the cache, the diagnostics, lazy sequences and tuples, rounding, enum names and the cut of long results | General speed gains; memory in very long sessions |
| Time limit, cancel, a call that cannot start | Live: per-call limits on looping and loop-free scripts, a client cancel without commit, the 15-second start refusal, one Undo step per write and none for queries | A raised limit on a real long Civil 3D operation; Stop pressed in a desktop client; `C3DMCPRESET` on a really stuck operation (core tests only) |
| Target drawing guard and several Civil 3D instances | Live with two instances: routing by `expectedDrawing` without a command in either, refusal without a target | Three or more instances; an older plugin next to a new one |
| Write inputs, receipt and journal | Live: `requireClean`, also after a zoom in model space (let through) and in a viewport of a sheet (refused) on 08184f8, backup of an open drawing, the receipt on success, refusal and failure, the journal from two instances | A very large drawing; a zoom with the mouse wheel before a write; two instances writing the journal at the same moment |
| Write idempotency | Offline: duplicate prevention after save failure, interrupted commit and native command completion failure | Host failures on an actual drawing and reconciliation of its dependent objects |
| Write status and operation progress | Live W6a matched a save receipt. Offline keyed reads during a call and after commit, save error, rejection or eviction | An actual disconnect with subsequent lookup on the original instance |
| Catalogue write validation | Live W0a and W0b rejected invalid profile and crossing inputs before commit or save. Offline both execution backends | Declined writes with unusual proxies or reference errors |
| Raw station matching and section checks | Offline: 2000 reference comparisons, script execution, feature negotiation, complete synthetic section reads with ties, errors and paging | Real sample groups, DREF stations, shared boundaries and native exception types with this build |
| Raw station keys as query inputs | Offline checks of finite .NET round-trip text and MCP query results with fractional and exponential keys | Matching exact native endpoints after reopening a drawing |
| Sample-line verification plan | Offline: two drawing fixtures, colliding handles, same-name baselines, changed source or target refused with an optional plan key and readback after simulated additions | Current GUID, plan guard and crossing logic with two DWGs and an actual rebuild |
| Applied sections and point-code tables | Live on 174834f after W8, five nonempty stations and two stock lanes at 25 m. Live on 1342382, an offset assembly on the main and on its own alignment. Offline exact endpoints, shared boundaries and transport cuts | Actual applied assembly IDs at shared boundaries and code semantics in project drawings |
| `road_locator` | Live on 174834f, a tangent at 50 m with +3 m offset, distinct raw key and `nearBuiltKey`. Synthetic curves and multiple branches | Native curves, feature-line branches and full spiral search |
| `road_context` | Live active identities on one baseline and 21 stations, rebuild enabled and out-of-date status; the W2 backup without its targets, which Civil 3D does not give from a file. Offline offset branches and target changes | Disabled regions and references in Civil |
| `road_section` | Live 174834f after W8, two 3.60 m stock lanes with point and link selections, constant and varying references. Offline 1000 known grades and ambiguous geometry | Overlapping regions, native station equations and project codes |
| `corridor_transition_audit` | Live empty stock corridor transition set. Offline gaps, priority inputs, paging and overlap comparisons | Actual transition order and effects in a populated model |
| `set_corridor_transitions` | Live on 6563254: sets added, replaced and removed, every kind of curve, overlaps, a preview and an Undo, widths measured on the built sections; one set of a designed model edited and set back | Offset baselines |
| `corridor_surface_boundaries`, `hatch_inventory` | Live on 6563254: outlines and areas known beforehand on a generated drawing; more than a hundred boundaries and thousands of hatches on copies of designed drawings | Outlines of hatches in tilted planes; hatches in blocks and external references are named only |
| Automatic corridors after a write (plugin feature `collectionHold`) | Live on 6563254 with the hold in the script: 64 writes on a copy of a large model without a crash, against 7 in 26 without; followers in a generated drawing up to date. Live on 3680de4 with the plugin's own hold: 32 writes in 4 new sessions without a crash; held after a write, a preview and a failed script, not after a query. Live on 54d790d: held in a drawing with a subassembly but no automatic corridor. Offline: too little memory | Whether it prevents the one crash of the same kind reported in such a drawing; a rebuild called inside the script, which the hold does not cover; a computer short of memory in Civil 3D; the cause inside Civil 3D; other models; the time after an Undo |
| .NET objects of the change list (`DrawingChangeTracker`) | Live on 24d675b: a new corridor from Subassembly Composer parts saved and read back in 6 of 6 runs (29 of 29 unreadable before); Civil 3D closed right after a write without a crash (8 of 8 crashed before); a corridor damaged on purpose holds the save back | Whether the crashes that led to `collectionHold` had the same cause; the automatic save with a damaged corridor |
| `change_impact` | Live profile to corridor link. Offline 250 graphs, 10,000 blocked dependents, synthetic corridor, profile, offset, target and volume links | Actual rebuild propagation and cross-drawing dependencies |
| `profile_design_check` | Live generated profile and midpoint on active drawing and saved backup. Offline 1000 quadratic samples and changed or partial reads | References and other native profile geometries |
| `civil3d_skills` result pages | Live D3 read two saved grid pages and filtered right offsets. Offline projection, expiry and changed files | Project drawings, long-running sessions and native section comparisons |
| Measurement archives | Live saved grid on d67e5bc. Offline retained misses in section and road samples, compact tables and file limits | Host performance and retained rows on project drawings |
| Material list selection and quantities | Live new group with zero lists. Offline GUID selection, exact window boundaries, sample-line and reference checks and 101 archived rows | Native ID and station correspondence on populated lists, factors and calculation methods with this revision |
| `edit_design_profile_pvis`, `compare_profile_to_surface` | Live on 310517e: edits by length and by K read back from the drawing and the file, refusals, 20 random layouts in previews; heights against a TIN plane within 1 mm. Live on a30c250: the corridor followed on an axis with spirals. Offline 661 random edits | Project profiles, ground with gaps live |
| `set_corridor_region_targets`, `corridor_elevation_check`, `rereadTargets` | Live on 310517e, a30c250 and e46663b: 2D and 3D polylines, feature lines, alignments, profiles and surfaces set as targets, the built edge or slope at the target, also after each of them moved; wrong kinds refused | Pipe networks as targets; heights along spirals and feature lines with arcs are not measured |
| `set_corridor_region_frequency` | Live on 310517e and a30c250: spacing, curve rule, mid-ordinate distance, geometry points, spirals, superelevation stations and target curves in the drawing and the file | Why a new corridor shows other values than it saves |
| Target selection | Live on 310517e, two 3D polylines in one offset slot with their options. Offline, including throwing getters, same-side changes, GUID filters and counts beyond the displayed page | Several elevation targets and mixed target types in Civil 3D |
| `corridor_offset_check` | Live on 310517e and a30c250, a lane edge at polylines, feature lines and alignments. Offline, including 2000 circular controls, 10000 indexed line crossings, measured edges, same-side interpretation and missing geometry | Targets with spirals and parts of an offset assembly are not measured; a populated project drawing |
| Before and after section comparisons | Live v3 comparison on 174834f, two unchanged sides with one deliberate deviation and no unknown rows. Offline plan shifts, stale and excluded geometry | Real edits, old capture compatibility across hosts and partially covered drawings |
| `superelevation_audit` | Live on eec4fd4 and fdd5f71, test alignments with superelevation set by script or imported from a CSV file: slopes, transitions, level and flat stretches, limits, eight lanes and shoulders of a divided road; slopes between the stations as Civil 3D gives them, and equal to the slopes of lanes that a corridor built | Superelevation from the wizard, axis of rotation live |
| `compare_with_template` | Live on e46663b and 0aaf942: a copy without difference, 173 random changes among 3226 entries, the templates and 161 tutorial drawings that Civil 3D installs | Office templates; style families without display components are compared by name only; two properties that can end Civil 3D are left out |
| `as_built_check` | Live on eec4fd4 and fdd5f71: planted deviations for points, blocks, COGO points, a closed drawing and a moved xref, within 0.2 mm; 4000 points on a curved surface with all statistics | Real surveys |
| `export_landxml` | Live on eec4fd4 and fdd5f71: plan within 0.001 mm and profile within 0.0001 mm of the drawing at 121 points, spirals included; Civil 3D's import returned the same surface; 124 files valid against the official LandXML 1.2 schema; an empty surface refused on 866794e | Import of the alignments, other software; feet live |
| Extended [generated smoke run](docs/LIVE_SMOKE.md#engineering-controls) | Live 20428f9 and 174834f, 23/23 road controls each. Two extra 29/29 runs with earthwork on 174834f | Cause of X4, intermittent V2 and V3 failures on d67e5bc, other templates |
| `road_samples` | Live active and saved grid at three stations by two offsets. Offline 300 station equation sequences, interval grids and incomplete coverage | Native equation fields, ambiguous XY projection and grade conventions in project data |
| Change list, preview, session token | Live: the right objects for plain entities, layers, alignments, profiles and TIN surfaces; a preview that leaves nothing, also after 3D polylines; requests without the token refused | Corridors and sample lines in the list; Undo after a preview; a failed commit; the two switches that turn the token and the notifications off |
| What a query and a preview may change (`CivilWriteGuard`) | Live on a696440: a profile's grade points in a query and a preview, through a list and a function, a transaction of the script's own, a commit by the script; a preview through an object open for write taken back; a real write. Live on 1226934, bbe6760, 97ef1c4, e7e2940, 1da4411 and 671b3ec as well, with functions that are called several times and a setting that Civil 3D keeps after a preview. Offline: 236 script shapes as query, preview and write against the 2025 metadata, every recipe, on Roslyn 4.12 and 4.0.1 | An argument or a called function that sets the variable the call upgrades, tuples and classes in a script live; other Civil objects live; which more settings Civil 3D keeps after a preview; false alarms in real use; writes hidden behind reflection or `dynamic` |
| Naming the window or command that blocks Civil 3D | Live on 2d12926: a message box, dialogs of AutoCAD and Civil 3D, a message box of a running script and an unfinished command, in a Hungarian Civil 3D | A Civil 3D that Windows reports as not responding; dialogs of add-ins; a dialog on another virtual desktop; the question whether to load the plugin (it comes before the plugin) |
| Undo of the plugin's last write (`undoWriteId`) | Live on 2d12926: added, changed and erased objects, a saved write, an alignment, a profile height with its corridor; zooms and a preview passed over; a foreign command refused; a foreign setting put back. On 2e6cdaf also 26 kinds of single changes (alignments, profiles, profile views, corridors and their surfaces, feature lines, points, styles), on 6bec147 the writes of a corridor with 500 sections. A write that changed an existing surface is refused, because its Undo is not reliable | Every single value after an Undo; the curve rule and the sections after a split, added or reassigned region; data shortcuts; an image with Raster Design, which asks its own question |
| Setting back what Civil 3D keeps after an Undo, a preview or a failed script (`valuesSetBack`) | Live on 2e6cdaf: corridor targets (none, one, two) and the mid-ordinate distances of one region, also through the recipe, also after a save | Several corridors, baselines and regions; the time it takes in a large drawing; `LockToStation`, whose Undo is refused; curve group names together with other changes |
| Saving, and saving until the drawing stays clean | Live: a host-managed save with an independent readback, and one extra save when Civil 3D re-marked the drawing right after it | Re-marking that comes much later (section views after about 30 s) |
| Backup reuse and thinning | Live with a rule set for the test: reuse, thinning in the default and a requested folder, a hand-made file left alone, a UNC path | The default rule's day arithmetic in Civil 3D; the size limit; a real network drive; two instances at once |
| Reading a saved file, switching drawings, open drawing list | Live W2 file reads and read-only activation, status listed both drawings. On 20428f9 X4 found DBMOD 1 at entry after a cached 0. Offline checks cover writes following a stale clean snapshot | When and why the destination became modified, opening for writing, an unreadable or busy file |
| Long tables and results in a file (`SaveTable`, `fullResult`) | Offline tests of the serializer, the dispatcher and the server switch; live check R1-R8 on the smoke drawing at 93d2f0c ([record](docs/validation/result-files-93d2f0c-2026-12-08.md)) | Work-sized tables from Civil objects; pruning in a live folder; whether assistants use it; the token saving |
| Pictures and PDF plots | Live: PNG and JPEG blocks, windows of the model space, a sheet that was not current, 16 template sheet setups checked and four plotted; ten new A3 and A4 sheets with viewports in one call, twice | More than ten sheets, or heavy project sheets, in one call; a window on a sheet; a twisted view; missing device or paper size cases; whether a client shows the picture to its model |
| Output folder cleanup | Offline tests of ownership, same-size edits, missing or broken records, name collisions, age and size limits and script-generated image paths | Shared output folders in concurrent Civil 3D sessions |
| Target assignment audit | Offline: full recipe simulation of 101 mappings, warnings beyond both page limits, empty scopes and incomplete access | Real populated mappings, optional assignments and self-surface relationships |
| Mixed corridor branches | Offline: feature-line and alignment paths, nested intervals, usage and gap counts, unavailable station totals and the fixed-primitive dependency scan | Native mixed baselines, referenced stations and offset dependencies on a live model |
| Catalogue: search, parameter card, run by name, API lookup | Offline tests; live named runs of read and write recipes, the card and the lookup ranking | How often assistants pick a recipe instead of writing their own code |
| Ranked recipe search and optional first card | Offline: normalized names, Hungarian and English examples, optional read or write filter before ranking, partial scores across pages and views, guide references and index refresh after equal-size edits | Task success and choice of operation on independent questions with real agents |
| Compact tool help | Offline: measured serialized descriptions plus instructions with a stdio client, checked input schema and annotation parity | Cost and outcome under each client's tool loading and caching strategy |
| Working order and task guides handed over by the server | Offline over a real stdio connection; Claude Code 2.1.332 read the matching guide for task questions; Codex CLI 0.172.0 lists and reads them with a stand-in model | The Claude desktop app; Codex with its real model; use in real work |
| Release package and installer | CI on Windows; live: a release downloaded, checked and installed on a test PC, the plugin loaded and the smoke run passed 41 of 42 cases with one known warning | The installed server inside the smoke run; a download through a proxy or firewall |
| Optional [prebuilt test kit](docs/LIVE_SMOKE.md#running-a-prebuilt-test-kit) | Live 174834f and 20428f9, matching packaged server and plugin on Windows, four runs and reported restoration | Other installations and Civil versions |
| Connector plugin for Claude, Codex and Antigravity | Offline packaging tests; a real Codex CLI installs it, reads its settings back and obeys its approval rules against stand-ins; the Antigravity launch line answers a handshake with `${PLUGIN_ROOT}` replaced as Antigravity's documentation describes; reported: `agy plugin validate` accepted the 1.4.0 manifest, `${PLUGIN_ROOT}` and `timeoutSeconds` (its tool-name warning led to the shorter server key in 1.4.1) | The limits during a long write in Codex; the Codex desktop app; `--strict` validation of 1.4.1, install and start in Antigravity |
| Benchmark recorder and read-only runner | Offline, and one live query scenario (five cold and five warm runs) | Other scenarios; total workflow or token savings |

### Recipes

CI compiles the full catalogue against the Civil 3D 2025 assemblies. Live evidence differs from
recipe to recipe and is stated in each recipe file. In short:

| Group | Live evidence so far | Open |
| --- | --- | --- |
| Alignments | From a polyline and from PIs, dynamic offset alignments (with station lock), the geometry audit, and the fixed-primitive replacement run by name; the writes were saved and read back. Setting-out points on the smoke centreline, a test curve and the corridor feature line, against independent reads | Other baselines for the replacement; standards are never evaluated; setting-out points at spirals, superelevation and feature line gaps |
| Profiles | A design profile from explicit PVIs with save and reopen, K-value curves on a project copy, generated surface profile and view created and saved at F4 | Independent saved view, bands and reopen checks for `create_surface_profile_view` |
| Sample lines and section views | Sample lines, a native section view group in draft and template placement, the elevation shift, the sheet fit plan, renaming by station, survey row candidates with heights and slopes, section sources | Views made through the .NET API do not show code set labels (a limit of the API); print quality of sheets |
| Surfaces and volumes | A persistent volume surface, bounded volumes, TIN point deletion, breaklines, sampled TIN comparison and signed balances on active and saved generated drawings | Intermittent V2 creation failure, V3 save failure, tilted boundaries, project data and breakline weeding-angle units |
| Corridors and assemblies | The read recipes on the smoke test corridor and on a copy of a designed model with ten corridors, rebuild, extra stations at sample lines; refusal, detection and repair when a Composer package is missing | Writes to a designed model with its packages at hand; country kits; the section check's findings on real faults |
| Drawing and files | Drawing info, the saved-file readback, pictures and PDF plots, switching drawings, the list of loaded add-ins | See the table above |
| Data shortcuts and references | The shortcut folder audit on a copy of a real project | `data_reference_audit` on data-bearing references (local and empty objects only) |
| GIS exchange | Axis file out, georeferenced images and GeoJSON with property sets in, on a throwaway drawing with the code sent inline ([record](docs/validation/gis-exchange-recipes-059e520-2026-12-10.md)) | Run by name; TIFF, BMP and `.wld` files; `pointBlock` |
| Pipe networks, points, plain geometry | COGO points, polylines and a TIN surface written by name and read back | `pipe_network_qc` read own and referenced networks of two designed drawings without an error; its findings were not compared with a second source |

## Known limits

- The script guard and `civil3d_query` are not a sandbox. A query's transaction is never committed,
  but its C# can still act outside the drawing. Run only trusted, approved code
  ([docs/SECURITY.md](docs/SECURITY.md)).
- The session token separates users of one computer; it does not separate programs that run as the
  same user.
- A single long Civil 3D API call cannot be interrupted; the time limit takes effect at the next
  loop iteration or when the call returns.
- A preview shows what the script does, not what Civil 3D would update when the change is kept,
  and it takes back only the drawing (not files, system variables or queued commands). A move to
  another block (`AssumeOwnershipOf`) was reported to stay after a preview; the plugin now checks
  owners and then withholds the clean mark. In a live test a line moved to paper space came back
  and the check stayed quiet; a move that stays was not reproduced, so the alarm is unproven.
- Civil 3D can mark a drawing modified again after a successful save when the write touched
  objects with dependents; this is not a failed write.
- Some things the Civil 3D 2025 .NET API does not offer: code set labels in the bands of section
  views made through the API, the plot style spacing of a section view group, extra corridor
  stations on offset baselines, and a call to synchronise data shortcuts.
- Where AutoCAD Raster Design is loaded, taking back an attached image (a preview, a failed write)
  brings up its "Erasing Image" question, and Civil 3D waits until someone answers it. The image
  recipe has `checkOnly` for that reason.
- After a timeout, a lost connection or any unknown outcome the server never sends a write again
  by itself, and neither should a caller before reading what happened.

## Not included

Automatic grade design, general corridor authoring, automatic standards compliance and Civil 3D
versions other than 2025 are not claimed. The explicit-PVI recipe creates a profile from supplied
values; it does not choose design criteria. Recipes take office habits (template paths, style and
layer names, distances) as parameters and contain none of their own. Vehicle Tracking (swept paths) has no
recipe: no public .NET API for it was found, its paths are made by its own commands.
