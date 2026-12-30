# Changelog

The dated history of this repository, newest first. Each entry says what changed and why, and ends
with its **evidence boundaries**: what was proven offline (tests, compilation against the Civil 3D
2025 assemblies), what was proven live in Civil 3D, and what is still unverified. The labels are
explained in [PROJECT_STATUS.md](PROJECT_STATUS.md#how-evidence-is-labelled), which also holds the
current state; the records of the live tests are in [docs/validation/](docs/validation/README.md).

Numbers inside an entry (recipe counts, test totals, case counts) describe the state at its date
and are not updated afterwards. File names are the ones of that date as well: the reference text
that entries before 2026-12-06 place in the README is now in [docs/](docs/README.md).

## 2026-12-30 · Housekeeping: private-text check after a merge, dev dependency

- **The check for private text no longer fails when a pull request's text is edited after its merge.** The branch is deleted
  by then, so the check did not find its commits and stopped before it looked at anything. It now fetches them from the pull
  request itself. Runs of two merged pull requests no longer cancel each other either.
- `minimatch`, a dependency of the build's clean step, and two packages under it are updated (`npm audit`: one moderate
  finding, now none). It is not in the release package.

Evidence boundaries: offline only; the failure and the fix were tried on a merged pull request in a clone without its branch.
Nothing in the server, the plugin or the recipes changed.

## 2026-12-29 · A zoom no longer counts as unsaved work

- **`requireClean` (and `backup`, which asks for it) refuses unsaved content, not a zoom in model space.** Until now any
  `DBMOD` other than 0 stopped a write, also when somebody had only zoomed or panned. 16 (view) alone on the Model tab is now
  let through; every other value, an unknown and an unreadable one are refused as before. No new input: the plugin decides it
  in the command that runs the write, and the receipt's `dbmodBefore` shows the value it started with. An older plugin stays
  strict.
- **On a sheet nothing changes.** A zoom or a pan inside an unlocked viewport changes its scale or place, and `DBMOD` still
  says only 16 (24 back on the sheet). The first version let that through; the live check found it.
- **A preview or a failed script puts the mark back as it was.** On a drawing with only the view changed it left 17 instead
  of 16, and the real write after it would have been refused.
- **A zoom during the save no longer causes extra saves:** the look after a saved write follows the same rule.
- `drawing_info` reports `hasUnsavedChanges` by the same rule, and `replace_alignment_with_fixed_primitives` asks for it.

Evidence boundaries: **proven live** on 2025.2.6, on the generated drawing ([record](docs/validation/view-only-changes-08184f8-2026-12-29.md)):
17 cases in model space and on a sheet. Offline: every kind of value, in both execution routes. **Unverified:** a zoom with the
mouse wheel; the check uses the commands.

## 2026-12-28 · A recipe that creates a corridor

- **`create_corridor`** makes a corridor from any number of baselines (an alignment with a profile, or a feature line) and
  regions with assemblies that are in the drawing, with section spacing, corridor surfaces and styles when asked. It builds
  it, reads it back, and lists gaps between regions and target slots without an object. Until now this needed own code.
- It prescribes no way of modelling: how a road is split into corridors, baselines and regions is left to the assistant and
  the designer. It refuses only what would leave the corridor damaged or empty, such as overlapping regions, a region past
  its profile or an assembly whose part files are missing.
- A region without a start begins exactly where the one before it ends, so no hair-thin gap or overlap comes from rounding.

Evidence boundaries: **proven live** on 2025.2.6, on the generated drawing ([record](docs/validation/create-corridor-ac8ffc0-2026-12-28.md)):
22 cases, measured without the recipe and in the saved file. **Unverified:** Subassembly Composer parts, offset assemblies
and large models. No server or plugin code changed.

## 2026-12-27 · What it has been tried on, and a check for private text

- **The README says what the project has been tried on:** the Hungarian version of Civil 3D 2025 with metric drawings, and
  not yet other languages, modelling in feet or the update 2025.2.7. Until now only `PROJECT_STATUS.md` said so.
- **`scripts/check-public-text.mjs`** looks for text that does not belong in a public repository: paths on mapped drives,
  user folders, network shares, e-mail addresses, computer names and a few private names, which it holds as hashes. It
  covers the files (`npm run test:packaging`) and, in a workflow of its own, the title, description, branch name and commit
  messages of a pull request, also after its text was edited. Drive `X:` is the one for made-up examples.

Evidence boundaries: **proven offline:** the files of the repository pass, planted examples of every kind are found, and a
run over the texts of the 85 earlier pull requests and all 332 commits gave no false alarm. It knows only the patterns and
names entered in it. No server, plugin or recipe changed; nothing was run in Civil 3D.

## 2026-12-25 · A drawing that could not be saved, and Civil 3D ending when it is closed: one cause, in the plugin

Found by repeating four faults that were reported from work with Subassembly Composer parts, on throwaway copies.

- **The plugin no longer leaves .NET objects behind that touch the drawing later.** To see what a write changed it asked
  `TransactionManager.GetAllObjects()`. Every item is a new .NET object that believes it owns the object of the drawing, and
  .NET cleans it up at a time of its own. Two faults came from that:
  - *During the commit*, while Civil 3D built a new corridor for the first time, it left that corridor unreadable
    (`eAtMaxReaders`). Every save then stopped at the window "Error writing/closing file", also by hand.
  - *When Civil 3D was closed* after a write it ended with an access violation. The collection held since the entries below
    had kept the objects until then, which made it certain.
- A script that calls `GetAllObjects()` itself gets the note `all-objects-not-owned`.
- **The held collection has an end.** It is caught up 30 seconds after the last write, or before a drawing closes, while
  Civil 3D waits.
- **A save that would stop at an error window is not started**, should a corridor be unreadable for another reason. The
  answer is `CIVIL3D.SAVE_FAILED`, "it was not tried", with what to do; a write without a save has `saveWarning`. It says
  not to erase the corridor: after a failed save that also took its alignment, profile, assembly and sample lines.
- **A call no longer waits for a save that a window holds.** The server looks every 30 seconds during a save and stops
  waiting when the same window has held it for three looks (outcome unknown). Calls behind it are refused after 30 seconds
  with the window's text instead of waiting their full time.
- **A write that never ends leaves a trace.** The plugin keeps a small file with the stage a write is in; when Civil 3D is
  ended meanwhile, the next start puts it into the journal as `CIVIL3D.PROCESS_ENDED`.
- **A profile changed and its corridor rebuilt in one script** built a corridor of the same session with the old heights. Such
  a script gets the note `corridor-rebuild-after-profile-change`: rebuild in the next call.
- **`QTOUtility.GenerateXMLReport` is refused** in every call: it ended Civil 3D in every try, also without pay items.
- The usage guide says why a write after an IFC export is refused (the first export writes into the drawing) and what
  settles it.

**Evidence boundaries.** Live on 2025.2.6 ([record](docs/validation/left-over-objects-24d675b-2026-12-25.md)): every fault
repeated with `54d790d`; the cause shown outside the plugin by playing its steps one by one; with the fixed build a new
corridor saved in 6 of 6 runs, no crash when Civil 3D was closed, and the other points above as described. The old heights
come from Civil 3D itself. Not known: whether the crashes of the large model that led to the hold had the same cause.

## 2026-12-25 · The collection is also held in a drawing without an automatic corridor

The entry below held it only where a corridor rebuilds automatically. The same night another Civil 3D ended in the same
function and at the same place in .NET without one: a script had imported three Subassembly Composer parts and set
their parameters, had ended, and the drawing was saved.

- **One subassembly in the drawing is enough now.** The plugin holds the collection at the end of every script that can
  write in a drawing with a subassembly or an automatic corridor.
- Part `hold` of `scripts/live-checks/automatic-corridors.mjs` expects that.

**Evidence boundaries.** The function and the place of that crash were read from the Windows event log; how it came about is
reported from that work. Live on 2025.2.6 with server and plugin `54d790d`
([record](docs/validation/collection-hold-subassemblies-54d790d-2026-12-25.md)): held from the first subassembly on, without an
automatic corridor; 16 more writes on copies of the large model without a crash; the smoke test. Not known: whether the
hold prevents this crash, which was seen once and not repeated.

## 2026-12-25 · The plugin holds the garbage collection after every write

Follows the entry below. There six recipes held the collection at their end and own code had to do it itself, although
nine calls in ten carry own code.

- **The plugin does it now** (feature `collectionHold`), after every script that can write, in a drawing with a corridor
  that rebuilds automatically; also after a preview and a failed script. The six recipes no longer do, and
  `garbageCollectionHeld` is gone from their results.
- **It looks at the memory first.** `GC.TryStartNoGCRegion` does not refuse cleanly: asked for more than there was, .NET
  8.0.34 took all the memory the computer had left, said no and gave it back only later. The recipes had no
  such check. With less than 2.5 GB left nothing is held and the receipt says `garbageCollectionHeld: false`.
- The journal notes for every write whether the collection was held.
- `scripts/live-checks/automatic-corridors.mjs` has a new part `hold` for the plugin.

**Evidence boundaries.** Live on 2025.2.6 with server and plugin `3680de4`
([record](docs/validation/collection-hold-3680de4-2026-12-25.md)): held after own code that wrote, was previewed or failed, not
after a query or without an automatic corridor; 32 writes on copies of a large model in 4 new sessions without a crash;
the smoke test. Offline only: a computer short of memory, and the memory behaviour of .NET in a small program of its own.
Not covered: a drawing without an automatic corridor, where a crash of the same kind was reported the same night after a
script had set subassembly parameters, and a rebuild that the script itself calls. Not known: other models, long
sessions, the time after an Undo.

## 2026-12-25 · What a month of daily work asked for, and corridors rebuilt after a write

Found by reading the logs of daily work: about nine calls in ten carried their own C#, few sessions searched the
catalogue, and own scripts failed several times as often as recipes.

- **Three new recipes** for what was written by hand most often. `hatch_inventory` lists hatches with their areas by
  layer, `corridor_surface_boundaries` reads the boundaries and masks of corridor surfaces, and
  `set_corridor_transitions` adds, replaces or removes one transition set and leaves the others as they were.
- **A recipe is named next to a script that does its work.** `recipeHint` comes beside the result of an own script,
  at most once in two hours for a recipe. It refuses nothing.
- **Civil 3D could crash after a write that builds a corridor.** Once the script has ended it rebuilds other
  corridors that are set to rebuild automatically, and in a large model about one such write in four ended or hung
  it, when .NET collected garbage meanwhile. The five recipes that build a corridor and
  `edit_design_profile_pvis` now hold the collection at their end (`garbageCollectionHeld`). The guide topic
  `corridors` gives the lines for own code.
- **`rebuild_corridors` with `buildAnew` stopped** on a corridor whose regions are not listed by station. It goes
  through now.
- `saved_drawing_readback` and `pipe_network_qc` no longer break off on a property that Civil 3D cannot give; they name it.
- **Errors say more.** A member that does not exist is answered with the derived types that have it or with the members
  there are; four messages of Civil 3D that lead the wrong way get a hint; a read with `drawingFile` that was refused
  because of another active drawing says how to go on. `Scale2d` and `Scale3d` can be returned.
- `scripts/live-checks/field-log-gaps.mjs` and `automatic-corridors.mjs` repeat the checks on a generated drawing.

**Evidence boundaries.** Live on 2025.2.6 with plugin `7e9dab7`
([record](docs/validation/daily-work-recipes-6563254-2026-12-25.md)): the new recipes on a generated drawing and on copies of
designed drawings, `buildAnew`, and 64 writes without a crash with the collection held, against 7 of 26 without. Offline
only: everything in the plugin (the hints for missing members, `Scale2d` and `Scale3d`, an API note for `Corridor.Rebuild`),
which needs a new plugin on the machine, and the guarded reads on data that Civil 3D cannot give. Not known: whether
assistants use recipes more often because of the new line.

## 2026-12-24 · Corridors whose subassembly files are missing

Found on a copy of a real street model that was opened where its Subassembly Composer packages could not be
reached. Server side only.

- **Civil 3D empties such a corridor without a word.** When it cannot find the file of a subassembly, the first
  rebuild after any change leaves that subassembly without points, links and shapes along the whole baseline: no
  dialog, no error, and the corridor is marked up to date. A rebuild without a change leaves it as it is.
  `rebuild_corridors`, `set_corridor_region_frequency`, `add_sample_line_stations_to_corridor` and, for a
  corridor that is rebuilt automatically, `edit_design_profile_pvis` now refuse before anything changes and name
  the files; `allowMissingSubassemblyFiles` goes on anyway. `set_corridor_region_targets` always refuses, because
  Civil 3D does not even list the targets of such a subassembly. Parts of offset assemblies count as well.
- **The reads name the files:** `missingSubassemblyFiles` in `corridor_summary`, `corridor_region_inventory`,
  `corridor_target_audit` (also as a status, because "no targets" would be wrong), `road_context` and
  `assembly_inventory`.
- **`corridor_section_check` finds sections built so earlier** (`subassembliesWithoutGeometry`), and
  `rebuild_corridors` repairs them with the new `buildAnew` once the file is back. A plain rebuild does not.
- **`corridor_section_check` looks for short links only when asked** (`shortLinkCodes` or `minLinkLength`). The
  old default, every coded link under 0.30, gave more than 100 000 findings on that model, where kerbs and
  pavement edges are made of short links. This is a changed default. Without any check asked for, `coverage` stands
  for the sections read, no longer "unknown", and `coverageNote` says that no code was checked.
- **A page that was cut to fit the reply goes on where it was cut.** The next offset of `corridor_target_audit`,
  `corridor_transition_audit`, `corridor_section_check`, `change_impact`, `compare_profile_to_surface`,
  `compare_with_template` and `as_built_check` counted the rows the recipe had read, not the ones delivered, and
  so jumped over the rest.
- The guide topic `corridors` has the rule and what to do after an undone corridor write.
- `scripts/live-checks/real-model-checks.mjs` runs the read recipes on a copy of any model and works the numbers
  out a second way; `missing-subassembly-files.mjs` repeats the finding on a generated drawing; the group
  `afterundo` of `corridor-target-kinds.mjs` compares the next rebuild after an Undo or a preview.

**Evidence boundaries.** Live on 2025.2.6 ([record](docs/validation/missing-subassembly-files-b84a46a-2026-12-24.md)): the
emptied corridor, the refusals, the reads and the repair on a generated drawing with a stock package whose file
was moved away; the read recipes on a copy of a designed street model. Offline: every page kind that a cut
shortens, refusals and overrides in fixtures. Not tried: `buildAnew` in a region with assigned targets or on a
designed model, a missing DLL of a .NET subassembly, a network drive that really drops out; the refusal of
`add_sample_line_stations_to_corridor` is proven offline only.

## 2026-12-24 · A changed surface is not undone, and empty surfaces are not walked over

