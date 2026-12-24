# Live smoke test

One command that checks an installed plugin and this checkout's MCP server together in a running
Civil 3D. It builds a small generated test drawing through the MCP tools and runs a fixed list of
read and write cases on it. No work drawing and no copy of one is needed.

```powershell
npm run build
npm run smoke:live -- --start-civil
```

The run writes `smoke-report.md` and `smoke-report.json` into its output folder and ends with exit
code `0` when no case failed, `1` when a case failed and `2` when it could not start.
Inspect warnings and missing cases as well. Use a matching server and plugin build
with result files enabled to exercise all the engineering checks.

## Running a prebuilt test kit

The optional `civil3d-mcp-<commit>-smoke.zip` contains the live runner, a matching
plugin and the server with its runtime dependencies. The regular release omits the
runner. On Windows with Node.js 20 or newer and Civil 3D 2025, verify the ZIP
against the accompanying SHA-256, extract into a short path and keep the extracted
files together. From that folder, check that the runner loads with
`node server/scripts/live-smoke.mjs --help`. This opens no drawing.

Close Civil 3D before installing the matching plugin. The following updates
the **per-user plugin**, backs up any previous bundle and keeps older backups.
Record the paths printed by the installer. Your installed MCP server does not
change. The runner starts the server from the extracted kit.

```powershell
node install.mjs --plugin --keep-backups 0
node server/scripts/live-smoke.mjs --start-civil --earthwork
```

Check that installation succeeded before starting the second command. Civil 3D
may ask to load the new plugin. Keep output outside the extracted folder so that a
later package check sees the original files. The plugin stays installed after
the test. To undo the change, close Civil 3D, move the test bundle outside
`ApplicationPlugins` and copy the saved bundle back to the original path if
there was one.

The generated two-lane test uses a metric drawing and the installed
BasicLane component. Supply `--template` for a different file name.
With several stock language folders the runner prefers a unique match
to `--language`, otherwise supply the intended file explicitly. The
first style in each collection is used only on this disposable drawing.
See [template conventions](TEMPLATES.md) for a project-specific check.

## What it does

1. **Start** (`--start-civil`, Windows): a first `acad.exe` start makes a new drawing from the
   template, saves it as `<out>\mcp_smoke.dwg` and quits. A second start opens that file, the way a
   drawing is normally opened, and the run waits until the plugin of that process registers (by
   process id) with that drawing active. (In the first live run a drawing named by SAVEAS in the
   same session failed its second saved write with `eFileAccessErr`.) Click into the new window
   once if nothing happens; Civil 3D may wait for that before it runs the first command. A Civil 3D
   that is still loading answers but cannot start a command (`CIVIL3D.COMMAND_CONTEXT_TIMEOUT`, the
   script did not run); the first read is then asked again until it runs, for at most
   `--wait-minutes`. No other call is repeated.
2. **Target check**: `civil3d_skills` `status` must show the instance with the session token
   accepted and nothing running (differing plugin and server builds are a warning). A read must then show that the active drawing is
   this run's `mcp_smoke*.dwg`, still holds no surface, alignment, corridor or assembly, and has no
   unsaved changes. `S2` also asks `road_design_readiness` to confirm six names independently
   read from the drawing (alignment, profile, their two label sets, profile view and its band set).
   An unresolved choice stops the run before the first write. A fresh `status` after that
   read must also list that drawing as the one active open drawing (case `S3`; the first `status`
   can come before the plugin has looked at the drawings at all; a warning for a plugin without
   `openDrawings`, which also skips the cases of steps 5 and 8 that need the newer abilities).
3. **Test drawing**, each step one write with `expectedDrawing` and `saveDrawing`:
   a planar TIN surface from a 21 x 9 grid, a centerline polyline, an alignment made from it, a
   ground profile with a profile view, a design profile from three PVIs, sample lines every 20
   units, and an assembly with the stock BasicLane on both sides with a corridor along the design
   profile. Only this disposable fixture picks the first available style in each family.
   `F3` exercises `create_alignment_from_polyline` directly, verifies the style and checks that
   the source was preserved. `F4` checks the profile and view styles. Labels and band contents
   still need visual inspection. An unavailable stock subassembly is a warning and
   leaves the new two-lane controls untested.
   These steps do not set `requireClean`: Civil 3D can mark the drawing modified again right after
   a save while it updates a new profile view or corridor by itself (seen live: `DBMOD` 1 some
   40 ms after a saved write had reported 0). Before the write cases, and after the corridor
   rebuild (and after the real write, see `W2b`), a settle step saves, waits 1.5 s and reads `DBMOD`, at most three times, until the
   drawing stays clean. A fixture step whose save leaves only the window or view bits of `DBMOD`
   (8, 16) is a warning, not a stop: no drawing content is unsaved (seen live twice at the profile
   view step, both times in the first run after a fresh start). Any other bit still stops the run.
