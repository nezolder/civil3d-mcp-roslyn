# Project status

Updated: 2026-12-12

What this repository contains today and how far each part is proven. The dated history, with the
evidence boundaries of every change, is in [CHANGELOG.md](CHANGELOG.md); the records of the live
tests are in [docs/validation/](docs/validation/README.md).

## Latest live result

**Further live testing is needed before merging.** [Three local runs on d67e5bc](docs/validation/live-smoke-d67e5bc-2026-12-12.md)
passed 2, 23 and 3 of 28 generated controls respectively. The second run
verified the profile, road sample grid, whole volumes and two bounded volumes.
Its official section controls stopped at R15. Later diagnostic measurements
identified localized codes and incorrect handling of rebuild switches in R18.
The new code has offline coverage. An intermittent volume creation failure and
a separate unsaved boundary commit remain unexplained.

The [project code workflow](docs/CORRIDOR_CODES.md) adds two read recipes
for styles, assemblies, corridor definitions and physical labels. Its 2025
API compilation and synthetic tests are offline. The current generated test
has 23 controls, or 29 with earthwork, including independent style enumeration.
Legacy Windows counts above refer to the earlier runner.

The style inventory covers 17 families. The generated run checks six fixture
names at S2 and calls the public polyline alignment recipe at F3. The four
newly required style arguments and exact survey codes are described in the
[template guide](docs/TEMPLATES.md). Sheet units, multiple template windows,
native station text, plot device discovery, exact object and GIS field selection,
COGO frequencies and explicit description key dispatch have offline evidence
only. A positive style name check does not verify its visual contents.

## At a glance

- **Target:** Autodesk Civil 3D 2025 on Windows. The live tests ran on Civil 3D 2025 with a
  Hungarian metric profile and the regional setting hu-HU (decimal comma). Other Civil 3D versions,
  languages and templates are **unverified**.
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
  optional v2 operation index separates independent steps in one task.

## Current catalogue