- **`undoWriteId` refuses a write that changed an existing surface**, and every write below it. Civil 3D 2025.2.6
  ended each time such a change was undone in one drawing, also with its own command and `U` and without this
  plugin; in another drawing `U` ran without a message and left some changes that a script had made. The receipt of
  such a write has `undoWarning`, `lastWrite` in `status` says why it is not undoable, and the hint no longer sends
  the user to Undo there. This holds until the drawing is closed, also after other work. A new or an erased surface,
  and one that only follows a change of its corridor or feature line, are undone as before.
  See [Undoing the last write](docs/WRITE_SAFETY.md#undoing-the-last-write).
- **The script guard refuses a script that takes a surface's triangles and nowhere asks whether there are any.**
  Walking over the triangles of an empty surface ends Civil 3D; reading their `Count` first does not
  ([SECURITY.md](docs/SECURITY.md)). It would have caught the fault of `export_landxml` below.
- `delete_tin_surface_points` no longer calls its write an Undo step to rely on.
- `scripts/live-checks/surface-undo.mjs` and `empty-surface-reads.mjs` repeat both findings; `undo-leftovers.mjs`
  also covers surfaces that are used by, or follow, what a write changes.

**Evidence boundaries.** Live on 2025.2.6, with the crash also reproduced without this plugin
([record](docs/validation/surface-undo-4ae0818-2026-12-24.md)). Why `U` took script changes back in a drawing opened
later and not in the one Civil 3D was started with is not known; other kinds of surfaces than TIN surfaces were not
tried and are refused alike.

## 2026-12-24 · Corridor targets and design checks on the cases left out

Live checks of the corridor and profile recipes and of the check recipes of the same day (below) on what
they had left open, and the faults they showed. Server side only; no recipe's name, required parameter or default changed. The recipes that
read region targets now need a plugin with `drawingFile` (November 2026 or later).

- **`compare_with_template` could end Civil 3D.** Two reads do it on some old drawings: the grid
  component `GridAtHGP` of a profile view style (seen in a style made in 2003) and the block name of a
  block in a label style. Neither is read any more; `notCompared` names them.
- **`export_landxml` ended Civil 3D on an empty surface.** Walking through the triangles of a TIN surface
  that has none is an access violation there. The recipe now asks for the surface's statistics first and
  refuses it.
- **Wrong heights for an offset assembly.** `corridor_points_by_code`, `corridor_applied_section` and
  `road_section` gave its points the height above their own baseline (-0.07 in place of 102.07), because
  Civil 3D gives the XYZ of these points in the assembly's own system. They now give the drawing
  height, and `offsetAssemblyParts` says which parts these are and from which baseline their offsets
  count. `stakeout_points` says which feature lines of offset baselines it leaves out.
- **Targets of a corridor read from a file are unknown, not missing.** Civil 3D answers an empty list
  for every region of a corridor read with `drawingFile`, also when the open drawing has targets.
  `corridor_target_audit` now answers `unknownFromFile`, `corridor_region_inventory` and
  `corridor_summary` give no count, `road_context` and `change_impact` name the region as unread and
  are `partial`, and the two edge checks say why they cannot run. Step D4 of the smoke test follows.
- **`rereadTargets`** of `rebuild_corridors` moves the end of the region by up to 0.01 and back. Setting
  the curve rule to itself, as before, changed the spacing of a new corridor (23 sections became 30)
  and failed for one whose rule Civil 3D kept. A moved feature line, offset alignment or
  target profile is followed by a plain rebuild with `onlyOutOfDate: false`; a moved 3D polyline is not.
- **A rebuild that an earlier call left out.** `set_corridor_region_targets` and
  `set_corridor_region_frequency` with `rebuild: true` also rebuild when this call changes nothing but
  the corridor is out of date.
- **`export_landxml` and `export_alignment_axis`** failed for a drawing read with `drawingFile`; they
  work now.
- **`export_landxml`** no longer calls a vertical step of a surface profile (two PVIs at one station) a
  difference from the drawing; it counts the steps (`verticalSteps`, `highestVerticalStep`).
- **`compare_with_template`** names the object layer settings that it cannot read.
- **`corridor_target_audit`** projects old-style 2D polylines, too. `corridor_region_inventory` also
  gives `targetCurveOption` and `midOrdinateAlongTargetCurves`.
- **Live checks.** `corridor-target-kinds.mjs`, `large-design-checks.mjs`, `style-components.mjs` and
  `validate-landxml.ps1` (the official schema of an installed InfraWorks) in `scripts/live-checks`;
  `npm run test:skills` judges their C# bodies.

**Evidence boundaries.** Live on Civil 3D 2025.2.6 in generated drawings and, read from disk, the
tutorial drawings that Civil 3D installs: [record](docs/validation/corridor-and-design-cases-866794e-2026-12-24.md).
Not produced: superelevation from the wizard, which ended Civil 3D twice on our test alignment for a reason
not known; the undo of a data reference, which needs a data shortcut project. Office templates, real
surveys and project corridors were not used.

## 2026-12-24 · Corridor targets are really taken back

- **Civil 3D keeps some values** when a transaction is abandoned and after its own Undo: the targets of a corridor
  region, its two mid-ordinate distances, a sample line's `LockToStation` and the curve group names of alignment
  entities. The corridor looked as before, the next rebuild used the new target, and a save wrote it to the file.
  Previews and `undoWriteId` said that everything was taken back.
- **The plugin now sets them back itself** after a preview, a failed script and an Undo. The receipt has
  `valuesSetBack`; what could not be set back is in `notRestored`, with the value before and now, and
  `rolledBack` or `complete` is false. See [Values Civil 3D does not take back](docs/WRITE_SAFETY.md#values-civil-3d-does-not-take-back).
- **Surface recipes and empty surfaces.** `list_surfaces` failed as a whole when one TIN surface had no points
  yet, as in ten of Civil 3D's 161 tutorial drawings. It, `surface_definition_summary` and `earthwork_report` now
  say so for that surface. `create_tin_surface` can make an empty surface, and refuses points that make no triangle.
- `scripts/live-checks/undo-leftovers.mjs` takes one change after another back and says what is left.

**Evidence boundaries.** What Civil 3D keeps and that it is set back is proven live on 2025.2.6 for one region of a
small corridor ([record](docs/validation/kept-values-2e6cdaf-2026-12-24.md)); the surface recipes live on an empty
surface and two tutorial drawings. The time this takes in a drawing with many corridors was not measured.

## 2026-12-24 · Script guard: two reads that end Civil 3D

- **`Point.IsHidden`** of a subassembly's points closes Civil 3D 2025 when the subassembly is open for
  read ("eNotOpenForWrite"). A query that uses it is refused, like `SampleLineGroup.GetSectionSources()`.
- **`IsEditable` of a profile** ends Civil 3D with an access violation. Every call that reads it from a
  profile is refused; an alignment and a feature line have the same property and may have it read.
  `Feature.IsEditableFeature(id)` does the same with the id of a profile and is refused for every object.
- **In a write or a preview** `Point.IsHidden` and `GetSectionSources()` are now refused when the script
  opened their owner `ForRead`. Until now only a query was refused, and such a write could close Civil 3D.
- `scripts/live-checks/preview-survivors.mjs` reads single properties with `--member`, also through an
  object open for write (`--open write`), and can draw a feature line first (`--make featureLine`).

**Evidence boundaries.** That these reads end Civil 3D is proven live on 2025.2.6
([record](docs/validation/crashing-reads-222cbb4-2026-12-24.md)); the other properties of ten kinds of
objects were read without one that does. The refusals are proven live on `671b3ec` for a query, and for
`Point.IsHidden` in a preview ([record](docs/validation/script-guard-671b3ec-2026-12-24.md)); offline with 236
script shapes and every recipe, on Roslyn 4.12 and 4.0.1. `IsEditable` of a parcel segment and a survey
figure was not tried. Reads through reflection are not seen by the check.

## 2026-12-24 · Four recipes that check a design and hand it over

All four only read the drawing; server side only, the plugin does not change. No existing recipe
changed.

- **`superelevation_audit`.** The critical stations of an alignment with the slope of each lane and
  shoulder, the transitions between them with the station where a lane passes through level, and
  optional checks: steepest cross slope, length of flat stretches, slope of the pavement edge against
  the axis, and the resultant of cross slope and profile grade. Without limits it only lists. Every
  new alignment has superelevation entries with slope 0: the answer for these is `noSuperelevation`, and
  lanes that nobody set are named in `zeroSegments` and not checked.
- **`compare_with_template`.** Layers, text, dimension and line styles, Civil 3D styles, label
  styles, object layers and units of the drawing against a template or any other DWG, which is read
  from disk and never opened. It lists what differs with both values, what the template does not
  know (for a layer also how many objects lie on it) and what is missing. Style families without
  display components are compared by name only.
- **`as_built_check`.** Surveyed points (AutoCAD points, blocks with attributes, xrefs, a separate
  survey DWG, COGO points) against a design surface: height deviations with tolerances, outliers
  apart, statistics by code, layer or station range, and optionally the offset of an edge from its
  alignment. The tolerances are inputs; none is built in.
- **`export_landxml`.** Chosen alignments (lines, arcs, spirals, station equations), their profiles,
  TIN surfaces and COGO point groups as a LandXML 1.2 file, because the .NET API can only import
  LandXML. The written numbers are compared with the drawing at each element, the file is read back,
  and an existing file stays unless replacing it is asked for. Superelevation, corridors and cross
  sections are not in the file. Inside a spiral of an offset alignment Civil 3D counts the stations in
  proportion to the parent spiral, so a station lies a little further along the written curve;
  `spiralStationShift` gives the largest shift.
- **Live check.** `scripts/live-checks/design-checks.mjs` runs the four recipes on the throwaway
  smoke drawing against values that it works out itself. `npm run test:skills` now also judges its
  scripts with the write guard, as it does for `write-guard-and-plot.mjs`.

**Evidence boundaries.** Offline: all recipes compile against the Civil 3D 2025 metadata and pass the
write guard on Roslyn 4.12 and 4.0.1; the new ones ran on stand-in objects with known answers. The
LandXML elements follow the published schema documentation; the file was not validated against the
official schema file. Live on `eec4fd4` ([record](docs/validation/design-checks-eec4fd4-2026-12-24.md)):
all 25 cases on Civil 3D 2025.2.6, after three runs whose failures changed the recipes and the script.
Slopes are ratios and equal to those of built corridor lanes; planted deviations and differences were
found; the plan and profile in the file agree with the drawing and Civil 3D imported the surface
unchanged. **Unverified**: superelevation from the wizard and divided roads, office templates and project
surveys, the import of alignments, and other software.

## 2026-12-24 · Write guard: settings that Civil 3D keeps after a preview

- **Refused in a preview.** A new value of `MODAlongCurves` or `MODAlongTargetCurves` of a corridor
  region, `LockToStation` of a sample line, and `CurveGroupIndex` or `CurveGroupSubEntityIndex` of an
  alignment's entities stays in the open drawing after the preview is taken back, also when the object
  was open for write. The receipt said it was rolled back, and the next save would have written it.
  A preview that sets one of them is now refused before it runs, with the setting's name and line.
- A script that also makes Civil 3D objects may be setting the value of a new one, which the rollback
  removes: it runs, with the new note `preview-kept-setting`.
- A write may set them as before. One that fails afterwards leaves the new value in the open drawing.
- `set_corridor_region_frequency` already refused a preview when run by name; its code sent as a
  script is now refused in a preview as well. The offline check judges a recipe with `no_preview` as a write.

**Evidence boundaries.** That the settings stay is proven live on Civil 3D 2025.2.6
([record](docs/validation/preview-leftovers-55a73fb-2026-12-24.md)), for lines and arcs of an alignment;
spirals and sub-entities are included because they have the same settings. The refusal is
proven live on `1da4411` for `MODAlongCurves` ([record](docs/validation/write-guard-1da4411-2026-12-24.md)),
and that another setting of the same region is taken back; for the other four it is offline only. Offline: 227 script shapes (220 before) on Roslyn 4.12 and 4.0.1, and every recipe.

## 2026-12-24 · Live checks: a loading Civil 3D, what previews and file reads leave behind

- **Smoke test.** With `--start-civil` the run stopped at its first read when Civil 3D had registered the plugin but
  was still loading ("The modal command did not start within 15 seconds"; three of three starts in
  one night). That read, whose script did not run, is now asked again every 5 seconds, for at most
  `--wait-minutes`. No other call is repeated, and a run on an open Civil 3D (`--port`) stops as
  before.
- **What stays after a preview.** `scripts/live-checks/preview-survivors.mjs` changes the simple properties
  of twelve kinds of Civil 3D objects in previews and reports what is still changed afterwards. With
  `--reads yes` it only reads them, one property per query, to find one that ends Civil 3D.
- **What a file read leaves behind.** `scripts/live-checks/file-read-leftovers.mjs` reads the open drawing
  and the saved file and asks .NET to clean up after each kind of read, so that an object left behind
  shows at once.

**Evidence boundaries.** Live on Civil 3D 2025.2.6
([record](docs/validation/preview-leftovers-55a73fb-2026-12-24.md)): five properties stay in the open
drawing after a preview, also when their owner was open for write: `MODAlongCurves` and
`MODAlongTargetCurves` of a corridor region, `LockToStation` of a sample line, `CurveGroupIndex` and
`CurveGroupSubEntityIndex` of an alignment's entities. Nothing refused them at that time. Eight other
kinds kept nothing. The subassembly could not be scanned: reading its properties one after
another through reflection ended Civil 3D twice, and which one does it is not known. The recipes that read
subassemblies are not affected as far as their live tests go. The file reads left nothing behind. The
waiting of the smoke test was needed and worked in one of three real starts. No change of the server, the
plugin or a recipe.

## 2026-12-24 · Editing design profiles, corridor targets and frequency

- **`edit_design_profile_pvis` (write).** Raises, moves, adds and removes the PVIs of an existing
  design profile and sets its curves by length or by K, or takes a complete new layout. The profile
  object stays, with its handle, labels, views and corridors. The whole layout is checked first. A
  probe in Civil 3D had shown three things that happen without an error: a PVI added inside a
  vertical curve is not added, a PVI moved past its neighbour changes the order, and a K value set
  on a curve defined by length does not change what the curve keeps. The recipe takes affected
  curves out first, makes them again, and reads every PVI, curve and height back.
- **`compare_profile_to_surface` (read).** A design profile against a TIN surface, also at offsets
  from the axis, or against a ground profile: fill and cut stretches, where they change, the largest
  differences and stretches without ground data.
- **`set_corridor_region_targets` (write).** Replaces, adds, removes or clears the target objects of
  one target slot in chosen regions. Every other slot has to read back unchanged.
- **`set_corridor_region_frequency` (write).** Assembly spacing, curve rule and sections at geometry
  points of chosen regions. Two live findings shaped it. A corridor made in the session shows a
  curve rule and mid-ordinate distance that its file does not hold, so a given rule is written also
  when it already reads so. And a mid-ordinate distance set in a preview stays in the open drawing
  after the preview is taken back, so the recipe has `checkOnly` and refuses `preview`.
- **Recipes can refuse a preview.** A write recipe may state in `no_preview` why it cannot be
  previewed and what to use instead; the server then refuses `preview` for a run by name.
- **`corridor_elevation_check` (read).** The built height of a coded edge against its elevation
  target at every built station; finds sections that still hold the height of a target that moved.
- **Existing recipes.** `corridor_region_inventory` reports `ZERO_LENGTH_REGION` and
  `DUPLICATE_BASELINE`. `corridor_target_audit` can project offset and elevation targets onto the
  baseline (`projectTargets`, off by default) and warns about a target that is listed twice or does
  not reach the region. `rebuild_corridors` has `rereadTargets` (off by default): after a script had
  moved a target line, Civil 3D kept the corridor marked up to date and a rebuild changed nothing.
  With it the recipe sets each region's curve rule to itself first, and the rebuild follows the line.
  The recipes that match codes without case (`corridor_points_by_code`,
  `corridor_applied_section`, `corridor_section_check`, `road_section`, `corridor_offset_check`)
  name the labels they took together in `mergedCodes`. No name, required parameter or default of an
  existing recipe changed.

**Evidence boundaries.** Offline: every recipe compiles against the Civil 3D 2025 metadata and
passes the write guard as the call it is sent as; the edits, refusals, readbacks and findings run on
test doubles, 661 random profile edits among them. Live on `310517e`, Civil 3D 2025.2.6
([record](docs/validation/profile-and-region-edits-310517e-2026-12-24.md)): 43 checks passed, none
failed. Two runs before it had failed 6 and 2 checks and changed the recipes: a rebuild that did not
follow a moved target, the mid-ordinate distance that outlives a preview, clearing a target slot, and
a projection that stopped short. Offline only: these recipes under the newest write guard (the plugin
of the last run did not have it), `mergedCodes` and the finding about a target listed twice. Not tried
live: feature lines, surfaces, alignments and profiles as targets, offset baselines, spirals, the undo
of these writes, and any project corridor.

## 2026-12-24 · The window that blocks Civil 3D, undo of the last write

- **What Civil 3D waits for.** A dialog or an unfinished command in Civil 3D stops every call, and
  the reply said only that Civil 3D was busy. The plugin now finds the window that has locked Civil
  3D's main window and reads its title, text and buttons, on its own threads, so it works while the
  main thread stands still (`HostWindows.cs`, `DialogTextReader.cs`). The refusal after 15 seconds
  names it, or the active command; `status` shows `blockingWindow` and `notResponding` with a warning;
  a call that gets no answer in time adds it to its message. Nothing is ever pressed: the answer is the user's.
  Details: [docs/ERRORS.md](docs/ERRORS.md#a-call-that-cannot-start).
- **Undo of the last write.** `civil3d_execute` takes `undoWriteId` instead of a script and takes back
  that write with Civil 3D's own Undo. The plugin follows the drawing after each write and refuses
  (`CIVIL3D.UNDO_REFUSED`) as soon as another command, a palette or anything else changed it
  (`UndoLedger.cs`, `UndoWatch.cs`). Afterwards it compares the drawing with what the write had left,
  and a step that was not the write is put back with `REDO`; an object that something else changed
  just after the write does not count as a sign of it. Every committed write now has a `writeId`
  in its receipt and in the journal. Details:
  [docs/WRITE_SAFETY.md](docs/WRITE_SAFETY.md#undoing-the-last-write).
- New live check `scripts/live-checks/blocking-window-and-undo.mjs`. New plugin features
  `blockingWindow` and `undoWrite`; the server refuses `undoWriteId` for an older plugin.

**Evidence boundaries.** Live on `2d12926`, Civil 3D 2025.2.6 ([record](docs/validation/blocking-window-undo-2d12926-2026-12-24.md)):
the smoke test (60 passed, the known X4 warning), the undo with added, changed and erased objects, a
saved write, a new alignment, a changed profile height, and with zooms, a renamed block, a changed
setting or a foreign command in between (16 of 16), and dialogs of AutoCAD, of Civil 3D and of a
script as well as an unfinished command (11 of 11). Offline only: the case that Windows reports Civil
3D as not responding, objects that something else changes just after the write, and this change
together with the write guard below. Not tried: the undo of large corridor writes and of data
shortcuts.

## 2026-12-24 · Write guard: objects a function hands out, jumps, ids read twice

- **Objects handed out with `yield return`.** `foreach (var p in Profiles()) p.PVIs.AddPVI(...)`,
  where `Profiles` opens them for read and returns them one by one, passed without a refusal or a
  note. It is now judged like a function that returns a list.
- **Smaller gaps, each now with the note `preview-open-mode`:** a `goto` that jumps over the
  upgrade, `Current` of an enumerator after another `MoveNext`, an id from a function or an
  expression that can give another one each time (`Next()`, `ids[i++]`, `queue.Dequeue()`), and an
  upgrade in an `Aggregate` without a start value, which never sees the first item as its second
  argument.
- **Refused by mistake.** An object opened for read and once more for write, by an id read from the
  same list in another way (`line.GetProfileIds()[0]`, then a loop over `line.GetProfileIds()`), was
  refused; now it gets the note. `Enumerable.Reverse(items)` no longer counts as a change of `items`.
- **Live check.** `scripts/live-checks/write-guard-and-plot.mjs` has two more cases: G2e, objects
  handed out for read, must be refused; G4e, the same for write, must run and leave nothing.

**Evidence boundaries.** Live on `e7e2940`, Civil 3D 2025.2.6
([record](docs/validation/write-guard-e7e2940-2026-12-24.md)): the smoke test (60 passed, the known
X4 warning) and all 23 cases of the write guard check, G2e and G4e among them. The smaller gaps are
proven offline only. Offline: 220 script shapes (208 before) on Roslyn 4.12 and 4.0.1, and all 70
recipes. The random-script tool now also writes functions that hand out objects and ids:
of 330 such scripts the guard before this change let 50 wrong changes through and refused 66 right
ones; with it, 990 of this kind and 1980 of the others showed neither. About a third got a note
although nothing was wrong.

## 2026-12-23 · Write guard: every call of a function, filtered lists, reused variables

- **Known gaps closed.** The guard of 2026-12-21 took a list as upgraded as a whole when it was
  filtered (`OfType`) or mapped to other objects (`Select`) before the upgrade, and a function that
  changes an object as right when any one of its calls came after the upgrade (`Cut(); Up(); Cut();`).
  Both ran in a preview without the note. The guard now looks at a change once for each way its
  function is called, with what is handed over there, and keeps apart which items a list surely
  holds. A certain mistake in one of the calls is refused, an unclear one gets the note
  `preview-open-mode`.
- **Refused by mistake.** Some right scripts were refused: a function that upgrades again after its
  own change, a function passed on by its name (`ForEach(Cut)`), a delegate that is stored before
  the upgrade and run after it, `Array.ForEach`. They run now.
- **More shapes.** Also covered: items put into or taken out of a list around the upgrade, one part
  of a tuple, a variable or parameter that is set to another object, an object opened twice by the
  same id, a downgrade in an earlier round of a loop, an argument that changes what the call then
  upgrades, functions with `yield`, extension functions. Further, functions that call themselves,
  variables that change places (`(p, q) = (q, p)`) or are set through `ref` and `out`, functions
  handed to a function of the script or kept for later, a list known under two names or kept in a
  dictionary, two lists handed to one function, fields of classes the script declares, a downgrade
  of an object that cannot be told, list operations that take several lists (`Zip`, `Concat`,
  `Join`) or write into one (`Array.Fill`), and an argument or the called function itself setting
  the variable the call upgrades (`Up(p, p = other)`, or `p = other` in `Up`).
- **Classes in a script.** Accessors, operators, constructors and the methods that only the
  framework calls (`Dispose`, `Compare` for a sort) run where their name does not stand. When such a
  member changes more than its own variables, nothing in that script counts as surely upgraded: a
  change gets the note instead of passing without one. An upgrade through a field, in a method of
  its class, leaves the same doubt; a right script was refused before.
- **The live check's scripts are tested offline too.** `npm run test:skills` judges every script of
  `scripts/live-checks/write-guard-and-plot.mjs` the way the live run expects it.

**Evidence boundaries.** Live on `97ef1c4` and `bbe6760`, Civil 3D 2025.2.6
([record](docs/validation/write-guard-bbe6760-2026-12-24.md)), and before on `1226934`
([record](docs/validation/write-guard-1226934-2026-12-23.md)): the smoke test (60 passed, the known
X4 warning) and all 21 cases of `scripts/live-checks/write-guard-and-plot.mjs`, among them the two
new ones: the function called before and after the upgrade is refused (G2d), the right script with
functions runs and leaves nothing (G4d). A build in between, `acd2cfe`, failed G2d live although
every offline check had passed: a function named `Add` got a note instead of a refusal, and the
change stayed in the drawing. Arguments and called functions that set the upgraded variable, the
parts of tuples and the classes in a script are proven offline only.

Offline: 208 script shapes (83 before), each as query, preview and write, against the Civil 3D 2025
metadata, and all 70 recipes, on Roslyn 4.12 and 4.0.1. A throwaway tool, not part of the
repository, also made random scripts, really ran them on stand-in types that record whether an
object was open for write, and compared that with the verdict of the guard. It found many of the
shapes above; nine came from the review of the pull request. On the finished code, 3300 such scripts
showed no wrong change that passed without a refusal or a note, and no right one that was refused;
about a third got a note although nothing was wrong with them. Such a run covers only the kinds
of script the tool can write. The guard stays a check of the script's text, not a proof. A
function with `yield return` that hands the object out, a `goto` over the upgrade and an `Aggregate`
without a start value still passed without a note; see the entry above.

## 2026-12-21 · Write guard for queries and previews, readiness for .NET 10

- **What a call may not change.** A query and a preview take changes back by abandoning the
  transaction, and some changes do not belong to it. The plugin now refuses them before the script
  runs (`CIVIL3D.SANDBOX_VIOLATION` with the member and the line): in a query every change of Civil
  3D data; in a query or a preview an object opened for write or upgraded in an open/close
  transaction of the script's own, and a save; in every call a change through a Civil object that
  was opened `ForRead` and not made writable before it, and a commit of the call's own transaction.
  The check follows an object through variables, casts, lists, LINQ and the script's functions, and
  the order of upgrade and change (`CivilWriteGuard.cs`). Where it cannot tell the open mode a
  preview runs and carries the API note `preview-open-mode`. Details:
  [docs/SECURITY.md](docs/SECURITY.md#changes-a-call-may-not-make).
- **Optimized scripts.** Scripts were compiled as debug code, the default of the Roslyn scripting
  library. They are now compiled optimized; line numbers in errors stay.
- **Runtime in the status.** The plugin reports the .NET version it runs on; `status` shows
  `runtime` when it is not .NET 8. Autodesk moved Civil 3D 2025 to .NET 10 with the update 2025.2.7.
- **Checks.** Every recipe is checked against the guard as the kind of call it is sent as; none
  needed a change. CI runs the transport, plugin core and Roslyn tests on .NET 10 too. The single
  code check takes `--as query|preview|write`. New live check
  `scripts/live-checks/write-guard-and-plot.mjs`: what a query and a preview leave behind, long
  loops, and a plot of many sheets in one call.
- **The Roslyn of Civil 3D.** The live check showed that Civil 3D 2025 loads its own Roslyn 4.0 (C#
  10) and the plugin runs on that, not on the 4.12 it ships with. The first candidate named newer
  syntax types there, and a preview slipped past the guard without a word. The plugin no longer names
  them, a check that breaks off is reported with the API note `write-guard-incomplete`, and CI
  compiles the recipes and runs the script tests on 4.0.1 as well (`Directory.Build.props`,
  `-p:RoslynVersion=4.0.1`).

The reasons come from [michaelwachter20/Civil3d-MCP-Unified](https://github.com/michaelwachter20/Civil3d-MCP-Unified)
(MIT, reviewed at `bcc5987`), which reports for Civil 3D 2027 that grade points changed through a
profile open for read survived the rollback, that debug scripts crashed on .NET 10 in long loops,
and that plotting many sheets inside a write crashed. The implementation here is its own.

**Evidence boundaries.** Offline: 83 script shapes, each as query, preview and write, against the
Civil 3D 2025 metadata, and all 70 recipes, on Roslyn 4.12 and 4.0.1; the test suites on .NET 8.0.34
and 10.0.16. Live on 2025.2.6 with the smoke drawing
([record](docs/validation/write-guard-a696440-2026-12-22.md)): without the guard a grade point changed
through a profile open for read stayed after a query and after a preview that said `rolledBack: true`,
with the drawing not marked modified; with it every such script was refused and left nothing, a preview
through an object open for write was taken back, and a real write worked. The smoke test passed 60
cases with the known X4 warning. `plot_layouts_to_pdf` plotted ten sheets in one call, twice. Not
proven: the plugin in 2025.2.7 on .NET 10, and Civil objects other than profiles in the live check.
Known gap: when a list is filtered (`OfType`) or mapped to other objects (`Select`) before its items
are upgraded, the check takes every object of the list as upgraded, so a preview may lack the note.

## 2026-12-20 · Repository housekeeping

- Removed `deploy/Civil3dMcpPlugin.bundle/Contents/Windows/Civil3dMcpPlugin.deps.json` and
  `.runtimeconfig.json`. Nothing read them: the installer and the release package take these files
  from the plugin build, and only `deploy/Civil3dMcpPlugin.bundle/PackageContents.xml` is used.
- The development dependency `minimatch` (through `glob`) moved to 11.0.19 for a low-severity
  advisory (GHSA-3924-r96c-gp9w). The server's runtime packages, and so the release package, are
  unchanged.
- `PROJECT_STATUS.md` keeps the two newest live results; the earlier runs are referred to the change
  log and the validation records, with their open points listed.

**Evidence boundaries.** Offline: the Node and plugin test suites, the recipe compilation and the
release package build in CI. Nothing here changes what runs in Civil 3D or what the release package
holds, so no live test was needed and no new release package is published for it.

## 2026-12-19 · Corridor lessons from a street model, add-in check

Findings from building a residential street corridor through the MCP were worked in:

- **Guide topic `corridors`.** The corridor notes moved out of `civil` into their own topic, with
  new ones: remove baselines one at a time by name (removing the items of a list collected
  beforehand removed the wrong baseline); add regions in station order with shared boundaries
  copied exactly; edit, rebuild and save corridors in separate calls; rewrite a profile in one
  transaction; read region targets in the open drawing, not through `drawingFile`; read corridor
  surfaces in the call after a rebuild; take an edge from every point carrying a code, not from
  the first link; an add-in that reads the drawing in the background before large corridor writes;
  what helped after a crash left a save failing with `eFileAccessErr`.
- **`corridor_region_inventory`** reports two more findings: `REGION_ORDER` (a region listed before
  one that starts earlier on the same baseline; each row now has `listPosition`) and
  `INEXACT_BOUNDARY` (neighbours that meet within `gapTolerance` but not exactly, with the signed
  raw difference).
- **New recipe `loaded_addins`** (drawing, read): the .NET assemblies and ObjectARX modules loaded
  outside the installation and runtime folders, with entries flagged whose name or path contains
  given terms, and counts by kind and origin. The default terms (`groundforce`, `TerrainOpt` and
  the product name) flag Grading Optimization, which a live check found loaded as
  `groundforce2025.bundle`; the first guess at its file names had missed it.
- **Error hints.** `eAtMaxReaders` in any plugin error now gets a hint (profile rewrites point by
  point, background add-ins, do not resend). `CIVIL3D.SAVE_FAILED` with `eFileAccessErr` adds the
  steps that worked after a crash: close the dialog, AUDIT with fixing errors, save in Civil 3D,
  read the file back.

**Evidence boundaries.** Offline: compilation of both recipes against the Civil 3D 2025
assemblies, recipe, guide and error tests. Live ([record](docs/validation/corridor-lessons-1046bf9-2026-12-19.md),
generated smoke drawing, queries only): `loaded_addins` listed and flagged the loaded Grading
Optimization bundle and the MCP plugin by a custom term, and counted about 450 entries with the
installation folder; `corridor_region_inventory` returned `listPosition` on the one-region smoke
corridor. Not provoked: `REGION_ORDER` and `INEXACT_BOUNDARY` (needs several regions). The
findings behind the guide notes are reported from field use (one live recovery from a backup, one
AUDIT and save that worked), not reproduced here; the Grading Optimization link to `eAtMaxReaders`
and fatal errors was not tested in a controlled way.

## 2026-12-19 · Malformed requests to the plugin get a structured refusal

The plugin now answers a JSON-RPC request whose `method` is not a string, whose `params` is not an
object, or whose parameters have the wrong JSON type with `CIVIL3D.INVALID_INPUT`. Before, a
non-string method closed the connection without a reply, and a wrongly typed `code` or
`instanceId` was reported as a failed transaction. The session token is still checked before the
shape of `params`. The MCP server always sends a string method and object parameters, so its calls
are unchanged. Contributed in PR #62, which also adds regression tests for releasing an operation
gate lease twice and for a cancelled waiter.

**Evidence.** Offline only: the plugin core tests (four new cases), the Roslyn tests and the Node
plugin tests pass on Linux and in CI on Windows. No live Civil 3D test yet; only the handling of
malformed requests changed.

## 2026-12-18 · Setting-out intervals from the element start

`stakeout_points` with `roundStations: false` counted the interval points from the start of the
requested range when `startStation` cut into an element, so the same tangent gave other stations
for another range (for example 35, 55, 75 instead of 40, 60, 80 from a range start of 15). The
points now count from the element's own start (also for vertical curves) and the range only
filters them. Found by the automated review of PR #61 after its merge.

**Evidence.** Offline only: the recipe compiles against the Civil 3D 2025 assemblies and the
offline test scripts pass. The change is arithmetic on stations; no API call changed.


## 2026-12-18 · Setting-out points, moves in a preview, DBMOD in words

Field notes from setting-out lists and from design variants of a junction were worked in:

- **Preview and moves to another block.** A script that moved objects between model space and a
  layout with `BlockTableRecord.AssumeOwnershipOf` was reported to keep the move in the open
  drawing after a preview, while the receipt said `rolledBack: true` and the clean mark came back.
  The plugin's check after an abandoned transaction (a preview or a failed script) now also
  remembers the owner each existing object had when it was first opened for write
  (`ObjectOpenedForModify`) and counts an object that ends up with another owner. It is listed in
  `leftTypes` with ` (moved)` after its type, and the clean mark is not restored.
- **New recipe `stakeout_points`** (alignments, read): setting-out points along an alignment, or
  along a corridor feature line of the baseline that follows it, at separate intervals on
  tangents, curves, spirals and vertical curves, with the horizontal geometry points, the vertical
  key points (PVI, BVC, EVC, high or low point) and the superelevation critical stations. A
  feature line is split at real gaps (a break mark, a built station without a point, no region
  holding both points) instead of being joined across them; between corridor stations offset and
  elevation are interpolated and the place is computed from the baseline alignment. Output as
  rows, CSV text or a result file.
- **DBMOD in words.** `status` (`dbmodMeaning`) and the receipt (`dbmodBeforeMeaning`,
  `dbmodAfterMeaning`) name the bits of a DBMOD that is more than the object mark 1, for example
  `view` for 16 or `objects, view` for 17. A list of changed objects that is empty does not make
  the other bits go away.
- **A dialog that blocks every call.** The hint on `CIVIL3D.COMMAND_CONTEXT_TIMEOUT` now says that
  an open dialog, such as a security prompt about loading a file from an untrusted folder, stops
  every call until the user answers it. The `csharp` guide topic warns against queuing a load
  with `SendStringToExecute` that the user has not agreed to.

Not taken up: a Vehicle Tracking recipe (no public .NET API was found), annotation scales by
ratio (no recipe takes a scale name), and file deletion (already refused by the script guard).

`scripts/live-checks/stakeout-and-preview-move.mjs` runs both on the live smoke drawing: the recipe
against independent readings (alignment and profile, chord lengths on a test curve, the corridor's
built points) and a preview that moves a test line to paper space, compared with where the line is
afterwards.

**Evidence.** Offline: the plugin builds; the new recipe compiles against the Civil 3D 2025
assemblies; Node tests for the hint, the DBMOD wording in status and receipt, the guide sizes and
the documented counts pass. Live at `be07ea8` on the generated smoke drawing
([record](docs/validation/stakeout-preview-move-be07ea8-2026-12-18.md)): the smoke test passed
(60, 1 known warning, 0 failed) with the new owner check; the recipe matched independent reads
within 1 mm on the centreline with its profile, on a test curve and on the corridor's feature line
on both sides. The live run found a geometry point type without a name in the API (285, at the
middle of a curve); the recipe now calls it `MidCurve`, and uses the profile's end elevation up to
1 mm beyond the profile: both offline only. Not proven: the field case of a move that stays after a
preview did not happen with a single line moved to paper space, which came back; so the owner check
was seen not to raise a false alarm, but not seen to raise a real one. Superelevation points are
untested (none in the smoke drawing).

## 2026-12-13 · .NET 8 SDK pinned, solution file

`global.json` in the repository root pins the .NET 8 SDK (`8.0.100`, `rollForward:
latestFeature`), so `dotnet` inside the checkout uses the newest installed 8.0.x SDK even where a
.NET 10 SDK is installed and would otherwise be picked. `civil3d-mcp-roslyn.sln` (classic format)
lists the plugin and the five test projects, so `dotnet build civil3d-mcp-roslyn.sln` builds them
all and editors and C# language servers find the projects from the root. CI and the release
workflow already install 8.0.x and build single projects; they are unchanged.

**Evidence.** Offline only: in a Linux container with SDKs 8.0.428 and 10.0.405, `dotnet --version`
in the repository gives 8.0.428 (10.0.405 before), `dotnet build civil3d-mcp-roslyn.sln` (Debug and
Release, with `-p:EnableWindowsTargeting=true`) has no warning or error, and the offline test
scripts pass; csharp-ls 0.28.0 started in the root loads all six projects in about 5 seconds.
Read-only checks on two of the three Windows development PCs found SDK 8.0.428 next to 10.0.x and
no separate SDK install; the third PC was not reachable and is unverified. No plugin, server or
recipe code changed.

## 2026-12-13 · Milestone copies and keyed long writes in the guide

The `writing` topic now says that backup thinning deletes only the plugin's own unchanged copies,
so a named milestone copy kept in the same folder stays, and that only routine copies should not
be added by hand. It also recommends an `idempotencyKey` on long or timeout-prone writes, so that
`status` can report their outcome after a lost reply. The receipt paragraph now says correctly
that `drawing` appears when the written drawing is not the `expectedDrawing`.

**Evidence.** Offline only: usage-guide size and content tests. The thinning statement follows
`DrawingBackup.cs` (`RemoveCopy`) and the existing description in WRITE_SAFETY.md. No code changed.

## 2026-12-13 · Default write checks and reviewed recipes first, again

The shortened startup texts of the previous entries had left the write checks and the choice
between a recipe and new C# to the assistant. They are back in the working order, the
`civil3d_execute` and `civil3d_query` descriptions and the four task guides, with a lighter backup
rule: every write carries `requireClean: true` and, for a change to keep, `saveDrawing: true`;
`backup: true` is asked for on the first write to a drawing in a session and before a large or
risky change, not on each small write of a saved series. Where a reviewed recipe fits, it runs by
name; new C# is for what no recipe covers. The working order again says to read the `writing`
topic before the first write and the `errors` topic after an error or timeout. The
[validation index](docs/validation/README.md) maps the build ids of the generated-road records to
public commits.

**Evidence.** Offline only: the usage-guide tests check the restored rules in the instructions and
the tool description and keep the size limits (startup texts about 9.8 kB, instructions 1.4 kB).
No plugin or recipe code changed.

## 2026-12-13 · Check the destination after a drawing switch

The [20428f9 test](docs/validation/live-smoke-20428f9-2026-12-13.md)
passed 23/23 road controls. X4 first saw DBMOD 1 at script entry after a
cached 0 on the same drawing. The guide and `switch_drawing` recipe now
distinguish the source receipt, the destination snapshot and the check
inside a write. The plugin and recipe execution are unchanged.

**Evidence.** Both DWG hashes matched their pre-switch values on one
generated metric drawing and its copy in Civil 3D 2025.2.6. Offline
tests on both execution paths confirmed that `requireClean` and the
default clean check for `backup` refuse a write when the current flag
is 1 despite a cached 0. The cause and any in-memory changes remain
unverified. This run omitted earthwork.

## 2026-12-12 · Trace DBMOD around the generated drawing switch

The [test runner](docs/LIVE_SMOKE.md#reading-the-switch-diagnostics)
checks each switch source, samples the destination's cached status
around the existing X4 read, and records the modified flag at three
points in the script. It compares both DWG contents by SHA-256 as well
as file metadata. The extra checks introduce no drawing edits or saves.

**Evidence.** Offline simulation covers marks confined to each stage,
lost replies, stale identity, incomplete change lists, content changes
with unchanged metadata and missing digests. The C# script compiled
against the 2025 API. This trace has not run in Civil 3D. The earlier
X4 observations still have no established cause.

## 2026-12-12 · Live checks of generated roads and volumes on 174834f

[Three Windows tests](docs/validation/live-smoke-174834f-2026-12-12.md) passed all
23 road controls and twice all 29 controls with earthwork. R18 now verified
both unchanged lanes and retained the deliberate right-side deviation.
R19 returned only visible point entries while the built inventory found
links and shapes as well.

**Evidence.** Civil 3D 2025.2.6, one Hungarian metric setup. X4 reported
DBMOD 1 after each return to the main drawing. The earlier V2 and V3
failures did not recur. Their causes, the X4 trigger, project codes and
office templates remain unverified.

## 2026-12-12 · Resolve sample line styles by source type

`create_sample_lines` and `set_sample_line_group_sources` now check the
same source families, reject ambiguous source handles and verify the
applied sampling flag and any requested style ID. Use a code set style
for the corridor and a section style for its surface. Leave the style
empty for pipes and grading. The sampling-off path leaves the style alone.

**Evidence.** Offline tests cover the same name in both collections,
duplicate handles, unsupported assignments and simulated readback mismatch.
A named style on a real corridor source still needs local verification.

## 2026-12-12 · Choose a stock fixture consistently across installations

The Windows runner respects `--template` and prefers an exact folder
match to `--language` among multiple stock templates. With several
choices and no match it lists the folders for an explicit selection.
The [template guide](docs/TEMPLATES.md) covers project-specific checks.

**Evidence.** Offline tests cover both folder orders, no templates,
one language and ambiguous installations.

## 2026-12-12 · Identify model viewports in sheet templates

Sheet planning and group creation use `Layout.GetViewports()` to exclude
the paper viewport. An explicit `checkViewportHandle` in one named layout
chooses the dimensions to check when model windows differ. Civil still
receives the layout for production placement. Missing reference sections
or nonrectangular clips withhold a positive fit recommendation.

**Evidence.** Civil 3D 2025 API compilation and synthetic tests with
multiple viewports, clipped extents and incomplete sources. Template
viewport enumeration and actual placement await a local check.

## 2026-12-12 · Discover survey descriptions on COGO points

`list_cogo_points` adds `view: "codes"`, literal `codes`, pages and handles.
`create_cogo_points` can explicitly apply the drawing's description keys
with `applyDescriptionKeys: true`. Raw and full descriptions are separate.
The default leaves the explicit pass off.

**Evidence.** Offline fixtures exercise exact groups and dispatch. Native
key matches, style overrides and layers still need the intended template.

## 2026-12-12 · Check identity when names or filenames coincide

Single-object reads by name prefer an exact spelling and accept a unique
case-insensitive fallback. An ambiguous lookup reports candidate handles.
`delete_tin_surface_points` can bind a write to both the exact name and
the `surfaceHandle` from a previous `listOnly` run. A new GIS axis export
checks the existing file's drawing path, alignment name and handle before
replacing it. Use a different `outputPath` when identity is uncertain.

**Evidence.** Offline tests cover duplicate and case-variant names on
synthetic objects, a simulated TIN deletion and actual file collisions
in a temporary directory. They do not establish which name collisions
Civil 3D allows.

## 2026-12-12 · Preserve GeoJSON field identity across templates

`draw_geojson_features` keeps case variants separate, assigns stable
property names across row order and field selection, reads layer inputs
independently and reports names that converge on a single CAD layer.
Review the returned mapping in a preview before reusing a property set.
Rejected ambiguous fields need an exact spelling. World files with a
decimal comma require `worldDecimalSeparator: ","` in
`insert_georeferenced_images`. The default remains a decimal point.

**Evidence.** Offline parsing tests cover different value types, field
order, punctuation, non-Latin text, layer collisions, long names and both
decimal separators. Native property sets and raster placement with these
inputs still require a local test.

## 2026-12-12 · Separate drawing units, plotted sizes and station display

The two template sheet recipes handle metre, international foot and US
survey foot models with 1 to 1 millimetre or inch paper. Give a verified
`paperMmPerUnit` for other setups and `bandMmPerUnit` when using bands
in a foot drawing. The fit report considers top and bottom bands in
each view. A null `fitsAll` means the fit could not be established.

`useCivilStationText` opts into Civil's formatted station in sample line
and group view names. Explicit `{km}` and `{m}` parts convert feet to
metric lengths. `plot_view_image` can list local plot options, locate
model space by type and take an explicit media name and file format.

**Evidence.** 2025 API compilation and synthetic tests cover conversions,
both band directions, display names and raster formats. Earlier live tests
used metric sheets. Other units and the new options await live testing.

## 2026-12-12 · Select styles and survey codes from the actual drawing

`road_design_readiness` lists 17 families with independent pages. It supports
explicit `requiredStyles` pairs. An inventory has `overallReady: null`.
Use `preset: "MT_2025"` to request the earlier Hungarian check. A name
unreadable because of a partial scan stays unresolved.

**Migration.** Supply `alignmentStyleName` and `alignmentLabelSetName` to
`create_alignment_from_polyline`, and `profileStyleName` and `profileViewStyleName`
to `create_surface_profile_view` alongside its existing label set and band set.
The generated smoke run checks the six fixture names at S2 and exercises
the public recipes at F3 and F4.

Both survey recipes accept a `codes` array of literal values. The breakline
recipe groups code values exactly by default. `exactCodes: false` restores
trimmed case-insensitive grouping. Coincident XYs can belong to distinct
strings. Check duplicate and height conflict counts in a preview.
Region inventory now includes logical target names alongside display text.

**Evidence.** All templates compiled against the 2025 API. Synthetic tests
covered custom and incomplete style collections, exact survey values,
coincident points and the smoke run. Native style enumeration, label and
band contents and the new survey grouping await live checks.

## 2026-12-12 · Read project point, link and shape codes without a fixed vocabulary

[Project code discovery](docs/CORRIDOR_CODES.md) separates visible style rules,
layout, surface inputs and observations on a main baseline. The catalogue
now contains 68 recipes. The server and plugin share the `corridorCodes`
feature for grouped observations and link-only measurement. Use `exactCodes`
to preserve case and spaces in follow-up queries. Keep the same method for
both archived section reads.

**Migration.** `corridor_section_check` now requires `overlapLinkCodes` to
enable an overlap check. Supply `["Top"]` explicitly where that code has the
intended meaning. Inspect `ruleCoverage`. A nonempty `shapeCodes` filter in
`corridor_points_by_code` now enables shape reads by itself.

**Offline evidence.** The 2025 API references compile all recipes. The MCP
road workflow reconciles 378 observations across 21 sections and checks 42
side measurements on a synthetic, multilingual assembly. A separate test checks
380 ordered pairs of replacement labels on fixed geometry. R19 exercises style
enumeration in the generated runner. These changes still need live verification.

## 2026-12-12 · Separate corridor freshness from rebuild participation

[Three Windows runs on d67e5bc](docs/validation/live-smoke-d67e5bc-2026-12-12.md)
exposed a misleading section comparison. Both `NeedsProcessing` switches must
be enabled for a region to participate. Check `IsOutOfDate` separately. The
section archive now uses v3. Comparisons explain how to handle older archives.
The section summary replaces `pendingRegions` with `rebuildDisabledStations`.
`road_locator` offers a unique nearby built key when projection differs by
roundoff, leaving the exact projected key intact.

The generated test checks the two stock lanes after W8 and W9 and derives
the labels from their upper links. It keeps compact write receipts on failure,
stops on an unconfirmed save, measures both TINs before V2, rereads the active
volume before V3 and records a second DBMOD observation after a dirty switch.
The save diagnostic avoids attributing every `eFileAccessErr` to another writer.

**Evidence.** The most complete Windows run passed 23/28 controls, including
the two planar volume balances. Separate diagnostics identified the Hungarian
labels and two incorrectly excluded sides. The fixes have offline tests with
the MCP tools, Roslyn, generated geometry, result files and injected failures.
A new live run is needed. The causes of V2, V3 and X4 remain open.

## 2026-12-12 · Let callers narrow discovery to reads or writes

`requiresWrite` is optional on catalogue lists and searches. It filters by
recipe metadata before scoring and paging, including partial results and the
first parameter card. Omitting it keeps the original mixed search order.

**Offline evidence.** The regression originally returned 66 recipes for a
read-only list. MCP tests check exact read and write partitions, combined
category filters, cursor mismatch, partial coverage and unfiltered results.
Real agents' use of this option remains unmeasured.

## 2026-12-12 · Add known earthwork quantities to the generated drawing

The optional `--earthwork` run adds a second plane, a volume TIN and two
closed squares. It checks source order, units, factors, current state, cut,
fill and explicit balances in the active drawing and its saved backup.
The two squares give 120 cut, 80 fill and −72 after factors.

**Offline evidence.** The 23 runner tests include independent integration
over 160 cells and eight cases with wrong answers. The test kit includes
the optional module. Native TIN calculations and file reads still need a
Windows run.

## 2026-12-12 · Package the live runner for a Windows test machine

`node scripts/package-release.mjs --include-smoke` adds the runner, its nine
C# bodies and the test instructions to a separate pre-release kit. The kit
uses the local server from the ZIP. Install the matching per-user plugin
for the test. Normal release contents are unchanged.

**Offline evidence.** The 57 packaging and runner tests include inventory,
hash checks, extraction and CLI startup outside a checkout. That last check
caught a CLI bug that required a live target even for `--help`. Running
against the Windows host remains unverified.

## 2026-12-12 · Report generated road coverage alongside the smoke result

The CLI, Markdown and JSON report show how many of 22 road controls passed.
Warnings, failed steps, skips and cases omitted for lack of features or
stock subassemblies have separate lists. The exit code stays compatible.

**Offline evidence.** The 21 runner tests include a complete simulation,
missing lanes, disabled files, an older plugin, a stopped run and injected
errors in measured values. The checks still need the Windows host.

## 2026-12-12 · Keep relevant recipes in partial search results

When no recipe covers the full question, strong matches on one fewer term
stay visible with a per-result term count. A weak parameter mention could
previously remove the recipe whose name matched the main task. Added Civil
vocabulary for survey, TIN and profile queries and distinguished Hungarian
terms for tangents and affected objects.

**Offline evidence.** The extra-parameter case previously omitted the named
recipe. MCP tests check partial counts across pages and views, exact names
and bilingual examples. Examples used for tuning cannot establish success
on new requests.

## 2026-12-12 · Select sample groups and page their lines independently

`section_inventory` accepts alignment and group handles, separate offsets
and limits, and reports unreadable line positions. Group-only reads skip
opening line objects. An agent can feed the group handle and exact station
keys into material selection and volume checks.

**Offline evidence.** The previous inventory could count a 51st group but
could not page to it. Tests now follow 51 groups and 255 lines, including a
missing line, plus separate and simultaneous reply cuts. R5 covers the final
line on the generated drawing. Native execution remains pending.

## 2026-12-12 · Put a concrete verification suggestion on each write card

Each of the 23 write cards now includes `verify_after`. For example, a profile
card points to the independent read that accepts the original PVI rows and
curve mode. The detailed notes are available when needed. Known recipes
still run directly.

**Offline evidence.** MCP tests cover search and get, check the references
against named reads and reject malformed hints. The hints do not run any
extra calls. Their effect on agent decisions in Civil 3D remains unmeasured.

## 2026-12-12 · Detect section movement in plan

`road_section` now matches direct links in world XY as well as offset and
elevation. The archive comparison includes each endpoint's plan distance.
An invalid or missing corridor reference leaves changes unresolved.

**Offline evidence.** A translation of (0.003, 0.004) previously appeared
unchanged. One of 202 observations now reports a shift at a tolerance of
0.0045, with zero slope change. Missing and invalid references both give
unknown coverage. Native XY checks remain pending.

## 2026-12-12 · Preserve raw station precision across reads

Cards mark 27 scalar and list inputs that also accept copied raw station keys.
The binder regenerates the same numeric literal as for a JSON number. Station
conversion, profile elevation and sample line inventory also return exact keys.

**Offline evidence.** The binder rejected a copied key before this change. Tests cover
exponents, long fractions, invalid labels and numeric overflow. The MCP workflow
reuses the .NET keys in a second query. Native endpoint checks remain pending.

## 2026-12-12 · Check compact table compatibility before compiling a recipe

Older plugins may provide the original `SaveTable` without its compact overload or the
public `ResultFilesEnabled` flag. The server now checks the `compactTables` feature for
named recipes using either, including calls that only return inline data.

**Offline evidence.** With only the older features the first quantity read reached a
loopback host before the fix. All four affected recipes now require the updated plugin.
Two-argument `SaveTable` calls remain available. Native mixed-version testing is pending.

## 2026-12-12 · Locate plausible road branches from XY

`road_locator` finds perpendicular feet on tangents and the near side of circular
arcs. It confirms signed offsets against `PointLocation` and keeps multiple visits to
one location. Main baseline uses include region GUIDs and adjacent built stations.
Unsupported geometry and missing sources make the scan incomplete.

**Offline evidence.** The 66 named recipes compile against 2025 references. Tests include
2000 circular controls, returning axes, different corridors of the same name, a shared
endpoint and a failed reverse check. The road workflow now starts at XY. Added live
smoke controls for the empty material list (R11a) and a known off-axis point (R12a).
Native projection and geometry access need the Windows run.

## 2026-12-12 · Separate quantity windows from ending-station sums

The former second snippet is now the named `material_list_inventory` query.
`material_quantity_report` returns a native increment sum within exact sample-line
boundaries separately from the original ending-station sum. Empty selections return
null totals. Incomplete evidence withholds the window. Summary, paging and archive
views make large lists accessible without repeating every detail in the reply.

**Offline evidence.** All 65 named recipes compile against 2025 references. Tests cover
missing, stale, moved and duplicate samples and delivery cuts. The MCP workflow reconciles
a four-interval quantity against the 101-row archive. The earlier live QTO record predates
these changes. Repeat it with this build to check native identities, increments and DBMOD.

## 2026-12-12 · Recognize more road engineering terms

The ranker recognizes engineering station notation, additional Hungarian compounds and
English terms for design changes. The QTO recipe is discoverable for existing sample-line
earthwork quantities. The similarly named `earthwork_report` is an inventory.

**Offline evidence.** The Node catalogue tests include direct names and examples of transitions,
crossfall, affected objects, region overlaps and QTO. These are development examples.
Selection by a real agent on an unfamiliar drawing remains unmeasured.

## 2026-12-12 · Reuse the search index for unchanged recipe files

The server rereads the catalogue on every call. It reuses parsing and term weights only
when the entire source text agrees. Only the last scan is retained. Searches distinguish
engineering abbreviations such as TIN and ETW from letters inside unrelated words.

**Offline evidence.** The server picked up an edit with the same byte count and file time,
a change from read to write, and removal. Mutating a returned recipe left later calls intact.
Repeated lookups and searches were faster in a local in-memory MCP test. Desktop latency remains
unmeasured.

## 2026-12-12 · Recheck a reviewed crossing plan before editing

`add_sample_line_stations_to_corridor` can select one baseline by GUID. Supply the optional
`expectedPlanKey` to compare all pages, source vertices, crossing results, nearby station matches
and affected regions inside the write transaction. A mismatch or incomplete check returns
`WRITE_REJECTED` before the corridor is opened for write. The two lists have separate page
counts because a crossing on a boundary can add a station to two regions.

**Offline evidence.** The two-drawing fixture caught changed vertices, missing data, a replacement
drawing, a shifted station, a region change beyond the first page and a different rebuild request.
The unchanged plan applied once. W0b tests preview, paging and rejection on a generated drawing.
Its runner was tested with doubles. Native projections and repeated DWG reads need live verification.

## 2026-12-12 · Check intended crossfall changes by station and side

`road_section` accepts independent reference spans on either side. Each span overrides a
constant at the actual built station. Adjacent spans must agree at the join. A gap without
a reference has its own count. Geometry can be complete even when design coverage is partial.
The archive comparison checks the full reference definition, including the curve type.

**Offline evidence.** All seven 2025 curve formulas were checked against 8414 signed controls.
Two designs reverse the expected judgement for three right-hand measurements in the 28-call
MCP road test. R16a adds a varying reference to the generated drawing smoke test. Its runner
was tested with simulated responses. Native Civil 3D reads remain unverified.

## 2026-12-12 · Exercise a road investigation through MCP and Roslyn

`npm run test:road` follows a kilometre of synthetic road through the TypeScript tools, loopback
transport, C# compilation, measurement and result paging. It checks transition controls, code
coverage, the first and last out-of-tolerance station, a repaired state, a stale build and a
replacement target with unchanged geometry. CI runs it alongside the plugin tests.

**Offline evidence.** The 26 calls passed on Linux with hu-HU. The named and compact views
agreed on all 84 points. Exactly three of 202 observations changed. The host objects, request
dispatcher and document state are doubles. Native Civil measurements and updates still need
the [live smoke test](docs/LIVE_SMOKE.md).

## 2026-12-12 · Sample the coverage of an offset target

`corridor_offset_check` relates a specific region's Offset slot to the
applied attachment offset and an optional edge code. It intersects station
normals with indexed line and circular geometry. Summaries distinguish
gaps, opposite-side intersections, multiple candidates, changes of assembly
and unknowns. Search retains both concepts in Hungarian target compounds.

**Offline** — Compiled against Civil 3D 2025 metadata. Tested 2000 generated
circular arcs, 10000 indexed crossings and complete recipe cases with 2D and
3D polylines, feature lines, compound alignments, shared boundaries, shifted
origins and stale targets.
**Unverified** — Native path extraction, applied offsets and how individual
subassemblies use configured targets. The check makes no selection claim.

## 2026-12-12 · Respect target selection property availability

The target audit and road context read the multiple-target choice only with
at least two IDs. They read the same-side option only on multi-ID Offset slots.
The option now participates in the assignment key. Re-capture older keys.
The audit can filter by baseline and region GUIDs and reports region-local
positions. Option failures leave ID coverage visible.

**Offline** — The previous audit failed with the documented exceptions on
empty and single-ID slots. Fixtures now cover those cases, multiple offset,
elevation and pipe targets, an unreadable option beyond the first page, two
same-name branches and a side change with identical assigned objects.
**Unverified** — Actual getter behavior and selection on a populated corridor.

## 2026-12-12 · Compare lane observations before and after an edit

Two independent `road_section` archives can be compared through the existing
result action. The plugin checks drawing identity and observation scope, pairs
raw stations and sides, and compares full-precision values. The default page
shows differences, unknowns and persistent design deviations. Summary counts
cover the paired pages even when the response is filtered.

**Offline** — The recipe found three deliberately flat right-side stations.
Their correction left 199 controls unchanged. Separate runs exercised an
unintended change on the left, a changed subassembly, shifted or removed
stations, tiny elevation changes, stale and incomplete reads. The file tests
verify both sources and pagination. Simulated smoke step R18 checks two
independent reads with an intentionally offset design reference.
**Unverified** — Native sample identity and before/after data in Civil 3D.

## 2026-12-12 · Reuse the compiled body of a named query

Different station numbers, handles, lists or tuple rows can share compiled C#.
Only named reads pass a hint. The audit keeps the literal source hash. Each
execution gets its own inputs and reads the drawing again. The server setting
`CIVIL3D_MCP_QUERY_CACHE=literal` provides a control for comparisons.

**Offline** — Compiled 36 parameterized queries against Civil 3D 2025 metadata.
Roslyn tests compare typed values and mutated arrays with literal results,
including escaped names, empty and populated tables, compile diagnostics,
read guards and a runtime failure. Dispatcher tests cover active and saved
reads and ignore the hint on writes.
**Unverified** — Performance, assembly loading and equality on live drawings.

## 2026-12-12 · Prepare the next Civil 3D run

The generated smoke test now checks the design parabola, station and offset grids,
the TIN plane, active and saved dependencies, assignment keys, the stock lane on
each side, and a deliberately different comparison target on the right. It also
checks rejection with a requested save, retained write status and snapshot pages.

**Offline** — The simulated run binds each named recipe with the real TypeScript
binder. Fifteen injected bad replies plus a changed file stamp and a lost page
exercise the new checks and stop rules.
**Unverified** — Every added case in a live Windows Civil 3D process.

## 2026-12-12 · Preserve dotted column names

Snapshot filters and selections parse a field path once and distinguish a literal
`[a.b]` column from a nested `a.b`, following the existing table summary.

**Offline** — Tested both names in the same row and a nested list selection on
both host doubles. **Unverified** — A running Civil 3D session.

## 2026-12-12 · Store detailed road measurements with a short summary

`road_samples`, `road_section` and `corridor_points_by_code` accept an optional
`archive` view. The summary distinguishes measured coverage from stored rows.
Point and section records keep the request index even when a station was missed.
Scripts can check `ResultFilesEnabled` and use `SaveTable(name, rows, compact: true)`.

**Offline** — All templates compile with the 2025 references. Recipe doubles check
one profile read per station, missed stations, repeated requests, both sides, failed
sections and deferred geometry. Plugin tests cover compact file and inline paths.
**Unverified** — Actual project scale, Civil values and local file performance.

## 2026-12-12 · Read selected rows of a previous output

`SaveTable` and eligible `fullResult` files carry a short-lived `resultRef`.
`civil3d_skills` can project and filter whole rows by original position without
restarting the script. Replies record the original drawing, call type and time.
The Codex connector's existing approval setting for this read-only tool applies.

**Offline** — MCP routing and both plugin test backends cover named columns,
numeric ranges, sparse pagination, overlapping projections, missing fields,
expired or changed files, a busy host and the absence of new transactions.
**Unverified** — A running Civil 3D session and saved drawing paths on Windows.

## 2026-12-12 · Batch alignment, profile and surface reads

`road_samples` evaluates station and offset grids, numeric stations after equations
or XY points. It resolves all candidate raw stations, leaves ambiguous selections
open, and reports axis levels separately from offset terrain measurements. View a
table, the incomplete rows, or per-column extremes and coverage over the full input.
An alignment inventory now includes raw range keys and station equation counts.

**Offline** — Compiled against Civil 3D 2025. Compared 72,300 station inversions with
a forward enumeration. Synthetic profiles and TIN surfaces covered unusable offsets,
missing points, ambiguous labels, stale sources, signed differences and pagination.
**Unverified** — Native station equations, branch choice in XY projection, references
and Civil elevation and grade values on real models.

## 2026-12-12 · Distinguish cold compilations from corrections

The benchmark counts recompilation after a failed compile within a logical operation.
V2 traces can label interleaved operations. Two successful cold reads can now pass on
the first try. A cache hit clears the outstanding failure without a compile. Aggregates
keep the earlier total-minus-one metric separate.

**Offline** — External and plugin trace fixtures cover interleaved reads, corrected
scripts, warm recovery, missing data and legacy event compatibility.
**Unverified** — A multi-step live benchmark with an independent engineering result.

## 2026-12-12 · Inspect the outcome of a keyed write

While busy, status passes on the current stage and elapsed times. With the original
instance and idempotency key it looks up one reservation without entering the Civil
queue. A fresh write ID links this observation to its receipt and journal. The key,
code and script result are excluded. Absence of an entry establishes no outcome.

**Offline** — Exercised blocked and completed calls, refused writes, save failure,
uncertain commit, duplicate requests and eviction in plugin tests. Verified routing
between two loopback instances and status delivery in both MCP views.
**Unverified** — A lost reply and subsequent reconciliation in running Civil 3D.

## 2026-12-12 · Verify a design profile independently

`profile_design_check` accepts the ordered inputs of the profile creation recipe.
It compares parent, PVI coordinates, curve extents and actual elevations against a
separate tangent and parabola calculation. It also supports exact comparison of
observed PVI fields and reports missing measurements separately. `list_profiles`
returns alignment handles and round-trip station strings.

**Offline** — Compiled against Civil 3D 2025. Compared 1000 generated elevations
with a quadratic Bézier construction and checked changed and incomplete reads,
including an incorrect elevation between unchanged intersections.
**Unverified** — Native PVI types and extents, DREFs, saved comparisons and station
equations. This read covers tangents and symmetric parabolas.

## 2026-12-12 · Estimate downstream effects before an edit

`change_impact` traces drawing-local links between selected handles, assemblies,
profiles, baseline sources, targets, corridor surfaces and optional TIN volume inputs.
It separates the schedulable local order from cycles and blocked consumers, flags
static and referenced inputs, and compares observed downstream relationships across
calls. This is a read. No procedure automatically applies the suggested order.

**Offline** — All 62 script templates compiled. Reachability, cycles and blocked
consumers agreed with an independent closure calculation on 250 generated graphs.
Synthetic corridor fixtures exercised target substitution, incomplete reads, references
and a concrete cycle. A 10,000-node chain ran without recursive traversal.
**Unverified** — Native links, offset and profile variants, real rebuild propagation.
The scope deliberately excludes indirect operations such as surface pastes, sample
sources and links in other drawings.

## 2026-12-12 · Separate transition configuration from measured changes

The read-only `corridor_transition_audit` reports transition sets in API order, incomplete
definitions, native values, nearby built controls and possible overlaps. Its interval sweep
compares matching side, parameter and subassembly labels. Two intervals meeting only at an
endpoint do not count as an overlap. No applied parameter collection is traversed.

**Offline** — Compiled against Civil 3D 2025. Synthetic fixtures check unset values, sides,
page limits, partial reads and the overlap count against an independent all-pairs scan.
**Unverified** — Native `getTransitions()` behavior and order, availability on references,
and which setting actually controls the model. Check Panorama and the applied geometry.

## 2026-12-12 · Measure crossfall by side and localize exceptions

`road_section` pairs project-selected point codes within one applied subassembly occurrence.
It checks direct segments by default, reports ties and can identify a caller-selected
chord. Measured outward slope and optional deviations in percentage points are separate.
Runs break at missed stations, changes of region, subassembly or evidence, and shared
boundaries. Detailed reads include the alignment display station, horizontal entity and
profile information, separating symmetric parabola PVIs from profile elevations.

**Offline** — Verified 1000 known grades and synthetic sections including a right-hand
six-point deviation, reversed links, duplicate codes and incomplete coverage. All 60
templates compiled with the 2025 API.
**Unverified** — Native results, project-specific code meanings, profile and station-equation
behavior, offset and complex assemblies. No design standard or automatic cause is inferred.

## 2026-12-12 · Map the dependencies of a bounded road section

The read-only `road_context` recipe relates a corridor, main and offset sources, regions,
assemblies, targets and output surfaces. It reports direct uses of the same assembly outside
the selected page. Closed bounds preserve both sides of a region boundary. The result names
the drawing and storage source and separates referenced object state from scan coverage.
Optional comparison keys detect changes in ordered target mappings, including equal-count
substitutions. A missing page or unreadable mapping remains unchecked.

**Offline** — Compiled all 59 C# templates against 2025 metadata. Synthetic fixtures checked
shared boundaries, feature lines, stale references, other assembly uses and changed targets.
The server checks for the drawing-file helper even when the recipe reads the active drawing.
**Unverified** — Every native read in the new recipe, real target selections and consistency
across a save, reopen or synchronization. A target key covers configuration only.

## 2026-12-12 · Preserve section boundaries and offer compact point tables

The applied-section and point-code reads accept a baseline GUID, retain every containing
region at a boundary and report the applied assembly separately. A crossing link has no
single outward grade. The point-code read pages whole requests (50 by default), with
named rows, a table or code coverage. Named reads with a serializer cut withhold the
incomplete geometry, preserving the original truncation report. A cut verification plan
keeps sample handles aligned with its rows. Free C# replies pass through unchanged.

**Offline** — Synthetic 21-section fixture, JSON characters measured before transport and
tokens estimated with `gpt-tokenizer` 3.4.0, `o200k_base`. Rows used 13,648 characters
(4,232 tokens), table 4,752 (2,017) and summary 850 (226). The summary omits geometry.
The host-free recipe suite verified codes, sides, shapes, ambiguous boundaries, error
isolation and station limits. Server tests included cuts within an item.
**Unverified** — These measurements on actual project drawings and live Civil geometry.

## 2026-12-12 · Check sample crossings in the corridor drawing

`add_sample_line_stations_to_corridor` returns the source group and drawing identity separately
from the target corridor. Its `stationPlan` carries a baseline GUID and exact raw station for each
discovered in-region crossing, including those already present. Pass this list directly to
`corridor_section_check` after rebuilding. `planOnly` allows planning and pagination without
calling AddStation. The write resolves the original baseline and region by GUID before applying.

**Offline** — Two drawing fixtures with a colliding handle, same-name baselines, a shared
endpoint and a pre-existing station passed planning, simulated addition, repetition and
independent section readback. The scripts compiled against the 2025 API.
**Unverified** — Native side-database access, post-rebuild GUID stability and real intersections.
The offset sign-change algorithm can miss tangencies and multiple crossings in a segment.

## 2026-12-12 · Separate attempted, resolved and evaluated sections

The `Road` script global indexes exact built stations once. A tie stays unresolved and a
raw key survives numeric display rounding. Catalogue scripts using it require the plugin's
`roadMath` feature. The server checks the template before substituting parameter strings.
The section check distinguishes eligibility, attempts, duplicates, unavailable assemblies,
read failures and rule coverage. Findings can be paged independently. A baseline-GUID plan
can select a set of crossings on different alignments.

**Offline** — Compared index results to 2000 full scans and exercised the helper in Roslyn.
With ten requests the complete recipe counted seven checks, two unbuilt stations and one
late failure. Other fixtures covered all four finding kinds, pages, cancellation and DREF
selection. Metadata compilation and both MCP tool paths passed.
**Unverified** — The new counts, plans and read paths on a live Civil 3D 2025 drawing.

## 2026-12-12 · Preserve mixed corridor branches and count beyond display limits

The summary and region inventory identify baseline sources by type and handle. The region scan
tracks the farthest covered end across nested regions and counts all findings. Assembly usage
counts every scanned region. A failed station read leaves the rebuild count unknown. The
fixed-primitive replacement checks direct alignment dependencies on main and offset baselines
and in mapped targets before mutation. The K-value recipe notes now reflect the earlier
[live measurement](docs/validation/street-recipes-d6eb7e8-2026-11-24.md).

**Offline** — All 58 scripts compiled. Full-recipe fixtures exercised mixed sources, 103 shared
uses, 203 gaps, nested coverage and unknown counts. The extracted pre-write dependency scan
ran against main, offset and feature-line branches with and without mapped targets.
**Unverified** — Mixed and referenced corridors in Civil 3D, indirect dependencies, and the
new checks during an actual replacement. The replacement itself was not run.

## 2026-12-12 · Inspect target IDs beyond the detail page

The target audit scans all matching mappings and assignments, caches repeated object reads in
the current transaction, and pages detail by zero-based offsets. A warning names its mapping
and object index. An empty scope, missing mappings, unassigned targets and partial inspection
have distinct statuses. The offline suite now checks every recipe as a Roslyn submission with
script globals and aliases in addition to the method-body checks.

**Offline** — The 101st mapping's second assignment to the corridor's own surface was detected
and retrieved separately in a recipe fixture. Tests cover unreadable targets, missing filters
and empty regions. All 58 script blocks compiled against the Civil 3D 2025 references.
**Unverified** — Populated live mappings, target interpretation and scan time on project drawings.

## 2026-12-12 · Make volume signs, sources and partial sums explicit

The three TIN volume recipes retain native results and report explicit raw and adjusted
fill-minus-cut balances, surface freshness, drawing units and ordered sources. A bounded
calculation isolates unreadable and degenerate boundaries, rejects duplicate numeric handles,
uses WCS vertices and leaves totals null when nothing was measured. Overlaps still count twice.
The [earlier live record](docs/validation/volume-recipes-b7c09a3-2026-10-08.md) documents how
the TIN results were compared to the Volumes Dashboard.

**Offline** — New Roslyn fixtures run the actual whole and bounded recipe bodies against
in-memory objects. Tests include 120 cut, 80 fill, deliberately conflicting native signs, zero,
pure cut and fill, factors, stale flags, partial results and no coverage. Metadata compilation
passed against Civil 3D 2025.
**Unverified** — New outputs on live TIN surfaces, curved or tilted boundaries and upstream
reference freshness. The fixtures supply volume values and do not simulate triangulation.

## 2026-12-12 · Reduce tool descriptions and allow direct execution of familiar recipes

Short descriptions and the core guide leave the choice of a named recipe, an adapted template
or custom C# to the caller. They distinguish transaction rollback from external effects and the
receipt from independent verification. Set `CIVIL3D_MCP_TOOL_DETAILS=full` for extra examples.

**Offline** — In a stdio snapshot the three tools' serialized schemas and core instructions
dropped from 4,745 to 2,190 tokens (`o200k_base`). All fields apart from descriptive text matched.
Tests also compare compact and expanded modes.
**Unverified** — Actual agent actions, billed tokens, task accuracy and latency in clients.

## 2026-12-12 · Rank recipe searches and optionally include a card

Search now ranks exact names, aliases and engineering terminology before slicing pages. It
recognizes common Hungarian inflections and English plurals. Read/write intent influences
rank only. The first page defaults to five suggestions. `view: "card"` adds parameters,
defaults and evidence to the page's first result. List stays alphabetical with twenty per page.

**Offline** — All 57 recipe names with spaces ranked first, up from 38. MCP tests check aliases,
inflected terms, read/write pairs, partial matches, page continuity and card parity.
**Unverified** — Choice of recipe, token cost and end result on unseen engineering assignments.

## 2026-12-12 · Keep catalogue pages usable with long queries

List and search cursors now bind the offset to short fingerprints of the filters and the ordered
matches. Restart without a cursor after an upgrade or a change to the matching metadata. Guide
links now recognize explicit `skill: "corridor_summary"` references as well as plain recipe names.

**Offline** — Long multilingual filters, catalogue changes between pages and the previously
missing guide link failed before the fix and passed afterwards over MCP and in the loader.
**Unverified** — Page navigation in a desktop client.

## 2026-12-12 · Restrict cleanup to unchanged plugin outputs

The result and image folders can contain unrelated files. Cleanup formerly matched by extension.
Completed outputs now have per-file records. Cleanup checks metadata and a content hash before
deleting anything. Edited or unregistered files, including old versions' outputs, stay in place.
New JSON and JSON Lines files use exclusive creation.

**Offline** — The plugin tests exercise age and byte limits, unrelated files, edited and incomplete
outputs, interrupted writes, and the difference between `ImageFile` and `NewImagePath`.
**Unverified** — Pruning while multiple live Civil 3D instances are writing.

## 2026-12-12 · Abort refused catalogue writes before commit

All 23 write recipes now use `return RejectWrite(reason, details)` when a precondition fails.
They require a plugin advertising `rejectWrite`. The client receives `CIVIL3D.WRITE_REJECTED`,
the receipt and optional structured details. Plain script results keep their meaning.
**Offline:** checked the templates against the 2025 references, simulated a refusal in the
dispatcher and checked old and new plugin replies over loopback. Existing live records for
recipe refusals predate this change. Check with the matching plugin on a test DWG before release.

## 2026-12-12 · Keep a write key through host completion failures

The plugin now finishes the reservation from the transaction state even when a host command fails
after a successful commit. A commit that throws reports `CIVIL3D.COMMIT_UNCERTAIN`, keeps the key
and leaves `committed` null. Neither the receipt nor the journal assumes rollback. A missing plugin
feature no longer prompts an assistant to drop inputs such as `preview`. **Offline:** reproduced the
late failure before the fix. Tested with and without a save, simulated interrupted commits on both
backends, existing pre-commit failures and preview, and an older loopback plugin. No fault was
injected in a live drawing.

## 2026-12-12 · Run the plugin core and all benchmark tests offline on Linux

The test drawings and output paths now follow the test host's path conventions. The production
drawing guard and output path checks are unchanged. **Offline:** the plugin core suite including
both dispatch backends, and all 11 read-only runner cases passed on Linux with test doubles.
Windows CI still covers Windows paths. These tests make no calls to Civil 3D.

## 2026-12-10 · GIS file exchange: axis out, images and GeoJSON in

- **Why:** downloading map services, clipping national datasets and transforming coordinates
  precisely needs GDAL and PROJ (about 130 MB of native libraries), which is too heavy for every
  user of this server and risky inside the Civil 3D process. That work goes to a separate GIS tool.
  This repository only gets the Civil 3D side of the exchange, as three recipes that need no new
  library. The two sides exchange files.
- **`export_alignment_axis`** (read): writes an alignment's centreline as a JSON axis file
  (`civil3d-mcp-axis/1`). It holds raw station, x, y samples at every geometry point and every `step`,
  the station equations, and the drawing's coordinate-system code. The EPSG code is written only
  when the caller gives it. Default place: `_gis_cache/axis/` beside the drawing. The call replaces
  only an earlier axis file.
- **`insert_georeferenced_images`** (write): attaches images with world files at their coordinates.
  It handles rotated world files, stores paths relative to the drawing, skips images already
  attached, sends the new images to the back, and writes the source's attribution into the layer
  description and optionally as MText.
- **`draw_geojson_features`** (write): draws GeoJSON features as polylines, polygon rings and points
  (or blocks) on layers named from a template. Each feature's attributes go into a property set,
  one typed property per attribute, plus `GIS_SOURCE`, `GIS_FEATURE` and `GIS_PART`. It refuses a
  file that names another EPSG code or looks like longitude/latitude, and refuses to draw the same
  file twice on the same layers.
- `AecPropDataMgd.dll` (Civil3D.NET 13.7.1175, pinned) joins the reference DLLs of the recipe compile
  check; the plugin does not reference it.

- After the live run: `insert_georeferenced_images` loads every image before the drawing changes
  and has `checkOnly`, which returns the planned placement and changes nothing. Its preview is not
  usable where AutoCAD Raster Design is loaded: taking back an attached image brings up Raster
  Design's "Erasing Image" question, and Civil 3D waits for an answer at the computer.
  `export_alignment_axis` writes stations in full, so the last one is never past the alignment's
  end. `draw_geojson_features` reports a GeometryCollection as unsupported and warns when a layer
  template field has no value.
- A plugin tool test used a 25 ms connection limit and lost a request on a busy CI runner; it now
  uses 1000 ms like the other tests.

Evidence boundaries: **proven offline:** compile of every recipe against the Civil 3D 2025 reference
assemblies, the skill catalogue and documentation tests. **Proven live** (Civil 3D 2025, throwaway
drawing, code sent inline because the installed release predates the recipes;
[record](docs/validation/gis-exchange-recipes-059e520-2026-12-10.md)): the axis file against
`PointLocation`, the refusal to overwrite another file; images with a plain and a rotated world file
placed to 0.1 mm and read back from the saved file; GeoJSON drawn, saved and its property set values
read back, the repeat refused; Object Data written and taken back inside an MCP transaction; the property set values and an Object Data record both seen in the
Properties palette. **Unverified:** `MAPEXPORT` of the result, the recipes run by name, TIFF/BMP and `.wld` files, `pointBlock`.

## 2026-12-08 · Long tables and long results go to a file, the reply gets a summary

- **Why:** the 2026-12-04 log review found that most reply characters are the assistant's own
  listings of many medium-sized lists, not the rare reply that reaches the 40000-character limit;
  and a result cut at that limit lost its end, so the assistant had to ask again.
- **`SaveTable(name, rows)`:** a new script helper writes each row, converted like a result, as one
  line of a JSON Lines file in `%LOCALAPPDATA%\Civil3dMcpRoslyn\results` and returns
  `{file, rows, columns, sample, summary}` with count, empty, min, max and distinct per column. The
  usage guide (`csharp`) and the tool description ask for it above 50 rows; the threshold is a
  starting value until a measurement sets it.
- **Full result in a file:** a result that would be cut (a list over 1000 items or over 40000
  characters) is also written whole to a `.json` file there, and the reply adds
  `fullResult: {file, characters}`. The reply part is cut by the same rules as before and keeps
  `truncated` and `nonFinite`; a result that fits is unchanged and writes nothing. The file keeps up to 100 000 items per list.
- **Switch and housekeeping:** the MCP server setting `CIVIL3D_MCP_RESULT_FILES=off` turns both off
  for a client that cannot read files on the Civil 3D computer (`SaveTable` then returns its rows
  inline, a long result is only cut); `status` says `resultFiles: false`. The plugin removes its
  own result files after three days and keeps the folder under 300 MB. The plugin reports the
  ability as the feature `resultFiles`; the server sends no `SaveTable` script to a plugin without
  it. No recipe output changes. Details: [docs/SCRIPTING.md](docs/SCRIPTING.md#long-tables-and-result-files).

Evidence boundaries: **proven offline:** serializer and dispatcher tests (the reply part of a cut
result equals the reply without a file, the file holds every item, a failed write is reported, a
table file has one line per row with the summary, the inline fallback, pruning by age and size), the
server tests for the switch and the feature check, and the compile of every recipe. **Proven live**
at 93d2f0c on the smoke drawing (live smoke 41 passed, 1 known warning; `scripts/live-checks/result-files.mjs`
R1-R8 passed: a 5000-row table file with a 980-character reply, found by one text search; a
3000-item result whole in its file; no change to the drawing; the switch off writes nothing):
[record](docs/validation/result-files-93d2f0c-2026-12-08.md). **Unverified:** work-sized tables
from Civil objects, pruning in a live folder, whether assistants call `SaveTable` unprompted, and
any saving in tokens: no number is claimed until a before and after measurement.

## 2026-12-07 · Antigravity server key shortened (connector 1.4.1)

- **Why:** `agy plugin validate --strict` on the released 1.4.0 Antigravity plugin stopped on one
  warning: Antigravity names the tools `mcp_<plugin>_<server>_<tool>` and loads none longer than 64
  characters; with the server key `civil3d_roslyn` the prefix is 40 characters, leaving 24.
- **Change:** the server key in the Antigravity `mcp_config.json` is `roslyn` (prefix
  `mcp_nezolder-civil3d-mcp_roslyn_`, 32 characters). `scripts/package-connector.mjs` keeps a server
  key per platform and refuses an Antigravity prefix over 32 characters. Claude and Codex keep
  `civil3d_roslyn`; their plugins change only in version.

Evidence boundaries: **reported:** on 1.4.0, the validation passed with no error and this one
warning (plus a note that there is no logo); `${PLUGIN_ROOT}` and `timeoutSeconds` passed.
**Proven offline:** the packaging tests. **Unverified:** that `--strict` passes with the 32-character
prefix (the exact threshold of the warning is not documented), and an install and start in
Antigravity.

## 2026-12-07 · Connector plugin for Antigravity (1.4.0)

- **Why:** Antigravity users asked for the same connector plugin that Claude and Codex have.
- **Source:** `packaging/antigravity-plugin/`: `plugin.json` with only the top-level fields of
  Antigravity's plugin manifest (no `mcpServers` or `interface`), `mcp_config.json` and a README; the
  build adds the shared launcher. The server is started as
  `${PLUGIN_ROOT}/start-civil3d-mcp.mjs`: Antigravity's plugin documentation replaces
  `${PLUGIN_ROOT}` in `args` with the installed plugin folder, so the launch does not depend on the
  working folder and the launcher stays one file for all three clients. `timeoutSeconds` 660 lifts
  Antigravity's 180-second limit for a tool call, so a write that saves the drawing is not cut off.
- **Packaging and release:** `scripts/package-connector.mjs` checks the third platform (manifest
  fields, server fields limited to `command`, `args`, `env`, `timeoutSeconds`, and the same version,
  description, command and env as the Claude plugin), builds
  `dist/connector/antigravity/nezolder-civil3d-mcp/` with `csomag.json`, and with `--marketplace`
  replaces `plugins/antigravity/nezolder-civil3d-mcp/` in the marketplace clone without a
  marketplace file for Antigravity. The connector release attaches an Antigravity `.zip`. Version
  1.4.0 for all three platforms; the Claude and Codex plugins are otherwise unchanged.

Evidence boundaries: **proven offline:** the packaging tests, including an MCP handshake through
the Antigravity launch line with `${PLUGIN_ROOT}` replaced by a plugin folder whose path contains a
space, started from another working folder. **Unverified:** Antigravity itself: `agy plugin
validate --strict`, `agy plugin install` and a start of the server from the installed plugin; the
manifest fields and the `${PLUGIN_ROOT}` replacement follow Antigravity's documentation as read on
2026-12-07.

## 2026-12-06 · Documentation reordered

- The README is a short entry page. Its reference sections moved, with their text, to `docs/`:
  `INSTALL.md`, `SCRIPTING.md`, `WRITE_SAFETY.md`, `ERRORS.md` and `SECURITY.md`; the task guides
  and the API lookup are described in `docs/SKILL_CATALOG.md`.
- `docs/RECIPES.md` lists every recipe by category; a test compares it with the `skills/` folder.
- This file holds the dated history that `PROJECT_STATUS.md` used to carry; `PROJECT_STATUS.md`
  now describes only the current state. `docs/validation/README.md` indexes the live test records.
- `CONTRIBUTING.md` gained the setup steps, the documentation rules and the release steps.
- An unused screenshot (`assets/claude.png`) was removed.
- No server, plugin or recipe code changed. Two documentation guard tests were extended: the result limits are also compared with `docs/SCRIPTING.md`, and the recipe list with the `skills/` folder.

Evidence boundaries: **proven offline:** the Node test suites and a check of every relative link and anchor in the Markdown files. Nothing here touches Civil 3D.

## 2026-12-05 · Prebuilt release package and compile check in CI

- **Why:** every computer built the server and the plugin from source (Node.js, npm, the .NET 8 SDK, git and five Autodesk reference files from a Civil 3D installation), and the recipe compile check against the Civil 3D 2025 assemblies ran only where those files were.
- **Reference files without Civil 3D:** `scripts/fetch-autodesk-references.mjs` takes the five assemblies from Autodesk's public NuGet packages (`AutoCAD.NET` 25.0.1, `.Core` and `.Model` 25.0.0, `Civil3D.NET` 13.7.1175), with the package and file hashes pinned; a different local copy is kept. Their licence agreements allow copies used to develop Civil 3D applications; they are compiled against, never committed or shipped.
- **CI:** a new `compile` job (Windows) fetches them, builds the plugin, compiles every recipe (`npm run test:skills`), builds the release package, installs it into a scratch folder and keeps it as a workflow artifact for 14 days.
- **Release package:** `scripts/package-release.mjs` builds `civil3d-mcp-<commit7>.zip`: `server/` (what `install:server` copies), `Civil3dMcpPlugin.bundle/` (`PackageContents.xml` and the plugin build's top-level files), the installer, a readme, the licence and third-party notices, and `release-info.json` (commit, build time, SHA-256 of every file). It refuses Autodesk assemblies, a server built with uncommitted changes and a plugin from another commit. The release workflow builds it on Windows for every change on `main` that reaches the server or the plugin and publishes it as the GitHub Release `build-<yyyymmdd>-<commit7>` with `SHA256SUMS.txt`.
- **Installer:** `scripts/install.mjs` takes `--release latest|<tag>` or `--package <zip or folder>` (or runs inside an unpacked package). It checks the download against `SHA256SUMS.txt` and every file against `release-info.json` before it changes anything, then installs as before (`server.previous`, plugin backups, printed client settings); `install-info.json` records the package. Building and installing from a checkout is unchanged.

Evidence boundaries: **proven offline:** the reference fetch from NuGet (files identical to the pinned hashes), the plugin build and the compile check of all 55 templates on Linux with those files, the package build, its installation from the ZIP and from an unpacked folder into scratch folders, the refusals (Autodesk file, other commit, dirty build, changed or extra file, wrong download hash) and the choice of the newest `build-` release against a local stand-in for GitHub (`tests/packaging/release-package.test.mjs`). **Proven on GitHub:** the Windows CI `compile` job and the release workflow (release `build-20261205-fac04e7`). **Proven live** (`docs/validation/release-package-fac04e7-2026-12-05.md`): on a test PC `--release build-20261205-fac04e7` downloaded, checked and installed both parts; the package-installed plugin loaded in Civil 3D 2025 (plugin commit fac04e7, `buildMatchesServer` true) and the live smoke run passed 41 of 42 cases with the known `X4` warning. **Unverified:** the installed package server inside the smoke run (it used the checkout build of the same commit), the download through a proxy or a firewall, other computers.

## 2026-12-04 · Shorter replies from the server

- **Why:** every tool reply stays in the assistant's context for the rest of a session. A measurement of two months of assistant logs (4135 calls) found that the replies the server shapes itself (status, write receipt, API lookup, recipe pages) were about a fifth of the reply text, and that a part of them repeated the request or carried fields an assistant does not act on. Most of the remaining text is the output of the assistants' own scripts, which the server does not shape.
- **status:** compact by default: per instance the `instanceId`, `buildMatchesServer` (`pluginBuild` only when it does not match), `activeDrawingKnown`, `activeDrawing` (`isReadOnly: true` added for a read-only one), `otherOpenDrawings` (the open drawings other than the active one), `operationInProgress`, `queueDepth`, `features`, and `authorized`/`tokenRequired` only when false; the server block keeps version, commit and counts. `view: "full"` returns the earlier reply; the live smoke and the live check scripts ask for it.
- **Receipt:** passed on without the `drawing` block when it is the call's `expectedDrawing`, without the file size and empty fields, with `preview` and `backupReused` only when true and `saveSettle` only after an extra save or a stop. `committed`, `saved`, `dbmodBefore`, `dbmodAfter`, `fileLastWriteUtc`, `backupPath` and `changes` are unchanged, also on failed and refused writes and in `structuredContent.receipt`. The plugin and its journal are not changed.
- **api_lookup:** matches grouped under their type (`types: [{assembly, type, members}]`), in the plugin's rank order; `view: "full"` gives the flat list.
- **list and search:** name, category, description, write scope and `run_by_name`; the parameter card now carries `tested_civil_version` and `validation_summary`; `view: "full"` gives the earlier pages.
- **Script output:** the guide (`drawing`) and the script rules in the tool description say what a long reply costs and ask to count and summarize first, filter in the script and return only what the task needs. The 40000-character reply limit is unchanged.
- **Not done:** an automatic table form for lists of records (it would change every list result scripts and recipes return, and how well an assistant reads long, wide tables was not measured), dropping empty fields from script results, a lower reply limit (a cut list costs a second call when the data is needed).

Evidence boundaries: **proven offline:** the compact and full forms, the receipt cases (another drawing, a reused backup, an extra save, a preview, an unsaved drawing) and the grouping are covered by `tests/skills` and `tests/plugin`; the simulated live smoke fails when a run reads the compact status. Sizes measured on the built server: a simulated status with one instance and three open drawings went from 1957 to 1323 characters (the drawing paths and the feature list stay), the 50-recipe list page from 31.6 to 12.8 thousand, a search for "alignment" from 11.0 to 5.5 thousand. **Proven live** at a7da90c with the installed plugin 30d4b55 (`docs/validation/compact-replies-a7da90c-2026-12-04.md`): the full smoke run (40 pass, 2 warnings) with every write through the compact receipt, and `scripts/live-checks/compact-replies.mjs` (status, a preview receipt without the expected drawing, `api_lookup`, list and search, each compact against full; status 1350 against 1896 characters with two open drawings). **Unverified:** the server with a newer plugin, the token saving in real sessions and whether assistants work as well with the shorter replies; a repeat of the log measurement after some weeks of use is the check.

## 2026-12-02 · The fixed-primitive alignment replacement runs by name

- **Why:** it was the last recipe that had to be fetched and edited by hand: its audit baseline and plan were tables of anonymous records with points and infinite radii, which binding cannot carry.
- **Change:** the inputs are now bindable: the audited name, layer, style, design-speed mode and end points as single values, the three audit assertions as booleans, and three row tables: `expectedSpeedRecords` (station, value, comment), `expectedExistingPrimitives` (15 fields) and `plannedPrimitives` (18 fields). A tangent spiral end is written as radius 0 and read as infinite; a planned spiral's `curveType` is `InCurve` or `OutCurve`. The template turns the rows into the same points and values as before, so the checks, the construction and the verification after it are unchanged. `expectedStartingStation` is gone: the recipe already refused any start station other than 0.
- **Not changed:** the scope (zero start station, no station equations, superelevation, profiles or corridor baselines) and the write order.

Evidence boundaries: **proven offline:** the recipe binds by name (a missing input is named with the others; an infinite radius is refused before sending), the bound eight-primitive reverse-clothoid chain compiles against the Civil 3D 2025 assemblies, and 19 host-free input cases run the validation prefix with the parameters a caller sends. **Proven live** on the generated smoke drawing (`docs/validation/fixed-primitive-run-by-name-27dfca4-2026-12-02.md`; smoke 40 pass, 2 warnings): by name, a stale audit refused, a preview leaving nothing, and the replacement of a one-line siteless alignment with two design speeds by the eight-primitive reverse-clothoid chain with backup and save; the saved file, read with `drawingFile`, held the planned geometry, spiral types and both speeds with comments. **Unverified:** other baselines (arcs, spirals), `UseDesignSpeed` true, a reopen in a new session. A live check script, `scripts/live-checks/fixed-primitive-replacement.mjs`, repeats the test in a smoke drawing.

## 2026-11-30 · Reading another drawing and switching drawings

- **Why:** the log review found many own scripts that read a second DWG in a side database (39 calls) or set `MdiActiveDocument` or opened drawings (71 calls). Both worked unevenly: a switch inside a script takes effect only after the command, and a write that switched inside its call still wrote and saved the drawing it started on.
- **Reading a saved file:** `civil3d_query` takes `drawingFile`, the full path of a saved `.dwg` or `.dwt`. The plugin reads it into a database of its own, binds `Database`, `Transaction` and `CivilDoc` to it for the code or read recipe, and closes it before it answers. `Document` and `Editor` throw then; `DrawingFile` names the file. The reply has a `drawingFile` block (path, fingerprint, file time and size, read time, `openInThisCivil`). A write refuses the input; an unreadable file ends with `CIVIL3D.DRAWING_FILE_UNREADABLE` (`not_started`).
- **Switching:** the recipe `switch_drawing` (write, so approved) asks with `ActivateDrawingAfterCall(path, openReadOnly)`; the plugin opens or activates the drawing after the call's command, from the idle event, while the call still holds the operation lock, and reports it in the receipt's `drawingSwitch`. Read-only by default; a file another program holds is not opened for writing; nothing is closed; a preview does not switch; a switch that cannot start within 60 s (Civil 3D never idle) is dropped, never carried out later.
- **Open drawings:** `status` lists every open drawing per instance (`openDrawings` with `isActive` and `isReadOnly`).
- **Recipes:** `drawing_info` describes a `drawingFile` too; `saved_drawing_readback` refuses `drawingFile` (it takes the file as `filePath`). The API note on opening or closing documents points to both ways.
- **Features:** `drawingFile`, `drawingSwitch`, `openDrawings`; the server refuses `drawingFile` and a script with `ActivateDrawingAfterCall` on an older plugin.

Evidence boundaries: **proven live before the change** (probe at ee1db63 on the generated smoke drawing, `docs/validation/drawing-probe-ee1db63-2026-11-30.md`): a side database of a copy gave the same 60 Civil facts as the open drawing, and 19 of 20 read recipes the same result; opening and activating from the idle event took effect at once and nothing hung. **Proven offline:** plugin core tests (binding to the file and closing it, refusals before anything runs, the reply block, the switch after the command with the lock held, preview, failed switch next to a kept write, a switch dropped when Civil 3D is not idle in time and never run later, a started one waited for), transport and tool tests, the recipes compile against the Civil 3D 2025 API. **Proven live at f79c6b6** (full smoke run on the generated drawing, 40 of 42 cases passed, 2 warnings, `docs/validation/drawing-targets-f79c6b6-2026-11-30.md`): a query with `drawingFile` read a saved backup without opening it (the backup's own content, `openInThisCivil` false, about 120 ms) and left the active drawing unmodified; `drawing_info` with `drawingFile`; `switch_drawing` opened that backup read-only and made it active, `status` listed both drawings with the right active and read-only marks, and a second switch brought the writable drawing back. **Seen live:** that drawing had `DBMOD` 1 after it became active again (as in the probe). **Unverified:** opening for writing, a file held by another program, a dropped switch, an unreadable file, a file that is open in the same Civil 3D, and the recipes on an older plugin (offline test only). **Known difference:** `corridor_region_inventory` read the frequency along curves differently from a file (curvature 0.2 open, increment 0.1 in the file) on the same drawing; the cause is not known.

## 2026-11-30 · Live smoke: a view-only modified mark after a fixture save is a warning

- **Why:** twice, in the first smoke run after a fresh Civil 3D start, the profile view fixture step (`F4`) saved, yet `DBMOD` stayed 16 (view changed only), and the whole run stopped there; a second run on a new drawing passed every case.
- **Change:** a fixture step whose save leaves only the window or view bits of `DBMOD` (8, 16) now reports a warning with the value; the settle step before the write cases still has to reach a clean drawing, and every other bit still stops the run. The write cases are unchanged.

Evidence boundaries: **proven offline:** the simulated run (a view-only mark gives a warning at `F4` and the run passes; a content bit still stops it). **Found live** at 1b2440a and before at 105f75d: `F4` stopped with `dbmodAfter` 16; the rerun on a fresh drawing passed 36 of 36. **Unverified:** what changes the view in that first run (a guess: the window coming up or being clicked while the step runs), and a live run that takes the new warning path.

## 2026-11-30 · Three more MCP skills

- **Skills:** `civil3d-cross-sections` (sample lines, also on surveyed cross rows; section sources; section view groups sized to sheets; view elevations; names; material lists), `civil3d-surfaces` (surfaces and their definition, elevations, comparison, breaklines from surveyed strings, point deletion, volume surfaces and bounded volumes) and `civil3d-alignments-profiles` (alignments from PIs or a polyline, offset alignments, station and offset, geometry audit, design and ground profiles). Each one names the recipes for its questions, a typical order of work, how to read the answers and the API traps its recipes handle; no C#. Through `guides`, the recipes they name now point to them.
- **Guides through the tool:** a client that cannot read MCP resources gets the same text from `civil3d_skills` with `action: "guide"` and the skill's name as `topic` (the topic list names the skills the server loaded). The working order sent as server instructions now says to read the task guide a recipe's `guides` names first.

Evidence boundaries: **proven offline:** the skills load, every recipe they name is in the catalogue, the catalogue replies carry the pointers, and the guide action returns each skill's text exactly as its resource. **Proven with Claude Code 2.1.332** (Linux, only this server, no Civil 3D tools allowed): asked one task question per area without naming the skills (sheets on surveyed cross rows; fill under two abutments with drawn boundaries; edge lines and profile elevations every 20 m), it read the matching skill each time and its plan carried the skill's points (for example annotation scale and view height before creating views; base and comparison order, out-of-date volume surface and overlapping boundaries; dynamic offset alignments). One run each, before the guide action and the working-order line were added. With the two resource tools disallowed, the abutment question made it read the surfaces guide with `action: "guide"` and `topic: "civil3d-surfaces"` after one search (one run). **Unverified:** the Claude desktop app (whether it reads the skills as resources or through the guide action); Codex with its real model; how often the skills are read in real work.

## 2026-11-30 · MCP SDK v2 and a pilot skill through the MCP Skills extension

- **Why:** the log review showed that assistants rarely look into the recipe catalogue: it takes a search call they do not think of. The MCP Skills extension (`io.modelcontextprotocol/skills`) lets the server hand over named instructions that a supporting client shows without a call.
- **SDK:** the server moved from `@modelcontextprotocol/sdk` 1.32.2 to `@modelcontextprotocol/server` and `@modelcontextprotocol/client` 2.4.0. It is started with `serveStdio`, which answers a 2025-protocol opening (`initialize`) and a 2026-07-28 opening (`server/discover`) from one process. The three tools, their descriptions and input fields are unchanged. Seen by a 2025-protocol client, the differences are: the tool schemas name JSON Schema 2020-12 instead of draft-07, the `execution.taskSupport` field is gone, the text of an input validation error is worded differently, and the capabilities add `resources` and the extension.
- **Pilot skill:** `mcp-skills/civil3d-corridor-reading/SKILL.md` tells which corridor recipe answers which question and how to read the answers. It is installed with the server. A missing or unreadable skills folder is logged and the server starts without skills.
- **Recipes stay:** a skill holds instructions only; the C# stays in the recipes, and `civil3d_skills` works as before for clients without the extension.
- **Pointer to the skills:** the clients tried do not show the skills by themselves, so a recipe that a skill names carries that skill's URI in `guides` in `list`, `search` and `get` (also the card) replies, and the `civil3d_skills` description says to read the guide as a resource before the first call of that task. Recipes no skill names have no such field.

Evidence boundaries: **proven offline:** the whole Node test set on SDK v2; a raw 2025-protocol session (tools, a call, skills listed as resources, exit when the input closes); a 2026-07-28 session with the SDK client (tools, a call, skills listed and each file verified against its digest); the installed copy answers. **Proven with a real client:** Codex CLI 0.172.0 with a stand-in model starts the built server, a `civil3d_skills` call returns recipes, and the skill is listed and read as an MCP resource (`scripts/check-codex-server.mjs`, run in CI); that Codex version does not show the skill by itself, an assistant has to list the resources. **Proven with Claude Code 2.1.332** (Linux, its own model, only this server configured, `civil3d_query` and `civil3d_execute` not allowed): it starts the server, negotiates revision 2026-07-28, shows the server instructions and the tools, lists and reads the skill as a resource; it does not list it among its own skills. Asked how to read coded corridor points at three stations without naming the resources, it searched the catalogue and chose `corridor_points_by_code` but did not open the skill; with the `guides` pointer, the same question made it read `skill://civil3d-corridor-reading/SKILL.md` (one run each). **Unverified:** Claude desktop; Claude Code and Codex on Windows with the installed server; Codex with its real model; a real Civil 3D call through the new server (the transport to the plugin is unchanged).

## 2026-11-30 · Recipes and hints from a second log review

- **Why:** a review of three weeks of calls showed that after the previous build only 4 of 189 calls ran a recipe; the rest sent own C#. The most repeated own scripts became recipes, and the most frequent real runtime error got a hint.
- **Recipes:** `corridor_points_by_code` (read-only: offset and elevation of coded corridor points along a baseline, over a station range or at listed stations, with the profile elevation and optional shape areas), `rebuild_corridors` (rebuilds out-of-date or listed corridors and optionally out-of-date surfaces, reports the state before and after), `set_sample_line_group_sources` (switches section sources of a sample line group on or off with an optional style, and lists every source).
- **Error hint:** `CIVIL3D.TRANSACTION_FAILED` with `PointNotOnEntityException` or `ArgumentException: Value does not fall within the expected range` now says that with `StationOffset`, `PointLocation` or `ElevationAt` this is most often a station or point outside the object's range (43 of 119 real runtime errors in the review).
- **Status:** `civil3d_skills` `status` shows for each instance `activeDrawing.dbmod` and `activeDrawing.activeCommand`, remembered with the active drawing and refreshed when either changes, so an assistant can see an unsaved change or a busy command line before it sends a write. No command runs in Civil 3D for it. Both are `null` from a plugin that does not report them.
- **Catalogue paging:** the catalogue passed 50 recipes, the largest page; the tests that read the whole catalogue now follow the cursor.

Evidence boundaries: **proven offline:** the three recipes compile against the Civil 3D 2025 API and bind their parameters by name; error tests for the hint (both messages, and no hint for another `ArgumentException`); transport tests and a plugin core test for the two status fields. **Proven live** on the generated smoke drawing at 3aa3ead (`docs/validation/log-review-recipes-status-3aa3ead-2026-11-30.md`; the full smoke run passed 36 of 36): the hint for `PointLocation` beyond the end, `StationOffset` before the start and `ElevationAt` beyond the end; `status` `dbmod` after a saved write, an unsaved write and a save, equal to `DBMOD` read in Civil 3D, and `activeCommand` `LINE` for a waiting command; `corridor_points_by_code` over all stations, with a code and side filter, at listed stations, with shape areas, matching an independent read and leaving the drawing unmodified; `rebuild_corridors` leaving an up-to-date corridor alone, refusing a handle that is not a corridor, rebuilding and saving a corridor left out of date by a PVI edit, and keeping nothing in a forced preview; `set_sample_line_group_sources` listing the sources, switching a corridor source on and off with a save (one corridor section per sample line), and refusing a missing style and a section style for a corridor. **Found live:** the points of a corridor left out of date by a profile change are already read at the changed profile's elevation, so the out-of-date mark, not the elevations, tells whether a rebuild is needed (usage notes updated). **Unverified:** setting a style that exists, the refusal of a style for pipe network and grading sources, `rebuildOutOfDateSurfaces`, several corridors or baselines, and `activeCommand` for a transparent command.

## 2026-11-29 · Backup copies are reused and thinned; extents and the busy command

- **Why:** a write journal of three weeks of field use showed 242 backup copies, up to 27 of one drawing in a day, most of them sent to one folder by `backupDirectory`. Every `backup: true` made a full copy and nothing ever removed one.
- **Reuse:** the plugin lists the copies it made (`backup-index.jsonl`, `CIVIL3D_MCP_BACKUP_INDEX`). A drawing file that still has the size and time of its newest copy in that folder is not copied again; the receipt names that copy with `backupReused: true`.
- **Thinning:** after a new copy the older copies of that drawing in that folder are thinned: every copy of the last 3 days stays, of each older day its first copy without a time limit, and in any case the newest 3; the default folder also has a size limit of 5000 MB. Only files from the plugin's list are removed, in any folder, and only while they still have the size, time and name they were written with; everything else is left alone. The receipt reports removals in `backupThinning`, the journal in `backupsRemoved`. Settings: `CIVIL3D_MCP_BACKUP_THINNING` (`all`, `own`, `off`), `CIVIL3D_MCP_BACKUP_KEEP_LATEST`, `CIVIL3D_MCP_BACKUP_KEEP_ALL_DAYS`, `CIVIL3D_MCP_BACKUP_KEEP_DAILY_DAYS`, `CIVIL3D_MCP_BACKUP_MAX_MB`. Feature `backupThinning`. Copies made before this build are not on the list and stay.
- **Smaller changes:** a script can return `Extents2d` and `Extents3d` (as `min` and `max` points); the refusal `CIVIL3D.COMMAND_CONTEXT_TIMEOUT` names the active command from `CMDNAMES` when a command or prompt held the command line.
- **Looked at and left as it is:** `Table` stays without a default meaning. The Civil 3D `Table` does not derive from the AutoCAD one (unlike `Entity` and `DBObject`), so a default would make `obj as Table` quietly miss the other kind; the compile error that names both is the safer answer.

Evidence boundaries: **proven offline:** plugin core tests for reuse, a changed file, a changed or rewritten copy, the rule (also when the clock went back), files made by hand, the three scopes, the size limit, the settings and the journal fields; serializer tests for the extents; the admission test for the command name. **Proven live** on the generated smoke drawing at 105f75d, with a rule set to show thinning in one session (`docs/validation/backup-reuse-thinning-105f75d-2026-11-30.md`): a copy made while Civil 3D has the drawing open, reuse for an unchanged file, a new copy after a saved write, thinning in the default folder and in a requested folder with a hand-made file of the same name pattern left alone, a new copy and its reuse through a UNC path, the journal fields, extents of a real entity, and the busy message naming `LINE`. **Unverified:** the default rule's day arithmetic in Civil 3D (plugin core tests only); thinning in a folder on a real network drive and the size limit; two instances thinning at the same moment. **Open:** the smoke run of that test stopped at fixture step `F4` with `DBMOD` 16 (view changed) left after three extra saves, in code this change does not touch, so the smoke cases after it were not run on this build.

## 2026-11-26 · Codex approval rules in the connector plugin

- **Fix:** the Codex plugin up to 1.3.1 had no approval rules, so Codex decided from the tool annotations alone: `civil3d_query` and `civil3d_skills` ran without approval and only `civil3d_execute` asked. The hand-written Codex setting asked before `civil3d_query` and `civil3d_execute` and allowed `civil3d_skills`. The Codex `.mcp.json` now sets `default_tools_approval_mode` `prompt` (so tools added later ask too) with one exception, `civil3d_skills` `approve`; the packaging check requires exactly these rules. A query asks because its C# can act outside the rolled-back drawing transaction (for example write a file). Version 1.3.2 (the Claude plugin's content is unchanged).
- **Install check:** `scripts/check-codex-install.mjs` now also proves the rules in real calls: it points the installed plugin's server at a stand-in server with the same three tools and annotations and runs `codex exec` (approval policy `never`) against a local stand-in model that calls one tool each time. `civil3d_skills` must run; `civil3d_query` and `civil3d_execute` must be refused as needing approval. The real MCP server and Civil 3D are not involved.

Evidence boundaries: **proven offline** with Codex CLI 0.172.0 on Linux: the check passes for 1.3.2 and fails for a build without the rules (`civil3d_query` then runs). Codex reads `default_tools_approval_mode` and `tools.<name>.approval_mode` from a plugin's `.mcp.json` (checked in the 0.172.0 source and in calls). **Unverified:** the check on the Windows CI runner until the first run; whether a prompt reaches the user or Codex's automatic reviewer depends on each PC's Codex approval settings. A user's own `[plugins."<plugin>@<marketplace>".mcp_servers.civil3d_roslyn.tools.<tool>]` entry in `config.toml` can change a rule on one PC without shadowing the plugin's server.

## 2026-11-26 · Codex time limits in the connector plugin

- **Fix:** the Codex plugin 1.3.0 left out the limits the hand-written Codex setting had, so Codex waited only its defaults (60 s for a tool call, 10 s for the start) and could report a timeout during a saved write. The Codex `.mcp.json` now sets `tool_timeout_sec` 660 (the server's 10-minute save limit plus a margin) and `startup_timeout_sec` 30; the packaging check requires both. Version 1.3.1 (the Claude plugin's content is unchanged).
- **Install check:** `scripts/check-codex-install.mjs` installs the built Codex plugin (or a copy of a refreshed marketplace) with a real Codex CLI in a throw-away Codex home, without starting any server, and compares `codex mcp list --json` with the source: the server once, command, launcher, working folder = installed plugin folder, both limits, env. It runs in CI on Windows and in the release workflow before the push (Codex CLI 0.172.0).

Evidence boundaries: **proven offline** with Codex CLI 0.172.0 on Linux: the check passes for 1.3.1 and, run against the published 1.3.0 marketplace, reports the two missing limits. **Unverified:** the check on the Windows CI runner until the first run, the limits during a long write in Codex.

## 2026-11-26 · Codex variant of the connector plugin

- **Source:** `packaging/codex-plugin/`: `.codex-plugin/plugin.json` (`mcpServers: "./.mcp.json"`, `interface` for the Codex plugin list), `.mcp.json` and README; the build adds the launcher from `packaging/claude-plugin/`. Codex has no `${CLAUDE_PLUGIN_ROOT}` for MCP servers, so `.mcp.json` starts `start-civil3d-mcp.mjs` with `"cwd": "."`, which Codex resolves to the installed plugin folder. Server name `civil3d_roslyn`, command and env as in the Claude plugin. Version 1.3.0 for both (the Claude plugin's content is unchanged).
- **Packaging and release:** `scripts/package-connector.mjs` (was `package-claude-plugin.mjs`) checks both platforms and that their version, description, command and env agree, and refreshes `plugins/codex/nezolder-civil3d-mcp/` and this plugin's entry in `.agents/plugins/marketplace.json` (local source, `AVAILABLE` / `ON_INSTALL`) next to the Claude ones; nothing else may change. The workflow is now `.github/workflows/connector-release.yml` and also attaches the Codex `.zip`.
- **Codex and a hand-written server:** with `[mcp_servers.civil3d_roslyn]` in `config.toml`, `codex mcp list` shows only the hand-written server; a hand-written server under another name runs next to the plugin's.

Evidence boundaries: **proven offline** with Codex CLI 0.172.0 on Linux in temporary Codex folders, against a local copy of the shared marketplace refreshed by the script: `codex plugin marketplace add`, `codex plugin add nezolder-civil3d-mcp@ai-pluginok` (next to another plugin), `codex mcp list` showed `civil3d_roslyn` once with the plugin folder as working folder; Codex's app server started it (command changed to `node` and the server entry set for Linux) and listed the three tools under the plugin's id. `tests/packaging` covers the checks, both marketplace entries and the Codex launch line. **Unverified:** Codex on Windows, the Codex desktop app, the release run on GitHub.

## 2026-11-26 · Claude connector plugin in the repository, release to a marketplace

- **Source:** the Claude connector plugin `nezolder-civil3d-mcp` (until now built by hand outside the repository) is in `packaging/claude-plugin/`: `plugin.json`, `.mcp.json`, README and the launcher `start-civil3d-mcp.mjs`. Version 1.2.0 drops the launcher's fallback to old development folders; it loads `CIVIL3D_MCP_SERVER_ENTRY` or the standard `%LOCALAPPDATA%\Civil3dMcpRoslyn\server\build\index.js`. Name and server key (`civil3d_roslyn`) are unchanged, so the tool names stay the same.
- **Packaging:** `scripts/package-claude-plugin.mjs` checks the plugin (exact file list, name, version, launcher through `${CLAUDE_PLUGIN_ROOT}`, no local or network paths, user folder names or e-mail addresses), builds it with a `csomag.json` receipt (source commit, SHA-256 per file) and, with `--marketplace <clone>`, replaces only `plugins/claude/nezolder-civil3d-mcp/` and this plugin's entry in `.claude-plugin/marketplace.json`; it fails if anything else in the clone changed.
- **Release:** `.github/workflows/claude-plugin-release.yml` runs when the plugin version on `main` changes: tests, marketplace update and push (secret `KIADAS_TOKEN`), then a GitHub Release `nezolder-civil3d-mcp-v<version>` with the `.plugin` file. A released version is not released again.

Evidence boundaries: **proven offline** (`tests/packaging`, also in CI): the checks, the marketplace update on a test repository, the launcher's error and standard-place paths and an MCP handshake through the launcher; the update was also run against a local clone of the real marketplace (only the two expected paths changed) and `claude plugin validate` passed for the plugin and the marketplace. **Unverified:** the workflow on GitHub (needs the secret and a merge), installing 1.2.0 from the marketplace in the Claude app.

## 2026-11-25 · Section view group station range

`create_section_view_group` now passes `SectionViewGroups.Add` a station range 0.01 units wider than the selected sample lines on each side (at most a third of the gap to an unselected neighbour, never beyond the alignment) and reports it as `stationRange.passedToCivil`; the `section-view-group-end-stations` API note says the same.

Evidence boundaries: **proven live** in Civil 3D 2025 on the generated smoke drawing (`docs/validation/section-view-group-range-cd55b87-2026-11-25.md`): `Add` with exactly 100 to 200 left out the line at 100, with 99.99 to 200.01 it kept both; a start 0.01 before the alignment start throws; the recipe made 6 views for 100 to 200 and 20 for the whole group, both end lines included, saved clean and read back. **Unverified:** template placement with the padded range.

## 2026-11-25 · Save until clean, corridor read recipes, API notes

- **Save until clean:** Civil 3D can mark a drawing modified again right after the command that saved it, when it updates objects that depend on the written ones (seen in the live smoke runs, `W2b`). After a saved write the plugin now waits a second, reads `DBMOD` in a command of its own (the read command, no Undo step) and saves again while the drawing is marked, at most three times, so the receipt's `dbmodAfter` is the final state. Only the drawing that was written is saved again; the step stops when another drawing is active, a save fails or the step cannot start, and it never turns the finished write into an error. The receipt has a `saveSettle` block (`clean`, `checks`, `extraSaves`, `dbmodAfterFirstSave`, `stopped`), the journal line `extraSaves` and `settledClean`. Re-marking that comes much later (section views after about 30 seconds) is not covered.
- **Three read-only corridor recipes:** `assembly_inventory` (assemblies, subassemblies with class or Composer package, side, attachment and input parameters by key, and the corridor regions that use each assembly), `corridor_region_inventory` (each region's station range, assembly, frequency settings, built and added stations, targets, offset baselines; gaps and overlaps between neighbouring regions) and `corridor_applied_section` (the built section at one station: coded points, links with slope and length, shapes with area). None reads `AppliedSubassembly.Parameters`, which has crashed Civil 3D in field use where a parameter was overridden for a station range.
- **API notes:** a script that uses one of 12 noted members (for example `AppliedSubassembly.Parameters`, `SectionViewGroups.Add`, `GetBoundedVolumes`, `Corridor.Rebuild`, `Database.SaveAs`, opening or closing documents) gets a short note next to its result, `{"apiNotes": [...]}`, also on an error reply. The plugin finds them from what the compiler resolved, like the script guard, and refuses nothing. Each note says whether it was seen live here, reported from field work, or follows from the API. Recipes run by name get none. `npm run test:skills` checks that every noted member exists in the Civil 3D 2025 assemblies.
- The plugin lists `saveSettle` and `apiNotes` among its `features`.

Evidence boundaries: **proven live** in Civil 3D 2025 on the generated smoke drawing (`docs/validation/save-settle-corridor-recipes-61555b5-2026-11-25.md`): the smoke test passed 36 of 36, `W2b` included; after the saved write Civil 3D marked the drawing modified again about a second after the save, the plugin saved once more and it stayed clean; the `bounded-volumes-raw` note appeared and a plain query had none; the three recipes read the smoke corridor correctly after two fixes found in that run (result depth, `AdjustedElevation` that Civil 3D cannot always give) and a third (drawing elevations next to baseline-relative ones). **Proven offline only:** the settle stop reasons, the other notes. **Unverified:** later re-marking (section views after about 30 s), Composer subassemblies, several regions, targets and offset baselines.

## 2026-11-25 · Code set labels on API section views

Live comparison on copies of a field project (`docs/validation/section-view-code-set-labels-2026-11-25.md`): section views created through the .NET API do not show the labels a corridor section's code set style draws (for example in the bottom bands), while views placed with the Civil 3D dialog do. Both create the same objects with the same readable properties; re-applying the style, `REGENALL` and a layout update do not add them, and the .NET API has no setting for it. The `civil` guide topic and the `create_section_view_group` notes now say so, and that `SectionViewGroups.Add` can leave out sample lines exactly at the start and end stations (recipe code changed afterwards, see above).

## 2026-11-25 · Preview receipt after 3D polylines; dependency alerts

- **Receipt:** after a preview or a failed script, the plugin checks that nothing the script added is still in the drawing. It used to count every new handle whose id was not marked erased. In the field, a preview that created a layer and 196 3D polylines was reported with `leftAfterPreview: 196` although the layer and the polylines were gone, so the clean mark was not restored. An object now counts only when it can still be opened, is not erased, and its owner is still there and still lists it; an object that cannot be opened for another reason still counts. A nonzero count comes with `leftTypes`, the types of what was left.
- **Live smoke test:** case `W10` previews a new layer with three 3D polylines and expects `rolledBack: true`, the layer and the polylines gone and `DBMOD` 0.
- **Dependencies:** `npm audit` reported moderate alerts in `hono`, `@hono/node-server` and `ip-address` (through the MCP SDK; the server uses the stdio transport, not the HTTP parts) and in `glob`/`minimatch` (through `rimraf`, used only by `npm run clean`). The lock file now has the fixed versions and `rimraf` is 6.1.4; `npm audit` reports 0.

Evidence boundaries: **proven live** in Civil 3D 2025 (`docs/validation/preview-receipt-7d6b2d0-2026-11-25.md`): the live smoke test passed with `W10`, and a diagnostic showed that the old check counted the end marker (`AcDbSequenceEnd`) of each abandoned 3D polyline, whose id stays unmarked while its owner is erased. A failed script with 3D polylines (`leftBehind`) and other complex entities were not run live.

## 2026-11-24 · Recipes from the street renovation findings

Four new recipes and one new option, for the steps that the field project had done with ad hoc scripts. All five were run live on copies of that project in Civil 3D 2025 and fixed on the way (report: `docs/validation/street-recipes-d6eb7e8-2026-11-24.md`).

- `data_shortcut_folder_audit` (read-only): duplicate keys, two keys on one object, keys whose source object has another name or is gone, missing sources; source drawings are read in side databases.
- `corridor_section_check` (read-only): built corridor sections at the corridor's or a sample line group's stations; repeated codes on one side, overlapping links, missing shape codes, short links. Codes and lengths are inputs.
- `add_sample_line_stations_to_corridor` (write): where each sample line crosses each main baseline, a station in every region that holds it. Offset baselines are only listed; the .NET API has no call for them.
- `create_breaklines_from_survey_strings` (write): surveyed points along the road joined into 3D polylines by code or layer, ties limited in length and sideways jump, optionally one breakline group on a TIN surface.
- `create_design_profile_from_pvis` has `curveMode: "k"` and `minCurveLength`: curves set by K keep their radius when a tangent moves. Its postcondition refuses a curve whose length does not follow from the K-value, in case Civil 3D reads K in another unit.

Evidence boundaries:

- **Proven live (copies of one real project):** the shortcut audit found two duplicate keys; the section check read 30 sample line stations snapped to corridor stations; two stations were added, built and read back; a K 150 curve got the length K × |Δg| × 100; 196 survey strings became one breakline operation on a TIN surface.
- **Not seen firing on real data:** the section check's finding kinds (that project had none). **Unverified:** offset baselines, the weeding-angle unit.
- **Found on the way:** a script using the short type name `Subassembly` fails (CS0118) once a corridor drawing is open; recipes write it in full, and the guide and an error hint say so. A preview that created 3D polylines got a wrong `leftAfterPreview` in its receipt (plugin; not fixed here).

## 2026-11-24 · Field findings from a street renovation project

Twelve findings from live Civil 3D 2025 work in another project were sorted into guide text, a guard and error hints. No recipe changed.

- **Guide topic `civil`** (`civil3d_skills` `action: "guide"`, `topic: "civil"`): when Civil 3D raises the modified flag by itself, the section source list, data shortcuts (no synchronisation call in the .NET API, a file locked by another instance's refresh, stale and duplicate keys after a rename), long operations one per call, section view labels and projection, K-value vertical curves, corridor targets after a rebuild.
- **Guard:** `civil3d_query` refuses a script that calls `SampleLineGroup.GetSectionSources()` (`CIVIL3D.SANDBOX_VIOLATION`, nothing runs); `civil3d_execute` and `preview: true` still run it. The check reads what the compiler resolved and runs on every query, also for a script already cached from a write. A catalog test makes sure that no read-only recipe calls it.
- **Error hints**, added by the MCP server so they also reach older plugins: `CIVIL3D.COMMAND_CONTEXT_TIMEOUT` (Civil 3D busy; ask for Esc or a click, then send once more), `CIVIL3D.SAVE_FAILED` with `eFileAccessErr` (another instance holds the file; do not close the drawing or repeat the change), `CIVIL3D.TRANSACTION_FAILED` with `eNotOpenForWrite` (open the object for write).

Evidence boundaries:

- **Proven offline:** the guard with stub types (refused query, allowed write, cached script, method group, compile error first, look-alikes allowed); the hints in the Node error tests; the plugin compiles against the Civil 3D 2025 assemblies, and the member names quoted in the guide exist in them.
- **Reported from the field, not reproduced here:** every behaviour in the `civil` topic. The guide marks the unverified causes (stale reference, missing code set labels, freezes from several heavy operations in one call).
- **Not yet run in Civil 3D:** the guard inside the plugin.

## 2026-11-24 · What a write changed, preview, and a token on the local connection

Three additions around `civil3d_execute`, taken from a comparison with other Civil 3D MCP projects. Live-tested in two rounds on Civil 3D 2025 on disposable drawing copies; the record is `docs/validation/change-list-preview-token-7bc79cd-2026-11-24.md`.

- **Change list in the receipt.** Every committed write now reports, next to `committed` and `saved`, which objects it added, modified and erased: counts by type and the first objects by handle, name and layer (`changes`; `changeItems` sets how many are named). The plugin finds added objects by the handles the drawing gave out during the script, modified and erased ones by the flags of the objects in the script's transaction and by the drawing's own notifications, and reads the drawing again after the commit, so the list does not depend on what the script says about itself. Symbol tables, dictionaries and layout blocks are counted apart. The journal keeps the three counts.
- **Preview.** `preview: true` runs the same call and keeps nothing: the transaction is abandoned, nothing is saved or backed up, and an `idempotencyKey` is not used up. The checks of the real call still run. The receipt lists what the script would change and says whether everything was taken back (`rolledBack`). The MCP server never sends a preview to a plugin that does not report the feature `preview`, because such a plugin would commit the write.
- **Session token.** Each plugin session makes up a random 256-bit token, writes it into its endpoint record in the user's profile and runs a request only when the request presents it; the MCP server reads the record and sends the token by itself. A request without it is refused with `CIVIL3D.UNAUTHORIZED` before the drawing is looked at. Health without the token gets a short reply without drawing data, and the status action shows such an instance as `authorized: false`. `CIVIL3D_MCP_REQUIRE_TOKEN=0` in Civil 3D's environment switches the requirement off for an older MCP server.

Evidence boundaries:

- **Proven live (Civil 3D 2025, `7bc79cd`, disposable copies, every write read back):** the list names the right objects for plain entities, layers and Civil 3D objects (alignment, profile from a surface, TIN surface), including what Civil 3D adds by itself (label groups, a hidden feature style) and, for a real write, what it updates at commit (display sets, the settings node, a dependent profile). A preview took back everything, also changes a script made beside its transaction through open-close transactions and `ObjectId.Open`, and a clean drawing stayed clean afterwards, so the real write could still ask for `requireClean` and `backup`. A drawing with unsaved changes kept its mark. A failed script reports `rolledBack: true` and leaves a clean drawing clean. The draw order table is counted under `containers`. The token: refused without it, with a wrong one and with the other instance's token; two instances each served their own drawing. 20000 lines added about 0.6 s to the call.
- **Fixed after the first live round (`b2e70dc`):** a preview had marked a clean drawing as modified; the draw order table had shown up as modified on most writes; a failed script's receipt had no `changes`.
- **Unverified in Civil 3D:** corridors and sample lines in the list; Undo after a preview; a failed commit; `CIVIL3D_MCP_REQUIRE_TOKEN=0` and `CIVIL3D_MCP_CHANGE_EVENTS=0`; how much of the overhead is the tracking itself.
- **Known limits by design:** a preview cannot show what Civil 3D updates only when a change is kept; side effects outside the drawing (files, system variables, queued commands) are not taken back; handle numbers used by a preview are not given back; the token does not separate programs that run as the same user.

## 2026-11-15 · Measured heights and slopes of survey rows

The last part of the fourth review round: the measured cross slope of an existing road, as far as it is reading the drawing.

- **`survey_row_station_candidates`** has two new optional inputs. With `includeElevations` every listed point of a row carries its elevation, and the plan distance, height difference and slope in percent towards the next point across the road. The height is the geometry's Z (point, block insertion point, COGO elevation), or, with `elevationAttributeTag`, the number in that block attribute, for surveys drawn flat.
- Items on the same spot are one point: a height beats none and a height other than 0 beats 0, so a symbol drawn flat on top of a measured point does not hide the measured height. Each row and the whole result count known, missing, zero and conflicting heights of the candidate rows of the call, and the result warns when every height read from the geometry is 0, when only some are, when the named attribute holds no number and when one spot carries two different heights.
- The row search itself is unchanged and stays in one place; without the new inputs the result differs only by an empty `elevations` entry at the top and in each listed row.
- The recipe returns measured values only. Which points are pavement edges and which slope is acceptable is the caller's knowledge and is not part of this repository.

Evidence boundaries:

- **Proven offline:** the recipe compiles against the Civil 3D 2025 assemblies as a method and, bound by name with the new inputs, as a script; seven new host-free cases (heights written with a decimal point or comma, refused texts, the slope between neighbours including a missing height and two points on one spot, the attribute tag turning the elevations on, a refused tag, whose height counts on one spot, when two heights disagree) next to the 84 earlier ones, which pass unchanged.
- **Proven live (Civil 3D 2025, read-only, on copies of a real drawing and of its survey xref, 2026-11-15, two sessions, the second on the fixed recipe):**
  - The row search is unchanged: the same 24 candidates (the 14 hand-measured rows and 10 junction groups) with and without the new inputs, with heights from the geometry, from the attribute, and with the sources narrowed to the survey point block.
  - Heights from a block attribute inside an xref: 316 of the 317 row points have a height, none is 0; the one without is a label block. Six heights were read back independently from the xref and four neighbour pairs were recomputed by hand (distance, height difference, slope); all equal.
  - Heights from the geometry: all 317 row points have a height and 316 equal the attribute value within 1 mm. The first session found 41 heights of 0 because symbol blocks drawn flat sit on measured points and were read first, which gave slopes of thousands of percent in 13 rows; with the fix one 0 is left (the same label block, standing alone), the warning names it, and with the sources narrowed to the survey point block there is none. Three of the formerly hidden heights were read back from the xref next to the symbol's 0.
  - The top-level counts follow the station range: six ranges add up to the counts of the whole alignment.
  - Result size: with elevations the candidates list of the whole alignment is cut for size at 7 of 24 rows (12 without elevations) while `sampleLineStations` stays complete; six station ranges each came back whole.
  - DBMOD stayed 0.
- **Unverified:** the COGO elevation, a bare AutoCAD point next to a block with the attribute, a survey really drawn flat (the all-zero warning), and two different heights on one spot on a real drawing.
- **Known limits seen live:** a symbol or label standing alone at height 0 in a row still gives a false slope (warned); two points a few millimetres apart gave 133 % from an 11 mm height difference; a merged point keeps the id and label of the item read first.

## 2026-11-14 · Pictures in a reply, and a PDF check of sheets

The first part of the fourth review round: an assistant can look at the drawing, and can check and plot sheets.

- **Pictures.** A script returns `ImageFile(path)` for a PNG or JPEG file it wrote. The plugin sends the file next to the JSON result and the MCP server passes it on as an MCP image block after the text; the JSON holds a numbered reference with type, byte count and pixel size. At most 4 pictures per result, 2 MB each, 4 MB together. `NewImagePath()` gives a file path in the plugin's image folder, which the plugin clears of files older than a day. The plugin reports the ability as the feature `images`.
- **`plot_view_image`.** Pictures the extents or a window of the model space or of a sheet through the plot engine and a raster device, so the picture shows plot styles, lineweights and paper space and does not depend on the screen.
- **`plot_layouts_to_pdf`.** Reads the page setup of each sheet, lists what would stop the plot (no device, a device or plot style table missing on the computer, a paper size the device does not offer) and, unless `plot` is false, plots every sheet to its own PDF file with its own page setup.
- **Recipe test.** Every template is now also parsed as a script, the form the plugin compiles; a statement that is valid only inside a method is caught offline.

Evidence boundaries:

- **Proven offline:** the serializer tests (PNG and JPEG recognised by content, pixel size of a PNG, each limit and its message), the plugin reply with pictures under both execution routes, the MCP server's image blocks after the text and the receipt, and rejection of malformed entries; both recipes compile against the Civil 3D 2025 assemblies as methods and, bound with sample values, as scripts.
- **Proven in two Civil 3D 2025 sessions on throwaway copies (2026-11-14, candidate builds):** every picture call returned a text block and an image block with type, bytes and pixel size, PNG and JPEG; a window of the model space showed exactly that area, as a wide or a tall picture after the window; a plot style table changed the picture; a sheet that was not current was pictured and the previous layout restored; unknown layout, unknown device and a partial window were refused with the lists; a missing file and a fifth picture failed with their messages, two pictures arrived as two blocks. The page setup check listed 16 sheets of a sheet template without a problem and left `DBMOD` at 0; four sheets were plotted to real PDF files in about 2.7 s each, two of them custom paper sizes; existing files were refused and `overwrite` replaced them.
- **Found live and fixed:** a page setup that stores its device with the full path was reported as not installed (now matched by file name; check and plot proven); a tall picture size won among equally large ones (the size now lies like the window, proven; for a sheet like its paper, proven as a code variant, the recipe text itself only compiled); `outputDirectory` was required also for the check alone; a JPEG reference had no pixel size.
- **Observed, not avoidable in the recipe:** a plot can mark the drawing as modified although no object is written. The graphics generation of a model space page moved `DBMOD` from 0 to 4 on read-only copies and to 5 on a writable one, also for a window with no Civil object in it; building the settings, reading the view, setting `BACKGROUNDPLOT` and the engine calls without graphics left it at 0. An extents picture of the model space also recomputed the drawing extents. A layout switch for the plot added 8 and 16. A sheet plotted while current stayed at 0. Which variable the plot touches is open. Both recipes report `dbmodBefore` and `dbmodAfter`.
- **Unverified:** a window on a sheet; a twisted model space view; a picture of a whole sheet with its paper edge (the layout plot area with fit-to-size came out small in a corner, so it is not offered); page setups with a missing device, paper size or plot style table (the messages exist, the cases were not produced); whether a given client shows the image blocks to its model.

## 2026-11-14 · Queries without an Undo step, and a manual way out of a stuck operation

The rest of the third review round.

- **Undo.** A query (`civil3d_query`, the drawing identity) runs through its own internal command `C3DMCPREAD`, registered without an Undo marker. A write keeps `C3DMCPRUN` and stays one Undo step. A request runs only under the command it was queued for.
- **Manual release.** `C3DMCPRESET`, typed by the person at the computer, releases an operation that is stuck although Civil 3D is idle: a request that never started (nothing ran), or one whose script finished but whose command end the host never reported (`CIVIL3D.COMMAND_FAILED`, with the commit fact). It cannot interrupt a running script.
- **Start timeout.** `CIVIL3D.COMMAND_CONTEXT_TIMEOUT` says what is known about the cause: a prompt waiting for input, a command handed over but not begun, or no idle moment at all.

Evidence boundaries:

- **Proven offline:** the core tests for command registration and flags, read and write command separation, manual release in all three states and the three timeout messages; the shared dispatch contracts still pass under both routes on Windows CI.
- **Proven in a Civil 3D 2025 session on a throwaway drawing copy (2026-11-14, candidate build):** one `U` sent after a write followed by queries (three trivial ones and two recipes by name) removed that write; with two writes one `U` removed only the second; a query that changed an entity inside its own transaction left the entity unchanged, and the next `U` removed the write before it. `C3DMCPRESET` with nothing stuck ran and ended, and later calls worked. A request sent while `DELAY` was running ended after 15 s with `CIVIL3D.COMMAND_CONTEXT_TIMEOUT` and `not_started`, and the next request ran normally.
- **Probable:** on the previous build one `U` after a write and one query left the written line in place, which fits the query having left its own Undo step; that the `U` itself ran there was not observed directly.
- **Observed, not compared with the previous build:** a query that opened an object for write moved `DBMOD` from 0 to 1 although the change was rolled back. A plain query left `DBMOD` at 0.
- **Unverified:** a real stuck operation was not produced live, so `C3DMCPRESET` releasing one is proven only in the core tests; its command-line text was not captured live. The wording of the "no idle moment" message was changed after the live session (during a running command there is no idle moment either) and has only the offline test. The report that a freshly started Civil 3D needed one click before the first request was not reproduced in two fresh starts; no wake-up timer was added.

## 2026-11-14 · Smaller replies and fewer rounds from the architecture review

The third round of the review is about what an assistant pays per call: the size of a reply, and the extra calls caused by a refused script, a missing name or a template sent back and forth.

- **Reply size.** A result is limited to 40000 characters. A longer one is shortened from the end of its largest lists (then long texts, then a table keyed by name) and every cut is listed under `truncated` with `reason: "size"`; before, 1000 items and 10000 nodes allowed replies of more than 100000 tokens, and a result over the node limit failed as a whole. A `double` is rounded to 10 significant digits with its whole part untouched. Enums return as their names.
- **Running by name.** 38 of the 39 recipes run by name (26 before). Twelve older recipes were given bindable parameters; `station_offset` and `create_polyline` became one template each. Plain lists (`double[]`, `string[]`, `int[]`, `long[]`, `bool[]`) can be bound besides rows. A missing required parameter is answered with a line that names every parameter with type and default.
- **Parameter card.** `civil3d_skills` `get` with `view: "card"` returns only the parameters of a recipe (type, default, row fields, one-line description), read from the template itself. Over the whole catalogue the cards are about 58000 characters, the texts without code 115000 and the full recipes 377000.
- **API lookup.** The exactly named type or member comes first instead of alphabetical order, and the pressure-pipe and data-shortcut assemblies are read when loaded.
- **Script guard.** The guard compares the types and members the compiler resolved with its list, instead of matching text patterns. It no longer refuses `process.StartStation`, `styleRegistry.Add` or a comment, and it does refuse `File.Delete` behind a `using` line, `new Process()`, `FileInfo.Delete`, `WebClient` and `Environment.FailFast`. It stays a guard rail, not a security boundary.

Evidence boundaries:

- **Proven offline:** the serializer, guard and lookup tests (rounding, name of an enum, each kind of cut and its report, 18 refused and 6 allowed script forms, ranking); all 40 templates and the twelve changed recipes bound with sample values compile against the Civil 3D 2025 assemblies; no shipped template is one the guard refuses.
- **Proven in a Civil 3D 2025 session on a throwaway drawing copy (2026-11-14, merged build):** rounding, enum names, the cut of a long list and of a 100000-character text with its report, the guard refusing `Process.Start` and `File.Delete` and allowing a look-alike, the lookup ranking and both added assemblies being read, the parameter card and the missing-parameter line; by name `surface_definition_summary`, `station_offset` in both directions, `surface_elevation`, `earthwork_report`, and the three rewritten write recipes (`create_polyline` in 2D and 3D, `create_cogo_points`, `create_tin_surface`), each written once and read back independently.
- **Unverified:** `corridor_summary`, `pipe_network_qc`, `list_profiles`, `section_inventory` and `surface_volume` ran but returned empty results, because the test drawing has no such objects.
- **Not changed:** `replace_alignment_with_fixed_primitives` still takes its table as adapted code. Making it bindable changes the input of a live-validated write recipe and belongs with a new live validation. The manual unlock command and the undo steps left by queries (G4, G5 of the review) followed separately; see the section above.

## 2026-11-13 · The server hands over its own working order

Until now an assistant received only the three tool descriptions; the order of work around them (status first, identifying the target drawing, the safety inputs of a write, the receipt, what to do after an error) stood in the README and in separately installed skills. It is now written once, in [docs/USAGE.md](docs/USAGE.md), and the server delivers it:

- **One source.** `docs/USAGE.md`, in English, about the mechanism only. The build copies it next to the compiled server, so an installed build carries the text it was built with. The README, `docs/ENGINEERING_SKILLS.md` and four recipe notes refer to it instead of restating the older hand-made check and copy.
- **Always delivered.** The first part (under 2 KB) is the server's MCP `instructions`. Because not every client shows instructions, the descriptions of `civil3d_query` and `civil3d_execute` name the first step and point to the guide, and the `status` reply carries the same pointer.
- **On request.** `civil3d_skills` gains `action: "guide"` with an optional `topic` (`drawing`, `writing`, `errors`, `csharp`); each topic is under 6 KB. The three public tools remain; the format of the recipe files is unchanged.
- **Kept in step by tests.** Every error code named in the guide must exist in the code, every `civil3d_execute` input must be explained, the receipt, journal and status field names are compared with the source, and the sizes are limited. The text must be plain ASCII without a local path.

Evidence boundaries:

- **Proven offline:** over a real stdio connection the server sends the working order as its instructions and as the guide reply, and each topic is returned; the tool descriptions lead to the guide within their first 500 characters. The four compile-time API pitfalls in the guide were reproduced with the offline code-body check against the Civil 3D 2025 assemblies.
- **Unverified:** which MCP clients show server instructions to the model; an assistant that has only this server (no skill) carrying out a write in Civil 3D by following the guide. The API pitfalls listed as field reports have no reproduction in this repository.

## 2026-11-11 · Operational safety from the architecture review

The second group of review findings concerns running the server day to day: which version runs, what a write did, and how several Civil 3D instances are told apart. The three public tools remain; `civil3d_execute` gains three optional inputs and `civil3d_skills` one action.

- **Choosing an instance without commands.** With several Civil 3D instances the host used to run an internal command in every one of them before each guarded call, also in instances another assistant was working in. The plugin now remembers its active drawing and repeats it in the health reply; the host matches `expectedDrawing` against those replies. The drawing guard in the plugin is unchanged and still decides.
- **Safety switches.** `requireClean` refuses a drawing with unsaved changes before the script runs; `backup` first copies the saved DWG to a time-stamped file (`backupDirectory` chooses the folder). An older plugin that would ignore them is detected and the call refused.
- **Receipt.** Every write that reached the drawing returns, next to its result, the drawing, `DBMOD` before and after, whether it was committed and saved, the file's size and time, and the backup path.
- **Journal.** The plugin appends one line per write request to a local monthly file: time, session, drawing, description, code hash, outcome. No code and no result. The `description` of a write is also shown on the Civil 3D command line.
- **Versions.** Server and plugin record the commit and time of their build. `civil3d_skills` `action: "status"` shows both, the running instances and their active drawings, and warns when the two sides come from different commits.
- **Installing.** `scripts/install.mjs` copies the built server to a folder of its own and the built plugin into the autoload bundle, with a backup of what it replaces. It does not change any client configuration. Since 2026-11-15 the installed server in `%LOCALAPPDATA%\Civil3dMcpRoslyn\server` is the documented standard place that clients start (now `docs/INSTALL.md`); the script prints the client settings for it and keeps only the newest 3 plugin backups it made.
- **Stale endpoint records.** A record whose process ID was reused by another program is now recognised by the program name; previously it was kept when the new owner was a system process.
- **Tests stay on their own.** Discovery also tries the default port 8080. With `CIVIL3D_MCP_DEFAULT_PORT_FALLBACK=0` it uses the endpoint records only; the routing tests set it, so they cannot reach a Civil 3D that runs on the same machine.
- **Documented counts.** The skill counts in the README and in `PROJECT_STATUS.md` are tied to the `skills/` folder by a test. The count in the discovery test is computed from the folder.

Evidence boundaries:

- **Proven offline:** plugin core tests for the remembered drawing (unknown, known, switched, none open, refreshed after an operation), `requireClean`, the backup (made before the script, never overwriting, refused when unsaved, unnamed or uncopyable), the receipt on success, failure and refusal, the journal content and its failure isolation, the command-line text, and the program-name check; Node tests for routing two instances without any identity command, the fallback for an older plugin, the feature check before a safety switch is sent, the receipt block, the status action and the install script. The plugin builds against the Civil 3D 2025 assemblies.
- **Proven live (2026-11-11, commit `3eeec27`, two Civil 3D 2025 instances on disposable copies):** the status action with matching builds; routing by `expectedDrawing` with no identity command in either instance; the refusal without a target; `requireClean` accepting a saved and refusing an unsaved drawing; `DBMOD` 0 after a host-managed save, so the switch works on consecutive saved writes; the backup of a drawing that Civil 3D holds open, in the default and in a given folder; the receipt on success, refusal and a failed script; the journal written by both instances; the description on the command line; the remembered drawing following a drawing switch within about half a second; both halves of the install script, including its refusal while Civil 3D runs; removal of a stale record whose process ID belongs to another program. Report: `docs/validation/operational-safety-3eeec27-2026-11-11.md`.
- **Observed, not explained:** one of the two freshly opened copies showed `DBMOD` 1 before any call. `requireClean` refuses such a drawing until it is saved.
- **Unverified in Civil 3D:** three or more instances; an older plugin next to a new one; a backup from a network drive or of a very large drawing; two instances writing the journal in the same moment.

## 2026-11-10 · Reliability fixes from the architecture review

A read-only review of the whole server found several defects in timeouts, cancellation, discovery and result handling. This update corrects the first group. The three public tools and their existing inputs are unchanged; `timeoutSeconds` is a new optional input on the two code tools.

- **Script time limit.** The limit was fixed at 120 seconds on both sides. The Node host started its timer first and gave up first, so a slow call was reported as `outcome: "unknown"`; a script without loops could then still finish and commit with nobody listening. Now a call can set `timeoutSeconds` (1–1800), the host always waits longer than the plugin's limit, and a script that returns after its limit, or after the client is gone, is not committed. `CIVIL3D.TIMEOUT` is therefore a definite `reported_error`.
- **Client cancel.** A cancelled tool call (Stop) now closes the plugin connection, which stops the script at its next loop iteration and rolls it back. Previously the script ran on until the host timeout.
- **Stale endpoint records.** Records left by a crashed or killed Civil 3D were probed on every call. The host now skips records whose process is gone, and each new plugin session deletes them.
- **Skill search.** A query with one unknown word returned nothing. The closest skills are now returned and flagged `partial`.
- **Read-only drawings.** `saveDrawing` on a drawing opened read-only is refused before the script runs (`CIVIL3D.DRAWING_READ_ONLY`), instead of committing in memory and failing at the save.
- **NaN and Infinity.** One non-finite number failed the whole result without saying where. It now becomes `null`, with its path listed under `nonFinite`.
- **Ambiguous type names.** Bare `DBObject`, `Entity`, `ErrorStatus`, `Exception`, `Surface` and `Section` exist in two auto-imported namespaces and failed with CS0104. Each now has a default meaning; full names and the script's own aliases still win.
- **Tool annotations and dependencies.** The tools carry MCP read-only/destructive hints. `@modelcontextprotocol/sdk` is 1.32.2 and `zod` 4.6.7.

Evidence boundaries:

- **Proven offline:** Node tests for the reply wait, `timeoutSeconds` validation and forwarding, cancellation before and after sending, stale-record skipping with fallback, partial search and annotations. Host-independent .NET tests run the real Roslyn executor for the per-call limit, the discarded late result, the default aliases and their overrides, and non-finite serialization; plugin core tests cover the read-only refusal, limit validation and stale-record cleanup. The six aliased names were confirmed ambiguous against Civil 3D 2025 metadata, the plugin builds against those assemblies, and all 42 recipe code blocks compile both with and without the aliases.
- **Proven in a targeted Civil 3D 2025 check** ([report](docs/validation/reliability-fixes-9ac927e-2026-11-10.md)), one fresh instance on a disposable drawing under hu-HU: the default aliases, non-finite results, a 5-second and the default 120-second limit on looping scripts, a loop-free write discarded when it returned after its limit, a 130-second write under a 180-second limit, a client cancel that stopped a looping write without committing it, the read-only refusal before the script, a normal host-managed save, and removal of a stale endpoint record at plugin start.
- **Unverified:** a raised limit on a real long Civil operation, Stop pressed in a desktop client (the test sent the same MCP cancel from an SDK client), and stale-record handling while several Civil 3D instances run.

## 2026-10-05–06 · Runtime and named-recipe updates

The accepted runtime now includes a bounded compiled-script cache keyed by exact source text, compilation/member/namespace diagnostics and runtime source-line reporting, cooperative loop cancellation, explicit rejection of asynchronous `await`, and broader bounded result serialization. Reviewed recipes can also run by name with validated parameters through the existing query/execute tools. The public surface remains exactly three tools; dynamic Roslyn execution, drawing guards, host-managed saving and the no-automatic-retry contract remain.

- **Proven in scoped offline and Civil 3D 2025 checks:** exact-code cache hits, compilation-error repeats followed by successful queries, and bounded eviction/collision tests. The [cache report](docs/validation/script-cache-2026-10-05.md) records the tested implementation and comparison baseline. General speedups and long-session memory behavior remain **Unverified**.
- **Proven in scoped checks:** a valid typed missing-member probe, namespace hints and runtime line reporting. The [initial diagnostics report](docs/validation/script-error-diagnostics-2026-10-05.md) and [retest](docs/validation/script-error-diagnostics-retest-2026-10-05.md) preserve the constructor limitation and residual unknown-name latency. A source-equivalent hint is not proof that every malformed expression can be corrected.
- **Proven in disposable live fixtures:** loop timeout/disconnect cancellation, write rollback and abandonment of a queued request. The [cancellation report](docs/validation/script-cancellation-2026-10-05.md) records the independent readbacks. Long individual Civil API calls are not interruptible, and these cases do not prove recovery of arbitrary native operations.
- **Proven in scoped live checks:** `await` is rejected with `MCP0001`, and subsequent ordinary and named queries succeed. See the [await-rejection report](docs/validation/await-rejection-91c55ad-2026-10-05.md).
- **Proven in scoped offline and live checks:** named execution of reviewed recipes, bound-parameter validation and the corrected Windows CRLF regression. The [named-recipe retest](docs/validation/run-by-name-9324388-2026-10-05.md) and [saved named-write/readback report](docs/validation/run-by-name-live-write-2026-10-05.md) establish one polyline-to-alignment write, save and independent reopen, plus specific populated reads. Broader production-model coverage and other named writes remain **Unverified**.
- **Proven in scoped checks at `b75e765`:** LINQ/lazy sequences, dates, tuples, script-defined return types and explicit collection-truncation metadata. The [serialization report](docs/validation/result-serialization-b75e765-2026-10-06.md) records 104 .NET cases and the targeted live query results. The live run did not repeat the offline runaway-lazy-loop cases; arbitrary custom getters and general performance remain **Unverified**.

The later accepted dependency-only update installs `proxy-addr 2.0.8`; the retained local receipt records a successful Node build, 101 Node tests, a fresh three-tool MCP smoke check and zero known npm advisories at that check. The Civil plugin source was unchanged by that dependency update. These are recorded results, not a fresh live certification of every capability. Existing desktop clients still need reconnect/restart after Node module or tool-description updates.

The older entries below retain their original dates and evidence scopes. The linked reports provide the newer runtime details; historical test totals must not be treated as the current suite size.

## 2026-10-05 · Recipe discovery metadata

The 29 stable recipes now carry specific Hungarian/English task aliases, workflow tags, a tested Civil version and a scoped validation summary. List/search expose write scope and concise evidence; aliases are included in the full `get` response. Search normalizes accents and hyphens while preserving all-word matching, category filtering and pagination. See [the catalogue contract](docs/SKILL_CATALOG.md).

The extension is additive. Missing or invalid evidence remains unknown, and exact-key consumers must accept the new fields. Existing names, categories, descriptions, parameter definitions, write requirements and all C# recipe bodies are unchanged. The Node catalogue module changes; the Civil plugin, transport, save and retry contracts are unchanged. A newly started MCP server loads the new behavior; existing servers need a client reconnect/restart.

**Proven offline:** TypeScript typecheck/build, all 24 skill/API Node tests, metadata compilation of 32 Civil 3D 2025 templates, 83 host-free input/math cases and the three-tool/29-skill MCP catalogue check passed. Fixtures cover legacy defaults, quoted inline metadata, CRLF/Unicode, malformed fields and real Hungarian/English task queries. The control-character regression fails before the fix and passes after it. The catalogue checks do not connect to or modify a Civil drawing.

**Unverified:** automatic task selection quality, general latency/token savings and new live engineering cases. The recorded version includes offline API compilation and does not imply live certification. Existing recipe-specific evidence and remaining limitations are preserved.

## 2026-10-02 · Node search, output and configuration correction

The Node server now matches all normalized search words across skill and parameter metadata, returns compact success JSON, defaults to the plugin's IPv4 loopback listener and falls back safely for invalid command/save timeouts or log levels. Public tool descriptions clarify synchronous Civil scripts and the bounded return-value contract. The unused direct WebSocket dependency was removed, and six transitive packages were updated within the dependency lockfile.

The submitted patch was reviewed against the current public source. The review corrected inherited-property names being accepted as log levels, normalized-empty searches returning the whole catalog, and incomplete namespace/result guidance. Timeout, logging, parameter-search, empty-search and compact query/execute/save regressions are covered by focused tests.

**Proven offline on the publication files:** TypeScript build, all 88 Node tests (benchmark, errors, routing, transport, drawing guards and skill discovery), and the three-tool/29-skill MCP smoke check passed. A clean lockfile installation with lifecycle scripts disabled succeeded; npm's dependency audit reported zero known vulnerabilities at the time of the check. This audit is limited to the package advisory data.

**Unverified:** general runtime latency/token savings and fresh live Civil 3D behavior after this Node update. The integration tests use an isolated local TCP mock; they do not load or modify a Civil drawing. The Civil plugin and its C# execution/save/retry contracts are unchanged. Existing recipe evidence below retains its original scope.

## 2026-10-02 · Reusable engineering recipes and publication checks

Six focused recipes use the existing skill catalog and dynamic C# execution path. The plugin runtime and Node implementation are unchanged. Profiles require explicit approved PVI values; section views require an existing sampled group and named styles. The four read recipes report existing native quantities, sampled elevations, reference state or target assignments without repairing the model.

**Proven offline on the publication files:** TypeScript build, all 15 skill/API-discovery tests, metadata compilation of all 32 C# templates, 18 fixed-primitive, 11 surface-profile and 54 engineering input/math cases, and the three-tool/29-skill MCP smoke check passed. These checks did not open or modify a Civil drawing.

**Proven in retained, scoped Civil 3D 2025 evidence (2026-10-01):** a three-PVI design profile with one symmetric parabola survived authoring/save/independent reopen. Three section views passed complete independent saved-state readback, empty-band checks, requested bounds and grid-overlap checks. A known +1 TIN comparison and an out-of-surface point exercised all-point statistics and coverage; an existing three-section native material list returned the independently expected fill total. All four targeted read recipes retained `DBMOD=0`. Reference reporting was checked on local objects, and the corridor audit on an empty corridor with one baseline.

**Unverified:** data-bearing DREF source states, populated corridor target warnings, broader profile combinations, populated section-view bands, section-view saved-file reopen/print quality, model freshness and road-standard compliance. Saved-state readback is not a section-view reopen. Post-creation native dirty flags were reconciled with a geometry-neutral host-managed save and independent `DBMOD=0` checks; successful creation was not repeated and the runtime save/retry contract did not change.

Detail caps do not establish complete coverage. Surface statistics include all supplied valid points; reference and target scans report incomplete coverage explicitly. Native material rows represent intervals ending at their stations, so selected rows do not prove an exactly clipped volume at arbitrary range boundaries. Inputs, limits and upstream idea/license attribution are recorded in [docs/ENGINEERING_SKILLS.md](docs/ENGINEERING_SKILLS.md).

## 2026-09-28 · Experimental surface-profile recipe

The recipe and its tests are now published with their evidence limits. The plugin runtime and Node implementation are unchanged. Use the existing drawing guard, outer transaction and optional `saveDrawing` path; the recipe does not save or commit independently. A fresh targeted Civil 3D 2025 authoring/save/readback test is still required before claiming live validation.

**Proven offline on the publication files:** TypeScript build, all 14 skill/API-discovery tests, metadata compilation of all 25 C# templates, 18 fixed-primitive and 11 surface-profile input cases, and the three-tool/23-skill MCP smoke check passed. These checks did not open or modify a Civil drawing. Dependency vulnerability auditing was disabled for the metadata test restore; this is not a dependency-security audit.

## 2026-09-28 · Offline C# code-body checks

The skill test runner now accepts `--code` followed by an absolute `.cs` file path. It uses the local Civil 3D metadata and standard context parameters to report compilation diagnostics without executing the body. Invalid arguments, missing input files and missing Autodesk references return exit code 2; compilation errors return 1. The no-argument catalog checks remain available.

**Proven offline on the publication files:** all 25 template compilations and 29 input cases still pass. Eight focused command-line checks passed: a valid Civil API body, an invalid API member, a throwing body that was not executed, relative paths, missing files, wrong extensions, unknown flags and missing reference assemblies. **Unverified:** successful metadata compilation does not prove live Civil behavior or runtime loading.

## Before 2026-09-28 · Modal command completion

- **Selection compatibility follow-up:** the internal modal command also carries `UsePickSet | Redraw`, preserving implied/PickFirst selection when entering the command and reading it. It remains modal and does not suppress Undo markers; no `NoUndoMarker` flag was added.
- **Proven offline for the follow-up:** all 66 core/serialization cases pass, including 20 shared contracts exercised under both native and modal dispatch. The test assembly now compiles the production plugin entry and checks its command metadata. Native-awaitable diagnostics remain backend-specific. Test host doubles do not establish live selection, Undo, or latency behavior.
- **Proven in a targeted Civil 3D 2025 selection check:** two synthetic lines remained selected after an unrelated query, two consecutive selection queries, and a geometry-neutral execute followed by another selection query, with `DBMOD=0`. This used an isolated source-equivalent test module with distinct command names to coexist with the installed runtime; the module was removed afterwards and diagnostics stayed disabled. Broader Undo/Redo behavior and general small-query latency remain **Unverified**.

- **Proven in code and targeted Civil 3D 2025 checks:** the default backend runs the existing dynamic Roslyn body through a genuine modal command, avoiding the native `ExecuteInCommandContextAsync` completion path. An isolated comparison using identical drawing copies and the same rebuild/save operation reproduced the old completion hang; both the candidate and the final installed modal build returned, and subsequent queries also completed.
- The same drawing guard, transaction, post-commit save and serialization gate remain. The gate requires both body disposal and the matching command lifecycle event. Only an opaque one-use token enters the command input; abandoned tokens cannot run later requests. Started work is never released on timeout or automatically replayed.
- Private health reports `executionBackend`. `CIVIL3D_MCP_EXECUTION_BACKEND=native` is reserved for an explicitly selected fresh-session comparison; there is no automatic fallback. Detailed completion diagnostics are disabled by default and contain only bounded, fixed metadata when explicitly enabled.
- **Proven offline for this update:** the plugin build, plugin core/serialization and modal admission/lifecycle tests, TypeScript checks and the three-tool MCP smoke check passed. This is targeted execution-completion evidence, not proof of every possible long-running or asynchronous script scenario.
- Corridor dependency freshness is outside this execution-completion fix. This update does not infer an MCP defect from a corridor's stale flag, and does not change corridor or data-reference modeling behavior.

## Before 2026-09-28 · Command-context correction

- **Proven offline:** a 15-second atomic admission deadline rejects a callback that has not started, returning `CIVIL3D.COMMAND_CONTEXT_TIMEOUT`, `outcome: not_started` and `retryable: false`. A late abandoned callback does no drawing work. Once an operation starts, its gate is retained until native completion.
- **Proven local API inspection and deterministic reproduction:** a completion recheck closes a lost-notification window in the Civil 3D 2025 native awaitable. The completion race is a **Probable** contributor to earlier hangs, not a proven explanation of every case.
- **Proven offline:** private health reports only fixed stage names and elapsed times. Failure/cancellation, stale callbacks, subsequent requests and started-operation serialization are covered by regression tests.
- **Proven live on the source-equivalent development build:** with no drawing open, one request returned the non-retryable pre-start error after about 15 seconds and health returned to idle. After opening a disposable drawing, a new request succeeded in the same Civil process without restart. A separate backed-up disposable copy completed a geometry-neutral save, follow-up query and normal close/reopen with `DBMOD=0`.
- **Unverified:** elimination of every intermittent post-save or side-database hang, native cancellation, or recovery of arbitrary already-running code. Do not clear the gate or repeat an uncertain write as automatic recovery.

The publication build is checked offline; it is not a separate live installation. Public source is aligned with the accepted development implementation, and this source update does not alter the active Civil session.