4. **Reading**: catalog recipes by name (`drawing_info`, `list_alignments`, `list_surfaces`,
   `list_profiles`, `section_inventory`, `surface_elevation`, `profile_elevation_at_station`,
   `station_offset`, `corridor_summary`), with values checked against the generated geometry.
5. **Writing**: verify that the preview line and description change are absent and DBMOD is zero.
   The same write for real with
   backup and save lists exactly the new line and the changed alignment and the backup file
   exists; a script that fails after a change is rolled back; a write without save leaves the
   drawing modified and `requireClean` then refuses; a save makes it clean again; the same
   `idempotencyKey` a second time is refused; the corridor is rebuilt and saved.
   The real write changes the alignment, which has profiles, a profile view, sample lines and the
   corridor hanging on it; case `W2b` reports as a warning when Civil 3D marks the drawing modified
   again right after that save (seen in every live run so far), and a settle step follows before
   the next write that asks for a clean drawing.
   Case `D1` then reads the backup copy of the real write with `drawingFile`, without opening it:
   the probe line must be missing there (the copy was made before the write), `drawing_info` must
   say it read the file, and the active drawing must be unchanged.
   Last, a preview creates a new layer with three 3D polylines (case `W10`): the receipt must say
   `rolledBack: true`, and the layer, the polylines and the modified mark must be gone.
6. **Guards**: a wrong `expectedDrawing` and a wrong session token are both refused with nothing
   run.
7. **Final state**. E1 checks the fixture identity, counts and three clean DBMOD
   readings during the inventory. A failed E1 stops the switch cases.
8. **Switching drawings**. The `switch_drawing` recipe opens the backup
   read-only (X1). `status` lists both drawings with the copy active (X2).
   A second switch brings the fixture back (X3). Both switch receipts must
   match their respective sources with no save and an empty change list.
   X4 checks the fixture identity and counts. Across X1 through X4, a change
   to either file's timestamp, size or SHA-256 fails the check. Only change
   flags are reported. An unavailable comparison is `null` with a warning.
   The runner leaves both drawings open and saves neither during switching.

The C# bodies it sends are in `scripts/live-smoke/csharp/`. `npm run test:skills` compiles each of
them like the plugin does, and `npm run test:smoke` runs the whole sequence against a simulated
Civil 3D (order, checks and stop rules only; that is not evidence of Civil 3D behaviour).

### Reading the switch diagnostics

The X3 receipt describes the command in the backup. Its `dbmodAfter`
does not establish the state of the main drawing after reactivation.
[Three complete runs on 174834f](validation/live-smoke-174834f-2026-12-12.md)
saw 0 in X3 and 1 in X4. The following trace was added after those runs.

Read `details.dbmodTrace` in the machine report. E1 is the control on
the main drawing before the switches. X4 samples the main drawing again
after switching back.

| X4 field | Observation |
| --- | --- |
| `beforeRead` | Most recent status snapshot before the guarded inventory query |
| `initial.entry` | First script statement, inside the host command and transaction |
| `initial.beforeCounts` | After model space enumeration and opening style collections, before Civil counts. Also retained as `details.dbmod` |
| `initial.afterInventory` | After reading counts and the fixture styles |
| `afterRead` | Most recent status snapshot following the query |
| `later` | One further inventory after 1.5 seconds if any reading was nonzero |

`firstNonzero` names the first observed mark in that sequence. A transient
mark still warns. The status calls read a cached observation, without
starting a drawing command. Check `observedAtUtc` for reuse. The plugin
can refresh the snapshot after activation or retain the previous one
when nothing changes. An unconfirmed drawing yields a missing sample and
a warning. Losing the original instance stops the check.

A confirmed nonzero `beforeRead` places a mark before the inventory.
In the [20428f9 run](validation/live-smoke-20428f9-2026-12-13.md),
`beforeRead` was 0 and `initial.entry` was 1. This rules out the
subsequent enumeration and style reads as the first trigger in that
query. The cached timestamp and the script sample cannot distinguish
delayed work from command, lock or transaction setup. A later transition
within `initial` would narrow the interval further. The status calls and
file reads can affect timing. Do not clear the flag or save just to
obtain a passing result.