The catalogue contains **68 skills** with **68 C# templates**; **68** of the skills run by name. They are listed in [docs/RECIPES.md](docs/RECIPES.md). These numbers, the ones in the README and the rows of that list are compared with the `skills/` folder by `tests/skills/documented-counts.test.mjs`, so a change to the folder fails the test until the text follows. Counts inside [CHANGELOG.md](CHANGELOG.md) describe the state at their date and are not updated.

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
| Write inputs, receipt and journal | Live: `requireClean`, backup of an open drawing, the receipt on success, refusal and failure, the journal from two instances | A very large drawing; two instances writing the journal at the same moment |
| Write idempotency | Offline: duplicate prevention after save failure, interrupted commit and native command completion failure | Host failures on an actual drawing and reconciliation of its dependent objects |
| Write status and operation progress | Live W6a matched a save receipt. Offline keyed reads during a call and after commit, save error, rejection or eviction | An actual disconnect with subsequent lookup on the original instance |
| Catalogue write validation | Live W0a and W0b rejected invalid profile and crossing inputs before commit or save. Offline both execution backends | Declined writes with unusual proxies or reference errors |
| Raw station matching and section checks | Offline: 2000 reference comparisons, script execution, feature negotiation, complete synthetic section reads with ties, errors and paging | Real sample groups, DREF stations, shared boundaries and native exception types with this build |
| Raw station keys as query inputs | Offline checks of finite .NET round-trip text and MCP query results with fractional and exponential keys | Matching exact native endpoints after reopening a drawing |
| Sample-line verification plan | Offline: two drawing fixtures, colliding handles, same-name baselines, changed source or target refused with an optional plan key and readback after simulated additions | Current GUID, plan guard and crossing logic with two DWGs and an actual rebuild |
| Applied sections and point-code tables | Offline: exact endpoints, shared boundaries, lookup by GUID, whole station pages and transport cuts | Actual applied assembly IDs at shared boundaries and code semantics in project drawings |
| `road_locator` | Live tangent at 50 m and offset +3 m. Synthetic curves, multiple branches, precise keys and roundoff hints | Native curves and `nearBuiltKey`. Feature-line branches and full spiral search remain outside scope. |
| `road_context` | Live active and W2 backup identities on one baseline and 21 stations. Offline offset branches, target changes and shared assemblies | New rebuild switches, references and populated targets in Civil |
| `road_section` | Separate live diagnostics on d67e5bc at 25 m with Hungarian labels and one varying reference. Offline 1000 known grades, seven reference curves and ambiguous geometry | Retest after W8, overlapping regions, native station equations and project codes |
| `corridor_transition_audit` | Live empty stock corridor transition set. Offline gaps, priority inputs, paging and overlap comparisons | Actual transition order and effects in a populated model |
| `change_impact` | Live profile to corridor link. Offline 250 graphs, 10,000 blocked dependents, synthetic corridor, profile, offset, target and volume links | Actual rebuild propagation and cross-drawing dependencies |
| `profile_design_check` | Live generated profile and midpoint on active drawing and saved backup. Offline 1000 quadratic samples and changed or partial reads | References and other native profile geometries |
| `civil3d_skills` result pages | Live D3 read two saved grid pages and filtered right offsets. Offline projection, expiry and changed files | Project drawings, long-running sessions and native section comparisons |
| Measurement archives | Live saved grid on d67e5bc. Offline retained misses in section and road samples, compact tables and file limits | Host performance and retained rows on project drawings |
| Material list selection and quantities | Live new group with zero lists. Offline GUID selection, exact window boundaries, sample-line and reference checks and 101 archived rows | Native ID and station correspondence on populated lists, factors and calculation methods with this revision |
| Target selection | Offline, including throwing getters, same-side changes, GUID filters and counts beyond the displayed page | Reading multiple offset and elevation targets in Civil 3D |
| `corridor_offset_check` | Offline, including 2000 circular controls, 10000 indexed line crossings, measured edges, same-side interpretation and missing geometry | Native paths, subassembly identity and application in a populated drawing |
| Before and after section comparisons | Offline v3 paired reads, plan shifts, stale and excluded geometry, uncertain regions, Hungarian stock lanes and archive compatibility checks | The d67e5bc comparison returned two unknown sides. R18 needs a live v3 retest. |
| Extended [generated smoke run](docs/LIVE_SMOKE.md#engineering-controls) | Three incomplete d67e5bc runs. Current runner tested offline with injected failures and independent plane integration | 22/22 then a separate 28/28 with `--earthwork` on the revised Windows build |
| `road_samples` | Live active and saved grid at three stations by two offsets. Offline 300 station equation sequences, interval grids and incomplete coverage | Native equation fields, ambiguous XY projection and grade conventions in project data |
| Change list, preview, session token | Live: the right objects for plain entities, layers, alignments, profiles and TIN surfaces; a preview that leaves nothing, also after 3D polylines; requests without the token refused | Corridors and sample lines in the list; Undo after a preview; a failed commit; the two switches that turn the token and the notifications off |
| Saving, and saving until the drawing stays clean | Live: a host-managed save with an independent readback, and one extra save when Civil 3D re-marked the drawing right after it | Re-marking that comes much later (section views after about 30 s) |
| Backup reuse and thinning | Live with a rule set for the test: reuse, thinning in the default and a requested folder, a hand-made file left alone, a UNC path | The default rule's day arithmetic in Civil 3D; the size limit; a real network drive; two instances at once |
| Reading a saved file, switching drawings, open drawing list | Live: `drawingFile` on a backup copy, `switch_drawing` there and back, `status` with both drawings | Opening for writing; a file another program holds; an unreadable file; a file open in the same Civil 3D |
| Long tables and results in a file (`SaveTable`, `fullResult`) | Offline tests of the serializer, the dispatcher and the server switch; live check R1-R8 on the smoke drawing at 93d2f0c ([record](docs/validation/result-files-93d2f0c-2026-12-08.md)) | Work-sized tables from Civil objects; pruning in a live folder; whether assistants use it; the token saving |
| Pictures and PDF plots | Live: PNG and JPEG blocks, windows of the model space, a sheet that was not current, 16 sheet setups checked and four plotted | A window on a sheet; a twisted view; missing device or paper size cases; whether a client shows the picture to its model |
| Output folder cleanup | Offline tests of ownership, same-size edits, missing or broken records, name collisions, age and size limits and script-generated image paths | Shared output folders in concurrent Civil 3D sessions |
| Target assignment audit | Offline: full recipe simulation of 101 mappings, warnings beyond both page limits, empty scopes and incomplete access | Real populated mappings, optional assignments and self-surface relationships |
| Mixed corridor branches | Offline: feature-line and alignment paths, nested intervals, usage and gap counts, unavailable station totals and the fixed-primitive dependency scan | Native mixed baselines, referenced stations and offset dependencies on a live model |
| Catalogue: search, parameter card, run by name, API lookup | Offline tests; live named runs of read and write recipes, the card and the lookup ranking | How often assistants pick a recipe instead of writing their own code |
| Ranked recipe search and optional first card | Offline: normalized names, Hungarian and English examples, optional read or write filter before ranking, partial scores across pages and views, guide references and index refresh after equal-size edits | Task success and choice of operation on independent questions with real agents |
| Compact tool help | Offline: measured serialized descriptions plus instructions with a stdio client, checked input schema and annotation parity | Cost and outcome under each client's tool loading and caching strategy |
| Working order and task guides handed over by the server | Offline over a real stdio connection; Claude Code 2.1.332 read the matching guide for task questions; Codex CLI 0.172.0 lists and reads them with a stand-in model | The Claude desktop app; Codex with its real model; use in real work |
| Release package and installer | CI on Windows; live: a release downloaded, checked and installed on a test PC, the plugin loaded and the smoke run passed 41 of 42 cases with one known warning | The installed server inside the smoke run; a download through a proxy or firewall |
| Optional [prebuilt test kit](docs/LIVE_SMOKE.md#running-a-prebuilt-test-kit) | Offline package extraction, manifest and CLI startup outside a checkout | Loading the matching plugin and running the included tests on Windows |
| Connector plugin for Claude, Codex and Antigravity | Offline packaging tests; a real Codex CLI installs it, reads its settings back and obeys its approval rules against stand-ins; the Antigravity launch line answers a handshake with `${PLUGIN_ROOT}` replaced as Antigravity's documentation describes; reported: `agy plugin validate` accepted the 1.4.0 manifest, `${PLUGIN_ROOT}` and `timeoutSeconds` (its tool-name warning led to the shorter server key in 1.4.1) | The limits during a long write in Codex; the Codex desktop app; `--strict` validation of 1.4.1, install and start in Antigravity |
| Benchmark recorder and read-only runner | Offline, and one live query scenario (five cold and five warm runs) | Other scenarios; total workflow or token savings |

### Recipes

All 58 templates compile against the Civil 3D 2025 assemblies in CI. Live evidence differs from
recipe to recipe and is stated in each recipe file. In short:

| Group | Live evidence so far | Open |
| --- | --- | --- |
| Alignments | From a polyline and from PIs, dynamic offset alignments (with station lock), the geometry audit, and the fixed-primitive replacement run by name; the writes were saved and read back | Other baselines for the replacement; standards are never evaluated |
| Profiles | A design profile from explicit PVIs with save and reopen, K-value curves on a project copy, generated surface profile and view created and saved at F4 | Independent saved view, bands and reopen checks for `create_surface_profile_view` |
| Sample lines and section views | Sample lines, a native section view group in draft and template placement, the elevation shift, the sheet fit plan, renaming by station, survey row candidates with heights and slopes, section sources | Views made through the .NET API do not show code set labels (a limit of the API); print quality of sheets |
| Surfaces and volumes | A persistent volume surface, bounded volumes, TIN point deletion, breaklines, sampled TIN comparison and signed balances on active and saved generated drawings | Intermittent V2 creation failure, V3 save failure, tilted boundaries, project data and breakline weeding-angle units |
| Corridors and assemblies | The read recipes on the smoke test corridor, rebuild, extra stations at sample lines and the section check on a copy of a real project | Composer subassemblies, several regions, populated targets and offset baselines; the section check's findings on real faults |
| Drawing and files | Drawing info, the saved-file readback, pictures and PDF plots, switching drawings | See the table above |
| Data shortcuts and references | The shortcut folder audit on a copy of a real project | `data_reference_audit` on data-bearing references (local and empty objects only) |
| GIS exchange | Axis file out, georeferenced images and GeoJSON with property sets in, on a throwaway drawing with the code sent inline ([record](docs/validation/gis-exchange-recipes-059e520-2026-12-10.md)) | Run by name; TIFF, BMP and `.wld` files; `pointBlock` |
| Pipe networks, points, plain geometry | COGO points, polylines and a TIN surface written by name and read back | `pipe_network_qc` returned an empty result: the test drawing had no pipe network |

## Known limits

- The script guard and `civil3d_query` are not a sandbox. A query's transaction is never committed,
  but its C# can still act outside the drawing. Run only trusted, approved code
  ([docs/SECURITY.md](docs/SECURITY.md)).
- The session token separates users of one computer; it does not separate programs that run as the
  same user.
- A single long Civil 3D API call cannot be interrupted; the time limit takes effect at the next
  loop iteration or when the call returns.
- A preview shows what the script does, not what Civil 3D would update when the change is kept,
  and it takes back only the drawing (not files, system variables or queued commands).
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
layer names, distances) as parameters and contain none of their own.