## Engineering controls

The road checks use the same pinned instance as the rest of the run. The report
records measurements and counts. Check that the cases ran as well as their status.

The console and Markdown include `Generated road controls 23/23 passed (complete)`
or a lower count with the affected IDs. The JSON `roadChecks` object records
`passed`, `total`, `complete` and separate lists for cases omitted (`missing`),
skipped after a stop (`skipped`), flagged (`warnings`) and failed (`failed`).
A run can exit successfully with partial coverage. Look for both `ok` and
`roadChecks.complete`. A warning outside this group, such as W2b, remains visible
in the full report. Coverage describes this generated fixture only.

| Case | Expected observation |
| --- | --- |
| S1b, F7 | Matching builds and features, result pages enabled and two stock lanes built. The feature list alone cannot establish query cache performance. |
| R5 | Read the final line created in F6 using both the axis and group handles. Check the group total, exact station key and ground section. |
| R10, D2 | The three-PVI profile matches its parent and all controls. The curve midpoint matches a separate calculation using both grades. The backup has the same geometry key. |
| R11, D3 | At distances 25, 50 and 75 along the first tangent, both three-unit offsets have known XY and terrain Z. Profile Z stays on the axis. The saved source returns the same grid through two snapshot pages. Filtering right offsets retains original indices 1, 3 and 5. |
| R11a | The sample-line group has its original number of lines and no material lists. A separate populated drawing is needed for quantities. |
| R12, D4 | One baseline, the design profile, the assembly and one built region match the handles from creation. The saved baseline GUID and region GUID agree. Civil 3D gives no targets for a corridor read from a file, so D4 expects the recipe to say so instead of comparing the assignment key. |
| R12a | An XY point 50 units along the first tangent and three to the right identifies the same baseline, region, alignment and design profile. If projection differs from a built key by roundoff, check the separate `nearBuiltKey` hint. |
| R13, R14 | The profile reaches the corridor. Its targets can be inspected and the generated stock lanes have no configured transitions. |
| R15 | After W8 and W9, confirm the corridor is current. Resolve the two stock lanes at a built station from direct links at profile elevation. Check catalogue and assembly layout separately. Reconcile physical points, links, shapes, co-labels and endpoints with the built inventory. |
| R16 | Compare the width, grade and subassembly from point pairs with the link-only measurement. Raise the right reference by one percentage point and expect one difference of −1 point. |
| R16a | At the same station, override the right reference with an independent CubicOut span. The midpoint must use one eighth of the total grade change. Expect no deviation and complete comparison coverage. |
| R17 | Check all equivalent upper link codes and the observed shape codes by baseline GUID and exact raw key. Verify each rule actually ran. |
| R18 | With result files and section comparison enabled, archive the same station twice. Check both drawing identities, two unchanged sides, no endpoint movement in XY and the persistent deliberate deviation on the right. |
| R19 | List code set styles and inspect visible entries of one style without changing its selector. Default and no-code rules have no named label. |
| W0a | A single-PVI creation with save requested returns `WRITE_REJECTED`, no commit, no save, no new profile, unchanged DBMOD, file time and size, and a released key. Any discrepancy stops the run. |
| W0b | With the baseline identified in R12, read a sample crossing plan in preview. Recheck its key on a second page. A changed description prefix must give `WRITE_REJECTED` with no commit or save. An incomplete projection gets a warning and no reusable key. |
| W6a | The retained status of W6 identifies the same drawing and write ID with commit and save both successful. A discrepancy stops the run before W7. |
| W8 | Rebuild and save the generated corridor. |

R9, R12 and R12a can observe an out-of-date corridor even after F7 rebuilt it
inside its transaction. The R12 and D4 identity comparisons check configuration.
R15 through R19 run only after the existing explicit W8 rebuild and W9 save
check. They read the active drawing again. Missing geometry, ambiguous code
choices and disabled rebuild participation cannot establish a passing section.
When R15 fails, R16, R16a, R17 and R18 remain missing from the control set.
R19 can still check style enumeration when lane labels are ambiguous.
The shared-label check assumes two mirrored stock lanes in this fixture.
For [project codes](CORRIDOR_CODES.md), a user can measure each side separately.

D2–D4 read the W2 backup of the generated drawing. With result files disabled,
D3 uses inline samples and S1b reports the missed page check. An empty transition
set does not verify transition ordering or values. This fixture also leaves
project-specific codes, feature-line baselines, repeated stations, several regions,
real references and complex target dependencies for separate checks.

### Optional earthwork controls

With `--earthwork` the expected count rises to **29/29**. After F1 the test
adds four saved writes to its own fixture. V1 creates a second plane on the
same grid with elevation difference `(x − 1220) / 100`. V2 makes a TIN
volume surface using F1 as base and V1 as comparison. V3 and V4 create two
closed 10 × 10 squares centred at (1100, 2050) and (1300, 2050). V5 reads
the whole and bounded quantities in the active drawing. D5 repeats both reads
against the W2 backup. Both check that the active fixture still has three
surfaces and DBMOD is zero. A failed control stops later writes.

Two additional reads help diagnose the intermittent failures seen on
[`d67e5bc`](validation/live-smoke-d67e5bc-2026-12-12.md).
Before creating the volume, V2 checks both TIN handles, freshness and the signed
height differences of −1.2, 0 and +0.8 at X = 1100, 1220 and 1300 with Y = 2050.
After V2 saves, V3 rereads the whole volume in the **active** drawing before
creating the first boundary. A failed check prevents that write. These two
reads can change timing. They leave the source surfaces and the save procedure
unchanged. V1–V4 also record whether file time or size changed across each write.
Use the receipt to distinguish an unsaved commit from a failed transaction.

For a retest, use one new drawing without `--earthwork` first so a V2 or V3
failure cannot hide the section results. Run the full test with `--earthwork`
on another fresh drawing. Report each run separately.

The zero line splits the 400 × 160 footprint into triangular prisms of
width 220 and 180. Their maximum depths are 2.2 and 1.8. Each square's mean
depth equals its centre depth. Volumes below use drawing units cubed.

| Area | Cut | Fill | Fill minus cut | After cut × 1.2 and fill × 0.9 |
| --- | ---: | ---: | ---: | ---: |
| Both prisms | 38,720 | 25,920 | −12,800 | −23,136 |
| Western square | 120 | 0 | −120 | −144 |
| Eastern square | 0 | 80 | 80 | 72 |
| Both squares | 120 | 80 | −40 | −72 |

The script checks the explicit balances including their sign to within
0.001 volume units. It checks the magnitude of the native nets and records
their signs independently. The bounded recipe applies the parent factors
to raw amounts. A native dashboard row can have its own factors.

## Safety

- It writes only to its own drawing: a file named `mcp_smoke*.dwg` that held no Civil 3D objects
  when the run started (with `--start-civil`, exactly the file it created). The switch back (`X3`)
  is a write call that runs in the backup copy opened read-only; it changes no object and saves
  nothing.
- A call without reply or with an unknown outcome stops the run. Nothing is sent again, except the
  one idempotency case, which repeats a save on purpose to see it refused.
- The runner installs nothing. The first process started with `--start-civil` saves
  and quits. The session that runs the cases stays open. Remove the fixture, its
  backups and its output folder by hand when no longer needed.
- It talks to one instance only: its MCP connections are pinned to that instance's port.

## Options

| Option | Meaning |
| --- | --- |
| `--start-civil` | Start Civil 3D for the run (Windows). |
| `--earthwork` | Add the two TIN surfaces, boundaries and six earthwork controls described above. |
| `--template <dwt>` | Template of the new drawing. Default: the stock `_Autodesk Civil 3D (Metric) NCS.dwt` (older name `_AutoCAD Civil 3D (Metric) NCS.dwt`) from `%LOCALAPPDATA%\Autodesk\C3D 2025\<language>\Template`. |
| `--acad <path>` | `acad.exe`. Default: `CIVIL3D_ACAD_EXE`, else `C:\Program Files\Autodesk\AutoCAD 2025\acad.exe`. |
| `--profile <name>` | AutoCAD profile (`/p`) as the Civil 3D shortcut gives it, a profile name or an `.arg` file path. |
| `--language <code>` | Product language (`/language`), when the shortcut sets one. |
| `--port <port>` | Instead of starting Civil 3D: use the running instance on this port. Its active drawing must be a new, saved `mcp_smoke*.dwg`. |
| `--drawing <path>` | With `--port`: the exact full path that drawing must have. |
| `--out <folder>` | Output folder. Default: `%TEMP%\c3dmcp-smoke\<time stamp>`. |
| `--wait-minutes <n>` | How long to wait for Civil 3D to start (default 10). |

The runner uses the adjacent server build. Build the commit first when running from a checkout.
When the installed plugin comes from another build, the run goes on and reports a warning (case
`S1b`); that is expected while testing a branch that does not change the plugin.
